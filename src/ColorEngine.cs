using System;
using System.IO;
using System.Security.Cryptography;
using System.Threading.Tasks;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace Recolor
{
    // 全分辨率只需保留亮度和透明度。模型只估计两层色度。
    internal sealed class GrayPhoto
    {
        internal readonly int Width, Height;
        internal readonly byte[] Gray;
        internal readonly byte[] Alpha;

        private GrayPhoto(int width, int height, byte[] gray, byte[] alpha)
        {
            Width = width; Height = height; Gray = gray; Alpha = alpha;
        }

        internal static GrayPhoto Read(string file)
        {
            return FromBitmap(PhotoIO.Read(file));
        }

        internal static GrayPhoto FromBitmap(BitmapSource src)
        {
            if (src.Format != PixelFormats.Bgra32)
                src = new FormatConvertedBitmap(src, PixelFormats.Bgra32, null, 0);
            int w = src.PixelWidth, h = src.PixelHeight;
            byte[] gray = new byte[checked(w * h)], alpha = null;
            int rows = Math.Min(128, h);
            byte[] block = new byte[w * rows * 4];
            for (int y = 0; y < h; y += rows)
            {
                int count = Math.Min(h - y, rows);
                src.CopyPixels(new System.Windows.Int32Rect(0, y, w, count), block, 4*w, 0);
                for (int i = 0, p = w*y; i < w*count*4; i += 4, ++p)
                {
                    int blue = block[i], green = block[i+1], red = block[i+2];
                    gray[p] = (red == green && green == blue) ? (byte)green :
                        ColorMath.Srgb(0.2126729f*ColorMath.Linear[red] +
                                       0.7151522f*ColorMath.Linear[green] + 0.0721750f*ColorMath.Linear[blue]);
                    if (block[i+3] != 255)
                    {
                        if (alpha == null)
                        {
                            alpha = new byte[w*h];
                            for (int k = 0; k < p; k++) alpha[k] = 255;
                        }
                    }
                    if (alpha != null) alpha[p] = block[i+3];
                }
            }
            return new GrayPhoto(w, h, gray, alpha);
        }

        internal GrayPhoto Preview(int maxSide)
        {
            double scale = Math.Min(1.0, (double)maxSide/Math.Max(Width, Height));
            if (scale >= 1.0) return this;
            int w = Math.Max(1, (int)Math.Round(Width*scale));
            int h = Math.Max(1, (int)Math.Round(Height*scale));
            return new GrayPhoto(w, h, Resize(Gray, w, h), Alpha == null ? null : Resize(Alpha, w, h));
        }

        // 在像素中心采样，缩小时按像素覆盖面积求平均，放大时做双线性插值。
        private byte[] Resize(byte[] src, int w, int h)
        {
            if (w == Width && h == Height) return src;
            var pixels = new byte[w*h];
            double sx = (double)Width/w, sy = (double)Height/h;
            double rx = Math.Max(1, sx)/2, ry = Math.Max(1, sy)/2;
            int[] starts = new int[w], ends = new int[w];
            double[] lefts = new double[w], rights = new double[w];
            for (int x = 0; x < w; ++x)
            {
                double cx = (x + 0.5)*sx;
                lefts[x] = Math.Max(0, cx-rx); rights[x] = Math.Min(Width, cx+rx);
                starts[x] = (int)lefts[x]; ends[x] = (int)Math.Ceiling(rights[x]);
            }
            Parallel.For(0, h, ColorMath.Threads, y =>
            {
                double cy = (y + 0.5)*sy;
                double top = Math.Max(0, cy-ry), bottom = Math.Min(Height, cy+ry);
                int stop = (int)Math.Ceiling(bottom);
                for (int x = 0; x < w; ++x)
                {
                    double sum = 0, left = lefts[x], right = rights[x];
                    for (int j = (int)top; j < stop; ++j)
                    {
                        double line = 0;
                        int offset = j*Width;
                        for (int i = starts[x]; i < ends[x]; ++i)
                            line += src[offset+i]*(Math.Min(i+1, right) - Math.Max(i, left));
                        sum += line*(Math.Min(j+1, bottom) - Math.Max(j, top));
                    }
                    pixels[y*w+x] = (byte)(0.5 + sum/((right-left)*(bottom-top)));
                }
            });
            return pixels;
        }

        internal float[] Input(int side)
        {
            int n = side*side;
            byte[] gray = Resize(Gray, side, side);
            byte[] alpha = Alpha == null ? null : Resize(Alpha, side, side);
            float[] tensor = new float[3*n];
            for (int i = 0; i < n; i++)
            {
                float v = gray[i] / 255f;
                if (alpha != null) v = 1f - (1f - v)*(alpha[i]/255f);
                tensor[i] = tensor[i+n] = tensor[i+n+n] = v;
            }
            return tensor;
        }

        internal BitmapSource Mono()
        {
            byte[] pixels = new byte[Width*Height*4];
            for (int p = 0, k = 0; p < Gray.Length; p++, k+=4)
            {
                pixels[k] = pixels[k+1] = pixels[k+2] = Gray[p];
                pixels[k+3] = (Alpha == null) ? (byte)255 : Alpha[p];
            }
            return Bitmap(pixels);
        }

        internal BitmapSource Bitmap(byte[] bgra)
        {
            BitmapSource bmp = BitmapSource.Create(Width, Height, 96, 96, PixelFormats.Bgra32, null, bgra, Width*4);
            bmp.Freeze();
            return bmp;
        }
    }

    internal static class ColorMath
    {
        internal static readonly ParallelOptions Threads = new ParallelOptions {
            MaxDegreeOfParallelism = Math.Max(1, Math.Min(6, Environment.ProcessorCount-1))
        };
        internal static readonly float[] Linear = new float[256];
        private static readonly float[] Fy = new float[256];
        private static readonly byte[] Gamma = new byte[65536];
        static ColorMath()
        {
            for (int i = 0; i < 256; ++i)
            {
                double u = i/255.0;
                double y = u <= .04045 ? u/12.92 : Math.Pow((u+.055)/1.055, 2.4);
                Linear[i] = (float)y;
                Fy[i] = (float)(y > 216.0/24389 ? Math.Pow(y, 1.0/3) : y*(841.0/108)+4.0/29);
            }
            for (int i = 0; i < Gamma.Length; i++)
            {
                double y = i/65535.0;
                Gamma[i] = (byte)(.5+255*(y <= .0031308 ? 12.92*y : 1.055*Math.Pow(y, 1.0/2.4)-.055));
            }
        }

        internal static byte Srgb(float v)
        {
            if (v <= 0) return 0;
            if (v >= 1) return 255;
            return Gamma[(int)(v*65535f+.5f)];
        }

        private static float InvF(float f)
        {
            return f > 6f/29 ? f*f*f : (f-4f/29)*(108f/841);
        }

        // CIELAB (D65) -> XYZ -> sRGB。Y 直接取自原像素。
        private static void Write(byte[] dest, int pos, byte gray, float a, float b)
        {
            float fy = Fy[gray], y = Linear[gray];
            float x = .95047f * InvF(fy + a/500f);
            float z = 1.08883f * InvF(fy - b/200f);
            dest[pos+2] = Srgb( 3.2404542f*x - 1.5371385f*y - .4985314f*z);
            dest[pos+1] = Srgb(-.9692660f*x + 1.8760108f*y + .0415560f*z);
            dest[pos]   = Srgb( .0556434f*x - .2040259f*y + 1.0572252f*z);
        }

        internal static BitmapSource Render(GrayPhoto photo, float[] ab, int strength, int warmth)
        {
            if (strength == 0) return photo.Mono();
            const int side = Engine.Side, n = side*side;
            int w = photo.Width, h = photo.Height;
            int[] xi = new int[w];
            float[] dx = new float[w];
            float saturation = strength/100f, temp = warmth*.4f;
            byte[] result = new byte[w*h*4];
            for (int x = 0; x < w; ++x)
            {
                double u = Math.Min(side-1, Math.Max(0, (x+.5)*side/w-.5));
                xi[x] = Math.Min(side-2, (int)u);
                dx[x] = (float)(u-xi[x]);
            }
            Parallel.For(0, h, Threads, y =>
            {
                double v = Math.Min(side-1, Math.Max(0, (y+.5)*side/h-.5));
                int row = Math.Min(side-2, (int)v);
                float down = (float)(v-row), up = 1f-down;
                int start = row*side;
                for (int x = 0, p = y*w; x < w; x++, p++)
                {
                    int j = start+xi[x];
                    float right = dx[x], left = 1f-right;
                    float a = up*(ab[j]*left+ab[j+1]*right) + down*(ab[j+side]*left+ab[j+side+1]*right);
                    j += n;
                    float b = up*(ab[j]*left+ab[j+1]*right) + down*(ab[j+side]*left+ab[j+side+1]*right);
                    byte gray = photo.Gray[p];
                    float mid = gray*(255-gray)*(1f/16256f);
                    float t = temp*mid;
                    Write(result, 4*p, gray, (a+t*.32f)*saturation, (b+t)*saturation);
                    result[4*p+3] = photo.Alpha == null ? (byte)255 : photo.Alpha[p];
                }
            });
            return photo.Bitmap(result);
        }
    }

    internal sealed class Engine : IDisposable
    {
        internal const int Side = 512;
        private const string Digest = "324c626acebe624c3f10fcdf1ca85f3c1ba9e896f1457b2ad5072237e34b5c87";
        private OrtSession session;

        internal float[] Predict(GrayPhoto photo)
        {
            if (session == null)
            {
                string model = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "ddcolor.onnx");
                if (!File.Exists(model)) throw new FileNotFoundException("未找到 ddcolor.onnx。请将整个程序文件夹解压后再打开。");
                using (var hash = SHA256.Create())
                using (var file = File.OpenRead(model))
                {
                    string digest = BitConverter.ToString(hash.ComputeHash(file)).Replace("-", "");
                    if (!String.Equals(digest, Digest, StringComparison.OrdinalIgnoreCase))
                        throw new InvalidDataException("上色模型校验失败，请重新解压程序包。");
                }
                session = new OrtSession(model);
            }
            long[] shape;
            float[] ab = session.Run(photo.Input(Side), new long[]{1,3,Side,Side}, out shape);
            if (shape.Length != 4 || shape[0] != 1 || shape[1] != 2 || shape[2] != Side || shape[3] != Side)
                throw new InvalidDataException("上色模型的输出尺寸异常。");
            foreach (float value in ab)
                if (Single.IsNaN(value) || Single.IsInfinity(value))
                    throw new InvalidDataException("无法计算这张照片的颜色，请尝试其他照片。");
            return ab;
        }

        public void Dispose()
        {
            if (session != null) session.Dispose();
            session = null;
        }
    }
}
