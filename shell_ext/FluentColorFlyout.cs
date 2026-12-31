// Folder Color v2.0.0.0 — Native Windows 11 WinUI 3 Custom Color Flyout & Control Center (WPF, .NET 4.x)
// Lives inside shell_ext\ as part of the Folder Color extension.
// Features:
//  - V2 "Studio Split" WinUI 3 landscape inspector with huge 132x105 live vector Fluent folder hero
//  - Always-active 50% Windows 11 Acrylic frosted glass (never grays out when unfocused) + rounded corners
//  - Silky-smooth 1:1 SetWindowPos drag from header or any empty area (zero Win11 Acrylic drag lag)
//  - Zero-jump Solid | Glass segmented switch with permanently visible 9-level Clear -> Frosted slider
//    (cleanly grayed out & disabled in Solid mode, active in accent color in Glass mode)
//  - 2D Saturation/Brightness picker, Rainbow Hue bar, Hex/RGB input, 4 persisted Recent Colors
//  - Live Dynamic Thumbnail preview chip synced with Options menu + warm stdio Python worker (~100ms apply)
//  - Full Control Center for Microsoft Store & Standalone editions

using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Effects;
using System.Windows.Shapes;
using System.Windows.Threading;
using Microsoft.Win32;

[assembly: AssemblyTitle("Folder Color")]
[assembly: AssemblyDescription("Folder Color Picker & Dynamic Thumbnails")]
[assembly: AssemblyProduct("Folder Color")]
[assembly: AssemblyCompany("Atomic Lab")]
[assembly: AssemblyVersion("2.0.0.0")]
[assembly: AssemblyFileVersion("2.0.0.0")]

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
        public const int DWMWA_USE_IMMERSIVE_DARK_MODE = 20;
        public const int DWMWA_WINDOW_CORNER_PREFERENCE = 33;
        public const int DWMWCP_ROUND = 2;

        private const int WCA_ACCENT_POLICY = 19;
        private const int ACCENT_ENABLE_ACRYLICBLURBEHIND = 4;

        private const uint SWP_NOSIZE = 0x0001;
        private const uint SWP_NOZORDER = 0x0004;
        private const uint SWP_NOACTIVATE = 0x0010;

        public const uint MONITOR_DEFAULTTONEAREST = 2;
        public const uint SYNCHRONIZE = 0x00100000;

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

        [StructLayout(LayoutKind.Sequential)]
        private struct AccentPolicy
        {
            public int AccentState;
            public int AccentFlags;
            public uint GradientColor;
            public int AnimationId;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct WindowCompositionAttributeData
        {
            public int Attribute;
            public IntPtr Data;
            public int SizeOfData;
        }

        [DllImport("dwmapi.dll")]
        public static extern int DwmSetWindowAttribute(IntPtr hwnd, int attr, ref int attrValue, int attrSize);

        [DllImport("user32.dll")]
        private static extern int SetWindowCompositionAttribute(IntPtr hwnd, ref WindowCompositionAttributeData data);

        [DllImport("user32.dll")]
        public static extern bool GetCursorPos(out POINT lpPoint);

        [DllImport("user32.dll")]
        public static extern bool GetWindowRect(IntPtr hWnd, out RECT lpRect);

        [DllImport("user32.dll", SetLastError = true)]
        private static extern bool SetWindowPos(IntPtr hWnd, IntPtr hWndInsertAfter, int X, int Y, int cx, int cy, uint uFlags);

        [DllImport("user32.dll")]
        public static extern IntPtr MonitorFromPoint(POINT pt, uint dwFlags);

        [DllImport("user32.dll", CharSet = CharSet.Unicode)]
        public static extern bool GetMonitorInfoW(IntPtr hMonitor, ref MONITORINFO lpmi);

        [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        public static extern IntPtr OpenMutex(uint dwDesiredAccess, bool bInheritHandle, string lpName);

        [DllImport("kernel32.dll", SetLastError = true)]
        public static extern bool CloseHandle(IntPtr hObject);

        private static bool IsInteractiveElement(DependencyObject d)
        {
            while (d != null)
            {
                if (d is ButtonBase || d is TextBoxBase) return true;
                var fe = d as FrameworkElement;
                if (fe != null && (fe.Cursor == Cursors.Hand || fe.Cursor == Cursors.Cross || fe.Cursor == Cursors.IBeam))
                    return true;
                d = (d is Visual) ? VisualTreeHelper.GetParent(d) : LogicalTreeHelper.GetParent(d);
            }
            return false;
        }

        // Silky-smooth 1:1 mouse-capture drag via SetWindowPos (bypasses Win11 SC_MOVE Acrylic lag).
        // Lets the user drag smoothly from the header OR any empty background/preview surface.
        public static void AttachSmoothDrag(Window window, Action onDragStart = null)
        {
            bool dragging = false;
            POINT startCursor = new POINT();
            int startWinX = 0, startWinY = 0;

            window.PreviewMouseLeftButtonDown += (s, e) =>
            {
                if (e.ButtonState != MouseButtonState.Pressed) return;
                if (IsInteractiveElement(e.OriginalSource as DependencyObject)) return;

                if (onDragStart != null) onDragStart();
                if (Keyboard.FocusedElement is TextBoxBase)
                    window.Focus();

                IntPtr hwnd = new WindowInteropHelper(window).Handle;
                if (hwnd == IntPtr.Zero) return;

                RECT rc;
                if (!GetWindowRect(hwnd, out rc) || !GetCursorPos(out startCursor)) return;

                startWinX = rc.Left;
                startWinY = rc.Top;
                dragging = true;
                Mouse.Capture(window, CaptureMode.Element);
                e.Handled = true;
            };

            window.PreviewMouseMove += (s, e) =>
            {
                if (!dragging) return;
                if (e.LeftButton != MouseButtonState.Pressed)
                {
                    dragging = false;
                    if (Mouse.Captured == window) Mouse.Capture(null);
                    return;
                }
                IntPtr hwnd = new WindowInteropHelper(window).Handle;
                POINT cur;
                if (hwnd != IntPtr.Zero && GetCursorPos(out cur))
                {
                    int nx = startWinX + (cur.X - startCursor.X);
                    int ny = startWinY + (cur.Y - startCursor.Y);
                    SetWindowPos(hwnd, IntPtr.Zero, nx, ny, 0, 0, SWP_NOSIZE | SWP_NOZORDER | SWP_NOACTIVATE);
                }
            };

            window.PreviewMouseLeftButtonUp += (s, e) =>
            {
                if (!dragging) return;
                IntPtr hwnd = new WindowInteropHelper(window).Handle;
                POINT cur;
                if (hwnd != IntPtr.Zero && GetCursorPos(out cur))
                {
                    int nx = startWinX + (cur.X - startCursor.X);
                    int ny = startWinY + (cur.Y - startCursor.Y);
                    SetWindowPos(hwnd, IntPtr.Zero, nx, ny, 0, 0, SWP_NOSIZE | SWP_NOZORDER | SWP_NOACTIVATE);
                }
                dragging = false;
                if (Mouse.Captured == window) Mouse.Capture(null);
                e.Handled = true;
            };

            window.LostMouseCapture += (s, e) => { dragging = false; };
        }

        private static bool SetAccentPolicy(IntPtr hwnd, int state, int flags, uint abgrColor)
        {
            var policy = new AccentPolicy { AccentState = state, AccentFlags = flags, GradientColor = abgrColor, AnimationId = 0 };
            int size = Marshal.SizeOf(policy);
            IntPtr ptr = Marshal.AllocHGlobal(size);
            try
            {
                Marshal.StructureToPtr(policy, ptr, false);
                var data = new WindowCompositionAttributeData { Attribute = WCA_ACCENT_POLICY, Data = ptr, SizeOfData = size };
                return SetWindowCompositionAttribute(hwnd, ref data) != 0;
            }
            catch { return false; }
            finally { Marshal.FreeHGlobal(ptr); }
        }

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

        // Always-active Windows 11 Acrylic on a frameless transparent WPF window (WindowStyle.None + AllowsTransparency=true).
        // Renders true real-time Gaussian blur that stays identically frosted even when unfocused.
        public static void ApplyWin11Acrylic(Window window, bool darkMode, int tintOpacityPct = 50)
        {
            IntPtr hwnd = new WindowInteropHelper(window).Handle;
            if (hwnd == IntPtr.Zero) return;

            tintOpacityPct = Math.Max(0, Math.Min(100, tintOpacityPct));

            try
            {
                var src = HwndSource.FromHwnd(hwnd);
                if (src != null && src.CompositionTarget != null)
                    src.CompositionTarget.BackgroundColor = Colors.Transparent;

                int dark = darkMode ? 1 : 0;
                DwmSetWindowAttribute(hwnd, DWMWA_USE_IMMERSIVE_DARK_MODE, ref dark, sizeof(int));

                int corner = DWMWCP_ROUND;
                DwmSetWindowAttribute(hwnd, DWMWA_WINDOW_CORNER_PREFERENCE, ref corner, sizeof(int));
            }
            catch { }

            byte r = darkMode ? (byte)0x20 : (byte)0xF4;
            byte g = darkMode ? (byte)0x20 : (byte)0xF6;
            byte b = darkMode ? (byte)0x24 : (byte)0xFA;
            int minA = darkMode ? 40 : 70;
            int maxA = 248;
            byte a = (byte)Math.Max(1, Math.Min(254, (int)Math.Round(minA + (maxA - minA) * (tintOpacityPct / 100.0))));
            uint abgr = ((uint)a << 24) | ((uint)b << 16) | ((uint)g << 8) | r;
            bool ok = SetAccentPolicy(hwnd, ACCENT_ENABLE_ACRYLICBLURBEHIND, 2, abgr);

            var rootBorder = window.Content as Border;
            if (rootBorder != null)
            {
                // Alpha=1 (visually invisible) ensures 100% hit-testing across the transparent Acrylic surface for smooth dragging.
                // If SetWindowCompositionAttribute ever fails on an unsupported environment, fall back to a clean translucent surface.
                rootBorder.Background = new SolidColorBrush(ok
                    ? Color.FromArgb(1, 0, 0, 0)
                    : (darkMode ? Color.FromArgb(0xF0, 0x20, 0x20, 0x24) : Color.FromArgb(0xF5, 0xF4, 0xF6, 0xFA)));
                rootBorder.CornerRadius = new CornerRadius(10);
                rootBorder.BorderBrush = new SolidColorBrush(darkMode ? Color.FromArgb(0x28, 0xFF, 0xFF, 0xFF) : Color.FromArgb(0x22, 0x00, 0x00, 0x00));
                rootBorder.BorderThickness = new Thickness(1);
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
            if (s.Length == 3)
            {
                s = new string(new[] { s[0], s[0], s[1], s[1], s[2], s[2] });
            }
            if (s.Length != 6) return false;
            int val;
            if (!int.TryParse(s, System.Globalization.NumberStyles.HexNumber, null, out val)) return false;
            color = Color.FromRgb((byte)((val >> 16) & 0xFF), (byte)((val >> 8) & 0xFF), (byte)(val & 0xFF));
            return true;
        }

        public static bool TryParseRgb(string text, out Color color)
        {
            color = Colors.Blue;
            if (string.IsNullOrWhiteSpace(text)) return false;
            string s = text.Trim();
            if (s.StartsWith("rgb(", StringComparison.OrdinalIgnoreCase) && s.EndsWith(")"))
                s = s.Substring(4, s.Length - 5);
            var p = s.Split(',');
            byte r, g, b;
            if (p.Length == 3 &&
                byte.TryParse(p[0].Trim(), out r) &&
                byte.TryParse(p[1].Trim(), out g) &&
                byte.TryParse(p[2].Trim(), out b))
            {
                color = Color.FromRgb(r, g, b);
                return true;
            }
            return false;
        }

        public static Brush Frozen(Brush b)
        {
            if (b != null && b.CanFreeze) b.Freeze();
            return b;
        }

        public static SolidColorBrush FrozenSolid(Color c)
        {
            var b = new SolidColorBrush(c);
            b.Freeze();
            return b;
        }
    }

    // =========================================================================
    // Shared WinUI 3 Design Tokens
    // =========================================================================
    internal sealed class WinUITheme
    {
        public readonly bool Dark;
        public readonly Color Accent;
        public readonly SolidColorBrush CardBg;
        public readonly SolidColorBrush CardElevatedBg;
        public readonly SolidColorBrush ControlBg;
        public readonly SolidColorBrush ControlHoverBg;
        public readonly SolidColorBrush BorderSubtle;
        public readonly SolidColorBrush BorderStrong;
        public readonly SolidColorBrush MenuBg;
        public readonly SolidColorBrush TextPrimary;
        public readonly SolidColorBrush TextSecondary;
        public readonly SolidColorBrush TextTertiary;
        public readonly SolidColorBrush AccentBrush;
        public readonly SolidColorBrush AccentHoverBrush;
        public readonly SolidColorBrush AccentTextBrush;
        public readonly SolidColorBrush PillTrackBg;
        public readonly SolidColorBrush PillActiveBg;
        public readonly SolidColorBrush PillHoverBg;

        public WinUITheme(bool darkMode)
        {
            Dark = darkMode;
            Accent = NativeWin11.GetWindowsAccentColor(darkMode);
            double luma = 0.299 * Accent.R + 0.587 * Accent.G + 0.114 * Accent.B;
            Color accentFg = (luma > 135.0) ? Color.FromRgb(0x0B, 0x0B, 0x0D) : Colors.White;

            CardBg = ColorMath.FrozenSolid(darkMode ? Color.FromArgb(0x11, 0xFF, 0xFF, 0xFF) : Color.FromArgb(0xB8, 0xFF, 0xFF, 0xFF));
            CardElevatedBg = ColorMath.FrozenSolid(darkMode ? Color.FromArgb(0x1C, 0xFF, 0xFF, 0xFF) : Color.FromArgb(0xDC, 0xFF, 0xFF, 0xFF));
            ControlBg = ColorMath.FrozenSolid(darkMode ? Color.FromArgb(0x16, 0xFF, 0xFF, 0xFF) : Color.FromArgb(0xD2, 0xFF, 0xFF, 0xFF));
            ControlHoverBg = ColorMath.FrozenSolid(darkMode ? Color.FromArgb(0x26, 0xFF, 0xFF, 0xFF) : Color.FromArgb(0xEE, 0xF5, 0xF7, 0xFA));
            BorderSubtle = ColorMath.FrozenSolid(darkMode ? Color.FromArgb(0x1A, 0xFF, 0xFF, 0xFF) : Color.FromArgb(0x18, 0x00, 0x00, 0x00));
            BorderStrong = ColorMath.FrozenSolid(darkMode ? Color.FromArgb(0x2E, 0xFF, 0xFF, 0xFF) : Color.FromArgb(0x28, 0x00, 0x00, 0x00));
            MenuBg = ColorMath.FrozenSolid(darkMode ? Color.FromArgb(0xF5, 0x26, 0x26, 0x29) : Color.FromArgb(0xF8, 0xFB, 0xFB, 0xFD));
            TextPrimary = ColorMath.FrozenSolid(darkMode ? Color.FromRgb(0xF5, 0xF5, 0xF7) : Color.FromRgb(0x18, 0x18, 0x1B));
            TextSecondary = ColorMath.FrozenSolid(darkMode ? Color.FromRgb(0xB4, 0xB4, 0xBE) : Color.FromRgb(0x5A, 0x5E, 0x66));
            TextTertiary = ColorMath.FrozenSolid(darkMode ? Color.FromRgb(0x88, 0x88, 0x94) : Color.FromRgb(0x78, 0x7C, 0x86));
            AccentBrush = ColorMath.FrozenSolid(Accent);
            AccentHoverBrush = ColorMath.FrozenSolid(Color.FromArgb(0xDE, Accent.R, Accent.G, Accent.B));
            AccentTextBrush = ColorMath.FrozenSolid(accentFg);
            PillTrackBg = ColorMath.FrozenSolid(darkMode ? Color.FromArgb(0x36, 0x00, 0x00, 0x00) : Color.FromArgb(0x14, 0x00, 0x00, 0x00));
            PillActiveBg = ColorMath.FrozenSolid(darkMode ? Color.FromArgb(0x28, 0xFF, 0xFF, 0xFF) : Color.FromArgb(0xFA, 0xFF, 0xFF, 0xFF));
            PillHoverBg = ColorMath.FrozenSolid(darkMode ? Color.FromArgb(0x12, 0xFF, 0xFF, 0xFF) : Color.FromArgb(0x55, 0xFF, 0xFF, 0xFF));
        }
    }

    // =========================================================================
    // High-Fidelity BIG Live Fluent Folder Hero Control (60 FPS Vector + Glass)
    // =========================================================================
    internal sealed class BigFluentFolderControl : Grid
    {
        private readonly Ellipse _ambientGlow;
        private readonly Canvas _canvas;
        private readonly System.Windows.Shapes.Path _backPlate;
        private readonly System.Windows.Shapes.Path _backRim;
        private readonly System.Windows.Shapes.Path _innerPocket;
        private readonly Grid _thumbSheet;
        private readonly System.Windows.Shapes.Path _frontClosed;
        private readonly System.Windows.Shapes.Path _frontOpen;
        private readonly System.Windows.Shapes.Path _sheenClosed;
        private readonly System.Windows.Shapes.Path _sheenOpen;
        private readonly System.Windows.Shapes.Path _topHighlightClosed;
        private readonly System.Windows.Shapes.Path _topHighlightOpen;
        private readonly bool _showGlow;

        public BigFluentFolderControl(double width, double height, bool showAmbientGlow = true)
        {
            _showGlow = showAmbientGlow;
            Width = width;
            Height = height;
            ClipToBounds = false;

            // Soft color-matched radial glow mathematically centered behind the hero folder
            double gw = width * 1.28, gh = height * 1.18;
            var glowCanvas = new Canvas { Width = width, Height = height, IsHitTestVisible = false, ClipToBounds = false };
            _ambientGlow = new Ellipse
            {
                Width = gw,
                Height = gh,
                IsHitTestVisible = false,
                Opacity = showAmbientGlow ? 0.34 : 0.0,
                Effect = new BlurEffect { Radius = 28, RenderingBias = RenderingBias.Performance }
            };
            Canvas.SetLeft(_ambientGlow, (width - gw) / 2.0);
            Canvas.SetTop(_ambientGlow, (height - gh) / 2.0);
            glowCanvas.Children.Add(_ambientGlow);
            Children.Add(glowCanvas);

            _canvas = new Canvas
            {
                Width = width,
                Height = height,
                HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Center,
                Effect = new DropShadowEffect { BlurRadius = 18, ShadowDepth = 6, Direction = 270, Opacity = 0.36, Color = Colors.Black }
            };

            double sx = width / 100.0;
            double sy = height / 80.0;
            var scale = new ScaleTransform(sx, sy);
            scale.Freeze();

            Geometry backGeom = Geometry.Parse("M 7,1 L 34,1 C 39.5,1 42,10.5 48,10.5 L 93,10.5 C 96.8,10.5 100,13.5 100,17.5 L 100,73 C 100,76.8 96.8,80 93,80 L 7,80 C 3.2,80 0,76.8 0,73 L 0,8 C 0,4.2 3.2,1 7,1 Z");
            Geometry innerGeom = Geometry.Parse("M 7.5,14.5 L 92.5,14.5 C 95.2,14.5 97,16.4 97,19 L 97,73 L 3,73 L 3,19 C 3,16.4 4.8,14.5 7.5,14.5 Z");
            Geometry frontClosedGeom = Geometry.Parse("M 7,19.5 L 35.5,19.5 C 40.5,19.5 43.2,13 48.5,13 L 93,13 C 96.8,13 100,16.2 100,20 L 100,73 C 100,76.8 96.8,80 93,80 L 7,80 C 3.2,80 0,76.8 0,73 L 0,26.5 C 0,22.7 3.2,19.5 7,19.5 Z");
            Geometry frontOpenGeom = Geometry.Parse("M 7,44.5 L 35.5,44.5 C 40.5,44.5 43.2,39 48.5,39 L 93,39 C 96.8,39 100,42.2 100,46 L 100,73 C 100,76.8 96.8,80 93,80 L 7,80 C 3.2,80 0,76.8 0,73 L 0,51.5 C 0,47.7 3.2,44.5 7,44.5 Z");
            Geometry topHlClosedGeom = Geometry.Parse("M 3,23.5 C 4.2,21.2 5.5,20.5 7.5,20.5 L 35.5,20.5 C 40.5,20.5 43.4,14 48.5,14 L 92.8,14 C 95.5,14 97.5,15.5 98.5,17.5");
            Geometry topHlOpenGeom = Geometry.Parse("M 3,48.5 C 4.2,46.2 5.5,45.5 7.5,45.5 L 35.5,45.5 C 40.5,45.5 43.4,40 48.5,40 L 92.8,40 C 95.5,40 97.5,41.5 98.5,43.5");
            backGeom.Freeze(); innerGeom.Freeze(); frontClosedGeom.Freeze();
            frontOpenGeom.Freeze(); topHlClosedGeom.Freeze(); topHlOpenGeom.Freeze();

            _backPlate = new System.Windows.Shapes.Path { Data = backGeom, RenderTransform = scale };
            _backRim = new System.Windows.Shapes.Path { Data = backGeom, RenderTransform = scale, Fill = Brushes.Transparent, IsHitTestVisible = false };
            _innerPocket = new System.Windows.Shapes.Path { Data = innerGeom, RenderTransform = scale };

            // Stylized mini live document + photo thumbnail peeking out of the folder
            _thumbSheet = new Grid
            {
                Width = 66 * sx,
                Height = 46 * sy,
                Effect = new DropShadowEffect { BlurRadius = 7, ShadowDepth = 2, Direction = 270, Opacity = 0.25, Color = Colors.Black }
            };
            var docCard = new Border
            {
                Background = ColorMath.Frozen(new LinearGradientBrush(Color.FromRgb(0xFC, 0xFD, 0xFF), Color.FromRgb(0xE8, 0xEE, 0xF6), 90)),
                CornerRadius = new CornerRadius(Math.Max(2.5, 4 * sx)),
                BorderBrush = ColorMath.FrozenSolid(Color.FromArgb(0x35, 0x00, 0x00, 0x00)),
                BorderThickness = new Thickness(0.75),
                Padding = new Thickness(5 * sx, 4.5 * sy, 5 * sx, 4 * sy)
            };
            var docContent = new Grid();
            docContent.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1.15, GridUnitType.Star) });
            docContent.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(4 * sx) });
            docContent.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1.0, GridUnitType.Star) });

            var photoBox = new Border
            {
                CornerRadius = new CornerRadius(Math.Max(2, 2.5 * sx)),
                Background = ColorMath.Frozen(new LinearGradientBrush(Color.FromRgb(0x63, 0xB3, 0xED), Color.FromRgb(0x3B, 0x82, 0xF6), 45)),
                ClipToBounds = true
            };
            var photoCanvas = new Grid();
            photoCanvas.Children.Add(new Ellipse
            {
                Width = 8 * sx,
                Height = 8 * sx,
                Fill = ColorMath.FrozenSolid(Color.FromRgb(0xFE, 0xF0, 0x8A)),
                HorizontalAlignment = HorizontalAlignment.Right,
                VerticalAlignment = VerticalAlignment.Top,
                Margin = new Thickness(0, 3 * sy, 4 * sx, 0)
            });
            photoCanvas.Children.Add(new Polygon
            {
                Points = new PointCollection { new Point(0, 30 * sy), new Point(12 * sx, 13 * sy), new Point(24 * sx, 30 * sy) },
                Fill = ColorMath.FrozenSolid(Color.FromArgb(0xD5, 0x1E, 0x3A, 0x8A)),
                VerticalAlignment = VerticalAlignment.Bottom
            });
            photoBox.Child = photoCanvas;
            Grid.SetColumn(photoBox, 0);
            docContent.Children.Add(photoBox);

            var lines = new StackPanel { VerticalAlignment = VerticalAlignment.Top, Margin = new Thickness(0, 2 * sy, 0, 0) };
            lines.Children.Add(new Border { Height = Math.Max(2, 3.2 * sy), CornerRadius = new CornerRadius(1.5), Background = ColorMath.FrozenSolid(Color.FromRgb(0x94, 0xA3, 0xB8)), Margin = new Thickness(0, 0, 2 * sx, 3.5 * sy) });
            lines.Children.Add(new Border { Height = Math.Max(1.5, 2.4 * sy), CornerRadius = new CornerRadius(1.2), Background = ColorMath.FrozenSolid(Color.FromRgb(0xCB, 0xD5, 0xE1)), Margin = new Thickness(0, 0, 6 * sx, 3 * sy) });
            lines.Children.Add(new Border { Height = Math.Max(1.5, 2.4 * sy), CornerRadius = new CornerRadius(1.2), Background = ColorMath.FrozenSolid(Color.FromRgb(0xCB, 0xD5, 0xE1)), Margin = new Thickness(0, 0, 1 * sx, 3 * sy) });
            lines.Children.Add(new Border { Height = Math.Max(1.5, 2.4 * sy), CornerRadius = new CornerRadius(1.2), Background = ColorMath.FrozenSolid(Color.FromRgb(0xE2, 0xE8, 0xF0)), Margin = new Thickness(0, 0, 9 * sx, 0) });
            Grid.SetColumn(lines, 2);
            docContent.Children.Add(lines);

            docCard.Child = docContent;
            _thumbSheet.Children.Add(docCard);
            Canvas.SetLeft(_thumbSheet, 17 * sx);
            Canvas.SetTop(_thumbSheet, 17.5 * sy);

            _frontClosed = new System.Windows.Shapes.Path { Data = frontClosedGeom, RenderTransform = scale };
            _frontOpen = new System.Windows.Shapes.Path { Data = frontOpenGeom, RenderTransform = scale };

            _sheenClosed = new System.Windows.Shapes.Path { Data = frontClosedGeom, RenderTransform = scale, IsHitTestVisible = false };
            _sheenOpen = new System.Windows.Shapes.Path { Data = frontOpenGeom, RenderTransform = scale, IsHitTestVisible = false };

            _topHighlightClosed = new System.Windows.Shapes.Path { Data = topHlClosedGeom, RenderTransform = scale, StrokeThickness = 1.25, StrokeStartLineCap = PenLineCap.Round, StrokeEndLineCap = PenLineCap.Round, IsHitTestVisible = false };
            _topHighlightOpen = new System.Windows.Shapes.Path { Data = topHlOpenGeom, RenderTransform = scale, StrokeThickness = 1.25, StrokeStartLineCap = PenLineCap.Round, StrokeEndLineCap = PenLineCap.Round, IsHitTestVisible = false };

            _canvas.Children.Add(_backPlate);
            _canvas.Children.Add(_backRim);
            _canvas.Children.Add(_innerPocket);
            _canvas.Children.Add(_thumbSheet);
            _canvas.Children.Add(_frontClosed);
            _canvas.Children.Add(_frontOpen);
            _canvas.Children.Add(_sheenClosed);
            _canvas.Children.Add(_sheenOpen);
            _canvas.Children.Add(_topHighlightClosed);
            _canvas.Children.Add(_topHighlightOpen);

            Children.Add(_canvas);
        }

        public void Update(Color mid, bool glassEnabled, int glassFrost, bool dynamicEnabled)
        {
            double h, s, v;
            ColorMath.RgbToHsv(mid.R, mid.G, mid.B, out h, out s, out v);

            Color backTop = ColorMath.HsvToColor(h, Math.Min(1.0, s * 1.05), Math.Max(0.08, v * 0.84));
            Color backBot = ColorMath.HsvToColor(h, Math.Min(1.0, s * 1.15), Math.Max(0.05, v * 0.64));
            Color innerC = ColorMath.HsvToColor(h, s * 0.35, Math.Min(1.0, Math.Max(0.55, v * 0.45 + 0.52)));
            Color fTop = ColorMath.HsvToColor(h, s * 0.82, Math.Min(1.0, v * 1.12 + 0.05));
            Color fMid = ColorMath.HsvToColor(h, Math.Min(1.0, s * 0.98), Math.Max(0.10, v * 0.96));
            Color fBot = ColorMath.HsvToColor(h, Math.Min(1.0, s * 1.12), Math.Max(0.06, v * 0.78));

            if (_showGlow)
            {
                _ambientGlow.Fill = ColorMath.Frozen(new RadialGradientBrush(
                    Color.FromArgb(glassEnabled ? (byte)0x88 : (byte)0xAA, mid.R, mid.G, mid.B),
                    Color.FromArgb(0x00, mid.R, mid.G, mid.B)));
            }

            if (glassEnabled)
            {
                double ff = glassFrost / 100.0;
                byte aBack = (byte)Math.Max(46, Math.Min(232, (int)Math.Round((0.20 + 0.62 * ff) * 255.0)));
                byte aTop = (byte)Math.Max(40, Math.Min(226, (int)Math.Round((0.16 + 0.66 * ff) * 255.0)));
                byte aBot = (byte)Math.Max(66, Math.Min(240, (int)Math.Round((0.26 + 0.62 * ff) * 255.0)));
                double frostMix = 0.05 + 0.48 * ff;

                Func<Color, Color> lift = c => Color.FromRgb(
                    (byte)(c.R * (1.0 - frostMix) + 255.0 * frostMix),
                    (byte)(c.G * (1.0 - frostMix) + 255.0 * frostMix),
                    (byte)(c.B * (1.0 - frostMix) + 255.0 * frostMix));

                Color bT = lift(backTop), bB = lift(backBot);
                Color fT = lift(fTop), fB = lift(fBot);

                _backPlate.Fill = ColorMath.Frozen(new LinearGradientBrush(
                    Color.FromArgb(aBack, bT.R, bT.G, bT.B),
                    Color.FromArgb((byte)Math.Min(245, aBack + 18), bB.R, bB.G, bB.B), 90));
                _backRim.Stroke = ColorMath.FrozenSolid(Color.FromArgb((byte)(150 + 60 * (1 - ff)), 255, 255, 255));
                _backRim.StrokeThickness = 1.25;

                _innerPocket.Fill = ColorMath.FrozenSolid(Color.FromArgb((byte)(30 + 70 * ff), 255, 255, 255));

                var fgGlass = ColorMath.Frozen(new LinearGradientBrush(
                    Color.FromArgb(aTop, fT.R, fT.G, fT.B),
                    Color.FromArgb(aBot, fB.R, fB.G, fB.B), 90));
                var rimBrush = ColorMath.Frozen(new LinearGradientBrush(
                    Color.FromArgb(235, 255, 255, 255),
                    Color.FromArgb(110, 255, 255, 255), 90));

                _frontClosed.Fill = fgGlass;
                _frontClosed.Stroke = rimBrush;
                _frontClosed.StrokeThickness = 1.6;
                _frontOpen.Fill = fgGlass;
                _frontOpen.Stroke = rimBrush;
                _frontOpen.StrokeThickness = 1.6;

                byte sheenPeak = (byte)Math.Round(108 - 46 * ff);
                var sheenBrush = ColorMath.Frozen(new LinearGradientBrush(new GradientStopCollection
                {
                    new GradientStop(Color.FromArgb(sheenPeak, 255, 255, 255), 0.00),
                    new GradientStop(Color.FromArgb((byte)(sheenPeak / 3), 255, 255, 255), 0.36),
                    new GradientStop(Color.FromArgb(0, 255, 255, 255), 0.56),
                    new GradientStop(Color.FromArgb((byte)(sheenPeak / 4), 255, 255, 255), 1.00)
                }, new Point(0, 0), new Point(0.85, 1)));
                _sheenClosed.Fill = sheenBrush;
                _sheenOpen.Fill = sheenBrush;

                var hlGlass = ColorMath.FrozenSolid(Color.FromArgb(215, 255, 255, 255));
                _topHighlightClosed.Stroke = hlGlass;
                _topHighlightOpen.Stroke = hlGlass;
            }
            else
            {
                _backPlate.Fill = ColorMath.Frozen(new LinearGradientBrush(backTop, backBot, 90));
                _backRim.Stroke = null;
                _innerPocket.Fill = ColorMath.FrozenSolid(innerC);

                var fg = ColorMath.Frozen(new LinearGradientBrush(new GradientStopCollection
                {
                    new GradientStop(fTop, 0.0),
                    new GradientStop(fMid, 0.45),
                    new GradientStop(fBot, 1.0)
                }, 90));
                _frontClosed.Fill = fg;
                _frontClosed.Stroke = null;
                _frontOpen.Fill = fg;
                _frontOpen.Stroke = null;

                var subtleSheen = ColorMath.Frozen(new LinearGradientBrush(
                    Color.FromArgb(46, 255, 255, 255),
                    Color.FromArgb(0, 255, 255, 255),
                    new Point(0.5, 0), new Point(0.5, 0.45)));
                _sheenClosed.Fill = subtleSheen;
                _sheenOpen.Fill = subtleSheen;

                var hlSolid = ColorMath.FrozenSolid(Color.FromArgb(95, 255, 255, 255));
                _topHighlightClosed.Stroke = hlSolid;
                _topHighlightOpen.Stroke = hlSolid;
            }

            Visibility ov = dynamicEnabled ? Visibility.Visible : Visibility.Collapsed;
            Visibility cv = dynamicEnabled ? Visibility.Collapsed : Visibility.Visible;
            _innerPocket.Visibility = ov;
            _thumbSheet.Visibility = ov;
            _frontOpen.Visibility = ov;
            _sheenOpen.Visibility = ov;
            _topHighlightOpen.Visibility = ov;
            _frontClosed.Visibility = cv;
            _sheenClosed.Visibility = cv;
            _topHighlightClosed.Visibility = cv;
        }
    }

    // =========================================================================
    // V2 "Studio Split" Custom Color Flyout Window (Production)
    // =========================================================================
    public class FlyoutWindow : Window
    {
        private readonly string _rootDir;
        private readonly string _dataDir;
        private readonly bool _isStorePackage;
        private readonly string _pythonExe;
        private readonly string _pythonwExe;
        private readonly bool _darkMode;
        private readonly WinUITheme _theme;
        private readonly List<string> _targetFolders;
        private readonly int? _anchorX;
        private readonly int? _anchorY;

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
        private int _glassFrost = 62;
        private bool _rgbMode = false;
        private bool _updatingInputs = false;
        private bool _isArmedToDismiss = false;
        private bool _busy = false;
        private bool _inModalDialog = false;
        private volatile bool _isClosing = false;
        private DateTime _optionsPopupClosedAt = DateTime.MinValue;
        private List<string> _recentColors = new List<string> { "#4F46E5", "#A569D7", "#7CD088", "#EE700E" };
        private Dictionary<string, bool> _recentGlass = new Dictionary<string, bool>(StringComparer.OrdinalIgnoreCase);

        // Warm persistent Python worker (lives ONLY while flyout is open -> ~90-140ms instant apply!)
        private Process _workerProc;
        private readonly object _workerLock = new object();
        private DispatcherTimer _autoCloseTimer;
        private DispatcherTimer _appliedFeedbackTimer;
        private DispatcherTimer _saveFeedbackTimer;

        // V2 Studio Split controls
        private TextBlock _folderTitle;
        private TextBlock _previewFolderName;
        private TextBlock _previewMeta;
        private TextBlock _thumbChipText;
        private BigFluentFolderControl _bigFolder;
        private Button _optionsBtn;
        private Popup _optionsPopup;
        private StackPanel _optionsMenuStack;

        private Action<bool> _setPillVisual;
        private Action<bool> _setSliderEnabled;

        private Canvas _svCanvas;
        private Rectangle _svHueRect;
        private Ellipse _svThumb;
        private bool _draggingSv = false;

        private Canvas _hueCanvas;
        private Ellipse _hueThumb;
        private bool _draggingHue = false;

        private Button _formatBtn;
        private TextBox _codeInput;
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
                StoreRuntimeStager.EnsureStaged(_rootDir, _dataDir, null);
                _rootDir = _dataDir;
            }
            _pythonwExe = ResolvePythonExe(true);
            _pythonExe = ResolvePythonExe(false);
            _darkMode = NativeWin11.IsWindowsDarkMode();
            _theme = new WinUITheme(_darkMode);

            Title = "Folder Color";
            Width = 492;
            SizeToContent = SizeToContent.Height;
            ResizeMode = ResizeMode.NoResize;
            WindowStyle = WindowStyle.None;
            AllowsTransparency = true;
            ShowInTaskbar = false;
            Topmost = true;
            Background = Brushes.Transparent;
            FontFamily = new FontFamily("Segoe UI Variable Text, Segoe UI");
            UseLayoutRounding = true;
            TextOptions.SetTextFormattingMode(this, TextFormattingMode.Display);

            LoadConfigState();
            BuildUi();

            SourceInitialized += (s, e) =>
            {
                NativeWin11.ApplyWin11Acrylic(this, _darkMode, 50);
                var src = HwndSource.FromHwnd(new WindowInteropHelper(this).Handle);
                if (src != null)
                {
                    src.AddHook((IntPtr hwnd, int msg, IntPtr wParam, IntPtr lParam, ref bool handled) =>
                    {
                        if (msg == 0x0100 && wParam.ToInt32() == 0x1B) // WM_KEYDOWN + VK_ESCAPE
                        {
                            if (_optionsPopup != null && _optionsPopup.IsOpen) _optionsPopup.IsOpen = false;
                            else SafeClose();
                            handled = true;
                        }
                        return IntPtr.Zero;
                    });
                }
            };
            Loaded += OnLoaded;
            Closing += (s, e) => { _isClosing = true; };
            Closed += (s, e) => StopWarmWorker();

            NativeWin11.AttachSmoothDrag(this, () =>
            {
                if (_optionsPopup != null && _optionsPopup.IsOpen)
                    _optionsPopup.IsOpen = false;
            });

            // 30-second inactivity auto-close timer (handledEventsToo: true so smooth-drag also resets timer!)
            _autoCloseTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(30) };
            _autoCloseTimer.Tick += (s, e) =>
            {
                _autoCloseTimer.Stop();
                if (!_busy && !_inModalDialog) SafeClose();
            };
            AddHandler(PreviewMouseDownEvent, new MouseButtonEventHandler((s, e) => ResetAutoCloseTimer()), true);
            AddHandler(PreviewMouseMoveEvent, new MouseEventHandler((s, e) => { if (e.LeftButton == MouseButtonState.Pressed) ResetAutoCloseTimer(); }), true);
            AddHandler(PreviewKeyDownEvent, new KeyEventHandler((s, e) => ResetAutoCloseTimer()), true);

            PreviewKeyDown += (s, e) =>
            {
                if (e.Key == Key.Escape)
                {
                    if (_optionsPopup != null && _optionsPopup.IsOpen) _optionsPopup.IsOpen = false;
                    else SafeClose();
                    e.Handled = true;
                }
                else if (e.Key == Key.Enter && (_optionsPopup == null || !_optionsPopup.IsOpen) && !(Keyboard.FocusedElement is ButtonBase))
                {
                    ApplyColorStayOpen();
                    e.Handled = true;
                }
            };
            Deactivated += (s, e) =>
            {
                if (!_isClosing && _isArmedToDismiss && !_busy && !_inModalDialog && (_optionsPopup == null || !_optionsPopup.IsOpen))
                    SafeClose();
            };
        }

        private void SafeClose()
        {
            if (_isClosing) return;
            _isClosing = true;
            try { Close(); } catch { }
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
                Rect wa = SystemParameters.WorkArea;
                double w = ActualWidth > 0 ? ActualWidth : Width;
                double h = ActualHeight > 0 ? ActualHeight : 360;
                Left = wa.Left + (wa.Width - w) / 2.0;
                Top = wa.Top + (wa.Height - h) / 2.0;
            }
            else
            {
                PositionNearCursor();
            }
            UpdateColorVisuals();
            Activate();
            Keyboard.Focus(this);
            StartWarmWorkerAsync();
            ResetAutoCloseTimer();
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

        private static string FrostDescriptor(int pct)
        {
            if (pct <= 12) return "Crystal";
            if (pct <= 38) return "Clear Tint";
            if (pct <= 62) return "Satin Glass";
            if (pct <= 88) return "Soft Frost";
            return "Full Frosted";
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

        private Process _startingWorkerProc;

        private void StartWarmWorkerAsync()
        {
            if (_isClosing) return;
            Task.Run(() =>
            {
                lock (_workerLock)
                {
                    if (_isClosing || (_workerProc != null && !_workerProc.HasExited) || _startingWorkerProc != null)
                        return;
                }
                Process p = null;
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
                    p = Process.Start(psi);
                    p.ErrorDataReceived += (s, e) => { };
                    p.BeginErrorReadLine();

                    lock (_workerLock)
                    {
                        if (_isClosing)
                        {
                            try { p.Kill(); } catch { }
                            return;
                        }
                        _startingWorkerProc = p;
                    }

                    // Wait for ready OUTSIDE _workerLock so closing the flyout early NEVER blocks the UI thread!
                    string ready = ReadLineWithTimeout(p.StandardOutput, 10000);

                    lock (_workerLock)
                    {
                        if (_startingWorkerProc == p) _startingWorkerProc = null;
                        if (!string.IsNullOrEmpty(ready) && !_isClosing && !p.HasExited)
                            _workerProc = p;
                        else
                            try { if (!p.HasExited) p.Kill(); } catch { }
                    }
                }
                catch
                {
                    lock (_workerLock)
                    {
                        if (_startingWorkerProc == p) _startingWorkerProc = null;
                    }
                    try { if (p != null && !p.HasExited) p.Kill(); } catch { }
                }
            });
        }

        private void StopWarmWorker()
        {
            _isClosing = true;
            if (_autoCloseTimer != null) _autoCloseTimer.Stop();
            if (_appliedFeedbackTimer != null) _appliedFeedbackTimer.Stop();
            if (_saveFeedbackTimer != null) _saveFeedbackTimer.Stop();
            Process toStop = null;
            Process toKill = null;
            lock (_workerLock)
            {
                toStop = _workerProc;
                _workerProc = null;
                toKill = _startingWorkerProc;
                _startingWorkerProc = null;
            }
            if (toKill != null)
            {
                try { if (!toKill.HasExited) toKill.Kill(); } catch { }
            }
            if (toStop != null)
            {
                try
                {
                    if (!toStop.HasExited)
                    {
                        toStop.StandardInput.WriteLine("{\"cmd\":\"quit\"}");
                        toStop.StandardInput.Flush();
                        toStop.StandardInput.Close();
                        if (!toStop.WaitForExit(350)) toStop.Kill();
                    }
                }
                catch { try { toStop.Kill(); } catch { } }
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

        private static string PySingleQuoteEsc(string s)
        {
            if (s == null) return "";
            return s.Replace("\\", "\\\\").Replace("'", "\\'");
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

            double dipX = px, dipY = py;
            var src = PresentationSource.FromVisual(this);
            if (src != null && src.CompositionTarget != null)
            {
                Point dipPt = src.CompositionTarget.TransformFromDevice.Transform(new Point(px, py));
                dipX = dipPt.X;
                dipY = dipPt.Y;
            }
            Rect wa = GetMonitorWorkAreaDip(px, py);

            double w = ActualWidth > 0 ? ActualWidth : Width;
            double h = ActualHeight > 0 ? ActualHeight : 360;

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
            string bundled = System.IO.Path.Combine(_rootDir, "runtime", windowless ? "pythonw.exe" : "python.exe");
            if (File.Exists(bundled)) return bundled;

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

        private string GetFolderDisplayName()
        {
            if (_targetFolders.Count == 0) return "Folder Color";
            if (_targetFolders.Count == 1)
            {
                string nm = System.IO.Path.GetFileName(_targetFolders[0]);
                return string.IsNullOrEmpty(nm) ? _targetFolders[0] : nm;
            }
            return _targetFolders.Count + " folders selected";
        }

        private void SetDynamicEnabled(bool val)
        {
            _dynamicEnabled = val;
            if (_thumbChipText != null)
                _thumbChipText.Text = _dynamicEnabled ? "Files: On" : "Files: Off";
            UpdateBigFolderVisuals();
        }

        private void SetGlassEnabled(bool isGlass)
        {
            _glassEnabled = isGlass;
            if (_setPillVisual != null) _setPillVisual(isGlass);
            if (_setSliderEnabled != null) _setSliderEnabled(isGlass);
            UpdateBigFolderVisuals();
        }

        private void BuildUi()
        {
            var root = new Border
            {
                Background = Brushes.Transparent,
                Padding = new Thickness(14, 12, 14, 14)
            };

            var outer = new StackPanel();
            string folderDisp = GetFolderDisplayName();

            // 1. Clean WinUI 3 Header Bar (Folder name left + Options dropdown & Close right)
            var hdr = new Grid { Margin = new Thickness(0, 0, 0, 10), Background = Brushes.Transparent };
            hdr.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            hdr.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

            _folderTitle = new TextBlock
            {
                Text = folderDisp,
                Foreground = _theme.TextPrimary,
                FontSize = 13,
                FontWeight = FontWeights.SemiBold,
                VerticalAlignment = VerticalAlignment.Center,
                TextTrimming = TextTrimming.CharacterEllipsis,
                Margin = new Thickness(2, 0, 10, 0)
            };
            Grid.SetColumn(_folderTitle, 0);
            hdr.Children.Add(_folderTitle);

            var hdrRight = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
            _optionsBtn = MakeWinUIButton("\u2699  \u25BE", false, ToggleOptionsDropdown, 26, 11.5);
            _optionsBtn.Padding = new Thickness(8, 0, 8, 0);
            _optionsBtn.ToolTip = "Folder color options";
            hdrRight.Children.Add(_optionsBtn);

            var closeBtn = MakeWinUIButton("\u2715", false, SafeClose, 26, 10.5);
            closeBtn.Width = 26;
            closeBtn.Margin = new Thickness(5, 0, 0, 0);
            closeBtn.ToolTip = "Close (Esc)";
            hdrRight.Children.Add(closeBtn);

            Grid.SetColumn(hdrRight, 1);
            hdr.Children.Add(hdrRight);

            // Single Compact Options Dropdown Popup
            _optionsMenuStack = new StackPanel();
            var popBorder = new Border
            {
                Background = _theme.MenuBg,
                BorderBrush = _theme.BorderStrong,
                BorderThickness = new Thickness(1),
                CornerRadius = new CornerRadius(8),
                Padding = new Thickness(4),
                MinWidth = 224,
                Effect = new DropShadowEffect { BlurRadius = 16, ShadowDepth = 4, Opacity = 0.42, Color = Colors.Black },
                Child = _optionsMenuStack
            };
            _optionsPopup = new Popup
            {
                PlacementTarget = _optionsBtn,
                Placement = PlacementMode.Bottom,
                HorizontalOffset = -143,
                VerticalOffset = 4,
                AllowsTransparency = true,
                StaysOpen = false,
                PopupAnimation = PopupAnimation.Fade,
                Child = popBorder
            };
            _optionsPopup.Closed += (s, e) =>
            {
                _optionsPopupClosedAt = DateTime.UtcNow;
                if (IsActive && Keyboard.FocusedElement == null) Focus();
            };
            hdr.Children.Add(_optionsPopup);
            outer.Children.Add(hdr);

            // 2. V2 "Studio Split" Two-Column Body
            var cols = new Grid();
            cols.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(192) });
            cols.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(12) });
            cols.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });

            // LEFT PANE: Dedicated Hero Folder Card + Solid/Glass Switch + Apply
            var leftCard = new Border
            {
                Background = _theme.CardBg,
                BorderBrush = _theme.BorderSubtle,
                BorderThickness = new Thickness(1),
                CornerRadius = new CornerRadius(10),
                Padding = new Thickness(12, 12, 12, 12)
            };
            var leftDock = new DockPanel();

            var bottomLeft = new StackPanel();
            var seg = MakeSegmentedPill("Solid", "Glass", _glassEnabled, out _setPillVisual, isGlass =>
            {
                SetGlassEnabled(isGlass);
            });
            seg.Margin = new Thickness(0, 0, 0, 9);
            bottomLeft.Children.Add(seg);

            _applyBtn = MakeWinUIButton("Apply color", true, ApplyColorStayOpen, 34, 12.5);
            bottomLeft.Children.Add(_applyBtn);
            DockPanel.SetDock(bottomLeft, Dock.Bottom);
            leftDock.Children.Add(bottomLeft);

            var previewCenter = new Grid();

            // Live Dynamic Thumbnail Toggle Chip (synced with Options menu & real dynamic setting)
            var thumbChip = new Border
            {
                Background = _theme.ControlBg,
                BorderBrush = _theme.BorderSubtle,
                BorderThickness = new Thickness(1),
                CornerRadius = new CornerRadius(5),
                Padding = new Thickness(6, 2.5, 6, 2.5),
                Cursor = Cursors.Hand,
                HorizontalAlignment = HorizontalAlignment.Right,
                VerticalAlignment = VerticalAlignment.Top,
                ToolTip = "Toggle live file thumbnail preview (Dynamic vs. Closed folder)"
            };
            _thumbChipText = new TextBlock
            {
                Text = _dynamicEnabled ? "Files: On" : "Files: Off",
                Foreground = _theme.TextSecondary,
                FontSize = 10,
                FontWeight = FontWeights.SemiBold
            };
            thumbChip.Child = _thumbChipText;
            thumbChip.MouseEnter += (s, e) => thumbChip.Background = _theme.ControlHoverBg;
            thumbChip.MouseLeave += (s, e) => thumbChip.Background = _theme.ControlBg;
            thumbChip.MouseLeftButtonUp += (s, e) => SetDynamicEnabled(!_dynamicEnabled);
            previewCenter.Children.Add(thumbChip);

            var folderStack = new StackPanel
            {
                VerticalAlignment = VerticalAlignment.Center,
                HorizontalAlignment = HorizontalAlignment.Stretch,
                Margin = new Thickness(0, 14, 0, 10)
            };
            _bigFolder = new BigFluentFolderControl(132, 105, true)
            {
                HorizontalAlignment = HorizontalAlignment.Center,
                Margin = new Thickness(0, 0, 0, 10)
            };
            folderStack.Children.Add(_bigFolder);

            _previewFolderName = new TextBlock
            {
                Text = folderDisp,
                Foreground = _theme.TextPrimary,
                FontSize = 11.5,
                FontWeight = FontWeights.SemiBold,
                HorizontalAlignment = HorizontalAlignment.Stretch,
                TextAlignment = TextAlignment.Center,
                TextTrimming = TextTrimming.CharacterEllipsis
            };
            folderStack.Children.Add(_previewFolderName);

            _previewMeta = new TextBlock
            {
                Foreground = _theme.TextSecondary,
                FontSize = 10.5,
                HorizontalAlignment = HorizontalAlignment.Stretch,
                TextAlignment = TextAlignment.Center,
                Margin = new Thickness(0, 2, 0, 0)
            };
            folderStack.Children.Add(_previewMeta);

            previewCenter.Children.Add(folderStack);
            leftDock.Children.Add(previewCenter);
            leftCard.Child = leftDock;
            Grid.SetColumn(leftCard, 0);
            cols.Children.Add(leftCard);

            // RIGHT PANE: Compact Color Controls (Fixed height — 9-level Glass slider always visible!)
            var right = new StackPanel();

            // 2D Saturation / Brightness Square
            var svHost = new Grid { Height = 136, Margin = new Thickness(0, 0, 0, 9) };
            var svBorder = new Border
            {
                CornerRadius = new CornerRadius(8),
                BorderBrush = _theme.BorderSubtle,
                BorderThickness = new Thickness(1)
            };
            _svCanvas = new Canvas { Background = Brushes.Transparent, Cursor = Cursors.Cross };
            _svHueRect = new Rectangle();
            var satRect = new Rectangle { Fill = ColorMath.Frozen(new LinearGradientBrush(Colors.White, Color.FromArgb(0, 255, 255, 255), new Point(0, 0.5), new Point(1, 0.5))) };
            var valRect = new Rectangle { Fill = ColorMath.Frozen(new LinearGradientBrush(Color.FromArgb(0, 0, 0, 0), Colors.Black, new Point(0.5, 0), new Point(0.5, 1))) };
            _svCanvas.Children.Add(_svHueRect);
            _svCanvas.Children.Add(satRect);
            _svCanvas.Children.Add(valRect);
            svBorder.Child = _svCanvas;
            svHost.Children.Add(svBorder);

            var svOverlay = new Canvas { Background = Brushes.Transparent, IsHitTestVisible = false };
            _svThumb = new Ellipse
            {
                Width = 15,
                Height = 15,
                Stroke = Brushes.White,
                StrokeThickness = 2.5,
                IsHitTestVisible = false,
                Effect = new DropShadowEffect { BlurRadius = 5, ShadowDepth = 1, Opacity = 0.65, Color = Colors.Black }
            };
            svOverlay.Children.Add(_svThumb);
            svHost.Children.Add(svOverlay);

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
            _svCanvas.LostMouseCapture += (s, e) => { _draggingSv = false; };
            right.Children.Add(svHost);

            // Rainbow Hue Slider
            var hueWrap = new Grid { Height = 20, Margin = new Thickness(0, 0, 0, 9) };
            hueWrap.Children.Add(new Border
            {
                Height = 11,
                CornerRadius = new CornerRadius(5.5),
                VerticalAlignment = VerticalAlignment.Center,
                Background = ColorMath.Frozen(new LinearGradientBrush(new GradientStopCollection
                {
                    new GradientStop(Color.FromRgb(255, 0, 0),   0.000),
                    new GradientStop(Color.FromRgb(255, 255, 0), 0.167),
                    new GradientStop(Color.FromRgb(0, 255, 0),   0.333),
                    new GradientStop(Color.FromRgb(0, 255, 255), 0.500),
                    new GradientStop(Color.FromRgb(0, 0, 255),   0.667),
                    new GradientStop(Color.FromRgb(255, 0, 255), 0.833),
                    new GradientStop(Color.FromRgb(255, 0, 0),   1.000),
                }, new Point(0, 0.5), new Point(1, 0.5)))
            });
            _hueCanvas = new Canvas { Background = Brushes.Transparent, Cursor = Cursors.Hand };
            _hueThumb = new Ellipse
            {
                Width = 17,
                Height = 17,
                Stroke = Brushes.White,
                StrokeThickness = 2.5,
                IsHitTestVisible = false,
                Effect = new DropShadowEffect { BlurRadius = 5, ShadowDepth = 1, Opacity = 0.65, Color = Colors.Black }
            };
            _hueCanvas.Children.Add(_hueThumb);
            _hueCanvas.SizeChanged += (s, e) => PositionThumbs();
            _hueCanvas.MouseLeftButtonDown += (s, e) => { _draggingHue = true; _hueCanvas.CaptureMouse(); UpdateHue(e.GetPosition(_hueCanvas)); };
            _hueCanvas.MouseMove += (s, e) => { if (_draggingHue) UpdateHue(e.GetPosition(_hueCanvas)); };
            _hueCanvas.MouseLeftButtonUp += (s, e) => { _draggingHue = false; _hueCanvas.ReleaseMouseCapture(); };
            _hueCanvas.LostMouseCapture += (s, e) => { _draggingHue = false; };
            hueWrap.Children.Add(_hueCanvas);
            right.Children.Add(hueWrap);

            // Hex / RGB Format Toggle + Code Input
            var codeRow = new Grid { Margin = new Thickness(0, 0, 0, 9) };
            codeRow.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(66) });
            codeRow.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(6) });
            codeRow.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });

            _formatBtn = MakeWinUIButton("Hex \u21C5", false, () =>
            {
                _rgbMode = !_rgbMode;
                _formatBtn.Content = _rgbMode ? "RGB \u21C5" : "Hex \u21C5";
                UpdateCodeInputText();
            }, 30, 12);
            Grid.SetColumn(_formatBtn, 0);
            codeRow.Children.Add(_formatBtn);

            var codeWrap = new Border
            {
                Background = _theme.ControlBg,
                BorderBrush = _theme.BorderSubtle,
                BorderThickness = new Thickness(1),
                CornerRadius = new CornerRadius(6),
                Height = 30
            };
            _codeInput = new TextBox
            {
                Background = Brushes.Transparent,
                BorderThickness = new Thickness(0),
                Foreground = _theme.TextPrimary,
                CaretBrush = _theme.AccentBrush,
                FontSize = 12,
                FontFamily = new FontFamily("Cascadia Mono, Consolas, Segoe UI"),
                VerticalContentAlignment = VerticalAlignment.Center,
                Padding = new Thickness(8, 0, 8, 0)
            };
            _codeInput.TextChanged += OnCodeChanged;
            _codeInput.LostFocus += (s, e) => UpdateCodeInputText();
            codeWrap.Child = _codeInput;
            Grid.SetColumn(codeWrap, 2);
            codeRow.Children.Add(codeWrap);
            right.Children.Add(codeRow);

            // 9-Level Clear -> Frosted Glass Slider Card (Always visible; grayed out in Solid mode!)
            var glassCard = new Border
            {
                Background = _theme.CardBg,
                BorderBrush = _theme.BorderSubtle,
                BorderThickness = new Thickness(1),
                CornerRadius = new CornerRadius(8),
                Padding = new Thickness(10, 7, 10, 6),
                Margin = new Thickness(0, 0, 0, 9),
                Child = MakeGlassSliderRow("Clear  \u2192  Frosted", _glassFrost, _glassEnabled, out _setSliderEnabled, v =>
                {
                    _glassFrost = v;
                    UpdateBigFolderVisuals();
                })
            };
            right.Children.Add(glassCard);

            // Recent Colors (Strictly 4 swatches + Save)
            var recStack = new StackPanel();
            var recHdr = new DockPanel { Margin = new Thickness(0, 0, 0, 5) };
            var saveBtn = new Button
            {
                Content = "+ Save",
                Background = Brushes.Transparent,
                BorderThickness = new Thickness(0),
                Foreground = _theme.AccentBrush,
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
                Foreground = _theme.TextSecondary,
                FontSize = 11.5,
                FontWeight = FontWeights.SemiBold,
                VerticalAlignment = VerticalAlignment.Center
            });
            recStack.Children.Add(recHdr);

            _recentPanel = new StackPanel { Orientation = Orientation.Horizontal };
            RebuildRecentSwatches();
            recStack.Children.Add(_recentPanel);
            right.Children.Add(recStack);

            Grid.SetColumn(right, 2);
            cols.Children.Add(right);

            outer.Children.Add(cols);
            root.Child = outer;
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
            if ((DateTime.UtcNow - _optionsPopupClosedAt).TotalMilliseconds < 220)
                return;
            RebuildOptionsMenu();
            _optionsPopup.IsOpen = true;
        }

        private void RebuildOptionsMenu()
        {
            _optionsMenuStack.Children.Clear();

            AddMenuToggle("Dynamic thumbnail", _dynamicEnabled, () =>
            {
                SetDynamicEnabled(!_dynamicEnabled);
                _optionsPopup.IsOpen = false;
            });
            AddMenuToggle("Background watcher", NativeWin11.IsWatcherRunning(), () =>
            {
                bool running = NativeWin11.IsWatcherRunning();
                string wPy = System.IO.Path.Combine(_rootDir, "engine", "watcher.py");
                if (running)
                {
                    RunBackgroundPython(_pythonExe, Quote(wPy) + " --stop");
                }
                else
                {
                    if (_isStorePackage)
                        UnpackagedLauncher.Run(_pythonwExe, Quote(wPy), _rootDir, true, false, 5000);
                    else
                    {
                        try { Process.Start(new ProcessStartInfo(_pythonwExe, Quote(wPy)) { WorkingDirectory = _rootDir, UseShellExecute = false, CreateNoWindow = true }); }
                        catch { }
                    }
                }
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
                        try { Process.Start(new ProcessStartInfo(_pythonwExe, Quote(wPy)) { WorkingDirectory = _rootDir, UseShellExecute = false, CreateNoWindow = true }); }
                        catch { }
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
            _optionsMenuStack.Children.Add(MakeMenuRow(isChecked ? "\u2713" : "", label, onClick));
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
                Background = _theme.BorderSubtle,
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
                Foreground = _theme.AccentBrush,
                FontSize = 12,
                FontWeight = FontWeights.Bold,
                VerticalAlignment = VerticalAlignment.Center
            };
            var t = new TextBlock
            {
                Text = label,
                Foreground = _theme.TextPrimary,
                FontSize = 12,
                VerticalAlignment = VerticalAlignment.Center
            };
            Grid.SetColumn(p, 0);
            Grid.SetColumn(t, 1);
            g.Children.Add(p);
            g.Children.Add(t);
            b.Child = g;

            b.MouseEnter += (s, e) => b.Background = _theme.ControlHoverBg;
            b.MouseLeave += (s, e) => b.Background = Brushes.Transparent;
            b.MouseLeftButtonUp += (s, e) => onClick();
            return b;
        }

        // --- Color & Hero Folder Updates ---
        private Color CurrentColor() { return ColorMath.HsvToColor(_hue, _sat, _val); }

        private void UpdateSv(Point pt)
        {
            _sat = Math.Max(0.0, Math.Min(1.0, pt.X / Math.Max(1.0, _svCanvas.ActualWidth)));
            _val = 1.0 - Math.Max(0.0, Math.Min(1.0, pt.Y / Math.Max(1.0, _svCanvas.ActualHeight)));
            UpdateColorVisuals();
        }

        private void UpdateHue(Point pt)
        {
            double half = _hueThumb.Width / 2.0;
            double usable = Math.Max(1.0, _hueCanvas.ActualWidth - _hueThumb.Width);
            _hue = Math.Max(0.0, Math.Min(0.9999, (pt.X - half) / usable));
            UpdateColorVisuals();
        }

        private void PositionThumbs()
        {
            if (_svCanvas != null && _svCanvas.ActualWidth > 0 && _svCanvas.ActualHeight > 0)
            {
                Canvas.SetLeft(_svThumb, _sat * _svCanvas.ActualWidth - _svThumb.Width / 2.0);
                Canvas.SetTop(_svThumb, (1.0 - _val) * _svCanvas.ActualHeight - _svThumb.Height / 2.0);
            }
            if (_hueCanvas != null && _hueCanvas.ActualWidth > 0 && _hueCanvas.ActualHeight > 0)
            {
                Canvas.SetLeft(_hueThumb, _hue * (_hueCanvas.ActualWidth - _hueThumb.Width));
                Canvas.SetTop(_hueThumb, (_hueCanvas.ActualHeight - _hueThumb.Height) / 2.0);
            }
        }

        private void UpdateBigFolderVisuals()
        {
            Color cur = CurrentColor();
            if (_bigFolder != null)
                _bigFolder.Update(cur, _glassEnabled, _glassFrost, _dynamicEnabled);
            if (_previewMeta != null)
            {
                _previewMeta.Text = _glassEnabled
                    ? string.Format("{0} ({1}%)", FrostDescriptor(_glassFrost), _glassFrost)
                    : ("Solid  \u2022  " + ColorMath.ToHex(cur));
            }
        }

        private void UpdateColorVisuals(bool skipCodeInput = false)
        {
            Color pure = ColorMath.HsvToColor(_hue, 1.0, 1.0);
            Color cur = CurrentColor();
            _svHueRect.Fill = ColorMath.FrozenSolid(pure);
            _hueThumb.Fill = ColorMath.FrozenSolid(pure);
            _svThumb.Fill = ColorMath.FrozenSolid(cur);
            PositionThumbs();
            if (!skipCodeInput) UpdateCodeInputText();
            UpdateBigFolderVisuals();
        }

        private void UpdateCodeInputText()
        {
            if (_codeInput == null || _updatingInputs) return;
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
            bool ok = _rgbMode
                ? ColorMath.TryParseRgb(txt, out parsed)
                : ColorMath.TryParseHex(txt, out parsed);

            if (ok)
            {
                _updatingInputs = true;
                try
                {
                    ColorMath.RgbToHsv(parsed.R, parsed.G, parsed.B, out _hue, out _sat, out _val);
                    UpdateColorVisuals(skipCodeInput: true);
                }
                finally { _updatingInputs = false; }
            }
        }

        // --- Recent Colors (Strictly 4 Swatches) ---
        private void RebuildRecentSwatches()
        {
            if (_recentPanel == null) return;
            _recentPanel.Children.Clear();
            const double size = 24.0;
            foreach (string hex in _recentColors.Take(4))
            {
                Color c;
                if (!ColorMath.TryParseHex(hex, out c)) continue;
                string hCopy = hex;
                bool recIsGlass = false;
                _recentGlass.TryGetValue(hCopy, out recIsGlass);
                var outer = new Border
                {
                    Width = size + 6,
                    Height = size + 6,
                    CornerRadius = new CornerRadius((size + 6) / 2.0),
                    BorderBrush = Brushes.Transparent,
                    BorderThickness = new Thickness(1.5),
                    Margin = new Thickness(0, 0, 8, 0),
                    Cursor = Cursors.Hand,
                    ToolTip = recIsGlass ? (hCopy + " (Glass)") : hCopy,
                    Child = new Ellipse
                    {
                        Width = size,
                        Height = size,
                        Fill = ColorMath.FrozenSolid(recIsGlass ? Color.FromArgb(0xB8, c.R, c.G, c.B) : c),
                        Stroke = ColorMath.FrozenSolid(recIsGlass ? Color.FromArgb(0xCC, 0xFF, 0xFF, 0xFF) : Color.FromArgb(45, 255, 255, 255)),
                        StrokeThickness = recIsGlass ? 1.5 : 1
                    }
                };
                outer.MouseEnter += (s, e) => outer.BorderBrush = _theme.AccentBrush;
                outer.MouseLeave += (s, e) => outer.BorderBrush = Brushes.Transparent;
                outer.MouseLeftButtonUp += (s, e) =>
                {
                    ColorMath.RgbToHsv(c.R, c.G, c.B, out _hue, out _sat, out _val);
                    bool savedGlass;
                    if (_recentGlass.TryGetValue(hCopy, out savedGlass))
                        SetGlassEnabled(savedGlass);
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
            if (_recentColors.Count == 0) return;
            string hx = _recentColors[0];
            bool gls = _glassEnabled;
            int fr = _glassFrost;
            Task.Run(() =>
            {
                string req = string.Format("{{\"cmd\":\"save_recent\",\"color\":{0},\"glass\":{1},\"transparency\":{2},\"blur\":{3}}}",
                    JsonEsc(hx), gls ? "true" : "false", 100 - fr, fr);
                if (!SendWorkerCommand(req))
                {
                    string engEsc = PySingleQuoteEsc(System.IO.Path.Combine(_rootDir, "engine"));
                    string py = "import sys; sys.path.insert(0, '" + engEsc + "'); from state import add_recent_color; from palette import get_color; from generate_icons import ensure_color_assets; add_recent_color('" + hx + "', 4, glass=" + (gls ? "True" : "False") + "); ensure_color_assets(get_color('" + hx + "'), glass=" + (gls ? "True" : "False") + ", glass_blur=" + fr + ", need_open_layers=False)";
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
                _inModalDialog = true;
                try
                {
                    using (var dlg = new System.Windows.Forms.FolderBrowserDialog())
                    {
                        dlg.Description = "Choose a folder to apply this color to (or right-click any folder in File Explorer)";
                        if (dlg.ShowDialog() == System.Windows.Forms.DialogResult.OK && Directory.Exists(dlg.SelectedPath))
                        {
                            _targetFolders.Add(System.IO.Path.GetFullPath(dlg.SelectedPath));
                            string disp = GetFolderDisplayName();
                            _folderTitle.Text = disp;
                            if (_previewFolderName != null) _previewFolderName.Text = disp;
                            RunActionStayOpen("apply", hex, "\u2713 Applied");
                            return;
                        }
                    }
                }
                finally { _inModalDialog = false; }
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
            if (IsActive && Keyboard.FocusedElement == null) Focus();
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

        // --- Lightweight Order-Independent JSON Parser ---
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
                _i++;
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
                _i++;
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

        // --- WinUI 3 Controls ---
        private Button MakeWinUIButton(string text, bool primary, Action onClick, double height = 32, double fontSize = 12.5, double radius = 6)
        {
            var bgNormal = primary ? _theme.AccentBrush : _theme.ControlBg;
            var bgHover = primary ? _theme.AccentHoverBrush : _theme.ControlHoverBg;
            var btn = new Button
            {
                Content = text,
                Background = bgNormal,
                Foreground = primary ? _theme.AccentTextBrush : _theme.TextPrimary,
                BorderBrush = _theme.BorderSubtle,
                BorderThickness = new Thickness(primary ? 0 : 1),
                Height = height,
                FontSize = fontSize,
                FontWeight = FontWeights.SemiBold,
                Cursor = Cursors.Hand
            };
            var tpl = new ControlTemplate(typeof(Button));
            var border = new FrameworkElementFactory(typeof(Border));
            border.SetValue(Border.CornerRadiusProperty, new CornerRadius(radius));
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

        private Border MakeSegmentedPill(string leftText, string rightText, bool initialRight, out Action<bool> setRight, Action<bool> onChanged)
        {
            bool curRight = initialRight;
            var outer = new Border
            {
                Background = _theme.PillTrackBg,
                BorderBrush = _theme.BorderSubtle,
                BorderThickness = new Thickness(1),
                CornerRadius = new CornerRadius(7),
                Padding = new Thickness(2.5),
                Height = 30
            };
            var grid = new Grid();
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });

            var bLeft = new Border { CornerRadius = new CornerRadius(5), Cursor = Cursors.Hand };
            var lblLeft = new TextBlock { Text = leftText, FontSize = 11.5, FontWeight = FontWeights.SemiBold, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center };
            bLeft.Child = lblLeft;
            Grid.SetColumn(bLeft, 0);

            var bRight = new Border { CornerRadius = new CornerRadius(5), Cursor = Cursors.Hand };
            var lblRight = new TextBlock { Text = rightText, FontSize = 11.5, FontWeight = FontWeights.SemiBold, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center };
            bRight.Child = lblRight;
            Grid.SetColumn(bRight, 1);

            grid.Children.Add(bLeft);
            grid.Children.Add(bRight);
            outer.Child = grid;

            Action<bool> applyVisual = isRight =>
            {
                curRight = isRight;
                bLeft.Background = isRight ? Brushes.Transparent : _theme.PillActiveBg;
                lblLeft.Foreground = isRight ? _theme.TextSecondary : _theme.TextPrimary;
                bRight.Background = isRight ? _theme.PillActiveBg : Brushes.Transparent;
                lblRight.Foreground = isRight ? _theme.TextPrimary : _theme.TextSecondary;
            };
            applyVisual(initialRight);
            setRight = applyVisual;

            bLeft.MouseEnter += (s, e) => { if (curRight) bLeft.Background = _theme.PillHoverBg; };
            bLeft.MouseLeave += (s, e) => { if (curRight) bLeft.Background = Brushes.Transparent; };
            bRight.MouseEnter += (s, e) => { if (!curRight) bRight.Background = _theme.PillHoverBg; };
            bRight.MouseLeave += (s, e) => { if (!curRight) bRight.Background = Brushes.Transparent; };

            bLeft.MouseLeftButtonUp += (s, e) => { if (!curRight) return; applyVisual(false); onChanged(false); };
            bRight.MouseLeftButtonUp += (s, e) => { if (curRight) return; applyVisual(true); onChanged(true); };
            return outer;
        }

        private UIElement MakeGlassSliderRow(string label, int initialVal, bool initialEnabled, out Action<bool> setEnabled, Action<int> onChanged)
        {
            int curIdx = GlassLevelIndex(initialVal);
            bool isEnabled = initialEnabled;
            var container = new StackPanel();
            var top = new DockPanel { Margin = new Thickness(0, 0, 0, 3) };
            var valLbl = new TextBlock
            {
                Text = GlassLevels[curIdx] + "%",
                Foreground = _theme.AccentBrush,
                FontSize = 11,
                FontWeight = FontWeights.SemiBold,
                FontFamily = new FontFamily("Cascadia Mono, Consolas, Segoe UI"),
                VerticalAlignment = VerticalAlignment.Center
            };
            DockPanel.SetDock(valLbl, Dock.Right);
            top.Children.Add(valLbl);
            var titleLbl = new TextBlock
            {
                Text = label,
                Foreground = _theme.TextSecondary,
                FontSize = 11.5,
                VerticalAlignment = VerticalAlignment.Center
            };
            top.Children.Add(titleLbl);
            container.Children.Add(top);

            var trackGrid = new Grid { Height = 24, Background = Brushes.Transparent, Cursor = Cursors.Hand };
            var bgTrack = new Border
            {
                Height = 4,
                CornerRadius = new CornerRadius(2),
                Background = _theme.BorderStrong,
                VerticalAlignment = VerticalAlignment.Center,
                Margin = new Thickness(8, 0, 8, 0),
                IsHitTestVisible = false
            };
            var fillTrack = new Border
            {
                Height = 4,
                CornerRadius = new CornerRadius(2),
                Background = _theme.AccentBrush,
                HorizontalAlignment = HorizontalAlignment.Left,
                VerticalAlignment = VerticalAlignment.Center,
                Margin = new Thickness(8, 0, 8, 0),
                IsHitTestVisible = false
            };

            var dotsCanvas = new Canvas { Background = Brushes.Transparent, IsHitTestVisible = false };
            var dots = new Ellipse[GlassLevels.Length];
            var dotOff = ColorMath.FrozenSolid(_theme.Dark ? Color.FromArgb(0x55, 0xFF, 0xFF, 0xFF) : Color.FromArgb(0x45, 0x00, 0x00, 0x00));
            var dotOn = ColorMath.FrozenSolid(_theme.Dark ? Color.FromArgb(0xCC, 0xFF, 0xFF, 0xFF) : Color.FromArgb(0xBB, 0xFF, 0xFF, 0xFF));
            var disabledGray = ColorMath.FrozenSolid(_theme.Dark ? Color.FromRgb(0x6E, 0x6E, 0x76) : Color.FromRgb(0x9E, 0xA2, 0xAA));
            for (int i = 0; i < GlassLevels.Length; i++)
            {
                dots[i] = new Ellipse { Width = 3.5, Height = 3.5, Fill = dotOff };
                dotsCanvas.Children.Add(dots[i]);
            }

            var thumbOuter = new Grid
            {
                Width = 17,
                Height = 17,
                IsHitTestVisible = false,
                Effect = new DropShadowEffect { BlurRadius = 5, ShadowDepth = 1, Opacity = 0.45, Color = Colors.Black }
            };
            var thumbRing = new Ellipse
            {
                Width = 17,
                Height = 17,
                Fill = ColorMath.FrozenSolid(_theme.Dark ? Color.FromRgb(0x3D, 0x3D, 0x42) : Colors.White),
                Stroke = _theme.BorderStrong,
                StrokeThickness = 1
            };
            var thumbCore = new Ellipse { Width = 9.5, Height = 9.5, Fill = _theme.AccentBrush };
            thumbOuter.Children.Add(thumbRing);
            thumbOuter.Children.Add(thumbCore);
            dotsCanvas.Children.Add(thumbOuter);

            trackGrid.Children.Add(bgTrack);
            trackGrid.Children.Add(fillTrack);
            trackGrid.Children.Add(dotsCanvas);

            bool dragging = false;
            Action updateVisual = () =>
            {
                valLbl.Foreground = isEnabled ? _theme.AccentBrush : disabledGray;
                titleLbl.Foreground = isEnabled ? _theme.TextSecondary : disabledGray;
                fillTrack.Background = isEnabled ? _theme.AccentBrush : disabledGray;
                thumbCore.Fill = isEnabled ? _theme.AccentBrush : disabledGray;
                container.Opacity = isEnabled ? 1.0 : 0.46;
                trackGrid.IsEnabled = isEnabled;
                trackGrid.Cursor = isEnabled ? Cursors.Hand : Cursors.Arrow;

                double w = trackGrid.ActualWidth, h = trackGrid.ActualHeight;
                if (w <= 18) return;
                double pad = 9.0, usable = w - pad * 2.0;
                double frac = curIdx / (double)(GlassLevels.Length - 1);
                fillTrack.Width = Math.Max(0, frac * usable);
                for (int i = 0; i < GlassLevels.Length; i++)
                {
                    double cx = pad + (i / (double)(GlassLevels.Length - 1)) * usable;
                    dots[i].Fill = (isEnabled && i < curIdx) ? dotOn : dotOff;
                    dots[i].Visibility = (i == curIdx) ? Visibility.Hidden : Visibility.Visible;
                    Canvas.SetLeft(dots[i], cx - dots[i].Width / 2.0);
                    Canvas.SetTop(dots[i], (h - dots[i].Height) / 2.0);
                }
                Canvas.SetLeft(thumbOuter, pad + frac * usable - thumbOuter.Width / 2.0);
                Canvas.SetTop(thumbOuter, (h - thumbOuter.Height) / 2.0);
                valLbl.Text = GlassLevels[curIdx] + "%";
            };

            setEnabled = en =>
            {
                isEnabled = en;
                if (!en && dragging) { dragging = false; trackGrid.ReleaseMouseCapture(); }
                thumbCore.Width = 9.5; thumbCore.Height = 9.5;
                updateVisual();
            };

            Action<Point> applyPt = pt =>
            {
                if (!isEnabled) return;
                double w = Math.Max(18.0, trackGrid.ActualWidth);
                double pad = 9.0, usable = Math.Max(1.0, w - pad * 2.0);
                double f = Math.Max(0.0, Math.Min(1.0, (pt.X - pad) / usable));
                int nIdx = (int)Math.Round(f * (GlassLevels.Length - 1));
                if (nIdx != curIdx)
                {
                    curIdx = nIdx;
                    updateVisual();
                    onChanged(GlassLevels[curIdx]);
                }
            };

            trackGrid.MouseEnter += (s, e) => { if (isEnabled) { thumbCore.Width = 11.5; thumbCore.Height = 11.5; } };
            trackGrid.MouseLeave += (s, e) => { if (!dragging) { thumbCore.Width = 9.5; thumbCore.Height = 9.5; } };
            trackGrid.SizeChanged += (s, e) => updateVisual();
            trackGrid.MouseLeftButtonDown += (s, e) => { if (!isEnabled) return; dragging = true; thumbCore.Width = 8.5; thumbCore.Height = 8.5; trackGrid.CaptureMouse(); applyPt(e.GetPosition(trackGrid)); };
            trackGrid.MouseMove += (s, e) => { if (dragging && isEnabled) applyPt(e.GetPosition(trackGrid)); };
            trackGrid.MouseLeftButtonUp += (s, e) => { dragging = false; thumbCore.Width = 9.5; thumbCore.Height = 9.5; trackGrid.ReleaseMouseCapture(); };
            trackGrid.LostMouseCapture += (s, e) => { dragging = false; thumbCore.Width = 9.5; thumbCore.Height = 9.5; };

            container.Children.Add(trackGrid);
            updateVisual();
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
        private const uint DESKTOP_APP_BREAKAWAY_FLAGS = 0x01 | 0x04;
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
                // FullName format: AtomicLab.FolderColor_2.0.0.0_x64__hs7c4qdfra7z2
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
        private readonly WinUITheme _theme;

        private CheckBox _cbClassic;
        private CheckBox _cbStartup;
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
        private bool _isClosing = false;

        public ControlCenterWindow()
        {
            _pkgRoot = StoreRuntimeStager.FindPackageRoot();
            _isStore = StoreRuntimeStager.IsWindowsAppsPath(_pkgRoot);
            _dataDir = StoreRuntimeStager.GetDataDir(_pkgRoot);
            _dark = NativeWin11.IsWindowsDarkMode();
            _theme = new WinUITheme(_dark);

            Title = "Folder Color";
            Width = 510;
            SizeToContent = SizeToContent.Height;
            ResizeMode = ResizeMode.NoResize;
            WindowStyle = WindowStyle.None;
            AllowsTransparency = true;
            WindowStartupLocation = WindowStartupLocation.CenterScreen;
            ShowInTaskbar = true;
            Background = Brushes.Transparent;
            FontFamily = new FontFamily("Segoe UI Variable Text, Segoe UI");
            UseLayoutRounding = true;
            TextOptions.SetTextFormattingMode(this, TextFormattingMode.Display);

            BuildUi();
            SourceInitialized += (s, e) =>
            {
                NativeWin11.ApplyWin11Acrylic(this, _dark, 50);
                var src = HwndSource.FromHwnd(new WindowInteropHelper(this).Handle);
                if (src != null)
                {
                    src.AddHook((IntPtr hwnd, int msg, IntPtr wParam, IntPtr lParam, ref bool handled) =>
                    {
                        if (msg == 0x0100 && wParam.ToInt32() == 0x1B) // WM_KEYDOWN + VK_ESCAPE
                        {
                            SafeClose();
                            handled = true;
                        }
                        return IntPtr.Zero;
                    });
                }
            };
            Loaded += (s, e) => { BeginBootstrap(); Keyboard.Focus(this); };
            Closing += (s, e) => { _isClosing = true; };
            NativeWin11.AttachSmoothDrag(this);
            PreviewKeyDown += (s, e) => { if (e.Key == Key.Escape) { SafeClose(); e.Handled = true; } };
        }

        private void SafeClose()
        {
            if (_isClosing) return;
            _isClosing = true;
            try { Close(); } catch { }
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
                Fill = ColorMath.FrozenSolid(Color.FromRgb(0x86, 0x58, 0xC4)),
                RenderTransform = new ScaleTransform(sx, sy)
            });
            c.Children.Add(new System.Windows.Shapes.Path
            {
                Data = Geometry.Parse("M 6,18 L 36,18 C 41,18 43,12 48,12 L 94,12 C 97.5,12 100,14.5 100,18 L 100,73 C 100,76.5 97.5,79 94,79 L 6,79 C 2.5,79 0,76.5 0,73 L 0,24 C 0,20.5 2.5,18 6,18 Z"),
                Fill = ColorMath.Frozen(new LinearGradientBrush(Color.FromRgb(0xBD, 0x7A, 0xE4), Color.FromRgb(0x8C, 0x54, 0xCC), 90)),
                RenderTransform = new ScaleTransform(sx, sy)
            });
            return c;
        }

        private Border MakeCard()
        {
            return new Border
            {
                Background = _theme.CardBg,
                BorderBrush = _theme.BorderSubtle,
                BorderThickness = new Thickness(1),
                CornerRadius = new CornerRadius(8),
                Padding = new Thickness(14, 11, 14, 11),
                Margin = new Thickness(0, 0, 0, 10)
            };
        }

        private Button MakeBtn(string text, bool primary, Action onClick)
        {
            var bgNormal = primary ? _theme.AccentBrush : _theme.ControlBg;
            var bgHover = primary ? _theme.AccentHoverBrush : _theme.ControlHoverBg;
            var btn = new Button
            {
                Content = text,
                Background = bgNormal,
                Foreground = primary ? _theme.AccentTextBrush : _theme.TextPrimary,
                BorderBrush = _theme.BorderSubtle,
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
            btn.MouseEnter += (s, e) => btn.Background = bgHover;
            btn.MouseLeave += (s, e) => btn.Background = bgNormal;
            btn.Click += (s, e) => onClick();
            return btn;
        }

        private void BuildUi()
        {
            var root = new Border { Background = Brushes.Transparent, Padding = new Thickness(22, 18, 22, 18) };
            var stack = new StackPanel();

            // Header
            var hdr = new DockPanel { Margin = new Thickness(0, 0, 0, 14), Background = Brushes.Transparent };

            var xBtn = MakeBtn("\u2715", false, SafeClose);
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
                Foreground = _theme.TextPrimary,
                FontSize = 18,
                FontWeight = FontWeights.SemiBold
            });
            titleStack.Children.Add(new TextBlock
            {
                Text = _isStore
                    ? "Version 2.0.0  \u2022  Microsoft Store Edition"
                    : "Version 2.0.0  \u2022  Settings & Quick Actions",
                Foreground = _theme.TextSecondary,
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
                Foreground = _theme.TextPrimary,
                FontSize = 12.5,
                FontWeight = FontWeights.SemiBold,
                Margin = new Thickness(0, 0, 0, 10)
            });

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
                Foreground = _theme.TextPrimary,
                FontSize = 12
            });
            var modernBadge = new TextBlock
            {
                Text = _isStore
                    ? "\u2713 Registered automatically by Microsoft Store (click Restart Explorer if not visible yet)"
                    : "\u2713 Installed (appears directly on right-click in Windows 11)",
                Foreground = ColorMath.FrozenSolid(Color.FromRgb(0x4C, 0xB8, 0x6A)),
                FontSize = 11,
                TextWrapping = TextWrapping.Wrap,
                Margin = new Thickness(0, 2, 0, 0)
            };
            modText.Children.Add(modernBadge);
            modRow.Children.Add(modText);
            menuStack.Children.Add(modRow);

            _cbClassic = new CheckBox
            {
                Content = new TextBlock
                {
                    Text = "Classic Right-Click Menu (Windows 10 & Shift + Right-Click)",
                    Foreground = _theme.TextPrimary,
                    FontSize = 12,
                    TextWrapping = TextWrapping.Wrap
                },
                IsChecked = IsClassicMenuInstalled(),
                Margin = new Thickness(0, 0, 0, 8),
                VerticalContentAlignment = VerticalAlignment.Center,
                Cursor = Cursors.Hand
            };
            menuStack.Children.Add(_cbClassic);

            _cbStartup = new CheckBox
            {
                Content = new TextBlock
                {
                    Text = "Start Dynamic Thumbnail Watcher at Windows login (optional \u2014 auto-starts on demand)",
                    Foreground = _theme.TextPrimary,
                    FontSize = 12,
                    TextWrapping = TextWrapping.Wrap
                },
                IsChecked = IsStartupEnabled(),
                Margin = new Thickness(0, 0, 0, 10),
                VerticalContentAlignment = VerticalAlignment.Center,
                Cursor = Cursors.Hand
            };
            menuStack.Children.Add(_cbStartup);

            var watchRow = new DockPanel();
            _watcherToggleBtn = MakeBtn("Start Watcher", false, ToggleWatcher);
            _watcherToggleBtn.Height = 28;
            _watcherToggleBtn.MinWidth = 104;
            _watcherToggleBtn.FontSize = 11.4;
            DockPanel.SetDock(_watcherToggleBtn, Dock.Right);
            watchRow.Children.Add(_watcherToggleBtn);

            _watcherStatusLbl = new TextBlock
            {
                Foreground = _theme.TextSecondary,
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
                Foreground = _theme.TextPrimary,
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
                Foreground = _theme.TextSecondary,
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
                Foreground = _theme.AccentBrush,
                Background = _theme.BorderSubtle,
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

            var closeBtn = MakeBtn("Close", false, SafeClose);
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
                ? ColorMath.FrozenSolid(Color.FromRgb(0x4C, 0xB8, 0x6A))
                : _theme.TextSecondary;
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
                string eng = System.IO.Path.Combine(ExecRoot, "engine").Replace("\\", "\\\\").Replace("'", "\\'");
                string code = "import sys; sys.path.insert(0, '" + eng + "'); from state import list_folder_entries; from compositor import clear_folder_color; [clear_folder_color(e['path']) for e in list_folder_entries()]";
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
