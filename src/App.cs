using System;
using System.Collections.Generic;
using System.IO;
using System.Reflection;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Markup;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using Microsoft.Win32;

[assembly: AssemblyTitle("拾色 · 黑白照片上色")]
[assembly: AssemblyDescription("离线运行的黑白照片自动上色工具")]
[assembly: AssemblyVersion("1.0.0.0")]

namespace Recolor
{
    internal static class Program
    {
        [STAThread]
        public static int Main(string[] args)
        {
            if (args.Length > 0 && args[0] == "--convert")
            {
                if (args.Length != 3) return 2;
                try
                {
                    using (var engine = new Engine())
                        Studio.ConvertFile(engine, args[1], args[2], 100, 0);
                    return 0;
                }
                catch (Exception e) { Console.Error.WriteLine(Studio.Explain(e)); return 1; }
            }
            try
            {
                var app = new Application();
                using (var studio = new Studio())
                {
                    studio.Window.ContentRendered += delegate { studio.Start(args); };
                    return app.Run(studio.Window);
                }
            }
            catch (Exception e)
            {
                MessageBox.Show(Studio.Explain(e), "拾色", MessageBoxButton.OK, MessageBoxImage.Error);
                return 1;
            }
        }
    }

    internal sealed class Studio : IDisposable
    {
        internal readonly Window Window;
        internal readonly Grid Root;
        private readonly Engine engine = new Engine();
        private readonly Slider strength, temperature;
        private readonly Grid stage, frame;
        private readonly Image mono, color;
        private readonly RadioButton compare, natural, rich, soft, png;
        private readonly DispatcherTimer update;
        private GrayPhoto original, preview;
        private float[] ab;
        private string source;
        private bool busy, started, stopPending, settingPreset;
        private double split = .45;
        private const string Pictures = "照片|*.jpg;*.jpeg;*.png;*.bmp;*.tif;*.tiff|所有文件|*.*";

        private T Get<T>(string id) where T : FrameworkElement { return (T)Root.FindName(id); }
        private TextBlock Text(string id) { return Get<TextBlock>(id); }
        private Button Btn(string id) { return Get<Button>(id); }
        private static Stream Resource(string file)
        {
            Stream s = typeof(Studio).Assembly.GetManifestResourceStream(file);
            if (s == null) throw new FileNotFoundException("程序资源缺失，请重新解压。", file);
            return s;
        }

        internal Studio()
        {
            using (var f = Resource("Main.xaml")) Root = (Grid)XamlReader.Load(f);
            Rect desktop = SystemParameters.WorkArea;
            Window = new Window {
                Title = "拾色   ·   黑白照片上色", Content = Root,
                MinWidth = Math.Min(800, desktop.Width), MinHeight = Math.Min(540, desktop.Height),
                Width = Math.Min(1140, desktop.Width*.94), Height = Math.Min(780, desktop.Height*.94),
                WindowStartupLocation = WindowStartupLocation.CenterScreen
            };
            stage = Get<Grid>("Stage"); frame = Get<Grid>("Frame");
            color = Get<Image>("ColorImage"); mono = Get<Image>("GrayImage");
            strength = Get<Slider>("Strength"); temperature = Get<Slider>("Temperature");
            compare = Get<RadioButton>("Compare"); png = Get<RadioButton>("Png");
            natural = Get<RadioButton>("Natural"); rich = Get<RadioButton>("Rich"); soft = Get<RadioButton>("Soft");
            update = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(40) };
            update.Tick += delegate { update.Stop(); if (!busy && ab != null) Refresh(); };
            strength.ValueChanged += delegate { Adjust(); };
            temperature.ValueChanged += delegate { Adjust(); };
            natural.Click += delegate { Preset(100, 0); };
            rich.Click += delegate { Preset(135, 0); };
            soft.Click += delegate { Preset(88, 16); };
            Btn("Reset").Click += delegate { Preset(100, 0); };
            Btn("Open").Click += delegate { Select(false); };
            Btn("Batch").Click += delegate { Select(true); };
            Btn("Stop").Click += delegate {
                stopPending = true;
                Btn("Stop").IsEnabled = false;
                Btn("Stop").Content = "正在完成当前照片…";
            };
            Btn("Save").Click += async delegate { await SaveAs(); };
            Root.SizeChanged += delegate { LayoutTools(); };
            stage.SizeChanged += delegate { Fit(); };
            compare.Checked += delegate { Fit(); };
            compare.Unchecked += delegate { Fit(); };
            frame.MouseLeftButtonDown += delegate(object o, MouseButtonEventArgs e) {
                if (busy || compare.IsChecked != true || ab == null) return;
                frame.CaptureMouse(); Slide(e.GetPosition(frame).X);
            };
            frame.MouseMove += delegate(object o, MouseEventArgs e) {
                if (frame.IsMouseCaptured) Slide(e.GetPosition(frame).X);
            };
            frame.MouseLeftButtonUp += delegate { frame.ReleaseMouseCapture(); };
            Root.PreviewDragOver += delegate(object o, DragEventArgs e) {
                e.Effects = !busy && e.Data.GetDataPresent(DataFormats.FileDrop) ? DragDropEffects.Copy : DragDropEffects.None;
                e.Handled = true;
            };
            Root.Drop += delegate(object o, DragEventArgs e) {
                if (busy || !e.Data.GetDataPresent(DataFormats.FileDrop)) return;
                var files = e.Data.GetData(DataFormats.FileDrop) as string[];
                if (files != null) OpenFiles(files, false);
            };
            Window.PreviewKeyDown += async delegate(object o, KeyEventArgs e) {
                if (busy || Keyboard.Modifiers != ModifierKeys.Control) return;
                if (e.Key == Key.O) { e.Handled = true; Select(false); }
                if (e.Key == Key.S) { e.Handled = true; await SaveAs(); }
            };
            Window.Closing += delegate(object o, System.ComponentModel.CancelEventArgs e) {
                if (!busy) return;
                e.Cancel = true; stopPending = true;
                Text("ProgressInfo").Text = "正在完成当前操作，请稍后关闭窗口。";
            };
            Controls();
        }

        // 示例使用同一个模型预先计算的 a、b 通道。启动时无需加载神经网络。
        internal void Start(string[] args)
        {
            if (started) return;
            started = true;
            using (Stream s = Resource("Sample.jpg"))
            {
                var frame0 = BitmapFrame.Create(s, BitmapCreateOptions.PreservePixelFormat, BitmapCacheOption.OnLoad);
                original = GrayPhoto.FromBitmap(frame0);
            }
            ab = new float[Engine.Side*Engine.Side*2];
            using (var reader = new BinaryReader(Resource("Sample.dat")))
                for (int i=0; i<ab.Length; i++) ab[i] = reader.ReadInt16()/128f;
            preview = original;
            Present(null, original, preview, ab);
            Status("将照片拖入窗口，或点击「打开照片」   ·   JPG、PNG、BMP、TIFF");
            if (args.Length > 0) OpenFiles(args, false);
        }

        private int Strength { get { return (int)strength.Value; } }
        private int Temperature { get { return (int)temperature.Value; } }
        private string Extension { get { return png.IsChecked == true ? ".png" : ".jpg"; } }

        private void Preset(int s, int t)
        {
            settingPreset = true;
            strength.Value = s; temperature.Value = t;
            settingPreset = false;
            Adjust();
        }

        private void Controls()
        {
            Text("SValue").Text = Strength + "%";
            Text("TValue").Text = Temperature.ToString("+0;-0;0");
            natural.IsChecked = Strength == 100 && Temperature == 0;
            rich.IsChecked = Strength == 135 && Temperature == 0;
            soft.IsChecked = Strength == 88 && Temperature == 16;
        }

        private void Adjust()
        {
            if (settingPreset) return;
            Controls();
            if (!busy && !update.IsEnabled) update.Start();
        }

        private void Refresh()
        {
            color.Source = ColorMath.Render(preview, ab, Strength, Temperature);
        }

        private void Slide(double x)
        {
            if (frame.Width <= 0) return;
            split = Math.Max(0, Math.Min(1, x/frame.Width)); Fit();
        }

        private static Visibility Show(bool visible) { return visible ? Visibility.Visible : Visibility.Collapsed; }

        private void LayoutTools()
        {
            bool compact = Root.ActualHeight < 595, reduced = Root.ActualHeight < 700;
            int pad = compact ? 11 : (reduced ? 14 : 19);
            Get<Grid>("Panel").Margin = new Thickness(22, pad, 22, pad);
            Get<Border>("Presets").Margin = reduced ? new Thickness(0,10,0,13) : new Thickness(0,19,0,24);
            Get<Grid>("LegendOne").Margin = new Thickness(0,2,0,reduced ? 9 : 18);
            Get<Grid>("LegendTwo").Visibility = Show(!compact);
            Get<Border>("Tip").Visibility = Show(Root.ActualHeight >= 645);
            Get<Border>("Tip").Margin = reduced ? new Thickness(0,12,0,12) : new Thickness(0,22,0,20);
            Get<Border>("ExportLine").Margin = new Thickness(0,compact ? 6 : 0,0,reduced ? 10 : 18);
            Btn("Save").Margin = new Thickness(0,reduced ? 10 : 18,0,0);
            Text("SaveNote").Visibility = Show(!compact);
            Fit();
        }

        private void Fit()
        {
            if (preview == null || stage.ActualWidth < 1 || stage.ActualHeight < 1) return;
            double scale = Math.Min(stage.ActualWidth/preview.Width, stage.ActualHeight/preview.Height);
            double w = Math.Max(1, Math.Round(preview.Width*scale)), h = Math.Max(1, Math.Round(preview.Height*scale));
            frame.Width = w; frame.Height = h;
            double x = Math.Round(split*w);
            bool both = compare.IsChecked == true;
            mono.Visibility = Show(both);
            mono.Clip = new RectangleGeometry(new Rect(0, 0, x, h));
            Get<Canvas>("Divider").Visibility = Show(both);
            Get<Border>("LeftTag").Visibility = Show(both && x>96 && h>80);
            Get<Border>("RightTag").Visibility = Show(both && w-x>96 && h>80);
            var rule = Get<System.Windows.Shapes.Rectangle>("Rule");
            var knob = Get<Border>("Knob");
            rule.Height = h; Canvas.SetLeft(rule, x-1);
            Canvas.SetLeft(knob, x-19); Canvas.SetTop(knob, h/2-19);
            frame.Cursor = both ? Cursors.SizeWE : Cursors.Arrow;
            Text("Caption").Text = Root.ActualHeight < 645
                ? (both ? "拖动分隔线对比  ·  颜色由 AI 推测" : "彩色预览  ·  颜色由 AI 推测")
                : (both ? "左右拖动分隔线，查看上色前后" : "彩色预览   ·   保存时将导出整张照片");
        }

        private void Status(string message)
        {
            Text("Status").Text = message; Text("Status").ToolTip = message;
        }

        private void Present(string path, GrayPhoto full, GrayPhoto small, float[] chroma)
        {
            source = path; original = full; preview = small; ab = chroma;
            split = .45;
            mono.Source = preview.Mono();
            Refresh();
            Text("FileTitle").Text = path == null ? "示例照片  ·  大提顿山与蛇河" : Path.GetFileName(path);
            Text("FileTitle").ToolTip = path;
            Text("Info").Text = full.Width + " × " + full.Height + "  px";
            Fit();
        }

        private void Select(bool batch)
        {
            if (busy) return;
            var dlg = new OpenFileDialog {
                Title = batch ? "选择要批量上色的照片" : "打开黑白照片",
                Multiselect = batch, Filter = Pictures, CheckFileExists = true
            };
            if (dlg.ShowDialog(Window) == true) OpenFiles(dlg.FileNames, batch);
        }

        private async void OpenFiles(string[] files, bool batch)
        {
            if (busy || files.Length == 0) return;
            try
            {
                if (batch || files.Length > 1)
                {
                    using (var folder = new System.Windows.Forms.FolderBrowserDialog())
                    {
                        folder.Description = "选择彩色照片的保存文件夹。使用当前色彩设置，导出为 " +
                                             Extension.Substring(1).ToUpperInvariant() + "，保留全部原图。";
                        folder.SelectedPath = Path.GetDirectoryName(Path.GetFullPath(files[0]));
                        var owner = new NativeOwner(new System.Windows.Interop.WindowInteropHelper(Window).Handle);
                        if (folder.ShowDialog(owner) != System.Windows.Forms.DialogResult.OK) return;
                        await Batch(files, folder.SelectedPath);
                    }
                }
                else await OpenOne(files[0]);
            }
            catch (Exception ex) { Error(ex); }
        }

        private sealed class NativeOwner : System.Windows.Forms.IWin32Window
        {
            public IntPtr Handle { get; private set; }
            internal NativeOwner(IntPtr hwnd) { Handle = hwnd; }
        }

        private void Begin(string title, string detail, bool batch)
        {
            if (update.IsEnabled) { update.Stop(); Refresh(); }
            busy = true; stopPending = false;
            Get<StackPanel>("Actions").IsEnabled = Get<Grid>("Panel").IsEnabled = false;
            Text("Loading").Text = title; Text("ProgressInfo").Text = detail;
            Get<Border>("Veil").Visibility = Visibility.Visible;
            Btn("Stop").Visibility = Show(batch); Btn("Stop").IsEnabled = true;
            Btn("Stop").Content = "处理完这张后停止";
            var bar = Get<ProgressBar>("Bar");
            bar.IsIndeterminate = !batch; bar.Value = 0;
        }

        private void End()
        {
            busy = false;
            Get<StackPanel>("Actions").IsEnabled = Get<Grid>("Panel").IsEnabled = true;
            Get<Border>("Veil").Visibility = Visibility.Collapsed;
            Get<ProgressBar>("Bar").IsIndeterminate = false;
        }

        internal async Task OpenOne(string file)
        {
            Begin("正在为照片上色…", Path.GetFileName(file), false);
            try
            {
                var data = await Task.Run(() => {
                    var full = GrayPhoto.Read(file);
                    return new { Full = full, Small = full.Preview(1500), Ab = engine.Predict(full) };
                });
                Present(file, data.Full, data.Small, data.Ab);
                Status("上色完成，可调整颜色后保存。");
            }
            finally { End(); }
        }

        private async Task SaveAs()
        {
            if (busy || original == null) return;
            try
            {
                string folder = source == null ? Environment.GetFolderPath(Environment.SpecialFolder.MyPictures)
                                               : Path.GetDirectoryName(Path.GetFullPath(source));
                string name = source ?? "大提顿山与蛇河.jpg";
                string ext = Extension;
                var dlg = new SaveFileDialog {
                    Title = "另存为彩色照片", InitialDirectory = folder,
                    FileName = Path.GetFileName(PhotoIO.Suggest(name, folder, ext)),
                    Filter = ext == ".png" ? "PNG 图片|*.png" : "JPEG 图片|*.jpg;*.jpeg",
                    DefaultExt = ext, AddExtension = true, OverwritePrompt = false
                };
                if (dlg.ShowDialog(Window) != true) return;
                await Export(dlg.FileName);
            }
            catch (Exception ex) { Error(ex); }
        }

        internal async Task Export(string dest)
        {
            Begin("正在保存原尺寸照片…", Path.GetFileName(dest), false);
            int s = Strength, t = Temperature;
            try
            {
                await Task.Run(() => PhotoIO.Save(ColorMath.Render(original, ab, s, t), dest, source));
                Status("已保存到   " + dest);
            }
            finally { End(); }
        }

        internal static void ConvertFile(Engine model, string input, string output, int s, int t)
        {
            GrayPhoto full = GrayPhoto.Read(input);
            float[] chroma = model.Predict(full);
            PhotoIO.Save(ColorMath.Render(full, chroma, s, t), output, input);
        }

        internal async Task Batch(string[] files, string folder)
        {
            int n = files.Length, saved = 0, s = Strength, t = Temperature;
            string ext = Extension;
            var failed = new List<string>();
            Begin("正在批量上色…", "", true);
            try
            {
                for (int i = 0; i < n && !stopPending; i++)
                {
                    string path = files[i];
                    Text("Loading").Text = String.Format("正在上色   {0} / {1}", i+1, n);
                    Text("ProgressInfo").Text = Path.GetFileName(path);
                    try
                    {
                        string dest = PhotoIO.Suggest(path, folder, ext);
                        await Task.Run(() => ConvertFile(engine, path, dest, s, t));
                        ++saved;
                    }
                    catch (Exception e)
                    {
                        failed.Add(Path.GetFileName(path) + "    " + Explain(e));
                        if (e is DllNotFoundException || e is OutOfMemoryException ||
                            e is BadImageFormatException || e is UnauthorizedAccessException ||
                            e is InvalidOperationException || (e is FileNotFoundException && !File.Exists(
                                Path.Combine(AppDomain.CurrentDomain.BaseDirectory,"ddcolor.onnx"))))
                            break;
                    }
                    Get<ProgressBar>("Bar").Value = (i+1)*100.0/n;
                }
            }
            finally { End(); }
            string summary = String.Format("已保存 {0} 张，失败 {1} 张，未处理 {2} 张", saved, failed.Count, n-saved-failed.Count);
            Status(summary + "   ·   " + folder);
            if (failed.Count > 0)
                MessageBox.Show(Window, summary + "\n\n" + String.Join("\n", failed.GetRange(0, Math.Min(failed.Count, 6))) +
                    (failed.Count>6 ? "\n…仅显示前 6 项。" : ""), "批量上色", MessageBoxButton.OK, MessageBoxImage.Warning);
        }

        internal static string Explain(Exception e)
        {
            if (e is DllNotFoundException || e is BadImageFormatException)
                return "无法加载推理组件。请确认已完整解压程序，并安装了 Microsoft Visual C++ 2015–2022 x64 运行库。";
            if (e is OutOfMemoryException) return "可用内存不足。请关闭其他程序，或先缩小这张照片。";
            if (e is UnauthorizedAccessException) return "没有访问该文件或文件夹的权限，请换一个位置。";
            return e.Message;
        }

        private void Error(Exception ex)
        {
            string message = Explain(ex);
            Status(message);
            MessageBox.Show(Window, message, "拾色", MessageBoxButton.OK, MessageBoxImage.Warning);
        }

        public void Dispose() { update.Stop(); engine.Dispose(); }
    }
}
