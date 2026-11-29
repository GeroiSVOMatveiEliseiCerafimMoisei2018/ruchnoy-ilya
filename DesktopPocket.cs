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
}
