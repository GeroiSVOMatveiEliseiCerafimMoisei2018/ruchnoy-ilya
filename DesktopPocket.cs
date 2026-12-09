using System;
using System.Collections.Generic;
using System.Drawing;
using System.IO;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Text;
using System.Web.Script.Serialization;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;

namespace RuchnoyIlya
{
    public class DesktopIconTarget
    {
        public int Index { get; set; }
        public string Name { get; set; }
        public Rect BoundsDip { get; set; }
        public Rect BoundsPx { get; set; }
        public int OrigX { get; set; }
        public int OrigY { get; set; }
    }

    public class PocketedIconEntry
    {
        public int Index { get; set; }
        public string IconName { get; set; }
        public int OrigX { get; set; }
        public int OrigY { get; set; }
        [ScriptIgnore]
        public BitmapSource Thumbnail { get; set; }
    }

    public class PocketedWindowEntry
    {
        public IntPtr Handle { get; set; }
        public string Title { get; set; }
        public Rect BoundsDip { get; set; }
        public bool WasMaximized { get; set; }
        public BitmapSource Thumbnail { get; set; }
    }

    public static class DesktopShellHelper
    {
        public static bool IsAutoArrangeActive()
        {
            IntPtr lv = DesktopIconReader.FindDesktopListView();
            if (DesktopIconReader.IsAutoArrangeEnabled(lv))
                return true;

            try
            {
                Type swType = Type.GetTypeFromCLSID(new Guid("9BA05972-F6A8-11CF-A442-00A0C90A8F39"));
                if (swType != null)
                {
                    object sw = Activator.CreateInstance(swType);
                    object[] args = new object[] { Type.Missing, Type.Missing, 8, 0, 1 };
                    var pm = new ParameterModifier(5);
                    pm[3] = true;
                    object disp = sw.GetType().InvokeMember("FindWindowSW", BindingFlags.InvokeMethod, null, sw, args, new[] { pm }, null, null);
                    if (disp != null)
                    {
                        object doc = disp.GetType().InvokeMember("Document", BindingFlags.GetProperty, null, disp, null);
                        if (doc != null)
                        {
                            object flagsObj = doc.GetType().InvokeMember("FolderFlags", BindingFlags.GetProperty, null, doc, null);
                            int flags = Convert.ToInt32(flagsObj);
                            if ((flags & 1) != 0) // FWF_AUTOARRANGE
                                return true;
                        }
                    }
                }
            }
            catch { }

            return false;
        }

        public static List<DesktopIconTarget> GetStealableIcons(Visual visual, out bool autoArrangeOn, out string diagReason)
        {
            autoArrangeOn = IsAutoArrangeActive();
            var targets = new List<DesktopIconTarget>();

            List<DesktopIconInfo> icons = DesktopIconReader.GetDesktopIcons(visual, out diagReason);
            foreach (var ic in icons)
            {
                targets.Add(new DesktopIconTarget
                {
                    Index = ic.Index,
                    Name = ic.Name,
                    BoundsDip = ic.BoundsDip,
                    BoundsPx = ic.BoundsPx,
                    OrigX = ic.ListX,
                    OrigY = ic.ListY
                });
            }

            return targets;
        }

        public static bool MoveIcon(int indexHint, string iconName, int x, int y)
        {
            return DesktopIconReader.MoveIconByIndexOrName(indexHint, iconName, x, y);
        }

        public static BitmapSource CaptureIconBitmap(Rect boundsPx)
        {
            try
            {
                int w = Math.Max(16, Math.Min(128, (int)Math.Round(boundsPx.Width)));
                int h = Math.Max(16, Math.Min(128, (int)Math.Round(boundsPx.Height)));
                int x = (int)Math.Round(boundsPx.Left);
                int y = (int)Math.Round(boundsPx.Top);

                using (var bmp = new Bitmap(w, h, System.Drawing.Imaging.PixelFormat.Format32bppArgb))
                using (var g = Graphics.FromImage(bmp))
                {
                    g.CopyFromScreen(x, y, 0, 0, new System.Drawing.Size(w, h));
                    IntPtr hBmp = bmp.GetHbitmap();
                    try
                    {
                        var src = Imaging.CreateBitmapSourceFromHBitmap(
                            hBmp, IntPtr.Zero, Int32Rect.Empty, BitmapSizeOptions.FromEmptyOptions());
                        src.Freeze();
                        return src;
                    }
                    finally
                    {
                        DeleteObject(hBmp);
                    }
                }
            }
            catch
            {
                return null;
            }
        }

        [DllImport("gdi32.dll")]
        private static extern bool DeleteObject(IntPtr hObject);

        [DllImport("user32.dll")]
        private static extern bool IsWindow(IntPtr hWnd);

        [DllImport("user32.dll")]
        private static extern bool IsIconic(IntPtr hWnd);

        [DllImport("user32.dll")]
        private static extern bool IsZoomed(IntPtr hWnd);

        [DllImport("user32.dll")]
        private static extern bool ShowWindow(IntPtr hWnd, int nCmdShow);

        [DllImport("user32.dll")]
        private static extern bool SetForegroundWindow(IntPtr hWnd);

        private const int SW_MINIMIZE = 6;
        private const int SW_SHOWMAXIMIZED = 3;
        private const int SW_RESTORE = 9;

        public static BitmapSource CaptureWindowThumbnail(Rect boundsPx)
        {
            try
            {
                int srcW = Math.Max(64, (int)Math.Round(boundsPx.Width));
                int srcH = Math.Max(48, (int)Math.Round(boundsPx.Height));
                int x = (int)Math.Round(boundsPx.Left);
                int y = (int)Math.Round(boundsPx.Top);

                using (var full = new Bitmap(srcW, srcH, System.Drawing.Imaging.PixelFormat.Format32bppArgb))
                using (var gFull = Graphics.FromImage(full))
                {
                    gFull.CopyFromScreen(x, y, 0, 0, new System.Drawing.Size(srcW, srcH));
                    using (var thumb = new Bitmap(64, 48, System.Drawing.Imaging.PixelFormat.Format32bppArgb))
                    using (var gThumb = Graphics.FromImage(thumb))
                    {
                        gThumb.InterpolationMode = System.Drawing.Drawing2D.InterpolationMode.HighQualityBicubic;
                        gThumb.DrawImage(full, new Rectangle(0, 0, 64, 48));
                        IntPtr hBmp = thumb.GetHbitmap();
                        try
                        {
                            var src = Imaging.CreateBitmapSourceFromHBitmap(
                                hBmp, IntPtr.Zero, Int32Rect.Empty, BitmapSizeOptions.FromEmptyOptions());
                            src.Freeze();
                            return src;
                        }
                        finally
                        {
                            DeleteObject(hBmp);
                        }
                    }
                }
            }
            catch
            {
                return null;
            }
        }

        public static bool MinimizeWindowToPocket(IntPtr hWnd, out bool wasMaximized)
        {
            wasMaximized = false;
            if (hWnd == IntPtr.Zero || !IsWindow(hWnd) || IsIconic(hWnd))
                return false;
            wasMaximized = IsZoomed(hWnd);
            return ShowWindow(hWnd, SW_MINIMIZE);
        }

        public static bool RestoreWindowFromPocket(IntPtr hWnd, bool wasMaximized)
        {
            if (hWnd == IntPtr.Zero || !IsWindow(hWnd))
                return false;
            if (IsIconic(hWnd))
                ShowWindow(hWnd, wasMaximized ? SW_SHOWMAXIMIZED : SW_RESTORE);
            SetForegroundWindow(hWnd);
            return true;
        }
    }

    public class FlyingIconWindow : Window
    {
        private readonly double _startX;
        private readonly double _startY;
        private readonly double _endX;
        private readonly double _endY;
        private readonly double _startScale;
        private readonly double _endScale;
        private readonly ScaleTransform _scale;
        private readonly DispatcherTimer _timer;
        private DateTime _startTime;
        private const double DurationSec = 0.36;

        public FlyingIconWindow(BitmapSource iconBmp, double startCenterX, double startCenterY, double endCenterX, double endCenterY, bool shrinkIntoPocket)
        {
            WindowStyle = WindowStyle.None;
            AllowsTransparency = true;
            Background = null;
            ShowInTaskbar = false;
            Topmost = true;
            IsHitTestVisible = false;
            Width = 52;
            Height = 52;

            _startX = startCenterX - 26;
            _startY = startCenterY - 26;
            _endX = endCenterX - 26;
            _endY = endCenterY - 26;
            _startScale = shrinkIntoPocket ? 1.0 : 0.35;
            _endScale = shrinkIntoPocket ? 0.25 : 1.0;

            _scale = new ScaleTransform(_startScale, _startScale);
            var img = new System.Windows.Controls.Image
            {
                Source = iconBmp,
                Width = 44,
                Height = 44,
                RenderTransformOrigin = new System.Windows.Point(0.5, 0.5),
                RenderTransform = _scale
            };
            Content = img;

            Left = _startX;
            Top = _startY;
            _startTime = DateTime.UtcNow;

            _timer = new DispatcherTimer(DispatcherPriority.Render);
            _timer.Interval = TimeSpan.FromMilliseconds(16);
            _timer.Tick += OnTick;
            _timer.Start();
        }

        private void OnTick(object sender, EventArgs e)
        {
            double p = (DateTime.UtcNow - _startTime).TotalSeconds / DurationSec;
            if (p >= 1.0)
            {
                _timer.Stop();
                Close();
                return;
            }

            double arc = 4.0 * p * (1.0 - p);
            Left = _startX + (_endX - _startX) * p;
            Top = _startY + (_endY - _startY) * p - 45.0 * arc;
            double sc = _startScale + (_endScale - _startScale) * p;
            _scale.ScaleX = sc;
            _scale.ScaleY = sc;
            Opacity = (_endScale < _startScale && p > 0.75) ? (1.0 - (p - 0.75) / 0.25) : 1.0;
        }
    }

    public static class PocketBackupStore
    {
        private static string GetBackupPath()
        {
            string dir = Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
                "RuchnoyIlya");
            Directory.CreateDirectory(dir);
            return Path.Combine(dir, "pocket_backup.json");
        }

        public static void Save(List<PocketedIconEntry> items)
        {
            try
            {
                string path = GetBackupPath();
                if (items == null || items.Count == 0)
                {
                    if (File.Exists(path)) File.Delete(path);
                    return;
                }
                var ser = new JavaScriptSerializer();
                File.WriteAllText(path, ser.Serialize(items), Encoding.UTF8);
            }
            catch { }
        }

        public static List<PocketedIconEntry> LoadAndClear()
        {
            try
            {
                string path = GetBackupPath();
                if (!File.Exists(path)) return new List<PocketedIconEntry>();
                string json = File.ReadAllText(path, Encoding.UTF8);
                File.Delete(path);
                var ser = new JavaScriptSerializer();
                return ser.Deserialize<List<PocketedIconEntry>>(json) ?? new List<PocketedIconEntry>();
            }
            catch
            {
                return new List<PocketedIconEntry>();
            }
        }
    }

    public class FartCloudWindow : Window
    {
        private readonly double _startX;
        private readonly double _startY;
        private readonly double _dirX;
        private readonly ScaleTransform _scale;
        private readonly DispatcherTimer _timer;
        private readonly DateTime _startTime;
        private const double DurationSec = 0.65;

        public FartCloudWindow(double startCenterX, double startCenterY, double dirSign, double petScale)
        {
            WindowStyle = WindowStyle.None;
            AllowsTransparency = true;
            Background = null;
            ShowInTaskbar = false;
            Topmost = true;
            IsHitTestVisible = false;
            Width = 130;
            Height = 96;

            double s = Math.Max(0.7, Math.Min(1.6, petScale / 0.42));
            _startX = startCenterX - Width * 0.5;
            _startY = startCenterY - Height * 0.5;
            _dirX = dirSign * 42.0 * s;

            var canvas = new System.Windows.Controls.Canvas { Width = 130, Height = 96, RenderTransformOrigin = new System.Windows.Point(0.5, 0.5) };
            _scale = new ScaleTransform(0.45 * s, 0.45 * s);
            canvas.RenderTransform = _scale;

            var fillMain = new SolidColorBrush(System.Windows.Media.Color.FromArgb(215, 148, 219, 92));
            var fillLight = new SolidColorBrush(System.Windows.Media.Color.FromArgb(200, 184, 236, 114));
            var stroke = new SolidColorBrush(System.Windows.Media.Color.FromArgb(185, 89, 152, 52));

            AddPuff(canvas, 34, 34, 36, 30, fillMain, stroke);
            AddPuff(canvas, 56, 26, 40, 34, fillLight, stroke);
            AddPuff(canvas, 70, 42, 30, 26, fillMain, stroke);
            AddPuff(canvas, 46, 48, 28, 24, fillLight, stroke);

            var label = new System.Windows.Controls.TextBlock
            {
                Text = "ПШШ!",
                FontSize = 13,
                FontWeight = FontWeights.ExtraBold,
                Foreground = new SolidColorBrush(System.Windows.Media.Color.FromRgb(47, 94, 24))
            };
            System.Windows.Controls.Canvas.SetLeft(label, 48);
            System.Windows.Controls.Canvas.SetTop(label, 35);
            canvas.Children.Add(label);

            Content = canvas;
            Left = _startX;
            Top = _startY;
            _startTime = DateTime.UtcNow;

            _timer = new DispatcherTimer(DispatcherPriority.Render);
            _timer.Interval = TimeSpan.FromMilliseconds(16);
            _timer.Tick += OnTick;
            _timer.Start();
        }

        private static void AddPuff(System.Windows.Controls.Canvas canvas, double left, double top, double w, double h, System.Windows.Media.Brush fill, System.Windows.Media.Brush stroke)
        {
            var e = new System.Windows.Shapes.Ellipse
            {
                Width = w,
                Height = h,
                Fill = fill,
                Stroke = stroke,
                StrokeThickness = 1.6
            };
            System.Windows.Controls.Canvas.SetLeft(e, left);
            System.Windows.Controls.Canvas.SetTop(e, top);
            canvas.Children.Add(e);
        }

        private void OnTick(object sender, EventArgs e)
        {
            double p = (DateTime.UtcNow - _startTime).TotalSeconds / DurationSec;
            if (p >= 1.0)
            {
                _timer.Stop();
                Close();
                return;
            }
            double ease = 1.0 - Math.Pow(1.0 - p, 2.0);
            Left = _startX + _dirX * ease;
            Top = _startY - 26.0 * p;
            double k = 0.55 + 0.85 * ease;
            _scale.ScaleX = k;
            _scale.ScaleY = k;
            Opacity = p < 0.35 ? 1.0 : Math.Max(0.0, 1.0 - (p - 0.35) / 0.65);
        }
    }

    public class ClapBurstWindow : Window
    {
        private readonly ScaleTransform _scale;
        private readonly DispatcherTimer _timer;
        private readonly DateTime _startTime;
        private readonly double _baseTop;
        private const double DurationSec = 0.58;

        public ClapBurstWindow(double centerX, double centerY, double petScale)
        {
            WindowStyle = WindowStyle.None;
            AllowsTransparency = true;
            Background = null;
            ShowInTaskbar = false;
            Topmost = true;
            IsHitTestVisible = false;
            Width = 140;
            Height = 96;

            double s = Math.Max(0.75, Math.Min(1.5, petScale / 0.42));
            Left = centerX - Width * 0.5;
            _baseTop = centerY - Height * 0.5;
            Top = _baseTop;

            var grid = new System.Windows.Controls.Grid { Width = 140, Height = 96, RenderTransformOrigin = new System.Windows.Point(0.5, 0.5) };
            _scale = new ScaleTransform(0.35 * s, 0.35 * s);
            grid.RenderTransform = _scale;

            var pts = new PointCollection();
            int spikes = 10;
            for (int i = 0; i < spikes * 2; i++)
            {
                double ang = (Math.PI * i) / spikes;
                double rx = (i % 2 == 0) ? 58 : 34;
                double ry = (i % 2 == 0) ? 38 : 22;
                pts.Add(new System.Windows.Point(70 + Math.Cos(ang) * rx, 48 + Math.Sin(ang) * ry));
            }
            var star = new System.Windows.Shapes.Polygon
            {
                Points = pts,
                Fill = new SolidColorBrush(System.Windows.Media.Color.FromArgb(240, 255, 224, 92)),
                Stroke = new SolidColorBrush(System.Windows.Media.Color.FromRgb(230, 118, 22)),
                StrokeThickness = 2.5
            };
            grid.Children.Add(star);

            var txt = new System.Windows.Controls.TextBlock
            {
                Text = "ХЛОП!",
                FontSize = 17,
                FontWeight = FontWeights.Black,
                Foreground = new SolidColorBrush(System.Windows.Media.Color.FromRgb(168, 42, 12)),
                HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Center
            };
            grid.Children.Add(txt);

            Content = grid;
            _startTime = DateTime.UtcNow;

            _timer = new DispatcherTimer(DispatcherPriority.Render);
            _timer.Interval = TimeSpan.FromMilliseconds(16);
            _timer.Tick += OnTick;
            _timer.Start();
        }

        private void OnTick(object sender, EventArgs e)
        {
            double p = (DateTime.UtcNow - _startTime).TotalSeconds / DurationSec;
            if (p >= 1.0)
            {
                _timer.Stop();
                Close();
                return;
            }
            double k = p < 0.25 ? (0.4 + p * 3.2) : (1.2 - (p - 0.25) * 0.2);
            _scale.ScaleX = k;
            _scale.ScaleY = k;
            Top = _baseTop - p * 18.0;
            Opacity = p < 0.45 ? 1.0 : Math.Max(0.0, 1.0 - (p - 0.45) / 0.55);
        }
    }
}
