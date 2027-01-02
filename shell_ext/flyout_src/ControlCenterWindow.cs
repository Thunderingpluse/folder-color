// Folder Color v2.4.0.0 — Control Center Window (Settings & Quick Actions for Store & Standalone)
// Driven by pure ControlCenterReducer (ControlCenterState.cs), always-active 50% Windows 11 Acrylic,
// coalesced cli.py reset-all, Colored Folders Manager, Export/Import Backup, Cache Cleaner,
// privacy-safe Copy Diagnostics, and warm Flyout summon.

using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Text;
using System.Text.RegularExpressions;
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

        private ControlCenterState _state;

        private CheckBox _cbClassic;
        private CheckBox _cbStartup;
        private TextBlock _watcherStatusLbl;
        private Button _watcherToggleBtn;
        private Button _restartExpBtn;
        private Button _colorFolderBtn;
        private Button _refreshAllBtn;
        private Button _resetAllBtn;
        private Button _manageFoldersBtn;
        private Button _exportBackupBtn;
        private Button _importBackupBtn;
        private Button _cleanCacheBtn;
        private Button _copyDiagBtn;
        private Button _applyBtn;
        private ProgressBar _stageBar;
        private TextBlock _statusText;

        public ControlCenterWindow()
        {
            _pkgRoot = StoreRuntimeStager.FindPackageRoot();
            _isStore = StoreRuntimeStager.IsWindowsAppsPath(_pkgRoot)
                || File.Exists(Path.Combine(_pkgRoot, ".staged_pkg"));
            _dataDir = StoreRuntimeStager.GetDataDir(_pkgRoot);
            _dark = NativeWin11.IsWindowsDarkMode();
            _theme = FlyoutTokens.Create(_dark, NativeWin11.GetWindowsAccentColor(_dark));

            _state = ControlCenterState.Initial(
                _isStore,
                IsClassicMenuInstalled(),
                IsStartupEnabled(),
                IsWatcherRunning());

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
            SyncViewFromState(syncCheckboxes: true);

            SourceInitialized += (s, e) =>
            {
                NativeWin11.ApplyWin11Acrylic(this, _dark, 50);
                var src = HwndSource.FromHwnd(new WindowInteropHelper(this).Handle);
                if (src != null)
                {
                    src.AddHook((IntPtr hwnd, int msg, IntPtr wParam, IntPtr lParam, ref bool handled) =>
                    {
                        if (msg == 0x0100 && wParam.ToInt32() == 0x1B)
                        {
                            Dispatch(new CcCloseRequestedMsg());
                            handled = true;
                        }
                        return IntPtr.Zero;
                    });
                }
            };
            Loaded += (s, e) => { BeginBootstrap(); Keyboard.Focus(this); };
            Closing += (s, e) =>
            {
                if (_state.Phase != ControlCenterPhase.Closing)
                    _state = ControlCenterReducer.Reduce(_state, new CcCloseRequestedMsg()).State;
            };
            NativeWin11.AttachSmoothDrag(this, null, maxHeaderHeightDip: 64.0);
            PreviewKeyDown += (s, e) =>
            {
                if (e.Key == Key.Escape)
                {
                    Dispatch(new CcCloseRequestedMsg());
                    e.Handled = true;
                }
            };
        }

        private string ExecRoot { get { return _isStore ? _dataDir : _pkgRoot; } }
        private string PythonExe { get { return Path.Combine(ExecRoot, "runtime", "python.exe"); } }
        private string PythonwExe { get { return Path.Combine(ExecRoot, "runtime", "pythonw.exe"); } }
        private string ContextPy { get { return Path.Combine(ExecRoot, "engine", "context_menu.py"); } }
        private string CliPy { get { return Path.Combine(ExecRoot, "engine", "cli.py"); } }
        private string WatcherPy { get { return Path.Combine(ExecRoot, "engine", "watcher.py"); } }
        private string StagedFlyoutExe { get { return Path.Combine(ExecRoot, "shell_ext", "FluentColorFlyout.exe"); } }

        private string ResolvePython(bool windowless)
        {
            string bundled = windowless ? PythonwExe : PythonExe;
            if (File.Exists(bundled)) return bundled;
            string cfg = Path.Combine(ExecRoot, "shell_ext", "pythonw_path.txt");
            if (File.Exists(cfg))
            {
                try
                {
                    string pyw = File.ReadAllText(cfg).Trim().TrimStart('\uFEFF');
                    if (File.Exists(pyw))
                    {
                        if (windowless) return pyw;
                        string py = Path.Combine(Path.GetDirectoryName(pyw), "python.exe");
                        return File.Exists(py) ? py : pyw;
                    }
                }
                catch { }
            }
            return windowless ? "pythonw.exe" : "python.exe";
        }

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

        private void Dispatch(CcMsg msg)
        {
            bool syncBoxes = (msg is CcBootstrapCompletedMsg) || (msg is CcOperationCompletedMsg);
            var res = ControlCenterReducer.Reduce(_state, msg);
            _state = res.State;
            SyncViewFromState(syncCheckboxes: syncBoxes);
            foreach (var cmd in res.Commands)
                ExecuteCmd(cmd);
        }

        private void SyncViewFromState(bool syncCheckboxes)
        {
            bool ready = (_state.Phase == ControlCenterPhase.Ready);
            bool allowRestart = (_state.Phase != ControlCenterPhase.Busy && _state.Phase != ControlCenterPhase.Closing);

            _cbClassic.IsEnabled = ready;
            _cbStartup.IsEnabled = ready;
            _watcherToggleBtn.IsEnabled = ready;
            _colorFolderBtn.IsEnabled = ready;
            _refreshAllBtn.IsEnabled = ready;
            _resetAllBtn.IsEnabled = ready;
            _manageFoldersBtn.IsEnabled = ready;
            _exportBackupBtn.IsEnabled = ready;
            _importBackupBtn.IsEnabled = ready;
            _cleanCacheBtn.IsEnabled = ready;
            _copyDiagBtn.IsEnabled = ready;
            _applyBtn.IsEnabled = ready;
            _restartExpBtn.IsEnabled = allowRestart;

            if (syncCheckboxes)
            {
                _cbClassic.IsChecked = _state.ClassicMenuEnabled;
                _cbStartup.IsChecked = _state.StartupEnabled;
                RefreshTrackedFolderCount();
            }

            _watcherStatusLbl.Text = _state.WatcherRunning
                ? "Dynamic Thumbnail Watcher: Running (auto-stops after 15m idle)"
                : "Dynamic Thumbnail Watcher: Stopped (auto-starts when folders are colored)";
            _watcherToggleBtn.Content = _state.WatcherRunning ? "Stop Watcher" : "Start Watcher";

            _stageBar.Visibility = _state.ShowStageBar ? Visibility.Visible : Visibility.Collapsed;
            _stageBar.Value = _state.StageProgressPct;

            _statusText.Foreground = _state.StatusIsOk
                ? ColorMath.FrozenSolid(Color.FromRgb(0x4C, 0xB8, 0x6A))
                : _theme.TextSecondary;
            _statusText.Text = _state.StatusText ?? "";
        }

        private void ExecuteCmd(CcCmd cmd)
        {
            if (cmd is CcCloseWindowCmd)
            {
                try { Close(); } catch { }
                return;
            }

            var saveCmd = cmd as CcRunSaveSettingsCmd;
            if (saveCmd != null) { RunSaveSettingsAsync(saveCmd.WantClassic, saveCmd.WantStartup); return; }

            var toggleCmd = cmd as CcRunToggleWatcherCmd;
            if (toggleCmd != null) { RunToggleWatcherAsync(toggleCmd.CurrentlyRunning); return; }

            if (cmd is CcRunRestartExplorerCmd) { RunRestartExplorerAsync(); return; }
            if (cmd is CcRunPickFolderCmd) { RunPickAndColorFolder(); return; }
            if (cmd is CcRunRefreshAllCmd) { RunRefreshAllAsync(); return; }
            if (cmd is CcRunResetAllBatchCmd) { RunResetAllBatchAsync(); return; }
            if (cmd is CcRunPruneCacheCmd) { RunPruneCacheAsync(); return; }
            if (cmd is CcRunCopyDiagnosticsCmd) { RunCopyDiagnosticsAsync(); return; }
            if (cmd is CcRunExportBackupCmd) { RunExportBackup(); return; }
            if (cmd is CcRunImportBackupCmd) { RunImportBackup(); return; }
            if (cmd is CcRunManageFoldersCmd) { RunManageFolders(); return; }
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
            var xBtn = MakeBtn("\u2715", false, () => Dispatch(new CcCloseRequestedMsg()));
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
                    ? "Version 2.4.0  \u2022  Microsoft Store Edition"
                    : "Version 2.4.0  \u2022  Settings & Quick Actions",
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
            _restartExpBtn = MakeBtn("Restart Explorer", false, () => Dispatch(new CcRestartExplorerRequestedMsg()));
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
                Margin = new Thickness(0, 0, 0, 8), VerticalContentAlignment = VerticalAlignment.Center, Cursor = Cursors.Hand
            };
            menuStack.Children.Add(_cbClassic);

            _cbStartup = new CheckBox
            {
                Content = new TextBlock { Text = "Start Dynamic Thumbnail Watcher at Windows login (optional \u2014 auto-starts on demand)", Foreground = _theme.TextPrimary, FontSize = 12, TextWrapping = TextWrapping.Wrap },
                Margin = new Thickness(0, 0, 0, 10), VerticalContentAlignment = VerticalAlignment.Center, Cursor = Cursors.Hand
            };
            menuStack.Children.Add(_cbStartup);

            var watchRow = new DockPanel();
            _watcherToggleBtn = MakeBtn("Start Watcher", false, () => Dispatch(new CcToggleWatcherRequestedMsg()));
            _watcherToggleBtn.Height = 28; _watcherToggleBtn.MinWidth = 104; _watcherToggleBtn.FontSize = 11.4;
            DockPanel.SetDock(_watcherToggleBtn, Dock.Right);
            watchRow.Children.Add(_watcherToggleBtn);

            _watcherStatusLbl = new TextBlock { Foreground = _theme.TextSecondary, FontSize = 11.5, VerticalAlignment = VerticalAlignment.Center, TextWrapping = TextWrapping.Wrap };
            watchRow.Children.Add(_watcherStatusLbl);
            menuStack.Children.Add(watchRow);

            menuCard.Child = menuStack;
            stack.Children.Add(menuCard);

            // Card 2: Quick Folder Actions & Maintenance
            var actCard = MakeCard();
            var actStack = new StackPanel();
            actStack.Children.Add(new TextBlock { Text = "Quick Folder Actions", Foreground = _theme.TextPrimary, FontSize = 12.5, FontWeight = FontWeights.SemiBold, Margin = new Thickness(0, 0, 0, 10) });

            var actGrid = new Grid();
            actGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            actGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(8) });
            actGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });

            _colorFolderBtn = MakeBtn("Color a Folder...", true, () => Dispatch(new CcPickFolderRequestedMsg()));
            _colorFolderBtn.Height = 34;
            Grid.SetColumn(_colorFolderBtn, 0);
            actGrid.Children.Add(_colorFolderBtn);

            _refreshAllBtn = MakeBtn("Refresh All Thumbnails", false, () => Dispatch(new CcRefreshAllRequestedMsg()));
            _refreshAllBtn.Height = 34;
            Grid.SetColumn(_refreshAllBtn, 2);
            actGrid.Children.Add(_refreshAllBtn);
            actStack.Children.Add(actGrid);

            _resetAllBtn = MakeBtn("Reset All Colored Folders to Default", false, ConfirmResetAll);
            _resetAllBtn.Height = 32; _resetAllBtn.Margin = new Thickness(0, 8, 0, 0);
            actStack.Children.Add(_resetAllBtn);

            // Backup & Folders Row: Colored Folders (N)... | Export Backup | Import Backup
            var bkGrid = new Grid { Margin = new Thickness(0, 8, 0, 0) };
            bkGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1.35, GridUnitType.Star) });
            bkGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(6) });
            bkGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1.0, GridUnitType.Star) });
            bkGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(6) });
            bkGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1.0, GridUnitType.Star) });

            _manageFoldersBtn = MakeBtn("Colored Folders (0)...", false, () => Dispatch(new CcManageFoldersRequestedMsg()));
            _manageFoldersBtn.Height = 30; _manageFoldersBtn.FontSize = 11.3; _manageFoldersBtn.Padding = new Thickness(8, 0, 8, 0);
            Grid.SetColumn(_manageFoldersBtn, 0);
            bkGrid.Children.Add(_manageFoldersBtn);

            _exportBackupBtn = MakeBtn("Export Backup", false, () => Dispatch(new CcExportBackupRequestedMsg()));
            _exportBackupBtn.Height = 30; _exportBackupBtn.FontSize = 11.3; _exportBackupBtn.Padding = new Thickness(8, 0, 8, 0);
            Grid.SetColumn(_exportBackupBtn, 2);
            bkGrid.Children.Add(_exportBackupBtn);

            _importBackupBtn = MakeBtn("Import Backup", false, () => Dispatch(new CcImportBackupRequestedMsg()));
            _importBackupBtn.Height = 30; _importBackupBtn.FontSize = 11.3; _importBackupBtn.Padding = new Thickness(8, 0, 8, 0);
            Grid.SetColumn(_importBackupBtn, 4);
            bkGrid.Children.Add(_importBackupBtn);
            actStack.Children.Add(bkGrid);

            // Maintenance Row: Clean Cache | Copy Diagnostics
            var maintGrid = new Grid { Margin = new Thickness(0, 8, 0, 0) };
            maintGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            maintGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(8) });
            maintGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });

            _cleanCacheBtn = MakeBtn("Clean Cache", false, () => Dispatch(new CcPruneCacheRequestedMsg()));
            _cleanCacheBtn.Height = 30; _cleanCacheBtn.FontSize = 11.6;
            Grid.SetColumn(_cleanCacheBtn, 0);
            maintGrid.Children.Add(_cleanCacheBtn);

            _copyDiagBtn = MakeBtn("Copy Diagnostics", false, () => Dispatch(new CcCopyDiagnosticsRequestedMsg()));
            _copyDiagBtn.Height = 30; _copyDiagBtn.FontSize = 11.6;
            Grid.SetColumn(_copyDiagBtn, 2);
            maintGrid.Children.Add(_copyDiagBtn);
            actStack.Children.Add(maintGrid);

            actCard.Child = actStack;
            stack.Children.Add(actCard);

            _statusText = new TextBlock
            {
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
            _applyBtn = MakeBtn("Save & Apply", true, () => Dispatch(new CcSaveSettingsRequestedMsg
            {
                WantClassic = (_cbClassic.IsChecked == true),
                WantStartup = (_cbStartup.IsChecked == true)
            }));
            _applyBtn.Height = 34; _applyBtn.MinWidth = 124;
            DockPanel.SetDock(_applyBtn, Dock.Right);
            footer.Children.Add(_applyBtn);

            var closeBtn = MakeBtn("Close", false, () => Dispatch(new CcCloseRequestedMsg()));
            closeBtn.Height = 34; closeBtn.MinWidth = 82; closeBtn.Margin = new Thickness(0, 0, 8, 0);
            DockPanel.SetDock(closeBtn, Dock.Right);
            footer.Children.Add(closeBtn);

            stack.Children.Add(footer);
            root.Child = stack;
            Content = root;
        }

        private void ConfirmResetAll()
        {
            if (_state.Phase != ControlCenterPhase.Ready) return;
            var ans = MessageBox.Show(
                "Reset every tracked colored folder back to the default Windows yellow icon?",
                "Reset All Folder Colors", MessageBoxButton.YesNo, MessageBoxImage.Question);
            if (ans == MessageBoxResult.Yes)
                Dispatch(new CcResetAllConfirmedMsg());
        }

        private void BeginBootstrap()
        {
            bool needsStage = !StoreRuntimeStager.IsAlreadyStaged(_pkgRoot, _dataDir);
            if (needsStage)
                Dispatch(new CcBootstrapProgressMsg { Pct = 5, Message = "Preparing local Folder Color runtime..." });

            Task.Run(() =>
            {
                StoreRuntimeStager.EnsureStaged(_pkgRoot, _dataDir, (pct, msg) =>
                {
                    Dispatcher.BeginInvoke((Action)(() =>
                        Dispatch(new CcBootstrapProgressMsg { Pct = pct, Message = msg })));
                });

                if (_isStore && StoreStartupTask.HasPackageIdentity() && StoreStartupTask.HasLegacyRunKey())
                {
                    StoreStartupTask.SetEnabled(true);
                    string py = ResolvePython(false);
                    if (File.Exists(ContextPy))
                        UnpackagedLauncher.Run(py, UnpackagedLauncher.Quote(ContextPy) + " startup-off", ExecRoot, true, true, 10000);
                }

                bool startup = IsStartupEnabled();
                bool watcher = IsWatcherRunning();
                Dispatcher.BeginInvoke((Action)(() =>
                    Dispatch(new CcBootstrapCompletedMsg { StartupEnabled = startup, WatcherRunning = watcher })));
            });
        }

        private void RunSaveSettingsAsync(bool wantClassic, bool wantStartup)
        {
            Task.Run(() =>
            {
                string py = ResolvePython(false);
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
                        UnpackagedLauncher.Run(ResolvePython(true), UnpackagedLauncher.Quote(WatcherPy), ExecRoot, true, false, 5000);
                }
                else
                {
                    UnpackagedLauncher.Run(py, UnpackagedLauncher.Quote(ContextPy) + (wantStartup ? " startup-on" : " startup-off"), ExecRoot, true, true, 15000);
                }

                bool classic = IsClassicMenuInstalled();
                bool startup = IsStartupEnabled();
                bool watcher = IsWatcherRunning();
                Dispatcher.BeginInvoke((Action)(() => Dispatch(new CcOperationCompletedMsg
                {
                    Op = "save_settings",
                    ClassicEnabled = classic,
                    StartupEnabled = startup,
                    WatcherRunning = watcher,
                    StatusMessage = string.IsNullOrEmpty(startupMsg)
                        ? "\u2713 Settings saved! Right-click any folder to use Folder Color."
                        : startupMsg,
                    StatusIsOk = string.IsNullOrEmpty(startupMsg)
                })));
            });
        }

        private void RunToggleWatcherAsync(bool wasRunning)
        {
            Task.Run(() =>
            {
                if (wasRunning)
                {
                    UnpackagedLauncher.Run(ResolvePython(false), UnpackagedLauncher.Quote(WatcherPy) + " --stop", ExecRoot, true, true, 10000);
                }
                else
                {
                    UnpackagedLauncher.Run(ResolvePython(true), UnpackagedLauncher.Quote(WatcherPy), ExecRoot, true, false, 5000);
                    Thread.Sleep(700);
                }
                bool running = IsWatcherRunning();
                Dispatcher.BeginInvoke((Action)(() => Dispatch(new CcOperationCompletedMsg
                {
                    Op = "toggle_watcher",
                    WatcherRunning = running,
                    StatusMessage = running
                        ? "\u2713 Dynamic Thumbnail Watcher is running."
                        : "\u2713 Dynamic Thumbnail Watcher stopped.",
                    StatusIsOk = true
                })));
            });
        }

        private void RunRestartExplorerAsync()
        {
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
                Dispatcher.BeginInvoke((Action)(() => Dispatch(new CcOperationCompletedMsg
                {
                    Op = "restart_explorer",
                    StatusMessage = "\u2713 File Explorer restarted! Right-click any folder to see 'Folder Color'.",
                    StatusIsOk = true
                })));
            });
        }

        private void RunPickAndColorFolder()
        {
            string picked = FolderPickerHelper.BrowseFolder("Choose a folder to customize with Folder Color");
            if (string.IsNullOrEmpty(picked)) return;

            // Summon an already-warm Flyout host instantaneously (<10ms) if active
            if (PrewarmHost.IsHostRunning(""))
            {
                var pt = NativeWin11.GetCursorScreenPoint();
                string summonJson = string.Format(
                    "{{\"v\":1,\"id\":\"cc-{0}\",\"cmd\":\"summon\",\"x\":{1},\"y\":{2},\"folders\":[{3}]}}",
                    Environment.TickCount, pt.X, pt.Y, MiniJson.Escape(picked));
                string reply;
                if (PrewarmHost.TrySendToExisting("", summonJson, 1200, out reply) &&
                    !string.IsNullOrEmpty(reply) &&
                    (reply.Contains("\"ok\":true") || reply.Contains("\"ok\": true")))
                {
                    return;
                }
            }

            string flyout = File.Exists(StagedFlyoutExe)
                ? StagedFlyoutExe
                : Path.Combine(_pkgRoot, "shell_ext", "FluentColorFlyout.exe");
            UnpackagedLauncher.Run(flyout, UnpackagedLauncher.Quote(picked), ExecRoot, false, false, 5000);
        }

        private void RunRefreshAllAsync()
        {
            Task.Run(() =>
            {
                UnpackagedLauncher.Run(ResolvePython(false), UnpackagedLauncher.Quote(CliPy) + " refresh-all", ExecRoot, true, true, 30000);
                Dispatcher.BeginInvoke((Action)(() => Dispatch(new CcOperationCompletedMsg
                {
                    Op = "refresh_all",
                    StatusMessage = "\u2713 All tracked folder thumbnails refreshed.",
                    StatusIsOk = true
                })));
            });
        }

        private void RunResetAllBatchAsync()
        {
            Task.Run(() =>
            {
                string stdout;
                int rc = UnpackagedLauncher.RunAndCaptureStdout(
                    ResolvePython(false),
                    UnpackagedLauncher.Quote(CliPy) + " reset-all",
                    ExecRoot, _isStore, 30000, out stdout);
                string line = (stdout ?? "").Trim();
                string statusMsg = (rc == 0 && !string.IsNullOrEmpty(line))
                    ? "\u2713 " + line
                    : "\u2713 All tracked folders restored to default Windows yellow icons.";
                Dispatcher.BeginInvoke((Action)(() => Dispatch(new CcOperationCompletedMsg
                {
                    Op = "reset_all",
                    StatusMessage = statusMsg,
                    StatusIsOk = (rc == 0)
                })));
            });
        }

        private void RunPruneCacheAsync()
        {
            Task.Run(() =>
            {
                string stdout;
                int rc = UnpackagedLauncher.RunAndCaptureStdout(
                    ResolvePython(false),
                    UnpackagedLauncher.Quote(CliPy) + " cache-prune --max-mb 50",
                    ExecRoot, _isStore, 20000, out stdout);

                string summary = "\u2713 Cache check complete.";
                if (rc == 0 && !string.IsNullOrWhiteSpace(stdout))
                {
                    var mFreed = Regex.Match(stdout, @"freed=([0-9.]+)\s*KB");
                    var mProt = Regex.Match(stdout, @"protected=(\d+)");
                    var mDel = Regex.Match(stdout, @"deleted=(\d+)");
                    if (mFreed.Success && mProt.Success && mDel.Success)
                    {
                        summary = string.Format(
                            "\u2713 Cache cleaned: freed {0} KB ({1} unused deleted, {2} active protected).",
                            mFreed.Groups[1].Value, mDel.Groups[1].Value, mProt.Groups[1].Value);
                    }
                    else
                    {
                        summary = "\u2713 " + stdout.Trim();
                    }
                }
                else if (rc != 0)
                {
                    summary = "Could not prune cache right now.";
                }

                Dispatcher.BeginInvoke((Action)(() => Dispatch(new CcOperationCompletedMsg
                {
                    Op = "prune_cache",
                    StatusMessage = summary,
                    StatusIsOk = (rc == 0)
                })));
            });
        }

        private void RunCopyDiagnosticsAsync()
        {
            Task.Run(() =>
            {
                string edition = _isStore ? "Microsoft Store" : "Standalone";
                string args = UnpackagedLauncher.Quote(CliPy) + " diagnostics --version 2.4.0 --edition " + UnpackagedLauncher.Quote(edition);
                string stdout;
                int rc = UnpackagedLauncher.RunAndCaptureStdout(
                    ResolvePython(false), args, ExecRoot, _isStore, 15000, out stdout);
                string payload = (stdout ?? "").Trim();

                Dispatcher.BeginInvoke((Action)(() =>
                {
                    bool copied = false;
                    if (rc == 0 && !string.IsNullOrEmpty(payload))
                    {
                        try
                        {
                            Clipboard.SetText(payload);
                            copied = true;
                        }
                        catch { copied = false; }
                    }
                    Dispatch(new CcOperationCompletedMsg
                    {
                        Op = "copy_diag",
                        StatusMessage = copied
                            ? "\u2713 Diagnostics copied to clipboard (zero personal paths)."
                            : "Could not collect diagnostics right now.",
                        StatusIsOk = copied
                    });
                }));
            });
        }

        private sealed class TrackedFolderItem
        {
            public string FolderPath;
            public string ColorSlug;
            public bool Glass;
            public int Frost;
            public Color SwatchColor;
        }

        private List<TrackedFolderItem> LoadTrackedFolders()
        {
            var list = new List<TrackedFolderItem>();
            string cfgPath = System.IO.Path.Combine(_dataDir, "config.json");
            if (!File.Exists(cfgPath)) return list;
            try
            {
                var root = MiniJson.Parse(File.ReadAllText(cfgPath, Encoding.UTF8)) as Dictionary<string, object>;
                object fObj;
                if (root == null || !root.TryGetValue("folders", out fObj) || !(fObj is Dictionary<string, object>))
                    return list;

                foreach (var kv in (Dictionary<string, object>)fObj)
                {
                    var entry = kv.Value as Dictionary<string, object>;
                    if (entry == null) continue;
                    object pObj;
                    if (!entry.TryGetValue("path", out pObj) || !(pObj is string) || string.IsNullOrWhiteSpace((string)pObj))
                        continue;

                    string path = (string)pObj;
                    string colSlug = "purple";
                    object cObj;
                    if (entry.TryGetValue("color", out cObj) && cObj is string) colSlug = (string)cObj;

                    bool glass = false;
                    object gObj;
                    if (entry.TryGetValue("glass", out gObj) && gObj is bool) glass = (bool)gObj;

                    int frost = 62;
                    object bObj;
                    if (entry.TryGetValue("glass_blur", out bObj) && bObj is double)
                        frost = FrostScale.Snap((int)Math.Round((double)bObj));

                    string hex = null;
                    if (colSlug.StartsWith("custom_", StringComparison.OrdinalIgnoreCase))
                        hex = "#" + colSlug.Substring(7);
                    else if (GeneratedPalette.PresetSlugToHex.ContainsKey(colSlug))
                        hex = GeneratedPalette.PresetSlugToHex[colSlug];

                    Color sw = Color.FromRgb(0xA5, 0x69, 0xD7);
                    Color parsed;
                    if (!string.IsNullOrEmpty(hex) && ColorMath.TryParseHex(hex, out parsed))
                        sw = parsed;

                    list.Add(new TrackedFolderItem
                    {
                        FolderPath = path,
                        ColorSlug = colSlug,
                        Glass = glass,
                        Frost = frost,
                        SwatchColor = sw
                    });
                }
                list.Sort((a, b) => string.Compare(a.FolderPath, b.FolderPath, StringComparison.OrdinalIgnoreCase));
            }
            catch { }
            return list;
        }

        private void RefreshTrackedFolderCount()
        {
            if (_manageFoldersBtn == null) return;
            int n = LoadTrackedFolders().Count;
            _manageFoldersBtn.Content = string.Format("Colored Folders ({0})...", n);
        }

        private void RunExportBackup()
        {
            var dlg = new SaveFileDialog
            {
                Title = "Export Folder Color Backup",
                Filter = "JSON Backup (*.json)|*.json",
                FileName = "FolderColor_Backup.json",
                DefaultExt = ".json"
            };
            if (dlg.ShowDialog(this) != true || string.IsNullOrWhiteSpace(dlg.FileName))
            {
                Dispatch(new CcOperationCompletedMsg
                {
                    Op = "export_backup",
                    StatusMessage = "Export cancelled.",
                    StatusIsOk = false
                });
                return;
            }
            string dest = dlg.FileName;
            Task.Run(() =>
            {
                string stdout;
                string args = UnpackagedLauncher.Quote(CliPy) + " export-backup " + UnpackagedLauncher.Quote(dest) + " --version 2.4.0";
                int rc = UnpackagedLauncher.RunAndCaptureStdout(
                    ResolvePython(false), args, ExecRoot, _isStore, 15000, out stdout);
                string line = (stdout ?? "").Trim();
                Dispatcher.BeginInvoke((Action)(() => Dispatch(new CcOperationCompletedMsg
                {
                    Op = "export_backup",
                    StatusMessage = (rc == 0)
                        ? ("\u2713 " + (string.IsNullOrEmpty(line) ? "Backup exported." : line))
                        : "Could not export backup right now.",
                    StatusIsOk = (rc == 0)
                })));
            });
        }

        private void RunImportBackup()
        {
            var dlg = new OpenFileDialog
            {
                Title = "Import Folder Color Backup",
                Filter = "JSON Backup (*.json)|*.json",
                DefaultExt = ".json"
            };
            if (dlg.ShowDialog(this) != true || string.IsNullOrWhiteSpace(dlg.FileName))
            {
                Dispatch(new CcOperationCompletedMsg
                {
                    Op = "import_backup",
                    StatusMessage = "Import cancelled.",
                    StatusIsOk = false
                });
                return;
            }
            string src = dlg.FileName;
            Task.Run(() =>
            {
                string stdout;
                string args = UnpackagedLauncher.Quote(CliPy) + " import-backup " + UnpackagedLauncher.Quote(src) + " --apply";
                int rc = UnpackagedLauncher.RunAndCaptureStdout(
                    ResolvePython(false), args, ExecRoot, _isStore, 30000, out stdout);
                string line = (stdout ?? "").Trim();
                Dispatcher.BeginInvoke((Action)(() => Dispatch(new CcOperationCompletedMsg
                {
                    Op = "import_backup",
                    StatusMessage = (rc == 0)
                        ? ("\u2713 " + (string.IsNullOrEmpty(line) ? "Backup restored." : line))
                        : "Invalid backup file (existing settings were not modified).",
                    StatusIsOk = (rc == 0)
                })));
            });
        }

        private void RunManageFolders()
        {
            var items = LoadTrackedFolders();
            int resetCount = 0;

            var dlg = new Window
            {
                Title = "Colored Folders",
                Owner = this,
                Width = 560,
                Height = 430,
                ResizeMode = ResizeMode.NoResize,
                WindowStyle = WindowStyle.None,
                AllowsTransparency = true,
                WindowStartupLocation = WindowStartupLocation.CenterOwner,
                ShowInTaskbar = false,
                Background = Brushes.Transparent,
                FontFamily = new FontFamily("Segoe UI Variable Text, Segoe UI"),
                UseLayoutRounding = true
            };
            TextOptions.SetTextFormattingMode(dlg, TextFormattingMode.Display);

            var root = new Border { Background = Brushes.Transparent, Padding = new Thickness(18, 16, 18, 16) };
            var dock = new DockPanel();

            var hdr = new DockPanel { Margin = new Thickness(0, 0, 0, 12) };
            var closeX = MakeBtn("\u2715", false, () => dlg.Close());
            closeX.Width = 28; closeX.Height = 28; closeX.Padding = new Thickness(0); closeX.FontSize = 11;
            DockPanel.SetDock(closeX, Dock.Right);
            hdr.Children.Add(closeX);

            var titleLbl = new TextBlock
            {
                Text = string.Format("Colored Folders ({0})", items.Count),
                Foreground = _theme.TextPrimary,
                FontSize = 15,
                FontWeight = FontWeights.SemiBold,
                VerticalAlignment = VerticalAlignment.Center
            };
            hdr.Children.Add(titleLbl);
            DockPanel.SetDock(hdr, Dock.Top);
            dock.Children.Add(hdr);

            var bottomBar = new DockPanel { Margin = new Thickness(0, 10, 0, 0) };
            var doneBtn = MakeBtn("Close", true, () => dlg.Close());
            doneBtn.Height = 32; doneBtn.MinWidth = 88;
            DockPanel.SetDock(doneBtn, Dock.Right);
            bottomBar.Children.Add(doneBtn);
            var hintLbl = new TextBlock
            {
                Text = "Open any tracked folder in File Explorer or reset individual folders.",
                Foreground = _theme.TextSecondary,
                FontSize = 11.2,
                VerticalAlignment = VerticalAlignment.Center
            };
            bottomBar.Children.Add(hintLbl);
            DockPanel.SetDock(bottomBar, Dock.Bottom);
            dock.Children.Add(bottomBar);

            var listPanel = new StackPanel();
            Action rebuildList = null;
            rebuildList = () =>
            {
                listPanel.Children.Clear();
                titleLbl.Text = string.Format("Colored Folders ({0})", items.Count);
                if (items.Count == 0)
                {
                    listPanel.Children.Add(new TextBlock
                    {
                        Text = "No colored folders yet. Right-click any folder in File Explorer to get started.",
                        Foreground = _theme.TextSecondary,
                        FontSize = 12,
                        HorizontalAlignment = HorizontalAlignment.Center,
                        TextAlignment = TextAlignment.Center,
                        TextWrapping = TextWrapping.Wrap,
                        Margin = new Thickness(20, 90, 20, 0)
                    });
                    return;
                }

                foreach (var it in items)
                {
                    TrackedFolderItem item = it;
                    var rowCard = new Border
                    {
                        Background = _theme.CardBg,
                        BorderBrush = _theme.BorderSubtle,
                        BorderThickness = new Thickness(1),
                        CornerRadius = new CornerRadius(7),
                        Padding = new Thickness(10, 8, 10, 8),
                        Margin = new Thickness(0, 0, 0, 6)
                    };
                    var rowGrid = new Grid();
                    rowGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(30) });
                    rowGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
                    rowGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

                    var dot = new System.Windows.Shapes.Ellipse
                    {
                        Width = 20,
                        Height = 20,
                        HorizontalAlignment = HorizontalAlignment.Left,
                        VerticalAlignment = VerticalAlignment.Center,
                        Fill = ColorMath.FrozenSolid(item.Glass
                            ? Color.FromArgb(0xB8, item.SwatchColor.R, item.SwatchColor.G, item.SwatchColor.B)
                            : item.SwatchColor),
                        Stroke = ColorMath.FrozenSolid(item.Glass
                            ? Color.FromArgb(0xCC, 0xFF, 0xFF, 0xFF)
                            : Color.FromArgb(0x40, 0xFF, 0xFF, 0xFF)),
                        StrokeThickness = item.Glass ? 1.5 : 1.0
                    };
                    Grid.SetColumn(dot, 0);
                    rowGrid.Children.Add(dot);

                    string folderName = System.IO.Path.GetFileName(item.FolderPath.TrimEnd('\\', '/'));
                    if (string.IsNullOrEmpty(folderName)) folderName = item.FolderPath;
                    string styleTag = item.Glass ? string.Format("Glass {0}%", item.Frost) : "Solid";

                    var textCol = new StackPanel { VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 8, 0) };
                    var topLine = new StackPanel { Orientation = Orientation.Horizontal };
                    topLine.Children.Add(new TextBlock
                    {
                        Text = folderName,
                        Foreground = _theme.TextPrimary,
                        FontSize = 12.2,
                        FontWeight = FontWeights.SemiBold,
                        TextTrimming = TextTrimming.CharacterEllipsis,
                        MaxWidth = 230
                    });
                    topLine.Children.Add(new TextBlock
                    {
                        Text = "  \u2022  " + styleTag,
                        Foreground = _theme.TextSecondary,
                        FontSize = 10.8,
                        VerticalAlignment = VerticalAlignment.Center
                    });
                    textCol.Children.Add(topLine);
                    textCol.Children.Add(new TextBlock
                    {
                        Text = item.FolderPath,
                        Foreground = _theme.TextSecondary,
                        FontSize = 10.5,
                        TextTrimming = TextTrimming.CharacterEllipsis,
                        Margin = new Thickness(0, 1, 0, 0),
                        ToolTip = item.FolderPath
                    });
                    Grid.SetColumn(textCol, 1);
                    rowGrid.Children.Add(textCol);

                    var btns = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
                    var openBtn = MakeBtn("Open", false, () =>
                    {
                        try
                        {
                            if (Directory.Exists(item.FolderPath))
                                Process.Start("explorer.exe", UnpackagedLauncher.Quote(item.FolderPath));
                        }
                        catch { }
                    });
                    openBtn.Height = 26; openBtn.FontSize = 11; openBtn.Padding = new Thickness(9, 0, 9, 0);
                    openBtn.IsEnabled = Directory.Exists(item.FolderPath);
                    btns.Children.Add(openBtn);

                    Button resetBtn = null;
                    resetBtn = MakeBtn("Reset", false, () =>
                    {
                        resetBtn.IsEnabled = false;
                        resetBtn.Content = "...";
                        Task.Run(() =>
                        {
                            string stdout;
                            string args = UnpackagedLauncher.Quote(CliPy) + " reset " + UnpackagedLauncher.Quote(item.FolderPath);
                            int rc = UnpackagedLauncher.RunAndCaptureStdout(
                                ResolvePython(false), args, ExecRoot, _isStore, 15000, out stdout);
                            dlg.Dispatcher.BeginInvoke((Action)(() =>
                            {
                                if (rc == 0)
                                {
                                    items.Remove(item);
                                    resetCount++;
                                    rebuildList();
                                }
                                else
                                {
                                    resetBtn.Content = "Reset";
                                    resetBtn.IsEnabled = true;
                                }
                            }));
                        });
                    });
                    resetBtn.Height = 26; resetBtn.FontSize = 11; resetBtn.Padding = new Thickness(9, 0, 9, 0);
                    resetBtn.Margin = new Thickness(6, 0, 0, 0);
                    btns.Children.Add(resetBtn);

                    Grid.SetColumn(btns, 2);
                    rowGrid.Children.Add(btns);
                    rowCard.Child = rowGrid;
                    listPanel.Children.Add(rowCard);
                }
            };
            rebuildList();

            var scroll = new ScrollViewer
            {
                VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
                HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled,
                Content = listPanel
            };
            dock.Children.Add(scroll);

            root.Child = dock;
            dlg.Content = root;
            dlg.SourceInitialized += (s, e) => NativeWin11.ApplyWin11Acrylic(dlg, _dark, 50);
            NativeWin11.AttachSmoothDrag(dlg, null, maxHeaderHeightDip: 52.0);
            dlg.PreviewKeyDown += (s, e) =>
            {
                if (e.Key == Key.Escape) { dlg.Close(); e.Handled = true; }
            };
            dlg.ShowDialog();

            RefreshTrackedFolderCount();
            if (resetCount > 0)
            {
                _statusText.Foreground = ColorMath.FrozenSolid(Color.FromRgb(0x4C, 0xB8, 0x6A));
                _statusText.Text = string.Format("\u2713 Reset {0} folder(s) to default Windows icon.", resetCount);
            }
        }
    }
}
