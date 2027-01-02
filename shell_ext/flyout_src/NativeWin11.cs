// Folder Color v2.4.0.0 — Production (Win32 Acrylic, Smooth 1:1 Drag & Multi-Monitor Helpers)
// Native Win32 Acrylic, Smooth 1:1 Drag, Multi-Monitor Clamp, Theme/Accent Detection

using System;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using Microsoft.Win32;

namespace FolderColor.Flyout.V1
{
    internal static class NativeWin11
    {
        public const int DWMWA_USE_IMMERSIVE_DARK_MODE = 20;
        public const int DWMWA_WINDOW_CORNER_PREFERENCE = 33;
        public const int DWMWCP_ROUND = 2;

        private const int WCA_ACCENT_POLICY = 19;
        private const int ACCENT_ENABLE_ACRYLICBLURBEHIND = 4;

        public const uint SWP_NOSIZE = 0x0001;
        public const uint SWP_NOMOVE = 0x0002;
        public const uint SWP_NOZORDER = 0x0004;
        public const uint SWP_NOACTIVATE = 0x0010;
        public const uint SWP_SHOWWINDOW = 0x0040;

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

        public static POINT GetCursorScreenPoint()
        {
            POINT pt;
            GetCursorPos(out pt);
            return pt;
        }

        [DllImport("user32.dll")]
        public static extern bool GetWindowRect(IntPtr hWnd, out RECT lpRect);

        [DllImport("user32.dll", SetLastError = true)]
        public static extern bool SetWindowPos(IntPtr hWnd, IntPtr hWndInsertAfter, int X, int Y, int cx, int cy, uint uFlags);

        [DllImport("user32.dll")]
        public static extern bool SetForegroundWindow(IntPtr hWnd);

        [DllImport("user32.dll")]
        public static extern IntPtr MonitorFromPoint(POINT pt, uint dwFlags);

        [DllImport("user32.dll", CharSet = CharSet.Unicode)]
        public static extern bool GetMonitorInfoW(IntPtr hMonitor, ref MONITORINFO lpmi);

        [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        public static extern IntPtr OpenMutex(uint dwDesiredAccess, bool bInheritHandle, string lpName);

        [DllImport("kernel32.dll", SetLastError = true)]
        public static extern bool CloseHandle(IntPtr hObject);

        [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        public static extern bool MoveFileExW(string lpExistingFileName, string lpNewFileName, uint dwFlags);

        public const uint MOVEFILE_REPLACE_EXISTING = 0x1;
        public const uint MOVEFILE_WRITE_THROUGH = 0x8;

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

        public static void AttachSmoothDrag(Window window, Action onDragStart = null, double maxHeaderHeightDip = 46.0)
        {
            bool dragging = false;
            POINT startCursor = new POINT();
            int startWinX = 0, startWinY = 0;

            window.PreviewMouseLeftButtonDown += (s, e) =>
            {
                if (e.ButtonState != MouseButtonState.Pressed) return;
                if (maxHeaderHeightDip > 0.0 && e.GetPosition(window).Y > maxHeaderHeightDip) return;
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
                rootBorder.Background = ColorMath.FrozenSolid(ok
                    ? Color.FromArgb(1, 0, 0, 0)
                    : (darkMode ? Color.FromArgb(0xF0, 0x20, 0x20, 0x24) : Color.FromArgb(0xF5, 0xF4, 0xF6, 0xFA)));
                rootBorder.CornerRadius = new CornerRadius(FlyoutTokens.CornerRadiusPx);
                rootBorder.BorderBrush = ColorMath.FrozenSolid(darkMode
                    ? Color.FromArgb(0x28, 0xFF, 0xFF, 0xFF)
                    : Color.FromArgb(0x22, 0x00, 0x00, 0x00));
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
}
