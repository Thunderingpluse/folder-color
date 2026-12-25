// Compact Native Windows 11 Acrylic Custom Color Flyout (WPF, .NET 4.x)
// Lives inside shell_ext\ as part of the single Fluent Dynamic Folder Icons extension.
// Pops up right beside the right-click cursor with:
//  - True Windows 11 Acrylic frosted glass transparency + rounded corners + no taskbar icon
//  - Live 60 FPS mini Fluent folder preview + 2D Saturation/Brightness + Rainbow Hue + Hex/RGB
//  - Strictly 4 Recent Colors persisted in config.json
//  - One single compact dropdown menu for Dynamic thumbnail, Watcher, Startup, Refresh, Reset & Menus
//  - Auto-dismisses on Apply, Esc, or clicking outside

using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Effects;
using System.Windows.Media.Imaging;
using System.Windows.Shapes;
using System.Windows.Shell;
using System.Windows.Threading;
using Microsoft.Win32;

[assembly: AssemblyTitle("Folder Color")]
[assembly: AssemblyDescription("Folder Color Picker & Dynamic Thumbnails")]
[assembly: AssemblyProduct("Folder Color")]
[assembly: AssemblyCompany("Atomic Lab")]
[assembly: AssemblyVersion("1.0.7.0")]
[assembly: AssemblyFileVersion("1.0.7.0")]

namespace FluentColorFlyoutApp
{
    public class Program
    {
        [STAThread]
        public static void Main(string[] args)
        {
            int? anchorX = null, anchorY = null;
            bool forceSettings = false;
            bool startupWatcher = false;
            var folders = new List<string>();

            if (args != null)
            {
                for (int i = 0; i < args.Length; i++)
                {
                    if (args[i] == "--pos" && i + 2 < args.Length)
                    {
                        int x, y;
                        if (int.TryParse(args[i + 1], out x) && int.TryParse(args[i + 2], out y))
                        {
                            anchorX = x;
                            anchorY = y;
                        }
                        i += 2;
                    }
                    else if (string.Equals(args[i], "--settings", StringComparison.OrdinalIgnoreCase))
                    {
                        forceSettings = true;
                    }
                    else if (string.Equals(args[i], "--startup-watcher", StringComparison.OrdinalIgnoreCase))
                    {
                        startupWatcher = true;
                    }
                    else
                    {
                        string cand = args[i].Trim().Trim('"');
                        if (Directory.Exists(cand))
                            folders.Add(System.IO.Path.GetFullPath(cand));
                    }
                }
            }

            if (startupWatcher)
            {
                RunStartupWatcherSilent();
                return;
            }

            var app = new Application();
            app.ShutdownMode = ShutdownMode.OnMainWindowClose;
            if (forceSettings || folders.Count == 0)
            {
                var cc = new ControlCenterWindow();
                app.Run(cc);
            }
            else
            {
                var win = new FlyoutWindow(folders, anchorX, anchorY);
                app.Run(win);
            }
        }

        private static void RunStartupWatcherSilent()
        {
            try
            {
                string pkgRoot = StoreRuntimeStager.FindPackageRoot();
                bool isStore = StoreRuntimeStager.IsWindowsAppsPath(pkgRoot);
                string dataDir = StoreRuntimeStager.GetDataDir(pkgRoot);
                if (isStore)
                {
                    StoreRuntimeStager.EnsureStaged(pkgRoot, dataDir, null);
                }
                string execRoot = isStore ? dataDir : pkgRoot;
                string watcherPy = System.IO.Path.Combine(execRoot, "engine", "watcher.py");
                string pyw = System.IO.Path.Combine(execRoot, "runtime", "pythonw.exe");
                if (!File.Exists(pyw)) pyw = "pythonw.exe";

                if (isStore && StoreStartupTask.HasLegacyRunKey())
                {
                    string py = System.IO.Path.Combine(execRoot, "runtime", "python.exe");
                    string ctxPy = System.IO.Path.Combine(execRoot, "engine", "context_menu.py");
                    if (File.Exists(py) && File.Exists(ctxPy))
                        UnpackagedLauncher.Run(py, UnpackagedLauncher.Quote(ctxPy) + " startup-off", execRoot, true, true, 10000);
                }

                if (File.Exists(watcherPy) && !NativeWin11.IsWatcherRunning())
                {
                    UnpackagedLauncher.Run(pyw, UnpackagedLauncher.Quote(watcherPy), execRoot, true, false, 5000);
                }
            }
            catch { }
        }
    }

    internal static class NativeWin11
    {
        public const int GWL_STYLE = -16;
        public const int WS_CAPTION = 0x00C00000;
        public const int WS_SYSMENU = 0x00080000;
        public const int WS_THICKFRAME = 0x00040000;

        public const int DWMWA_USE_IMMERSIVE_DARK_MODE = 20;
        public const int DWMWA_WINDOW_CORNER_PREFERENCE = 33;
        public const int DWMWA_SYSTEMBACKDROP_TYPE = 38;
        public const int DWMWCP_ROUND = 2;
        public const int DWMSBT_MAINWINDOW = 2;
        public const int DWMSBT_TRANSIENTWINDOW = 3; // True Windows 11 Acrylic

        [StructLayout(LayoutKind.Sequential)]
        public struct MARGINS { public int Left, Right, Top, Bottom; }

        [StructLayout(LayoutKind.Sequential)]
        public struct POINT { public int X, Y; }

        [StructLayout(LayoutKind.Sequential)]
        public struct RECT { public int Left, Top, Right, Bottom; }

        [StructLayout(LayoutKind.Sequential)]
        public struct MONITORINFO
        {
            public int cbSize;
            public RECT rcMonitor;
            public RECT rcWork;
            public uint dwFlags;
        }

        public const uint MONITOR_DEFAULTTONEAREST = 2;

        [DllImport("dwmapi.dll")]
        public static extern int DwmExtendFrameIntoClientArea(IntPtr hWnd, ref MARGINS pMarInset);

        [DllImport("dwmapi.dll")]
        public static extern int DwmSetWindowAttribute(IntPtr hwnd, int attr, ref int attrValue, int attrSize);

        [DllImport("user32.dll")]
        public static extern bool GetCursorPos(out POINT lpPoint);

        [DllImport("user32.dll")]
        public static extern IntPtr MonitorFromPoint(POINT pt, uint dwFlags);

        [DllImport("user32.dll", CharSet = CharSet.Unicode)]
        public static extern bool GetMonitorInfoW(IntPtr hMonitor, ref MONITORINFO lpmi);

        [DllImport("user32.dll", SetLastError = true)]
        public static extern int GetWindowLong(IntPtr hWnd, int nIndex);

        [DllImport("user32.dll", SetLastError = true)]
        public static extern int SetWindowLong(IntPtr hWnd, int nIndex, int dwNewLong);

        [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        public static extern IntPtr OpenMutex(uint dwDesiredAccess, bool bInheritHandle, string lpName);

        [DllImport("kernel32.dll", SetLastError = true)]
        public static extern bool CloseHandle(IntPtr hObject);

        public const uint SYNCHRONIZE = 0x00100000;

        public static bool IsWindowsDarkMode()
        {
            try
            {
                using (var key = Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\Windows\CurrentVersion\Themes\Personalize"))
                {
                    if (key != null)
                    {
                        object v = key.GetValue("AppsUseLightTheme");
                        if (v is int) return ((int)v) == 0;
                    }
                }
            }
            catch { }
            return true;
        }

        public static Color GetWindowsAccentColor(bool darkMode)
        {
            try
            {
                using (var key = Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\Windows\DWM"))
                {
                    if (key != null)
                    {
                        object v = key.GetValue("AccentColor");
                        if (v is int)
                        {
                            int abgr = (int)v;
                            byte r = (byte)(abgr & 0xFF);
                            byte g = (byte)((abgr >> 8) & 0xFF);
                            byte b = (byte)((abgr >> 16) & 0xFF);
                            if (darkMode)
                            {
                                double h, s, val;
                                ColorMath.RgbToHsv(r, g, b, out h, out s, out val);
                                return ColorMath.HsvToColor(h, Math.Min(1.0, s * 0.85), Math.Max(0.75, Math.Min(1.0, val * 1.25)));
                            }
                            return Color.FromRgb(r, g, b);
                        }
                    }
                }
            }
            catch { }
            return darkMode ? Color.FromRgb(0x60, 0xCD, 0xFF) : Color.FromRgb(0x00, 0x67, 0xC0);
        }

        public static void ApplyWin11FlyoutAcrylic(Window window, bool darkMode)
        {
            IntPtr hwnd = new WindowInteropHelper(window).Handle;
            if (hwnd == IntPtr.Zero) return;

            // Strip caption/sysmenu so zero titlebar or caption buttons appear while keeping DWM rounded corners & shadow
            int style = GetWindowLong(hwnd, GWL_STYLE);
            style &= ~(WS_CAPTION | WS_SYSMENU | WS_THICKFRAME);
            SetWindowLong(hwnd, GWL_STYLE, style);

            var src = HwndSource.FromHwnd(hwnd);
            if (src != null && src.CompositionTarget != null)
                src.CompositionTarget.BackgroundColor = Colors.Transparent;

            var margins = new MARGINS { Left = -1, Right = -1, Top = -1, Bottom = -1 };
            DwmExtendFrameIntoClientArea(hwnd, ref margins);

            int dark = darkMode ? 1 : 0;
            DwmSetWindowAttribute(hwnd, DWMWA_USE_IMMERSIVE_DARK_MODE, ref dark, sizeof(int));

            int corner = DWMWCP_ROUND;
            DwmSetWindowAttribute(hwnd, DWMWA_WINDOW_CORNER_PREFERENCE, ref corner, sizeof(int));

            int backdrop = DWMSBT_TRANSIENTWINDOW;
            int hr = DwmSetWindowAttribute(hwnd, DWMWA_SYSTEMBACKDROP_TYPE, ref backdrop, sizeof(int));
            if (hr != 0)
            {
                int mica = DWMSBT_MAINWINDOW;
                DwmSetWindowAttribute(hwnd, DWMWA_SYSTEMBACKDROP_TYPE, ref mica, sizeof(int));
            }
        }

        public static bool IsWatcherRunning()
        {
            IntPtr h = OpenMutex(SYNCHRONIZE, false, @"Local\FluentFolderIconsWatcher_v1");
            if (h != IntPtr.Zero) { CloseHandle(h); return true; }
            return false;
        }
    }

    internal static class ColorMath
    {
        public static void RgbToHsv(byte r, byte g, byte b, out double h, out double s, out double v)
        {
            double rf = r / 255.0, gf = g / 255.0, bf = b / 255.0;
            double max = Math.Max(rf, Math.Max(gf, bf));
            double min = Math.Min(rf, Math.Min(gf, bf));
            double d = max - min;
            v = max;
            s = (max <= 1e-6) ? 0.0 : d / max;
            if (d <= 1e-6) h = 0.0;
            else if (max == rf) h = ((gf - bf) / d + (gf < bf ? 6.0 : 0.0)) / 6.0;
            else if (max == gf) h = ((bf - rf) / d + 2.0) / 6.0;
            else h = ((rf - gf) / d + 4.0) / 6.0;
        }

        public static Color HsvToColor(double h, double s, double v)
        {
            h = ((h % 1.0) + 1.0) % 1.0;
            s = Math.Max(0.0, Math.Min(1.0, s));
            v = Math.Max(0.0, Math.Min(1.0, v));
            int i = (int)Math.Floor(h * 6.0);
            double f = h * 6.0 - i;
            double p = v * (1.0 - s), q = v * (1.0 - f * s), t = v * (1.0 - (1.0 - f) * s);
            double r, g, b;
            switch (i % 6)
            {
                case 0: r = v; g = t; b = p; break;
                case 1: r = q; g = v; b = p; break;
                case 2: r = p; g = v; b = t; break;
                case 3: r = p; g = q; b = v; break;
                case 4: r = t; g = p; b = v; break;
                default: r = v; g = p; b = q; break;
            }
            return Color.FromRgb(
                (byte)Math.Max(0, Math.Min(255, (int)Math.Round(r * 255.0))),
                (byte)Math.Max(0, Math.Min(255, (int)Math.Round(g * 255.0))),
                (byte)Math.Max(0, Math.Min(255, (int)Math.Round(b * 255.0))));
        }

        public static string ToHex(Color c) { return string.Format("#{0:X2}{1:X2}{2:X2}", c.R, c.G, c.B); }

        public static bool TryParseHex(string text, out Color color)
        {
            color = Colors.Blue;
            if (string.IsNullOrWhiteSpace(text)) return false;
            string s = text.Trim().TrimStart('#');
            if (s.Length != 6) return false;
            int val;
            if (!int.TryParse(s, System.Globalization.NumberStyles.HexNumber, null, out val)) return false;
            color = Color.FromRgb((byte)((val >> 16) & 0xFF), (byte)((val >> 8) & 0xFF), (byte)(val & 0xFF));
            return true;
        }
    }

    public class FlyoutWindow : Window
    {
        private readonly string _rootDir;
        private readonly string _dataDir;
        private readonly bool _isStorePackage;
        private readonly string _pythonExe;
        private readonly string _pythonwExe;
        private readonly bool _darkMode;
        private readonly Color _accent;
        private readonly List<string> _targetFolders;
        private readonly int? _anchorX;
        private readonly int? _anchorY;

        private readonly SolidColorBrush _glassTint;
        private readonly SolidColorBrush _surfaceBg;
        private readonly SolidColorBrush _borderBrush;
        private readonly SolidColorBrush _hoverBg;
        private readonly SolidColorBrush _menuBg;
        private readonly SolidColorBrush _textPrimary;
        private readonly SolidColorBrush _textSecondary;
        private readonly SolidColorBrush _accentBrush;
        private readonly SolidColorBrush _accentTextBrush;

        private static readonly int[] GlassLevels = new[] { 0, 12, 25, 38, 50, 62, 75, 88, 100 };

        private static readonly Dictionary<string, string> PresetSlugToHex = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
        {
            { "purple",     "#A569D7" },
            { "green",      "#7CD088" },
            { "pink",       "#FFABA5" },
            { "red",        "#E84434" },
            { "light_blue", "#86C8F8" },
            { "orange",     "#EE700E" },
            { "teal",       "#78CFCC" },
            { "grey",       "#B8C0C4" },
            { "yellow",     "#FFDA72" },
            { "dark_blue",  "#307ADE" },
            { "indigo",     "#6066D8" },
            { "magenta",    "#DE4698" },
            { "dark_green", "#2A925A" },
            { "brown",      "#AA724A" },
            { "charcoal",   "#545A64" }
        };

        private double _hue = 243.0 / 360.0;
        private double _sat = 0.69;
        private double _val = 0.90;
        private bool _dynamicEnabled = true;
        private bool _glassEnabled = false;
        private int _glassFrost = 62; // 0% = Clear tinted glass, 100% = Proper frosted glass
        private bool _rgbMode = false;
        private bool _updatingInputs = false;
        private bool _isArmedToDismiss = false;
        private bool _busy = false;
        private volatile bool _isClosing = false;
        private List<string> _recentColors = new List<string> { "#4F46E5", "#A569D7", "#7CD088", "#EE700E" };
        private Dictionary<string, bool> _recentGlass = new Dictionary<string, bool>(StringComparer.OrdinalIgnoreCase);

        // Warm persistent Python worker (lives ONLY while flyout is open -> ~100ms instant apply!)
        private Process _workerProc;
        private readonly object _workerLock = new object();
        private DispatcherTimer _autoCloseTimer;
        private DispatcherTimer _appliedFeedbackTimer;
        private DispatcherTimer _saveFeedbackTimer;

        // Live mini folder preview
        private System.Windows.Shapes.Path _prevBack;
        private System.Windows.Shapes.Path _prevInner;
        private Border _prevDoc;
        private System.Windows.Shapes.Path _prevFrontClosed;
        private System.Windows.Shapes.Path _prevFrontOpen;

        // Picker controls
        private TextBlock _folderTitle;
        private Button _optionsBtn;
        private Popup _optionsPopup;
        private StackPanel _optionsMenuStack;

        private Canvas _svCanvas;
        private Rectangle _svHueRect;
        private Ellipse _svThumb;
        private bool _draggingSv = false;

        private Canvas _hueCanvas;
        private Ellipse _hueThumb;
        private bool _draggingHue = false;

        private Button _formatBtn;
        private TextBox _codeInput;
        private Border _swatchPreview;
        private CheckBox _glassSwitch;
        private Border _glassSlidersCard;
        private TextBlock _frostPctLabel;
        private StackPanel _recentPanel;
        private Button _applyBtn;

        public FlyoutWindow(List<string> folders, int? anchorX, int? anchorY)
        {
            _targetFolders = folders ?? new List<string>();
            _anchorX = anchorX;
            _anchorY = anchorY;
            _rootDir = FindRootDir();
            bool fromWindowsApps = _rootDir.IndexOf("WindowsApps", StringComparison.OrdinalIgnoreCase) >= 0;
            bool hasStagedMarker = File.Exists(System.IO.Path.Combine(_rootDir, ".staged_pkg"));
            _isStorePackage = fromWindowsApps || hasStagedMarker;
            _dataDir = fromWindowsApps
                ? System.IO.Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "FolderColorData")
                : _rootDir;
            if (fromWindowsApps)
            {
                // Stage portable runtime & engine out of read-only WindowsApps to prevent 0xc0000022
                StoreRuntimeStager.EnsureStaged(_rootDir, _dataDir, null);
                _rootDir = _dataDir;
            }
            _pythonwExe = ResolvePythonExe(true);
            _pythonExe = ResolvePythonExe(false);
            _darkMode = NativeWin11.IsWindowsDarkMode();
            _accent = NativeWin11.GetWindowsAccentColor(_darkMode);

            // Translucent Windows 11 Acrylic surfaces
            _glassTint = new SolidColorBrush(_darkMode ? Color.FromArgb(0x5A, 0x1A, 0x1A, 0x1A) : Color.FromArgb(0x88, 0xF6, 0xF6, 0xF6));
            _surfaceBg = new SolidColorBrush(_darkMode ? Color.FromArgb(0x6E, 0x2A, 0x2A, 0x2A) : Color.FromArgb(0xCC, 0xFF, 0xFF, 0xFF));
            _borderBrush = new SolidColorBrush(_darkMode ? Color.FromArgb(0x28, 0xFF, 0xFF, 0xFF) : Color.FromArgb(0x22, 0x00, 0x00, 0x00));
            _hoverBg = new SolidColorBrush(_darkMode ? Color.FromArgb(0x38, 0xFF, 0xFF, 0xFF) : Color.FromArgb(0x16, 0x00, 0x00, 0x00));
            _menuBg = new SolidColorBrush(_darkMode ? Color.FromArgb(0xF2, 0x26, 0x26, 0x26) : Color.FromArgb(0xF7, 0xFA, 0xFA, 0xFA));
            _textPrimary = new SolidColorBrush(_darkMode ? Color.FromRgb(0xF5, 0xF5, 0xF5) : Color.FromRgb(0x1A, 0x1A, 0x1A));
            _textSecondary = new SolidColorBrush(_darkMode ? Color.FromRgb(0xAD, 0xAD, 0xAD) : Color.FromRgb(0x60, 0x60, 0x60));
            _accentBrush = new SolidColorBrush(_accent);
            _accentTextBrush = new SolidColorBrush(_darkMode ? Color.FromRgb(0x0B, 0x0B, 0x0B) : Colors.White);

            Title = "Folder Color";
            Width = 304;
            SizeToContent = SizeToContent.Height;
            ResizeMode = ResizeMode.NoResize;
            WindowStyle = WindowStyle.SingleBorderWindow;
            ShowInTaskbar = false;
            Topmost = true;
            Background = Brushes.Transparent;
            FontFamily = new FontFamily("Segoe UI Variable Text, Segoe UI");
            UseLayoutRounding = true;
            TextOptions.SetTextFormattingMode(this, TextFormattingMode.Display);

            var chrome = new WindowChrome
            {
                CaptionHeight = 0,
                GlassFrameThickness = new Thickness(-1),
                CornerRadius = new CornerRadius(8),
                ResizeBorderThickness = new Thickness(0),
                UseAeroCaptionButtons = false
            };
            WindowChrome.SetWindowChrome(this, chrome);

            LoadConfigState();
            BuildUi();

            SourceInitialized += (s, e) => NativeWin11.ApplyWin11FlyoutAcrylic(this, _darkMode);
            Loaded += OnLoaded;
            Closed += (s, e) => StopWarmWorker();

            // 30-second max inactivity auto-close timer (resets on any user interaction inside flyout)
            _autoCloseTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(30) };
            _autoCloseTimer.Tick += (s, e) =>
            {
                _autoCloseTimer.Stop();
                if (!_busy) Close();
            };
            PreviewMouseDown += (s, e) => ResetAutoCloseTimer();
            PreviewMouseMove += (s, e) => { if (Mouse.LeftButton == MouseButtonState.Pressed) ResetAutoCloseTimer(); };
            PreviewKeyDown += (s, e) => ResetAutoCloseTimer();

            KeyDown += (s, e) =>
            {
                if (e.Key == Key.Escape)
                {
                    if (_optionsPopup.IsOpen) _optionsPopup.IsOpen = false;
                    else Close();
                }
                else if (e.Key == Key.Enter && !_optionsPopup.IsOpen)
                {
                    ApplyColorStayOpen();
                }
            };
            Deactivated += (s, e) =>
            {
                if (_isArmedToDismiss && !_busy && !_optionsPopup.IsOpen)
                    Close();
            };
        }

        private void ResetAutoCloseTimer()
        {
            if (_isClosing || _autoCloseTimer == null) return;
            _autoCloseTimer.Stop();
            _autoCloseTimer.Start();
        }

        private void OnLoaded(object sender, RoutedEventArgs e)
        {
            if (_targetFolders.Count == 0 && !_anchorX.HasValue && !_anchorY.HasValue)
            {
                // Launched directly from Microsoft Store "Open" or Start -> center cleanly on screen
                Rect wa = SystemParameters.WorkArea;
                double w = ActualWidth > 0 ? ActualWidth : Width;
                double h = ActualHeight > 0 ? ActualHeight : 380;
                Left = wa.Left + (wa.Width - w) / 2.0;
                Top = wa.Top + (wa.Height - h) / 2.0;
            }
            else
            {
                PositionNearCursor();
            }
            UpdateColorVisuals();
            Activate();
            StartWarmWorkerAsync();
            ResetAutoCloseTimer();
            // Only auto-dismiss on click-outside when launched as a right-click context flyout
            if (_targetFolders.Count > 0)
            {
                Task.Delay(350).ContinueWith(_ =>
                {
                    if (!_isClosing)
                        Dispatcher.BeginInvoke((Action)(() => { if (!_isClosing) _isArmedToDismiss = true; }));
                });
            }
        }

        private static int SnapToGlassLevel(int pct)
        {
            int best = GlassLevels[0];
            int bestDist = Math.Abs(pct - best);
            for (int i = 1; i < GlassLevels.Length; i++)
            {
                int d = Math.Abs(pct - GlassLevels[i]);
                if (d < bestDist) { bestDist = d; best = GlassLevels[i]; }
            }
            return best;
        }

        private static int GlassLevelIndex(int pct)
        {
            int snapped = SnapToGlassLevel(pct);
            for (int i = 0; i < GlassLevels.Length; i++)
                if (GlassLevels[i] == snapped) return i;
            return 4;
        }

        private static string ReadLineWithTimeout(StreamReader reader, int timeoutMs)
        {
            var t = Task.Run(() =>
            {
                try { return reader.ReadLine(); }
                catch { return null; }
            });
            return t.Wait(timeoutMs) ? t.Result : null;
        }

        private void StartWarmWorkerAsync()
        {
            if (_isClosing) return;
            Task.Run(() =>
            {
                lock (_workerLock)
                {
                    if (_isClosing || (_workerProc != null && !_workerProc.HasExited)) return;
                    try
                    {
                        string workerPy = System.IO.Path.Combine(_rootDir, "engine", "worker_stdio.py");
                        var psi = new ProcessStartInfo(_pythonExe, Quote(workerPy))
                        {
                            WorkingDirectory = _rootDir,
                            UseShellExecute = false,
                            CreateNoWindow = true,
                            RedirectStandardInput = true,
                            RedirectStandardOutput = true,
                            RedirectStandardError = true,
                            StandardOutputEncoding = Encoding.UTF8
                        };
                        var p = Process.Start(psi);
                        // Drain stderr asynchronously so >4KB of warnings/tracebacks can NEVER deadlock the pipe
                        p.ErrorDataReceived += (s, e) => { };
                        p.BeginErrorReadLine();

                        string ready = ReadLineWithTimeout(p.StandardOutput, 10000);
                        if (!string.IsNullOrEmpty(ready) && !_isClosing)
                            _workerProc = p;
                        else
                            try { p.Kill(); } catch { }
                    }
                    catch { }
                }
            });
        }

        private void StopWarmWorker()
        {
            _isClosing = true;
            if (_autoCloseTimer != null) _autoCloseTimer.Stop();
            if (_appliedFeedbackTimer != null) _appliedFeedbackTimer.Stop();
            if (_saveFeedbackTimer != null) _saveFeedbackTimer.Stop();
            lock (_workerLock)
            {
                if (_workerProc != null)
                {
                    try
                    {
                        if (!_workerProc.HasExited)
                        {
                            _workerProc.StandardInput.WriteLine("{\"cmd\":\"quit\"}");
                            _workerProc.StandardInput.Flush();
                            _workerProc.StandardInput.Close();
                            if (!_workerProc.WaitForExit(400)) _workerProc.Kill();
                        }
                    }
                    catch { try { _workerProc.Kill(); } catch { } }
                    _workerProc = null;
                }
            }
        }

        private bool SendWorkerCommand(string jsonLine, int timeoutMs = 15000)
        {
            lock (_workerLock)
            {
                if (_workerProc == null || _workerProc.HasExited) return false;
                try
                {
                    _workerProc.StandardInput.WriteLine(jsonLine);
                    _workerProc.StandardInput.Flush();
                    string resp = ReadLineWithTimeout(_workerProc.StandardOutput, timeoutMs);
                    if (resp == null)
                    {
                        // Worker hung or crashed -> terminate and allow fallback + clean respawn
                        try { if (!_workerProc.HasExited) _workerProc.Kill(); } catch { }
                        _workerProc = null;
                        return false;
                    }
                    return resp.Contains("\"ok\": true") || resp.Contains("\"ok\":true");
                }
                catch
                {
                    try { if (_workerProc != null && !_workerProc.HasExited) _workerProc.Kill(); } catch { }
                    _workerProc = null;
                    return false;
                }
            }
        }

        private static string JsonEsc(string s)
        {
            if (s == null) return "\"\"";
            return "\"" + s
                .Replace("\\", "\\\\")
                .Replace("\"", "\\\"")
                .Replace("\r", "\\r")
                .Replace("\n", "\\n")
                .Replace("\t", "\\t") + "\"";
        }

        private Rect GetMonitorWorkAreaDip(int px, int py)
        {
            Rect wa = SystemParameters.WorkArea;
            var src = PresentationSource.FromVisual(this);
            bool hasXform = (src != null && src.CompositionTarget != null);

            var monPt = new NativeWin11.POINT { X = px, Y = py };
            IntPtr hMon = NativeWin11.MonitorFromPoint(monPt, NativeWin11.MONITOR_DEFAULTTONEAREST);
            if (hMon != IntPtr.Zero)
            {
                var mi = new NativeWin11.MONITORINFO { cbSize = Marshal.SizeOf(typeof(NativeWin11.MONITORINFO)) };
                if (NativeWin11.GetMonitorInfoW(hMon, ref mi))
                {
                    if (hasXform)
                    {
                        Point tl = src.CompositionTarget.TransformFromDevice.Transform(new Point(mi.rcWork.Left, mi.rcWork.Top));
                        Point br = src.CompositionTarget.TransformFromDevice.Transform(new Point(mi.rcWork.Right, mi.rcWork.Bottom));
                        return new Rect(tl, br);
                    }
                    return new Rect(mi.rcWork.Left, mi.rcWork.Top, mi.rcWork.Right - mi.rcWork.Left, mi.rcWork.Bottom - mi.rcWork.Top);
                }
            }
            return wa;
        }

        private void PositionNearCursor()
        {
            int px, py;
            if (_anchorX.HasValue && _anchorY.HasValue)
            {
                px = _anchorX.Value;
                py = _anchorY.Value;
            }
            else
            {
                NativeWin11.POINT pt;
                NativeWin11.GetCursorPos(out pt);
                px = pt.X;
                py = pt.Y;
            }

            // Convert physical screen pixels -> WPF DIPs and clamp against the ACTUAL monitor under the cursor
            double dipX = px, dipY = py;
            var src = PresentationSource.FromVisual(this);
            if (src != null && src.CompositionTarget != null)
            {
                Point dipPt = src.CompositionTarget.TransformFromDevice.Transform(new Point(px, py));
                dipX = dipPt.X;
                dipY = dipPt.Y;
            }
            Rect wa = GetMonitorWorkAreaDip(px, py);

            // Place right beside the cursor (offset slightly to the right & aligned neatly)
            double w = ActualWidth > 0 ? ActualWidth : Width;
            double h = ActualHeight > 0 ? ActualHeight : 380;

            double left = dipX + 14;
            if (left + w > wa.Right - 10)
                left = dipX - w - 14;
            left = Math.Max(wa.Left + 10, Math.Min(left, wa.Right - w - 10));

            double top = dipY - 36;
            top = Math.Max(wa.Top + 10, Math.Min(top, wa.Bottom - h - 10));

            Left = left;
            Top = top;
        }

        private static string FindRootDir()
        {
            string exeDir = AppDomain.CurrentDomain.BaseDirectory.TrimEnd('\\', '/');
            if (Directory.Exists(System.IO.Path.Combine(exeDir, "engine"))) return exeDir;
            string parent = System.IO.Path.GetDirectoryName(exeDir);
            if (!string.IsNullOrEmpty(parent) && Directory.Exists(System.IO.Path.Combine(parent, "engine"))) return parent;
            return exeDir;
        }

        private string ResolvePythonExe(bool windowless)
        {
            // 1. Prefer bundled portable runtime inside MSIX / standalone install
            string bundled = System.IO.Path.Combine(_rootDir, "runtime", windowless ? "pythonw.exe" : "python.exe");
            if (File.Exists(bundled)) return bundled;

            // 2. Fallback to shell_ext\pythonw_path.txt
            string cfg = System.IO.Path.Combine(_rootDir, "shell_ext", "pythonw_path.txt");
            if (File.Exists(cfg))
            {
                string pyw = File.ReadAllText(cfg, Encoding.UTF8).Trim().TrimStart('\uFEFF');
                if (File.Exists(pyw))
                {
                    if (windowless) return pyw;
                    string py = System.IO.Path.Combine(System.IO.Path.GetDirectoryName(pyw), "python.exe");
                    if (File.Exists(py)) return py;
                    return pyw;
                }
            }
            return windowless ? "pythonw.exe" : "python.exe";
        }

        private void BuildUi()
        {
            var root = new Border
            {
                Background = _glassTint,
                Padding = new Thickness(14, 12, 14, 14)
            };

            var stack = new StackPanel();

            // 1. Ultra-compact Header Row (Live mini folder + folder name + single Options dropdown)
            var hdr = new Grid { Margin = new Thickness(0, 0, 0, 10), Background = Brushes.Transparent };
            hdr.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            hdr.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            hdr.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            hdr.MouseLeftButtonDown += (s, e) => { if (e.ButtonState == MouseButtonState.Pressed) DragMove(); };

            var miniFolder = BuildMiniFolderPreview(34, 27);
            miniFolder.Margin = new Thickness(0, 0, 9, 0);
            Grid.SetColumn(miniFolder, 0);
            hdr.Children.Add(miniFolder);

            string folderDisp = _targetFolders.Count == 0
                ? "Folder Color"
                : (_targetFolders.Count == 1
                    ? (string.IsNullOrEmpty(System.IO.Path.GetFileName(_targetFolders[0])) ? _targetFolders[0] : System.IO.Path.GetFileName(_targetFolders[0]))
                    : _targetFolders.Count + " folders selected");

            _folderTitle = new TextBlock
            {
                Text = folderDisp,
                Foreground = _textPrimary,
                FontSize = 13,
                FontWeight = FontWeights.SemiBold,
                VerticalAlignment = VerticalAlignment.Center,
                TextTrimming = TextTrimming.CharacterEllipsis,
                Margin = new Thickness(0, 0, 6, 0)
            };
            Grid.SetColumn(_folderTitle, 1);
            hdr.Children.Add(_folderTitle);

            // Single Options Dropdown + subtle Close button
            var hdrRight = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
            _optionsBtn = MakeCompactButton("\u2699  \u25BE", false, ToggleOptionsDropdown);
            _optionsBtn.Height = 26;
            _optionsBtn.Padding = new Thickness(8, 0, 8, 0);
            _optionsBtn.FontSize = 11.5;
            _optionsBtn.ToolTip = "Folder color options";
            hdrRight.Children.Add(_optionsBtn);

            var closeBtn = MakeCompactButton("\u2715", false, () => Close());
            closeBtn.Width = 26;
            closeBtn.Height = 26;
            closeBtn.FontSize = 10.5;
            closeBtn.Margin = new Thickness(5, 0, 0, 0);
            closeBtn.ToolTip = "Close (Esc)";
            hdrRight.Children.Add(closeBtn);

            Grid.SetColumn(hdrRight, 2);
            hdr.Children.Add(hdrRight);
            stack.Children.Add(hdr);

            // Single Options Dropdown Popup
            _optionsMenuStack = new StackPanel();
            var popBorder = new Border
            {
                Background = _menuBg,
                BorderBrush = _borderBrush,
                BorderThickness = new Thickness(1),
                CornerRadius = new CornerRadius(8),
                Padding = new Thickness(4),
                MinWidth = 224,
                Effect = new DropShadowEffect { BlurRadius = 16, ShadowDepth = 4, Opacity = 0.45, Color = Colors.Black },
                Child = _optionsMenuStack
            };
            _optionsPopup = new Popup
            {
                PlacementTarget = _optionsBtn,
                Placement = PlacementMode.Bottom,
                HorizontalOffset = -170,
                VerticalOffset = 4,
                AllowsTransparency = true,
                StaysOpen = false,
                PopupAnimation = PopupAnimation.Fade,
                Child = popBorder
            };
            stack.Children.Add(_optionsPopup);

            // 2. Rounded 2D Saturation / Brightness Square (thumb sits above clip so corners never clip the ring!)
            var svHost = new Grid { Height = 144, Margin = new Thickness(0, 0, 0, 11) };
            var svBorder = new Border
            {
                CornerRadius = new CornerRadius(8),
                BorderBrush = _borderBrush,
                BorderThickness = new Thickness(1)
            };
            _svCanvas = new Canvas { Background = Brushes.Transparent, Cursor = Cursors.Cross };
            _svHueRect = new Rectangle();
            var satRect = new Rectangle { Fill = new LinearGradientBrush(Colors.White, Color.FromArgb(0, 255, 255, 255), new Point(0, 0.5), new Point(1, 0.5)) };
            var valRect = new Rectangle { Fill = new LinearGradientBrush(Color.FromArgb(0, 0, 0, 0), Colors.Black, new Point(0.5, 0), new Point(0.5, 1)) };
            _svCanvas.Children.Add(_svHueRect);
            _svCanvas.Children.Add(satRect);
            _svCanvas.Children.Add(valRect);
            svBorder.Child = _svCanvas;
            svHost.Children.Add(svBorder);

            var svThumbOverlay = new Canvas { Background = Brushes.Transparent, IsHitTestVisible = false };
            _svThumb = new Ellipse
            {
                Width = 15,
                Height = 15,
                Stroke = Brushes.White,
                StrokeThickness = 2.5,
                IsHitTestVisible = false,
                Effect = new DropShadowEffect { BlurRadius = 5, ShadowDepth = 1, Opacity = 0.7, Color = Colors.Black }
            };
            svThumbOverlay.Children.Add(_svThumb);
            svHost.Children.Add(svThumbOverlay);

            _svCanvas.SizeChanged += (s, e) =>
            {
                double w = _svCanvas.ActualWidth, h = _svCanvas.ActualHeight;
                _svHueRect.Width = satRect.Width = valRect.Width = w;
                _svHueRect.Height = satRect.Height = valRect.Height = h;
                _svCanvas.Clip = new RectangleGeometry(new Rect(0, 0, w, h), 7, 7);
                PositionThumbs();
            };
            _svCanvas.MouseLeftButtonDown += (s, e) => { _draggingSv = true; _svCanvas.CaptureMouse(); UpdateSv(e.GetPosition(_svCanvas)); };
            _svCanvas.MouseMove += (s, e) => { if (_draggingSv) UpdateSv(e.GetPosition(_svCanvas)); };
            _svCanvas.MouseLeftButtonUp += (s, e) => { _draggingSv = false; _svCanvas.ReleaseMouseCapture(); };
            stack.Children.Add(svHost);

            // 3. Rounded Rainbow Hue Bar
            var hueWrap = new Grid { Height = 20, Margin = new Thickness(0, 0, 0, 11) };
            hueWrap.Children.Add(new Border
            {
                Height = 12,
                CornerRadius = new CornerRadius(6),
                VerticalAlignment = VerticalAlignment.Center,
                Background = new LinearGradientBrush(new GradientStopCollection
                {
                    new GradientStop(Color.FromRgb(255, 0, 0),   0.000),
                    new GradientStop(Color.FromRgb(255, 255, 0), 0.167),
                    new GradientStop(Color.FromRgb(0, 255, 0),   0.333),
                    new GradientStop(Color.FromRgb(0, 255, 255), 0.500),
                    new GradientStop(Color.FromRgb(0, 0, 255),   0.667),
                    new GradientStop(Color.FromRgb(255, 0, 255), 0.833),
                    new GradientStop(Color.FromRgb(255, 0, 0),   1.000),
                }, new Point(0, 0.5), new Point(1, 0.5))
            });
            _hueCanvas = new Canvas { Background = Brushes.Transparent, Cursor = Cursors.Hand };
            _hueThumb = new Ellipse
            {
                Width = 17,
                Height = 17,
                Stroke = Brushes.White,
                StrokeThickness = 2.5,
                IsHitTestVisible = false,
                Effect = new DropShadowEffect { BlurRadius = 5, ShadowDepth = 1, Opacity = 0.7, Color = Colors.Black }
            };
            _hueCanvas.Children.Add(_hueThumb);
            _hueCanvas.SizeChanged += (s, e) => PositionThumbs();
            _hueCanvas.MouseLeftButtonDown += (s, e) => { _draggingHue = true; _hueCanvas.CaptureMouse(); UpdateHue(e.GetPosition(_hueCanvas)); };
            _hueCanvas.MouseMove += (s, e) => { if (_draggingHue) UpdateHue(e.GetPosition(_hueCanvas)); };
            _hueCanvas.MouseLeftButtonUp += (s, e) => { _draggingHue = false; _hueCanvas.ReleaseMouseCapture(); };
            hueWrap.Children.Add(_hueCanvas);
            stack.Children.Add(hueWrap);

            // 4. Format + Hex/RGB Input + Swatch Row
            var inGrid = new Grid { Margin = new Thickness(0, 0, 0, 12) };
            inGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(68) });
            inGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(7) });
            inGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            inGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(7) });
            inGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(36) });

            _formatBtn = MakeCompactButton("Hex \u21C5", false, () =>
            {
                _rgbMode = !_rgbMode;
                _formatBtn.Content = _rgbMode ? "RGB \u21C5" : "Hex \u21C5";
                UpdateCodeInputText();
            });
            _formatBtn.Height = 30;
            Grid.SetColumn(_formatBtn, 0);
            inGrid.Children.Add(_formatBtn);

            var codeBoxWrap = new Border
            {
                Background = _surfaceBg,
                BorderBrush = _borderBrush,
                BorderThickness = new Thickness(1),
                CornerRadius = new CornerRadius(6),
                Height = 30
            };
            _codeInput = new TextBox
            {
                Background = Brushes.Transparent,
                BorderThickness = new Thickness(0),
                Foreground = _textPrimary,
                CaretBrush = _accentBrush,
                FontSize = 12.5,
                FontFamily = new FontFamily("Cascadia Mono, Consolas, Segoe UI"),
                VerticalContentAlignment = VerticalAlignment.Center,
                Padding = new Thickness(8, 0, 8, 0)
            };
            _codeInput.TextChanged += OnCodeChanged;
            codeBoxWrap.Child = _codeInput;
            Grid.SetColumn(codeBoxWrap, 2);
            inGrid.Children.Add(codeBoxWrap);

            _swatchPreview = new Border
            {
                Height = 30,
                CornerRadius = new CornerRadius(6),
                BorderBrush = _borderBrush,
                BorderThickness = new Thickness(1)
            };
            Grid.SetColumn(_swatchPreview, 4);
            inGrid.Children.Add(_swatchPreview);
            stack.Children.Add(inGrid);

            // 5. Glass / Translucent Toggle Row + Expandable Transparency & Blur Sliders
            var glassRow = new DockPanel { Margin = new Thickness(0, 0, 0, 8) };
            _glassSwitch = MakeWin11ToggleSwitch(_glassEnabled, val =>
            {
                _glassEnabled = val;
                if (_glassSlidersCard != null)
                {
                    _glassSlidersCard.Visibility = val ? Visibility.Visible : Visibility.Collapsed;
                    Dispatcher.BeginInvoke(new Action(ClampToWorkArea), System.Windows.Threading.DispatcherPriority.Loaded);
                }
                UpdateMiniFolderColors();
            });
            DockPanel.SetDock(_glassSwitch, Dock.Right);
            glassRow.Children.Add(_glassSwitch);
            glassRow.Children.Add(new TextBlock
            {
                Text = "Glass / Translucent",
                Foreground = _textPrimary,
                FontSize = 12,
                FontWeight = FontWeights.SemiBold,
                VerticalAlignment = VerticalAlignment.Center
            });
            stack.Children.Add(glassRow);

            // Single Glass Slider Card (0% = Clear tinted glass -> 100% = Proper frosted glass)
            _glassSlidersCard = new Border
            {
                Background = _surfaceBg,
                BorderBrush = _borderBrush,
                BorderThickness = new Thickness(1),
                CornerRadius = new CornerRadius(7),
                Padding = new Thickness(10, 8, 10, 7),
                Margin = new Thickness(0, 0, 0, 10),
                Visibility = _glassEnabled ? Visibility.Visible : Visibility.Collapsed
            };
            var slidersStack = new StackPanel();
            slidersStack.Children.Add(MakeFluentSliderRow("Clear  \u2192  Frosted", _glassFrost, out _frostPctLabel, v =>
            {
                _glassFrost = v;
                UpdateMiniFolderColors();
            }, new Thickness(0)));
            _glassSlidersCard.Child = slidersStack;
            stack.Children.Add(_glassSlidersCard);

            // 6. Recent Colors (Strictly 4 swatches + Save)
            var recHdr = new DockPanel { Margin = new Thickness(0, 0, 0, 7) };
            var saveBtn = new Button
            {
                Content = "+ Save",
                Background = Brushes.Transparent,
                BorderThickness = new Thickness(0),
                Foreground = _accentBrush,
                FontSize = 11.5,
                FontWeight = FontWeights.SemiBold,
                Cursor = Cursors.Hand
            };
            saveBtn.Click += (s, e) =>
            {
                PushRecentColor(ColorMath.ToHex(CurrentColor()));
                SaveRecentColorsToConfig();
                RebuildRecentSwatches();
                saveBtn.Content = "Saved \u2713";
                if (_saveFeedbackTimer == null)
                {
                    _saveFeedbackTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(1100) };
                    _saveFeedbackTimer.Tick += (ts, te) =>
                    {
                        _saveFeedbackTimer.Stop();
                        saveBtn.Content = "+ Save";
                    };
                }
                _saveFeedbackTimer.Stop();
                _saveFeedbackTimer.Start();
            };
            DockPanel.SetDock(saveBtn, Dock.Right);
            recHdr.Children.Add(saveBtn);
            recHdr.Children.Add(new TextBlock
            {
                Text = "Recent colors",
                Foreground = _textSecondary,
                FontSize = 11.5,
                FontWeight = FontWeights.SemiBold,
                VerticalAlignment = VerticalAlignment.Center
            });
            stack.Children.Add(recHdr);

            _recentPanel = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 0, 0, 12) };
            RebuildRecentSwatches();
            stack.Children.Add(_recentPanel);

            // 7. Primary Apply Button (stays open so you can keep tweaking; auto-closes after 30s idle)
            _applyBtn = MakeCompactButton("Apply color", true, ApplyColorStayOpen);
            _applyBtn.Height = 34;
            stack.Children.Add(_applyBtn);

            root.Child = stack;
            Content = root;
        }

        // --- Single Compact Options Dropdown ---
        private void ToggleOptionsDropdown()
        {
            if (_optionsPopup.IsOpen)
            {
                _optionsPopup.IsOpen = false;
                return;
            }
            RebuildOptionsMenu();
            _optionsPopup.IsOpen = true;
        }

        private void RebuildOptionsMenu()
        {
            _optionsMenuStack.Children.Clear();

            AddMenuToggle("Dynamic thumbnail", _dynamicEnabled, () =>
            {
                _dynamicEnabled = !_dynamicEnabled;
                UpdateMiniFolderColors();
                _optionsPopup.IsOpen = false;
            });
            AddMenuToggle("Background watcher", NativeWin11.IsWatcherRunning(), () =>
            {
                bool running = NativeWin11.IsWatcherRunning();
                string wPy = System.IO.Path.Combine(_rootDir, "engine", "watcher.py");
                if (running) RunBackgroundPython(_pythonExe, Quote(wPy) + " --stop");
                else { try { Process.Start(new ProcessStartInfo(_pythonwExe, Quote(wPy)) { WorkingDirectory = _rootDir, UseShellExecute = false, CreateNoWindow = true }); } catch { } }
                _optionsPopup.IsOpen = false;
            });
            if (!_isStorePackage)
            {
                AddMenuToggle("Start watcher with Windows", IsStartupEnabled(), () =>
                {
                    bool on = IsStartupEnabled();
                    string cPy = System.IO.Path.Combine(_rootDir, "engine", "context_menu.py");
                    RunBackgroundPython(_pythonExe, Quote(cPy) + (on ? " startup-off" : " startup-on"));
                    if (!on && !NativeWin11.IsWatcherRunning())
                    {
                        string wPy = System.IO.Path.Combine(_rootDir, "engine", "watcher.py");
                        try { Process.Start(new ProcessStartInfo(_pythonwExe, Quote(wPy)) { WorkingDirectory = _rootDir, UseShellExecute = false, CreateNoWindow = true }); } catch { }
                    }
                    _optionsPopup.IsOpen = false;
                });
            }

            if (_targetFolders.Count > 0)
            {
                AddMenuSeparator();
                AddMenuAction("Refresh thumbnail", () =>
                {
                    _optionsPopup.IsOpen = false;
                    RunActionStayOpen("refresh", null, "\u2713 Refreshed");
                });
                AddMenuAction("Reset to default folder", () =>
                {
                    _optionsPopup.IsOpen = false;
                    RunActionStayOpen("reset", null, "\u2713 Reset");
                });
            }

            AddMenuSeparator();
            if (!_isStorePackage)
            {
                AddMenuToggle("Win11 modern right-click", IsModernMenuInstalled(), () =>
                {
                    bool on = IsModernMenuInstalled();
                    string cPy = System.IO.Path.Combine(_rootDir, "engine", "context_menu.py");
                    _optionsPopup.IsOpen = false;
                    RunBackgroundPython(_pythonExe, Quote(cPy) + (on ? " uninstall-modern" : " install-modern"));
                });
            }
            AddMenuToggle("Classic right-click menu", IsClassicMenuInstalled(), () =>
            {
                bool on = IsClassicMenuInstalled();
                string cPy = System.IO.Path.Combine(_rootDir, "engine", "context_menu.py");
                _optionsPopup.IsOpen = false;
                RunBackgroundPython(_pythonExe, Quote(cPy) + (on ? " uninstall" : " install"));
            });
            AddMenuSeparator();
            AddMenuAction("Folder Color Settings...", () =>
            {
                _optionsPopup.IsOpen = false;
                if (_isStorePackage && StoreStartupTask.TryLaunchPackagedControlCenter(_dataDir))
                    return;
                string exe = System.IO.Path.Combine(_rootDir, "shell_ext", "FluentColorFlyout.exe");
                if (!File.Exists(exe)) exe = Process.GetCurrentProcess().MainModule.FileName;
                UnpackagedLauncher.Run(exe, "--settings", _rootDir, false, false, 5000);
            });
        }

        private void AddMenuToggle(string label, bool isChecked, Action onClick)
        {
            var row = MakeMenuRow((isChecked ? "\u2713" : ""), label, onClick);
            _optionsMenuStack.Children.Add(row);
        }

        private void AddMenuAction(string label, Action onClick)
        {
            _optionsMenuStack.Children.Add(MakeMenuRow("", label, onClick));
        }

        private void AddMenuSeparator()
        {
            _optionsMenuStack.Children.Add(new Border
            {
                Height = 1,
                Background = _borderBrush,
                Margin = new Thickness(8, 4, 8, 4)
            });
        }

        private Border MakeMenuRow(string prefix, string label, Action onClick)
        {
            var b = new Border
            {
                Background = Brushes.Transparent,
                CornerRadius = new CornerRadius(5),
                Padding = new Thickness(8, 6, 10, 6),
                Cursor = Cursors.Hand
            };
            var g = new Grid();
            g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(20) });
            g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });

            var p = new TextBlock
            {
                Text = prefix,
                Foreground = _accentBrush,
                FontSize = 12,
                FontWeight = FontWeights.Bold,
                VerticalAlignment = VerticalAlignment.Center
            };
            var t = new TextBlock
            {
                Text = label,
                Foreground = _textPrimary,
                FontSize = 12,
                VerticalAlignment = VerticalAlignment.Center
            };
            Grid.SetColumn(p, 0);
            Grid.SetColumn(t, 1);
            g.Children.Add(p);
            g.Children.Add(t);
            b.Child = g;

            b.MouseEnter += (s, e) => b.Background = _hoverBg;
            b.MouseLeave += (s, e) => b.Background = Brushes.Transparent;
            b.MouseLeftButtonUp += (s, e) => onClick();
            return b;
        }

        // --- Live Mini Fluent Folder Preview ---
        private Canvas BuildMiniFolderPreview(double w, double h)
        {
            var c = new Canvas { Width = w, Height = h };
            double sx = w / 100.0, sy = h / 79.0;
            _prevBack = new System.Windows.Shapes.Path
            {
                Data = Geometry.Parse("M 6,0 L 34,0 C 39,0 41,10 47,10 L 94,10 C 97.5,10 100,12.5 100,16 L 100,73 C 100,76.5 97.5,79 94,79 L 6,79 C 2.5,79 0,76.5 0,73 L 0,6 C 0,2.5 2.5,0 6,0 Z"),
                RenderTransform = new ScaleTransform(sx, sy)
            };
            _prevInner = new System.Windows.Shapes.Path
            {
                Data = Geometry.Parse("M 7,14 L 93,14 C 95.5,14 97,15.5 97,18 L 97,72 L 3,72 L 3,18 C 3,15.5 4.5,14 7,14 Z"),
                RenderTransform = new ScaleTransform(sx, sy)
            };
            _prevDoc = new Border
            {
                Width = 34 * sx,
                Height = 32 * sy,
                Background = Brushes.White,
                CornerRadius = new CornerRadius(1.5)
            };
            Canvas.SetLeft(_prevDoc, 33 * sx);
            Canvas.SetTop(_prevDoc, 18 * sy);

            _prevFrontClosed = new System.Windows.Shapes.Path
            {
                Data = Geometry.Parse("M 6,18 L 36,18 C 41,18 43,12 48,12 L 94,12 C 97.5,12 100,14.5 100,18 L 100,73 C 100,76.5 97.5,79 94,79 L 6,79 C 2.5,79 0,76.5 0,73 L 0,24 C 0,20.5 2.5,18 6,18 Z"),
                RenderTransform = new ScaleTransform(sx, sy)
            };
            _prevFrontOpen = new System.Windows.Shapes.Path
            {
                Data = Geometry.Parse("M 6,47 L 36,47 C 41,47 43,42 48,42 L 94,42 C 97.5,42 100,44.5 100,48 L 100,73 C 100,76.5 97.5,79 94,79 L 6,79 C 2.5,79 0,76.5 0,73 L 0,53 C 0,49.5 2.5,47 6,47 Z"),
                RenderTransform = new ScaleTransform(sx, sy)
            };
            c.Children.Add(_prevBack);
            c.Children.Add(_prevInner);
            c.Children.Add(_prevDoc);
            c.Children.Add(_prevFrontClosed);
            c.Children.Add(_prevFrontOpen);
            return c;
        }

        private void UpdateMiniFolderColors()
        {
            Color mid = CurrentColor();
            double h, s, v;
            ColorMath.RgbToHsv(mid.R, mid.G, mid.B, out h, out s, out v);
            Color backC = ColorMath.HsvToColor(h, Math.Min(1.0, s * 1.1), Math.Max(0.06, v * 0.80));
            Color innerC = ColorMath.HsvToColor(h, s * 0.40, Math.Min(1.0, Math.Max(0.55, v * 0.50 + 0.50)));
            Color fTop = ColorMath.HsvToColor(h, s * 0.88, Math.Min(1.0, v * 1.10 + 0.04));
            Color fBot = ColorMath.HsvToColor(h, Math.Min(1.0, s * 1.08), Math.Max(0.08, v * 0.86));

            if (_glassEnabled)
            {
                double ff = _glassFrost / 100.0; // 0.0 = clear tinted glass, 1.0 = proper frosted glass
                byte aBack = (byte)Math.Max(50, Math.Min(235, (int)Math.Round((0.24 + 0.58 * ff) * 255.0)));
                byte aTop = (byte)Math.Max(48, Math.Min(230, (int)Math.Round((0.20 + 0.62 * ff) * 255.0)));
                byte aBot = (byte)Math.Max(68, Math.Min(242, (int)Math.Round((0.28 + 0.60 * ff) * 255.0)));
                double frost = 0.04 + 0.44 * ff;
                Func<Color, Color> lift = c => Color.FromRgb(
                    (byte)(c.R * (1.0 - frost) + 255.0 * frost),
                    (byte)(c.G * (1.0 - frost) + 255.0 * frost),
                    (byte)(c.B * (1.0 - frost) + 255.0 * frost));

                Color bLift = lift(backC), tLift = lift(fTop), btLift = lift(fBot);
                _prevBack.Fill = new SolidColorBrush(Color.FromArgb(aBack, bLift.R, bLift.G, bLift.B));
                _prevBack.Stroke = new SolidColorBrush(Color.FromArgb(185, 255, 255, 255));
                _prevBack.StrokeThickness = 1.6;
                _prevInner.Fill = new SolidColorBrush(Color.FromArgb((byte)(35 + 60 * ff), 255, 255, 255));
                var fgGlass = new LinearGradientBrush(
                    Color.FromArgb(aTop, tLift.R, tLift.G, tLift.B),
                    Color.FromArgb(aBot, btLift.R, btLift.G, btLift.B),
                    90);
                var rim = new SolidColorBrush(Color.FromArgb(220, 255, 255, 255));
                _prevFrontClosed.Fill = fgGlass;
                _prevFrontClosed.Stroke = rim;
                _prevFrontClosed.StrokeThickness = 2.0;
                _prevFrontOpen.Fill = fgGlass;
                _prevFrontOpen.Stroke = rim;
                _prevFrontOpen.StrokeThickness = 2.0;
            }
            else
            {
                _prevBack.Fill = new SolidColorBrush(backC);
                _prevBack.Stroke = null;
                _prevInner.Fill = new SolidColorBrush(innerC);
                var fg = new LinearGradientBrush(fTop, fBot, 90);
                _prevFrontClosed.Fill = fg;
                _prevFrontClosed.Stroke = null;
                _prevFrontOpen.Fill = fg;
                _prevFrontOpen.Stroke = null;
            }

            Visibility ov = _dynamicEnabled ? Visibility.Visible : Visibility.Collapsed;
            Visibility cv = _dynamicEnabled ? Visibility.Collapsed : Visibility.Visible;
            _prevInner.Visibility = ov;
            _prevDoc.Visibility = ov;
            _prevFrontOpen.Visibility = ov;
            _prevFrontClosed.Visibility = cv;
        }

        // --- Color Updates ---
        private Color CurrentColor() { return ColorMath.HsvToColor(_hue, _sat, _val); }

        private void UpdateSv(Point pt)
        {
            _sat = Math.Max(0.0, Math.Min(1.0, pt.X / Math.Max(1.0, _svCanvas.ActualWidth)));
            _val = 1.0 - Math.Max(0.0, Math.Min(1.0, pt.Y / Math.Max(1.0, _svCanvas.ActualHeight)));
            UpdateColorVisuals();
        }

        private void UpdateHue(Point pt)
        {
            _hue = Math.Max(0.0, Math.Min(0.9999, pt.X / Math.Max(1.0, _hueCanvas.ActualWidth)));
            UpdateColorVisuals();
        }

        private void PositionThumbs()
        {
            if (_svCanvas.ActualWidth > 0 && _svCanvas.ActualHeight > 0)
            {
                Canvas.SetLeft(_svThumb, _sat * _svCanvas.ActualWidth - _svThumb.Width / 2.0);
                Canvas.SetTop(_svThumb, (1.0 - _val) * _svCanvas.ActualHeight - _svThumb.Height / 2.0);
            }
            if (_hueCanvas.ActualWidth > 0 && _hueCanvas.ActualHeight > 0)
            {
                Canvas.SetLeft(_hueThumb, _hue * (_hueCanvas.ActualWidth - _hueThumb.Width));
                Canvas.SetTop(_hueThumb, (_hueCanvas.ActualHeight - _hueThumb.Height) / 2.0);
            }
        }

        private void UpdateColorVisuals()
        {
            Color pure = ColorMath.HsvToColor(_hue, 1.0, 1.0);
            Color cur = CurrentColor();
            _svHueRect.Fill = new SolidColorBrush(pure);
            _hueThumb.Fill = new SolidColorBrush(pure);
            _svThumb.Fill = new SolidColorBrush(cur);
            _swatchPreview.Background = new SolidColorBrush(cur);
            PositionThumbs();
            UpdateCodeInputText();
            UpdateMiniFolderColors();
        }

        private void UpdateCodeInputText()
        {
            if (_updatingInputs) return;
            _updatingInputs = true;
            try
            {
                Color c = CurrentColor();
                _codeInput.Text = _rgbMode ? string.Format("{0}, {1}, {2}", c.R, c.G, c.B) : ColorMath.ToHex(c);
            }
            finally { _updatingInputs = false; }
        }

        private void OnCodeChanged(object sender, TextChangedEventArgs e)
        {
            if (_updatingInputs) return;
            string txt = _codeInput.Text.Trim();
            Color parsed;
            bool ok = false;
            if (!_rgbMode && ColorMath.TryParseHex(txt, out parsed)) ok = true;
            else if (_rgbMode)
            {
                var p = txt.Split(',');
                byte r, g, b;
                if (p.Length == 3 && byte.TryParse(p[0].Trim(), out r) && byte.TryParse(p[1].Trim(), out g) && byte.TryParse(p[2].Trim(), out b))
                {
                    parsed = Color.FromRgb(r, g, b);
                    ok = true;
                }
                else parsed = Colors.Blue;
            }
            else parsed = Colors.Blue;

            if (ok)
            {
                _updatingInputs = true;
                try
                {
                    ColorMath.RgbToHsv(parsed.R, parsed.G, parsed.B, out _hue, out _sat, out _val);
                    Color pure = ColorMath.HsvToColor(_hue, 1.0, 1.0);
                    _svHueRect.Fill = new SolidColorBrush(pure);
                    _hueThumb.Fill = new SolidColorBrush(pure);
                    _svThumb.Fill = new SolidColorBrush(parsed);
                    _swatchPreview.Background = new SolidColorBrush(parsed);
                    PositionThumbs();
                    UpdateMiniFolderColors();
                }
                finally { _updatingInputs = false; }
            }
        }

        // --- Recent Colors (Strictly 4) ---
        private void RebuildRecentSwatches()
        {
            _recentPanel.Children.Clear();
            foreach (string hex in _recentColors.Take(4))
            {
                Color c;
                if (!ColorMath.TryParseHex(hex, out c)) continue;
                string hCopy = hex;
                bool recIsGlass = false;
                _recentGlass.TryGetValue(hCopy, out recIsGlass);
                var outer = new Border
                {
                    Width = 34,
                    Height = 34,
                    CornerRadius = new CornerRadius(17),
                    BorderBrush = Brushes.Transparent,
                    BorderThickness = new Thickness(1.5),
                    Margin = new Thickness(0, 0, 10, 0),
                    Cursor = Cursors.Hand,
                    ToolTip = recIsGlass ? (hCopy + " (Glass)") : hCopy,
                    Child = new Ellipse
                    {
                        Width = 28,
                        Height = 28,
                        Fill = new SolidColorBrush(recIsGlass ? Color.FromArgb(0xB8, c.R, c.G, c.B) : c),
                        Stroke = new SolidColorBrush(recIsGlass ? Color.FromArgb(0xCC, 0xFF, 0xFF, 0xFF) : Color.FromArgb(45, 255, 255, 255)),
                        StrokeThickness = recIsGlass ? 1.4 : 1
                    }
                };
                outer.MouseEnter += (s, e) => outer.BorderBrush = _accentBrush;
                outer.MouseLeave += (s, e) => outer.BorderBrush = Brushes.Transparent;
                outer.MouseLeftButtonUp += (s, e) =>
                {
                    ColorMath.RgbToHsv(c.R, c.G, c.B, out _hue, out _sat, out _val);
                    bool savedGlass;
                    if (_recentGlass.TryGetValue(hCopy, out savedGlass))
                    {
                        _glassEnabled = savedGlass;
                        if (_glassSwitch != null) _glassSwitch.IsChecked = _glassEnabled;
                        if (_glassSlidersCard != null) _glassSlidersCard.Visibility = _glassEnabled ? Visibility.Visible : Visibility.Collapsed;
                    }
                    UpdateColorVisuals();
                };
                _recentPanel.Children.Add(outer);
            }
        }

        private void PushRecentColor(string hex)
        {
            hex = hex.Trim().ToUpperInvariant();
            if (!hex.StartsWith("#")) hex = "#" + hex;
            _recentColors.RemoveAll(x => string.Equals(x, hex, StringComparison.OrdinalIgnoreCase));
            _recentColors.Insert(0, hex);
            if (_recentColors.Count > 4) _recentColors = _recentColors.Take(4).ToList();
            _recentGlass[hex] = _glassEnabled;
        }

        private void SaveRecentColorsToConfig()
        {
            string hx = _recentColors[0];
            bool gls = _glassEnabled;
            int fr = _glassFrost;
            Task.Run(() =>
            {
                string req = string.Format("{{\"cmd\":\"save_recent\",\"color\":{0},\"glass\":{1},\"transparency\":{2},\"blur\":{3}}}",
                    JsonEsc(hx), gls ? "true" : "false", 100 - fr, fr);
                if (!SendWorkerCommand(req))
                {
                    string eng = System.IO.Path.Combine(_rootDir, "engine");
                    string py = "import sys; sys.path.insert(0, r'" + eng + "'); from state import add_recent_color; from palette import get_color; from generate_icons import ensure_color_assets; add_recent_color('" + hx + "', 4, glass=" + (gls ? "True" : "False") + "); ensure_color_assets(get_color('" + hx + "'), glass=" + (gls ? "True" : "False") + ", glass_blur=" + fr + ", need_open_layers=False)";
                    RunBackgroundPython(_pythonExe, "-c " + Quote(py));
                }
            });
        }

        // --- Apply & Engine Calls (Stay Open + 30s Idle Timer) ---
        private void ApplyColorStayOpen()
        {
            if (_busy) return;
            ResetAutoCloseTimer();
            string hex = ColorMath.ToHex(CurrentColor());
            PushRecentColor(hex);
            RebuildRecentSwatches();

            if (_targetFolders.Count == 0)
            {
                using (var dlg = new System.Windows.Forms.FolderBrowserDialog())
                {
                    dlg.Description = "Choose a folder to apply this color to (or right-click any folder in File Explorer)";
                    if (dlg.ShowDialog() == System.Windows.Forms.DialogResult.OK && Directory.Exists(dlg.SelectedPath))
                    {
                        _targetFolders.Add(System.IO.Path.GetFullPath(dlg.SelectedPath));
                        string nm = System.IO.Path.GetFileName(_targetFolders[0]);
                        _folderTitle.Text = string.IsNullOrEmpty(nm) ? _targetFolders[0] : nm;
                        RunActionStayOpen("apply", hex, "\u2713 Applied");
                        return;
                    }
                }
                SaveRecentColorsToConfig();
                FlashApplyFeedback("\u2713 Saved");
                return;
            }

            RunActionStayOpen("apply", hex, "\u2713 Applied");
        }

        private void FlashApplyFeedback(string text)
        {
            _applyBtn.Content = text;
            _applyBtn.IsEnabled = true;
            if (_appliedFeedbackTimer == null)
            {
                _appliedFeedbackTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(1100) };
                _appliedFeedbackTimer.Tick += (s, e) =>
                {
                    _appliedFeedbackTimer.Stop();
                    if (!_busy) _applyBtn.Content = "Apply color";
                };
            }
            _appliedFeedbackTimer.Stop();
            _appliedFeedbackTimer.Start();
        }

        private void RunActionStayOpen(string verb, string colorArg, string okLabel)
        {
            if (_busy || _isClosing) return;
            _busy = true;
            _applyBtn.Content = "Applying...";
            _applyBtn.IsEnabled = false;

            string cliPy = System.IO.Path.Combine(_rootDir, "engine", "cli.py");
            var targets = _targetFolders.ToList();
            bool dyn = _dynamicEnabled;
            bool gls = _glassEnabled;
            int gFrost = _glassFrost;
            int gTrans = 100 - gFrost;

            Task.Run(() =>
            {
                try
                {
                    // Fast path: use warm persistent stdio worker (~90-140 ms!)
                    string foldersJson = "[" + string.Join(",", targets.Select(JsonEsc)) + "]";
                    string req;
                    if (verb == "apply")
                    {
                        req = string.Format(
                            "{{\"cmd\":\"apply\",\"folders\":{0},\"color\":{1},\"dynamic\":{2},\"glass\":{3},\"transparency\":{4},\"blur\":{5}}}",
                            foldersJson, JsonEsc(colorArg), dyn ? "true" : "false", gls ? "true" : "false", gTrans, gFrost);
                    }
                    else
                    {
                        req = string.Format("{{\"cmd\":{0},\"folders\":{1}}}", JsonEsc(verb), foldersJson);
                    }

                    bool ok = SendWorkerCommand(req);
                    if (!ok)
                    {
                        // Fallback to a single batched CLI process if warm worker isn't ready yet
                        var args = new List<string> { Quote(cliPy) };
                        if (verb == "apply")
                        {
                            args.Add("apply-batch");
                            args.Add(Quote(colorArg));
                            foreach (string folder in targets) args.Add(Quote(folder));
                            if (!dyn) args.Add("--static");
                            args.Add(gls ? "--glass" : "--solid");
                            if (gls)
                            {
                                args.Add("--transparency");
                                args.Add(gTrans.ToString());
                                args.Add("--blur");
                                args.Add(gFrost.ToString());
                            }
                        }
                        else if (verb == "refresh" || verb == "reset")
                        {
                            args.Add(verb + "-batch");
                            foreach (string folder in targets) args.Add(Quote(folder));
                        }
                        try
                        {
                            var psi = new ProcessStartInfo(_pythonExe, string.Join(" ", args))
                            {
                                WorkingDirectory = _rootDir,
                                UseShellExecute = false,
                                CreateNoWindow = true
                            };
                            using (var p = Process.Start(psi)) p.WaitForExit(15000);
                        }
                        catch { }
                        if (!_isClosing) StartWarmWorkerAsync();
                    }
                }
                finally
                {
                    if (!_isClosing)
                    {
                        Dispatcher.BeginInvoke((Action)(() =>
                        {
                            if (_isClosing) return;
                            _busy = false;
                            ResetAutoCloseTimer();
                            FlashApplyFeedback(okLabel);
                        }));
                    }
                }
            });
        }

        private void RunBackgroundPython(string exe, string argLine)
        {
            Task.Run(() =>
            {
                try
                {
                    if (_isStorePackage)
                    {
                        UnpackagedLauncher.Run(exe, argLine, _rootDir, true, true, 20000);
                    }
                    else
                    {
                        var psi = new ProcessStartInfo(exe, argLine)
                        {
                            WorkingDirectory = _rootDir,
                            UseShellExecute = false,
                            CreateNoWindow = true
                        };
                        using (var p = Process.Start(psi)) p.WaitForExit(20000);
                    }
                }
                catch { }
            });
        }

        // --- Lightweight Order-Independent JSON Parser (Zero External Dependencies) ---
        private sealed class MiniJson
        {
            private readonly string _s;
            private int _i;
            private MiniJson(string s) { _s = s; }

            public static object Parse(string s)
            {
                if (string.IsNullOrEmpty(s)) return null;
                var p = new MiniJson(s);
                return p.ReadValue();
            }

            private void SkipWs()
            {
                while (_i < _s.Length && char.IsWhiteSpace(_s[_i])) _i++;
            }

            private object ReadValue()
            {
                SkipWs();
                if (_i >= _s.Length) return null;
                char c = _s[_i];
                if (c == '{') return ReadObject();
                if (c == '[') return ReadArray();
                if (c == '"') return ReadString();
                if (c == 't' && _i + 4 <= _s.Length && _s.Substring(_i, 4) == "true") { _i += 4; return true; }
                if (c == 'f' && _i + 5 <= _s.Length && _s.Substring(_i, 5) == "false") { _i += 5; return false; }
                if (c == 'n' && _i + 4 <= _s.Length && _s.Substring(_i, 4) == "null") { _i += 4; return null; }
                return ReadNumber();
            }

            private Dictionary<string, object> ReadObject()
            {
                var d = new Dictionary<string, object>(StringComparer.OrdinalIgnoreCase);
                _i++; // '{'
                SkipWs();
                if (_i < _s.Length && _s[_i] == '}') { _i++; return d; }
                while (_i < _s.Length)
                {
                    SkipWs();
                    string k = ReadString();
                    SkipWs();
                    if (_i < _s.Length && _s[_i] == ':') _i++;
                    object v = ReadValue();
                    if (k != null) d[k] = v;
                    SkipWs();
                    if (_i < _s.Length && _s[_i] == ',') { _i++; continue; }
                    if (_i < _s.Length && _s[_i] == '}') { _i++; break; }
                    break;
                }
                return d;
            }

            private List<object> ReadArray()
            {
                var list = new List<object>();
                _i++; // '['
                SkipWs();
                if (_i < _s.Length && _s[_i] == ']') { _i++; return list; }
                while (_i < _s.Length)
                {
                    list.Add(ReadValue());
                    SkipWs();
                    if (_i < _s.Length && _s[_i] == ',') { _i++; continue; }
                    if (_i < _s.Length && _s[_i] == ']') { _i++; break; }
                    break;
                }
                return list;
            }

            private string ReadString()
            {
                if (_i >= _s.Length || _s[_i] != '"') return null;
                _i++;
                var sb = new StringBuilder();
                while (_i < _s.Length)
                {
                    char c = _s[_i++];
                    if (c == '"') return sb.ToString();
                    if (c == '\\' && _i < _s.Length)
                    {
                        char e = _s[_i++];
                        if (e == '"' || e == '\\' || e == '/') sb.Append(e);
                        else if (e == 'b') sb.Append('\b');
                        else if (e == 'f') sb.Append('\f');
                        else if (e == 'n') sb.Append('\n');
                        else if (e == 'r') sb.Append('\r');
                        else if (e == 't') sb.Append('\t');
                        else if (e == 'u' && _i + 4 <= _s.Length)
                        {
                            int code;
                            if (int.TryParse(_s.Substring(_i, 4), System.Globalization.NumberStyles.HexNumber, null, out code))
                                sb.Append((char)code);
                            _i += 4;
                        }
                    }
                    else sb.Append(c);
                }
                return sb.ToString();
            }

            private object ReadNumber()
            {
                int start = _i;
                while (_i < _s.Length && ("-0123456789.eE+".IndexOf(_s[_i]) >= 0)) _i++;
                string tok = _s.Substring(start, _i - start);
                double dv;
                if (double.TryParse(tok, System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out dv))
                    return dv;
                return 0.0;
            }
        }

        // --- Config & Registry State ---
        private void LoadConfigState()
        {
            string cfgPath = System.IO.Path.Combine(_dataDir, "config.json");
            if (!File.Exists(cfgPath)) return;
            try
            {
                string json = File.ReadAllText(cfgPath, Encoding.UTF8);
                var root = MiniJson.Parse(json) as Dictionary<string, object>;
                if (root == null) return;

                object rcObj;
                if (root.TryGetValue("recent_colors", out rcObj) && rcObj is List<object>)
                {
                    var found = new List<string>();
                    foreach (object item in (List<object>)rcObj)
                    {
                        string hx = item as string;
                        if (!string.IsNullOrEmpty(hx) && hx.Length == 7 && hx[0] == '#')
                            found.Add(hx.ToUpperInvariant());
                    }
                    if (found.Count > 0) _recentColors = found.Take(4).ToList();
                }

                object rgObj;
                if (root.TryGetValue("recent_glass", out rgObj) && rgObj is Dictionary<string, object>)
                {
                    _recentGlass.Clear();
                    foreach (var kv in (Dictionary<string, object>)rgObj)
                    {
                        if (kv.Value is bool) _recentGlass[kv.Key.ToUpperInvariant()] = (bool)kv.Value;
                    }
                }

                // Pre-load current folder's color (BOTH custom AND preset!), dynamic, glass & frost level
                object foldersObj;
                if (_targetFolders.Count > 0 && root.TryGetValue("folders", out foldersObj) && foldersObj is Dictionary<string, object>)
                {
                    string target = _targetFolders[0];
                    var foldersDict = (Dictionary<string, object>)foldersObj;
                    Dictionary<string, object> match = null;
                    object directObj;
                    if (foldersDict.TryGetValue(target, out directObj) && directObj is Dictionary<string, object>)
                    {
                        match = (Dictionary<string, object>)directObj;
                    }
                    else
                    {
                        foreach (var kv in foldersDict)
                        {
                            var entry = kv.Value as Dictionary<string, object>;
                            object pObj;
                            if (entry != null && entry.TryGetValue("path", out pObj) &&
                                string.Equals(pObj as string, target, StringComparison.OrdinalIgnoreCase))
                            {
                                match = entry;
                                break;
                            }
                        }
                    }

                    if (match != null)
                    {
                        object v;
                        if (match.TryGetValue("dynamic", out v) && v is bool) _dynamicEnabled = (bool)v;
                        if (match.TryGetValue("glass", out v) && v is bool) _glassEnabled = (bool)v;
                        if (match.TryGetValue("glass_blur", out v) && v is double) _glassFrost = SnapToGlassLevel((int)Math.Round((double)v));
                        if (match.TryGetValue("color", out v) && v is string)
                        {
                            string colKey = (string)v;
                            string hexToLoad = null;
                            if (colKey.StartsWith("custom_", StringComparison.OrdinalIgnoreCase))
                                hexToLoad = "#" + colKey.Substring(7);
                            else if (PresetSlugToHex.ContainsKey(colKey))
                                hexToLoad = PresetSlugToHex[colKey];

                            Color c;
                            if (!string.IsNullOrEmpty(hexToLoad) && ColorMath.TryParseHex(hexToLoad, out c))
                                ColorMath.RgbToHsv(c.R, c.G, c.B, out _hue, out _sat, out _val);
                        }
                    }
                }
            }
            catch { }
        }

        private bool IsStartupEnabled()
        {
            try { using (var k = Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\Windows\CurrentVersion\Run")) return k != null && k.GetValue("FluentFolderIconsWatcher") != null; }
            catch { return false; }
        }

        private bool IsClassicMenuInstalled()
        {
            try { using (var k = Registry.CurrentUser.OpenSubKey(@"Software\Classes\Directory\shell\FluentFolderColor")) return k != null; }
            catch { return false; }
        }

        private bool IsModernMenuInstalled()
        {
            try
            {
                using (var k = Registry.CurrentUser.OpenSubKey(@"Software\Classes\Local Settings\Software\Microsoft\Windows\CurrentVersion\AppModel\Repository\Packages"))
                    return k != null && k.GetSubKeyNames().Any(n => n.StartsWith("FluentDynamicFolderIcons.ShellExt_", StringComparison.OrdinalIgnoreCase));
            }
            catch { return false; }
        }

        private Button MakeCompactButton(string text, bool primary, Action onClick)
        {
            var bgNormal = primary ? _accentBrush : _surfaceBg;
            var bgHover = primary
                ? new SolidColorBrush(Color.FromArgb(0xDC, _accent.R, _accent.G, _accent.B))
                : new SolidColorBrush(_darkMode ? Color.FromArgb(0x98, 0x3C, 0x3C, 0x3C) : Color.FromArgb(0xEE, 0xF0, 0xF0, 0xF0));

            var btn = new Button
            {
                Content = text,
                Background = bgNormal,
                Foreground = primary ? _accentTextBrush : _textPrimary,
                BorderBrush = _borderBrush,
                BorderThickness = new Thickness(primary ? 0 : 1),
                FontSize = 12.5,
                FontWeight = FontWeights.SemiBold,
                Cursor = Cursors.Hand
            };
            var tpl = new ControlTemplate(typeof(Button));
            var border = new FrameworkElementFactory(typeof(Border));
            border.SetValue(Border.CornerRadiusProperty, new CornerRadius(6));
            border.SetBinding(Border.BackgroundProperty, new System.Windows.Data.Binding("Background") { RelativeSource = System.Windows.Data.RelativeSource.TemplatedParent });
            border.SetBinding(Border.BorderBrushProperty, new System.Windows.Data.Binding("BorderBrush") { RelativeSource = System.Windows.Data.RelativeSource.TemplatedParent });
            border.SetBinding(Border.BorderThicknessProperty, new System.Windows.Data.Binding("BorderThickness") { RelativeSource = System.Windows.Data.RelativeSource.TemplatedParent });
            border.SetBinding(Border.PaddingProperty, new System.Windows.Data.Binding("Padding") { RelativeSource = System.Windows.Data.RelativeSource.TemplatedParent });
            var cp = new FrameworkElementFactory(typeof(ContentPresenter));
            cp.SetValue(ContentPresenter.HorizontalAlignmentProperty, HorizontalAlignment.Center);
            cp.SetValue(ContentPresenter.VerticalAlignmentProperty, VerticalAlignment.Center);
            border.AppendChild(cp);
            tpl.VisualTree = border;
            btn.Template = tpl;
            btn.MouseEnter += (s, e) => btn.Background = bgHover;
            btn.MouseLeave += (s, e) => btn.Background = bgNormal;
            btn.Click += (s, e) => onClick();
            return btn;
        }

        private CheckBox MakeWin11ToggleSwitch(bool initial, Action<bool> onChanged)
        {
            var cb = new CheckBox { IsChecked = initial, Cursor = Cursors.Hand, VerticalAlignment = VerticalAlignment.Center };
            var tpl = new ControlTemplate(typeof(CheckBox));

            var track = new FrameworkElementFactory(typeof(Border), "Track");
            track.SetValue(Border.WidthProperty, 36.0);
            track.SetValue(Border.HeightProperty, 18.0);
            track.SetValue(Border.CornerRadiusProperty, new CornerRadius(9));
            track.SetValue(Border.BackgroundProperty, Brushes.Transparent);
            track.SetValue(Border.BorderBrushProperty, _textSecondary);
            track.SetValue(Border.BorderThicknessProperty, new Thickness(1.2));

            var knob = new FrameworkElementFactory(typeof(Ellipse), "Knob");
            knob.SetValue(Ellipse.WidthProperty, 10.0);
            knob.SetValue(Ellipse.HeightProperty, 10.0);
            knob.SetValue(Ellipse.FillProperty, _textSecondary);
            knob.SetValue(Ellipse.HorizontalAlignmentProperty, HorizontalAlignment.Left);
            knob.SetValue(Ellipse.VerticalAlignmentProperty, VerticalAlignment.Center);
            knob.SetValue(Ellipse.MarginProperty, new Thickness(3, 0, 0, 0));

            track.AppendChild(knob);
            tpl.VisualTree = track;

            var trig = new Trigger { Property = ToggleButton.IsCheckedProperty, Value = true };
            trig.Setters.Add(new Setter(Border.BackgroundProperty, _accentBrush, "Track"));
            trig.Setters.Add(new Setter(Border.BorderBrushProperty, _accentBrush, "Track"));
            trig.Setters.Add(new Setter(Ellipse.FillProperty, _accentTextBrush, "Knob"));
            trig.Setters.Add(new Setter(Ellipse.HorizontalAlignmentProperty, HorizontalAlignment.Right, "Knob"));
            trig.Setters.Add(new Setter(Ellipse.MarginProperty, new Thickness(0, 0, 3, 0), "Knob"));
            tpl.Triggers.Add(trig);

            cb.Template = tpl;
            cb.Checked += (s, e) => onChanged(true);
            cb.Unchecked += (s, e) => onChanged(false);
            return cb;
        }

        private void ClampToWorkArea()
        {
            int cx = (int)Math.Round(Left + (ActualWidth > 0 ? ActualWidth : Width) / 2.0);
            int cy = (int)Math.Round(Top + (ActualHeight > 0 ? ActualHeight : 200) / 2.0);
            var src = PresentationSource.FromVisual(this);
            if (src != null && src.CompositionTarget != null)
            {
                Point devPt = src.CompositionTarget.TransformToDevice.Transform(new Point(cx, cy));
                cx = (int)Math.Round(devPt.X);
                cy = (int)Math.Round(devPt.Y);
            }
            Rect wa = GetMonitorWorkAreaDip(cx, cy);
            double h = ActualHeight;
            if (Top + h > wa.Bottom - 10)
                Top = Math.Max(wa.Top + 10, wa.Bottom - h - 10);
        }

        private UIElement MakeFluentSliderRow(string label, int initialVal, out TextBlock pctText, Action<int> onChanged, Thickness margin)
        {
            int curIdx = GlassLevelIndex(initialVal);
            int curVal = GlassLevels[curIdx];

            var container = new StackPanel { Margin = margin };
            var top = new DockPanel { Margin = new Thickness(0, 0, 0, 4) };
            var valLbl = new TextBlock
            {
                Text = curVal + "%",
                Foreground = _textSecondary,
                FontSize = 11,
                FontFamily = new FontFamily("Cascadia Mono, Consolas, Segoe UI"),
                VerticalAlignment = VerticalAlignment.Center
            };
            pctText = valLbl;
            DockPanel.SetDock(valLbl, Dock.Right);
            top.Children.Add(valLbl);
            top.Children.Add(new TextBlock
            {
                Text = label,
                Foreground = _textSecondary,
                FontSize = 11.5,
                VerticalAlignment = VerticalAlignment.Center
            });
            container.Children.Add(top);

            // Modern WinUI 3 9-Level Discrete Slider (entire 26px row is clickable/draggable!)
            var trackGrid = new Grid { Height = 26, Background = Brushes.Transparent, Cursor = Cursors.Hand };
            var bgTrack = new Border
            {
                Height = 4,
                CornerRadius = new CornerRadius(2),
                Background = _borderBrush,
                VerticalAlignment = VerticalAlignment.Center,
                Margin = new Thickness(8, 0, 8, 0),
                IsHitTestVisible = false
            };
            var fillTrack = new Border
            {
                Height = 4,
                CornerRadius = new CornerRadius(2),
                Background = _accentBrush,
                HorizontalAlignment = HorizontalAlignment.Left,
                VerticalAlignment = VerticalAlignment.Center,
                Margin = new Thickness(8, 0, 8, 0),
                IsHitTestVisible = false
            };

            var dotsCanvas = new Canvas { Background = Brushes.Transparent, IsHitTestVisible = false };
            var dots = new Ellipse[GlassLevels.Length];
            var dotInactiveBrush = new SolidColorBrush(_darkMode ? Color.FromArgb(0x55, 0xFF, 0xFF, 0xFF) : Color.FromArgb(0x45, 0x00, 0x00, 0x00));
            var dotActiveBrush = new SolidColorBrush(_darkMode ? Color.FromArgb(0xCC, 0xFF, 0xFF, 0xFF) : Color.FromArgb(0xAA, 0xFF, 0xFF, 0xFF));
            for (int i = 0; i < GlassLevels.Length; i++)
            {
                dots[i] = new Ellipse { Width = 3.5, Height = 3.5, Fill = dotInactiveBrush };
                dotsCanvas.Children.Add(dots[i]);
            }

            // Sleek Windows 11 WinUI 3 double-ring circular slider thumb
            var thumbOuter = new Grid
            {
                Width = 18,
                Height = 18,
                IsHitTestVisible = false,
                Effect = new DropShadowEffect { BlurRadius = 5, ShadowDepth = 1, Opacity = 0.45, Color = Colors.Black }
            };
            var thumbRing = new Ellipse
            {
                Width = 18,
                Height = 18,
                Fill = new SolidColorBrush(_darkMode ? Color.FromRgb(0x3A, 0x3A, 0x3A) : Colors.White),
                Stroke = new SolidColorBrush(_darkMode ? Color.FromArgb(0x30, 0xFF, 0xFF, 0xFF) : Color.FromArgb(0x22, 0x00, 0x00, 0x00)),
                StrokeThickness = 1
            };
            var thumbCore = new Ellipse
            {
                Width = 10,
                Height = 10,
                Fill = _accentBrush
            };
            thumbOuter.Children.Add(thumbRing);
            thumbOuter.Children.Add(thumbCore);
            dotsCanvas.Children.Add(thumbOuter);

            trackGrid.Children.Add(bgTrack);
            trackGrid.Children.Add(fillTrack);
            trackGrid.Children.Add(dotsCanvas);

            bool dragging = false;

            Action updateVisual = () =>
            {
                double w = trackGrid.ActualWidth;
                double h = trackGrid.ActualHeight;
                if (w <= 18) return;
                double pad = 9.0;
                double usable = w - pad * 2.0;
                double frac = curIdx / (double)(GlassLevels.Length - 1);

                fillTrack.Width = Math.Max(0, frac * usable);
                for (int i = 0; i < GlassLevels.Length; i++)
                {
                    double cx = pad + (i / (double)(GlassLevels.Length - 1)) * usable;
                    dots[i].Fill = (i < curIdx) ? dotActiveBrush : dotInactiveBrush;
                    dots[i].Visibility = (i == curIdx) ? Visibility.Hidden : Visibility.Visible;
                    Canvas.SetLeft(dots[i], cx - dots[i].Width / 2.0);
                    Canvas.SetTop(dots[i], (h - dots[i].Height) / 2.0);
                }

                double tx = pad + frac * usable;
                Canvas.SetLeft(thumbOuter, tx - thumbOuter.Width / 2.0);
                Canvas.SetTop(thumbOuter, (h - thumbOuter.Height) / 2.0);
                valLbl.Text = GlassLevels[curIdx] + "%";
            };

            Action<Point> applyPt = pt =>
            {
                double w = Math.Max(18.0, trackGrid.ActualWidth);
                double pad = 9.0;
                double usable = Math.Max(1.0, w - pad * 2.0);
                double f = Math.Max(0.0, Math.Min(1.0, (pt.X - pad) / usable));
                int nIdx = (int)Math.Round(f * (GlassLevels.Length - 1));
                if (nIdx != curIdx)
                {
                    curIdx = nIdx;
                    curVal = GlassLevels[curIdx];
                    updateVisual();
                    onChanged(curVal);
                }
            };

            trackGrid.MouseEnter += (s, e) => { thumbCore.Width = 12; thumbCore.Height = 12; };
            trackGrid.MouseLeave += (s, e) => { if (!dragging) { thumbCore.Width = 10; thumbCore.Height = 10; } };
            trackGrid.SizeChanged += (s, e) => updateVisual();
            trackGrid.MouseLeftButtonDown += (s, e) => { dragging = true; thumbCore.Width = 9; thumbCore.Height = 9; trackGrid.CaptureMouse(); applyPt(e.GetPosition(trackGrid)); };
            trackGrid.MouseMove += (s, e) => { if (dragging) applyPt(e.GetPosition(trackGrid)); };
            trackGrid.MouseLeftButtonUp += (s, e) => { dragging = false; thumbCore.Width = 10; thumbCore.Height = 10; trackGrid.ReleaseMouseCapture(); };

            container.Children.Add(trackGrid);
            return container;
        }

        private static string Quote(string s)
        {
            if (s == null) return "\"\"";
            var sb = new StringBuilder();
            sb.Append('"');
            int backslashes = 0;
            for (int i = 0; i < s.Length; i++)
            {
                char ch = s[i];
                if (ch == '\\')
                {
                    backslashes++;
                }
                else if (ch == '"')
                {
                    sb.Append('\\', backslashes * 2 + 1);
                    sb.Append('"');
                    backslashes = 0;
                }
                else
                {
                    sb.Append('\\', backslashes);
                    sb.Append(ch);
                    backslashes = 0;
                }
            }
            sb.Append('\\', backslashes * 2);
            sb.Append('"');
            return sb.ToString();
        }
    }

    // =========================================================================
    // Store Runtime Stager + Unpackaged Breakaway Launcher + Control Center UI
    // =========================================================================
    internal static class StoreRuntimeStager
    {
        public static string FindPackageRoot()
        {
            string exeDir = AppDomain.CurrentDomain.BaseDirectory.TrimEnd('\\', '/');
            if (Directory.Exists(System.IO.Path.Combine(exeDir, "engine"))) return exeDir;
            string parent = System.IO.Path.GetDirectoryName(exeDir);
            if (!string.IsNullOrEmpty(parent) && Directory.Exists(System.IO.Path.Combine(parent, "engine"))) return parent;
            return exeDir;
        }

        public static bool IsWindowsAppsPath(string path)
        {
            return !string.IsNullOrEmpty(path) && path.IndexOf("WindowsApps", StringComparison.OrdinalIgnoreCase) >= 0;
        }

        public static string GetDataDir(string pkgRoot)
        {
            if (IsWindowsAppsPath(pkgRoot))
            {
                return System.IO.Path.Combine(
                    Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                    "FolderColorData");
            }
            return pkgRoot;
        }

        public static string GetPkgMarkerName(string pkgRoot)
        {
            return System.IO.Path.GetFileName(pkgRoot.TrimEnd('\\', '/'));
        }

        public static bool IsAlreadyStaged(string pkgRoot, string dataDir)
        {
            if (!IsWindowsAppsPath(pkgRoot) || string.Equals(pkgRoot, dataDir, StringComparison.OrdinalIgnoreCase))
                return true;
            if (!File.Exists(System.IO.Path.Combine(dataDir, "runtime", "python.exe")) ||
                !File.Exists(System.IO.Path.Combine(dataDir, "runtime", "pythonw.exe")) ||
                !File.Exists(System.IO.Path.Combine(dataDir, "shell_ext", "FluentColorFlyout.exe")) ||
                !File.Exists(System.IO.Path.Combine(dataDir, "engine", "cli.py")))
                return false;

            string markerPath = System.IO.Path.Combine(dataDir, ".staged_pkg");
            if (!File.Exists(markerPath)) return false;
            try
            {
                string recorded = File.ReadAllText(markerPath, Encoding.UTF8).Trim();
                return string.Equals(recorded, GetPkgMarkerName(pkgRoot), StringComparison.OrdinalIgnoreCase);
            }
            catch { return false; }
        }

        public static void EnsureStaged(string pkgRoot, string dataDir, Action<int, string> onProgress)
        {
            if (IsAlreadyStaged(pkgRoot, dataDir))
            {
                if (onProgress != null) onProgress(100, "Portable runtime ready.");
                return;
            }

            bool createdNew;
            using (var mtx = new Mutex(false, @"Local\FolderColorStoreStageLock_v1", out createdNew))
            {
                bool locked = false;
                try
                {
                    try { locked = mtx.WaitOne(30000); }
                    catch (AbandonedMutexException) { locked = true; }

                    if (IsAlreadyStaged(pkgRoot, dataDir))
                    {
                        if (onProgress != null) onProgress(100, "Portable runtime ready.");
                        return;
                    }

                    Directory.CreateDirectory(dataDir);
                    var copyJobs = new List<Tuple<string, string>>();

                    Action<string, string, bool> collect = null;
                    collect = (srcDir, dstDir, recurse) =>
                    {
                        if (!Directory.Exists(srcDir)) return;
                        foreach (string f in Directory.GetFiles(srcDir))
                        {
                            copyJobs.Add(Tuple.Create(f, System.IO.Path.Combine(dstDir, System.IO.Path.GetFileName(f))));
                        }
                        if (recurse)
                        {
                            foreach (string sub in Directory.GetDirectories(srcDir))
                            {
                                string name = System.IO.Path.GetFileName(sub);
                                collect(sub, System.IO.Path.Combine(dstDir, name), true);
                            }
                        }
                    };

                    collect(System.IO.Path.Combine(pkgRoot, "runtime"), System.IO.Path.Combine(dataDir, "runtime"), true);
                    collect(System.IO.Path.Combine(pkgRoot, "engine"), System.IO.Path.Combine(dataDir, "engine"), true);
                    collect(System.IO.Path.Combine(pkgRoot, "assets"), System.IO.Path.Combine(dataDir, "assets"), true);
                    collect(System.IO.Path.Combine(pkgRoot, "icons"), System.IO.Path.Combine(dataDir, "icons"), false);

                    string extSrc = System.IO.Path.Combine(pkgRoot, "shell_ext");
                    string extDst = System.IO.Path.Combine(dataDir, "shell_ext");
                    foreach (string exe in new[] { "FluentColorFlyout.exe", "FluentQuickApply.exe", "FolderColorWatcher.exe" })
                    {
                        string sp = System.IO.Path.Combine(extSrc, exe);
                        if (File.Exists(sp))
                            copyJobs.Add(Tuple.Create(sp, System.IO.Path.Combine(extDst, exe)));
                    }

                    int total = Math.Max(1, copyJobs.Count);
                    for (int i = 0; i < copyJobs.Count; i++)
                    {
                        string src = copyJobs[i].Item1;
                        string dst = copyJobs[i].Item2;
                        string parent = System.IO.Path.GetDirectoryName(dst);
                        if (!string.IsNullOrEmpty(parent)) Directory.CreateDirectory(parent);
                        try
                        {
                            File.Copy(src, dst, true);
                        }
                        catch
                        {
                            try
                            {
                                string old = dst + ".old";
                                if (File.Exists(old)) File.Delete(old);
                                if (File.Exists(dst)) File.Move(dst, old);
                                File.Copy(src, dst, true);
                            }
                            catch { }
                        }

                        if (onProgress != null && (i % 40 == 0 || i == copyJobs.Count - 1))
                        {
                            int pct = (int)Math.Round(100.0 * (i + 1) / total);
                            onProgress(pct, string.Format("Preparing local runtime ({0}/{1})...", i + 1, total));
                        }
                    }

                    File.WriteAllText(
                        System.IO.Path.Combine(dataDir, ".staged_pkg"),
                        GetPkgMarkerName(pkgRoot),
                        new UTF8Encoding(false));
                }
                finally
                {
                    if (locked)
                    {
                        try { mtx.ReleaseMutex(); } catch { }
                    }
                }
            }
        }
    }

    internal static class UnpackagedLauncher
    {
        private const uint EXTENDED_STARTUPINFO_PRESENT = 0x00080000;
        private const uint CREATE_NO_WINDOW = 0x08000000;
        private const int PROC_THREAD_ATTRIBUTE_DESKTOP_APP_POLICY = 0x00020012;
        private const uint DESKTOP_APP_BREAKAWAY_FLAGS = 0x01 | 0x04; // ENABLE_PROCESS_TREE | OVERRIDE
        private const uint STARTF_USESHOWWINDOW = 0x00000001;
        private const short SW_HIDE = 0;
        private const short SW_SHOWNORMAL = 1;

        [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
        private struct STARTUPINFO
        {
            public int cb;
            public string lpReserved;
            public string lpDesktop;
            public string lpTitle;
            public int dwX, dwY, dwXSize, dwYSize, dwXCountChars, dwYCountChars, dwFillAttribute;
            public uint dwFlags;
            public short wShowWindow;
            public short cbReserved2;
            public IntPtr lpReserved2, hStdInput, hStdOutput, hStdError;
        }

        [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
        private struct STARTUPINFOEX
        {
            public STARTUPINFO StartupInfo;
            public IntPtr lpAttributeList;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct PROCESS_INFORMATION
        {
            public IntPtr hProcess, hThread;
            public int dwProcessId, dwThreadId;
        }

        [DllImport("kernel32.dll", SetLastError = true)]
        private static extern bool InitializeProcThreadAttributeList(IntPtr lpAttributeList, int dwAttributeCount, int dwFlags, ref IntPtr lpSize);

        [DllImport("kernel32.dll", SetLastError = true)]
        private static extern bool UpdateProcThreadAttribute(IntPtr lpAttributeList, uint dwFlags, IntPtr Attribute, IntPtr lpValue, IntPtr cbSize, IntPtr lpPreviousValue, IntPtr lpReturnSize);

        [DllImport("kernel32.dll", SetLastError = true)]
        private static extern void DeleteProcThreadAttributeList(IntPtr lpAttributeList);

        [DllImport("kernel32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
        private static extern bool CreateProcessW(
            string lpApplicationName,
            StringBuilder lpCommandLine,
            IntPtr lpProcessAttributes,
            IntPtr lpThreadAttributes,
            bool bInheritHandles,
            uint dwCreationFlags,
            IntPtr lpEnvironment,
            string lpCurrentDirectory,
            ref STARTUPINFOEX lpStartupInfo,
            out PROCESS_INFORMATION lpProcessInformation);

        [DllImport("kernel32.dll", SetLastError = true)]
        private static extern uint WaitForSingleObject(IntPtr hHandle, uint dwMilliseconds);

        [DllImport("kernel32.dll", SetLastError = true)]
        private static extern bool GetExitCodeProcess(IntPtr hProcess, out uint lpExitCode);

        [DllImport("kernel32.dll", SetLastError = true)]
        private static extern bool CloseHandle(IntPtr hObject);

        public static string Quote(string s)
        {
            if (s == null) return "\"\"";
            var sb = new StringBuilder();
            sb.Append('"');
            int bs = 0;
            for (int i = 0; i < s.Length; i++)
            {
                char ch = s[i];
                if (ch == '\\') bs++;
                else if (ch == '"') { sb.Append('\\', bs * 2 + 1); sb.Append('"'); bs = 0; }
                else { sb.Append('\\', bs); sb.Append(ch); bs = 0; }
            }
            sb.Append('\\', bs * 2);
            sb.Append('"');
            return sb.ToString();
        }

        /// <summary>
        /// Launch an executable outside the MSIX AppX container (Desktop App Breakaway) so
        /// HKCU registry writes (Classic menu / Startup) go to the REAL Windows registry and
        /// child python processes never hit 0xc0000022.
        /// </summary>
        public static int Run(string exePath, string args, string workDir, bool hidden, bool wait, int timeoutMs)
        {
            string cmdStr = Quote(exePath) + (string.IsNullOrEmpty(args) ? "" : (" " + args));
            IntPtr attrList = IntPtr.Zero;
            IntPtr policyPtr = IntPtr.Zero;
            bool attrInited = false;
            try
            {
                IntPtr size = IntPtr.Zero;
                InitializeProcThreadAttributeList(IntPtr.Zero, 1, 0, ref size);
                if (size != IntPtr.Zero)
                {
                    attrList = Marshal.AllocHGlobal(size);
                    if (InitializeProcThreadAttributeList(attrList, 1, 0, ref size))
                    {
                        attrInited = true;
                        policyPtr = Marshal.AllocHGlobal(sizeof(uint));
                        Marshal.WriteInt32(policyPtr, unchecked((int)DESKTOP_APP_BREAKAWAY_FLAGS));
                        UpdateProcThreadAttribute(
                            attrList, 0, (IntPtr)PROC_THREAD_ATTRIBUTE_DESKTOP_APP_POLICY,
                            policyPtr, (IntPtr)sizeof(uint), IntPtr.Zero, IntPtr.Zero);
                    }
                }

                var siEx = new STARTUPINFOEX();
                siEx.StartupInfo.cb = Marshal.SizeOf(typeof(STARTUPINFOEX));
                siEx.StartupInfo.dwFlags = STARTF_USESHOWWINDOW;
                siEx.StartupInfo.wShowWindow = hidden ? SW_HIDE : SW_SHOWNORMAL;
                siEx.lpAttributeList = attrInited ? attrList : IntPtr.Zero;

                uint flags = (attrInited ? EXTENDED_STARTUPINFO_PRESENT : 0u) | (hidden ? CREATE_NO_WINDOW : 0u);
                PROCESS_INFORMATION pi;
                var cmdBuf = new StringBuilder(cmdStr);
                if (CreateProcessW(null, cmdBuf, IntPtr.Zero, IntPtr.Zero, false, flags, IntPtr.Zero, workDir, ref siEx, out pi))
                {
                    try
                    {
                        if (wait)
                        {
                            WaitForSingleObject(pi.hProcess, (uint)Math.Max(1000, timeoutMs));
                            uint code = 0;
                            GetExitCodeProcess(pi.hProcess, out code);
                            return unchecked((int)code);
                        }
                        return 0;
                    }
                    finally
                    {
                        CloseHandle(pi.hThread);
                        CloseHandle(pi.hProcess);
                    }
                }
            }
            catch { }
            finally
            {
                if (attrInited && attrList != IntPtr.Zero) DeleteProcThreadAttributeList(attrList);
                if (attrList != IntPtr.Zero) Marshal.FreeHGlobal(attrList);
                if (policyPtr != IntPtr.Zero) Marshal.FreeHGlobal(policyPtr);
            }

            // Fallback: standard Process.Start
            try
            {
                var psi = new ProcessStartInfo(exePath, args)
                {
                    WorkingDirectory = workDir,
                    UseShellExecute = false,
                    CreateNoWindow = hidden
                };
                using (var p = Process.Start(psi))
                {
                    if (wait && p != null)
                    {
                        p.WaitForExit(timeoutMs);
                        return p.HasExited ? p.ExitCode : -1;
                    }
                    return 0;
                }
            }
            catch { return -1; }
        }
    }

    internal static class StoreStartupTask
    {
        public const string TaskId = "FolderColorWatcherStartup";
        private const int APPMODEL_ERROR_NO_PACKAGE = 15700;

        [DllImport("kernel32.dll", CharSet = CharSet.Unicode)]
        private static extern int GetCurrentPackageFullName(ref int packageFullNameLength, StringBuilder packageFullName);

        public static bool HasPackageIdentity()
        {
            try
            {
                int len = 0;
                int rc = GetCurrentPackageFullName(ref len, null);
                return rc != APPMODEL_ERROR_NO_PACKAGE;
            }
            catch { return false; }
        }

        public static bool HasLegacyRunKey()
        {
            try
            {
                using (var k = Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\Windows\CurrentVersion\Run"))
                    return k != null && k.GetValue("FluentFolderIconsWatcher") != null;
            }
            catch { return false; }
        }

        public static string GetPackageFamilyNameFromMarker(string dataDir)
        {
            try
            {
                string marker = System.IO.Path.Combine(dataDir, ".staged_pkg");
                if (!File.Exists(marker)) return null;
                string fullName = File.ReadAllText(marker, Encoding.UTF8).Trim();
                // FullName format: AtomicLab.FolderColor_1.0.7.0_x64__hs7c4qdfra7z2
                int firstUnderscore = fullName.IndexOf('_');
                int pubSep = fullName.LastIndexOf("__", StringComparison.Ordinal);
                if (firstUnderscore > 0 && pubSep > firstUnderscore)
                {
                    string name = fullName.Substring(0, firstUnderscore);
                    string pubId = fullName.Substring(pubSep + 2);
                    if (!string.IsNullOrEmpty(name) && !string.IsNullOrEmpty(pubId))
                        return name + "_" + pubId;
                }
            }
            catch { }
            return null;
        }

        public static bool TryLaunchPackagedControlCenter(string dataDir)
        {
            try
            {
                string pfn = GetPackageFamilyNameFromMarker(dataDir);
                if (string.IsNullOrEmpty(pfn)) return false;
                string uri = @"shell:AppsFolder\" + pfn + "!FolderColorApp";
                Process.Start(new ProcessStartInfo("explorer.exe", uri) { UseShellExecute = true });
                return true;
            }
            catch { return false; }
        }

        [MethodImpl(MethodImplOptions.NoInlining)]
        public static string GetState()
        {
            try
            {
                var task = Windows.ApplicationModel.StartupTask.GetAsync(TaskId).AsTask().GetAwaiter().GetResult();
                return task != null ? task.State.ToString() : "Unavailable";
            }
            catch { return "Unavailable"; }
        }

        [MethodImpl(MethodImplOptions.NoInlining)]
        public static bool IsEnabled()
        {
            string st = GetState();
            return string.Equals(st, "Enabled", StringComparison.OrdinalIgnoreCase)
                || string.Equals(st, "EnabledByPolicy", StringComparison.OrdinalIgnoreCase);
        }

        [MethodImpl(MethodImplOptions.NoInlining)]
        public static string SetEnabled(bool enable)
        {
            try
            {
                var task = Windows.ApplicationModel.StartupTask.GetAsync(TaskId).AsTask().GetAwaiter().GetResult();
                if (task == null) return "Unavailable";
                if (enable)
                {
                    var state = task.RequestEnableAsync().AsTask().GetAwaiter().GetResult();
                    return state.ToString();
                }
                else
                {
                    task.Disable();
                    return "Disabled";
                }
            }
            catch { return "Unavailable"; }
        }
    }

    public class ControlCenterWindow : Window
    {
        private readonly string _pkgRoot;
        private readonly string _dataDir;
        private readonly bool _isStore;
        private readonly bool _dark;

        private readonly SolidColorBrush _bgTint;
        private readonly SolidColorBrush _cardBg;
        private readonly SolidColorBrush _borderBrush;
        private readonly SolidColorBrush _textPrimary;
        private readonly SolidColorBrush _textSecondary;
        private readonly SolidColorBrush _accentBrush;

        private CheckBox _cbClassic;
        private CheckBox _cbStartup;
        private TextBlock _modernBadge;
        private TextBlock _watcherStatusLbl;
        private Button _watcherToggleBtn;
        private Button _restartExpBtn;
        private Button _colorFolderBtn;
        private Button _refreshAllBtn;
        private Button _resetAllBtn;
        private Button _applyBtn;
        private ProgressBar _stageBar;
        private TextBlock _statusText;
        private bool _ready = false;
        private bool _busy = false;

        public ControlCenterWindow()
        {
            _pkgRoot = StoreRuntimeStager.FindPackageRoot();
            _isStore = StoreRuntimeStager.IsWindowsAppsPath(_pkgRoot);
            _dataDir = StoreRuntimeStager.GetDataDir(_pkgRoot);
            _dark = NativeWin11.IsWindowsDarkMode();

            _bgTint = new SolidColorBrush(_dark ? Color.FromArgb(0xC2, 0x18, 0x18, 0x1A) : Color.FromArgb(0xD8, 0xF5, 0xF5, 0xF8));
            _cardBg = new SolidColorBrush(_dark ? Color.FromArgb(0x7C, 0x2A, 0x2A, 0x2E) : Color.FromArgb(0xE2, 0xFF, 0xFF, 0xFF));
            _borderBrush = new SolidColorBrush(_dark ? Color.FromArgb(0x2C, 0xFF, 0xFF, 0xFF) : Color.FromArgb(0x22, 0x00, 0x00, 0x00));
            _textPrimary = new SolidColorBrush(_dark ? Color.FromRgb(0xF5, 0xF5, 0xF7) : Color.FromRgb(0x18, 0x18, 0x1B));
            _textSecondary = new SolidColorBrush(_dark ? Color.FromRgb(0xB0, 0xB0, 0xB8) : Color.FromRgb(0x55, 0x55, 0x62));
            _accentBrush = new SolidColorBrush(Color.FromRgb(0xA5, 0x69, 0xD7));

            Title = "Folder Color";
            Width = 510;
            SizeToContent = SizeToContent.Height;
            ResizeMode = ResizeMode.NoResize;
            WindowStyle = WindowStyle.SingleBorderWindow;
            WindowStartupLocation = WindowStartupLocation.CenterScreen;
            ShowInTaskbar = true;
            Background = Brushes.Transparent;
            FontFamily = new FontFamily("Segoe UI Variable Text, Segoe UI");
            UseLayoutRounding = true;
            TextOptions.SetTextFormattingMode(this, TextFormattingMode.Display);

            WindowChrome.SetWindowChrome(this, new WindowChrome
            {
                CaptionHeight = 0,
                GlassFrameThickness = new Thickness(-1),
                CornerRadius = new CornerRadius(10),
                ResizeBorderThickness = new Thickness(0),
                UseAeroCaptionButtons = false
            });

            BuildUi();
            SourceInitialized += (s, e) => NativeWin11.ApplyWin11FlyoutAcrylic(this, _dark);
            Loaded += (s, e) => BeginBootstrap();
        }

        private string ExecRoot { get { return _isStore ? _dataDir : _pkgRoot; } }
        private string PythonExe { get { return System.IO.Path.Combine(ExecRoot, "runtime", "python.exe"); } }
        private string PythonwExe { get { return System.IO.Path.Combine(ExecRoot, "runtime", "pythonw.exe"); } }
        private string ContextPy { get { return System.IO.Path.Combine(ExecRoot, "engine", "context_menu.py"); } }
        private string CliPy { get { return System.IO.Path.Combine(ExecRoot, "engine", "cli.py"); } }
        private string WatcherPy { get { return System.IO.Path.Combine(ExecRoot, "engine", "watcher.py"); } }
        private string StagedFlyoutExe { get { return System.IO.Path.Combine(ExecRoot, "shell_ext", "FluentColorFlyout.exe"); } }

        private static bool IsClassicMenuInstalled()
        {
            try
            {
                using (var k = Registry.CurrentUser.OpenSubKey(@"Software\Classes\Directory\shell\FluentFolderColor"))
                    return k != null;
            }
            catch { return false; }
        }

        private bool IsStartupEnabled()
        {
            if (_isStore && StoreStartupTask.HasPackageIdentity())
            {
                return StoreStartupTask.IsEnabled();
            }
            return StoreStartupTask.HasLegacyRunKey();
        }

        private static bool IsWatcherRunning()
        {
            try
            {
                Mutex m;
                if (Mutex.TryOpenExisting(@"Local\FluentFolderIconsWatcher_v1", out m))
                {
                    m.Dispose();
                    return true;
                }
            }
            catch { }
            return false;
        }

        private Canvas BuildFluentFolderBadge()
        {
            var c = new Canvas { Width = 42, Height = 34 };
            double sx = 42.0 / 100.0, sy = 34.0 / 79.0;
            c.Children.Add(new System.Windows.Shapes.Path
            {
                Data = Geometry.Parse("M 6,0 L 34,0 C 39,0 41,10 47,10 L 94,10 C 97.5,10 100,12.5 100,16 L 100,73 C 100,76.5 97.5,79 94,79 L 6,79 C 2.5,79 0,76.5 0,73 L 0,6 C 0,2.5 2.5,0 6,0 Z"),
                Fill = new SolidColorBrush(Color.FromRgb(0x86, 0x58, 0xC4)),
                RenderTransform = new ScaleTransform(sx, sy)
            });
            c.Children.Add(new System.Windows.Shapes.Path
            {
                Data = Geometry.Parse("M 6,18 L 36,18 C 41,18 43,12 48,12 L 94,12 C 97.5,12 100,14.5 100,18 L 100,73 C 100,76.5 97.5,79 94,79 L 6,79 C 2.5,79 0,76.5 0,73 L 0,24 C 0,20.5 2.5,18 6,18 Z"),
                Fill = new LinearGradientBrush(Color.FromRgb(0xBD, 0x7A, 0xE4), Color.FromRgb(0x8C, 0x54, 0xCC), 90),
                RenderTransform = new ScaleTransform(sx, sy)
            });
            return c;
        }

        private Border MakeCard()
        {
            return new Border
            {
                Background = _cardBg,
                BorderBrush = _borderBrush,
                BorderThickness = new Thickness(1),
                CornerRadius = new CornerRadius(8),
                Padding = new Thickness(14, 11, 14, 11),
                Margin = new Thickness(0, 0, 0, 10)
            };
        }

        private Button MakeBtn(string text, bool primary, Action onClick)
        {
            var btn = new Button
            {
                Content = text,
                Background = primary ? _accentBrush : _cardBg,
                Foreground = primary ? Brushes.White : _textPrimary,
                BorderBrush = _borderBrush,
                BorderThickness = new Thickness(primary ? 0 : 1),
                FontSize = 12.2,
                FontWeight = FontWeights.SemiBold,
                Cursor = Cursors.Hand,
                Padding = new Thickness(12, 0, 12, 0),
                Height = 32
            };
            var tpl = new ControlTemplate(typeof(Button));
            var b = new FrameworkElementFactory(typeof(Border));
            b.SetValue(Border.CornerRadiusProperty, new CornerRadius(6));
            b.SetBinding(Border.BackgroundProperty, new System.Windows.Data.Binding("Background") { RelativeSource = System.Windows.Data.RelativeSource.TemplatedParent });
            b.SetBinding(Border.BorderBrushProperty, new System.Windows.Data.Binding("BorderBrush") { RelativeSource = System.Windows.Data.RelativeSource.TemplatedParent });
            b.SetBinding(Border.BorderThicknessProperty, new System.Windows.Data.Binding("BorderThickness") { RelativeSource = System.Windows.Data.RelativeSource.TemplatedParent });
            b.SetBinding(Border.PaddingProperty, new System.Windows.Data.Binding("Padding") { RelativeSource = System.Windows.Data.RelativeSource.TemplatedParent });
            var cp = new FrameworkElementFactory(typeof(ContentPresenter));
            cp.SetValue(ContentPresenter.HorizontalAlignmentProperty, HorizontalAlignment.Center);
            cp.SetValue(ContentPresenter.VerticalAlignmentProperty, VerticalAlignment.Center);
            b.AppendChild(cp);
            tpl.VisualTree = b;
            btn.Template = tpl;
            btn.Click += (s, e) => onClick();
            return btn;
        }

        private void BuildUi()
        {
            var root = new Border { Background = _bgTint, Padding = new Thickness(22, 18, 22, 18) };
            var stack = new StackPanel();

            // Header (draggable)
            var hdr = new DockPanel { Margin = new Thickness(0, 0, 0, 14), Background = Brushes.Transparent };
            hdr.MouseLeftButtonDown += (s, e) => { if (e.ButtonState == MouseButtonState.Pressed) DragMove(); };

            var xBtn = MakeBtn("\u2715", false, () => Close());
            xBtn.Width = 28; xBtn.Height = 28; xBtn.Padding = new Thickness(0); xBtn.FontSize = 11;
            DockPanel.SetDock(xBtn, Dock.Right);
            hdr.Children.Add(xBtn);

            var badge = BuildFluentFolderBadge();
            badge.Margin = new Thickness(0, 0, 12, 0);
            DockPanel.SetDock(badge, Dock.Left);
            hdr.Children.Add(badge);

            var titleStack = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
            titleStack.Children.Add(new TextBlock
            {
                Text = "Folder Color",
                Foreground = _textPrimary,
                FontSize = 18,
                FontWeight = FontWeights.SemiBold
            });
            titleStack.Children.Add(new TextBlock
            {
                Text = _isStore
                    ? "Version 1.0.7  \u2022  Microsoft Store Edition"
                    : "Version 1.0.7  \u2022  Settings & Quick Actions",
                Foreground = _textSecondary,
                FontSize = 11.5,
                Margin = new Thickness(0, 2, 0, 0)
            });
            hdr.Children.Add(titleStack);
            stack.Children.Add(hdr);

            // Card 1: Right-Click Menus & Background Integration
            var menuCard = MakeCard();
            var menuStack = new StackPanel();
            menuStack.Children.Add(new TextBlock
            {
                Text = "Right-Click Menus & Integration",
                Foreground = _textPrimary,
                FontSize = 12.5,
                FontWeight = FontWeights.SemiBold,
                Margin = new Thickness(0, 0, 0, 10)
            });

            // Modern Win11 Menu Row
            var modRow = new DockPanel { Margin = new Thickness(0, 0, 0, 10) };
            _restartExpBtn = MakeBtn("Restart Explorer", false, RestartExplorer);
            _restartExpBtn.Height = 28;
            _restartExpBtn.FontSize = 11.4;
            DockPanel.SetDock(_restartExpBtn, Dock.Right);
            modRow.Children.Add(_restartExpBtn);

            var modText = new StackPanel { VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 8, 0) };
            modText.Children.Add(new TextBlock
            {
                Text = "Windows 11 Modern Right-Click Menu",
                Foreground = _textPrimary,
                FontSize = 12
            });
            _modernBadge = new TextBlock
            {
                Text = _isStore
                    ? "\u2713 Registered automatically by Microsoft Store (click Restart Explorer if not visible yet)"
                    : "\u2713 Installed (appears directly on right-click in Windows 11)",
                Foreground = new SolidColorBrush(Color.FromRgb(0x4C, 0xB8, 0x6A)),
                FontSize = 11,
                TextWrapping = TextWrapping.Wrap,
                Margin = new Thickness(0, 2, 0, 0)
            };
            modText.Children.Add(_modernBadge);
            modRow.Children.Add(modText);
            menuStack.Children.Add(modRow);

            // Classic Menu Checkbox
            _cbClassic = new CheckBox
            {
                Content = new TextBlock
                {
                    Text = "Classic Right-Click Menu (Windows 10 & Shift + Right-Click)",
                    Foreground = _textPrimary,
                    FontSize = 12,
                    TextWrapping = TextWrapping.Wrap
                },
                IsChecked = IsClassicMenuInstalled(),
                Margin = new Thickness(0, 0, 0, 8),
                VerticalContentAlignment = VerticalAlignment.Center
            };
            menuStack.Children.Add(_cbClassic);

            // Auto-start Checkbox
            _cbStartup = new CheckBox
            {
                Content = new TextBlock
                {
                    Text = "Start Dynamic Thumbnail Watcher at Windows login (optional \u2014 auto-starts on demand)",
                    Foreground = _textPrimary,
                    FontSize = 12,
                    TextWrapping = TextWrapping.Wrap
                },
                IsChecked = IsStartupEnabled(),
                Margin = new Thickness(0, 0, 0, 10),
                VerticalContentAlignment = VerticalAlignment.Center
            };
            menuStack.Children.Add(_cbStartup);

            // Dynamic Watcher Row
            var watchRow = new DockPanel();
            _watcherToggleBtn = MakeBtn("Start Watcher", false, ToggleWatcher);
            _watcherToggleBtn.Height = 28;
            _watcherToggleBtn.MinWidth = 104;
            _watcherToggleBtn.FontSize = 11.4;
            DockPanel.SetDock(_watcherToggleBtn, Dock.Right);
            watchRow.Children.Add(_watcherToggleBtn);

            _watcherStatusLbl = new TextBlock
            {
                Foreground = _textSecondary,
                FontSize = 11.5,
                VerticalAlignment = VerticalAlignment.Center,
                TextWrapping = TextWrapping.Wrap
            };
            watchRow.Children.Add(_watcherStatusLbl);
            menuStack.Children.Add(watchRow);

            menuCard.Child = menuStack;
            stack.Children.Add(menuCard);

            // Card 2: Quick Folder Actions
            var actCard = MakeCard();
            var actStack = new StackPanel();
            actStack.Children.Add(new TextBlock
            {
                Text = "Quick Folder Actions",
                Foreground = _textPrimary,
                FontSize = 12.5,
                FontWeight = FontWeights.SemiBold,
                Margin = new Thickness(0, 0, 0, 10)
            });

            var actGrid = new Grid();
            actGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            actGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(8) });
            actGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });

            _colorFolderBtn = MakeBtn("Color a Folder...", true, PickAndColorFolder);
            _colorFolderBtn.Height = 34;
            Grid.SetColumn(_colorFolderBtn, 0);
            actGrid.Children.Add(_colorFolderBtn);

            _refreshAllBtn = MakeBtn("Refresh All Thumbnails", false, RefreshAllThumbnails);
            _refreshAllBtn.Height = 34;
            Grid.SetColumn(_refreshAllBtn, 2);
            actGrid.Children.Add(_refreshAllBtn);
            actStack.Children.Add(actGrid);

            _resetAllBtn = MakeBtn("Reset All Colored Folders to Default", false, ResetAllFolders);
            _resetAllBtn.Height = 32;
            _resetAllBtn.Margin = new Thickness(0, 8, 0, 0);
            actStack.Children.Add(_resetAllBtn);

            actCard.Child = actStack;
            stack.Children.Add(actCard);

            // Progress & Status
            _statusText = new TextBlock
            {
                Text = _isStore ? "Preparing local Folder Color runtime..." : "Ready.",
                Foreground = _textSecondary,
                FontSize = 11.5,
                TextWrapping = TextWrapping.Wrap,
                Margin = new Thickness(2, 2, 2, 6)
            };
            stack.Children.Add(_statusText);

            _stageBar = new ProgressBar
            {
                Height = 5,
                Minimum = 0,
                Maximum = 100,
                Value = 0,
                Foreground = _accentBrush,
                Background = _borderBrush,
                BorderThickness = new Thickness(0),
                Margin = new Thickness(0, 0, 0, 12),
                Visibility = Visibility.Collapsed
            };
            stack.Children.Add(_stageBar);

            // Bottom Action Bar
            var footer = new DockPanel();
            _applyBtn = MakeBtn("Save & Apply", true, SaveSettings);
            _applyBtn.Height = 34;
            _applyBtn.MinWidth = 124;
            DockPanel.SetDock(_applyBtn, Dock.Right);
            footer.Children.Add(_applyBtn);

            var closeBtn = MakeBtn("Close", false, () => Close());
            closeBtn.Height = 34;
            closeBtn.MinWidth = 82;
            closeBtn.Margin = new Thickness(0, 0, 8, 0);
            DockPanel.SetDock(closeBtn, Dock.Right);
            footer.Children.Add(closeBtn);

            stack.Children.Add(footer);
            root.Child = stack;
            Content = root;

            RefreshWatcherUi();
            SetControlsEnabled(false);
        }

        private void SetControlsEnabled(bool enabled)
        {
            _cbClassic.IsEnabled = enabled;
            _cbStartup.IsEnabled = enabled;
            _watcherToggleBtn.IsEnabled = enabled;
            _colorFolderBtn.IsEnabled = enabled;
            _refreshAllBtn.IsEnabled = enabled;
            _resetAllBtn.IsEnabled = enabled;
            _applyBtn.IsEnabled = enabled;
        }

        private void RefreshWatcherUi()
        {
            bool running = IsWatcherRunning();
            _watcherStatusLbl.Text = running
                ? "Dynamic Thumbnail Watcher: Running (auto-stops after 15m idle)"
                : "Dynamic Thumbnail Watcher: Stopped (auto-starts when folders are colored)";
            _watcherToggleBtn.Content = running ? "Stop Watcher" : "Start Watcher";
        }

        private void SetStatus(string msg, bool isOk)
        {
            _statusText.Foreground = isOk
                ? new SolidColorBrush(Color.FromRgb(0x4C, 0xB8, 0x6A))
                : _textSecondary;
            _statusText.Text = msg;
        }

        private void BeginBootstrap()
        {
            bool needsStage = !StoreRuntimeStager.IsAlreadyStaged(_pkgRoot, _dataDir);
            if (needsStage)
            {
                _stageBar.Visibility = Visibility.Visible;
                _stageBar.Value = 5;
            }
            Task.Run(() =>
            {
                StoreRuntimeStager.EnsureStaged(_pkgRoot, _dataDir, (pct, msg) =>
                {
                    Dispatcher.BeginInvoke((Action)(() =>
                    {
                        _stageBar.Value = pct;
                        _statusText.Text = msg;
                    }));
                });

                // Migrate legacy HKCU\Run startup key (from v1.0.6) to native Microsoft Store StartupTask
                if (_isStore && StoreStartupTask.HasPackageIdentity() && StoreStartupTask.HasLegacyRunKey())
                {
                    StoreStartupTask.SetEnabled(true);
                    string py = File.Exists(PythonExe) ? PythonExe : "python.exe";
                    if (File.Exists(ContextPy))
                        UnpackagedLauncher.Run(py, UnpackagedLauncher.Quote(ContextPy) + " startup-off", ExecRoot, true, true, 10000);
                }

                Dispatcher.BeginInvoke((Action)(() =>
                {
                    _ready = true;
                    _stageBar.Visibility = Visibility.Collapsed;
                    SetControlsEnabled(true);
                    _cbStartup.IsChecked = IsStartupEnabled();
                    RefreshWatcherUi();
                    SetStatus("\u2713 Ready! Right-click any folder in File Explorer to use Folder Color.", true);
                }));
            });
        }

        private void SaveSettings()
        {
            if (!_ready || _busy) return;
            _busy = true;
            SetControlsEnabled(false);
            bool wantClassic = (_cbClassic.IsChecked == true);
            bool wantStartup = (_cbStartup.IsChecked == true);
            SetStatus("Applying settings...", false);

            Task.Run(() =>
            {
                string py = File.Exists(PythonExe) ? PythonExe : "python.exe";
                UnpackagedLauncher.Run(py, UnpackagedLauncher.Quote(ContextPy) + (wantClassic ? " install" : " uninstall"), ExecRoot, true, true, 20000);

                string startupMsg = null;
                if (_isStore && StoreStartupTask.HasPackageIdentity())
                {
                    string st = StoreStartupTask.SetEnabled(wantStartup);
                    // Always keep legacy HKCU\Run clean on Store edition
                    if (StoreStartupTask.HasLegacyRunKey())
                        UnpackagedLauncher.Run(py, UnpackagedLauncher.Quote(ContextPy) + " startup-off", ExecRoot, true, true, 10000);
                    if (wantStartup && string.Equals(st, "DisabledByUser", StringComparison.OrdinalIgnoreCase))
                        startupMsg = "Startup was disabled in Windows Settings. Re-enable Folder Color in Settings \u2192 Apps \u2192 Startup.";
                    else if (wantStartup && string.Equals(st, "DisabledByPolicy", StringComparison.OrdinalIgnoreCase))
                        startupMsg = "Startup is restricted by system policy.";
                    else if (wantStartup && !IsWatcherRunning() && File.Exists(WatcherPy))
                    {
                        string pyw = File.Exists(PythonwExe) ? PythonwExe : "pythonw.exe";
                        UnpackagedLauncher.Run(pyw, UnpackagedLauncher.Quote(WatcherPy), ExecRoot, true, false, 5000);
                    }
                }
                else
                {
                    UnpackagedLauncher.Run(py, UnpackagedLauncher.Quote(ContextPy) + (wantStartup ? " startup-on" : " startup-off"), ExecRoot, true, true, 15000);
                }

                Dispatcher.BeginInvoke((Action)(() =>
                {
                    _busy = false;
                    SetControlsEnabled(true);
                    _cbClassic.IsChecked = IsClassicMenuInstalled();
                    _cbStartup.IsChecked = IsStartupEnabled();
                    RefreshWatcherUi();
                    if (!string.IsNullOrEmpty(startupMsg))
                        SetStatus(startupMsg, false);
                    else
                        SetStatus("\u2713 Settings saved! Right-click any folder to use Folder Color.", true);
                }));
            });
        }

        private void ToggleWatcher()
        {
            if (!_ready || _busy) return;
            _busy = true;
            SetControlsEnabled(false);
            bool wasRunning = IsWatcherRunning();
            SetStatus(wasRunning ? "Stopping watcher..." : "Starting watcher...", false);

            Task.Run(() =>
            {
                if (wasRunning)
                {
                    string py = File.Exists(PythonExe) ? PythonExe : "python.exe";
                    UnpackagedLauncher.Run(py, UnpackagedLauncher.Quote(WatcherPy) + " --stop", ExecRoot, true, true, 10000);
                }
                else
                {
                    string pyw = File.Exists(PythonwExe) ? PythonwExe : "pythonw.exe";
                    UnpackagedLauncher.Run(pyw, UnpackagedLauncher.Quote(WatcherPy), ExecRoot, true, false, 5000);
                    Thread.Sleep(700);
                }
                Dispatcher.BeginInvoke((Action)(() =>
                {
                    _busy = false;
                    SetControlsEnabled(true);
                    RefreshWatcherUi();
                    SetStatus(IsWatcherRunning() ? "\u2713 Dynamic Thumbnail Watcher is running." : "\u2713 Dynamic Thumbnail Watcher stopped.", true);
                }));
            });
        }

        private void RestartExplorer()
        {
            if (_busy) return;
            _busy = true;
            _restartExpBtn.IsEnabled = false;
            SetStatus("Restarting File Explorer to refresh right-click menu...", false);
            Task.Run(() =>
            {
                try
                {
                    foreach (var p in Process.GetProcessesByName("explorer"))
                    {
                        try { p.Kill(); p.WaitForExit(3000); } catch { }
                    }
                    Thread.Sleep(500);
                    if (Process.GetProcessesByName("explorer").Length == 0)
                        Process.Start("explorer.exe");
                }
                catch { }
                Dispatcher.BeginInvoke((Action)(() =>
                {
                    _busy = false;
                    _restartExpBtn.IsEnabled = true;
                    SetStatus("\u2713 File Explorer restarted! Right-click any folder to see 'Folder Color'.", true);
                }));
            });
        }

        private void PickAndColorFolder()
        {
            if (!_ready || _busy) return;
            using (var dlg = new System.Windows.Forms.FolderBrowserDialog())
            {
                dlg.Description = "Choose a folder to customize with Folder Color";
                if (dlg.ShowDialog() == System.Windows.Forms.DialogResult.OK && Directory.Exists(dlg.SelectedPath))
                {
                    string flyout = File.Exists(StagedFlyoutExe)
                        ? StagedFlyoutExe
                        : System.IO.Path.Combine(_pkgRoot, "shell_ext", "FluentColorFlyout.exe");
                    UnpackagedLauncher.Run(flyout, UnpackagedLauncher.Quote(dlg.SelectedPath), ExecRoot, false, false, 5000);
                }
            }
        }

        private void RefreshAllThumbnails()
        {
            if (!_ready || _busy) return;
            _busy = true;
            SetControlsEnabled(false);
            SetStatus("Refreshing all dynamic folder thumbnails...", false);
            Task.Run(() =>
            {
                string py = File.Exists(PythonExe) ? PythonExe : "python.exe";
                UnpackagedLauncher.Run(py, UnpackagedLauncher.Quote(CliPy) + " refresh-all", ExecRoot, true, true, 30000);
                Dispatcher.BeginInvoke((Action)(() =>
                {
                    _busy = false;
                    SetControlsEnabled(true);
                    SetStatus("\u2713 All tracked folder thumbnails refreshed.", true);
                }));
            });
        }

        private void ResetAllFolders()
        {
            if (!_ready || _busy) return;
            var ans = MessageBox.Show(
                "Reset every tracked colored folder back to the default Windows yellow icon?",
                "Reset All Folder Colors",
                MessageBoxButton.YesNo,
                MessageBoxImage.Question);
            if (ans != MessageBoxResult.Yes) return;

            _busy = true;
            SetControlsEnabled(false);
            SetStatus("Resetting all tracked folders to default...", false);
            Task.Run(() =>
            {
                string py = File.Exists(PythonExe) ? PythonExe : "python.exe";
                string eng = System.IO.Path.Combine(ExecRoot, "engine").Replace("'", "\\'");
                string code = "import sys; sys.path.insert(0, r'" + eng + "'); from state import list_folder_entries; from compositor import clear_folder_color; [clear_folder_color(e['path']) for e in list_folder_entries()]";
                UnpackagedLauncher.Run(py, "-c " + UnpackagedLauncher.Quote(code), ExecRoot, true, true, 30000);
                Dispatcher.BeginInvoke((Action)(() =>
                {
                    _busy = false;
                    SetControlsEnabled(true);
                    SetStatus("\u2713 All tracked folders restored to default Windows yellow icons.", true);
                }));
            });
        }
    }
}
