using System;
using System.Collections.Generic;
using System.IO;
using System.Media;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Media.Effects;
using System.Windows.Media.Imaging;
using System.Windows.Shapes;
using System.Windows.Threading;
using WinForms = System.Windows.Forms;
using Drawing = System.Drawing;

[assembly: AssemblyTitle("Ручной Илья")]
[assembly: AssemblyProduct("Ручной Илья")]
[assembly: AssemblyDescription("Настольный питомец Ручной Илья")]
[assembly: AssemblyVersion("1.5.0.0")]

namespace RuchnoyIlya
{
    public enum PetState
    {
        Idle,
        Walking,
        Talking,
        Thinking,
        SpeakingAi,
        Backflip,
        Parkour,
        StealingIcon,
        StealingWindow,
        Handshake,
        Paused
    }

    public enum ParkourMoveType
    {
        Leap,
        SpeedVault,
        Frontflip
    }

    public enum ParkourPhase
    {
        SprintToLaunch,
        Crouch,
        Airborne,
        Landing,
        PerchIdle
    }

    public class ParkourTarget
    {
        public double FeetX { get; set; }
        public double FeetY { get; set; }
        public ParkourMoveType MoveType { get; set; }
        public bool IsIconPerch { get; set; }
    }

    public class PhraseEntry
    {
        public string Text { get; set; }
        public string ResourceName { get; set; }
        public double DurationSeconds { get; set; }
        public byte[] AudioBytes { get; set; }
    }

    public class DesktopIconInfo
    {
        public int Index { get; set; }
        public string Name { get; set; }
        public Rect BoundsDip { get; set; }
        public Rect BoundsPx { get; set; }
        public int ListX { get; set; }
        public int ListY { get; set; }
    }

    public static class DesktopIconReader
    {
        [StructLayout(LayoutKind.Sequential)]
        private struct POINT
        {
            public int X;
            public int Y;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct LVITEM64
        {
            public uint mask;
            public int iItem;
            public int iSubItem;
            public uint state;
            public uint stateMask;
            public IntPtr pszText;
            public int cchTextMax;
            public int iImage;
            public IntPtr lParam;
        }

        private delegate bool EnumWindowsProc(IntPtr hWnd, IntPtr lParam);

        [DllImport("user32.dll", SetLastError = true)]
        private static extern IntPtr FindWindow(string lpClassName, string lpWindowName);

        [DllImport("user32.dll", SetLastError = true)]
        private static extern IntPtr FindWindowEx(IntPtr hwndParent, IntPtr hwndChildAfter, string lpszClass, string lpszWindow);

        [DllImport("user32.dll")]
        private static extern bool EnumWindows(EnumWindowsProc lpEnumFunc, IntPtr lParam);

        [DllImport("user32.dll")]
        private static extern bool EnumChildWindows(IntPtr hWndParent, EnumWindowsProc lpEnumFunc, IntPtr lParam);

        [DllImport("user32.dll", CharSet = CharSet.Auto)]
        private static extern int GetClassName(IntPtr hWnd, StringBuilder lpClassName, int nMaxCount);

        [DllImport("user32.dll")]
        private static extern IntPtr SendMessage(IntPtr hWnd, uint Msg, IntPtr wParam, IntPtr lParam);

        [DllImport("user32.dll")]
        private static extern uint GetWindowThreadProcessId(IntPtr hWnd, out uint lpdwProcessId);

        [DllImport("user32.dll")]
        private static extern bool ClientToScreen(IntPtr hWnd, ref POINT lpPoint);

        [DllImport("user32.dll")]
        private static extern int GetWindowLong(IntPtr hWnd, int nIndex);

        [DllImport("user32.dll")]
        private static extern bool InvalidateRect(IntPtr hWnd, IntPtr lpRect, bool bErase);

        [DllImport("user32.dll")]
        private static extern bool UpdateWindow(IntPtr hWnd);

        [DllImport("kernel32.dll")]
        private static extern IntPtr OpenProcess(uint dwDesiredAccess, bool bInheritHandle, uint dwProcessId);

        [DllImport("kernel32.dll")]
        private static extern bool CloseHandle(IntPtr hObject);

        [DllImport("kernel32.dll")]
        private static extern IntPtr VirtualAllocEx(IntPtr hProcess, IntPtr lpAddress, uint dwSize, uint flAllocationType, uint flProtect);

        [DllImport("kernel32.dll")]
        private static extern bool VirtualFreeEx(IntPtr hProcess, IntPtr lpAddress, uint dwSize, uint dwFreeType);

        [DllImport("kernel32.dll")]
        private static extern bool WriteProcessMemory(IntPtr hProcess, IntPtr lpBaseAddress, byte[] lpBuffer, uint nSize, out int lpNumberOfBytesWritten);

        [DllImport("kernel32.dll")]
        private static extern bool ReadProcessMemory(IntPtr hProcess, IntPtr lpBaseAddress, byte[] lpBuffer, uint nSize, out int lpNumberOfBytesRead);

        private const int GWL_STYLE = -16;
        private const int LVS_AUTOARRANGE = 0x0100;
        private const uint LVM_GETITEMCOUNT = 0x1004;
        private const uint LVM_GETITEMRECT = 0x100E;
        private const uint LVM_SETITEMPOSITION = 0x100F;
        private const uint LVM_GETITEMPOSITION = 0x1010;
        private const uint LVM_SETITEMPOSITION32 = 0x1031;
        private const uint LVM_GETITEMTEXTW = 0x1073;
        private const int LVIR_ICON = 1;
        private const uint PROCESS_VM_FLAGS = 0x0008 | 0x0010 | 0x0020;

        private static string GetWinClass(IntPtr hWnd)
        {
            var sb = new StringBuilder(128);
            GetClassName(hWnd, sb, sb.Capacity);
            return sb.ToString();
        }

        private static IntPtr FindListViewInside(IntPtr parent)
        {
            if (parent == IntPtr.Zero) return IntPtr.Zero;
            IntPtr found = IntPtr.Zero;
            EnumChildWindows(parent, (child, _) =>
            {
                if (GetWinClass(child) == "SysListView32")
                {
                    found = child;
                    return false;
                }
                return true;
            }, IntPtr.Zero);
            return found;
        }

        public static IntPtr FindDesktopListView()
        {
            IntPtr progman = FindWindow("Progman", null);
            IntPtr lv = FindListViewInside(progman);
            if (lv != IntPtr.Zero) return lv;

            EnumWindows((top, _) =>
            {
                string cls = GetWinClass(top);
                if (cls == "WorkerW" || cls == "Progman")
                {
                    IntPtr defView = IntPtr.Zero;
                    EnumChildWindows(top, (child, __) =>
                    {
                        if (GetWinClass(child) == "SHELLDLL_DefView")
                        {
                            defView = child;
                            return false;
                        }
                        return true;
                    }, IntPtr.Zero);

                    if (defView != IntPtr.Zero)
                    {
                        lv = FindListViewInside(defView);
                        if (lv != IntPtr.Zero) return false;
                    }
                }
                return true;
            }, IntPtr.Zero);

            if (lv != IntPtr.Zero) return lv;

            try
            {
                Type swType = Type.GetTypeFromCLSID(new Guid("9BA05972-F6A8-11CF-A442-00A0C90A8F39"));
                if (swType != null)
                {
                    object sw = Activator.CreateInstance(swType);
                    object[] args = new object[] { Type.Missing, Type.Missing, 8, 0, 1 };
                    var pm = new ParameterModifier(5);
                    pm[3] = true;
                    sw.GetType().InvokeMember("FindWindowSW", BindingFlags.InvokeMethod, null, sw, args, new[] { pm }, null, null);
                    int shellHwnd = Convert.ToInt32(args[3]);
                    if (shellHwnd != 0)
                        lv = FindListViewInside((IntPtr)shellHwnd);
                }
            }
            catch { }

            return lv;
        }

        public static bool IsAutoArrangeEnabled(IntPtr lv)
        {
            if (lv == IntPtr.Zero) return false;
            int style = GetWindowLong(lv, GWL_STYLE);
            return (style & LVS_AUTOARRANGE) != 0;
        }

        public static List<DesktopIconInfo> GetDesktopIcons(Visual visual, out string diagReason)
        {
            diagReason = null;
            var result = new List<DesktopIconInfo>();

            try
            {
                IntPtr lv = FindDesktopListView();
                if (lv == IntPtr.Zero)
                {
                    diagReason = "Не найдено окно рабочего стола (SysListView32).";
                    return result;
                }

                int count = (int)SendMessage(lv, LVM_GETITEMCOUNT, IntPtr.Zero, IntPtr.Zero);
                if (count <= 0)
                {
                    diagReason = "На рабочем столе сейчас 0 значков.";
                    return result;
                }

                uint pid;
                GetWindowThreadProcessId(lv, out pid);
                IntPtr hProc = OpenProcess(PROCESS_VM_FLAGS, false, pid);
                if (hProc == IntPtr.Zero)
                {
                    diagReason = "Нет доступа к процессу Explorer (" + Marshal.GetLastWin32Error() + ").";
                    return result;
                }

                // 4096-byte remote buffer: [0..15]=RECT, [16..23]=POINT, [64..191]=LVITEM, [256..1023]=text buffer
                IntPtr remoteMem = VirtualAllocEx(hProc, IntPtr.Zero, 4096, 0x1000 | 0x2000, 0x04);
                if (remoteMem == IntPtr.Zero)
                {
                    CloseHandle(hProc);
                    diagReason = "Не удалось выделить память в Explorer.";
                    return result;
                }

                Matrix fromDevice = Matrix.Identity;
                var src = PresentationSource.FromVisual(visual);
                if (src != null && src.CompositionTarget != null)
                    fromDevice = src.CompositionTarget.TransformFromDevice;

                POINT origin = new POINT { X = 0, Y = 0 };
                ClientToScreen(lv, ref origin);
                Rect workArea = SystemParameters.WorkArea;

                try
                {
                    int limit = Math.Min(count, 160);
                    byte[] rectIn = new byte[16];
                    byte[] rectOut = new byte[16];
                    byte[] ptOut = new byte[8];
                    byte[] textBuf = new byte[512];
                    int lvItemSize = Marshal.SizeOf(typeof(LVITEM64));
                    byte[] lvItemBytes = new byte[lvItemSize];

                    IntPtr remoteRect = remoteMem;
                    IntPtr remotePt = IntPtr.Add(remoteMem, 16);
                    IntPtr remoteLvItem = IntPtr.Add(remoteMem, 64);
                    IntPtr remoteText = IntPtr.Add(remoteMem, 256);

                    for (int i = 0; i < limit; i++)
                    {
                        Array.Clear(rectIn, 0, 16);
                        BitConverter.GetBytes(LVIR_ICON).CopyTo(rectIn, 0);

                        int written;
                        if (!WriteProcessMemory(hProc, remoteRect, rectIn, 16, out written))
                            continue;

                        if (SendMessage(lv, LVM_GETITEMRECT, (IntPtr)i, remoteRect) == IntPtr.Zero)
                            continue;

                        int read;
                        if (!ReadProcessMemory(hProc, remoteRect, rectOut, 16, out read))
                            continue;

                        int posX = 0, posY = 0;
                        if (SendMessage(lv, LVM_GETITEMPOSITION, (IntPtr)i, remotePt) != IntPtr.Zero &&
                            ReadProcessMemory(hProc, remotePt, ptOut, 8, out read))
                        {
                            posX = BitConverter.ToInt32(ptOut, 0);
                            posY = BitConverter.ToInt32(ptOut, 4);
                        }
                        else
                        {
                            posX = BitConverter.ToInt32(rectOut, 0);
                            posY = BitConverter.ToInt32(rectOut, 4);
                        }

                        // Skip already hidden/offscreen icons
                        if (posX > 5000 || posY > 5000 || posX < -2000 || posY < -2000)
                            continue;

                        // Read icon name via LVM_GETITEMTEXTW
                        string iconName = "Icon_" + i;
                        var lvi = new LVITEM64
                        {
                            mask = 0x0001,
                            iItem = i,
                            iSubItem = 0,
                            pszText = remoteText,
                            cchTextMax = 250
                        };
                        IntPtr pLocal = Marshal.AllocHGlobal(lvItemSize);
                        try
                        {
                            Marshal.StructureToPtr(lvi, pLocal, false);
                            Marshal.Copy(pLocal, lvItemBytes, 0, lvItemSize);
                        }
                        finally { Marshal.FreeHGlobal(pLocal); }

                        if (WriteProcessMemory(hProc, remoteLvItem, lvItemBytes, (uint)lvItemSize, out written))
                        {
                            int chars = (int)SendMessage(lv, LVM_GETITEMTEXTW, (IntPtr)i, remoteLvItem);
                            if (chars > 0 && ReadProcessMemory(hProc, remoteText, textBuf, (uint)Math.Min(500, chars * 2), out read))
                            {
                                string parsed = Encoding.Unicode.GetString(textBuf, 0, Math.Min(read, chars * 2)).TrimEnd('\0');
                                if (!string.IsNullOrWhiteSpace(parsed))
                                    iconName = parsed;
                            }
                        }

                        int lPx = BitConverter.ToInt32(rectOut, 0) + origin.X;
                        int tPx = BitConverter.ToInt32(rectOut, 4) + origin.Y;
                        int rPx = BitConverter.ToInt32(rectOut, 8) + origin.X;
                        int bPx = BitConverter.ToInt32(rectOut, 12) + origin.Y;

                        Point tl = fromDevice.Transform(new Point(lPx, tPx));
                        Point br = fromDevice.Transform(new Point(rPx, bPx));

                        double w = br.X - tl.X;
                        double h = br.Y - tl.Y;
                        if (w >= 12 && h >= 12 && tl.X >= workArea.Left - 24 && br.X <= workArea.Right + 24
                            && tl.Y >= workArea.Top - 12 && br.Y <= workArea.Bottom + 12)
                        {
                            result.Add(new DesktopIconInfo
                            {
                                Index = i,
                                Name = iconName,
                                BoundsDip = new Rect(tl.X, tl.Y, w, h),
                                BoundsPx = new Rect(lPx, tPx, rPx - lPx, bPx - tPx),
                                ListX = posX,
                                ListY = posY
                            });
                        }
                    }
                }
                finally
                {
                    VirtualFreeEx(hProc, remoteMem, 0, 0x8000);
                    CloseHandle(hProc);
                }
            }
            catch (Exception ex)
            {
                diagReason = "Ошибка чтения иконок: " + ex.Message;
            }

            if (result.Count == 0 && string.IsNullOrEmpty(diagReason))
                diagReason = "Видимых иконок в области экрана не найдено.";

            return result;
        }

        public static List<Rect> GetDesktopIconRects(Visual visual)
        {
            string unused;
            var icons = GetDesktopIcons(visual, out unused);
            var rects = new List<Rect>(icons.Count);
            foreach (var ic in icons) rects.Add(ic.BoundsDip);
            return rects;
        }

        public static bool MoveIconByIndexOrName(int indexHint, string iconName, int targetX, int targetY)
        {
            IntPtr lv = FindDesktopListView();
            if (lv == IntPtr.Zero) return false;

            int count = (int)SendMessage(lv, LVM_GETITEMCOUNT, IntPtr.Zero, IntPtr.Zero);
            if (count <= 0) return false;

            uint pid;
            GetWindowThreadProcessId(lv, out pid);
            IntPtr hProc = OpenProcess(PROCESS_VM_FLAGS, false, pid);
            if (hProc == IntPtr.Zero) return false;

            IntPtr remoteMem = VirtualAllocEx(hProc, IntPtr.Zero, 1024, 0x1000 | 0x2000, 0x04);
            if (remoteMem == IntPtr.Zero) { CloseHandle(hProc); return false; }

            try
            {
                int targetIndex = (indexHint >= 0 && indexHint < count) ? indexHint : -1;

                // Verify or search by name if needed
                if (!string.IsNullOrEmpty(iconName))
                {
                    int lvItemSize = Marshal.SizeOf(typeof(LVITEM64));
                    byte[] lvItemBytes = new byte[lvItemSize];
                    byte[] textBuf = new byte[512];
                    IntPtr remoteLvItem = IntPtr.Add(remoteMem, 64);
                    IntPtr remoteText = IntPtr.Add(remoteMem, 256);

                    Func<int, string> readName = (idx) =>
                    {
                        var lvi = new LVITEM64 { mask = 0x0001, iItem = idx, iSubItem = 0, pszText = remoteText, cchTextMax = 250 };
                        IntPtr pLocal = Marshal.AllocHGlobal(lvItemSize);
                        try { Marshal.StructureToPtr(lvi, pLocal, false); Marshal.Copy(pLocal, lvItemBytes, 0, lvItemSize); }
                        finally { Marshal.FreeHGlobal(pLocal); }
                        int w;
                        if (WriteProcessMemory(hProc, remoteLvItem, lvItemBytes, (uint)lvItemSize, out w))
                        {
                            int chars = (int)SendMessage(lv, LVM_GETITEMTEXTW, (IntPtr)idx, remoteLvItem);
                            int r;
                            if (chars > 0 && ReadProcessMemory(hProc, remoteText, textBuf, (uint)Math.Min(500, chars * 2), out r))
                                return Encoding.Unicode.GetString(textBuf, 0, Math.Min(r, chars * 2)).TrimEnd('\0');
                        }
                        return null;
                    };

                    if (targetIndex < 0 || readName(targetIndex) != iconName)
                    {
                        targetIndex = -1;
                        for (int i = 0; i < Math.Min(count, 200); i++)
                        {
                            if (readName(i) == iconName) { targetIndex = i; break; }
                        }
                    }
                }

                if (targetIndex < 0) return false;

                byte[] ptBytes = new byte[8];
                BitConverter.GetBytes(targetX).CopyTo(ptBytes, 0);
                BitConverter.GetBytes(targetY).CopyTo(ptBytes, 4);
                int written;
                WriteProcessMemory(hProc, remoteMem, ptBytes, 8, out written);

                SendMessage(lv, LVM_SETITEMPOSITION32, (IntPtr)targetIndex, remoteMem);

                // Verify if position changed; fallback to LVM_SETITEMPOSITION if needed
                byte[] checkPt = new byte[8];
                int readBytes;
                if (SendMessage(lv, LVM_GETITEMPOSITION, (IntPtr)targetIndex, remoteMem) != IntPtr.Zero &&
                    ReadProcessMemory(hProc, remoteMem, checkPt, 8, out readBytes))
                {
                    int actualX = BitConverter.ToInt32(checkPt, 0);
                    int actualY = BitConverter.ToInt32(checkPt, 4);
                    if (Math.Abs(actualX - targetX) > 20 || Math.Abs(actualY - targetY) > 20)
                    {
                        IntPtr lp = (IntPtr)(((targetY & 0xFFFF) << 16) | (targetX & 0xFFFF));
                        SendMessage(lv, LVM_SETITEMPOSITION, (IntPtr)targetIndex, lp);
                    }
                }

                InvalidateRect(lv, IntPtr.Zero, true);
                UpdateWindow(lv);
                return true;
            }
            catch
            {
                return false;
            }
            finally
            {
                VirtualFreeEx(hProc, remoteMem, 0, 0x8000);
                CloseHandle(hProc);
            }
        }
    }

    public class PetAssets : IDisposable
    {
        public Dictionary<string, BitmapImage> Sprites { get; private set; }
        public List<PhraseEntry> Phrases { get; private set; }
        public byte[] IconBytes { get; private set; }
        public byte[] ClapSound { get; private set; }
        public byte[] BratanchikVoice { get; private set; }
        public List<byte[]> FartSounds { get; private set; }

        private SoundPlayer _soundPlayer;
        private MemoryStream _soundStream;

        public PetAssets()
        {
            Sprites = new Dictionary<string, BitmapImage>();
            Phrases = new List<PhraseEntry>();
            FartSounds = new List<byte[]>();
            LoadAll();
        }

        private static byte[] LoadEmbeddedBytes(Assembly asm, string resourceName)
        {
            using (Stream s = asm.GetManifestResourceStream(resourceName))
            {
                if (s == null)
                    throw new InvalidOperationException("Missing embedded audio: " + resourceName);
                using (var ms = new MemoryStream())
                {
                    s.CopyTo(ms);
                    return ms.ToArray();
                }
            }
        }

        private void LoadAll()
        {
            string[] spriteKeys =
            {
                "idle", "talk", "think",
                "walk_c1", "walk_p1", "walk_c2", "walk_p2",
                "bf_crouch", "bf_launch", "bf_tuck", "bf_land",
                "pk_sprint", "pk_vault", "pk_leap", "pk_land",
                "handshake"
            };
            Assembly asm = Assembly.GetExecutingAssembly();

            foreach (string key in spriteKeys)
            {
                using (Stream stream = asm.GetManifestResourceStream(key + ".png"))
                {
                    if (stream == null)
                        throw new InvalidOperationException("Missing embedded sprite: " + key + ".png");

                    var bmp = new BitmapImage();
                    bmp.BeginInit();
                    bmp.CacheOption = BitmapCacheOption.OnLoad;
                    bmp.StreamSource = stream;
                    bmp.EndInit();
                    bmp.Freeze();
                    Sprites[key] = bmp;
                }
            }

            var phraseDefs = new[]
            {
                new PhraseEntry { Text = "я илья крутой чел", ResourceName = "ilya_voice.wav", DurationSeconds = 2.8 },
                new PhraseEntry { Text = "коч братан", ResourceName = "phrase_koch.wav", DurationSeconds = 2.5 },
                new PhraseEntry { Text = "голда", ResourceName = "phrase_golda.wav", DurationSeconds = 2.2 },
                new PhraseEntry { Text = "не спрашивай почему, короче", ResourceName = "phrase_kruzhok.wav", DurationSeconds = 3.0 },
                new PhraseEntry { Text = "ну вот, вот и вот", ResourceName = "phrase_kruzhok2.wav", DurationSeconds = 2.8 }
            };

            foreach (var def in phraseDefs)
            {
                def.AudioBytes = LoadEmbeddedBytes(asm, def.ResourceName);
                Phrases.Add(def);
            }

            ClapSound = LoadEmbeddedBytes(asm, "clap.wav");
            BratanchikVoice = LoadEmbeddedBytes(asm, "phrase_bratanchik.wav");
            FartSounds.Add(LoadEmbeddedBytes(asm, "fart1.wav"));
            FartSounds.Add(LoadEmbeddedBytes(asm, "fart2.wav"));
            FartSounds.Add(LoadEmbeddedBytes(asm, "fart3.wav"));

            using (Stream icoStream = asm.GetManifestResourceStream("ilya.ico"))
            {
                if (icoStream != null)
                {
                    using (var ms = new MemoryStream())
                    {
                        icoStream.CopyTo(ms);
                        IconBytes = ms.ToArray();
                    }
                }
            }
        }

        public Drawing.Icon CreateTrayIcon()
        {
            if (IconBytes != null && IconBytes.Length > 0)
            {
                using (var ms = new MemoryStream(IconBytes, writable: false))
                {
                    return new Drawing.Icon(ms);
                }
            }
            return Drawing.SystemIcons.Application;
        }

        public void PlayVoiceAsync(byte[] audioBytes)
        {
            try
            {
                if (_soundPlayer != null)
                {
                    _soundPlayer.Stop();
                    _soundPlayer.Dispose();
                    _soundPlayer = null;
                }
                if (_soundStream != null)
                {
                    _soundStream.Dispose();
                    _soundStream = null;
                }

                _soundStream = new MemoryStream(audioBytes, writable: false);
                _soundPlayer = new SoundPlayer(_soundStream);
                _soundPlayer.Play();
            }
            catch
            {
                // Ignore audio playback errors if audio device is unavailable
            }
        }

        public void Dispose()
        {
            if (_soundPlayer != null)
            {
                _soundPlayer.Stop();
                _soundPlayer.Dispose();
                _soundPlayer = null;
            }
            if (_soundStream != null)
            {
                _soundStream.Dispose();
                _soundStream = null;
            }
        }
    }

    public class PetManager : IDisposable
    {
        private const int MaxPets = 25;

        private readonly PetAssets _assets;
        private readonly List<IlyaWindow> _pets = new List<IlyaWindow>();
        private readonly Random _rng = new Random();
        private int _nextPetId;

        private WinForms.NotifyIcon _trayIcon;
        private WinForms.MenuItem _trayRemoveExtrasItem;
        private WinForms.MenuItem _trayReturnIconsItem;
        private WinForms.MenuItem _trayStealAutoItem;
        private WinForms.MenuItem _trayStealWinAutoItem;
        private WinForms.MenuItem _trayParkourAutoItem;
        private WinForms.MenuItem _trayBackflipAutoItem;
        private WinForms.MenuItem _trayNonstopFartItem;
        private WinForms.MenuItem _trayPauseItem;
        private WinForms.MenuItem _trayTopmostItem;
        private WinForms.MenuItem _traySizeSmallItem;
        private WinForms.MenuItem _traySizeMediumItem;
        private WinForms.MenuItem _traySizeLargeItem;

        public double ScaleFactor { get; private set; }
        public bool IsPaused { get; private set; }
        public bool AutoBackflipEnabled { get; private set; }
        public bool AutoParkourEnabled { get; private set; }
        public bool AutoStealIconsEnabled { get; private set; }
        public bool AutoStealWindowsEnabled { get; private set; }
        public bool NonstopFartMode { get; private set; }
        public bool Topmost { get; private set; }
        public int PetCount { get { return _pets.Count; } }
        public AppConfig Config { get; private set; }

        private MicRecorder _recorder;
        private volatile bool _isVoiceBusy;
        private IlyaWindow _voiceOwner;
        private bool _suppressConfigSave;
        private DispatcherTimer _managerTimer;
        private DateTime _nextNonstopFartTime = DateTime.UtcNow;
        private int _fartPetCursor;
        private readonly Dictionary<string, DateTime> _handshakeCooldowns = new Dictionary<string, DateTime>();

        public PetManager()
        {
            RestoreLeftoverPocketBackup();
            Config = AppConfig.Load();

            ScaleFactor = Config.ScaleFactor;
            IsPaused = Config.IsPaused;
            AutoBackflipEnabled = Config.AutoBackflipEnabled;
            AutoParkourEnabled = Config.AutoParkourEnabled;
            AutoStealIconsEnabled = Config.AutoStealIconsEnabled;
            AutoStealWindowsEnabled = Config.AutoStealWindowsEnabled;
            NonstopFartMode = Config.NonstopFartMode;
            Topmost = Config.Topmost;

            _assets = new PetAssets();
            BuildTrayIcon();

            _managerTimer = new DispatcherTimer();
            _managerTimer.Interval = TimeSpan.FromMilliseconds(120);
            _managerTimer.Tick += OnManagerTick;
            _managerTimer.Start();
        }

        public void SavePetSettings()
        {
            if (_suppressConfigSave || Config == null) return;
            Config.SettingsVersion = AppConfig.CurrentSettingsVersion;
            Config.ScaleFactor = ScaleFactor;
            Config.IsPaused = IsPaused;
            Config.AutoBackflipEnabled = AutoBackflipEnabled;
            Config.AutoParkourEnabled = AutoParkourEnabled;
            Config.AutoStealIconsEnabled = AutoStealIconsEnabled;
            Config.AutoStealWindowsEnabled = AutoStealWindowsEnabled;
            Config.NonstopFartMode = NonstopFartMode;
            Config.Topmost = Topmost;
            Config.PetCount = Math.Max(1, _pets.Count);
            Config.Save();
        }

        public IlyaWindow SpawnInitialPets()
        {
            _suppressConfigSave = true;
            IlyaWindow first = null;
            try
            {
                int targetCount = Math.Max(1, Math.Min(MaxPets, Config.PetCount));
                for (int i = 0; i < targetCount; i++)
                {
                    var w = SpawnIlya(null, null);
                    if (first == null) first = w;
                }
            }
            finally
            {
                _suppressConfigSave = false;
            }
            SyncMenuStates();
            return first;
        }

        private static void RestoreLeftoverPocketBackup()
        {
            var leftover = PocketBackupStore.LoadAndClear();
            foreach (var item in leftover)
            {
                try
                {
                    DesktopShellHelper.MoveIcon(item.Index, item.IconName, item.OrigX, item.OrigY);
                }
                catch { }
            }
        }

        private void BuildTrayIcon()
        {
            _trayIcon = new WinForms.NotifyIcon
            {
                Icon = _assets.CreateTrayIcon(),
                Text = "Ручной Илья",
                Visible = true
            };

            var trayMenu = new WinForms.ContextMenu();
            trayMenu.MenuItems.Add("Добавить ещё Илью", (s, e) => Dispatch(() => SpawnIlya(null, null)));
            trayMenu.MenuItems.Add("Добавить +3 Ильи", (s, e) => Dispatch(() => SpawnMultiple(3)));
            _trayRemoveExtrasItem = new WinForms.MenuItem("Убрать лишних (оставить 1)", (s, e) => Dispatch(RemoveExtraIlyas));
            trayMenu.MenuItems.Add(_trayRemoveExtrasItem);

            trayMenu.MenuItems.Add("-");
            trayMenu.MenuItems.Add("Голосовая команда (Ctrl+Alt+Space)", (s, e) => Dispatch(() => ToggleVoiceCommand(null)));
            trayMenu.MenuItems.Add("Настройки ИИ (Gemini + голос)", (s, e) => Dispatch(OpenAiSettings));
            trayMenu.MenuItems.Add("-");
            trayMenu.MenuItems.Add("Сказать случайную фразу", (s, e) => Dispatch(SayRandomFromAny));
            trayMenu.MenuItems.Add("Пукнуть", (s, e) => Dispatch(TriggerAllFart));
            trayMenu.MenuItems.Add("Поздороваться (2 Ильи)", (s, e) => Dispatch(TriggerHandshakeNow));
            trayMenu.MenuItems.Add("Запаркурить по иконкам!", (s, e) => Dispatch(TriggerAllParkour));
            trayMenu.MenuItems.Add("Сделать сальто всем!", (s, e) => Dispatch(TriggerAllBackflip));
            trayMenu.MenuItems.Add("Взять иконку в карман", (s, e) => Dispatch(TriggerStealIconAny));
            trayMenu.MenuItems.Add("Свернуть окно в карман", (s, e) => Dispatch(TriggerStealWindowAny));
            _trayReturnIconsItem = new WinForms.MenuItem("Вытряхнуть всё из кармана", (s, e) => Dispatch(ReturnAllPocketItems));
            trayMenu.MenuItems.Add(_trayReturnIconsItem);
            trayMenu.MenuItems.Add("-");

            _trayNonstopFartItem = new WinForms.MenuItem("Пукать без остановки", (s, e) => Dispatch(ToggleNonstopFartMode))
            {
                Checked = NonstopFartMode
            };
            trayMenu.MenuItems.Add(_trayNonstopFartItem);

            _trayStealAutoItem = new WinForms.MenuItem("Красть иконки сам (авто)", (s, e) => Dispatch(ToggleAutoStealAll))
            {
                Checked = AutoStealIconsEnabled
            };
            trayMenu.MenuItems.Add(_trayStealAutoItem);

            _trayStealWinAutoItem = new WinForms.MenuItem("Сворачивать окна сам (авто)", (s, e) => Dispatch(ToggleAutoStealWindowsAll))
            {
                Checked = AutoStealWindowsEnabled
            };
            trayMenu.MenuItems.Add(_trayStealWinAutoItem);

            _trayParkourAutoItem = new WinForms.MenuItem("Паркур по иконкам (авто)", (s, e) => Dispatch(ToggleAutoParkourAll))
            {
                Checked = AutoParkourEnabled
            };
            trayMenu.MenuItems.Add(_trayParkourAutoItem);

            _trayBackflipAutoItem = new WinForms.MenuItem("Сальто каждые 5 сек", (s, e) => Dispatch(ToggleAutoBackflipAll))
            {
                Checked = true
            };
            trayMenu.MenuItems.Add(_trayBackflipAutoItem);

            _trayPauseItem = new WinForms.MenuItem("Пауза (остановить ходьбу)", (s, e) => Dispatch(TogglePauseAll));
            trayMenu.MenuItems.Add(_trayPauseItem);

            var sizeSub = new WinForms.MenuItem("Размер");
            _traySizeSmallItem = new WinForms.MenuItem("Маленький", (s, e) => Dispatch(() => SetScaleAll(0.30)));
            _traySizeMediumItem = new WinForms.MenuItem("Средний", (s, e) => Dispatch(() => SetScaleAll(0.42))) { Checked = true };
            _traySizeLargeItem = new WinForms.MenuItem("Большой", (s, e) => Dispatch(() => SetScaleAll(0.58)));
            sizeSub.MenuItems.Add(_traySizeSmallItem);
            sizeSub.MenuItems.Add(_traySizeMediumItem);
            sizeSub.MenuItems.Add(_traySizeLargeItem);
            trayMenu.MenuItems.Add(sizeSub);

            _trayTopmostItem = new WinForms.MenuItem("Поверх всех окон", (s, e) => Dispatch(ToggleTopmostAll))
            {
                Checked = true
            };
            trayMenu.MenuItems.Add(_trayTopmostItem);

            trayMenu.MenuItems.Add("-");
            trayMenu.MenuItems.Add("Выход", (s, e) => Dispatch(ExitAll));

            _trayIcon.ContextMenu = trayMenu;
            _trayIcon.MouseClick += (s, e) =>
            {
                if (e.Button == WinForms.MouseButtons.Left)
                    Dispatch(SayRandomFromAny);
            };
        }

        private static void Dispatch(Action action)
        {
            if (Application.Current != null)
                Application.Current.Dispatcher.BeginInvoke(action);
        }

        public IlyaWindow SpawnIlya(double? nearX, double? nearY)
        {
            if (_pets.Count >= MaxPets)
            {
                MessageBox.Show(
                    "На экране уже " + MaxPets + " Илюх — больше не надо, чтобы рабочий стол не тормозил!",
                    "Ручной Илья",
                    MessageBoxButton.OK,
                    MessageBoxImage.Information);
                return null;
            }

            int id = ++_nextPetId;
            bool isFirst = _pets.Count == 0;
            var win = new IlyaWindow(this, _assets, id, isFirst, nearX, nearY);
            _pets.Add(win);
            win.Show();
            SavePetSettings();
            SyncMenuStates();
            return win;
        }

        public void SpawnMultiple(int count)
        {
            _suppressConfigSave = true;
            try
            {
                for (int i = 0; i < count; i++)
                {
                    if (_pets.Count >= MaxPets) break;
                    SpawnIlya(null, null);
                }
            }
            finally
            {
                _suppressConfigSave = false;
            }
            SavePetSettings();
            SyncMenuStates();
        }

        public void RemoveIlya(IlyaWindow win)
        {
            if (_pets.Count <= 1) return;
            win.RestorePocketItems(true);
            _pets.Remove(win);
            win.ClosePet();
            SyncAllPocketBackups();
            SavePetSettings();
            SyncMenuStates();
        }

        public void RemoveExtraIlyas()
        {
            while (_pets.Count > 1)
            {
                int lastIdx = _pets.Count - 1;
                var win = _pets[lastIdx];
                win.RestorePocketItems(true);
                _pets.RemoveAt(lastIdx);
                win.ClosePet();
            }
            SyncAllPocketBackups();
            SavePetSettings();
            SyncMenuStates();
        }

        public void SayRandomFromAny()
        {
            if (_pets.Count == 0) return;
            int idx = _rng.Next(_pets.Count);
            _pets[idx].SayRandomPhrase();
        }

        public void TriggerAllBackflip()
        {
            foreach (var pet in _pets)
                pet.TriggerBackflip();
        }

        public void TriggerAllParkour()
        {
            foreach (var pet in _pets)
                pet.TriggerParkour();
        }

        public void SetScaleAll(double scale)
        {
            ScaleFactor = scale;
            foreach (var pet in _pets)
                pet.ApplyScale(scale);
            SavePetSettings();
            SyncMenuStates();
        }

        public void TogglePauseAll()
        {
            IsPaused = !IsPaused;
            foreach (var pet in _pets)
                pet.SetPaused(IsPaused);
            SavePetSettings();
            SyncMenuStates();
        }

        public void ToggleAutoBackflipAll()
        {
            AutoBackflipEnabled = !AutoBackflipEnabled;
            foreach (var pet in _pets)
                pet.SetAutoBackflip(AutoBackflipEnabled);
            SavePetSettings();
            SyncMenuStates();
        }

        public void ToggleAutoParkourAll()
        {
            AutoParkourEnabled = !AutoParkourEnabled;
            foreach (var pet in _pets)
                pet.SetAutoParkour(AutoParkourEnabled);
            SavePetSettings();
            SyncMenuStates();
        }

        public void ToggleAutoStealAll()
        {
            AutoStealIconsEnabled = !AutoStealIconsEnabled;
            foreach (var pet in _pets)
                pet.SetAutoSteal(AutoStealIconsEnabled);
            SavePetSettings();
            SyncMenuStates();
        }

        public void ToggleAutoStealWindowsAll()
        {
            AutoStealWindowsEnabled = !AutoStealWindowsEnabled;
            foreach (var pet in _pets)
                pet.SetAutoStealWindows(AutoStealWindowsEnabled);
            SavePetSettings();
            SyncMenuStates();
        }

        public void TriggerStealIconAny()
        {
            if (_pets.Count == 0) return;
            _pets[0].TriggerStealIcon(true);
        }

        public void TriggerAllFart()
        {
            for (int i = 0; i < _pets.Count; i++)
                _pets[i].TriggerFart(i == 0);
        }

        public void ToggleNonstopFartMode()
        {
            SetNonstopFartMode(!NonstopFartMode);
        }

        public void SetNonstopFartMode(bool enabled)
        {
            NonstopFartMode = enabled;
            if (enabled)
                _nextNonstopFartTime = DateTime.UtcNow;
            SavePetSettings();
            SyncMenuStates();
        }

        public void TriggerHandshakeNow()
        {
            if (_pets.Count == 0) return;
            if (_pets.Count == 1)
                SpawnIlya(_pets[0].Left + 95, _pets[0].Top);
            if (_pets.Count < 2) return;

            IlyaWindow bestA = null, bestB = null;
            double bestDist = double.MaxValue;
            for (int i = 0; i < _pets.Count; i++)
            {
                if (_pets[i].IsBusyForHandshake()) continue;
                for (int j = i + 1; j < _pets.Count; j++)
                {
                    if (_pets[j].IsBusyForHandshake()) continue;
                    double dx = _pets[i].FeetXDip - _pets[j].FeetXDip;
                    double dy = _pets[i].FeetYDip - _pets[j].FeetYDip;
                    double d = dx * dx + dy * dy;
                    if (d < bestDist)
                    {
                        bestDist = d;
                        bestA = _pets[i];
                        bestB = _pets[j];
                    }
                }
            }
            if (bestA != null && bestB != null)
                StartPairHandshake(bestA, bestB);
        }

        private void OnManagerTick(object sender, EventArgs e)
        {
            DateTime now = DateTime.UtcNow;

            if (NonstopFartMode && !IsPaused && _pets.Count > 0 && now >= _nextNonstopFartTime)
            {
                int soundIdx = _fartPetCursor % _pets.Count;
                _fartPetCursor++;
                for (int i = 0; i < _pets.Count; i++)
                    _pets[i].TriggerFart(i == soundIdx);
                _nextNonstopFartTime = now.AddSeconds(0.68 + _rng.NextDouble() * 0.42);
            }

            if (_pets.Count >= 2 && !IsPaused)
            {
                double maxDx = 165.0 * ScaleFactor + 20.0;
                double maxDy = 60.0 * ScaleFactor + 15.0;

                for (int i = 0; i < _pets.Count; i++)
                {
                    IlyaWindow a = _pets[i];
                    if (!a.CanAutoHandshake()) continue;
                    for (int j = i + 1; j < _pets.Count; j++)
                    {
                        IlyaWindow b = _pets[j];
                        if (!b.CanAutoHandshake()) continue;

                        if (Math.Abs(a.FeetXDip - b.FeetXDip) <= maxDx &&
                            Math.Abs(a.FeetYDip - b.FeetYDip) <= maxDy)
                        {
                            string key = a.PetId < b.PetId ? (a.PetId + "_" + b.PetId) : (b.PetId + "_" + a.PetId);
                            DateTime cooldownUntil;
                            if (_handshakeCooldowns.TryGetValue(key, out cooldownUntil) && now < cooldownUntil)
                                continue;

                            _handshakeCooldowns[key] = now.AddSeconds(16.0);
                            StartPairHandshake(a, b);
                            return;
                        }
                    }
                }
            }
        }

        private void StartPairHandshake(IlyaWindow a, IlyaWindow b)
        {
            string key = a.PetId < b.PetId ? (a.PetId + "_" + b.PetId) : (b.PetId + "_" + a.PetId);
            _handshakeCooldowns[key] = DateTime.UtcNow.AddSeconds(16.0);

            IlyaWindow leftPet = a.FeetXDip <= b.FeetXDip ? a : b;
            IlyaWindow rightPet = (leftPet == a) ? b : a;

            Rect work = SystemParameters.WorkArea;
            double gap = 72.0 * ScaleFactor;
            double midX = (leftPet.FeetXDip + rightPet.FeetXDip) * 0.5;
            double midY = (leftPet.FeetYDip + rightPet.FeetYDip) * 0.5;
            midX = Math.Max(work.Left + gap + 50, Math.Min(work.Right - gap - 50, midX));
            midY = Math.Max(work.Top + 120 * ScaleFactor, Math.Min(work.Bottom - 6, midY));

            leftPet.BeginHandshake(rightPet, true, midX - gap, midY, midX, midY);
            rightPet.BeginHandshake(leftPet, false, midX + gap, midY, midX, midY);
        }

        public void TriggerStealWindowAny()
        {
            if (_pets.Count == 0) return;
            _pets[0].TriggerStealWindow(true);
        }

        public void ReturnAllPocketItems()
        {
            int total = 0;
            foreach (var pet in _pets)
                total += pet.RestorePocketItems(false);
            SyncAllPocketBackups();
            SyncMenuStates();
            if (total > 0 && _pets.Count > 0)
                _pets[0].ShowStatusBubble("Всё вернул (" + total + ")!", 2.5);
        }

        public void SyncAllPocketBackups()
        {
            var all = new List<PocketedIconEntry>();
            foreach (var pet in _pets)
                all.AddRange(pet.GetPocketEntries());
            PocketBackupStore.Save(all);
        }

        public int GetTotalPocketCount()
        {
            int n = 0;
            foreach (var pet in _pets) n += pet.PocketCount;
            return n;
        }

        public void ToggleTopmostAll()
        {
            Topmost = !Topmost;
            foreach (var pet in _pets)
                pet.Topmost = Topmost;
            SavePetSettings();
            SyncMenuStates();
        }

        public void SyncMenuStates()
        {
            bool hasMultiple = _pets.Count > 1;
            if (_trayIcon != null)
            {
                _trayIcon.Text = hasMultiple
                    ? "Ручной Илья (на экране: " + _pets.Count + ")"
                    : "Ручной Илья";
            }

            int pocketTotal = GetTotalPocketCount();
            if (_trayRemoveExtrasItem != null) _trayRemoveExtrasItem.Enabled = hasMultiple;
            if (_trayReturnIconsItem != null)
            {
                _trayReturnIconsItem.Enabled = pocketTotal > 0;
                _trayReturnIconsItem.Text = pocketTotal > 0
                    ? "Вытряхнуть всё из кармана (" + pocketTotal + ")"
                    : "Вытряхнуть всё из кармана";
            }
            if (_trayNonstopFartItem != null) _trayNonstopFartItem.Checked = NonstopFartMode;
            if (_trayStealAutoItem != null) _trayStealAutoItem.Checked = AutoStealIconsEnabled;
            if (_trayStealWinAutoItem != null) _trayStealWinAutoItem.Checked = AutoStealWindowsEnabled;
            if (_trayParkourAutoItem != null) _trayParkourAutoItem.Checked = AutoParkourEnabled;
            if (_trayBackflipAutoItem != null) _trayBackflipAutoItem.Checked = AutoBackflipEnabled;
            if (_trayPauseItem != null) _trayPauseItem.Checked = IsPaused;
            if (_trayTopmostItem != null) _trayTopmostItem.Checked = Topmost;
            if (_traySizeSmallItem != null) _traySizeSmallItem.Checked = Math.Abs(ScaleFactor - 0.30) < 0.02;
            if (_traySizeMediumItem != null) _traySizeMediumItem.Checked = Math.Abs(ScaleFactor - 0.42) < 0.02;
            if (_traySizeLargeItem != null) _traySizeLargeItem.Checked = Math.Abs(ScaleFactor - 0.58) < 0.02;

            foreach (var pet in _pets)
                pet.SyncContextMenuState();
        }

        public Visual GetPrimaryVisual()
        {
            return _pets.Count > 0 ? (Visual)_pets[0] : null;
        }

        public void TriggerJumpToWindow(Rect winBounds)
        {
            if (_pets.Count == 0) return;
            _pets[0].JumpToAppWindow(winBounds);
        }

        public void SetCaptureHidden(bool hidden)
        {
            foreach (var pet in _pets)
                pet.SetCaptureHidden(hidden);
        }

        public void SetAutomationPassThrough(bool enabled)
        {
            foreach (var pet in _pets)
                pet.SetClickThrough(enabled);
        }

        public void OpenAiSettings()
        {
            var dlg = new AiSettingsWindow(Config);
            dlg.ShowDialog();
        }

        public void ToggleVoiceCommand(IlyaWindow preferredPet)
        {
            if (_recorder != null && _recorder.IsRecording)
            {
                _recorder.Stop();
                return;
            }

            if (_isVoiceBusy || _pets.Count == 0)
                return;

            IlyaWindow pet = preferredPet ?? _pets[0];

            if (string.IsNullOrWhiteSpace(Config.ApiKey))
            {
                pet.ShowStatusBubble("Сначала введи ключ Gemini API!", 3.5);
                var dlg = new AiSettingsWindow(Config);
                if (dlg.ShowDialog() != true || string.IsNullOrWhiteSpace(Config.ApiKey))
                    return;
            }

            string sttDir, exeRel, modRel;
            if (!WhisperStt.TryResolvePaths(Config, out sttDir, out exeRel, out modRel))
            {
                pet.ShowStatusBubble("Не найдена модель распознавания (stt)!", 4.0);
                return;
            }

            _voiceOwner = pet;
            _recorder = new MicRecorder();
            _recorder.RecordingFinished += OnVoiceRecordingFinished;

            string err;
            if (!_recorder.Start(out err))
            {
                _recorder.Dispose();
                _recorder = null;
                pet.ShowStatusBubble(err ?? "Ошибка микрофона", 3.5);
                return;
            }

            pet.ShowStatusBubble("Слушаю... говори!", 15.0);
        }

        private void OnVoiceRecordingFinished(byte[] wavBytes)
        {
            MicRecorder rec = _recorder;
            _recorder = null;
            if (rec != null)
            {
                try { rec.RecordingFinished -= OnVoiceRecordingFinished; } catch { }
            }

            IlyaWindow pet = _voiceOwner ?? (_pets.Count > 0 ? _pets[0] : null);
            if (pet == null) return;

            _isVoiceBusy = true;
            Dispatch(() => pet.StartThinking());

            ThreadPool.QueueUserWorkItem(_ =>
            {
                try
                {
                    string sttErr;
                    string transcript = WhisperStt.TranscribeWav(wavBytes, Config, out sttErr);
                    if (!string.IsNullOrEmpty(sttErr))
                    {
                        Dispatch(() => pet.ShowStatusBubble(sttErr, 4.0));
                        return;
                    }
                    if (string.IsNullOrWhiteSpace(transcript))
                    {
                        RussianTts.SpeakAsync(
                            "Я тебя не расслышал, повтори!",
                            Config,
                            () => Dispatch(() => pet.StartSpeakingAi()),
                            () => Dispatch(() => pet.FinishSpeakingAi()));
                        return;
                    }

                    string aiErr;
                    string reply = GeminiAgent.RunCommand(transcript, Config, this, out aiErr);
                    if (!string.IsNullOrEmpty(aiErr))
                    {
                        Dispatch(() => pet.ShowStatusBubble(aiErr, 4.5));
                        return;
                    }

                    string finalReply = string.IsNullOrWhiteSpace(reply) ? "Готово!" : reply;
                    RussianTts.SpeakAsync(
                        finalReply,
                        Config,
                        () => Dispatch(() => pet.StartSpeakingAi()),
                        () => Dispatch(() => pet.FinishSpeakingAi()));
                }
                finally
                {
                    _isVoiceBusy = false;
                }
            });
        }

        public void ExitAll()
        {
            SavePetSettings();
            foreach (var pet in _pets)
            {
                pet.RestorePocketItems(true);
                pet.ClosePet();
            }
            PocketBackupStore.Save(null);
            _pets.Clear();
            Dispose();
            if (Application.Current != null)
                Application.Current.Shutdown();
        }

        public void Dispose()
        {
            if (_managerTimer != null)
            {
                _managerTimer.Stop();
                _managerTimer = null;
            }
            if (_recorder != null)
            {
                _recorder.Dispose();
                _recorder = null;
            }
            if (_trayIcon != null)
            {
                _trayIcon.Visible = false;
                _trayIcon.Dispose();
                _trayIcon = null;
            }
            _assets.Dispose();
        }
    }

    public class App : Application
    {
        private static Mutex _singleInstanceMutex;

        [STAThread]
        public static void Main()
        {
            System.Net.ServicePointManager.SecurityProtocol |= (System.Net.SecurityProtocolType)3072; // TLS 1.2
            bool createdNew;
            _singleInstanceMutex = new Mutex(true, "RuchnoyIlya_DesktopPet_Mutex_v1", out createdNew);
            if (!createdNew)
            {
                MessageBox.Show(
                    "«Ручной Илья» уже запущен! Чтобы добавить ещё персонажей, нажмите правой кнопкой по Илье или по иконке в трее -> «Добавить ещё Илью».",
                    "Ручной Илья",
                    MessageBoxButton.OK,
                    MessageBoxImage.Information);
                return;
            }

            PetManager manager = null;
            try
            {
                var app = new App();
                app.ShutdownMode = ShutdownMode.OnExplicitShutdown;
                manager = new PetManager();
                var first = manager.SpawnInitialPets();
                app.Run(first);
            }
            finally
            {
                if (manager != null)
                    manager.Dispose();
                if (_singleInstanceMutex != null)
                {
                    _singleInstanceMutex.ReleaseMutex();
                    _singleInstanceMutex.Dispose();
                }
            }
        }
    }

    public class IlyaWindow : Window
    {
        private const double BaseSpriteWidth = 408.0;
        private const double BaseSpriteHeight = 493.0;
        private const double BaseFeetFromTop = 489.0;
        private const double BubbleZoneHeight = 104.0;
        private const double SidePad = 42.0;
        private const double TopPad = 18.0;
        private const double BottomPad = 8.0;
        private const double BackflipIntervalSeconds = 5.0;
        private const double BackflipDurationSeconds = 0.90;

        private readonly PetManager _manager;
        private readonly PetAssets _assets;
        private readonly Random _rng;
        private readonly bool _isPrimaryWindow;
        private int _lastPhraseIndex = -1;
        private HwndSource _hwndSource;
        private const int WM_HOTKEY = 0x0312;
        private const int HOTKEY_ID = 9001;

        [DllImport("user32.dll")]
        private static extern bool RegisterHotKey(IntPtr hWnd, int id, uint fsModifiers, uint vk);
        [DllImport("user32.dll")]
        private static extern bool UnregisterHotKey(IntPtr hWnd, int id);
        [DllImport("user32.dll")]
        private static extern int GetWindowLong(IntPtr hWnd, int nIndex);
        [DllImport("user32.dll")]
        private static extern int SetWindowLong(IntPtr hWnd, int nIndex, int dwNewLong);
        private const int GWL_EXSTYLE = -20;
        private const int WS_EX_TRANSPARENT = 0x00000020;

        public void SetCaptureHidden(bool hidden)
        {
            Opacity = hidden ? 0.0 : 1.0;
        }

        public void SetClickThrough(bool clickThrough)
        {
            try
            {
                IntPtr hwnd = new WindowInteropHelper(this).Handle;
                if (hwnd == IntPtr.Zero) return;
                int ex = GetWindowLong(hwnd, GWL_EXSTYLE);
                int next = clickThrough ? (ex | WS_EX_TRANSPARENT) : (ex & ~WS_EX_TRANSPARENT);
                if (next != ex)
                    SetWindowLong(hwnd, GWL_EXSTYLE, next);
            }
            catch { }
        }

        private Image _spriteImage;
        private RotateTransform _spriteRotate;
        private ScaleTransform _spriteFlip;
        private TranslateTransform _spriteBounce;
        private Ellipse _shadowEllipse;
        private ScaleTransform _shadowScale;
        private Grid _bubbleContainer;
        private Border _bubbleBorder;
        private TextBlock _bubbleTextBlock;
        private Grid _thoughtCloudContainer;
        private TranslateTransform[] _thoughtDotTransforms;
        private double _thinkElapsed;
        private Border _pocketBadge;
        private TextBlock _pocketBadgeText;

        private MenuItem _ctxRemoveThisItem;
        private MenuItem _ctxRemoveExtrasItem;
        private MenuItem _ctxReturnIconsItem;
        private MenuItem _ctxNonstopFartItem;
        private MenuItem _ctxStealAutoItem;
        private MenuItem _ctxStealWinAutoItem;
        private MenuItem _ctxParkourAutoItem;
        private MenuItem _ctxPauseItem;
        private MenuItem _ctxBackflipAutoItem;
        private MenuItem _ctxTopmostItem;
        private MenuItem _ctxSizeSmall;
        private MenuItem _ctxSizeMedium;
        private MenuItem _ctxSizeLarge;

        private DispatcherTimer _loopTimer;
        private DateTime _lastTickTime;
        private DateTime _stateUntilTime;
        private DateTime _lastAnimTime;
        private DateTime _nextBackflipTime;
        private DateTime _nextParkourTime;
        private DateTime _nextStealTime;
        private DateTime _nextStealWinTime;
        private int _walkStepIndex;

        private PetState _state = PetState.Idle;
        private PetState _stateBeforeFlip = PetState.Idle;
        private double _flipElapsed;
        private bool _isUserPaused;
        private bool _autoBackflipEnabled;
        private bool _autoParkourEnabled;
        private bool _autoStealEnabled;
        private bool _autoStealWindowsEnabled;
        private double _scaleFactor;
        private double _targetX;
        private double _targetY;
        private bool _facingRight = true;

        private double _currentBounceY;
        private double _targetBounceY;
        private double _currentTilt;
        private double _targetTilt;

        // Parkour state machine
        private readonly Queue<ParkourTarget> _parkourRoute = new Queue<ParkourTarget>();
        private ParkourTarget _activeParkourTarget;
        private ParkourPhase _parkourPhase;
        private double _pkPhaseElapsed;
        private double _pkDuration;
        private double _pkStartLeft;
        private double _pkStartTop;
        private double _pkEndLeft;
        private double _pkEndTop;
        private double _pkArcHeight;
        private double _pkSprintStartX;
        private double _pkSprintStartY;

        // Pocket / Icon & Window stealing & shake detection
        private readonly List<PocketedIconEntry> _pocket = new List<PocketedIconEntry>();
        private readonly List<PocketedWindowEntry> _windowPocket = new List<PocketedWindowEntry>();
        private DesktopIconTarget _stealTarget;
        private AppWindowInfo _stealWindowTarget;
        private int _stealPhase;
        private double _stealElapsed;
        private double _shakeLastX;
        private int _shakeDir;
        private int _shakeReversals;
        private DateTime _shakeWindowStart;

        // Fart & Handshake state
        private double _fartAnimRemain;
        private IlyaWindow _handshakePartner;
        private bool _handshakeLeader;
        private double _handshakeTargetX;
        private double _handshakeTargetY;
        private double _handshakeMidX;
        private double _handshakeMidY;
        private int _handshakePhase;
        private double _handshakeElapsed;
        private bool _handshakeClapDone;
        private bool _handshakeSpokeDone;

        private bool _isMouseDown;
        private bool _isDragging;
        private Point _dragStartScreenDip;
        private Point _windowStartPos;

        public int PetId { get; private set; }
        public double FeetXDip { get { return GetFeetX(); } }
        public double FeetYDip { get { return GetFeetY(); } }
        public int PocketCount { get { return _pocket.Count + _windowPocket.Count; } }
        public List<PocketedIconEntry> GetPocketEntries() { return new List<PocketedIconEntry>(_pocket); }

        public IlyaWindow(PetManager manager, PetAssets assets, int petId, bool isFirst, double? nearX, double? nearY)
        {
            PetId = petId;
            _manager = manager;
            _assets = assets;
            _isPrimaryWindow = isFirst;
            _rng = new Random(Environment.TickCount ^ (petId * 7919));

            _scaleFactor = manager.ScaleFactor;
            _isUserPaused = manager.IsPaused;
            _autoBackflipEnabled = manager.AutoBackflipEnabled;
            _autoParkourEnabled = manager.AutoParkourEnabled;
            _autoStealEnabled = manager.AutoStealIconsEnabled;
            _autoStealWindowsEnabled = manager.AutoStealWindowsEnabled;

            Title = "Ручной Илья";
            WindowStyle = WindowStyle.None;
            AllowsTransparency = true;
            Background = null;
            ShowInTaskbar = false;
            Topmost = manager.Topmost;
            ResizeMode = ResizeMode.NoResize;
            SizeToContent = SizeToContent.WidthAndHeight;

            BuildVisualTree();
            BuildContextMenu();
            ApplyScale(_scaleFactor);
            UpdateLayout();

            PlaceInitialPosition(isFirst, nearX, nearY);

            DateTime now = DateTime.UtcNow;
            _lastTickTime = now;
            _lastAnimTime = now;
            _state = _isUserPaused ? PetState.Paused : PetState.Idle;
            _stateUntilTime = now.AddSeconds(isFirst ? 0.8 : 0.2 + _rng.NextDouble() * 1.2);
            _nextBackflipTime = now.AddSeconds(isFirst ? BackflipIntervalSeconds : 2.5 + _rng.NextDouble() * 4.0);
            _nextParkourTime = now.AddSeconds(isFirst ? 7.5 : 4.0 + _rng.NextDouble() * 6.0);
            _nextStealTime = now.AddSeconds(isFirst ? 14.0 : 12.0 + _rng.NextDouble() * 14.0);
            _nextStealWinTime = now.AddSeconds(isFirst ? 26.0 : 20.0 + _rng.NextDouble() * 18.0);

            _loopTimer = new DispatcherTimer(DispatcherPriority.Render);
            _loopTimer.Interval = TimeSpan.FromMilliseconds(16);
            _loopTimer.Tick += OnLoopTick;
            _loopTimer.Start();

            if (_isPrimaryWindow)
                SourceInitialized += OnPrimarySourceInitialized;
        }

        private void OnPrimarySourceInitialized(object sender, EventArgs e)
        {
            IntPtr handle = new WindowInteropHelper(this).Handle;
            _hwndSource = HwndSource.FromHwnd(handle);
            if (_hwndSource != null)
                _hwndSource.AddHook(WndProcHook);
            RegisterHotKey(handle, HOTKEY_ID, 0x0002 | 0x0001, 0x20); // Ctrl + Alt + Space
        }

        private IntPtr WndProcHook(IntPtr hwnd, int msg, IntPtr wParam, IntPtr lParam, ref bool handled)
        {
            if (msg == WM_HOTKEY && wParam.ToInt32() == HOTKEY_ID)
            {
                _manager.ToggleVoiceCommand(this);
                handled = true;
            }
            return IntPtr.Zero;
        }

        private void PlaceInitialPosition(bool isFirst, double? nearX, double? nearY)
        {
            Rect workArea = SystemParameters.WorkArea;
            double winW = GetWindowWidth();
            double winH = GetWindowHeight();

            if (nearX.HasValue && nearY.HasValue)
            {
                double offsetX = (_rng.NextDouble() < 0.5 ? -1 : 1) * (60 + _rng.Next(20, 70));
                double offsetY = (_rng.NextDouble() - 0.5) * 40;
                Left = nearX.Value + offsetX;
                Top = nearY.Value + offsetY;
            }
            else if (isFirst)
            {
                Left = workArea.Left + (workArea.Width - winW) * 0.5;
                Top = workArea.Bottom - winH - 4;
            }
            else
            {
                double minX = workArea.Left - SidePad + 20;
                double maxX = Math.Max(minX, workArea.Right - winW + SidePad - 20);
                double minY = workArea.Top + 20;
                double maxY = Math.Max(minY, workArea.Bottom - winH + BottomPad - 4);
                Left = minX + _rng.NextDouble() * (maxX - minX);
                Top = minY + (0.4 + _rng.NextDouble() * 0.6) * (maxY - minY);
            }

            _facingRight = _rng.NextDouble() >= 0.5;
            _spriteFlip.ScaleX = _facingRight ? 1 : -1;
            ClampToWorkArea();
        }

        private double GetWindowWidth()
        {
            return ActualWidth > 0 ? ActualWidth : Math.Round(BaseSpriteWidth * _scaleFactor) + SidePad * 2;
        }

        private double GetWindowHeight()
        {
            return ActualHeight > 0 ? ActualHeight : BubbleZoneHeight + Math.Round(BaseSpriteHeight * _scaleFactor) + TopPad + BottomPad;
        }

        private double LeftForFeetX(double feetX)
        {
            return feetX - SidePad - (BaseSpriteWidth * 0.5 * _scaleFactor);
        }

        private double TopForFeetY(double feetY)
        {
            return feetY - (TopPad + BubbleZoneHeight + 2.0 + BaseFeetFromTop * _scaleFactor);
        }

        private double GetFeetX()
        {
            return Left + SidePad + (BaseSpriteWidth * 0.5 * _scaleFactor);
        }

        private double GetFeetY()
        {
            return Top + TopPad + BubbleZoneHeight + 2.0 + BaseFeetFromTop * _scaleFactor;
        }

        private void BuildVisualTree()
        {
            var root = new StackPanel
            {
                Orientation = Orientation.Vertical,
                Background = null,
                HorizontalAlignment = HorizontalAlignment.Center,
                Margin = new Thickness(SidePad, TopPad, SidePad, BottomPad)
            };

            _bubbleContainer = new Grid
            {
                Height = BubbleZoneHeight,
                IsHitTestVisible = false,
                Opacity = 0,
                Visibility = Visibility.Hidden,
                HorizontalAlignment = HorizontalAlignment.Center,
                Margin = new Thickness(0, 0, 0, 2)
            };

            var bubbleStack = new StackPanel
            {
                Orientation = Orientation.Vertical,
                HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Bottom
            };

            _bubbleTextBlock = new TextBlock
            {
                Text = "я илья крутой чел",
                FontFamily = new FontFamily("Segoe UI"),
                FontSize = 13.5,
                FontWeight = FontWeights.Bold,
                Foreground = new SolidColorBrush(Color.FromRgb(20, 20, 20)),
                TextAlignment = TextAlignment.Center,
                TextWrapping = TextWrapping.Wrap,
                MaxWidth = 175
            };

            _bubbleBorder = new Border
            {
                Background = Brushes.White,
                BorderBrush = new SolidColorBrush(Color.FromRgb(26, 26, 26)),
                BorderThickness = new Thickness(2.5),
                CornerRadius = new CornerRadius(14),
                Padding = new Thickness(12, 7, 12, 7),
                Effect = new DropShadowEffect
                {
                    Color = Colors.Black,
                    Opacity = 0.28,
                    BlurRadius = 8,
                    ShadowDepth = 2,
                    Direction = 270
                },
                Child = _bubbleTextBlock
            };

            var tail = new Polygon
            {
                Points = new PointCollection { new Point(0, 0), new Point(14, 0), new Point(7, 10) },
                Fill = Brushes.White,
                Stroke = new SolidColorBrush(Color.FromRgb(26, 26, 26)),
                StrokeThickness = 2,
                HorizontalAlignment = HorizontalAlignment.Center,
                Margin = new Thickness(0, -2, 0, 0)
            };

            var tailPatch = new Rectangle
            {
                Width = 10,
                Height = 4,
                Fill = Brushes.White,
                HorizontalAlignment = HorizontalAlignment.Center,
                Margin = new Thickness(0, -11, 0, 0)
            };

            bubbleStack.Children.Add(_bubbleBorder);
            bubbleStack.Children.Add(tail);
            bubbleStack.Children.Add(tailPatch);
            _bubbleContainer.Children.Add(bubbleStack);

            // Animated thought cloud (shown in same top zone while PetState.Thinking)
            _thoughtCloudContainer = new Grid
            {
                IsHitTestVisible = false,
                Opacity = 0,
                Visibility = Visibility.Hidden,
                HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Bottom
            };

            var thoughtStack = new StackPanel
            {
                Orientation = Orientation.Vertical,
                HorizontalAlignment = HorizontalAlignment.Center
            };

            var dotsPanel = new StackPanel
            {
                Orientation = Orientation.Horizontal,
                HorizontalAlignment = HorizontalAlignment.Center
            };
            _thoughtDotTransforms = new TranslateTransform[3];
            for (int i = 0; i < 3; i++)
            {
                _thoughtDotTransforms[i] = new TranslateTransform(0, 0);
                var dot = new Ellipse
                {
                    Width = 9,
                    Height = 9,
                    Fill = new SolidColorBrush(Color.FromRgb(45, 45, 45)),
                    Margin = new Thickness(4, 2, 4, 2),
                    RenderTransform = _thoughtDotTransforms[i]
                };
                dotsPanel.Children.Add(dot);
            }

            var cloudBorder = new Border
            {
                Background = Brushes.White,
                BorderBrush = new SolidColorBrush(Color.FromRgb(26, 26, 26)),
                BorderThickness = new Thickness(2.5),
                CornerRadius = new CornerRadius(18),
                Padding = new Thickness(12, 8, 12, 8),
                Effect = new DropShadowEffect
                {
                    Color = Colors.Black,
                    Opacity = 0.25,
                    BlurRadius = 8,
                    ShadowDepth = 2,
                    Direction = 270
                },
                Child = dotsPanel
            };

            var puffMid = new Ellipse
            {
                Width = 12,
                Height = 12,
                Fill = Brushes.White,
                Stroke = new SolidColorBrush(Color.FromRgb(26, 26, 26)),
                StrokeThickness = 2,
                HorizontalAlignment = HorizontalAlignment.Center,
                Margin = new Thickness(-14, 4, 0, 0)
            };

            var puffSmall = new Ellipse
            {
                Width = 8,
                Height = 8,
                Fill = Brushes.White,
                Stroke = new SolidColorBrush(Color.FromRgb(26, 26, 26)),
                StrokeThickness = 1.8,
                HorizontalAlignment = HorizontalAlignment.Center,
                Margin = new Thickness(-22, 3, 0, 0)
            };

            thoughtStack.Children.Add(cloudBorder);
            thoughtStack.Children.Add(puffMid);
            thoughtStack.Children.Add(puffSmall);
            _thoughtCloudContainer.Children.Add(thoughtStack);
            _bubbleContainer.Children.Add(_thoughtCloudContainer);

            var charHost = new Grid
            {
                HorizontalAlignment = HorizontalAlignment.Center,
                Background = null,
                ClipToBounds = false,
                Cursor = Cursors.Hand
            };

            _shadowScale = new ScaleTransform(1, 1);
            _shadowEllipse = new Ellipse
            {
                Fill = new SolidColorBrush(Color.FromArgb(78, 0, 0, 0)),
                VerticalAlignment = VerticalAlignment.Bottom,
                HorizontalAlignment = HorizontalAlignment.Center,
                Margin = new Thickness(0, 0, 0, 2),
                RenderTransformOrigin = new Point(0.5, 0.5),
                RenderTransform = _shadowScale,
                IsHitTestVisible = false
            };

            _spriteRotate = new RotateTransform(0);
            _spriteFlip = new ScaleTransform(1, 1);
            _spriteBounce = new TranslateTransform(0, 0);
            var transformGroup = new TransformGroup();
            transformGroup.Children.Add(_spriteRotate);
            transformGroup.Children.Add(_spriteFlip);
            transformGroup.Children.Add(_spriteBounce);

            _spriteImage = new Image
            {
                Source = _assets.Sprites["idle"],
                Stretch = Stretch.Uniform,
                RenderTransformOrigin = new Point(0.5, 0.5),
                RenderTransform = transformGroup
            };
            RenderOptions.SetBitmapScalingMode(_spriteImage, BitmapScalingMode.HighQuality);

            _spriteImage.MouseLeftButtonDown += OnSpriteMouseLeftButtonDown;
            _spriteImage.MouseMove += OnSpriteMouseMove;
            _spriteImage.MouseLeftButtonUp += OnSpriteMouseLeftButtonUp;
            _spriteImage.MouseDown += (s, e) =>
            {
                if (e.ChangedButton == MouseButton.Middle)
                {
                    _manager.ToggleVoiceCommand(this);
                    e.Handled = true;
                }
            };

            _pocketBadgeText = new TextBlock
            {
                Text = "0",
                FontFamily = new FontFamily("Segoe UI"),
                FontSize = 11,
                FontWeight = FontWeights.Bold,
                Foreground = Brushes.White
            };

            _pocketBadge = new Border
            {
                Background = new SolidColorBrush(Color.FromArgb(220, 32, 32, 36)),
                BorderBrush = new SolidColorBrush(Color.FromRgb(255, 200, 60)),
                BorderThickness = new Thickness(1.8),
                CornerRadius = new CornerRadius(10),
                Padding = new Thickness(6, 2, 6, 2),
                HorizontalAlignment = HorizontalAlignment.Right,
                VerticalAlignment = VerticalAlignment.Center,
                Margin = new Thickness(0, 26, 4, 0),
                Visibility = Visibility.Collapsed,
                IsHitTestVisible = false,
                Child = _pocketBadgeText
            };

            charHost.Children.Add(_shadowEllipse);
            charHost.Children.Add(_spriteImage);
            charHost.Children.Add(_pocketBadge);

            root.Children.Add(_bubbleContainer);
            root.Children.Add(charHost);

            Content = root;
        }

        private void BuildContextMenu()
        {
            var menu = new ContextMenu();

            var addOneItem = new MenuItem { Header = "Добавить ещё Илью" };
            addOneItem.Click += (s, e) => _manager.SpawnIlya(Left, Top);
            menu.Items.Add(addOneItem);

            var addThreeItem = new MenuItem { Header = "Добавить +3 Ильи" };
            addThreeItem.Click += (s, e) => _manager.SpawnMultiple(3);
            menu.Items.Add(addThreeItem);

            _ctxRemoveThisItem = new MenuItem { Header = "Убрать этого Илью" };
            _ctxRemoveThisItem.Click += (s, e) => _manager.RemoveIlya(this);
            menu.Items.Add(_ctxRemoveThisItem);

            _ctxRemoveExtrasItem = new MenuItem { Header = "Убрать лишних (оставить 1)" };
            _ctxRemoveExtrasItem.Click += (s, e) => _manager.RemoveExtraIlyas();
            menu.Items.Add(_ctxRemoveExtrasItem);

            menu.Items.Add(new Separator());

            var voiceItem = new MenuItem { Header = "Голосовая команда (Ctrl+Alt+Space)" };
            voiceItem.Click += (s, e) => _manager.ToggleVoiceCommand(this);
            menu.Items.Add(voiceItem);

            var aiSettingsItem = new MenuItem { Header = "Настройки ИИ (Gemini + голос)" };
            aiSettingsItem.Click += (s, e) => _manager.OpenAiSettings();
            menu.Items.Add(aiSettingsItem);

            menu.Items.Add(new Separator());

            var sayItem = new MenuItem { Header = "Сказать случайную фразу" };
            sayItem.Click += (s, e) => SayRandomPhrase();
            menu.Items.Add(sayItem);

            var fartNowItem = new MenuItem { Header = "Пукнуть" };
            fartNowItem.Click += (s, e) => TriggerFart(true);
            menu.Items.Add(fartNowItem);

            var handshakeNowItem = new MenuItem { Header = "Поздороваться с другом" };
            handshakeNowItem.Click += (s, e) => _manager.TriggerHandshakeNow();
            menu.Items.Add(handshakeNowItem);

            var phrasesMenu = new MenuItem { Header = "Выбрать фразу" };
            for (int i = 0; i < _assets.Phrases.Count; i++)
            {
                int idx = i;
                var pItem = new MenuItem { Header = "«" + _assets.Phrases[idx].Text + "»" };
                pItem.Click += (s, e) => SayPhraseByIndex(idx);
                phrasesMenu.Items.Add(pItem);
            }
            menu.Items.Add(phrasesMenu);

            var parkourNowItem = new MenuItem { Header = "Запаркурить по иконкам!" };
            parkourNowItem.Click += (s, e) => TriggerParkour();
            menu.Items.Add(parkourNowItem);

            var flipNowItem = new MenuItem { Header = "Сделать сальто назад" };
            flipNowItem.Click += (s, e) => TriggerBackflip();
            menu.Items.Add(flipNowItem);

            var stealNowItem = new MenuItem { Header = "Взять иконку в карман" };
            stealNowItem.Click += (s, e) => TriggerStealIcon(true);
            menu.Items.Add(stealNowItem);

            var stealWinNowItem = new MenuItem { Header = "Свернуть окно в карман" };
            stealWinNowItem.Click += (s, e) => TriggerStealWindow(true);
            menu.Items.Add(stealWinNowItem);

            _ctxReturnIconsItem = new MenuItem { Header = "Вытряхнуть всё из кармана" };
            _ctxReturnIconsItem.Click += (s, e) =>
            {
                int count = RestorePocketItems(false);
                _manager.SyncAllPocketBackups();
                _manager.SyncMenuStates();
                if (count > 0) ShowStatusBubble("Всё вернул (" + count + ")!", 2.5);
            };
            menu.Items.Add(_ctxReturnIconsItem);

            menu.Items.Add(new Separator());

            _ctxNonstopFartItem = new MenuItem { Header = "Пукать без остановки", IsCheckable = true };
            _ctxNonstopFartItem.Click += (s, e) => _manager.ToggleNonstopFartMode();
            menu.Items.Add(_ctxNonstopFartItem);

            _ctxStealAutoItem = new MenuItem { Header = "Красть иконки сам (авто)", IsCheckable = true };
            _ctxStealAutoItem.Click += (s, e) => _manager.ToggleAutoStealAll();
            menu.Items.Add(_ctxStealAutoItem);

            _ctxStealWinAutoItem = new MenuItem { Header = "Сворачивать окна сам (авто)", IsCheckable = true };
            _ctxStealWinAutoItem.Click += (s, e) => _manager.ToggleAutoStealWindowsAll();
            menu.Items.Add(_ctxStealWinAutoItem);

            _ctxParkourAutoItem = new MenuItem { Header = "Паркур по иконкам (авто)", IsCheckable = true };
            _ctxParkourAutoItem.Click += (s, e) => _manager.ToggleAutoParkourAll();
            menu.Items.Add(_ctxParkourAutoItem);

            _ctxBackflipAutoItem = new MenuItem { Header = "Сальто каждые 5 сек", IsCheckable = true };
            _ctxBackflipAutoItem.Click += (s, e) => _manager.ToggleAutoBackflipAll();
            menu.Items.Add(_ctxBackflipAutoItem);

            _ctxPauseItem = new MenuItem { Header = "Пауза (остановить ходьбу)", IsCheckable = true };
            _ctxPauseItem.Click += (s, e) => _manager.TogglePauseAll();
            menu.Items.Add(_ctxPauseItem);

            var sizeMenu = new MenuItem { Header = "Размер Ильи" };
            _ctxSizeSmall = new MenuItem { Header = "Маленький", IsCheckable = true };
            _ctxSizeSmall.Click += (s, e) => _manager.SetScaleAll(0.30);
            _ctxSizeMedium = new MenuItem { Header = "Средний (по умолчанию)", IsCheckable = true };
            _ctxSizeMedium.Click += (s, e) => _manager.SetScaleAll(0.42);
            _ctxSizeLarge = new MenuItem { Header = "Большой", IsCheckable = true };
            _ctxSizeLarge.Click += (s, e) => _manager.SetScaleAll(0.58);
            sizeMenu.Items.Add(_ctxSizeSmall);
            sizeMenu.Items.Add(_ctxSizeMedium);
            sizeMenu.Items.Add(_ctxSizeLarge);
            menu.Items.Add(sizeMenu);

            _ctxTopmostItem = new MenuItem { Header = "Поверх всех окон", IsCheckable = true };
            _ctxTopmostItem.Click += (s, e) => _manager.ToggleTopmostAll();
            menu.Items.Add(_ctxTopmostItem);

            menu.Items.Add(new Separator());

            var exitItem = new MenuItem { Header = "Выход" };
            exitItem.Click += (s, e) => _manager.ExitAll();
            menu.Items.Add(exitItem);

            _spriteImage.ContextMenu = menu;
            SyncContextMenuState();
        }

        public void SyncContextMenuState()
        {
            bool hasMultiple = _manager.PetCount > 1;
            if (_ctxRemoveThisItem != null) _ctxRemoveThisItem.IsEnabled = hasMultiple;
            if (_ctxRemoveExtrasItem != null) _ctxRemoveExtrasItem.IsEnabled = hasMultiple;
            if (_ctxReturnIconsItem != null)
            {
                _ctxReturnIconsItem.IsEnabled = PocketCount > 0;
                _ctxReturnIconsItem.Header = PocketCount > 0
                    ? "Вытряхнуть всё из кармана (" + PocketCount + ")"
                    : "Вытряхнуть всё из кармана";
            }
            if (_ctxNonstopFartItem != null) _ctxNonstopFartItem.IsChecked = _manager.NonstopFartMode;
            if (_ctxStealAutoItem != null) _ctxStealAutoItem.IsChecked = _manager.AutoStealIconsEnabled;
            if (_ctxStealWinAutoItem != null) _ctxStealWinAutoItem.IsChecked = _manager.AutoStealWindowsEnabled;
            if (_ctxParkourAutoItem != null) _ctxParkourAutoItem.IsChecked = _manager.AutoParkourEnabled;
            if (_ctxBackflipAutoItem != null) _ctxBackflipAutoItem.IsChecked = _manager.AutoBackflipEnabled;
            if (_ctxPauseItem != null) _ctxPauseItem.IsChecked = _manager.IsPaused;
            if (_ctxTopmostItem != null) _ctxTopmostItem.IsChecked = _manager.Topmost;
            if (_ctxSizeSmall != null) _ctxSizeSmall.IsChecked = Math.Abs(_scaleFactor - 0.30) < 0.02;
            if (_ctxSizeMedium != null) _ctxSizeMedium.IsChecked = Math.Abs(_scaleFactor - 0.42) < 0.02;
            if (_ctxSizeLarge != null) _ctxSizeLarge.IsChecked = Math.Abs(_scaleFactor - 0.58) < 0.02;
        }

        public void ApplyScale(double scale)
        {
            _scaleFactor = scale;
            double w = Math.Round(BaseSpriteWidth * scale);
            double h = Math.Round(BaseSpriteHeight * scale);
            _spriteImage.Width = w;
            _spriteImage.Height = h;

            _shadowEllipse.Width = Math.Round(w * 0.34);
            _shadowEllipse.Height = Math.Max(6, Math.Round(h * 0.045));

            ClampToWorkArea();
        }

        public void SetAutoBackflip(bool enabled)
        {
            _autoBackflipEnabled = enabled;
            if (enabled)
                _nextBackflipTime = DateTime.UtcNow.AddSeconds(2.0 + _rng.NextDouble() * 4.0);
        }

        public void SetAutoParkour(bool enabled)
        {
            _autoParkourEnabled = enabled;
            if (enabled)
                _nextParkourTime = DateTime.UtcNow.AddSeconds(4.0 + _rng.NextDouble() * 6.0);
        }

        public void SetAutoSteal(bool enabled)
        {
            _autoStealEnabled = enabled;
            if (enabled)
                _nextStealTime = DateTime.UtcNow.AddSeconds(10.0 + _rng.NextDouble() * 12.0);
        }

        public void SetAutoStealWindows(bool enabled)
        {
            _autoStealWindowsEnabled = enabled;
            if (enabled)
                _nextStealWinTime = DateTime.UtcNow.AddSeconds(16.0 + _rng.NextDouble() * 16.0);
        }

        public void SetPaused(bool paused)
        {
            _isUserPaused = paused;
            if (_isUserPaused)
            {
                if (_state == PetState.Backflip || _state == PetState.Parkour)
                {
                    _parkourRoute.Clear();
                    ResetFlipTransforms();
                }
                _state = PetState.Paused;
                _spriteImage.Source = _assets.Sprites["idle"];
                _targetBounceY = 0;
                _targetTilt = 0;
                _spriteBounce.Y = 0;
                _spriteRotate.Angle = 0;
            }
            else
            {
                _state = PetState.Idle;
                _stateUntilTime = DateTime.UtcNow.AddSeconds(0.2 + _rng.NextDouble() * 0.8);
                _nextBackflipTime = DateTime.UtcNow.AddSeconds(2.5 + _rng.NextDouble() * 4.0);
                _nextParkourTime = DateTime.UtcNow.AddSeconds(5.0 + _rng.NextDouble() * 6.0);
            }
        }

        private Point GetCursorScreenDip(MouseEventArgs e)
        {
            Point rawPx = PointToScreen(e.GetPosition(this));
            var source = PresentationSource.FromVisual(this);
            if (source != null && source.CompositionTarget != null)
            {
                return source.CompositionTarget.TransformFromDevice.Transform(rawPx);
            }
            return rawPx;
        }

        private void OnSpriteMouseLeftButtonDown(object sender, MouseButtonEventArgs e)
        {
            _isMouseDown = true;
            _isDragging = false;
            _dragStartScreenDip = GetCursorScreenDip(e);
            _windowStartPos = new Point(Left, Top);
            _shakeLastX = _dragStartScreenDip.X;
            _shakeDir = 0;
            _shakeReversals = 0;
            _shakeWindowStart = DateTime.UtcNow;
            _spriteImage.CaptureMouse();
            e.Handled = true;
        }

        private void OnSpriteMouseMove(object sender, MouseEventArgs e)
        {
            if (!_isMouseDown) return;

            Point currentScreen = GetCursorScreenDip(e);
            double dx = currentScreen.X - _dragStartScreenDip.X;
            double dy = currentScreen.Y - _dragStartScreenDip.Y;

            if (!_isDragging && (dx * dx + dy * dy) > 36)
            {
                _isDragging = true;
                if (_state == PetState.Handshake)
                {
                    var partner = _handshakePartner;
                    CancelHandshake();
                    if (partner != null) partner.CancelHandshake();
                }
                else if (_state == PetState.Backflip || _state == PetState.Parkour ||
                    _state == PetState.StealingIcon || _state == PetState.StealingWindow)
                {
                    _parkourRoute.Clear();
                    _stealTarget = null;
                    _stealWindowTarget = null;
                    ResetFlipTransforms();
                    _state = _isUserPaused ? PetState.Paused : PetState.Idle;
                }
                _spriteImage.Source = _assets.Sprites["idle"];
                _spriteRotate.Angle = 0;
                _spriteBounce.Y = -4;
            }

            if (_isDragging)
            {
                Left = _windowStartPos.X + dx;
                Top = _windowStartPos.Y + dy;

                // Shake detection: 3 rapid horizontal direction reversals within 1.1s
                double stepX = currentScreen.X - _shakeLastX;
                if (Math.Abs(stepX) > 12.0)
                {
                    int dir = stepX > 0 ? 1 : -1;
                    DateTime now = DateTime.UtcNow;
                    if (_shakeDir != 0 && dir != _shakeDir)
                    {
                        if ((now - _shakeWindowStart).TotalMilliseconds > 1100)
                        {
                            _shakeReversals = 1;
                            _shakeWindowStart = now;
                        }
                        else
                        {
                            _shakeReversals++;
                        }
                    }
                    else if (_shakeDir == 0)
                    {
                        _shakeWindowStart = now;
                    }

                    _shakeDir = dir;
                    _shakeLastX = currentScreen.X;
                    _spriteRotate.Angle = dir * 10.0;

                    if (_shakeReversals >= 3 && PocketCount > 0)
                    {
                        _shakeReversals = 0;
                        int restored = RestorePocketItems(false);
                        _manager.SyncAllPocketBackups();
                        _manager.SyncMenuStates();
                        if (restored > 0)
                        {
                            ShowStatusBubble("Ладно, ладно, всё вернул!", 2.5);
                        }
                    }
                }
            }
        }

        private void OnSpriteMouseLeftButtonUp(object sender, MouseButtonEventArgs e)
        {
            if (!_isMouseDown) return;
            _isMouseDown = false;
            _spriteImage.ReleaseMouseCapture();
            _spriteBounce.Y = 0;

            if (_isDragging)
            {
                _isDragging = false;
                _spriteRotate.Angle = 0;
                ClampToWorkArea();
                if (!_isUserPaused && _state != PetState.Talking)
                {
                    _state = PetState.Idle;
                    _stateUntilTime = DateTime.UtcNow.AddSeconds(1.0);
                    _nextBackflipTime = DateTime.UtcNow.AddSeconds(BackflipIntervalSeconds);
                }
            }
            else
            {
                SayRandomPhrase();
            }
            e.Handled = true;
        }

        public void SayRandomPhrase()
        {
            if (_assets.Phrases.Count == 0) return;

            int idx = _rng.Next(_assets.Phrases.Count);
            if (_assets.Phrases.Count > 1 && idx == _lastPhraseIndex)
            {
                idx = (idx + 1 + _rng.Next(_assets.Phrases.Count - 1)) % _assets.Phrases.Count;
            }
            SayPhraseByIndex(idx);
        }

        private void SayPhraseByIndex(int index)
        {
            if (index < 0 || index >= _assets.Phrases.Count) return;
            _lastPhraseIndex = index;
            PhraseEntry phrase = _assets.Phrases[index];

            RussianTts.Stop();
            HideThoughtCloud();
            if (_state == PetState.Backflip || _state == PetState.Parkour)
            {
                _parkourRoute.Clear();
                ResetFlipTransforms();
            }

            _state = PetState.Talking;
            _stateUntilTime = DateTime.UtcNow.AddSeconds(phrase.DurationSeconds);
            _nextBackflipTime = DateTime.UtcNow.AddSeconds(BackflipIntervalSeconds + phrase.DurationSeconds);
            _nextParkourTime = DateTime.UtcNow.AddSeconds(6.0 + phrase.DurationSeconds);
            _spriteFlip.ScaleX = 1;
            _spriteRotate.Angle = 0;
            _spriteBounce.Y = 0;
            _currentBounceY = 0;
            _targetBounceY = 0;
            _currentTilt = 0;
            _targetTilt = 0;
            _spriteImage.Source = _assets.Sprites["talk"];
            _bubbleTextBlock.Text = phrase.Text;

            ShowSpeechBubble();
            _assets.PlayVoiceAsync(phrase.AudioBytes);
        }

        public void ShowStatusBubble(string text, double durationSeconds)
        {
            HideThoughtCloud();
            if (_state == PetState.Backflip || _state == PetState.Parkour)
            {
                _parkourRoute.Clear();
                ResetFlipTransforms();
            }

            _state = PetState.Talking;
            _stateUntilTime = DateTime.UtcNow.AddSeconds(durationSeconds);
            _nextBackflipTime = DateTime.UtcNow.AddSeconds(BackflipIntervalSeconds + durationSeconds);
            _nextParkourTime = DateTime.UtcNow.AddSeconds(6.0 + durationSeconds);
            _spriteFlip.ScaleX = 1;
            _spriteRotate.Angle = 0;
            _spriteBounce.Y = 0;
            _currentBounceY = 0;
            _targetBounceY = 0;
            _currentTilt = 0;
            _targetTilt = 0;
            _spriteImage.Source = _assets.Sprites["talk"];
            _bubbleTextBlock.Text = text;
            ShowSpeechBubble();
        }

        public void StartThinking()
        {
            if (_state == PetState.Backflip || _state == PetState.Parkour)
            {
                _parkourRoute.Clear();
                ResetFlipTransforms();
            }

            _state = PetState.Thinking;
            _thinkElapsed = 0.0;
            _spriteFlip.ScaleX = 1;
            _spriteRotate.Angle = 0;
            _spriteBounce.Y = 0;
            _currentBounceY = 0;
            _targetBounceY = 0;
            _currentTilt = 0;
            _targetTilt = 0;
            _spriteImage.Source = _assets.Sprites["think"];

            // Hide text bubble and show animated thought cloud
            _bubbleBorder.Visibility = Visibility.Collapsed;
            var parentPanel = _bubbleBorder.Parent as FrameworkElement;
            if (parentPanel != null) parentPanel.Visibility = Visibility.Collapsed;

            _bubbleContainer.BeginAnimation(OpacityProperty, null);
            _bubbleContainer.Opacity = 1.0;
            _bubbleContainer.Visibility = Visibility.Visible;
            _thoughtCloudContainer.Visibility = Visibility.Visible;
            _thoughtCloudContainer.BeginAnimation(OpacityProperty, new DoubleAnimation(1.0, TimeSpan.FromMilliseconds(160)));
        }

        public void StartSpeakingAi()
        {
            HideThoughtCloud();
            _bubbleContainer.Visibility = Visibility.Hidden;
            _bubbleContainer.Opacity = 0;

            _state = PetState.SpeakingAi;
            _thinkElapsed = 0.0;
            _stateUntilTime = DateTime.UtcNow.AddSeconds(20.0); // Safety timeout; FinishSpeakingAi ends earlier
            _nextBackflipTime = DateTime.UtcNow.AddSeconds(BackflipIntervalSeconds + 6.0);
            _nextParkourTime = DateTime.UtcNow.AddSeconds(8.0);
            _spriteFlip.ScaleX = 1;
            _spriteRotate.Angle = 0;
            _spriteBounce.Y = 0;
            _spriteImage.Source = _assets.Sprites["talk"];
        }

        public void FinishSpeakingAi()
        {
            if (_state != PetState.SpeakingAi) return;
            _spriteRotate.Angle = 0;
            _spriteBounce.Y = 0;
            _state = _isUserPaused ? PetState.Paused : PetState.Idle;
            _spriteImage.Source = _assets.Sprites["idle"];
            _spriteFlip.ScaleX = _facingRight ? 1 : -1;
            _stateUntilTime = DateTime.UtcNow.AddSeconds(1.2 + _rng.NextDouble() * 1.4);
            _nextBackflipTime = DateTime.UtcNow.AddSeconds(BackflipIntervalSeconds);
        }

        private void HideThoughtCloud()
        {
            if (_thoughtCloudContainer != null)
            {
                _thoughtCloudContainer.BeginAnimation(OpacityProperty, null);
                _thoughtCloudContainer.Opacity = 0;
                _thoughtCloudContainer.Visibility = Visibility.Hidden;
            }
            if (_bubbleBorder != null)
            {
                _bubbleBorder.Visibility = Visibility.Visible;
                var parentPanel = _bubbleBorder.Parent as FrameworkElement;
                if (parentPanel != null) parentPanel.Visibility = Visibility.Visible;
            }
        }

        public void TriggerBackflip()
        {
            if (_isDragging || _state == PetState.Talking || _state == PetState.Backflip || _state == PetState.Parkour)
                return;

            _stateBeforeFlip = _isUserPaused ? PetState.Paused : (_state == PetState.Walking ? PetState.Walking : PetState.Idle);
            _state = PetState.Backflip;
            _flipElapsed = 0.0;
            _currentTilt = 0;
            _targetTilt = 0;
            _spriteFlip.ScaleX = _facingRight ? 1 : -1;
            _spriteImage.Source = _assets.Sprites["bf_crouch"];
        }

        public void TriggerStealIcon(bool manual)
        {
            if (_isDragging || _state == PetState.Talking || _state == PetState.Thinking ||
                _state == PetState.SpeakingAi || _state == PetState.StealingIcon)
                return;

            if (!manual && _pocket.Count >= 3)
                return;

            bool autoArrangeOn;
            string diagReason;
            List<DesktopIconTarget> targets = DesktopShellHelper.GetStealableIcons(this, out autoArrangeOn, out diagReason);
            if (targets.Count == 0)
            {
                if (manual)
                {
                    ShowStatusBubble(
                        autoArrangeOn
                            ? "Отключи автоупорядочивание значков на рабочем столе!"
                            : (diagReason ?? "На рабочем столе нет иконок для кармана!"),
                        4.0);
                }
                _nextStealTime = DateTime.UtcNow.AddSeconds(18.0);
                return;
            }

            if (autoArrangeOn)
            {
                if (manual)
                    ShowStatusBubble("Отключи автоупорядочивание значков на рабочем столе!", 3.5);
                _nextStealTime = DateTime.UtcNow.AddSeconds(25.0);
                return;
            }

            if (_state == PetState.Backflip || _state == PetState.Parkour)
            {
                _parkourRoute.Clear();
                ResetFlipTransforms();
            }

            _stealTarget = targets[_rng.Next(targets.Count)];
            _stealPhase = 0;
            _stealElapsed = 0;
            _state = PetState.StealingIcon;
            _lastAnimTime = DateTime.UtcNow;
            _walkStepIndex = 0;
        }

        private void UpdateStealIcon(double dt, DateTime now)
        {
            if (_stealTarget == null)
            {
                _state = _isUserPaused ? PetState.Paused : PetState.Idle;
                return;
            }

            _stealElapsed += dt;

            if (_stealPhase == 0)
            {
                // Sprint to just beside/below the icon
                double goalFeetX = _stealTarget.BoundsDip.Left + _stealTarget.BoundsDip.Width * 0.5;
                double goalFeetY = Math.Min(SystemParameters.WorkArea.Bottom - 6, _stealTarget.BoundsDip.Bottom + 16);
                double targetLeft = LeftForFeetX(goalFeetX);
                double targetTop = TopForFeetY(goalFeetY);

                double dx = targetLeft - Left;
                double dy = targetTop - Top;
                double dist = Math.Sqrt(dx * dx + dy * dy);
                double speed = 240.0;

                if (dist <= speed * dt + 4.0 || _stealElapsed > 4.0)
                {
                    Left = targetLeft;
                    Top = targetTop;
                    ClampToWorkArea();
                    _stealPhase = 1;
                    _stealElapsed = 0;
                    _spriteImage.Source = _assets.Sprites["bf_crouch"];
                    _spriteRotate.Angle = 0;
                    _spriteBounce.Y = 0;
                    return;
                }

                Left += (dx / dist) * speed * dt;
                Top += (dy / dist) * speed * dt;
                _facingRight = (dx >= 0);
                _spriteFlip.ScaleX = _facingRight ? 1 : -1;

                if ((now - _lastAnimTime).TotalMilliseconds >= 100)
                {
                    _lastAnimTime = now;
                    _walkStepIndex = (_walkStepIndex + 1) % 3;
                    if (_walkStepIndex == 0) { _spriteImage.Source = _assets.Sprites["pk_sprint"]; _spriteBounce.Y = -2; _spriteRotate.Angle = 4; }
                    else if (_walkStepIndex == 1) { _spriteImage.Source = _assets.Sprites["walk_c1"]; _spriteBounce.Y = 1; _spriteRotate.Angle = 3; }
                    else { _spriteImage.Source = _assets.Sprites["walk_c2"]; _spriteBounce.Y = 1; _spriteRotate.Angle = 3; }
                }
                return;
            }

            if (_stealPhase == 1)
            {
                // Crouch and pocket the icon!
                _spriteImage.Source = _assets.Sprites["bf_crouch"];
                if (_stealElapsed >= 0.16)
                {
                    BitmapSource thumb = DesktopShellHelper.CaptureIconBitmap(_stealTarget.BoundsPx);
                    bool moved = DesktopShellHelper.MoveIcon(_stealTarget.Index, _stealTarget.Name, 12000, 12000);
                    if (moved)
                    {
                        double iconCx = _stealTarget.BoundsDip.Left + _stealTarget.BoundsDip.Width * 0.5;
                        double iconCy = _stealTarget.BoundsDip.Top + _stealTarget.BoundsDip.Height * 0.5;
                        double pocketX = GetFeetX();
                        double pocketY = GetFeetY() - 180.0 * _scaleFactor;

                        if (thumb != null)
                        {
                            var fly = new FlyingIconWindow(thumb, iconCx, iconCy, pocketX, pocketY, true);
                            fly.Show();
                        }

                        _pocket.Add(new PocketedIconEntry
                        {
                            Index = _stealTarget.Index,
                            IconName = _stealTarget.Name,
                            OrigX = _stealTarget.OrigX,
                            OrigY = _stealTarget.OrigY,
                            Thumbnail = thumb
                        });
                        UpdatePocketBadge();
                        _manager.SyncAllPocketBackups();
                        _manager.SyncMenuStates();
                    }

                    _stealPhase = 2;
                    _stealElapsed = 0;
                    _spriteImage.Source = _assets.Sprites["pk_land"];
                }
                return;
            }

            // Phase 2: sneaky landing pose then resume
            _spriteImage.Source = _assets.Sprites["pk_land"];
            if (_stealElapsed >= 0.25)
            {
                _stealTarget = null;
                _spriteRotate.Angle = 0;
                _spriteBounce.Y = 0;
                _nextStealTime = now.AddSeconds(18.0 + _rng.NextDouble() * 14.0);
                _nextBackflipTime = now.AddSeconds(BackflipIntervalSeconds);
                _state = _isUserPaused ? PetState.Paused : PetState.Idle;
                _spriteImage.Source = _assets.Sprites["idle"];
                _stateUntilTime = now.AddSeconds(1.0 + _rng.NextDouble());
            }
        }

        public void TriggerStealWindow(bool manual)
        {
            if (_isDragging || _state == PetState.Talking || _state == PetState.Thinking ||
                _state == PetState.SpeakingAi || _state == PetState.StealingIcon || _state == PetState.StealingWindow)
                return;

            if (!manual && _windowPocket.Count >= 2)
                return;

            List<AppWindowInfo> openWins = WindowTracker.GetOpenWindows(this);
            var candidates = new List<AppWindowInfo>();
            foreach (var w in openWins)
            {
                if (!w.IsMinimized && w.BoundsDip.Width >= 140 && w.BoundsDip.Height >= 90)
                    candidates.Add(w);
            }

            if (candidates.Count == 0)
            {
                if (manual)
                    ShowStatusBubble("Нет открытых окон для кармана!", 3.0);
                _nextStealWinTime = DateTime.UtcNow.AddSeconds(24.0);
                return;
            }

            if (_state == PetState.Backflip || _state == PetState.Parkour)
            {
                _parkourRoute.Clear();
                ResetFlipTransforms();
            }

            _stealWindowTarget = candidates[_rng.Next(candidates.Count)];
            _stealPhase = 0;
            _stealElapsed = 0;
            _state = PetState.StealingWindow;
            _lastAnimTime = DateTime.UtcNow;
            _walkStepIndex = 0;
        }

        private void UpdateStealWindow(double dt, DateTime now)
        {
            if (_stealWindowTarget == null)
            {
                _state = _isUserPaused ? PetState.Paused : PetState.Idle;
                return;
            }

            _stealElapsed += dt;

            if (_stealPhase == 0)
            {
                Rect wb = _stealWindowTarget.BoundsDip;
                Rect work = SystemParameters.WorkArea;
                double goalFeetX = Math.Max(work.Left + 50, Math.Min(work.Right - 50, wb.Left + wb.Width * 0.5));
                double goalFeetY = Math.Max(work.Top + 40, Math.Min(work.Bottom - 8, wb.Top + 28));
                double targetLeft = LeftForFeetX(goalFeetX);
                double targetTop = TopForFeetY(goalFeetY);

                double dx = targetLeft - Left;
                double dy = targetTop - Top;
                double dist = Math.Sqrt(dx * dx + dy * dy);
                double speed = 260.0;

                if (dist <= speed * dt + 5.0 || _stealElapsed > 3.5)
                {
                    Left = targetLeft;
                    Top = targetTop;
                    ClampToWorkArea();
                    _stealPhase = 1;
                    _stealElapsed = 0;
                    _spriteImage.Source = _assets.Sprites["bf_crouch"];
                    _spriteRotate.Angle = 0;
                    _spriteBounce.Y = 0;
                    return;
                }

                Left += (dx / dist) * speed * dt;
                Top += (dy / dist) * speed * dt;
                _facingRight = (dx >= 0);
                _spriteFlip.ScaleX = _facingRight ? 1 : -1;

                if ((now - _lastAnimTime).TotalMilliseconds >= 95)
                {
                    _lastAnimTime = now;
                    _walkStepIndex = (_walkStepIndex + 1) % 3;
                    if (_walkStepIndex == 0) { _spriteImage.Source = _assets.Sprites["pk_sprint"]; _spriteBounce.Y = -2; _spriteRotate.Angle = 4; }
                    else if (_walkStepIndex == 1) { _spriteImage.Source = _assets.Sprites["walk_c1"]; _spriteBounce.Y = 1; _spriteRotate.Angle = 3; }
                    else { _spriteImage.Source = _assets.Sprites["walk_c2"]; _spriteBounce.Y = 1; _spriteRotate.Angle = 3; }
                }
                return;
            }

            if (_stealPhase == 1)
            {
                _spriteImage.Source = _assets.Sprites["bf_crouch"];
                if (_stealElapsed >= 0.16)
                {
                    BitmapSource thumb = DesktopShellHelper.CaptureWindowThumbnail(_stealWindowTarget.BoundsPx);
                    bool wasMax;
                    bool minimized = DesktopShellHelper.MinimizeWindowToPocket(_stealWindowTarget.Handle, out wasMax);
                    if (minimized)
                    {
                        double winCx = _stealWindowTarget.BoundsDip.Left + _stealWindowTarget.BoundsDip.Width * 0.5;
                        double winCy = _stealWindowTarget.BoundsDip.Top + _stealWindowTarget.BoundsDip.Height * 0.35;
                        double pocketX = GetFeetX();
                        double pocketY = GetFeetY() - 180.0 * _scaleFactor;

                        if (thumb != null)
                        {
                            var fly = new FlyingIconWindow(thumb, winCx, winCy, pocketX, pocketY, true);
                            fly.Show();
                        }

                        _windowPocket.Add(new PocketedWindowEntry
                        {
                            Handle = _stealWindowTarget.Handle,
                            Title = _stealWindowTarget.Title,
                            BoundsDip = _stealWindowTarget.BoundsDip,
                            WasMaximized = wasMax,
                            Thumbnail = thumb
                        });
                        UpdatePocketBadge();
                        _manager.SyncMenuStates();
                    }

                    _stealPhase = 2;
                    _stealElapsed = 0;
                    _spriteImage.Source = _assets.Sprites["pk_land"];
                }
                return;
            }

            _spriteImage.Source = _assets.Sprites["pk_land"];
            if (_stealElapsed >= 0.25)
            {
                _stealWindowTarget = null;
                _spriteRotate.Angle = 0;
                _spriteBounce.Y = 0;
                _nextStealWinTime = now.AddSeconds(28.0 + _rng.NextDouble() * 20.0);
                _nextBackflipTime = now.AddSeconds(BackflipIntervalSeconds);
                _state = _isUserPaused ? PetState.Paused : PetState.Idle;
                _spriteImage.Source = _assets.Sprites["idle"];
                _stateUntilTime = now.AddSeconds(1.0 + _rng.NextDouble());
            }
        }

        public int RestorePocketItems(bool silent)
        {
            if (_pocket.Count == 0 && _windowPocket.Count == 0) return 0;

            int count = _pocket.Count + _windowPocket.Count;
            double pocketX = GetFeetX();
            double pocketY = GetFeetY() - 180.0 * _scaleFactor;

            Matrix fromDev = Matrix.Identity;
            try
            {
                var src = PresentationSource.FromVisual(this);
                if (src != null && src.CompositionTarget != null)
                    fromDev = src.CompositionTarget.TransformFromDevice;
            }
            catch { }

            foreach (var item in _pocket)
            {
                try
                {
                    DesktopShellHelper.MoveIcon(item.Index, item.IconName, item.OrigX, item.OrigY);
                    if (!silent && item.Thumbnail != null)
                    {
                        Point destDip = fromDev.Transform(new Point(item.OrigX + 24, item.OrigY + 24));
                        var fly = new FlyingIconWindow(item.Thumbnail, pocketX, pocketY, destDip.X, destDip.Y, false);
                        fly.Show();
                    }
                }
                catch { }
            }

            foreach (var wItem in _windowPocket)
            {
                try
                {
                    bool restored = DesktopShellHelper.RestoreWindowFromPocket(wItem.Handle, wItem.WasMaximized);
                    if (restored && !silent && wItem.Thumbnail != null)
                    {
                        double wx = wItem.BoundsDip.Left + wItem.BoundsDip.Width * 0.5;
                        double wy = wItem.BoundsDip.Top + wItem.BoundsDip.Height * 0.35;
                        var fly = new FlyingIconWindow(wItem.Thumbnail, pocketX, pocketY, wx, wy, false);
                        fly.Show();
                    }
                }
                catch { }
            }

            _pocket.Clear();
            _windowPocket.Clear();
            UpdatePocketBadge();
            return count;
        }

        private void UpdatePocketBadge()
        {
            if (_pocketBadge == null || _pocketBadgeText == null) return;
            int total = PocketCount;
            if (total > 0)
            {
                _pocketBadgeText.Text = "🎒 " + total;
                _pocketBadge.Visibility = Visibility.Visible;
            }
            else
            {
                _pocketBadge.Visibility = Visibility.Collapsed;
            }
        }

        public void TriggerParkour()
        {
            if (_isDragging || _state == PetState.Talking || _state == PetState.Parkour)
                return;

            if (_state == PetState.Backflip)
                ResetFlipTransforms();

            BuildParkourRoute();
            if (_parkourRoute.Count == 0)
                return;

            _state = PetState.Parkour;
            StartNextParkourLeg(true);
        }

        public void JumpToAppWindow(Rect winBounds)
        {
            if (_isDragging) return;
            if (_state == PetState.Backflip) ResetFlipTransforms();
            HideThoughtCloud();
            _bubbleContainer.Visibility = Visibility.Hidden;

            _parkourRoute.Clear();
            Rect workArea = SystemParameters.WorkArea;
            double minX = winBounds.Left + 45;
            double maxX = Math.Max(minX, winBounds.Right - 45);
            double landingX = minX + _rng.NextDouble() * (maxX - minX);
            double landingY = Math.Max(workArea.Top + 24, winBounds.Top + 3.0);

            _parkourRoute.Enqueue(new ParkourTarget
            {
                FeetX = landingX,
                FeetY = landingY,
                MoveType = (_rng.NextDouble() < 0.5) ? ParkourMoveType.Leap : ParkourMoveType.Frontflip,
                IsIconPerch = true
            });

            // Optional second hop along the same window's top edge
            if (winBounds.Width >= 260)
            {
                double secondX = (landingX < (winBounds.Left + winBounds.Right) * 0.5)
                    ? Math.Min(maxX, landingX + 140)
                    : Math.Max(minX, landingX - 140);
                _parkourRoute.Enqueue(new ParkourTarget
                {
                    FeetX = secondX,
                    FeetY = landingY,
                    MoveType = ParkourMoveType.SpeedVault,
                    IsIconPerch = true
                });
            }

            _state = PetState.Parkour;
            StartNextParkourLeg(true);
        }

        private void BuildParkourRoute()
        {
            _parkourRoute.Clear();
            List<Rect> icons = DesktopIconReader.GetDesktopIconRects(this);
            Rect workArea = SystemParameters.WorkArea;

            // Also include top ledges of open, non-maximized application windows
            List<AppWindowInfo> openWins = WindowTracker.GetOpenWindows(this);
            foreach (var w in openWins)
            {
                if (!w.IsMinimized && w.BoundsDip.Width >= 140 && w.BoundsDip.Top >= workArea.Top + 26 && w.BoundsDip.Top <= workArea.Bottom - 40)
                {
                    double ledgeX = w.BoundsDip.Left + 45 + _rng.NextDouble() * Math.Max(10, w.BoundsDip.Width - 90);
                    icons.Add(new Rect(ledgeX - 24, w.BoundsDip.Top - 2, 48, 32));
                }
            }

            if (icons.Count == 0)
            {
                // Fallback virtual icon spots on the left/bottom desktop if icons are hidden
                double colX = workArea.Left + 65;
                double rowStep = 95;
                for (int r = 0; r < 4; r++)
                {
                    double iy = workArea.Top + 60 + r * rowStep;
                    if (iy + 60 < workArea.Bottom)
                        icons.Add(new Rect(colX, iy, 48, 48));
                }
            }

            if (icons.Count == 0)
                return;

            double curX = GetFeetX();
            double curY = GetFeetY();

            // Pick a starting icon near Ilya or randomly from available icons
            var scored = new List<Tuple<double, Rect>>();
            foreach (var ic in icons)
            {
                double cx = ic.Left + ic.Width * 0.5;
                double cy = ic.Top + 4;
                double d = Math.Sqrt((cx - curX) * (cx - curX) + (cy - curY) * (cy - curY));
                scored.Add(Tuple.Create(d, ic));
            }
            scored.Sort((a, b) => a.Item1.CompareTo(b.Item1));

            int firstPool = Math.Min(scored.Count, 5);
            Rect currentIcon = scored[_rng.Next(firstPool)].Item2;

            var visited = new HashSet<int>();
            int chainLength = Math.Min(icons.Count, _rng.Next(2, 5));

            for (int step = 0; step < chainLength; step++)
            {
                int idx = icons.IndexOf(currentIcon);
                if (idx >= 0) visited.Add(idx);

                double fx = currentIcon.Left + currentIcon.Width * 0.5;
                double fy = currentIcon.Top + 5.0; // Sneakers/hands touch the top rim of the icon

                ParkourMoveType move = PickRandomParkourMove();
                _parkourRoute.Enqueue(new ParkourTarget
                {
                    FeetX = fx,
                    FeetY = fy,
                    MoveType = move,
                    IsIconPerch = true
                });

                // Find next nearby icon within parkour leap range (80..480px)
                var candidates = new List<Rect>();
                for (int j = 0; j < icons.Count; j++)
                {
                    if (visited.Contains(j)) continue;
                    Rect cand = icons[j];
                    double cx = cand.Left + cand.Width * 0.5;
                    double cy = cand.Top + 5.0;
                    double d = Math.Sqrt((cx - fx) * (cx - fx) + (cy - fy) * (cy - fy));
                    if (d >= 70 && d <= 480)
                        candidates.Add(cand);
                }

                if (candidates.Count == 0)
                {
                    for (int j = 0; j < icons.Count; j++)
                    {
                        if (!visited.Contains(j))
                            candidates.Add(icons[j]);
                    }
                }

                if (candidates.Count == 0)
                    break;

                currentIcon = candidates[_rng.Next(candidates.Count)];
            }

            // Final dismount leap back onto the desktop floor
            double lastX = currentIcon.Left + currentIcon.Width * 0.5;
            double dismountX = lastX + (_rng.NextDouble() < 0.5 ? -1 : 1) * _rng.Next(90, 190);
            dismountX = Math.Max(workArea.Left + 60, Math.Min(workArea.Right - 60, dismountX));
            double dismountY = workArea.Bottom - _rng.Next(8, 36);

            _parkourRoute.Enqueue(new ParkourTarget
            {
                FeetX = dismountX,
                FeetY = dismountY,
                MoveType = (_rng.NextDouble() < 0.5) ? ParkourMoveType.Frontflip : ParkourMoveType.Leap,
                IsIconPerch = false
            });
        }

        private ParkourMoveType PickRandomParkourMove()
        {
            int r = _rng.Next(3);
            if (r == 0) return ParkourMoveType.Leap;
            if (r == 1) return ParkourMoveType.SpeedVault;
            return ParkourMoveType.Frontflip;
        }

        private void StartNextParkourLeg(bool allowInitialSprint)
        {
            if (_parkourRoute.Count == 0)
            {
                FinishParkour();
                return;
            }

            _activeParkourTarget = _parkourRoute.Dequeue();
            double curFeetX = GetFeetX();
            double curFeetY = GetFeetY();

            _pkEndLeft = LeftForFeetX(_activeParkourTarget.FeetX);
            _pkEndTop = TopForFeetY(_activeParkourTarget.FeetY);

            double dx = _activeParkourTarget.FeetX - curFeetX;
            double dy = _activeParkourTarget.FeetY - curFeetY;
            double dist = Math.Sqrt(dx * dx + dy * dy);

            // If first icon is far away horizontally, sprint toward a launch point first!
            if (allowInitialSprint && dist > 260 && _activeParkourTarget.IsIconPerch)
            {
                double approachDist = Math.Min(dist - 160, 260);
                double ratio = approachDist / dist;
                _pkSprintStartX = curFeetX + dx * ratio;
                _pkSprintStartY = Math.Max(curFeetY, Math.Min(SystemParameters.WorkArea.Bottom - 12, curFeetY + dy * ratio * 0.35));

                _parkourPhase = ParkourPhase.SprintToLaunch;
                _pkPhaseElapsed = 0;
                _lastAnimTime = DateTime.UtcNow;
                _walkStepIndex = 0;
                _facingRight = (_pkSprintStartX >= curFeetX);
                _spriteFlip.ScaleX = _facingRight ? 1 : -1;
                _spriteImage.Source = _assets.Sprites["pk_sprint"];
                return;
            }

            BeginParkourJump();
        }

        private void BeginParkourJump()
        {
            _parkourPhase = ParkourPhase.Crouch;
            _pkPhaseElapsed = 0;
            _pkDuration = 0.09;

            _pkStartLeft = Left;
            _pkStartTop = Top;
            _pkEndLeft = LeftForFeetX(_activeParkourTarget.FeetX);
            _pkEndTop = TopForFeetY(_activeParkourTarget.FeetY);

            double dx = _pkEndLeft - _pkStartLeft;
            double dy = _pkEndTop - _pkStartTop;
            double dist = Math.Sqrt(dx * dx + dy * dy);

            _facingRight = (dx >= 0);
            _spriteFlip.ScaleX = _facingRight ? 1 : -1;
            _pkArcHeight = Math.Max(48.0, Math.Min(125.0, 40.0 + dist * 0.22));
            _spriteImage.Source = _assets.Sprites["bf_crouch"];
            _spriteRotate.Angle = 0;
            _spriteBounce.Y = 0;
        }

        private void FinishParkour()
        {
            _parkourRoute.Clear();
            _activeParkourTarget = null;
            ResetFlipTransforms();
            DateTime now = DateTime.UtcNow;
            _nextParkourTime = now.AddSeconds(9.0 + _rng.NextDouble() * 7.0);
            _nextBackflipTime = now.AddSeconds(BackflipIntervalSeconds);

            if (_isUserPaused)
            {
                _state = PetState.Paused;
                _spriteImage.Source = _assets.Sprites["idle"];
            }
            else
            {
                _state = PetState.Idle;
                _spriteImage.Source = _assets.Sprites["idle"];
                _stateUntilTime = now.AddSeconds(1.0 + _rng.NextDouble() * 1.5);
            }
        }

        private void UpdateParkour(double dt, DateTime now)
        {
            _pkPhaseElapsed += dt;

            if (_parkourPhase == ParkourPhase.SprintToLaunch)
            {
                double targetLeft = LeftForFeetX(_pkSprintStartX);
                double targetTop = TopForFeetY(_pkSprintStartY);
                double dx = targetLeft - Left;
                double dy = targetTop - Top;
                double dist = Math.Sqrt(dx * dx + dy * dy);
                double sprintSpeed = 285.0;

                if (dist <= sprintSpeed * dt + 4.0 || _pkPhaseElapsed > 1.8)
                {
                    Left = targetLeft;
                    Top = targetTop;
                    ClampToWorkArea();
                    BeginParkourJump();
                    return;
                }

                Left += (dx / dist) * sprintSpeed * dt;
                Top += (dy / dist) * sprintSpeed * dt;
                _facingRight = (dx >= 0);
                _spriteFlip.ScaleX = _facingRight ? 1 : -1;

                if ((now - _lastAnimTime).TotalMilliseconds >= 90)
                {
                    _lastAnimTime = now;
                    _walkStepIndex = (_walkStepIndex + 1) % 3;
                    if (_walkStepIndex == 0)
                    {
                        _spriteImage.Source = _assets.Sprites["pk_sprint"];
                        _spriteBounce.Y = -2;
                        _spriteRotate.Angle = 5;
                    }
                    else if (_walkStepIndex == 1)
                    {
                        _spriteImage.Source = _assets.Sprites["walk_c1"];
                        _spriteBounce.Y = 1;
                        _spriteRotate.Angle = 4;
                    }
                    else
                    {
                        _spriteImage.Source = _assets.Sprites["walk_c2"];
                        _spriteBounce.Y = 1;
                        _spriteRotate.Angle = 4;
                    }
                }
                return;
            }

            if (_parkourPhase == ParkourPhase.Crouch)
            {
                _spriteImage.Source = _assets.Sprites["bf_crouch"];
                _spriteRotate.Angle = 0;
                _shadowScale.ScaleX = 1.08;
                _shadowScale.ScaleY = 1.05;
                if (_pkPhaseElapsed >= _pkDuration)
                {
                    _parkourPhase = ParkourPhase.Airborne;
                    _pkPhaseElapsed = 0;
                    double dx = _pkEndLeft - _pkStartLeft;
                    double dy = _pkEndTop - _pkStartTop;
                    double dist = Math.Sqrt(dx * dx + dy * dy);
                    _pkDuration = Math.Max(0.46, Math.Min(0.82, 0.36 + dist / 520.0));
                }
                return;
            }

            if (_parkourPhase == ParkourPhase.Airborne)
            {
                double p = Math.Min(1.0, _pkPhaseElapsed / _pkDuration);
                double arc = 4.0 * p * (1.0 - p);

                // Smooth horizontal + vertical interpolation plus parabolic arc lift
                double linearX = _pkStartLeft + (_pkEndLeft - _pkStartLeft) * p;
                double linearY = _pkStartTop + (_pkEndTop - _pkStartTop) * p;
                Left = linearX;
                Top = linearY - _pkArcHeight * arc;

                double sScale = 1.0 - 0.58 * arc;
                _shadowScale.ScaleX = sScale;
                _shadowScale.ScaleY = sScale;
                _shadowEllipse.Opacity = 1.0 - 0.65 * arc;

                if (_activeParkourTarget.MoveType == ParkourMoveType.SpeedVault)
                {
                    if (p < 0.22)
                    {
                        _spriteImage.Source = _assets.Sprites["pk_leap"];
                        _spriteRotate.Angle = -8.0 * (p / 0.22);
                    }
                    else if (p < 0.78)
                    {
                        _spriteImage.Source = _assets.Sprites["pk_vault"];
                        double vp = (p - 0.22) / 0.56;
                        _spriteRotate.Angle = -6.0 + 18.0 * vp;
                    }
                    else
                    {
                        _spriteImage.Source = _assets.Sprites["pk_land"];
                        _spriteRotate.Angle = 0;
                    }
                }
                else if (_activeParkourTarget.MoveType == ParkourMoveType.Frontflip)
                {
                    if (p < 0.16)
                    {
                        _spriteImage.Source = _assets.Sprites["pk_leap"];
                        _spriteRotate.Angle = 25.0 * (p / 0.16);
                    }
                    else if (p < 0.84)
                    {
                        _spriteImage.Source = _assets.Sprites["bf_tuck"];
                        double fp = (p - 0.16) / 0.68;
                        _spriteRotate.Angle = 25.0 + 315.0 * EaseInOutCubic(fp);
                    }
                    else
                    {
                        _spriteImage.Source = _assets.Sprites["pk_land"];
                        _spriteRotate.Angle = 0;
                    }
                }
                else // ParkourMoveType.Leap
                {
                    if (p < 0.82)
                    {
                        _spriteImage.Source = _assets.Sprites["pk_leap"];
                        _spriteRotate.Angle = -10.0 + 18.0 * p;
                    }
                    else
                    {
                        _spriteImage.Source = _assets.Sprites["pk_land"];
                        _spriteRotate.Angle = 0;
                    }
                }

                if (p >= 1.0)
                {
                    Left = _pkEndLeft;
                    Top = _pkEndTop;
                    ClampToWorkArea();
                    _parkourPhase = ParkourPhase.Landing;
                    _pkPhaseElapsed = 0;
                    _pkDuration = 0.28;
                    _spriteImage.Source = _assets.Sprites["pk_land"];
                    _spriteRotate.Angle = 0;
                    _spriteBounce.Y = 0;
                    _shadowScale.ScaleX = 1.10;
                    _shadowScale.ScaleY = 1.06;
                    _shadowEllipse.Opacity = 1.0;
                }
                return;
            }

            if (_parkourPhase == ParkourPhase.Landing)
            {
                _spriteImage.Source = _assets.Sprites["pk_land"];
                if (_pkPhaseElapsed >= _pkDuration)
                {
                    if (_activeParkourTarget.IsIconPerch && _parkourRoute.Count > 0)
                    {
                        _parkourPhase = ParkourPhase.PerchIdle;
                        _pkPhaseElapsed = 0;
                        _pkDuration = 0.25 + _rng.NextDouble() * 0.35;
                        _spriteImage.Source = _assets.Sprites["idle"];
                        _shadowScale.ScaleX = 1.0;
                        _shadowScale.ScaleY = 1.0;
                    }
                    else
                    {
                        FinishParkour();
                    }
                }
                return;
            }

            if (_parkourPhase == ParkourPhase.PerchIdle)
            {
                _spriteImage.Source = _assets.Sprites["idle"];
                if (_pkPhaseElapsed >= _pkDuration)
                {
                    StartNextParkourLeg(false);
                }
            }
        }

        private void ResetFlipTransforms()
        {
            _spriteRotate.Angle = 0;
            _spriteBounce.Y = 0;
            _shadowScale.ScaleX = 1.0;
            _shadowScale.ScaleY = 1.0;
            _shadowEllipse.Opacity = 1.0;
        }

        private void ShowSpeechBubble()
        {
            _bubbleContainer.Visibility = Visibility.Visible;
            var fadeIn = new DoubleAnimation(1.0, TimeSpan.FromMilliseconds(160));
            _bubbleContainer.BeginAnimation(OpacityProperty, fadeIn);
        }

        private void HideSpeechBubble()
        {
            var fadeOut = new DoubleAnimation(0.0, TimeSpan.FromMilliseconds(250));
            fadeOut.Completed += (s, e) =>
            {
                if (_state != PetState.Talking && _state != PetState.Handshake)
                    _bubbleContainer.Visibility = Visibility.Hidden;
            };
            _bubbleContainer.BeginAnimation(OpacityProperty, fadeOut);
        }

        public void TriggerFart(bool playSound)
        {
            if (_isDragging || _state == PetState.Backflip || _state == PetState.Parkour || _state == PetState.Handshake)
                return;

            _fartAnimRemain = 0.28;
            if (playSound && _assets.FartSounds.Count > 0)
            {
                int idx = _rng.Next(_assets.FartSounds.Count);
                _assets.PlayVoiceAsync(_assets.FartSounds[idx]);
            }

            double dirSign = _facingRight ? -1.0 : 1.0;
            double puffX = GetFeetX() + (_facingRight ? -24.0 : 24.0) * _scaleFactor;
            double puffY = GetFeetY() - 155.0 * _scaleFactor;
            try
            {
                var cloud = new FartCloudWindow(puffX, puffY, dirSign, _scaleFactor);
                cloud.Show();
            }
            catch { }
        }

        public bool CanAutoHandshake()
        {
            return !_isDragging && !_isUserPaused && (_state == PetState.Idle || _state == PetState.Walking);
        }

        public bool IsBusyForHandshake()
        {
            return _isDragging || _state == PetState.Thinking || _state == PetState.SpeakingAi || _state == PetState.Handshake;
        }

        public void BeginHandshake(IlyaWindow partner, bool isLeader, double targetFeetX, double targetFeetY, double midX, double midY)
        {
            HideThoughtCloud();
            HideSpeechBubble();
            _parkourRoute.Clear();
            _stealTarget = null;
            _stealWindowTarget = null;
            ResetFlipTransforms();

            _handshakePartner = partner;
            _handshakeLeader = isLeader;
            _handshakeTargetX = LeftForFeetX(targetFeetX);
            _handshakeTargetY = TopForFeetY(targetFeetY);
            _handshakeMidX = midX;
            _handshakeMidY = midY;
            _handshakePhase = 0;
            _handshakeElapsed = 0;
            _handshakeClapDone = false;
            _handshakeSpokeDone = false;
            _state = PetState.Handshake;
            _lastAnimTime = DateTime.UtcNow;
            _walkStepIndex = 0;
        }

        public void CancelHandshake()
        {
            if (_state != PetState.Handshake) return;
            _handshakePartner = null;
            ResetFlipTransforms();
            _state = _isUserPaused ? PetState.Paused : PetState.Idle;
            _spriteImage.Source = _assets.Sprites["idle"];
            _spriteFlip.ScaleX = _facingRight ? 1 : -1;
            HideSpeechBubble();
            _stateUntilTime = DateTime.UtcNow.AddSeconds(0.8);
        }

        private void UpdateHandshake(double dt, DateTime now)
        {
            if (_handshakePartner == null || !_handshakePartner.IsLoaded)
            {
                CancelHandshake();
                return;
            }

            _handshakeElapsed += dt;

            if (_handshakePhase == 0)
            {
                double dx = _handshakeTargetX - Left;
                double dy = _handshakeTargetY - Top;
                double dist = Math.Sqrt(dx * dx + dy * dy);
                double speed = 280.0;

                if (dist <= speed * dt + 4.0 || _handshakeElapsed >= 0.45)
                {
                    Left = _handshakeTargetX;
                    Top = _handshakeTargetY;
                    ClampToWorkArea();
                    _facingRight = _handshakeLeader;
                    _spriteFlip.ScaleX = _facingRight ? 1 : -1;
                    _spriteImage.Source = _assets.Sprites["handshake"];
                    _spriteRotate.Angle = 0;
                    _spriteBounce.Y = 0;
                    _handshakePhase = 1;
                    _handshakeElapsed = 0;
                    return;
                }

                Left += (dx / dist) * speed * dt;
                Top += (dy / dist) * speed * dt;
                _facingRight = (dx >= 0);
                _spriteFlip.ScaleX = _facingRight ? 1 : -1;

                if ((now - _lastAnimTime).TotalMilliseconds >= 100)
                {
                    _lastAnimTime = now;
                    _walkStepIndex = (_walkStepIndex + 1) % 4;
                    ApplyWalkFrame(_walkStepIndex);
                }
                return;
            }

            _facingRight = _handshakeLeader;
            _spriteFlip.ScaleX = _facingRight ? 1 : -1;
            _spriteImage.Source = _assets.Sprites["handshake"];
            _spriteBounce.Y = (_handshakeElapsed >= 0.14 && _handshakeElapsed <= 0.72)
                ? Math.Sin((_handshakeElapsed - 0.14) * 26.0) * 3.0
                : 0.0;

            if (!_handshakeClapDone && _handshakeElapsed >= 0.16)
            {
                _handshakeClapDone = true;
                if (_handshakeLeader)
                {
                    _assets.PlayVoiceAsync(_assets.ClapSound);
                    try
                    {
                        var burst = new ClapBurstWindow(_handshakeMidX, _handshakeMidY - 265.0 * _scaleFactor, _scaleFactor);
                        burst.Show();
                    }
                    catch { }
                }
            }

            if (!_handshakeSpokeDone && _handshakeElapsed >= 0.44)
            {
                _handshakeSpokeDone = true;
                _bubbleTextBlock.Text = "привет братанчик";
                ShowSpeechBubble();
                if (_handshakeLeader)
                    _assets.PlayVoiceAsync(_assets.BratanchikVoice);
            }

            if (_handshakeElapsed >= 2.05)
            {
                bool walkAwayRight = !_handshakeLeader;
                _handshakePartner = null;
                ResetFlipTransforms();

                Rect work = SystemParameters.WorkArea;
                double winW = GetWindowWidth();
                double step = 120.0 + _rng.NextDouble() * 90.0;
                double minX = work.Left - SidePad + 8;
                double maxX = Math.Max(minX, work.Right - winW + SidePad - 8);
                _targetX = Math.Max(minX, Math.Min(maxX, Left + (walkAwayRight ? step : -step)));
                _targetY = Top;

                _state = _isUserPaused ? PetState.Paused : PetState.Walking;
                _facingRight = (_targetX >= Left);
                _spriteFlip.ScaleX = _facingRight ? 1 : -1;
                if (_isUserPaused)
                    _spriteImage.Source = _assets.Sprites["idle"];
                else
                    ApplyWalkFrame(0);
                HideSpeechBubble();
                _nextBackflipTime = now.AddSeconds(BackflipIntervalSeconds);
                _nextParkourTime = now.AddSeconds(6.0);
            }
        }

        private void PickNextWalkTarget()
        {
            Rect workArea = SystemParameters.WorkArea;
            double winW = GetWindowWidth();
            double winH = GetWindowHeight();

            double minX = workArea.Left - SidePad + 8;
            double maxX = Math.Max(minX, workArea.Right - winW + SidePad - 8);
            double minY = workArea.Top - BubbleZoneHeight * 0.5;
            double maxY = Math.Max(minY, workArea.Bottom - winH + BottomPad - 4);

            _targetX = minX + _rng.NextDouble() * (maxX - minX);
            if (_rng.NextDouble() < 0.58)
            {
                double lowBandStart = minY + (maxY - minY) * 0.65;
                _targetY = lowBandStart + _rng.NextDouble() * (maxY - lowBandStart);
            }
            else
            {
                _targetY = minY + _rng.NextDouble() * (maxY - minY);
            }

            if (Math.Abs(_targetX - Left) < 90 && Math.Abs(_targetY - Top) < 50)
            {
                _targetX = (Left < (minX + maxX) * 0.5) ? maxX - _rng.Next(20, 120) : minX + _rng.Next(20, 120);
                _targetX = Math.Max(minX, Math.Min(maxX, _targetX));
            }

            _facingRight = (_targetX >= Left);
            _spriteFlip.ScaleX = _facingRight ? 1 : -1;
            _state = PetState.Walking;
            _walkStepIndex = 0;
            _lastAnimTime = DateTime.UtcNow;
            ApplyWalkFrame(0);
        }

        private void ApplyWalkFrame(int idx)
        {
            switch (idx)
            {
                case 0:
                    _spriteImage.Source = _assets.Sprites["walk_c1"];
                    _targetBounceY = 1.5;
                    _targetTilt = 1.4;
                    break;
                case 1:
                    _spriteImage.Source = _assets.Sprites["walk_p1"];
                    _targetBounceY = -2.5;
                    _targetTilt = 0.0;
                    break;
                case 2:
                    _spriteImage.Source = _assets.Sprites["walk_c2"];
                    _targetBounceY = 1.5;
                    _targetTilt = 1.4;
                    break;
                case 3:
                    _spriteImage.Source = _assets.Sprites["walk_p2"];
                    _targetBounceY = -2.5;
                    _targetTilt = 0.0;
                    break;
            }
        }

        private void ClampToWorkArea()
        {
            Rect workArea = SystemParameters.WorkArea;
            double winW = GetWindowWidth();
            double winH = GetWindowHeight();

            double minX = workArea.Left - SidePad;
            double maxX = Math.Max(minX, workArea.Right - winW + SidePad);
            double minY = workArea.Top - BubbleZoneHeight * 0.5;
            double maxY = Math.Max(minY, workArea.Bottom - winH + BottomPad);

            if (Left < minX) Left = minX;
            if (Left > maxX) Left = maxX;
            if (Top < minY) Top = minY;
            if (Top > maxY) Top = maxY;
        }

        private static double EaseInOutCubic(double t)
        {
            if (t < 0.0) return 0.0;
            if (t > 1.0) return 1.0;
            return t < 0.5 ? 4.0 * t * t * t : 1.0 - Math.Pow(-2.0 * t + 2.0, 3.0) / 2.0;
        }

        private void UpdateBackflip(double dt, DateTime now)
        {
            _flipElapsed += dt;
            double t = _flipElapsed;
            double jumpHeight = Math.Min(108.0, Math.Round(BaseSpriteHeight * _scaleFactor * 0.52));

            if (t < 0.14)
            {
                _spriteImage.Source = _assets.Sprites["bf_crouch"];
                _spriteRotate.Angle = 0;
                _spriteBounce.Y = 0;
                _shadowScale.ScaleX = 1.08;
                _shadowScale.ScaleY = 1.05;
                _shadowEllipse.Opacity = 1.0;
            }
            else if (t < 0.74)
            {
                double airP = (t - 0.14) / 0.60;
                double arc = 4.0 * airP * (1.0 - airP);
                double yOffset = -jumpHeight * arc;

                if (t < 0.24)
                    _spriteImage.Source = _assets.Sprites["bf_launch"];
                else if (t < 0.64)
                    _spriteImage.Source = _assets.Sprites["bf_tuck"];
                else
                    _spriteImage.Source = _assets.Sprites["bf_land"];

                double easedSpin = EaseInOutCubic(airP);
                _spriteRotate.Angle = -360.0 * easedSpin;
                _spriteBounce.Y = yOffset;

                double hopSpeed = 36.0;
                Left += (_facingRight ? -hopSpeed : hopSpeed) * dt;
                ClampToWorkArea();

                double sScale = 1.0 - 0.55 * arc;
                _shadowScale.ScaleX = sScale;
                _shadowScale.ScaleY = sScale;
                _shadowEllipse.Opacity = 1.0 - 0.65 * arc;
            }
            else if (t < BackflipDurationSeconds)
            {
                _spriteImage.Source = _assets.Sprites["bf_land"];
                _spriteRotate.Angle = 0;
                _spriteBounce.Y = 0;
                _shadowScale.ScaleX = 1.08;
                _shadowScale.ScaleY = 1.05;
                _shadowEllipse.Opacity = 1.0;
            }
            else
            {
                ResetFlipTransforms();
                _nextBackflipTime = now.AddSeconds(BackflipIntervalSeconds);

                if (_stateBeforeFlip == PetState.Walking && !_isUserPaused)
                {
                    _state = PetState.Walking;
                    ApplyWalkFrame(_walkStepIndex);
                }
                else if (_isUserPaused)
                {
                    _state = PetState.Paused;
                    _spriteImage.Source = _assets.Sprites["idle"];
                }
                else
                {
                    _state = PetState.Idle;
                    _spriteImage.Source = _assets.Sprites["idle"];
                }
            }
        }

        private void OnLoopTick(object sender, EventArgs e)
        {
            DateTime now = DateTime.UtcNow;
            double dt = (now - _lastTickTime).TotalSeconds;
            _lastTickTime = now;
            if (dt > 0.15) dt = 0.016;

            if (_isDragging) return;

            if (_fartAnimRemain > 0)
            {
                _fartAnimRemain -= dt;
                if (_fartAnimRemain < 0) _fartAnimRemain = 0;
            }

            if (_state == PetState.Handshake)
            {
                UpdateHandshake(dt, now);
                return;
            }

            if (_state == PetState.StealingIcon)
            {
                UpdateStealIcon(dt, now);
                return;
            }

            if (_state == PetState.StealingWindow)
            {
                UpdateStealWindow(dt, now);
                return;
            }

            if (_state == PetState.Parkour)
            {
                UpdateParkour(dt, now);
                return;
            }

            if (_state == PetState.Backflip)
            {
                UpdateBackflip(dt, now);
                return;
            }

            if (_state == PetState.Thinking)
            {
                _thinkElapsed += dt;
                _spriteImage.Source = _assets.Sprites["think"];
                _spriteRotate.Angle = Math.Sin(_thinkElapsed * 3.0) * 3.5;
                _spriteBounce.Y = -Math.Abs(Math.Sin(_thinkElapsed * 2.2)) * 2.5;
                if (_thoughtDotTransforms != null)
                {
                    for (int i = 0; i < _thoughtDotTransforms.Length; i++)
                    {
                        double wave = Math.Sin(_thinkElapsed * 7.0 - i * 0.9);
                        _thoughtDotTransforms[i].Y = wave > 0 ? -wave * 6.0 : 0;
                    }
                }
                return;
            }

            if (_state == PetState.SpeakingAi)
            {
                _thinkElapsed += dt;
                _spriteImage.Source = _assets.Sprites["talk"];
                _spriteBounce.Y = -Math.Abs(Math.Sin(_thinkElapsed * 9.0)) * 2.5;
                _spriteRotate.Angle = Math.Sin(_thinkElapsed * 4.5) * 1.2;
                if (now >= _stateUntilTime)
                {
                    FinishSpeakingAi();
                }
                return;
            }

            if (_state == PetState.Talking)
            {
                if (now >= _stateUntilTime)
                {
                    HideSpeechBubble();
                    _state = _isUserPaused ? PetState.Paused : PetState.Idle;
                    _spriteImage.Source = _assets.Sprites["idle"];
                    _spriteFlip.ScaleX = _facingRight ? 1 : -1;
                    _stateUntilTime = now.AddSeconds(1.2 + _rng.NextDouble() * 1.5);
                }
                return;
            }

            if (!_isUserPaused && _autoStealEnabled && _pocket.Count < 3 && now >= _nextStealTime)
            {
                TriggerStealIcon(false);
                if (_state == PetState.StealingIcon)
                    return;
            }

            if (!_isUserPaused && _autoStealWindowsEnabled && _windowPocket.Count < 2 && now >= _nextStealWinTime)
            {
                TriggerStealWindow(false);
                if (_state == PetState.StealingWindow)
                    return;
            }

            if (!_isUserPaused && _autoParkourEnabled && now >= _nextParkourTime)
            {
                TriggerParkour();
                if (_state == PetState.Parkour)
                    return;
            }

            if (_autoBackflipEnabled && now >= _nextBackflipTime)
            {
                TriggerBackflip();
                return;
            }

            double fSin = _fartAnimRemain > 0 ? Math.Sin((_fartAnimRemain / 0.28) * Math.PI) : 0.0;
            double fBounce = -fSin * 6.0;
            double fTilt = (_facingRight ? 8.0 : -8.0) * fSin;

            if (_isUserPaused || _state == PetState.Paused)
            {
                _spriteBounce.Y = fBounce;
                _spriteRotate.Angle = fTilt;
                return;
            }

            if (_state == PetState.Idle)
            {
                _currentBounceY += (0.0 - _currentBounceY) * Math.Min(1.0, dt * 14.0);
                _currentTilt += (0.0 - _currentTilt) * Math.Min(1.0, dt * 14.0);
                _spriteBounce.Y = _currentBounceY + fBounce;
                _spriteRotate.Angle = _currentTilt + fTilt;

                if (now >= _stateUntilTime)
                {
                    PickNextWalkTarget();
                }
                return;
            }

            if (_state == PetState.Walking)
            {
                double dx = _targetX - Left;
                double dy = _targetY - Top;
                double dist = Math.Sqrt(dx * dx + dy * dy);
                double speed = 102.0;

                if (dist <= speed * dt + 2.0)
                {
                    Left = _targetX;
                    Top = _targetY;
                    _state = PetState.Idle;
                    _spriteImage.Source = _assets.Sprites["idle"];
                    _targetBounceY = 0;
                    _targetTilt = 0;
                    _stateUntilTime = now.AddSeconds(1.3 + _rng.NextDouble() * 2.2);
                    return;
                }

                Left += (dx / dist) * speed * dt;
                Top += (dy / dist) * speed * dt;
                _facingRight = (dx >= 0);
                _spriteFlip.ScaleX = _facingRight ? 1 : -1;

                if ((now - _lastAnimTime).TotalMilliseconds >= 145)
                {
                    _lastAnimTime = now;
                    _walkStepIndex = (_walkStepIndex + 1) % 4;
                    ApplyWalkFrame(_walkStepIndex);
                }

                double lerp = Math.Min(1.0, dt * 16.0);
                _currentBounceY += (_targetBounceY - _currentBounceY) * lerp;
                _currentTilt += (_targetTilt - _currentTilt) * lerp;
                _spriteBounce.Y = _currentBounceY + fBounce;
                _spriteRotate.Angle = _currentTilt + fTilt;
            }
        }

        public void ClosePet()
        {
            _loopTimer.Stop();
            if (_isPrimaryWindow)
            {
                try
                {
                    IntPtr handle = new WindowInteropHelper(this).Handle;
                    if (handle != IntPtr.Zero) UnregisterHotKey(handle, HOTKEY_ID);
                    if (_hwndSource != null) _hwndSource.RemoveHook(WndProcHook);
                }
                catch { }
            }
            Close();
        }
    }
}
