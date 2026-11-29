using System;
using System.Collections;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.Drawing.Imaging;
using System.IO;
using System.Linq;
using System.Media;
using System.Net;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Speech.Synthesis;
using System.Text;
using System.Threading;
using System.Web.Script.Serialization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using WinRtSynth = Windows.Media.SpeechSynthesis.SpeechSynthesizer;
using Windows.Foundation;
using Windows.Media.SpeechSynthesis;
using Windows.Storage.Streams;

namespace RuchnoyIlya
{
    public class AppConfig
    {
        public string ApiKey { get; set; }
        public string Model { get; set; }
        public string HfToken { get; set; }
        public bool UseClonedVoice { get; set; }
        public bool SpeakReplies { get; set; }
        public bool ConfirmShellCommands { get; set; }
        public string SttDirectory { get; set; }

        public AppConfig()
        {
            ApiKey = "";
            Model = "gemini-3.1-flash-lite";
            HfToken = "";
            UseClonedVoice = true;
            SpeakReplies = true;
            ConfirmShellCommands = true;
            SttDirectory = "";
        }

        public static string GetConfigPath()
        {
            string dir = Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
                "RuchnoyIlya");
            Directory.CreateDirectory(dir);
            return Path.Combine(dir, "config.json");
        }

        public static AppConfig Load()
        {
            try
            {
                string path = GetConfigPath();
                if (!File.Exists(path))
                    return new AppConfig();

                string json = File.ReadAllText(path, Encoding.UTF8);
                var ser = new JavaScriptSerializer();
                var cfg = ser.Deserialize<AppConfig>(json);
                if (cfg == null) return new AppConfig();
                if (string.IsNullOrWhiteSpace(cfg.Model) || cfg.Model == "gemini-2.5-flash")
                    cfg.Model = "gemini-3.1-flash-lite";
                return cfg;
            }
            catch
            {
                return new AppConfig();
            }
        }

        public void Save()
        {
            var ser = new JavaScriptSerializer();
            string json = ser.Serialize(this);
            File.WriteAllText(GetConfigPath(), json, Encoding.UTF8);
        }
    }

    public static class WhisperStt
    {
        public static bool TryResolvePaths(AppConfig cfg, out string sttDir, out string whisperRelPath, out string modelRelPath)
        {
            sttDir = null;
            whisperRelPath = null;
            modelRelPath = null;

            var candidates = new List<string>();
            if (cfg != null && !string.IsNullOrWhiteSpace(cfg.SttDirectory))
                candidates.Add(cfg.SttDirectory);

            candidates.Add(Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "stt"));
            candidates.Add(Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                "RuchnoyIlya", "stt"));

            foreach (string dir in candidates)
            {
                if (string.IsNullOrWhiteSpace(dir) || !Directory.Exists(dir))
                    continue;

                string exeRel = null;
                if (File.Exists(Path.Combine(dir, "Release", "whisper-cli.exe")))
                    exeRel = @"Release\whisper-cli.exe";
                else if (File.Exists(Path.Combine(dir, "whisper-cli.exe")))
                    exeRel = "whisper-cli.exe";

                if (exeRel == null)
                    continue;

                string modRel = null;
                if (File.Exists(Path.Combine(dir, "ggml-small-q5_1.bin")))
                    modRel = "ggml-small-q5_1.bin";
                else
                {
                    string[] bins = Directory.GetFiles(dir, "ggml-*.bin");
                    if (bins.Length > 0)
                        modRel = Path.GetFileName(bins[0]);
                }

                if (modRel != null)
                {
                    sttDir = dir;
                    whisperRelPath = exeRel;
                    modelRelPath = modRel;
                    return true;
                }
            }
            return false;
        }

        public static string TranscribeWav(byte[] wavBytes, AppConfig cfg, out string error)
        {
            error = null;
            string sttDir, exeRel, modelRel;
            if (!TryResolvePaths(cfg, out sttDir, out exeRel, out modelRel))
            {
                error = "Не найдена модель распознавания речи (папка stt с whisper-cli.exe и ggml-*.bin).";
                return null;
            }

            string inputName = "cmd_input.wav";
            string inputFull = Path.Combine(sttDir, inputName);

            try
            {
                File.WriteAllBytes(inputFull, wavBytes);

                int threads = Math.Max(2, Math.Min(8, Environment.ProcessorCount));
                var psi = new ProcessStartInfo
                {
                    FileName = Path.Combine(sttDir, exeRel),
                    Arguments = "-m \"" + modelRel + "\" -l ru -t " + threads + " -bs 1 -bo 1 -nt -np -f \"" + inputName + "\"",
                    WorkingDirectory = sttDir,
                    UseShellExecute = false,
                    CreateNoWindow = true,
                    RedirectStandardOutput = true,
                    RedirectStandardError = true,
                    StandardOutputEncoding = Encoding.UTF8,
                    StandardErrorEncoding = Encoding.UTF8
                };

                using (var proc = Process.Start(psi))
                {
                    string stdout = proc.StandardOutput.ReadToEnd();
                    string stderr = proc.StandardError.ReadToEnd();
                    if (!proc.WaitForExit(30000))
                    {
                        try { proc.Kill(); } catch { }
                        error = "Таймаут распознавания речи.";
                        return null;
                    }

                    if (proc.ExitCode != 0)
                    {
                        error = "Ошибка whisper-cli (код " + proc.ExitCode + "): " + stderr.Trim();
                        return null;
                    }

                    string text = (stdout ?? "").Replace("[BLANK_AUDIO]", "").Trim();
                    return text;
                }
            }
            catch (Exception ex)
            {
                error = "Ошибка распознавания: " + ex.Message;
                return null;
            }
            finally
            {
                try { if (File.Exists(inputFull)) File.Delete(inputFull); } catch { }
            }
        }
    }

    public class MicRecorder : IDisposable
    {
        [StructLayout(LayoutKind.Sequential)]
        private struct WAVEFORMATEX
        {
            public ushort wFormatTag;
            public ushort nChannels;
            public uint nSamplesPerSec;
            public uint nAvgBytesPerSec;
            public ushort nBlockAlign;
            public ushort wBitsPerSample;
            public ushort cbSize;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct WAVEHDR
        {
            public IntPtr lpData;
            public uint dwBufferLength;
            public uint dwBytesRecorded;
            public IntPtr dwUser;
            public uint dwFlags;
            public uint dwLoops;
            public IntPtr lpNext;
            public IntPtr reserved;
        }

        private delegate void WaveInProc(IntPtr hwi, uint uMsg, IntPtr dwInstance, IntPtr dwParam1, IntPtr dwParam2);

        [DllImport("winmm.dll")]
        private static extern int waveInGetNumDevs();
        [DllImport("winmm.dll")]
        private static extern int waveInOpen(out IntPtr phwi, uint uDeviceID, ref WAVEFORMATEX pwfx, WaveInProc dwCallback, IntPtr dwInstance, uint fdwOpen);
        [DllImport("winmm.dll")]
        private static extern int waveInPrepareHeader(IntPtr hwi, IntPtr pwh, uint cbwh);
        [DllImport("winmm.dll")]
        private static extern int waveInUnprepareHeader(IntPtr hwi, IntPtr pwh, uint cbwh);
        [DllImport("winmm.dll")]
        private static extern int waveInAddBuffer(IntPtr hwi, IntPtr pwh, uint cbwh);
        [DllImport("winmm.dll")]
        private static extern int waveInStart(IntPtr hwi);
        [DllImport("winmm.dll")]
        private static extern int waveInReset(IntPtr hwi);
        [DllImport("winmm.dll")]
        private static extern int waveInClose(IntPtr hwi);

        private const uint WAVE_MAPPER = 0xFFFFFFFF;
        private const uint CALLBACK_FUNCTION = 0x00030000;
        private const uint MM_WIM_DATA = 0x3C0;
        private const int BufferCount = 4;
        private const int BufferBytes = 4096; // 128ms @ 16kHz 16-bit mono

        private readonly object _sync = new object();
        private IntPtr _hWaveIn = IntPtr.Zero;
        private WaveInProc _callbackDelegate;
        private readonly IntPtr[] _hdrPtrs = new IntPtr[BufferCount];
        private readonly IntPtr[] _bufPtrs = new IntPtr[BufferCount];
        private MemoryStream _pcmStream;
        private volatile bool _isRecording;
        private volatile bool _stopRequested;
        private bool _speechStarted;
        private int _silenceMs;
        private int _totalMs;

        public event Action<byte[]> RecordingFinished;
        public bool IsRecording { get { return _isRecording; } }

        public static bool HasMicrophone()
        {
            try { return waveInGetNumDevs() > 0; }
            catch { return false; }
        }

        public bool Start(out string error)
        {
            error = null;
            if (_isRecording) return true;
            if (!HasMicrophone())
            {
                error = "Микрофон не найден в системе.";
                return false;
            }

            _pcmStream = new MemoryStream();
            _speechStarted = false;
            _silenceMs = 0;
            _totalMs = 0;
            _stopRequested = false;

            var fmt = new WAVEFORMATEX
            {
                wFormatTag = 1,
                nChannels = 1,
                nSamplesPerSec = 16000,
                wBitsPerSample = 16,
                nBlockAlign = 2,
                nAvgBytesPerSec = 32000,
                cbSize = 0
            };

            _callbackDelegate = OnWaveInCallback;
            int res = waveInOpen(out _hWaveIn, WAVE_MAPPER, ref fmt, _callbackDelegate, IntPtr.Zero, CALLBACK_FUNCTION);
            if (res != 0 || _hWaveIn == IntPtr.Zero)
            {
                error = "Не удалось открыть микрофон (код " + res + ").";
                return false;
            }

            int hdrSize = Marshal.SizeOf(typeof(WAVEHDR));
            for (int i = 0; i < BufferCount; i++)
            {
                _bufPtrs[i] = Marshal.AllocHGlobal(BufferBytes);
                _hdrPtrs[i] = Marshal.AllocHGlobal(hdrSize);
                var hdr = new WAVEHDR
                {
                    lpData = _bufPtrs[i],
                    dwBufferLength = BufferBytes,
                    dwUser = (IntPtr)i
                };
                Marshal.StructureToPtr(hdr, _hdrPtrs[i], false);
                waveInPrepareHeader(_hWaveIn, _hdrPtrs[i], (uint)hdrSize);
                waveInAddBuffer(_hWaveIn, _hdrPtrs[i], (uint)hdrSize);
            }

            _isRecording = true;
            waveInStart(_hWaveIn);
            return true;
        }

        public void Stop()
        {
            if (!_isRecording || _stopRequested) return;
            _stopRequested = true;
            ThreadPool.QueueUserWorkItem(_ => FinalizeStop());
        }

        private void OnWaveInCallback(IntPtr hwi, uint uMsg, IntPtr dwInstance, IntPtr dwParam1, IntPtr dwParam2)
        {
            if (uMsg != MM_WIM_DATA || !_isRecording || _stopRequested)
                return;

            WAVEHDR hdr = (WAVEHDR)Marshal.PtrToStructure(dwParam1, typeof(WAVEHDR));
            int bytes = (int)hdr.dwBytesRecorded;
            if (bytes > 0)
            {
                byte[] chunk = new byte[bytes];
                Marshal.Copy(hdr.lpData, chunk, 0, bytes);

                double sumSq = 0;
                int samples = bytes / 2;
                for (int i = 0; i < samples; i++)
                {
                    short s = BitConverter.ToInt16(chunk, i * 2);
                    sumSq += (double)s * s;
                }
                double rms = samples > 0 ? Math.Sqrt(sumSq / samples) : 0;

                lock (_sync)
                {
                    if (_pcmStream != null)
                        _pcmStream.Write(chunk, 0, bytes);
                }

                _totalMs += 128;
                if (rms > 320.0)
                {
                    _speechStarted = true;
                    _silenceMs = 0;
                }
                else if (_speechStarted)
                {
                    _silenceMs += 128;
                }

                if ((_speechStarted && _silenceMs >= 1400) || _totalMs >= 12000)
                {
                    Stop();
                    return;
                }
            }

            if (!_stopRequested && _hWaveIn != IntPtr.Zero)
            {
                waveInAddBuffer(_hWaveIn, dwParam1, (uint)Marshal.SizeOf(typeof(WAVEHDR)));
            }
        }

        private void FinalizeStop()
        {
            byte[] wavBytes = null;
            lock (_sync)
            {
                if (!_isRecording) return;
                _isRecording = false;

                if (_hWaveIn != IntPtr.Zero)
                {
                    try { waveInReset(_hWaveIn); } catch { }
                    int hdrSize = Marshal.SizeOf(typeof(WAVEHDR));
                    for (int i = 0; i < BufferCount; i++)
                    {
                        if (_hdrPtrs[i] != IntPtr.Zero)
                        {
                            try { waveInUnprepareHeader(_hWaveIn, _hdrPtrs[i], (uint)hdrSize); } catch { }
                            Marshal.FreeHGlobal(_hdrPtrs[i]);
                            _hdrPtrs[i] = IntPtr.Zero;
                        }
                        if (_bufPtrs[i] != IntPtr.Zero)
                        {
                            Marshal.FreeHGlobal(_bufPtrs[i]);
                            _bufPtrs[i] = IntPtr.Zero;
                        }
                    }
                    try { waveInClose(_hWaveIn); } catch { }
                    _hWaveIn = IntPtr.Zero;
                }

                if (_pcmStream != null)
                {
                    byte[] pcm = _pcmStream.ToArray();
                    _pcmStream.Dispose();
                    _pcmStream = null;
                    wavBytes = WrapWav16kMono(pcm);
                }
            }

            var handler = RecordingFinished;
            if (handler != null && wavBytes != null)
                handler(wavBytes);
        }

        private static byte[] WrapWav16kMono(byte[] pcm)
        {
            using (var ms = new MemoryStream())
            using (var bw = new BinaryWriter(ms))
            {
                bw.Write(Encoding.ASCII.GetBytes("RIFF"));
                bw.Write(36 + pcm.Length);
                bw.Write(Encoding.ASCII.GetBytes("WAVE"));
                bw.Write(Encoding.ASCII.GetBytes("fmt "));
                bw.Write(16);
                bw.Write((short)1);
                bw.Write((short)1);
                bw.Write(16000);
                bw.Write(32000);
                bw.Write((short)2);
                bw.Write((short)16);
                bw.Write(Encoding.ASCII.GetBytes("data"));
                bw.Write(pcm.Length);
                bw.Write(pcm);
                return ms.ToArray();
            }
        }

        public void Dispose()
        {
            _stopRequested = true;
            FinalizeStop();
        }
    }

    public class AppWindowInfo
    {
        public IntPtr Handle { get; set; }
        public string Title { get; set; }
        public string ProcessName { get; set; }
        public Rect BoundsDip { get; set; }
        public bool IsMinimized { get; set; }
    }

    public static class WindowTracker
    {
        [StructLayout(LayoutKind.Sequential)]
        private struct RECT { public int Left, Top, Right, Bottom; }

        private delegate bool EnumWindowsProc(IntPtr hWnd, IntPtr lParam);

        [DllImport("user32.dll")] private static extern bool EnumWindows(EnumWindowsProc lpEnumFunc, IntPtr lParam);
        [DllImport("user32.dll")] private static extern bool IsWindowVisible(IntPtr hWnd);
        [DllImport("user32.dll")] private static extern bool IsIconic(IntPtr hWnd);
        [DllImport("user32.dll", CharSet = CharSet.Auto)] private static extern int GetWindowText(IntPtr hWnd, StringBuilder lpString, int nMaxCount);
        [DllImport("user32.dll", CharSet = CharSet.Auto)] private static extern int GetClassName(IntPtr hWnd, StringBuilder lpClassName, int nMaxCount);
        [DllImport("user32.dll")] private static extern bool GetWindowRect(IntPtr hWnd, out RECT lpRect);
        [DllImport("user32.dll")] private static extern uint GetWindowThreadProcessId(IntPtr hWnd, out uint lpdwProcessId);
        [DllImport("dwmapi.dll")] private static extern int DwmGetWindowAttribute(IntPtr hwnd, int dwAttribute, out int pvAttribute, int cbAttribute);
        [DllImport("dwmapi.dll")] private static extern int DwmGetWindowAttribute(IntPtr hwnd, int dwAttribute, out RECT pvAttribute, int cbAttribute);

        private const int DWMWA_EXTENDED_FRAME_BOUNDS = 9;
        private const int DWMWA_CLOAKED = 14;

        public static List<AppWindowInfo> GetOpenWindows(Visual visual)
        {
            var list = new List<AppWindowInfo>();
            int selfPid = Process.GetCurrentProcess().Id;

            Matrix fromDevice = Matrix.Identity;
            if (visual != null)
            {
                var src = PresentationSource.FromVisual(visual);
                if (src != null && src.CompositionTarget != null)
                    fromDevice = src.CompositionTarget.TransformFromDevice;
            }

            EnumWindows((hWnd, _) =>
            {
                if (!IsWindowVisible(hWnd)) return true;

                int cloaked = 0;
                try { if (DwmGetWindowAttribute(hWnd, DWMWA_CLOAKED, out cloaked, 4) == 0 && cloaked != 0) return true; }
                catch { }

                uint pid;
                GetWindowThreadProcessId(hWnd, out pid);
                if ((int)pid == selfPid) return true;

                var clsSb = new StringBuilder(128);
                GetClassName(hWnd, clsSb, clsSb.Capacity);
                string cls = clsSb.ToString();
                if (cls == "Progman" || cls == "WorkerW" || cls == "Shell_TrayWnd" ||
                    cls == "Shell_SecondaryTrayWnd" || cls == "Windows.UI.Core.CoreWindow")
                    return true;

                var titleSb = new StringBuilder(256);
                GetWindowText(hWnd, titleSb, titleSb.Capacity);
                string title = titleSb.ToString().Trim();
                if (string.IsNullOrEmpty(title)) return true;

                RECT rc;
                try
                {
                    if (DwmGetWindowAttribute(hWnd, DWMWA_EXTENDED_FRAME_BOUNDS, out rc, Marshal.SizeOf(typeof(RECT))) != 0)
                        GetWindowRect(hWnd, out rc);
                }
                catch
                {
                    GetWindowRect(hWnd, out rc);
                }

                var tl = fromDevice.Transform(new System.Windows.Point(rc.Left, rc.Top));
                var br = fromDevice.Transform(new System.Windows.Point(rc.Right, rc.Bottom));
                double w = br.X - tl.X;
                double h = br.Y - tl.Y;
                bool minimized = IsIconic(hWnd);

                if (!minimized && (w < 120 || h < 70)) return true;

                string procName = "";
                try { procName = Process.GetProcessById((int)pid).ProcessName; } catch { }

                list.Add(new AppWindowInfo
                {
                    Handle = hWnd,
                    Title = title,
                    ProcessName = procName,
                    BoundsDip = minimized ? Rect.Empty : new Rect(tl.X, tl.Y, w, h),
                    IsMinimized = minimized
                });
                return true;
            }, IntPtr.Zero);

            return list;
        }

        public static AppWindowInfo FindWindow(string query, Visual visual)
        {
            if (string.IsNullOrWhiteSpace(query)) return null;
            string q = query.Trim().ToLowerInvariant();

            var aliasMap = new Dictionary<string, string[]>
            {
                { "блокнот", new[] { "notepad" } },
                { "хром", new[] { "chrome" } },
                { "браузер", new[] { "chrome", "msedge", "firefox", "opera", "yandex" } },
                { "телеграм", new[] { "telegram" } },
                { "телега", new[] { "telegram" } },
                { "дискорд", new[] { "discord" } },
                { "проводник", new[] { "explorer" } },
                { "калькулятор", new[] { "calc", "calculator" } },
                { "стим", new[] { "steam" } },
                { "вс код", new[] { "code" } },
                { "vscode", new[] { "code" } }
            };

            var needles = new List<string> { q };
            string[] mapped;
            if (aliasMap.TryGetValue(q, out mapped))
                needles.AddRange(mapped);

            List<AppWindowInfo> windows = GetOpenWindows(visual);
            foreach (string needle in needles)
            {
                foreach (var w in windows)
                {
                    if ((w.ProcessName ?? "").ToLowerInvariant().Contains(needle) ||
                        (w.Title ?? "").ToLowerInvariant().Contains(needle))
                        return w;
                }
            }
            return null;
        }
    }

    public static class PcController
    {
        [DllImport("user32.dll")] private static extern void keybd_event(byte bVk, byte bScan, uint dwFlags, UIntPtr dwExtraInfo);
        [DllImport("user32.dll")] private static extern void mouse_event(uint dwFlags, int dx, int dy, int dwData, UIntPtr dwExtraInfo);
        [DllImport("user32.dll")] private static extern bool SetCursorPos(int x, int y);
        [DllImport("user32.dll")] private static extern bool LockWorkStation();
        [DllImport("user32.dll")] private static extern bool SetForegroundWindow(IntPtr hWnd);
        [DllImport("user32.dll")] private static extern bool ShowWindow(IntPtr hWnd, int nCmdShow);
        [DllImport("user32.dll")] private static extern bool PostMessage(IntPtr hWnd, uint Msg, IntPtr wParam, IntPtr lParam);
        [DllImport("user32.dll")] private static extern bool MoveWindow(IntPtr hWnd, int X, int Y, int nWidth, int nHeight, bool bRepaint);

        private const uint KEYEVENTF_KEYUP = 0x0002;
        private const uint MOUSEEVENTF_LEFTDOWN = 0x0002;
        private const uint MOUSEEVENTF_LEFTUP = 0x0004;
        private const uint MOUSEEVENTF_WHEEL = 0x0800;
        private const uint WM_CLOSE = 0x0010;
        private const int SW_MINIMIZE = 6;
        private const int SW_MAXIMIZE = 3;
        private const int SW_RESTORE = 9;
        private const byte VK_VOLUME_MUTE = 0xAD;
        private const byte VK_VOLUME_DOWN = 0xAE;
        private const byte VK_VOLUME_UP = 0xAF;
        private const byte VK_MEDIA_NEXT_TRACK = 0xB0;
        private const byte VK_MEDIA_PREV_TRACK = 0xB1;
        private const byte VK_MEDIA_PLAY_PAUSE = 0xB3;
        private const byte VK_LWIN = 0x5B;
        private const byte VK_D = 0x44;
        private const byte VK_CONTROL = 0x11;
        private const byte VK_MENU = 0x12;
        private const byte VK_SHIFT = 0x10;
        private const byte VK_RETURN = 0x0D;
        private const byte VK_V = 0x56;

        private static void PressVk(byte vk)
        {
            keybd_event(vk, 0, 0, UIntPtr.Zero);
            keybd_event(vk, 0, KEYEVENTF_KEYUP, UIntPtr.Zero);
        }

        private static bool ActivateWindow(string target, PetManager manager, out AppWindowInfo winInfo)
        {
            winInfo = null;
            if (string.IsNullOrWhiteSpace(target)) return true;

            Visual vis = manager.GetPrimaryVisual();
            winInfo = WindowTracker.FindWindow(target, vis);
            if (winInfo == null) return false;

            if (winInfo.IsMinimized)
                ShowWindow(winInfo.Handle, SW_RESTORE);
            SetForegroundWindow(winInfo.Handle);
            Thread.Sleep(180);
            return true;
        }

        public static string ExecuteTool(string name, Dictionary<string, object> args, PetManager manager, AppConfig cfg)
        {
            try
            {
                if (name == "list_open_windows")
                {
                    List<AppWindowInfo> wins = WindowTracker.GetOpenWindows(manager.GetPrimaryVisual());
                    if (wins.Count == 0) return "Открытых окон приложений не найдено.";
                    var lines = new List<string>();
                    int max = Math.Min(wins.Count, 15);
                    for (int i = 0; i < max; i++)
                    {
                        var w = wins[i];
                        lines.Add((i + 1) + ". [" + w.ProcessName + "] " + w.Title + (w.IsMinimized ? " (свёрнуто)" : ""));
                    }
                    return string.Join("\n", lines);
                }
                if (name == "control_window")
                {
                    string target = GetStr(args, "target");
                    string action = GetStr(args, "action").Trim().ToLowerInvariant();
                    AppWindowInfo win = WindowTracker.FindWindow(target, manager.GetPrimaryVisual());
                    if (win == null) return "Окно '" + target + "' не найдено среди открытых.";

                    if (action == "focus" || action == "activate")
                    {
                        if (win.IsMinimized) ShowWindow(win.Handle, SW_RESTORE);
                        SetForegroundWindow(win.Handle);
                        return "Переключил на окно: " + win.Title;
                    }
                    if (action == "minimize") { ShowWindow(win.Handle, SW_MINIMIZE); return "Свернул: " + win.Title; }
                    if (action == "maximize") { ShowWindow(win.Handle, SW_MAXIMIZE); SetForegroundWindow(win.Handle); return "Развернул: " + win.Title; }
                    if (action == "restore") { ShowWindow(win.Handle, SW_RESTORE); SetForegroundWindow(win.Handle); return "Восстановил: " + win.Title; }
                    if (action == "close") { PostMessage(win.Handle, WM_CLOSE, IntPtr.Zero, IntPtr.Zero); return "Закрываю: " + win.Title; }
                    if (action == "snap_left" || action == "snap_right")
                    {
                        if (win.IsMinimized) ShowWindow(win.Handle, SW_RESTORE);
                        int sw = System.Windows.Forms.Screen.PrimaryScreen.WorkingArea.Width;
                        int sh = System.Windows.Forms.Screen.PrimaryScreen.WorkingArea.Height;
                        int sx = System.Windows.Forms.Screen.PrimaryScreen.WorkingArea.Left;
                        int sy = System.Windows.Forms.Screen.PrimaryScreen.WorkingArea.Top;
                        int x = (action == "snap_left") ? sx : sx + sw / 2;
                        MoveWindow(win.Handle, x, sy, sw / 2, sh, true);
                        SetForegroundWindow(win.Handle);
                        return "Разместил окно: " + win.Title;
                    }
                    return "Неизвестное действие: " + action;
                }
                if (name == "type_text")
                {
                    string text = GetStr(args, "text");
                    string target = GetStr(args, "target");
                    bool pressEnter = GetBool(args, "press_enter", false);
                    if (string.IsNullOrEmpty(text)) return "Пустой текст";

                    AppWindowInfo win;
                    if (!string.IsNullOrWhiteSpace(target) && !ActivateWindow(target, manager, out win))
                        return "Окно '" + target + "' не найдено.";

                    Application.Current.Dispatcher.Invoke(() =>
                    {
                        Clipboard.SetText(text);
                    });
                    Thread.Sleep(50);
                    keybd_event(VK_CONTROL, 0, 0, UIntPtr.Zero);
                    keybd_event(VK_V, 0, 0, UIntPtr.Zero);
                    keybd_event(VK_V, 0, KEYEVENTF_KEYUP, UIntPtr.Zero);
                    keybd_event(VK_CONTROL, 0, KEYEVENTF_KEYUP, UIntPtr.Zero);
                    if (pressEnter)
                    {
                        Thread.Sleep(50);
                        PressVk(VK_RETURN);
                    }
                    return "Текст введён" + (pressEnter ? " и отправлен (Enter)" : "");
                }
                if (name == "send_hotkey")
                {
                    string keys = GetStr(args, "keys");
                    string target = GetStr(args, "target");
                    AppWindowInfo win;
                    if (!string.IsNullOrWhiteSpace(target) && !ActivateWindow(target, manager, out win))
                        return "Окно '" + target + "' не найдено.";

                    if (!SendHotkeyString(keys))
                        return "Не удалось распознать комбинацию клавиш: " + keys;
                    return "Нажато сочетание: " + keys;
                }
                if (name == "mouse_action")
                {
                    string action = GetStr(args, "action").Trim().ToLowerInvariant();
                    string target = GetStr(args, "target");
                    AppWindowInfo win = null;
                    if (!string.IsNullOrWhiteSpace(target) && !ActivateWindow(target, manager, out win))
                        return "Окно '" + target + "' не найдено.";

                    if (win != null && !win.BoundsDip.IsEmpty)
                    {
                        var src = PresentationSource.FromVisual(manager.GetPrimaryVisual());
                        Matrix toDev = (src != null && src.CompositionTarget != null) ? src.CompositionTarget.TransformToDevice : Matrix.Identity;
                        var centerPx = toDev.Transform(new System.Windows.Point(win.BoundsDip.Left + win.BoundsDip.Width * 0.5, win.BoundsDip.Top + win.BoundsDip.Height * 0.5));
                        SetCursorPos((int)centerPx.X, (int)centerPx.Y);
                        Thread.Sleep(40);
                    }

                    if (action == "scroll_down") { mouse_event(MOUSEEVENTF_WHEEL, 0, 0, -480, UIntPtr.Zero); return "Прокручено вниз"; }
                    if (action == "scroll_up") { mouse_event(MOUSEEVENTF_WHEEL, 0, 0, 480, UIntPtr.Zero); return "Прокручено вверх"; }
                    if (action == "click_center")
                    {
                        mouse_event(MOUSEEVENTF_LEFTDOWN, 0, 0, 0, UIntPtr.Zero);
                        mouse_event(MOUSEEVENTF_LEFTUP, 0, 0, 0, UIntPtr.Zero);
                        return "Клик выполнен";
                    }
                    return "Неизвестное действие мыши: " + action;
                }
                if (name == "ilya_interact_with_app")
                {
                    string target = GetStr(args, "target");
                    AppWindowInfo win = WindowTracker.FindWindow(target, manager.GetPrimaryVisual());
                    if (win == null) return "Открытое окно '" + target + "' не найдено.";

                    if (win.IsMinimized)
                    {
                        ShowWindow(win.Handle, SW_RESTORE);
                        Thread.Sleep(220);
                        win = WindowTracker.FindWindow(target, manager.GetPrimaryVisual());
                    }
                    if (win == null || win.BoundsDip.IsEmpty) return "Не удалось получить координаты окна.";

                    Rect b = win.BoundsDip;
                    Application.Current.Dispatcher.Invoke(() => manager.TriggerJumpToWindow(b));
                    return "Илья запрыгнул на окно: " + win.Title;
                }
                if (name == "open_app")
                {
                    string app = GetStr(args, "app_name").Trim().ToLowerInvariant();
                    return OpenApp(app);
                }
                if (name == "open_url")
                {
                    string url = GetStr(args, "url").Trim();
                    if (!url.StartsWith("http://", StringComparison.OrdinalIgnoreCase) &&
                        !url.StartsWith("https://", StringComparison.OrdinalIgnoreCase))
                    {
                        url = "https://" + url;
                    }
                    Process.Start(new ProcessStartInfo(url) { UseShellExecute = true });
                    return "Открыт сайт: " + url;
                }
                if (name == "media_control")
                {
                    string action = GetStr(args, "action").Trim().ToLowerInvariant();
                    int steps = GetInt(args, "steps", 3);
                    steps = Math.Max(1, Math.Min(15, steps));

                    if (action == "volume_up") { for (int i = 0; i < steps; i++) PressVk(VK_VOLUME_UP); return "Громкость увеличена"; }
                    if (action == "volume_down") { for (int i = 0; i < steps; i++) PressVk(VK_VOLUME_DOWN); return "Громкость уменьшена"; }
                    if (action == "mute") { PressVk(VK_VOLUME_MUTE); return "Звук переключён"; }
                    if (action == "play_pause") { PressVk(VK_MEDIA_PLAY_PAUSE); return "Воспроизведение/пауза переключены"; }
                    if (action == "next_track") { PressVk(VK_MEDIA_NEXT_TRACK); return "Следующий трек"; }
                    if (action == "prev_track") { PressVk(VK_MEDIA_PREV_TRACK); return "Предыдущий трек"; }
                    return "Неизвестное медиа-действие: " + action;
                }
                if (name == "window_control")
                {
                    string action = GetStr(args, "action").Trim().ToLowerInvariant();
                    if (action == "minimize_all")
                    {
                        keybd_event(VK_LWIN, 0, 0, UIntPtr.Zero);
                        keybd_event(VK_D, 0, 0, UIntPtr.Zero);
                        keybd_event(VK_D, 0, KEYEVENTF_KEYUP, UIntPtr.Zero);
                        keybd_event(VK_LWIN, 0, KEYEVENTF_KEYUP, UIntPtr.Zero);
                        return "Окна свёрнуты";
                    }
                    if (action == "screenshot")
                    {
                        string shotsDir = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.MyPictures), "RuchnoyIlya_Screenshots");
                        Directory.CreateDirectory(shotsDir);
                        string file = Path.Combine(shotsDir, "shot_" + DateTime.Now.ToString("yyyyMMdd_HHmmss") + ".png");
                        int w = (int)SystemParameters.PrimaryScreenWidth;
                        int h = (int)SystemParameters.PrimaryScreenHeight;
                        using (var bmp = new Bitmap(w, h))
                        using (var g = Graphics.FromImage(bmp))
                        {
                            g.CopyFromScreen(0, 0, 0, 0, new System.Drawing.Size(w, h));
                            bmp.Save(file, ImageFormat.Png);
                        }
                        return "Скриншот сохранён: " + file;
                    }
                    if (action == "lock_screen")
                    {
                        LockWorkStation();
                        return "Экран заблокирован";
                    }
                    return "Неизвестное действие с окнами: " + action;
                }
                if (name == "ilya_control")
                {
                    string action = GetStr(args, "action").Trim().ToLowerInvariant();
                    int count = GetInt(args, "count", 1);
                    Application.Current.Dispatcher.Invoke(() =>
                    {
                        if (action == "backflip") manager.TriggerAllBackflip();
                        else if (action == "parkour") manager.TriggerAllParkour();
                        else if (action == "steal_icon") manager.TriggerStealIconAny();
                        else if (action == "return_icons") manager.ReturnAllPocketIcons();
                        else if (action == "spawn") manager.SpawnMultiple(Math.Max(1, Math.Min(10, count)));
                        else if (action == "remove_extras") manager.RemoveExtraIlyas();
                        else if (action == "pause") { if (!manager.IsPaused) manager.TogglePauseAll(); }
                        else if (action == "resume") { if (manager.IsPaused) manager.TogglePauseAll(); }
                        else if (action == "say_random") manager.SayRandomFromAny();
                    });
                    return "Выполнено действие Ильи: " + action;
                }
                if (name == "run_powershell")
                {
                    string cmd = GetStr(args, "command");
                    string desc = GetStr(args, "description");
                    if (string.IsNullOrWhiteSpace(cmd)) return "Пустая команда";

                    if (cfg.ConfirmShellCommands)
                    {
                        MessageBoxResult ans = MessageBoxResult.No;
                        Application.Current.Dispatcher.Invoke(() =>
                        {
                            ans = MessageBox.Show(
                                "Илья хочет выполнить команду на ПК:\n\n" + desc + "\n\nКод:\n" + cmd + "\n\nРазрешить выполнение?",
                                "Ручной Илья — Подтверждение команды",
                                MessageBoxButton.YesNo,
                                MessageBoxImage.Question);
                        });
                        if (ans != MessageBoxResult.Yes)
                            return "Пользователь отменил выполнение команды.";
                    }

                    var psi = new ProcessStartInfo
                    {
                        FileName = "powershell.exe",
                        Arguments = "-NoProfile -ExecutionPolicy Bypass -Command \"" + cmd.Replace("\"", "\\\"") + "\"",
                        UseShellExecute = false,
                        CreateNoWindow = true,
                        RedirectStandardOutput = true,
                        RedirectStandardError = true
                    };
                    using (var p = Process.Start(psi))
                    {
                        string outStr = p.StandardOutput.ReadToEnd();
                        string errStr = p.StandardError.ReadToEnd();
                        p.WaitForExit(15000);
                        string combined = (outStr + " " + errStr).Trim();
                        if (combined.Length > 400) combined = combined.Substring(0, 400);
                        return "Код выхода " + p.ExitCode + (string.IsNullOrEmpty(combined) ? "" : ": " + combined);
                    }
                }
                return "Неизвестный инструмент: " + name;
            }
            catch (Exception ex)
            {
                return "Ошибка выполнения " + name + ": " + ex.Message;
            }
        }

        private static string OpenApp(string app)
        {
            string localApp = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
            string appData = Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData);

            var aliases = new Dictionary<string, string[]>
            {
                { "notepad", new[] { "notepad.exe" } },
                { "блокнот", new[] { "notepad.exe" } },
                { "calc", new[] { "calc.exe" } },
                { "калькулятор", new[] { "calc.exe" } },
                { "explorer", new[] { "explorer.exe" } },
                { "проводник", new[] { "explorer.exe" } },
                { "paint", new[] { "mspaint.exe" } },
                { "cmd", new[] { "cmd.exe" } },
                { "powershell", new[] { "powershell.exe" } },
                { "taskmgr", new[] { "taskmgr.exe" } },
                { "диспетчер задач", new[] { "taskmgr.exe" } },
                { "chrome", new[] { "chrome.exe", @"C:\Program Files\Google\Chrome\Application\chrome.exe", @"C:\Program Files (x86)\Google\Chrome\Application\chrome.exe" } },
                { "хром", new[] { "chrome.exe", @"C:\Program Files\Google\Chrome\Application\chrome.exe" } },
                { "edge", new[] { "msedge.exe" } },
                { "браузер", new[] { "https://google.com" } },
                { "telegram", new[] { Path.Combine(appData, @"Telegram Desktop\Telegram.exe"), Path.Combine(localApp, @"Telegram Desktop\Telegram.exe") } },
                { "телеграм", new[] { Path.Combine(appData, @"Telegram Desktop\Telegram.exe"), Path.Combine(localApp, @"Telegram Desktop\Telegram.exe") } },
                { "discord", new[] { Path.Combine(localApp, @"Discord\Update.exe") } },
                { "дискорд", new[] { Path.Combine(localApp, @"Discord\Update.exe") } },
                { "steam", new[] { @"C:\Program Files (x86)\Steam\steam.exe" } },
                { "стим", new[] { @"C:\Program Files (x86)\Steam\steam.exe" } },
                { "vscode", new[] { Path.Combine(localApp, @"Programs\Microsoft VS Code\Code.exe") } },
                { "code", new[] { Path.Combine(localApp, @"Programs\Microsoft VS Code\Code.exe") } },
                { "spotify", new[] { Path.Combine(appData, @"Spotify\Spotify.exe") } }
            };

            string[] targets;
            if (aliases.TryGetValue(app, out targets))
            {
                foreach (string t in targets)
                {
                    if (t.StartsWith("http") || !t.Contains(@"\") || File.Exists(t))
                    {
                        if (t.EndsWith(@"Discord\Update.exe", StringComparison.OrdinalIgnoreCase))
                            Process.Start(new ProcessStartInfo(t, "--processStart Discord.exe") { UseShellExecute = true });
                        else
                            Process.Start(new ProcessStartInfo(t) { UseShellExecute = true });
                        return "Запущено: " + app;
                    }
                }
            }

            Process.Start(new ProcessStartInfo(app) { UseShellExecute = true });
            return "Запущено: " + app;
        }

        private static bool SendHotkeyString(string keys)
        {
            if (string.IsNullOrWhiteSpace(keys)) return false;
            string[] parts = keys.ToLowerInvariant().Split(new[] { '+' }, StringSplitOptions.RemoveEmptyEntries);
            var vks = new List<byte>();
            foreach (string raw in parts)
            {
                string p = raw.Trim();
                byte vk;
                if (p == "ctrl" || p == "control") vk = VK_CONTROL;
                else if (p == "alt") vk = VK_MENU;
                else if (p == "shift") vk = VK_SHIFT;
                else if (p == "win" || p == "lwin") vk = VK_LWIN;
                else if (p == "enter" || p == "return") vk = VK_RETURN;
                else if (p == "tab") vk = 0x09;
                else if (p == "space") vk = 0x20;
                else if (p == "esc" || p == "escape") vk = 0x1B;
                else if (p == "backspace") vk = 0x08;
                else if (p == "del" || p == "delete") vk = 0x2E;
                else if (p == "left") vk = 0x25;
                else if (p == "up") vk = 0x26;
                else if (p == "right") vk = 0x27;
                else if (p == "down") vk = 0x28;
                else if (p == "home") vk = 0x24;
                else if (p == "end") vk = 0x23;
                else if (p == "pgup" || p == "pageup") vk = 0x21;
                else if (p == "pgdn" || p == "pagedown") vk = 0x22;
                else if (p.StartsWith("f") && p.Length >= 2)
                {
                    int fn;
                    if (!int.TryParse(p.Substring(1), out fn) || fn < 1 || fn > 12) return false;
                    vk = (byte)(0x70 + fn - 1);
                }
                else if (p.Length == 1 && ((p[0] >= 'a' && p[0] <= 'z') || (p[0] >= '0' && p[0] <= '9')))
                {
                    vk = (byte)char.ToUpperInvariant(p[0]);
                }
                else return false;

                vks.Add(vk);
            }

            if (vks.Count == 0) return false;
            foreach (byte k in vks) keybd_event(k, 0, 0, UIntPtr.Zero);
            Thread.Sleep(25);
            for (int i = vks.Count - 1; i >= 0; i--) keybd_event(vks[i], 0, KEYEVENTF_KEYUP, UIntPtr.Zero);
            return true;
        }

        private static bool GetBool(Dictionary<string, object> args, string key, bool defVal)
        {
            object val;
            if (args != null && args.TryGetValue(key, out val) && val != null)
            {
                bool b;
                if (bool.TryParse(val.ToString(), out b)) return b;
            }
            return defVal;
        }

        private static string GetStr(Dictionary<string, object> args, string key)
        {
            object val;
            if (args != null && args.TryGetValue(key, out val) && val != null)
                return val.ToString();
            return "";
        }

        private static int GetInt(Dictionary<string, object> args, string key, int defVal)
        {
            object val;
            if (args != null && args.TryGetValue(key, out val) && val != null)
            {
                int parsed;
                if (int.TryParse(val.ToString(), out parsed))
                    return parsed;
            }
            return defVal;
        }
    }

    public static class GeminiAgent
    {
        public static string RunCommand(string userText, AppConfig cfg, PetManager manager, out string error)
        {
            error = null;
            if (string.IsNullOrWhiteSpace(cfg.ApiKey))
            {
                error = "Не указан ключ Gemini API. Открой «Настройки ИИ» в меню.";
                return null;
            }

            var ser = new JavaScriptSerializer { MaxJsonLength = 4 * 1024 * 1024 };
            var modelCandidates = new List<string>();
            if (!string.IsNullOrWhiteSpace(cfg.Model)) modelCandidates.Add(cfg.Model.Trim());
            foreach (string fb in new[] { "gemini-3.1-flash-lite", "gemini-3.5-flash-lite", "gemini-3.8-flash" })
            {
                if (!modelCandidates.Contains(fb)) modelCandidates.Add(fb);
            }

            var contents = new List<object>
            {
                new Dictionary<string, object>
                {
                    { "role", "user" },
                    { "parts", new object[] { new Dictionary<string, object> { { "text", userText } } } }
                }
            };

            object[] toolDeclarations = BuildToolDeclarations();
            var systemInstruction = new Dictionary<string, object>
            {
                {
                    "parts", new object[]
                    {
                        new Dictionary<string, object>
                        {
                            {
                                "text",
                                "Ты — Ручной Илья, крутой и дружелюбный 2D-помощник на рабочем столе Windows. " +
                                "Ты умеешь управлять приложениями: проверять открытые окна (list_open_windows), переключаться/сворачивать/разворачивать/закрывать окна (control_window), " +
                                "вводить текст в приложения (type_text), нажимать горячие клавиши (send_hotkey), прокручивать (mouse_action), открывать программы/сайты, " +
                                "а также сам физически запрыгивать на окна приложений (ilya_interact_with_app). " +
                                "Отвечай очень кратко по-русски (1 короткое предложение, так как ответ сразу озвучивается голосом)."
                            }
                        }
                    }
                }
            };

            for (int step = 0; step < 4; step++)
            {
                var payload = new Dictionary<string, object>
                {
                    { "systemInstruction", systemInstruction },
                    { "contents", contents },
                    { "tools", new object[] { new Dictionary<string, object> { { "functionDeclarations", toolDeclarations } } } }
                };

                string reqJson = ser.Serialize(payload);
                string respJson = null;
                int httpCode = 0;
                bool postOk = false;

                foreach (string modelName in modelCandidates)
                {
                    string url = "https://generativelanguage.googleapis.com/v1beta/models/" +
                                 Uri.EscapeDataString(modelName) +
                                 ":generateContent?key=" + Uri.EscapeDataString(cfg.ApiKey.Trim());

                    postOk = PostJson(url, reqJson, out respJson, out httpCode, out error);
                    if (postOk) break;
                    if (httpCode != 404 && httpCode != 503 && httpCode != 429) break;
                }

                if (!postOk)
                    return null;

                var root = ser.DeserializeObject(respJson) as Dictionary<string, object>;
                if (root == null || !root.ContainsKey("candidates"))
                {
                    error = "Пустой ответ от Gemini.";
                    return null;
                }

                var candidates = root["candidates"] as object[];
                if (candidates == null || candidates.Length == 0)
                {
                    error = "Нет кандидатов в ответе Gemini.";
                    return null;
                }

                var cand = candidates[0] as Dictionary<string, object>;
                var content = cand["content"] as Dictionary<string, object>;
                var parts = content["parts"] as object[];
                contents.Add(content);

                var functionResponses = new List<object>();
                var textReplies = new List<string>();

                foreach (object pObj in parts)
                {
                    var p = pObj as Dictionary<string, object>;
                    if (p == null) continue;

                    if (p.ContainsKey("text") && p["text"] != null)
                        textReplies.Add(p["text"].ToString());

                    if (p.ContainsKey("functionCall"))
                    {
                        var fc = p["functionCall"] as Dictionary<string, object>;
                        string fnName = fc["name"].ToString();
                        var fnArgs = fc.ContainsKey("args") ? (fc["args"] as Dictionary<string, object>) : new Dictionary<string, object>();
                        string toolResult = PcController.ExecuteTool(fnName, fnArgs, manager, cfg);

                        var frBody = new Dictionary<string, object>
                        {
                            { "name", fnName },
                            { "response", new Dictionary<string, object> { { "result", toolResult } } }
                        };
                        if (fc.ContainsKey("id") && fc["id"] != null)
                            frBody["id"] = fc["id"].ToString();

                        functionResponses.Add(new Dictionary<string, object>
                        {
                            { "functionResponse", frBody }
                        });
                    }
                }

                if (functionResponses.Count == 0)
                {
                    return string.Join(" ", textReplies).Trim();
                }

                contents.Add(new Dictionary<string, object>
                {
                    { "role", "user" },
                    { "parts", functionResponses.ToArray() }
                });
            }

            return "Готово!";
        }

        private static bool PostJson(string url, string json, out string responseBody, out int httpStatus, out string error)
        {
            responseBody = null;
            httpStatus = 0;
            error = null;
            try
            {
                var req = (HttpWebRequest)WebRequest.Create(url);
                req.Method = "POST";
                req.ContentType = "application/json; charset=utf-8";
                req.Timeout = 25000;

                byte[] data = Encoding.UTF8.GetBytes(json);
                req.ContentLength = data.Length;
                using (Stream s = req.GetRequestStream())
                    s.Write(data, 0, data.Length);

                using (var resp = (HttpWebResponse)req.GetResponse())
                using (var sr = new StreamReader(resp.GetResponseStream(), Encoding.UTF8))
                {
                    httpStatus = (int)resp.StatusCode;
                    responseBody = sr.ReadToEnd();
                    return true;
                }
            }
            catch (WebException wex)
            {
                string detail = wex.Message;
                var httpResp = wex.Response as HttpWebResponse;
                if (httpResp != null)
                {
                    httpStatus = (int)httpResp.StatusCode;
                    using (var sr = new StreamReader(httpResp.GetResponseStream(), Encoding.UTF8))
                        detail = sr.ReadToEnd();
                }
                error = "Ошибка Gemini API (" + httpStatus + "): " + (detail.Length > 180 ? detail.Substring(0, 180) : detail);
                return false;
            }
            catch (Exception ex)
            {
                error = "Сетевая ошибка: " + ex.Message;
                return false;
            }
        }

        private static object[] BuildToolDeclarations()
        {
            return new object[]
            {
                Decl("list_open_windows", "Возвращает список всех открытых сейчас окон приложений с названиями и процессами."),
                Decl("control_window", "Управляет открытым окном приложения: focus, minimize, maximize, restore, snap_left, snap_right, close.",
                    Prop("target", "string", "Название окна или процесса (например: chrome, telegram, блокнот)", true),
                    Prop("action", "string", "Действие: focus, minimize, maximize, restore, snap_left, snap_right, close", true)),
                Decl("type_text", "Вводит русский или английский текст в активное окно (или указанное окно target) через буфер обмена и опционально нажимает Enter.",
                    Prop("text", "string", "Текст для ввода", true),
                    Prop("press_enter", "boolean", "Нажать ли Enter после ввода", false),
                    Prop("target", "string", "Необязательное имя окна, в которое нужно переключиться перед вводом", false)),
                Decl("send_hotkey", "Отправляет сочетание клавиш, например ctrl+t, ctrl+w, ctrl+tab, ctrl+s, ctrl+f, f5, alt+tab, alt+f4, enter, space.",
                    Prop("keys", "string", "Сочетание клавиш через +", true),
                    Prop("target", "string", "Необязательное имя окна перед нажатием", false)),
                Decl("mouse_action", "Прокрутка или клик по центру окна: scroll_down, scroll_up, click_center.",
                    Prop("action", "string", "Действие: scroll_down, scroll_up, click_center", true),
                    Prop("target", "string", "Необязательное имя окна", false)),
                Decl("ilya_interact_with_app", "Заставляет самого Илью физически подбежать и запрыгнуть на верхнюю грань открытого окна приложения.",
                    Prop("target", "string", "Имя окна или приложения (например: chrome, telegram, блокнот)", true)),
                Decl("open_app", "Открывает приложение на Windows (chrome, edge, telegram, discord, steam, notepad, calc, explorer, paint, cmd, powershell, vscode, spotify).",
                    Prop("app_name", "string", "Имя программы или русский псевдоним", true)),
                Decl("open_url", "Открывает веб-ссылку или поиск в браузере.",
                    Prop("url", "string", "URL сайта, например https://youtube.com", true)),
                Decl("media_control", "Управляет громкостью и плеером: volume_up, volume_down, mute, play_pause, next_track, prev_track.",
                    Prop("action", "string", "Действие: volume_up, volume_down, mute, play_pause, next_track, prev_track", true),
                    Prop("steps", "integer", "Количество шагов громкости (1-15)", false)),
                Decl("window_control", "Общее управление рабочим столом: minimize_all, screenshot, lock_screen.",
                    Prop("action", "string", "Действие: minimize_all, screenshot, lock_screen", true)),
                Decl("ilya_control", "Управление персонажем Ручной Илья: backflip, parkour, steal_icon (спрятать иконку в карман), return_icons (вернуть иконки из кармана), spawn, remove_extras, pause, resume, say_random.",
                    Prop("action", "string", "Действие: backflip, parkour, steal_icon, return_icons, spawn, remove_extras, pause, resume, say_random", true),
                    Prop("count", "integer", "Количество новых персонажей при spawn", false)),
                Decl("run_powershell", "Выполняет PowerShell-команду для сложных задач на ПК (с подтверждением пользователя).",
                    Prop("command", "string", "Команда PowerShell", true),
                    Prop("description", "string", "Понятное описание что делает команда", true))
            };
        }

        private static Dictionary<string, object> Prop(string name, string type, string desc, bool required)
        {
            return new Dictionary<string, object>
            {
                { "_name", name },
                { "_req", required },
                { "type", type },
                { "description", desc }
            };
        }

        private static Dictionary<string, object> Decl(string name, string desc, params Dictionary<string, object>[] props)
        {
            var pDict = new Dictionary<string, object>();
            var req = new List<string>();
            foreach (var pr in props)
            {
                string pName = pr["_name"].ToString();
                bool isReq = (bool)pr["_req"];
                pr.Remove("_name");
                pr.Remove("_req");
                pDict[pName] = pr;
                if (isReq) req.Add(pName);
            }
            return new Dictionary<string, object>
            {
                { "name", name },
                { "description", desc },
                {
                    "parameters", new Dictionary<string, object>
                    {
                        { "type", "object" },
                        { "properties", pDict },
                        { "required", req.ToArray() }
                    }
                }
            };
        }
    }

    public static class RussianTts
    {
        private const string ChatterboxBase = "https://resembleai-chatterbox-multilingual-tts.hf.space";
        private static SoundPlayer _activePlayer;
        private static readonly object _sync = new object();
        private static string _uploadedRefServerPath;
        private static string _uploadedRefToken = "";

        public static void Stop()
        {
            lock (_sync)
            {
                if (_activePlayer != null)
                {
                    try { _activePlayer.Stop(); } catch { }
                }
            }
        }

        public static void SpeakAsync(string text, AppConfig cfg, Action onAudioStart, Action onFinished)
        {
            if (string.IsNullOrWhiteSpace(text))
            {
                if (onFinished != null) onFinished();
                return;
            }

            ThreadPool.QueueUserWorkItem(_ =>
            {
                try
                {
                    // 1. Try cloned voice from кружок (cached locally or via Chatterbox API)
                    if (cfg == null || cfg.UseClonedVoice)
                    {
                        byte[] clonedWav = TryGetOrSynthesizeClonedVoice(text, cfg);
                        if (clonedWav != null && clonedWav.Length > 44)
                        {
                            if (onAudioStart != null) onAudioStart();
                            PlayWavBytesSync(clonedWav);
                            return;
                        }
                    }

                    // 2. Fallback to local Russian voice (Microsoft Pavel via WinRT / Irina via SAPI)
                    if (onAudioStart != null) onAudioStart();
                    bool playedWinRt = false;
                    try
                    {
                        using (var synth = new WinRtSynth())
                        {
                            var pavel = WinRtSynth.AllVoices.FirstOrDefault(v =>
                                v.DisplayName.IndexOf("Pavel", StringComparison.OrdinalIgnoreCase) >= 0);
                            if (pavel == null)
                            {
                                pavel = WinRtSynth.AllVoices.FirstOrDefault(v =>
                                    v.Language.StartsWith("ru", StringComparison.OrdinalIgnoreCase));
                            }
                            if (pavel != null) synth.Voice = pavel;

                            var op = synth.SynthesizeTextToStreamAsync(text);
                            using (var done = new ManualResetEventSlim(false))
                            {
                                op.Completed = (info, status) => done.Set();
                                done.Wait();
                            }
                            using (SpeechSynthesisStream stream = op.GetResults())
                            {
                                uint size = (uint)stream.Size;
                                byte[] wavBytes = new byte[size];
                                using (var reader = new DataReader(stream.GetInputStreamAt(0)))
                                {
                                    var loadOp = reader.LoadAsync(size);
                                    using (var loadDone = new ManualResetEventSlim(false))
                                    {
                                        loadOp.Completed = (info, status) => loadDone.Set();
                                        loadDone.Wait();
                                    }
                                    loadOp.GetResults();
                                    reader.ReadBytes(wavBytes);
                                }
                                PlayWavBytesSync(wavBytes);
                            }
                            playedWinRt = true;
                        }
                    }
                    catch { }

                    if (!playedWinRt)
                    {
                        using (var synth = new System.Speech.Synthesis.SpeechSynthesizer())
                        {
                            synth.SetOutputToDefaultAudioDevice();
                            foreach (var v in synth.GetInstalledVoices())
                            {
                                if (v.VoiceInfo.Culture.Name.StartsWith("ru", StringComparison.OrdinalIgnoreCase))
                                {
                                    synth.SelectVoice(v.VoiceInfo.Name);
                                    break;
                                }
                            }
                            synth.Rate = 1;
                            synth.Speak(text);
                        }
                    }
                }
                catch { }
                finally
                {
                    if (onFinished != null) onFinished();
                }
            });
        }

        private static void PlayWavBytesSync(byte[] wavBytes)
        {
            using (var ms = new MemoryStream(wavBytes, writable: false))
            using (var player = new SoundPlayer(ms))
            {
                lock (_sync) { _activePlayer = player; }
                player.PlaySync();
                lock (_sync) { if (_activePlayer == player) _activePlayer = null; }
            }
        }

        private static byte[] TryGetOrSynthesizeClonedVoice(string text, AppConfig cfg)
        {
            try
            {
                string trimmed = text.Trim();
                if (trimmed.Length > 280) trimmed = trimmed.Substring(0, 280);

                string cacheDir = Path.Combine(
                    Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
                    "RuchnoyIlya", "tts_cache");
                Directory.CreateDirectory(cacheDir);

                string hash;
                using (var sha = SHA256.Create())
                {
                    byte[] hBytes = sha.ComputeHash(Encoding.UTF8.GetBytes(trimmed));
                    hash = BitConverter.ToString(hBytes).Replace("-", "").Substring(0, 20);
                }
                string cacheFile = Path.Combine(cacheDir, hash + ".wav");
                if (File.Exists(cacheFile))
                    return File.ReadAllBytes(cacheFile);

                string token = (cfg != null && !string.IsNullOrWhiteSpace(cfg.HfToken)) ? cfg.HfToken.Trim() : "";
                string serverRef = EnsureReferenceUploaded(token);
                if (string.IsNullOrEmpty(serverRef))
                    return null;

                var ser = new JavaScriptSerializer { MaxJsonLength = 4 * 1024 * 1024 };
                string sess = Guid.NewGuid().ToString("N").Substring(0, 11);
                var joinBody = new Dictionary<string, object>
                {
                    {
                        "data", new object[]
                        {
                            trimmed,
                            "ru",
                            new Dictionary<string, object>
                            {
                                { "path", serverRef },
                                { "url", ChatterboxBase + "/gradio_api/file=" + serverRef },
                                { "orig_name", "ilya_ref.wav" },
                                { "mime_type", "audio/wav" },
                                { "is_stream", false },
                                { "meta", new Dictionary<string, object> { { "_type", "gradio.FileData" } } }
                            },
                            0.5, 0.8, 0, 0.5
                        }
                    },
                    { "event_data", null },
                    { "fn_index", 1 },
                    { "trigger_id", 12 },
                    { "session_hash", sess }
                };

                var joinReq = (HttpWebRequest)WebRequest.Create(ChatterboxBase + "/gradio_api/queue/join");
                joinReq.Method = "POST";
                joinReq.ContentType = "application/json; charset=utf-8";
                joinReq.Timeout = 12000;
                if (!string.IsNullOrEmpty(token))
                    joinReq.Headers["Authorization"] = "Bearer " + token;

                byte[] payloadBytes = Encoding.UTF8.GetBytes(ser.Serialize(joinBody));
                joinReq.ContentLength = payloadBytes.Length;
                using (Stream s = joinReq.GetRequestStream())
                    s.Write(payloadBytes, 0, payloadBytes.Length);

                using (var joinResp = (HttpWebResponse)joinReq.GetResponse())
                using (var sr = new StreamReader(joinResp.GetResponseStream(), Encoding.UTF8))
                {
                    sr.ReadToEnd();
                }

                var sseReq = (HttpWebRequest)WebRequest.Create(ChatterboxBase + "/gradio_api/queue/data?session_hash=" + sess);
                sseReq.Method = "GET";
                sseReq.Timeout = 22000;
                if (!string.IsNullOrEmpty(token))
                    sseReq.Headers["Authorization"] = "Bearer " + token;

                string outUrl = null;
                using (var sseResp = (HttpWebResponse)sseReq.GetResponse())
                using (var sr = new StreamReader(sseResp.GetResponseStream(), Encoding.UTF8))
                {
                    string line;
                    while ((line = sr.ReadLine()) != null)
                    {
                        if (!line.StartsWith("data: ")) continue;
                        string jsonStr = line.Substring(6).Trim();
                        var msgObj = ser.DeserializeObject(jsonStr) as Dictionary<string, object>;
                        if (msgObj == null || !msgObj.ContainsKey("msg")) continue;
                        string msgType = msgObj["msg"] as string;
                        if (msgType == "process_completed")
                        {
                            bool ok = msgObj.ContainsKey("success") && (msgObj["success"] is bool) && (bool)msgObj["success"];
                            if (!ok) return null;

                            var output = msgObj["output"] as Dictionary<string, object>;
                            var dataArr = output != null ? (output["data"] as object[]) : null;
                            var fileObj = (dataArr != null && dataArr.Length > 0) ? (dataArr[0] as Dictionary<string, object>) : null;
                            if (fileObj != null)
                            {
                                if (fileObj.ContainsKey("url") && fileObj["url"] != null)
                                    outUrl = fileObj["url"].ToString();
                                else if (fileObj.ContainsKey("path") && fileObj["path"] != null)
                                    outUrl = ChatterboxBase + "/gradio_api/file=" + fileObj["path"].ToString();
                            }
                            break;
                        }
                    }
                }

                if (string.IsNullOrEmpty(outUrl))
                    return null;

                var dlReq = (HttpWebRequest)WebRequest.Create(outUrl);
                dlReq.Timeout = 12000;
                if (!string.IsNullOrEmpty(token))
                    dlReq.Headers["Authorization"] = "Bearer " + token;

                using (var dlResp = (HttpWebResponse)dlReq.GetResponse())
                using (var ms = new MemoryStream())
                {
                    dlResp.GetResponseStream().CopyTo(ms);
                    byte[] wav = ms.ToArray();
                    if (wav.Length > 44)
                    {
                        try { File.WriteAllBytes(cacheFile, wav); } catch { }
                        return wav;
                    }
                }
            }
            catch
            {
                _uploadedRefServerPath = null;
            }
            return null;
        }

        private static string EnsureReferenceUploaded(string token)
        {
            if (!string.IsNullOrEmpty(_uploadedRefServerPath) && _uploadedRefToken == token)
                return _uploadedRefServerPath;

            byte[] refBytes;
            using (Stream s = Assembly.GetExecutingAssembly().GetManifestResourceStream("ilya_ref.wav"))
            {
                if (s == null) return null;
                using (var ms = new MemoryStream())
                {
                    s.CopyTo(ms);
                    refBytes = ms.ToArray();
                }
            }

            string boundary = "----IlyaBoundary" + Guid.NewGuid().ToString("N");
            var req = (HttpWebRequest)WebRequest.Create(ChatterboxBase + "/gradio_api/upload");
            req.Method = "POST";
            req.ContentType = "multipart/form-data; boundary=" + boundary;
            req.Timeout = 15000;
            if (!string.IsNullOrEmpty(token))
                req.Headers["Authorization"] = "Bearer " + token;

            using (var body = new MemoryStream())
            {
                byte[] header = Encoding.UTF8.GetBytes(
                    "--" + boundary + "\r\n" +
                    "Content-Disposition: form-data; name=\"files\"; filename=\"ilya_ref.wav\"\r\n" +
                    "Content-Type: audio/wav\r\n\r\n");
                byte[] footer = Encoding.UTF8.GetBytes("\r\n--" + boundary + "--\r\n");
                body.Write(header, 0, header.Length);
                body.Write(refBytes, 0, refBytes.Length);
                body.Write(footer, 0, footer.Length);

                byte[] all = body.ToArray();
                req.ContentLength = all.Length;
                using (Stream reqStream = req.GetRequestStream())
                    reqStream.Write(all, 0, all.Length);
            }

            using (var resp = (HttpWebResponse)req.GetResponse())
            using (var sr = new StreamReader(resp.GetResponseStream(), Encoding.UTF8))
            {
                string json = sr.ReadToEnd();
                var arr = new JavaScriptSerializer().DeserializeObject(json) as object[];
                if (arr != null && arr.Length > 0 && arr[0] != null)
                {
                    _uploadedRefServerPath = arr[0].ToString();
                    _uploadedRefToken = token;
                    return _uploadedRefServerPath;
                }
            }
            return null;
        }
    }

    public class AiSettingsWindow : Window
    {
        private readonly AppConfig _cfg;
        private readonly PasswordBox _apiKeyBox;
        private readonly PasswordBox _hfTokenBox;
        private readonly TextBox _modelBox;
        private readonly CheckBox _clonedVoiceCheck;
        private readonly CheckBox _speakCheck;
        private readonly CheckBox _confirmShellCheck;

        public AiSettingsWindow(AppConfig cfg)
        {
            _cfg = cfg;
            Title = "Настройки ИИ — Ручной Илья";
            Width = 440;
            SizeToContent = SizeToContent.Height;
            WindowStartupLocation = WindowStartupLocation.CenterScreen;
            ResizeMode = ResizeMode.NoResize;
            Topmost = true;
            Background = new SolidColorBrush(System.Windows.Media.Color.FromRgb(248, 249, 251));

            var stack = new StackPanel { Margin = new Thickness(18) };

            stack.Children.Add(new TextBlock
            {
                Text = "Управление ПК голосом (Whisper + Gemini API)",
                FontSize = 15,
                FontWeight = FontWeights.Bold,
                Margin = new Thickness(0, 0, 0, 12)
            });

            string sttDir, exeRel, modRel;
            bool sttOk = WhisperStt.TryResolvePaths(cfg, out sttDir, out exeRel, out modRel);
            bool micOk = MicRecorder.HasMicrophone();

            stack.Children.Add(new TextBlock
            {
                Text = "Офлайн-распознавание (STT): " + (sttOk ? "Готово (" + modRel + ")" : "Не найдено (папка stt)"),
                Foreground = sttOk ? System.Windows.Media.Brushes.DarkGreen : System.Windows.Media.Brushes.DarkRed,
                Margin = new Thickness(0, 0, 0, 4)
            });

            stack.Children.Add(new TextBlock
            {
                Text = "Микрофон: " + (micOk ? "Подключён" : "Не обнаружен") + "   |   Горячая клавиша: Ctrl+Alt+Space",
                Foreground = micOk ? System.Windows.Media.Brushes.DarkGreen : System.Windows.Media.Brushes.DarkRed,
                Margin = new Thickness(0, 0, 0, 12)
            });

            stack.Children.Add(new TextBlock { Text = "Ключ Gemini API (хранится локально на твоём ПК):", Margin = new Thickness(0, 0, 0, 4) });
            _apiKeyBox = new PasswordBox { Password = cfg.ApiKey ?? "", Padding = new Thickness(6, 4, 6, 4), Margin = new Thickness(0, 0, 0, 10) };
            stack.Children.Add(_apiKeyBox);

            stack.Children.Add(new TextBlock { Text = "Модель Gemini:", Margin = new Thickness(0, 0, 0, 4) });
            _modelBox = new TextBox { Text = string.IsNullOrWhiteSpace(cfg.Model) ? "gemini-3.1-flash-lite" : cfg.Model, Padding = new Thickness(6, 4, 6, 4), Margin = new Thickness(0, 0, 0, 10) };
            stack.Children.Add(_modelBox);

            stack.Children.Add(new TextBlock { Text = "Токен Hugging Face (необязательно, для квоты клонирования голоса):", Margin = new Thickness(0, 0, 0, 4) });
            _hfTokenBox = new PasswordBox { Password = cfg.HfToken ?? "", Padding = new Thickness(6, 4, 6, 4), Margin = new Thickness(0, 0, 0, 10) };
            stack.Children.Add(_hfTokenBox);

            _clonedVoiceCheck = new CheckBox
            {
                Content = "Озвучивать ответы клонированным голосом из кружка (с резервом на Павла)",
                IsChecked = cfg.UseClonedVoice,
                Margin = new Thickness(0, 0, 0, 6)
            };
            stack.Children.Add(_clonedVoiceCheck);

            _speakCheck = new CheckBox
            {
                Content = "Озвучивать ответы ИИ вслух",
                IsChecked = cfg.SpeakReplies,
                Margin = new Thickness(0, 0, 0, 6)
            };
            stack.Children.Add(_speakCheck);

            _confirmShellCheck = new CheckBox
            {
                Content = "Спрашивать подтверждение перед запуском PowerShell-команд",
                IsChecked = cfg.ConfirmShellCommands,
                Margin = new Thickness(0, 0, 0, 14)
            };
            stack.Children.Add(_confirmShellCheck);

            var btnRow = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right };
            var cancelBtn = new Button { Content = "Отмена", Width = 90, Padding = new Thickness(8, 5, 8, 5), Margin = new Thickness(0, 0, 8, 0) };
            cancelBtn.Click += (s, e) => Close();

            var saveBtn = new Button { Content = "Сохранить", Width = 100, Padding = new Thickness(8, 5, 8, 5), IsDefault = true };
            saveBtn.Click += (s, e) =>
            {
                _cfg.ApiKey = _apiKeyBox.Password.Trim();
                _cfg.HfToken = _hfTokenBox.Password.Trim();
                _cfg.Model = string.IsNullOrWhiteSpace(_modelBox.Text) ? "gemini-3.1-flash-lite" : _modelBox.Text.Trim();
                _cfg.UseClonedVoice = _clonedVoiceCheck.IsChecked == true;
                _cfg.SpeakReplies = _speakCheck.IsChecked == true;
                _cfg.ConfirmShellCommands = _confirmShellCheck.IsChecked == true;
                _cfg.Save();
                DialogResult = true;
                Close();
            };

            btnRow.Children.Add(cancelBtn);
            btnRow.Children.Add(saveBtn);
            stack.Children.Add(btnRow);

            Content = stack;
        }
    }
}
