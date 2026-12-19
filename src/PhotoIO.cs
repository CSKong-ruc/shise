using System;
using System.IO;
using System.Runtime.InteropServices;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace Recolor
{
    internal static class PhotoIO
    {
        internal static BitmapSource Read(string path)
        {
            try
            {
                using (var stream = File.OpenRead(path))
                {
                    // 先检查第一帧的尺寸，再实际解码，避免大图提前占满内存。
                    var decoder = BitmapDecoder.Create(stream, BitmapCreateOptions.PreservePixelFormat,
                                                       BitmapCacheOption.None);
                    var frame = decoder.Frames[0];
                    if ((long)frame.PixelWidth * frame.PixelHeight > 80000000)
                        throw new InvalidDataException("照片超过 8000 万像素，请先缩小尺寸。");

                    int orientation = Orientation(frame, decoder);
                    if (orientation == 1 && decoder is PngBitmapDecoder)
                        orientation = PngOrientation(stream);
                    BitmapSource pixels = ToBgra(frame);
                    if (orientation > 1)
                        pixels = new TransformedBitmap(pixels, new MatrixTransform(Orientations[orientation]));

                    // 独立复制，后台线程退出或文件关闭后，预览和保存仍可读取。
                    int w = pixels.PixelWidth, h = pixels.PixelHeight;
                    byte[] bytes = new byte[w * h * 4];
                    pixels.CopyPixels(bytes, w * 4, 0);
                    var photo = BitmapSource.Create(w, h, 96, 96, PixelFormats.Bgra32, null, bytes, w * 4);
                    photo.Freeze();
                    return photo;
                }
            }
            catch (NotSupportedException e) { throw DecodeError(e); }
            catch (FileFormatException e) { throw DecodeError(e); }
            catch (COMException e) { throw DecodeError(e); }
        }

        private static InvalidDataException DecodeError(Exception e)
        {
            return new InvalidDataException("无法读取照片。请检查文件是否完好，或转存为 JPG、PNG、BMP 或 TIFF。", e);
        }

        private static BitmapSource ToBgra(BitmapSource image)
        {
            if (image.Format == PixelFormats.Bgra32) return image;
            return new FormatConvertedBitmap(image, PixelFormats.Bgra32, null, 0);
        }

        // WPF 会自动平移到变换后的图像边界，矩阵只需表达旋转和镜像。
        private static readonly Matrix[] Orientations = {
            Matrix.Identity, Matrix.Identity,
            new Matrix(-1,  0,  0,  1, 0, 0), new Matrix(-1,  0,  0, -1, 0, 0),
            new Matrix( 1,  0,  0, -1, 0, 0), new Matrix( 0,  1,  1,  0, 0, 0),
            new Matrix( 0,  1, -1,  0, 0, 0), new Matrix( 0, -1, -1,  0, 0, 0),
            new Matrix( 0, -1,  1,  0, 0, 0)
        };

        private static int Orientation(BitmapFrame frame, BitmapDecoder decoder)
        {
            try
            {
                var metadata = frame.Metadata as BitmapMetadata;
                if (metadata == null) return 1;
                string key = decoder is JpegBitmapDecoder ? "/app1/ifd/{ushort=274}" : "/ifd/{ushort=274}";
                object value = metadata.GetQuery(key);
                if (value is ushort || value is uint || value is byte)
                {
                    uint n = Convert.ToUInt32(value);
                    if (n >= 1 && n <= 8) return (int)n;
                }
            }
            catch (NotSupportedException) { }
            catch (ArgumentException) { }
            catch (FileFormatException) { }
            catch (COMException) { }
            return 1;
        }

        // WPF 的 PNG 解码器可能忽略 eXIf。定位 TIFF 第一目录，仅读取方向。
        private static uint Number(byte[] data, int at, int bytes, bool big)
        {
            uint result = 0;
            for (int i = 0; i < bytes; i++)
                result = (result << 8) | data[at + (big ? i : bytes - 1 - i)];
            return result;
        }

        private static int TiffOrientation(byte[] data)
        {
            bool big = data[0] == 77;
            if ((!big && data[0] != 73) || data[1] != data[0] || Number(data, 2, 2, big) != 42) return 1;
            uint offset = Number(data, 4, 4, big);
            if (offset < 8 || offset > data.Length - 2) return 1;
            int count = (int)Number(data, (int)offset, 2, big);
            int pos = (int)offset + 2;
            if (count > (data.Length - pos) / 12) return 1;
            for (int i = 0; i < count; i++, pos += 12)
            {
                if (Number(data, pos, 2, big) != 274 || Number(data, pos + 2, 2, big) != 3 ||
                    Number(data, pos + 4, 4, big) != 1) continue;
                int orientation = (int)Number(data, pos + 8, 2, big);
                return (orientation >= 1 && orientation <= 8) ? orientation : 1;
            }
            return 1;
        }

        private static int PngOrientation(FileStream stream)
        {
            long original = stream.Position;
            try
            {
                stream.Position = 8;
                byte[] header = new byte[8];
                while (stream.Read(header, 0, 8) == 8)
                {
                    uint length = Number(header, 0, 4, true);
                    if (length > stream.Length - stream.Position - 4) break;
                    uint type = Number(header, 4, 4, true);
                    if (type == 0x49454e44) break; // IEND
                    if (type == 0x65584966 && length >= 22) // eXIf
                    {
                        // 只需 TIFF 头和第一个目录，避免按不可信的块大小分配内存。
                        byte[] data = new byte[Math.Min(length, 1048576u)];
                        if (stream.Read(data, 0, data.Length) == data.Length) return TiffOrientation(data);
                        break;
                    }
                    stream.Seek(length + 4L, SeekOrigin.Current);
                }
            }
            finally { stream.Position = original; }
            return 1;
        }

        internal static string Suggest(string path, string folder, string extension)
        {
            string stem = Path.GetFileNameWithoutExtension(path) + "_彩色";
            for (int i = 1; ; i++)
            {
                string suffix = i == 1 ? "" : " (" + i + ")";
                string candidate = Path.Combine(folder, stem + suffix + extension);
                if (!File.Exists(candidate) && !Directory.Exists(candidate)) return candidate;
            }
        }

        internal static void Save(BitmapSource image, string dest, string originalPath)
        {
            dest = Path.GetFullPath(dest);
            if (!String.IsNullOrEmpty(originalPath) &&
                String.Equals(dest, Path.GetFullPath(originalPath), StringComparison.OrdinalIgnoreCase))
                throw new IOException("不能覆盖原图，请使用新的文件名。");
            if (File.Exists(dest) || Directory.Exists(dest))
                throw new IOException("这个名称已被占用，请使用新的文件名。");

            BitmapEncoder encoder;
            switch (Path.GetExtension(dest).ToLowerInvariant())
            {
                case ".png":
                    encoder = new PngBitmapEncoder();
                    break;
                case ".jpg":
                case ".jpeg":
                    encoder = new JpegBitmapEncoder { QualityLevel = 95 };
                    image = WhiteBackground(image);
                    break;
                default:
                    throw new ArgumentException("请使用 .png 或 .jpg 扩展名。");
            }
            encoder.Frames.Add(BitmapFrame.Create(image, null, null, null));

            // 同一目录内先写临时文件。Move 遇到并发创建的同名文件也会拒绝覆盖。
            string temp = Path.Combine(Path.GetDirectoryName(dest), Path.GetRandomFileName());
            bool created = false;
            try
            {
                using (var stream = new FileStream(temp, FileMode.CreateNew, FileAccess.Write, FileShare.None))
                {
                    created = true;
                    encoder.Save(stream);
                }
                File.Move(temp, dest);
                created = false;
            }
            finally
            {
                if (created)
                {
                    try { File.Delete(temp); }
                    catch (IOException) { }
                    catch (UnauthorizedAccessException) { }
                }
            }
        }

        private static BitmapSource WhiteBackground(BitmapSource image)
        {
            int w = image.PixelWidth, h = image.PixelHeight;
            byte[] bytes = new byte[w * h * 4];
            ToBgra(image).CopyPixels(bytes, w * 4, 0);
            for (int i = 0; i < bytes.Length; i += 4)
            {
                int alpha = bytes[i + 3];
                if (alpha == 255) continue;
                for (int c = i; c < i + 3; c++)
                    bytes[c] = (byte)(255 - alpha + (bytes[c] * alpha + 127) / 255);
            }
            return BitmapSource.Create(w, h, 96, 96, PixelFormats.Bgr32, null, bytes, w * 4);
        }
    }
}
