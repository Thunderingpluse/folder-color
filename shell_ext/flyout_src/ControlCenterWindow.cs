// Folder Color v2.1.0.0 — Control Center Window (Settings & Quick Actions for Store & Standalone)
// Always-active 50% Windows 11 Acrylic + Smooth 1:1 Drag + Non-blocking Atomic Store Stager + Native MSIX StartupTask.

using System;
using System.Diagnostics;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using Microsoft.Win32;

namespace FolderColor.Flyout.V1
{
    public sealed class ControlCenterWindow : Window
    {
        private readonly string _pkgRoot;
        private readonly string _dataDir;
        private readonly bool _isStore;
        private readonly bool _dark;
        private readonly FlyoutTokens _theme;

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
            _theme = FlyoutTokens.Create(_dark, NativeWin11.GetWindowsAccentColor(_dark));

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
                        if (msg == 0x0100 && wParam.ToInt32() == 0x1B) { SafeClose(); handled = true; }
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
        private string PythonExe { get { return Path.Combine(ExecRoot, "runtime", "python.exe"); } }
        private string PythonwExe { get { return Path.Combine(ExecRoot, "runtime", "pythonw.exe"); } }
        private string ContextPy { get { return Path.Combine(ExecRoot, "engine", "context_menu.py"); } }
        private string CliPy { get { return Path.Combine(ExecRoot, "engine", "cli.py"); } }
        private string WatcherPy { get { return Path.Combine(ExecRoot, "engine", "watcher.py"); } }
        private string StagedFlyoutExe { get { return Path.Combine(ExecRoot, "shell_ext", "FluentColorFlyout.exe"); } }

        private static bool IsClassicMenuInstalled()
        {
            try { using (var k = Registry.CurrentUser.OpenSubKey(@"Software\Classes\Directory\shell\FluentFolderColor")) return k != null; }
            catch { return false; }
        }

        private bool IsStartupEnabled()
        {
            if (_isStore && StoreStartupTask.HasPackageIdentity())
                return StoreStartupTask.IsEnabled();
            return StoreStartupTask.HasLegacyRunKey();
        }

        private static bool IsWatcherRunning() { return NativeWin11.IsWatcherRunning(); }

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
                FontSize = 12.2, FontWeight = FontWeights.SemiBold, Cursor = Cursors.Hand,
                Padding = new Thickness(12, 0, 12, 0), Height = 32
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
            titleStack.Children.Add(new TextBlock { Text = "Folder Color", Foreground = _theme.TextPrimary, FontSize = 18, FontWeight = FontWeights.SemiBold });
            titleStack.Children.Add(new TextBlock
            {
                Text = _isStore
                    ? "Version 2.1.0  \u2022  Microsoft Store Edition"
                    : "Version 2.1.0  \u2022  Settings & Quick Actions",
                Foreground = _theme.TextSecondary,
                FontSize = 11.5,
                Margin = new Thickness(0, 2, 0, 0)
            });
            hdr.Children.Add(titleStack);
            stack.Children.Add(hdr);

            // Card 1: Right-Click Menus & Background Integration
            var menuCard = MakeCard();
            var menuStack = new StackPanel();
            menuStack.Children.Add(new TextBlock { Text = "Right-Click Menus & Integration", Foreground = _theme.TextPrimary, FontSize = 12.5, FontWeight = FontWeights.SemiBold, Margin = new Thickness(0, 0, 0, 10) });

            var modRow = new DockPanel { Margin = new Thickness(0, 0, 0, 10) };
            _restartExpBtn = MakeBtn("Restart Explorer", false, RestartExplorer);
            _restartExpBtn.Height = 28; _restartExpBtn.FontSize = 11.4;
            DockPanel.SetDock(_restartExpBtn, Dock.Right);
            modRow.Children.Add(_restartExpBtn);

            var modText = new StackPanel { VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 8, 0) };
            modText.Children.Add(new TextBlock { Text = "Windows 11 Modern Right-Click Menu", Foreground = _theme.TextPrimary, FontSize = 12 });
            modText.Children.Add(new TextBlock
            {
                Text = _isStore
                    ? "\u2713 Registered automatically by Microsoft Store (click Restart Explorer if not visible yet)"
                    : "\u2713 Installed (appears directly on right-click in Windows 11)",
                Foreground = ColorMath.FrozenSolid(Color.FromRgb(0x4C, 0xB8, 0x6A)),
                FontSize = 11, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 2, 0, 0)
            });
            modRow.Children.Add(modText);
            menuStack.Children.Add(modRow);

            _cbClassic = new CheckBox
            {
                Content = new TextBlock { Text = "Classic Right-Click Menu (Windows 10 & Shift + Right-Click)", Foreground = _theme.TextPrimary, FontSize = 12, TextWrapping = TextWrapping.Wrap },
                IsChecked = IsClassicMenuInstalled(), Margin = new Thickness(0, 0, 0, 8), VerticalContentAlignment = VerticalAlignment.Center, Cursor = Cursors.Hand
            };
            menuStack.Children.Add(_cbClassic);

            _cbStartup = new CheckBox
            {
                Content = new TextBlock { Text = "Start Dynamic Thumbnail Watcher at Windows login (optional \u2014 auto-starts on demand)", Foreground = _theme.TextPrimary, FontSize = 12, TextWrapping = TextWrapping.Wrap },
                IsChecked = IsStartupEnabled(), Margin = new Thickness(0, 0, 0, 10), VerticalContentAlignment = VerticalAlignment.Center, Cursor = Cursors.Hand
            };
            menuStack.Children.Add(_cbStartup);

            var watchRow = new DockPanel();
            _watcherToggleBtn = MakeBtn("Start Watcher", false, ToggleWatcher);
            _watcherToggleBtn.Height = 28; _watcherToggleBtn.MinWidth = 104; _watcherToggleBtn.FontSize = 11.4;
            DockPanel.SetDock(_watcherToggleBtn, Dock.Right);
            watchRow.Children.Add(_watcherToggleBtn);

            _watcherStatusLbl = new TextBlock { Foreground = _theme.TextSecondary, FontSize = 11.5, VerticalAlignment = VerticalAlignment.Center, TextWrapping = TextWrapping.Wrap };
            watchRow.Children.Add(_watcherStatusLbl);
            menuStack.Children.Add(watchRow);

            menuCard.Child = menuStack;
            stack.Children.Add(menuCard);

            // Card 2: Quick Folder Actions
            var actCard = MakeCard();
            var actStack = new StackPanel();
            actStack.Children.Add(new TextBlock { Text = "Quick Folder Actions", Foreground = _theme.TextPrimary, FontSize = 12.5, FontWeight = FontWeights.SemiBold, Margin = new Thickness(0, 0, 0, 10) });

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
            _resetAllBtn.Height = 32; _resetAllBtn.Margin = new Thickness(0, 8, 0, 0);
            actStack.Children.Add(_resetAllBtn);

            actCard.Child = actStack;
            stack.Children.Add(actCard);

            _statusText = new TextBlock
            {
                Text = _isStore ? "Preparing local Folder Color runtime..." : "Ready.",
                Foreground = _theme.TextSecondary, FontSize = 11.5, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(2, 2, 2, 6)
            };
            stack.Children.Add(_statusText);

            _stageBar = new ProgressBar
            {
                Height = 5, Minimum = 0, Maximum = 100, Value = 0,
                Foreground = _theme.AccentBrush, Background = _theme.BorderSubtle, BorderThickness = new Thickness(0),
                Margin = new Thickness(0, 0, 0, 12), Visibility = Visibility.Collapsed
            };
            stack.Children.Add(_stageBar);

            var footer = new DockPanel();
            _applyBtn = MakeBtn("Save & Apply", true, SaveSettings);
            _applyBtn.Height = 34; _applyBtn.MinWidth = 124;
            DockPanel.SetDock(_applyBtn, Dock.Right);
            footer.Children.Add(_applyBtn);

            var closeBtn = MakeBtn("Close", false, SafeClose);
            closeBtn.Height = 34; closeBtn.MinWidth = 82; closeBtn.Margin = new Thickness(0, 0, 8, 0);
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
            if (needsStage) { _stageBar.Visibility = Visibility.Visible; _stageBar.Value = 5; }
            Task.Run(() =>
            {
                StoreRuntimeStager.EnsureStaged(_pkgRoot, _dataDir, (pct, msg) =>
                {
                    Dispatcher.BeginInvoke((Action)(() => { _stageBar.Value = pct; _statusText.Text = msg; }));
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
                    if (!string.IsNullOrEmpty(startupMsg)) SetStatus(startupMsg, false);
                    else SetStatus("\u2713 Settings saved! Right-click any folder to use Folder Color.", true);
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
            string picked = FolderPickerHelper.BrowseFolder("Choose a folder to customize with Folder Color");
            if (!string.IsNullOrEmpty(picked))
            {
                string flyout = File.Exists(StagedFlyoutExe)
                    ? StagedFlyoutExe
                    : Path.Combine(_pkgRoot, "shell_ext", "FluentColorFlyout.exe");
                UnpackagedLauncher.Run(flyout, UnpackagedLauncher.Quote(picked), ExecRoot, false, false, 5000);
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
                "Reset All Folder Colors", MessageBoxButton.YesNo, MessageBoxImage.Question);
            if (ans != MessageBoxResult.Yes) return;

            _busy = true;
            SetControlsEnabled(false);
            SetStatus("Resetting all tracked folders to default...", false);
            Task.Run(() =>
            {
                string py = File.Exists(PythonExe) ? PythonExe : "python.exe";
                string eng = Path.Combine(ExecRoot, "engine").Replace("\\", "\\\\").Replace("'", "\\'");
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
