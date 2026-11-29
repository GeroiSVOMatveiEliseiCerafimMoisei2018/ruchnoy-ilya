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
[assembly: AssemblyVersion("1.3.0.0")]

namespace RuchnoyIlya
{
    public enum PetState
    {
        Idle,
        Walking,
        Talking,
        Backflip,
        Parkour,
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

    public static class DesktopIconReader
    {
        [StructLayout(LayoutKind.Sequential)]
        private struct POINT
        {
            public int X;
            public int Y;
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

        private const uint LVM_GETITEMCOUNT = 0x1004;
        private const uint LVM_GETITEMRECT = 0x100E;
        private const int LVIR_ICON = 1;
        private const uint PROCESS_VM_FLAGS = 0x0008 | 0x0010 | 0x0020;

        private static string GetWinClass(IntPtr hWnd)
        {
            var sb = new StringBuilder(128);
            GetClassName(hWnd, sb, sb.Capacity);
            return sb.ToString();
        }

        private static IntPtr FindDesktopListView()
        {
            IntPtr listView = IntPtr.Zero;

            IntPtr progman = FindWindow("Progman", null);
            if (progman != IntPtr.Zero)
            {
                EnumChildWindows(progman, (child, _) =>
                {
                    if (GetWinClass(child) == "SysListView32")
                    {
                        listView = child;
                        return false;
                    }
                    return true;
                }, IntPtr.Zero);
            }

            if (listView != IntPtr.Zero)
                return listView;

            EnumWindows((top, _) =>
            {
                string cls = GetWinClass(top);
                if (cls == "WorkerW" || cls == "Progman")
                {
                    IntPtr defView = FindWindowEx(top, IntPtr.Zero, "SHELLDLL_DefView", null);
                    if (defView != IntPtr.Zero)
                    {
                        IntPtr lv = FindWindowEx(defView, IntPtr.Zero, "SysListView32", null);
                        if (lv != IntPtr.Zero)
                        {
                            listView = lv;
                            return false;
                        }
                    }
                }
                return true;
            }, IntPtr.Zero);

            return listView;
        }

        public static List<Rect> GetDesktopIconRects(Visual visual)
        {
            var result = new List<Rect>();
            try
            {
                IntPtr lv = FindDesktopListView();
                if (lv == IntPtr.Zero)
                    return result;

                int count = (int)SendMessage(lv, LVM_GETITEMCOUNT, IntPtr.Zero, IntPtr.Zero);
                if (count <= 0)
                    return result;

                uint pid;
                GetWindowThreadProcessId(lv, out pid);
                IntPtr hProc = OpenProcess(PROCESS_VM_FLAGS, false, pid);
                if (hProc == IntPtr.Zero)
                    return result;

                IntPtr remoteMem = VirtualAllocEx(hProc, IntPtr.Zero, 16, 0x1000 | 0x2000, 0x04);
                if (remoteMem == IntPtr.Zero)
                {
                    CloseHandle(hProc);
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
                    int limit = Math.Min(count, 120);
                    byte[] inBuf = new byte[16];
                    byte[] outBuf = new byte[16];

                    for (int i = 0; i < limit; i++)
                    {
                        Array.Clear(inBuf, 0, 16);
                        BitConverter.GetBytes(LVIR_ICON).CopyTo(inBuf, 0);

                        int written;
                        if (!WriteProcessMemory(hProc, remoteMem, inBuf, 16, out written))
                            continue;

                        IntPtr ok = SendMessage(lv, LVM_GETITEMRECT, (IntPtr)i, remoteMem);
                        if (ok == IntPtr.Zero)
                            continue;

                        int read;
                        if (!ReadProcessMemory(hProc, remoteMem, outBuf, 16, out read))
                            continue;

                        int lPx = BitConverter.ToInt32(outBuf, 0) + origin.X;
                        int tPx = BitConverter.ToInt32(outBuf, 4) + origin.Y;
                        int rPx = BitConverter.ToInt32(outBuf, 8) + origin.X;
                        int bPx = BitConverter.ToInt32(outBuf, 12) + origin.Y;

                        Point tl = fromDevice.Transform(new Point(lPx, tPx));
                        Point br = fromDevice.Transform(new Point(rPx, bPx));

                        double w = br.X - tl.X;
                        double h = br.Y - tl.Y;
                        if (w >= 16 && h >= 16 && tl.X >= workArea.Left - 20 && br.X <= workArea.Right + 20
                            && tl.Y >= workArea.Top + 10 && br.Y <= workArea.Bottom)
                        {
                            result.Add(new Rect(tl.X, tl.Y, w, h));
                        }
                    }
                }
                finally
                {
                    VirtualFreeEx(hProc, remoteMem, 0, 0x8000);
                    CloseHandle(hProc);
                }
            }
            catch
            {
                // Ignore inter-process read errors and fall back safely
            }

            return result;
        }
    }

    public class PetAssets : IDisposable
    {
        public Dictionary<string, BitmapImage> Sprites { get; private set; }
        public List<PhraseEntry> Phrases { get; private set; }
        public byte[] IconBytes { get; private set; }

        private SoundPlayer _soundPlayer;
        private MemoryStream _soundStream;

        public PetAssets()
        {
            Sprites = new Dictionary<string, BitmapImage>();
            Phrases = new List<PhraseEntry>();
            LoadAll();
        }

        private void LoadAll()
        {
            string[] spriteKeys =
            {
                "idle", "talk",
                "walk_c1", "walk_p1", "walk_c2", "walk_p2",
                "bf_crouch", "bf_launch", "bf_tuck", "bf_land",
                "pk_sprint", "pk_vault", "pk_leap", "pk_land"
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
                using (Stream wavStream = asm.GetManifestResourceStream(def.ResourceName))
                {
                    if (wavStream == null)
                        throw new InvalidOperationException("Missing embedded audio: " + def.ResourceName);

                    using (var ms = new MemoryStream())
                    {
                        wavStream.CopyTo(ms);
                        def.AudioBytes = ms.ToArray();
                    }
                }
                Phrases.Add(def);
            }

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
        private WinForms.MenuItem _trayParkourAutoItem;
        private WinForms.MenuItem _trayBackflipAutoItem;
        private WinForms.MenuItem _trayPauseItem;
        private WinForms.MenuItem _trayTopmostItem;
        private WinForms.MenuItem _traySizeSmallItem;
        private WinForms.MenuItem _traySizeMediumItem;
        private WinForms.MenuItem _traySizeLargeItem;

        public double ScaleFactor { get; private set; }
        public bool IsPaused { get; private set; }
        public bool AutoBackflipEnabled { get; private set; }
        public bool AutoParkourEnabled { get; private set; }
        public bool Topmost { get; private set; }
        public int PetCount { get { return _pets.Count; } }

        public PetManager()
        {
            ScaleFactor = 0.42;
            IsPaused = false;
            AutoBackflipEnabled = true;
            AutoParkourEnabled = true;
            Topmost = true;

            _assets = new PetAssets();
            BuildTrayIcon();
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
            trayMenu.MenuItems.Add("Сказать случайную фразу", (s, e) => Dispatch(SayRandomFromAny));
            trayMenu.MenuItems.Add("Запаркурить по иконкам!", (s, e) => Dispatch(TriggerAllParkour));
            trayMenu.MenuItems.Add("Сделать сальто всем!", (s, e) => Dispatch(TriggerAllBackflip));
            trayMenu.MenuItems.Add("-");

            _trayParkourAutoItem = new WinForms.MenuItem("Паркур по иконкам (авто)", (s, e) => Dispatch(ToggleAutoParkourAll))
            {
                Checked = true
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
            SyncMenuStates();
            return win;
        }

        public void SpawnMultiple(int count)
        {
            for (int i = 0; i < count; i++)
            {
                if (_pets.Count >= MaxPets) break;
                SpawnIlya(null, null);
            }
        }

        public void RemoveIlya(IlyaWindow win)
        {
            if (_pets.Count <= 1) return;
            _pets.Remove(win);
            win.ClosePet();
            SyncMenuStates();
        }

        public void RemoveExtraIlyas()
        {
            while (_pets.Count > 1)
            {
                int lastIdx = _pets.Count - 1;
                var win = _pets[lastIdx];
                _pets.RemoveAt(lastIdx);
                win.ClosePet();
            }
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
            SyncMenuStates();
        }

        public void TogglePauseAll()
        {
            IsPaused = !IsPaused;
            foreach (var pet in _pets)
                pet.SetPaused(IsPaused);
            SyncMenuStates();
        }

        public void ToggleAutoBackflipAll()
        {
            AutoBackflipEnabled = !AutoBackflipEnabled;
            foreach (var pet in _pets)
                pet.SetAutoBackflip(AutoBackflipEnabled);
            SyncMenuStates();
        }

        public void ToggleAutoParkourAll()
        {
            AutoParkourEnabled = !AutoParkourEnabled;
            foreach (var pet in _pets)
                pet.SetAutoParkour(AutoParkourEnabled);
            SyncMenuStates();
        }

        public void ToggleTopmostAll()
        {
            Topmost = !Topmost;
            foreach (var pet in _pets)
                pet.Topmost = Topmost;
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

            if (_trayRemoveExtrasItem != null) _trayRemoveExtrasItem.Enabled = hasMultiple;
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

        public void ExitAll()
        {
            foreach (var pet in _pets)
                pet.ClosePet();
            _pets.Clear();
            Dispose();
            if (Application.Current != null)
                Application.Current.Shutdown();
        }

        public void Dispose()
        {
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
                var first = manager.SpawnIlya(null, null);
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
        private int _lastPhraseIndex = -1;

        private Image _spriteImage;
        private RotateTransform _spriteRotate;
        private ScaleTransform _spriteFlip;
        private TranslateTransform _spriteBounce;
        private Ellipse _shadowEllipse;
        private ScaleTransform _shadowScale;
        private Grid _bubbleContainer;
        private Border _bubbleBorder;
        private TextBlock _bubbleTextBlock;

        private MenuItem _ctxRemoveThisItem;
        private MenuItem _ctxRemoveExtrasItem;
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
        private int _walkStepIndex;

        private PetState _state = PetState.Idle;
        private PetState _stateBeforeFlip = PetState.Idle;
        private double _flipElapsed;
        private bool _isUserPaused;
        private bool _autoBackflipEnabled;
        private bool _autoParkourEnabled;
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

        private bool _isMouseDown;
        private bool _isDragging;
        private Point _dragStartScreenDip;
        private Point _windowStartPos;

        public IlyaWindow(PetManager manager, PetAssets assets, int petId, bool isFirst, double? nearX, double? nearY)
        {
            _manager = manager;
            _assets = assets;
            _rng = new Random(Environment.TickCount ^ (petId * 7919));

            _scaleFactor = manager.ScaleFactor;
            _isUserPaused = manager.IsPaused;
            _autoBackflipEnabled = manager.AutoBackflipEnabled;
            _autoParkourEnabled = manager.AutoParkourEnabled;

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

            _loopTimer = new DispatcherTimer(DispatcherPriority.Render);
            _loopTimer.Interval = TimeSpan.FromMilliseconds(16);
            _loopTimer.Tick += OnLoopTick;
            _loopTimer.Start();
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

            charHost.Children.Add(_shadowEllipse);
            charHost.Children.Add(_spriteImage);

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

            var sayItem = new MenuItem { Header = "Сказать случайную фразу" };
            sayItem.Click += (s, e) => SayRandomPhrase();
            menu.Items.Add(sayItem);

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

            menu.Items.Add(new Separator());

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
                if (_state == PetState.Backflip || _state == PetState.Parkour)
                {
                    _parkourRoute.Clear();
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

        private void BuildParkourRoute()
        {
            _parkourRoute.Clear();
            List<Rect> icons = DesktopIconReader.GetDesktopIconRects(this);
            Rect workArea = SystemParameters.WorkArea;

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
                if (_state != PetState.Talking)
                    _bubbleContainer.Visibility = Visibility.Hidden;
            };
            _bubbleContainer.BeginAnimation(OpacityProperty, fadeOut);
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

            if (_isUserPaused || _state == PetState.Paused)
                return;

            if (_state == PetState.Idle)
            {
                _currentBounceY += (0.0 - _currentBounceY) * Math.Min(1.0, dt * 14.0);
                _currentTilt += (0.0 - _currentTilt) * Math.Min(1.0, dt * 14.0);
                _spriteBounce.Y = _currentBounceY;
                _spriteRotate.Angle = _currentTilt;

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
                _spriteBounce.Y = _currentBounceY;
                _spriteRotate.Angle = _currentTilt;
            }
        }

        public void ClosePet()
        {
            _loopTimer.Stop();
            Close();
        }
    }
}
