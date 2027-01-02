// Standalone Uninstaller for Folder Color
// Registered in HKCU\...\Uninstall\FluentDynamicFolderIcons so Windows Settings -> Installed Apps works cleanly.
// Shows a native Windows 11 Acrylic dialog letting the user choose whether to:
//   1) Retain all folder colors while uninstalling (keeps only icons/, cache/, config.json), OR
//   2) Reset all tracked folders back to default Windows yellow icons and remove everything.

using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Shapes;
using System.Windows.Shell;
using Microsoft.Win32;

[assembly: AssemblyTitle("Folder Color")]
[assembly: AssemblyDescription("Folder Color Uninstaller")]
[assembly: AssemblyProduct("Folder Color")]
[assembly: AssemblyCompany("Atomic Lab")]
[assembly: AssemblyVersion("2.4.0.0")]
[assembly: AssemblyFileVersion("2.4.0.0")]

namespace FluentFolderIconsUninstall
{
    internal static class Win11Theme
    {
        private const int DWMWA_USE_IMMERSIVE_DARK_MODE = 20;
        private const int DWMWA_WINDOW_CORNER_PREFERENCE = 33;
        private const int DWMWA_SYSTEMBACKDROP_TYPE = 38;
        private const int GWL_STYLE = -16;
        private const int WS_CAPTION = 0x00C00000;
        private const int WS_SYSMENU = 0x00080000;
        private const int WS_THICKFRAME = 0x00040000;
        private const uint SWP_NOSIZE = 0x0001;
        private const uint SWP_NOMOVE = 0x0002;
        private const uint SWP_NOZORDER = 0x0004;
        private const uint SWP_FRAMECHANGED = 0x0020;

        [StructLayout(LayoutKind.Sequential)]
        private struct MARGINS { public int Left, Right, Top, Bottom; }

        [DllImport("dwmapi.dll")]
        private static extern int DwmSetWindowAttribute(IntPtr hwnd, int attr, ref int val, int size);

        [DllImport("dwmapi.dll")]
        private static extern int DwmExtendFrameIntoClientArea(IntPtr hwnd, ref MARGINS m);

        [DllImport("user32.dll")]
        private static extern int GetWindowLong(IntPtr hWnd, int nIndex);

        [DllImport("user32.dll")]
        private static extern int SetWindowLong(IntPtr hWnd, int nIndex, int dwNewLong);

        [DllImport("user32.dll")]
        private static extern bool SetWindowPos(IntPtr hWnd, IntPtr hWndInsertAfter, int X, int Y, int cx, int cy, uint uFlags);

        public static bool IsDarkMode()
        {
            try
            {
                using (var k = Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\Windows\CurrentVersion\Themes\Personalize"))
                {
                    if (k != null)
                    {
                        object v = k.GetValue("AppsUseLightTheme");
                        if (v is int && (int)v == 0) return true;
                    }
                }
            }
            catch { }
            return false;
        }

        public static void ApplyBackdrop(Window w, bool dark)
        {
            try
            {
                IntPtr hwnd = new WindowInteropHelper(w).Handle;
                if (hwnd == IntPtr.Zero) return;
                int style = GetWindowLong(hwnd, GWL_STYLE);
                style &= ~(WS_CAPTION | WS_SYSMENU | WS_THICKFRAME);
                SetWindowLong(hwnd, GWL_STYLE, style);
                SetWindowPos(hwnd, IntPtr.Zero, 0, 0, 0, 0, SWP_NOMOVE | SWP_NOSIZE | SWP_NOZORDER | SWP_FRAMECHANGED);

                var m = new MARGINS { Left = -1, Right = -1, Top = -1, Bottom = -1 };
                DwmExtendFrameIntoClientArea(hwnd, ref m);
                int dk = dark ? 1 : 0;
                DwmSetWindowAttribute(hwnd, DWMWA_USE_IMMERSIVE_DARK_MODE, ref dk, sizeof(int));
                int corner = 2; // DWMWCP_ROUND
                DwmSetWindowAttribute(hwnd, DWMWA_WINDOW_CORNER_PREFERENCE, ref corner, sizeof(int));
                int backdrop = 3; // DWMSBT_TRANSIENTWINDOW (Acrylic)
                DwmSetWindowAttribute(hwnd, DWMWA_SYSTEMBACKDROP_TYPE, ref backdrop, sizeof(int));
            }
            catch { }
        }
    }

    internal sealed class UninstallChoiceDialog : Window
    {
        public bool Confirmed { get; private set; }
        public bool KeepColors { get; private set; }

        private readonly bool _dark;
        private readonly SolidColorBrush _bgTint;
        private readonly SolidColorBrush _cardBg;
        private readonly SolidColorBrush _borderBrush;
        private readonly SolidColorBrush _textPrimary;
        private readonly SolidColorBrush _textSecondary;
        private readonly SolidColorBrush _accentBrush;

        private RadioButton _rbKeep;
        private RadioButton _rbReset;
        private Border _cardKeep;
        private Border _cardReset;

        public UninstallChoiceDialog()
        {
            KeepColors = true;
            _dark = Win11Theme.IsDarkMode();
            _bgTint = new SolidColorBrush(_dark ? Color.FromArgb(0xC2, 0x18, 0x18, 0x1A) : Color.FromArgb(0xD4, 0xF5, 0xF5, 0xF8));
            _cardBg = new SolidColorBrush(_dark ? Color.FromArgb(0x7C, 0x2A, 0x2A, 0x2E) : Color.FromArgb(0xE0, 0xFF, 0xFF, 0xFF));
            _borderBrush = new SolidColorBrush(_dark ? Color.FromArgb(0x2E, 0xFF, 0xFF, 0xFF) : Color.FromArgb(0x24, 0x00, 0x00, 0x00));
            _textPrimary = new SolidColorBrush(_dark ? Color.FromRgb(0xF5, 0xF5, 0xF7) : Color.FromRgb(0x18, 0x18, 0x1B));
            _textSecondary = new SolidColorBrush(_dark ? Color.FromRgb(0xB4, 0xB4, 0xBC) : Color.FromRgb(0x55, 0x55, 0x60));
            _accentBrush = new SolidColorBrush(Color.FromRgb(0xA5, 0x69, 0xD7));

            Title = "Uninstall Folder Color";
            Width = 480;
            SizeToContent = SizeToContent.Height;
            ResizeMode = ResizeMode.NoResize;
            WindowStyle = WindowStyle.SingleBorderWindow;
            WindowStartupLocation = WindowStartupLocation.CenterScreen;
            Background = Brushes.Transparent;
            FontFamily = new FontFamily("Segoe UI Variable Text, Segoe UI");
            UseLayoutRounding = true;
            Topmost = true;

            var chrome = new WindowChrome
            {
                CaptionHeight = 0,
                GlassFrameThickness = new Thickness(-1),
                CornerRadius = new CornerRadius(10),
                ResizeBorderThickness = new Thickness(0),
                UseAeroCaptionButtons = false
            };
            WindowChrome.SetWindowChrome(this, chrome);

            BuildUi();
            SourceInitialized += (s, e) => Win11Theme.ApplyBackdrop(this, _dark);
        }

        private Canvas BuildBadge()
        {
            var c = new Canvas { Width = 38, Height = 30 };
            double sx = 38.0 / 100.0, sy = 30.0 / 79.0;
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

        private void UpdateCardHighlights()
        {
            bool keep = (_rbKeep.IsChecked == true);
            KeepColors = keep;
            _cardKeep.BorderBrush = keep ? _accentBrush : _borderBrush;
            _cardKeep.BorderThickness = new Thickness(keep ? 1.5 : 1);
            _cardReset.BorderBrush = !keep ? _accentBrush : _borderBrush;
            _cardReset.BorderThickness = new Thickness(!keep ? 1.5 : 1);
        }

        private Border MakeOptionCard(RadioButton rb, string title, string subtitle)
        {
            var inner = new StackPanel();
            rb.Content = new TextBlock
            {
                Text = title,
                Foreground = _textPrimary,
                FontSize = 12.8,
                FontWeight = FontWeights.SemiBold,
                TextWrapping = TextWrapping.Wrap
            };
            rb.VerticalContentAlignment = VerticalAlignment.Center;
            inner.Children.Add(rb);
            inner.Children.Add(new TextBlock
            {
                Text = subtitle,
                Foreground = _textSecondary,
                FontSize = 11.4,
                TextWrapping = TextWrapping.Wrap,
                Margin = new Thickness(22, 4, 4, 0)
            });

            var card = new Border
            {
                Background = _cardBg,
                BorderBrush = _borderBrush,
                BorderThickness = new Thickness(1),
                CornerRadius = new CornerRadius(8),
                Padding = new Thickness(12, 11, 12, 11),
                Margin = new Thickness(0, 0, 0, 10),
                Cursor = Cursors.Hand,
                Child = inner
            };
            card.MouseLeftButtonUp += (s, e) =>
            {
                rb.IsChecked = true;
                UpdateCardHighlights();
            };
            rb.Checked += (s, e) => UpdateCardHighlights();
            return card;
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
                FontSize = 12.5,
                FontWeight = FontWeights.SemiBold,
                Cursor = Cursors.Hand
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
            var root = new Border { Background = _bgTint, Padding = new Thickness(20, 18, 20, 18) };
            var stack = new StackPanel();

            var hdr = new DockPanel { Margin = new Thickness(0, 0, 0, 14), Background = Brushes.Transparent };
            hdr.MouseLeftButtonDown += (s, e) => { if (e.ButtonState == MouseButtonState.Pressed) DragMove(); };

            var xBtn = MakeBtn("\u2715", false, () => { Confirmed = false; Close(); });
            xBtn.Width = 28;
            xBtn.Height = 28;
            xBtn.FontSize = 11;
            DockPanel.SetDock(xBtn, Dock.Right);
            hdr.Children.Add(xBtn);

            var badge = BuildBadge();
            badge.Margin = new Thickness(0, 0, 12, 0);
            DockPanel.SetDock(badge, Dock.Left);
            hdr.Children.Add(badge);

            var titleStack = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
            titleStack.Children.Add(new TextBlock
            {
                Text = "Uninstall Folder Color",
                Foreground = _textPrimary,
                FontSize = 16.5,
                FontWeight = FontWeights.SemiBold
            });
            titleStack.Children.Add(new TextBlock
            {
                Text = "What would you like to do with your colored folders?",
                Foreground = _textSecondary,
                FontSize = 11.5,
                Margin = new Thickness(0, 2, 0, 0)
            });
            hdr.Children.Add(titleStack);
            stack.Children.Add(hdr);

            _rbKeep = new RadioButton { GroupName = "UninstallColors", IsChecked = true };
            _rbReset = new RadioButton { GroupName = "UninstallColors", IsChecked = false };

            _cardKeep = MakeOptionCard(
                _rbKeep,
                "Retain all folder colors while uninstalling",
                "Keep all custom colors, thumbnails, and glass folder icons after Folder Color is removed. All app files and right-click menus are uninstalled.");

            _cardReset = MakeOptionCard(
                _rbReset,
                "Don't retain folder colors (reset all folders to default)",
                "Restore every colored folder back to the original Windows yellow folder icon and completely remove all icon files and app data.");

            stack.Children.Add(_cardKeep);
            stack.Children.Add(_cardReset);
            UpdateCardHighlights();

            var btnRow = new DockPanel { Margin = new Thickness(0, 6, 0, 0) };
            var uninstBtn = MakeBtn("Uninstall", true, () => { Confirmed = true; KeepColors = (_rbKeep.IsChecked == true); Close(); });
            uninstBtn.Height = 34;
            uninstBtn.MinWidth = 116;
            uninstBtn.Padding = new Thickness(16, 0, 16, 0);
            DockPanel.SetDock(uninstBtn, Dock.Right);
            btnRow.Children.Add(uninstBtn);

            var cancelBtn = MakeBtn("Cancel", false, () => { Confirmed = false; Close(); });
            cancelBtn.Height = 34;
            cancelBtn.MinWidth = 86;
            cancelBtn.Margin = new Thickness(0, 0, 8, 0);
            DockPanel.SetDock(cancelBtn, Dock.Right);
            btnRow.Children.Add(cancelBtn);

            stack.Children.Add(btnRow);
            root.Child = stack;
            Content = root;
        }
    }

    public class Program
    {
        private const uint EVENT_MODIFY_STATE = 0x0002;
        private const uint SYNCHRONIZE = 0x00100000;
        private const uint FILE_ATTRIBUTE_HIDDEN = 0x02;
        private const uint FILE_ATTRIBUTE_SYSTEM = 0x04;
        private const uint FILE_ATTRIBUTE_NORMAL = 0x80;
        private const int SHCNE_ATTRIBUTES = 0x00000800;
        private const int SHCNE_UPDATEITEM = 0x00002000;
        private const uint SHCNF_PATHW = 0x0005;
        private const uint SHCNF_FLUSH = 0x1000;
        private const uint SHCNF_FLUSHNOWAIT = 0x2000;

        [DllImport("kernel32.dll", CharSet = CharSet.Unicode)]
        private static extern IntPtr OpenEvent(uint dwDesiredAccess, bool bInheritHandle, string lpName);

        [DllImport("kernel32.dll")]
        private static extern bool SetEvent(IntPtr hEvent);

        [DllImport("kernel32.dll", CharSet = CharSet.Unicode)]
        private static extern IntPtr OpenMutex(uint dwDesiredAccess, bool bInheritHandle, string lpName);

        [DllImport("kernel32.dll")]
        private static extern bool CloseHandle(IntPtr hObject);

        [DllImport("kernel32.dll", CharSet = CharSet.Unicode)]
        private static extern bool SetFileAttributesW(string lpFileName, uint dwFileAttributes);

        [DllImport("kernel32.dll", CharSet = CharSet.Unicode)]
        private static extern bool WritePrivateProfileStringW(string lpAppName, string lpKeyName, string lpString, string lpFileName);

        [DllImport("kernel32.dll", CharSet = CharSet.Unicode)]
        private static extern uint GetPrivateProfileSectionNamesW(char[] lpszReturnBuffer, uint nSize, string lpFileName);

        [DllImport("kernel32.dll", CharSet = CharSet.Unicode)]
        private static extern uint GetPrivateProfileSectionW(string lpAppName, char[] lpReturnedString, uint nSize, string lpFileName);

        [DllImport("shlwapi.dll", CharSet = CharSet.Unicode)]
        private static extern bool PathUnmakeSystemFolderW(string pszPath);

        [DllImport("shell32.dll", CharSet = CharSet.Unicode)]
        private static extern void SHChangeNotify(int wEventId, uint uFlags, string dwItem1, string dwItem2);

        private static bool IsWatcherRunning()
        {
            IntPtr h = OpenMutex(SYNCHRONIZE, false, @"Local\FluentFolderIconsWatcher_v1");
            if (h != IntPtr.Zero) { CloseHandle(h); return true; }
            return false;
        }

        private static void StopWatcher()
        {
            IntPtr ev = OpenEvent(EVENT_MODIFY_STATE, false, @"Local\FluentFolderIconsWatcherStop_v1");
            if (ev != IntPtr.Zero)
            {
                SetEvent(ev);
                CloseHandle(ev);
                for (int i = 0; i < 20 && IsWatcherRunning(); i++)
                    Thread.Sleep(150);
            }
        }

        private static void KillFlyoutProcesses()
        {
            try
            {
                foreach (var p in Process.GetProcessesByName("FluentColorFlyout"))
                {
                    try { p.Kill(); p.WaitForExit(1000); } catch { }
                }
            }
            catch { }
        }

        private static void DeleteRegTree(string subKey)
        {
            try { Registry.CurrentUser.DeleteSubKeyTree(subKey, false); } catch { }
        }

        private static string UnescapeJsonString(string s)
        {
            var sb = new StringBuilder(s.Length);
            for (int i = 0; i < s.Length; i++)
            {
                char c = s[i];
                if (c == '\\' && i + 1 < s.Length)
                {
                    char next = s[++i];
                    switch (next)
                    {
                        case '\\': sb.Append('\\'); break;
                        case '"': sb.Append('"'); break;
                        case '/': sb.Append('/'); break;
                        case 'b': sb.Append('\b'); break;
                        case 'f': sb.Append('\f'); break;
                        case 'n': sb.Append('\n'); break;
                        case 'r': sb.Append('\r'); break;
                        case 't': sb.Append('\t'); break;
                        case 'u':
                            if (i + 4 < s.Length)
                            {
                                string hex = s.Substring(i + 1, 4);
                                int code;
                                if (int.TryParse(hex, System.Globalization.NumberStyles.HexNumber, null, out code))
                                {
                                    sb.Append((char)code);
                                    i += 4;
                                }
                            }
                            break;
                        default: sb.Append(next); break;
                    }
                }
                else
                {
                    sb.Append(c);
                }
            }
            return sb.ToString();
        }

        private static void ResetFolderIconSafe(string folderPath)
        {
            if (string.IsNullOrWhiteSpace(folderPath) || !Directory.Exists(folderPath))
                return;

            string iniPath = System.IO.Path.Combine(folderPath, "desktop.ini");
            if (File.Exists(iniPath))
            {
                SetFileAttributesW(iniPath, FILE_ATTRIBUTE_NORMAL);
                WritePrivateProfileStringW(".ShellClassInfo", "IconResource", null, iniPath);
                WritePrivateProfileStringW(".ShellClassInfo", "IconFile", null, iniPath);
                WritePrivateProfileStringW(".ShellClassInfo", "IconIndex", null, iniPath);
                WritePrivateProfileStringW(".ShellClassInfo", "ConfirmFileOp", null, iniPath);
                WritePrivateProfileStringW(null, null, null, iniPath);

                bool hasOtherKeys = false;
                var secNames = new char[4096];
                uint secLen = GetPrivateProfileSectionNamesW(secNames, (uint)secNames.Length, iniPath);
                int idx = 0;
                while (idx < (int)secLen && secNames[idx] != '\0')
                {
                    int end = Array.IndexOf(secNames, '\0', idx);
                    if (end <= idx) break;
                    string sec = new string(secNames, idx, end - idx);
                    var kvBuf = new char[4096];
                    if (GetPrivateProfileSectionW(sec, kvBuf, (uint)kvBuf.Length, iniPath) > 0 && kvBuf[0] != '\0')
                    {
                        hasOtherKeys = true;
                        break;
                    }
                    idx = end + 1;
                }

                if (hasOtherKeys)
                {
                    SetFileAttributesW(iniPath, FILE_ATTRIBUTE_HIDDEN | FILE_ATTRIBUTE_SYSTEM);
                }
                else
                {
                    try { File.Delete(iniPath); } catch { }
                    PathUnmakeSystemFolderW(folderPath);
                }
            }
            else
            {
                PathUnmakeSystemFolderW(folderPath);
            }

            SHChangeNotify(SHCNE_ATTRIBUTES, SHCNF_PATHW | SHCNF_FLUSHNOWAIT, folderPath, null);
            SHChangeNotify(SHCNE_UPDATEITEM, SHCNF_PATHW | SHCNF_FLUSH, folderPath, null);
        }

        private static void ResetAllTrackedFolders(string installDir)
        {
            try
            {
                string cfgPath = System.IO.Path.Combine(installDir, "config.json");
                if (!File.Exists(cfgPath)) return;
                string json = File.ReadAllText(cfgPath, Encoding.UTF8);
                var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                foreach (Match m in Regex.Matches(json, "\"path\"\\s*:\\s*\"((?:[^\"\\\\]|\\\\.)*)\""))
                {
                    string folderPath = UnescapeJsonString(m.Groups[1].Value);
                    if (!string.IsNullOrWhiteSpace(folderPath) && seen.Add(folderPath))
                    {
                        try { ResetFolderIconSafe(folderPath); } catch { }
                    }
                }
            }
            catch { }
        }

        [STAThread]
        public static int Main(string[] args)
        {
            bool silent = false;
            bool skipRestart = false;
            bool keepColors = true;
            if (args != null)
            {
                foreach (string a in args)
                {
                    if (string.Equals(a, "--silent", StringComparison.OrdinalIgnoreCase) ||
                        string.Equals(a, "/S", StringComparison.OrdinalIgnoreCase))
                        silent = true;
                    else if (string.Equals(a, "--no-restart", StringComparison.OrdinalIgnoreCase))
                        skipRestart = true;
                    else if (string.Equals(a, "--reset-colors", StringComparison.OrdinalIgnoreCase))
                        keepColors = false;
                    else if (string.Equals(a, "--keep-colors", StringComparison.OrdinalIgnoreCase))
                        keepColors = true;
                }
            }

            if (!silent)
            {
                var app = new Application();
                app.ShutdownMode = ShutdownMode.OnMainWindowClose;
                var dlg = new UninstallChoiceDialog();
                app.Run(dlg);
                if (!dlg.Confirmed)
                    return 0;
                keepColors = dlg.KeepColors;
            }

            string installDir = AppDomain.CurrentDomain.BaseDirectory.TrimEnd('\\', '/');

            // 1. Stop background watcher & flyout
            StopWatcher();
            KillFlyoutProcesses();

            // 2. If user chose to reset all folder colors, restore every tracked folder first
            if (!keepColors)
            {
                ResetAllTrackedFolders(installDir);
            }

            // 3. Remove Startup entry
            try
            {
                using (var k = Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\Windows\CurrentVersion\Run", true))
                {
                    if (k != null) k.DeleteValue("FluentFolderIconsWatcher", false);
                }
            }
            catch { }

            // 4. Remove Classic HKCU right-click menu
            DeleteRegTree(@"Software\Classes\Directory\shell\FluentFolderColor");
            DeleteRegTree(@"Software\Classes\Directory\Background\shell\FluentFolderColor");

            // 5. Remove Windows 11 Modern Sparse MSIX package if present
            try
            {
                var psi = new ProcessStartInfo("powershell.exe",
                    "-NoProfile -ExecutionPolicy Bypass -Command \"Get-AppxPackage -Name 'FluentDynamicFolderIcons.ShellExt' -ErrorAction SilentlyContinue | Remove-AppxPackage -ErrorAction SilentlyContinue\"")
                {
                    UseShellExecute = false,
                    CreateNoWindow = true
                };
                using (var p = Process.Start(psi))
                {
                    if (p != null) p.WaitForExit(15000);
                }
            }
            catch { }

            // 6. Remove Windows Installed Apps registry entry
            DeleteRegTree(@"Software\Microsoft\Windows\CurrentVersion\Uninstall\FluentDynamicFolderIcons");

            // 7. Restart File Explorer so the menu cache is cleared & FluentFolderMenu.dll is unlocked
            if (!skipRestart)
            {
                try
                {
                    foreach (var exp in Process.GetProcessesByName("explorer"))
                    {
                        try { exp.Kill(); exp.WaitForExit(3000); } catch { }
                    }
                    Thread.Sleep(450);
                }
                catch { }

                try
                {
                    if (Process.GetProcessesByName("explorer").Length == 0)
                        Process.Start("explorer.exe");
                }
                catch { }
            }

            // Show completion message BEFORE scheduling self-delete so Uninstall.exe exits immediately
            if (!silent)
            {
                string doneMsg = keepColors
                    ? "Folder Color has been uninstalled cleanly.\n\nYour custom folder colors have been retained."
                    : "Folder Color has been uninstalled cleanly and all folder colors have been reset to default.";
                MessageBox.Show(
                    doneMsg,
                    "Uninstall Complete",
                    MessageBoxButton.OK,
                    MessageBoxImage.Information);
            }

            // 8. Schedule retry-safe cleanup right as Uninstall.exe exits
            if (Directory.Exists(installDir) &&
                File.Exists(System.IO.Path.Combine(installDir, "engine", "compositor.py")) &&
                File.Exists(System.IO.Path.Combine(installDir, "runtime", "pythonw.exe")) &&
                File.Exists(System.IO.Path.Combine(installDir, "Uninstall.exe")))
            {
                try
                {
                    string safeDir = installDir.Replace("\"", "");
                    string cmd;
                    if (keepColors)
                    {
                        // Remove ALL app executables, runtime, scripts & logs, keeping ONLY icons\, cache\ and config.json
                        cmd = "/c for /L %i in (1,1,8) do ("
                            + "ping 127.0.0.1 -n 2 >nul & "
                            + "rmdir /s /q \"" + safeDir + "\\engine\" 2>nul & "
                            + "rmdir /s /q \"" + safeDir + "\\runtime\" 2>nul & "
                            + "rmdir /s /q \"" + safeDir + "\\assets\" 2>nul & "
                            + "rmdir /s /q \"" + safeDir + "\\shell_ext\" 2>nul & "
                            + "rmdir /s /q \"" + safeDir + "\\previews\" 2>nul & "
                            + "del /f /q \"" + safeDir + "\\README.md\" \"" + safeDir + "\\watcher.log\" \"" + safeDir + "\\diagnostics.jsonl\" \"" + safeDir + "\\Uninstall.exe\" 2>nul & "
                            + "if not exist \"" + safeDir + "\\Uninstall.exe\" if not exist \"" + safeDir + "\\shell_ext\" exit /b 0)";
                    }
                    else
                    {
                        cmd = "/c for /L %i in (1,1,8) do (ping 127.0.0.1 -n 2 >nul & rmdir /s /q \"" + safeDir + "\" 2>nul & if not exist \"" + safeDir + "\" exit /b 0)";
                    }
                    Process.Start(new ProcessStartInfo("cmd.exe", cmd)
                    {
                        UseShellExecute = false,
                        CreateNoWindow = true,
                        WorkingDirectory = System.IO.Path.GetTempPath()
                    });
                }
                catch { }
            }
            return 0;
        }
    }
}
