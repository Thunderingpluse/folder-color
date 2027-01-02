// Folder Color v2.4.0.0 — Production V2 "Studio Split" Custom Color Flyout Window (Track V1: C# WPF + Hover Pre-Warm)
// Driven by Blood-inspired FlyoutReducer (State + Msg -> Cmds) + closed-form 60 FPS SpringTicker (Motion.cs).
// Features:
//  - <5ms Hover Pre-Warm Named Pipe summon + 15s idle self-exit (0 MB idle RAM)
//  - Closed-form 60 FPS springs for Solid|Glass pill, 9-level Frost clicks, and Recent/Hex color glide (0% idle CPU when settled)
//  - Fixed 492x395 WinUI 3 layout (zero SizeToContent 2nd layout pass, lazy frosted-flap blur only when Glass > 0)
//  - Lazy _optionsPopup with all production options (Dynamic, Watcher, Startup, Refresh, Reset, Modern/Classic menus, Settings)
//  - Always-active 50% Windows 11 Acrylic (Dark & Light live refresh on every summon) + silky 1:1 SetWindowPos drag
//  - Non-blocking Tier-1 Store staging ("Preparing engine..." only if Apply is clicked mid-copy)

using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Shapes;
using System.Windows.Threading;
using Microsoft.Win32;

namespace FolderColor.Flyout.V1
{
    public sealed class FlyoutWindowV1 : Window
    {
        private readonly FlyoutServices _svc;
        private readonly bool _isLabMode;
        private FlyoutState _state;
        private FlyoutTokens _tokens;

        private List<string> _recentColors = new List<string> { "#4F46E5", "#A569D7", "#7CD088", "#EE700E" };
        private Dictionary<string, bool> _recentGlass = new Dictionary<string, bool>(StringComparer.OrdinalIgnoreCase);
        private Dictionary<string, int> _recentFrost = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        private HashSet<string> _pinnedColors = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        private readonly DispatcherTimer _activeIdleTimer;
        private readonly DispatcherTimer _warmExitTimer;
        private readonly DispatcherTimer _armDismissTimer;
        private DispatcherTimer _appliedFeedbackTimer;
        private DispatcherTimer _saveFeedbackTimer;

        private bool _updatingInputs;
        private bool _draggingSv;
        private bool _draggingHue;
        private bool _draggingFrost;
        private bool _inModalDialog;
        private volatile bool _exiting;
        private DateTime _optionsPopupClosedAt = DateTime.MinValue;
        private TaskCompletionSource<string> _pendingSummonAck;
        private string _pendingSummonId;
        private double _summonStartMs;
        private CancellationTokenSource _applyCts = new CancellationTokenSource();

        // Closed-form 60 FPS motion springs (0% idle CPU when settled)
        private SpringValue _pillSpring;
        private SpringValue _frostSpring;
        private SpringValue _rSpring;
        private SpringValue _gSpring;
        private SpringValue _bSpring;
        private SpringTicker _springTicker;

        // UI references
        private Border _rootBorder;
        private Border _leftCard;
        private Border _thumbChip;
        private Border _svBorder;
        private Border _codeWrap;
        private Border _glassCard;
        private TextBlock _folderTitle;
        private TextBlock _previewFolderName;
        private TextBlock _previewMeta;
        private TextBlock _thumbChipText;
        private TextBlock _recentHdrText;
        private Button _saveRecentBtn;
        private BigFluentFolderControl _bigFolder;
        private Button _optionsBtn;
        private Button _closeBtn;
        private Popup _optionsPopup;
        private Border _optionsPopBorder;
        private StackPanel _optionsMenuStack;

        private Action<double, bool> _renderPillVisual;
        private Action _refreshPillTheme;
        private Action<double, int, bool> _renderSliderVisual;
        private Action _refreshSliderTheme;

        private Canvas _svCanvas;
        private Rectangle _svHueRect;
        private Ellipse _svThumb;
        private Canvas _hueCanvas;
        private Ellipse _hueThumb;
        private Button _formatBtn;
        private TextBox _codeInput;
        private Button _eyedropperBtn;
        private System.Windows.Shapes.Path _eyedropperIcon;
        private StackPanel _recentPanel;
        private Button _applyBtn;

        public FlyoutWindowV1(FlyoutServices services, bool isLabMode)
        {
            _svc = services;
            _isLabMode = isLabMode;

            bool dark = _svc.Theme.IsDarkMode();
            _tokens = FlyoutTokens.Create(dark, _svc.Theme.GetAccentColor(dark));
            _state = FlyoutState.InitialWarm(dark, _svc.Staging.IsStaged);
            _recentColors = _svc.Config.LoadRecentColors(out _recentGlass, out _recentFrost, out _pinnedColors);

            Title = "Folder Color";
            Width = FlyoutTokens.WindowWidth;
            Height = FlyoutTokens.WindowHeight;
            ResizeMode = ResizeMode.NoResize;
            WindowStyle = WindowStyle.None;
            AllowsTransparency = true;
            ShowInTaskbar = false;
            ShowActivated = false;
            Topmost = true;
            Background = Brushes.Transparent;
            FontFamily = new FontFamily("Segoe UI Variable Text, Segoe UI");
            UseLayoutRounding = true;
            TextOptions.SetTextFormattingMode(this, TextFormattingMode.Display);

            WindowStartupLocation = WindowStartupLocation.Manual;
            Left = -32000;
            Top = -32000;
            Opacity = 0;

            Color initC = CurrentColor();
            _pillSpring = SpringValue.Rest(_state.GlassEnabled ? 1.0 : 0.0);
            _frostSpring = SpringValue.Rest(_state.GlassFrost);
            _rSpring = SpringValue.Rest(initC.R);
            _gSpring = SpringValue.Rest(initC.G);
            _bSpring = SpringValue.Rest(initC.B);
            _springTicker = new SpringTicker(StepSprings);

            BuildUi();

            _activeIdleTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(FlyoutReducer.ActiveIdleSeconds) };
            _activeIdleTimer.Tick += (s, e) =>
            {
                _activeIdleTimer.Stop();
                if (!_inModalDialog) Dispatch(new ActiveInactivityTimeoutMsg());
            };

            _warmExitTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(FlyoutReducer.WarmIdleExitSeconds) };
            _warmExitTimer.Tick += (s, e) => { _warmExitTimer.Stop(); Dispatch(new WarmIdleTimeoutMsg()); };

            _armDismissTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(FlyoutReducer.ArmDismissDelayMs) };
            _armDismissTimer.Tick += (s, e) => { _armDismissTimer.Stop(); Dispatch(new ArmDismissMsg()); };

            SourceInitialized += OnSourceInitialized;
            Closing += (s, e) =>
            {
                if (!_exiting)
                {
                    e.Cancel = true;
                    Dispatch(new CloseRequestedMsg());
                }
            };

            NativeWin11.AttachSmoothDrag(this, () =>
            {
                if (_optionsPopup != null && _optionsPopup.IsOpen)
                    _optionsPopup.IsOpen = false;
            }, maxHeaderHeightDip: 46.0);

            AddHandler(PreviewMouseDownEvent, new MouseButtonEventHandler((s, e) => ResetActiveTimerIfVisible()), true);
            AddHandler(PreviewMouseMoveEvent, new MouseEventHandler((s, e) => { if (e.LeftButton == MouseButtonState.Pressed) ResetActiveTimerIfVisible(); }), true);
            AddHandler(PreviewKeyDownEvent, new KeyEventHandler((s, e) => ResetActiveTimerIfVisible()), true);

            PreviewKeyDown += (s, e) =>
            {
                if (e.Key == Key.Escape)
                {
                    Dispatch(new EscapePressedMsg());
                    e.Handled = true;
                }
                else if (e.Key == Key.Enter && (_optionsPopup == null || !_optionsPopup.IsOpen) && !(Keyboard.FocusedElement is ButtonBase))
                {
                    TriggerApply();
                    e.Handled = true;
                }
            };

            Deactivated += (s, e) =>
            {
                if (!_exiting && !_inModalDialog && (_optionsPopup == null || !_optionsPopup.IsOpen))
                    Dispatch(new WindowDeactivatedMsg());
            };
        }

        private void OnSourceInitialized(object sender, EventArgs e)
        {
            NativeWin11.ApplyWin11Acrylic(this, _tokens.Dark, FlyoutTokens.DefaultAcrylicOpacityPct);
            var src = HwndSource.FromHwnd(new WindowInteropHelper(this).Handle);
            if (src != null)
            {
                src.AddHook((IntPtr hwnd, int msg, IntPtr wParam, IntPtr lParam, ref bool handled) =>
                {
                    if (msg == 0x0100 && wParam.ToInt32() == 0x1B) // WM_KEYDOWN + VK_ESCAPE
                    {
                        Dispatch(new EscapePressedMsg());
                        handled = true;
                    }
                    return IntPtr.Zero;
                });
            }
        }

        public void WarmUpHidden()
        {
            SnapAllSpringsToState();
            Show();
            UpdateColorVisuals();
            UpdateLayout();
            Hide();
            _warmExitTimer.Interval = TimeSpan.FromSeconds(FlyoutReducer.WarmIdleExitSeconds);
            _warmExitTimer.Start();
            if (!_state.StagingReady)
                StartBackgroundStaging();
        }

        private static byte ClampByte(double v)
        {
            int iv = (int)Math.Round(v);
            return (byte)(iv < 0 ? 0 : (iv > 255 ? 255 : iv));
        }

        private Color AnimatedFolderColor()
        {
            return Color.FromRgb(ClampByte(_rSpring.X), ClampByte(_gSpring.X), ClampByte(_bSpring.X));
        }

        private void SnapAllSpringsToState()
        {
            if (_springTicker != null) _springTicker.Stop();
            Color cur = CurrentColor();
            _pillSpring.Snap(_state.GlassEnabled ? 1.0 : 0.0);
            _frostSpring.Snap(_state.GlassFrost);
            _rSpring.Snap(cur.R);
            _gSpring.Snap(cur.G);
            _bSpring.Snap(cur.B);
        }

        private void RetargetColorSprings(Color target, bool animate)
        {
            bool allow = animate && SpringTicker.AnimationsAllowed;
            _rSpring.Retarget(target.R, allow);
            _gSpring.Retarget(target.G, allow);
            _bSpring.Retarget(target.B, allow);
            if (_rSpring.IsMoving || _gSpring.IsMoving || _bSpring.IsMoving)
                _springTicker.Wake();
        }

        private bool StepSprings(double dt)
        {
            bool pillWasMoving = _pillSpring.IsMoving;
            bool frostWasMoving = _frostSpring.IsMoving;
            bool colorWasMoving = _rSpring.IsMoving || _gSpring.IsMoving || _bSpring.IsMoving;

            bool pillStill = _pillSpring.Advance(SpringSpec.SnappyPill, dt, 0.001);
            bool frostStill = _frostSpring.Advance(SpringSpec.FrostSlider, dt, 0.05);
            bool rStill = _rSpring.Advance(SpringSpec.ColorGlide, dt, 0.35);
            bool gStill = _gSpring.Advance(SpringSpec.ColorGlide, dt, 0.35);
            bool bStill = _bSpring.Advance(SpringSpec.ColorGlide, dt, 0.35);

            if (pillWasMoving && _renderPillVisual != null)
                _renderPillVisual(_pillSpring.X, _state.GlassEnabled);

            if (frostWasMoving && _renderSliderVisual != null)
                _renderSliderVisual(_frostSpring.X, _state.GlassFrost, _state.GlassEnabled);

            if ((frostWasMoving || colorWasMoving) && _bigFolder != null)
            {
                int animFrost = Math.Max(0, Math.Min(100, (int)Math.Round(_frostSpring.X)));
                _bigFolder.Update(AnimatedFolderColor(), _state.GlassEnabled, animFrost, _state.DynamicEnabled);
            }

            return pillStill || frostStill || rStill || gStill || bStill;
        }

        public Task<string> HandlePipeJsonAsync(string jsonLine)
        {
            var dict = MiniJson.Parse(jsonLine) as Dictionary<string, object>;
            if (dict == null)
                return Task.FromResult("{\"v\":1,\"ok\":false,\"error\":\"bad_json\"}");

            string cmd = GetStr(dict, "cmd") ?? "";
            string id = GetStr(dict, "id") ?? "0";

            if (string.Equals(cmd, "ping", StringComparison.OrdinalIgnoreCase))
            {
                return Task.FromResult("{\"v\":1,\"id\":" + MiniJson.Escape(id) +
                    ",\"ok\":true,\"state\":" + MiniJson.Escape(_state.Phase.ToString().ToLowerInvariant()) +
                    ",\"backend\":\"v1_wpf\"}");
            }

            if (string.Equals(cmd, "shutdown", StringComparison.OrdinalIgnoreCase))
            {
                Dispatcher.BeginInvoke((Action)(() => Dispatch(new ShutdownMsg())));
                return Task.FromResult("{\"v\":1,\"id\":" + MiniJson.Escape(id) +
                    ",\"ok\":true,\"state\":\"exiting\",\"backend\":\"v1_wpf\"}");
            }

            if (string.Equals(cmd, "summon", StringComparison.OrdinalIgnoreCase))
            {
                int? x = GetInt(dict, "x");
                int? y = GetInt(dict, "y");
                double sentQpc = GetDouble(dict, "sent_qpc_ms", 0.0);
                var folders = new List<string>();
                object fObj;
                if (dict.TryGetValue("folders", out fObj) && fObj is List<object>)
                {
                    foreach (object item in (List<object>)fObj)
                    {
                        string s = item as string;
                        if (!string.IsNullOrWhiteSpace(s))
                        {
                            try { folders.Add(System.IO.Path.GetFullPath(s.Trim().Trim('"'))); }
                            catch { folders.Add(s.Trim().Trim('"')); }
                        }
                    }
                }

                bool dark = _svc.Theme.IsDarkMode();
                var saved = _svc.Config.LoadFolderStyle(folders);
                Dictionary<string, bool> recGlass;
                Dictionary<string, int> recFrost;
                HashSet<string> recPinned;
                var recColors = _svc.Config.LoadRecentColors(out recGlass, out recFrost, out recPinned);

                var tcs = new TaskCompletionSource<string>();
                double startMs = _svc.Clock.NowMs;

                Dispatcher.BeginInvoke(DispatcherPriority.Send, (Action)(() =>
                {
                    if (_exiting)
                    {
                        tcs.TrySetResult("{\"v\":1,\"id\":" + MiniJson.Escape(id) +
                            ",\"ok\":false,\"state\":\"exiting\",\"backend\":\"v1_wpf\"}");
                        return;
                    }

                    // Prevent pipe thread hang on rapid double-summon: resolve any prior pending ACK as superseded!
                    if (_pendingSummonAck != null && !_pendingSummonAck.Task.IsCompleted)
                    {
                        string prevId = _pendingSummonId ?? "0";
                        _pendingSummonAck.TrySetResult("{\"v\":1,\"id\":" + MiniJson.Escape(prevId) +
                            ",\"ok\":true,\"state\":\"superseded\",\"backend\":\"v1_wpf\"}");
                    }

                    _summonStartMs = startMs;
                    _pendingSummonId = id;
                    _pendingSummonAck = tcs;
                    _recentColors = recColors;
                    _recentGlass = recGlass;
                    _recentFrost = recFrost;
                    _pinnedColors = recPinned;
                    RebuildRecentSwatches();

                    Dispatch(new SummonMsg
                    {
                        RequestId = id,
                        AnchorX = x,
                        AnchorY = y,
                        Folders = folders,
                        DarkMode = dark,
                        InitialHue = saved.Hue,
                        InitialSat = saved.Sat,
                        InitialVal = saved.Val,
                        InitialDynamic = saved.Dynamic,
                        InitialGlass = saved.Glass,
                        InitialFrost = saved.Frost,
                        SentQpcMs = sentQpc
                    });
                }));

                return tcs.Task;
            }

            return Task.FromResult("{\"v\":1,\"id\":" + MiniJson.Escape(id) + ",\"ok\":false,\"error\":\"unknown_cmd\"}");
        }

        public void SummonDirect(List<string> folders, int? x, int? y)
        {
            bool dark = _svc.Theme.IsDarkMode();
            var saved = _svc.Config.LoadFolderStyle(folders);
            _recentColors = _svc.Config.LoadRecentColors(out _recentGlass, out _recentFrost, out _pinnedColors);
            RebuildRecentSwatches();
            _summonStartMs = _svc.Clock.NowMs;
            Dispatch(new SummonMsg
            {
                RequestId = "direct",
                AnchorX = x,
                AnchorY = y,
                Folders = folders,
                DarkMode = dark,
                InitialHue = saved.Hue,
                InitialSat = saved.Sat,
                InitialVal = saved.Val,
                InitialDynamic = saved.Dynamic,
                InitialGlass = saved.Glass,
                InitialFrost = saved.Frost
            });
        }

        private void Dispatch(FlyoutMsg msg)
        {
            if (_exiting) return;
            var res = FlyoutReducer.Reduce(_state, msg);
            _state = res.State;

            bool allowAnim = SpringTicker.AnimationsAllowed;
            if (msg is SummonMsg)
            {
                // Rule A: snap all springs on Summon so popup never slides from a previously edited folder!
                SnapAllSpringsToState();
            }
            else if (msg is SetColorHsvMsg)
            {
                // Rule B: 100% instant 1:1 during SV/Hue mouse drag; smooth glide otherwise
                RetargetColorSprings(CurrentColor(), animate: !(_draggingSv || _draggingHue));
            }
            else if (msg is PickRecentColorMsg || msg is PickPresetColorMsg)
            {
                RetargetColorSprings(CurrentColor(), animate: true);
                _pillSpring.Retarget(_state.GlassEnabled ? 1.0 : 0.0, allowAnim);
                _frostSpring.Retarget(_state.GlassFrost, allowAnim);
                if (_pillSpring.IsMoving || _frostSpring.IsMoving) _springTicker.Wake();
            }
            else if (msg is SetGlassModeMsg)
            {
                _pillSpring.Retarget(_state.GlassEnabled ? 1.0 : 0.0, allowAnim);
                if (_pillSpring.IsMoving) _springTicker.Wake();
            }
            else if (msg is SetFrostLevelMsg)
            {
                if (_draggingFrost) _frostSpring.Snap(_state.GlassFrost);
                else
                {
                    _frostSpring.Retarget(_state.GlassFrost, allowAnim);
                    if (_frostSpring.IsMoving) _springTicker.Wake();
                }
            }

            SyncViewFromState();
            for (int i = 0; i < res.Commands.Count; i++)
                ExecuteCmd(res.Commands[i]);
        }

        private void ExecuteCmd(FlyoutCmd cmd)
        {
            if (cmd is CancelWarmExitTimerCmd)
            {
                _warmExitTimer.Stop();
            }
            else if (cmd is StartWarmExitTimerCmd)
            {
                var c = (StartWarmExitTimerCmd)cmd;
                _warmExitTimer.Stop();
                _warmExitTimer.Interval = TimeSpan.FromSeconds(c.Seconds);
                _warmExitTimer.Start();
            }
            else if (cmd is ResetActiveIdleTimerCmd)
            {
                var c = (ResetActiveIdleTimerCmd)cmd;
                _activeIdleTimer.Stop();
                _activeIdleTimer.Interval = TimeSpan.FromSeconds(c.Seconds);
                if (_state.Phase == HostPhase.Visible) _activeIdleTimer.Start();
            }
            else if (cmd is ScheduleArmDismissCmd)
            {
                var c = (ScheduleArmDismissCmd)cmd;
                _armDismissTimer.Stop();
                _armDismissTimer.Interval = TimeSpan.FromMilliseconds(c.DelayMs);
                _armDismissTimer.Start();
            }
            else if (cmd is ShowAndPositionWindowCmd)
            {
                var c = (ShowAndPositionWindowCmd)cmd;
                SnapAllSpringsToState();
                if (c.ThemeChanged)
                    ApplyThemeRefresh(_state.DarkMode);

                PositionNearPoint(c.X, c.Y);
                Opacity = 1.0;
                if (!IsVisible) Show();
                NativeWin11.ApplyWin11Acrylic(this, _tokens.Dark, FlyoutTokens.DefaultAcrylicOpacityPct);
                Activate();
                IntPtr hwnd = new WindowInteropHelper(this).Handle;
                if (hwnd != IntPtr.Zero) NativeWin11.SetForegroundWindow(hwnd);
                Keyboard.Focus(this);
                if (_renderPillVisual != null) _renderPillVisual(_pillSpring.X, _state.GlassEnabled);
                if (_renderSliderVisual != null) _renderSliderVisual(_frostSpring.X, _state.GlassFrost, _state.GlassEnabled);
                UpdateColorVisuals();
            }
            else if (cmd is SendSummonAckCmd)
            {
                var c = (SendSummonAckCmd)cmd;
                var tcs = _pendingSummonAck;
                _pendingSummonAck = null;
                _pendingSummonId = null;
                if (tcs != null)
                {
                    double elapsed = Math.Max(0.1, _svc.Clock.NowMs - _summonStartMs);
                    string ack = "{\"v\":1,\"id\":" + MiniJson.Escape(c.RequestId ?? "0") +
                        ",\"ok\":true,\"state\":\"visible\",\"backend\":\"v1_wpf\",\"click_to_show_ms\":" +
                        elapsed.ToString("F2", CultureInfo.InvariantCulture) + "}";
                    tcs.TrySetResult(ack);
                }
            }
            else if (cmd is HideWindowToWarmCmd)
            {
                if (_springTicker != null) _springTicker.Stop();
                _activeIdleTimer.Stop();
                _armDismissTimer.Stop();
                if (_optionsPopup != null && _optionsPopup.IsOpen) _optionsPopup.IsOpen = false;
                Hide();
            }
            else if (cmd is StartBackgroundStagingCmd)
            {
                StartBackgroundStaging();
            }
            else if (cmd is StartOrKeepWarmWorkerCmd)
            {
                _svc.Worker.WarmUpAsync();
            }
            else if (cmd is StopWarmWorkerCmd)
            {
                _svc.Worker.Stop();
            }
            else if (cmd is DispatchApplyToWorkerCmd)
            {
                ExecuteApplyCmd((DispatchApplyToWorkerCmd)cmd);
            }
            else if (cmd is ShowToastCmd)
            {
                var c = (ShowToastCmd)cmd;
                FlashApplyFeedback(c.Text);
            }
            else if (cmd is ExitProcessCmd)
            {
                _exiting = true;
                if (_springTicker != null) _springTicker.Dispose();
                if (_pendingSummonAck != null && !_pendingSummonAck.Task.IsCompleted)
                {
                    _pendingSummonAck.TrySetResult("{\"v\":1,\"id\":" + MiniJson.Escape(_pendingSummonId ?? "0") +
                        ",\"ok\":false,\"state\":\"exiting\",\"backend\":\"v1_wpf\"}");
                    _pendingSummonAck = null;
                    _pendingSummonId = null;
                }
                _activeIdleTimer.Stop();
                _warmExitTimer.Stop();
                _armDismissTimer.Stop();
                try { _applyCts.Cancel(); } catch { }
                try { Close(); } catch { }
                try { Application.Current.Shutdown(0); } catch { }
            }
        }

        private void StartBackgroundStaging()
        {
            _svc.Staging.EnsureStagedAsync(CancellationToken.None).ContinueWith(t =>
            {
                bool ok = !t.IsFaulted && !t.IsCanceled && t.Result;
                if (!_exiting)
                    Dispatcher.BeginInvoke((Action)(() => Dispatch(new StagingCompletedMsg { Ok = ok })));
            });
        }

        private void ExecuteApplyCmd(DispatchApplyToWorkerCmd c)
        {
            string hex = ColorMath.ToHex(ColorMath.HsvToColor(c.Hue, c.Sat, c.Val));
            _applyBtn.IsEnabled = false;
            _applyBtn.Content = _state.StagingReady ? "Applying..." : "Preparing engine...";

            if (c.Verb == "apply")
            {
                PushRecentColor(hex);
                RebuildRecentSwatches();
            }

            _svc.Worker.ExecuteAsync(c.Seq, c.Verb, c.Folders, hex, c.Dynamic, c.Glass, c.Frost, _applyCts.Token)
                .ContinueWith(t =>
                {
                    var reply = (!t.IsFaulted && !t.IsCanceled)
                        ? t.Result
                        : new WorkerReply { Ok = false, Message = "Error" };
                    if (!_exiting)
                    {
                        Dispatcher.BeginInvoke((Action)(() =>
                        {
                            Dispatch(new ApplyCompletedMsg
                            {
                                Seq = c.Seq,
                                Ok = reply.Ok,
                                Message = reply.Message,
                                OkLabel = c.OkLabel
                            });
                        }));
                    }
                });
        }

        private void SyncViewFromState()
        {
            string disp = GetFolderDisplayName();
            if (_folderTitle != null) _folderTitle.Text = disp;
            if (_previewFolderName != null) _previewFolderName.Text = disp;
            if (_thumbChipText != null) _thumbChipText.Text = _state.DynamicEnabled ? "Files: On" : "Files: Off";
            if (_formatBtn != null) _formatBtn.Content = _state.RgbMode ? "RGB \u21C5" : "Hex \u21C5";
            if (_renderPillVisual != null) _renderPillVisual(_pillSpring.X, _state.GlassEnabled);
            if (_renderSliderVisual != null) _renderSliderVisual(_frostSpring.X, _state.GlassFrost, _state.GlassEnabled);
            if (_optionsPopup != null && _optionsPopup.IsOpen != _state.OptionsMenuOpen)
                _optionsPopup.IsOpen = _state.OptionsMenuOpen;
            if (_applyBtn != null && _state.Phase == HostPhase.Visible)
                _applyBtn.IsEnabled = true;
            UpdateColorVisuals(skipCodeInput: false);
        }

        private void ApplyThemeRefresh(bool dark)
        {
            _tokens = FlyoutTokens.Create(dark, _svc.Theme.GetAccentColor(dark));
            if (_folderTitle != null) _folderTitle.Foreground = _tokens.TextPrimary;
            if (_previewFolderName != null) _previewFolderName.Foreground = _tokens.TextPrimary;
            if (_previewMeta != null) _previewMeta.Foreground = _tokens.TextSecondary;
            if (_thumbChip != null) { _thumbChip.Background = _tokens.ControlBg; _thumbChip.BorderBrush = _tokens.BorderSubtle; }
            if (_thumbChipText != null) _thumbChipText.Foreground = _tokens.TextSecondary;
            if (_leftCard != null) { _leftCard.Background = _tokens.CardBg; _leftCard.BorderBrush = _tokens.BorderSubtle; }
            if (_svBorder != null) _svBorder.BorderBrush = _tokens.BorderSubtle;
            if (_codeWrap != null) { _codeWrap.Background = _tokens.ControlBg; _codeWrap.BorderBrush = _tokens.BorderSubtle; }
            if (_codeInput != null) { _codeInput.Foreground = _tokens.TextPrimary; _codeInput.CaretBrush = _tokens.AccentBrush; }
            if (_glassCard != null) { _glassCard.Background = _tokens.CardBg; _glassCard.BorderBrush = _tokens.BorderSubtle; }
            if (_recentHdrText != null) _recentHdrText.Foreground = _tokens.TextSecondary;
            if (_saveRecentBtn != null) _saveRecentBtn.Foreground = _tokens.AccentBrush;
            if (_optionsBtn != null) { _optionsBtn.Background = _tokens.ControlBg; _optionsBtn.Foreground = _tokens.TextPrimary; _optionsBtn.BorderBrush = _tokens.BorderSubtle; }
            if (_closeBtn != null) { _closeBtn.Background = _tokens.ControlBg; _closeBtn.Foreground = _tokens.TextPrimary; _closeBtn.BorderBrush = _tokens.BorderSubtle; }
            if (_formatBtn != null) { _formatBtn.Background = _tokens.ControlBg; _formatBtn.Foreground = _tokens.TextPrimary; _formatBtn.BorderBrush = _tokens.BorderSubtle; }
            if (_eyedropperBtn != null) { _eyedropperBtn.Background = _tokens.ControlBg; _eyedropperBtn.BorderBrush = _tokens.BorderSubtle; }
            if (_eyedropperIcon != null) _eyedropperIcon.Stroke = _tokens.TextPrimary;
            if (_applyBtn != null) { _applyBtn.Background = _tokens.AccentBrush; _applyBtn.Foreground = _tokens.AccentTextBrush; }
            if (_refreshPillTheme != null) _refreshPillTheme();
            if (_refreshSliderTheme != null) _refreshSliderTheme();
            if (_optionsPopBorder != null) { _optionsPopBorder.Background = _tokens.MenuBg; _optionsPopBorder.BorderBrush = _tokens.BorderStrong; }
            RebuildRecentSwatches();
            NativeWin11.ApplyWin11Acrylic(this, dark, FlyoutTokens.DefaultAcrylicOpacityPct);
        }

        private void ResetActiveTimerIfVisible()
        {
            if (_state != null && _state.Phase == HostPhase.Visible)
            {
                _activeIdleTimer.Stop();
                _activeIdleTimer.Start();
            }
        }

        private string GetFolderDisplayName()
        {
            if (_state.TargetFolders == null || _state.TargetFolders.Count == 0) return "Folder Color";
            if (_state.TargetFolders.Count == 1)
            {
                string nm = System.IO.Path.GetFileName(_state.TargetFolders[0].TrimEnd('\\', '/'));
                return string.IsNullOrEmpty(nm) ? _state.TargetFolders[0] : nm;
            }
            return _state.TargetFolders.Count + " folders selected";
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

        private void PositionNearPoint(int? anchorX, int? anchorY)
        {
            int px, py;
            if (anchorX.HasValue && anchorY.HasValue) { px = anchorX.Value; py = anchorY.Value; }
            else
            {
                NativeWin11.POINT pt;
                NativeWin11.GetCursorPos(out pt);
                px = pt.X; py = pt.Y;
            }

            double dipX = px, dipY = py;
            var src = PresentationSource.FromVisual(this);
            if (src != null && src.CompositionTarget != null)
            {
                Point dipPt = src.CompositionTarget.TransformFromDevice.Transform(new Point(px, py));
                dipX = dipPt.X; dipY = dipPt.Y;
            }
            Rect wa = GetMonitorWorkAreaDip(px, py);
            double w = FlyoutTokens.WindowWidth;
            double h = FlyoutTokens.WindowHeight;

            double left = dipX + 14;
            if (left + w > wa.Right - 10) left = dipX - w - 14;
            left = Math.Max(wa.Left + 10, Math.Min(left, wa.Right - w - 10));

            double top = dipY - 36;
            top = Math.Max(wa.Top + 10, Math.Min(top, wa.Bottom - h - 10));

            Left = left;
            Top = top;
        }

        private void BuildUi()
        {
            _rootBorder = new Border
            {
                Background = Brushes.Transparent,
                Padding = new Thickness(14, 12, 14, 14)
            };

            var outer = new StackPanel();
            string folderDisp = GetFolderDisplayName();

            // 1. Header Bar
            var hdr = new Grid { Margin = new Thickness(0, 0, 0, 10), Background = Brushes.Transparent };
            hdr.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            hdr.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

            _folderTitle = new TextBlock
            {
                Text = folderDisp,
                Foreground = _tokens.TextPrimary,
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

            _closeBtn = MakeWinUIButton("\u2715", false, () => Dispatch(new CloseRequestedMsg()), 26, 10.5);
            _closeBtn.Width = 26;
            _closeBtn.Margin = new Thickness(5, 0, 0, 0);
            _closeBtn.ToolTip = "Close (Esc)";
            hdrRight.Children.Add(_closeBtn);

            Grid.SetColumn(hdrRight, 1);
            hdr.Children.Add(hdrRight);
            outer.Children.Add(hdr);

            // 2. Two-Column Studio Split Body
            var cols = new Grid();
            cols.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(192) });
            cols.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(12) });
            cols.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });

            // LEFT PANE
            _leftCard = new Border
            {
                Background = _tokens.CardBg,
                BorderBrush = _tokens.BorderSubtle,
                BorderThickness = new Thickness(1),
                CornerRadius = new CornerRadius(10),
                Padding = new Thickness(12, 12, 12, 12)
            };
            var leftDock = new DockPanel();

            var bottomLeft = new StackPanel();
            var seg = MakeSegmentedPill("Solid", "Glass", _state.GlassEnabled, out _renderPillVisual, out _refreshPillTheme, isGlass =>
            {
                Dispatch(new SetGlassModeMsg { Glass = isGlass });
            });
            seg.Margin = new Thickness(0, 0, 0, 9);
            bottomLeft.Children.Add(seg);

            _applyBtn = MakeWinUIButton("Apply color", true, TriggerApply, 34, 12.5);
            bottomLeft.Children.Add(_applyBtn);
            DockPanel.SetDock(bottomLeft, Dock.Bottom);
            leftDock.Children.Add(bottomLeft);

            var previewCenter = new Grid();
            _thumbChip = new Border
            {
                Background = _tokens.ControlBg,
                BorderBrush = _tokens.BorderSubtle,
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
                Text = _state.DynamicEnabled ? "Files: On" : "Files: Off",
                Foreground = _tokens.TextSecondary,
                FontSize = 10,
                FontWeight = FontWeights.SemiBold
            };
            _thumbChip.Child = _thumbChipText;
            _thumbChip.MouseEnter += (s, e) => _thumbChip.Background = _tokens.ControlHoverBg;
            _thumbChip.MouseLeave += (s, e) => _thumbChip.Background = _tokens.ControlBg;
            _thumbChip.MouseLeftButtonUp += (s, e) => Dispatch(new ToggleDynamicMsg());
            previewCenter.Children.Add(_thumbChip);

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
                Foreground = _tokens.TextPrimary,
                FontSize = 11.5,
                FontWeight = FontWeights.SemiBold,
                HorizontalAlignment = HorizontalAlignment.Stretch,
                TextAlignment = TextAlignment.Center,
                TextTrimming = TextTrimming.CharacterEllipsis
            };
            folderStack.Children.Add(_previewFolderName);

            _previewMeta = new TextBlock
            {
                Foreground = _tokens.TextSecondary,
                FontSize = 10.5,
                HorizontalAlignment = HorizontalAlignment.Stretch,
                TextAlignment = TextAlignment.Center,
                Margin = new Thickness(0, 2, 0, 0)
            };
            folderStack.Children.Add(_previewMeta);

            previewCenter.Children.Add(folderStack);
            leftDock.Children.Add(previewCenter);
            _leftCard.Child = leftDock;
            Grid.SetColumn(_leftCard, 0);
            cols.Children.Add(_leftCard);

            // RIGHT PANE
            var right = new StackPanel();

            var svHost = new Grid { Height = 136, Margin = new Thickness(0, 0, 0, 9) };
            _svBorder = new Border
            {
                CornerRadius = new CornerRadius(8),
                BorderBrush = _tokens.BorderSubtle,
                BorderThickness = new Thickness(1)
            };
            _svCanvas = new Canvas { Background = Brushes.Transparent, Cursor = Cursors.Cross };
            _svHueRect = new Rectangle();
            var satRect = new Rectangle { Fill = ColorMath.Frozen(new LinearGradientBrush(Colors.White, Color.FromArgb(0, 255, 255, 255), new Point(0, 0.5), new Point(1, 0.5))) };
            var valRect = new Rectangle { Fill = ColorMath.Frozen(new LinearGradientBrush(Color.FromArgb(0, 0, 0, 0), Colors.Black, new Point(0.5, 0), new Point(0.5, 1))) };
            _svCanvas.Children.Add(_svHueRect);
            _svCanvas.Children.Add(satRect);
            _svCanvas.Children.Add(valRect);
            _svBorder.Child = _svCanvas;
            svHost.Children.Add(_svBorder);

            var svOverlay = new Canvas { Background = Brushes.Transparent, IsHitTestVisible = false };
            _svThumb = new Ellipse { Width = 15, Height = 15, Stroke = Brushes.White, StrokeThickness = 2.5, IsHitTestVisible = false };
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
            _hueThumb = new Ellipse { Width = 17, Height = 17, Stroke = Brushes.White, StrokeThickness = 2.5, IsHitTestVisible = false };
            _hueCanvas.Children.Add(_hueThumb);
            _hueCanvas.SizeChanged += (s, e) => PositionThumbs();
            _hueCanvas.MouseLeftButtonDown += (s, e) => { _draggingHue = true; _hueCanvas.CaptureMouse(); UpdateHue(e.GetPosition(_hueCanvas)); };
            _hueCanvas.MouseMove += (s, e) => { if (_draggingHue) UpdateHue(e.GetPosition(_hueCanvas)); };
            _hueCanvas.MouseLeftButtonUp += (s, e) => { _draggingHue = false; _hueCanvas.ReleaseMouseCapture(); };
            _hueCanvas.LostMouseCapture += (s, e) => { _draggingHue = false; };
            hueWrap.Children.Add(_hueCanvas);
            right.Children.Add(hueWrap);

            var codeRow = new Grid { Margin = new Thickness(0, 0, 0, 9) };
            codeRow.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(66) });
            codeRow.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(6) });
            codeRow.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            codeRow.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(6) });
            codeRow.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(30) });

            _formatBtn = MakeWinUIButton("Hex \u21C5", false, () => Dispatch(new ToggleRgbModeMsg()), 30, 12);
            Grid.SetColumn(_formatBtn, 0);
            codeRow.Children.Add(_formatBtn);

            _codeWrap = new Border
            {
                Background = _tokens.ControlBg,
                BorderBrush = _tokens.BorderSubtle,
                BorderThickness = new Thickness(1),
                CornerRadius = new CornerRadius(6),
                Height = 30
            };
            _codeInput = new TextBox
            {
                Background = Brushes.Transparent,
                BorderThickness = new Thickness(0),
                Foreground = _tokens.TextPrimary,
                CaretBrush = _tokens.AccentBrush,
                FontSize = 12,
                FontFamily = new FontFamily("Cascadia Mono, Consolas, Segoe UI"),
                VerticalContentAlignment = VerticalAlignment.Center,
                Padding = new Thickness(8, 0, 8, 0)
            };
            _codeInput.TextChanged += OnCodeChanged;
            _codeInput.LostFocus += (s, e) => UpdateCodeInputText();
            _codeWrap.Child = _codeInput;
            Grid.SetColumn(_codeWrap, 2);
            codeRow.Children.Add(_codeWrap);

            _eyedropperBtn = MakeWinUIButton("", false, TriggerScreenEyedropper, 30, 12);
            _eyedropperBtn.Width = 30;
            _eyedropperBtn.ToolTip = "Pick color from screen (Eyedropper)";
            _eyedropperIcon = new System.Windows.Shapes.Path
            {
                Data = Geometry.Parse("M 11.8,2.2 C 12.6,3.0 12.6,4.2 11.8,5.0 L 10.2,6.6 L 11.0,7.4 L 9.8,8.6 L 8.9,7.7 L 4.5,12.1 L 2.0,12.8 L 2.7,10.3 L 7.1,5.9 L 6.2,5.0 L 7.4,3.8 L 8.2,4.6 L 9.8,3.0 C 10.6,2.2 11.0,1.4 11.8,2.2 Z"),
                Stroke = _tokens.TextPrimary,
                StrokeThickness = 1.25,
                StrokeLineJoin = PenLineJoin.Round,
                StrokeStartLineCap = PenLineCap.Round,
                StrokeEndLineCap = PenLineCap.Round,
                Fill = Brushes.Transparent,
                Width = 14,
                Height = 14,
                Stretch = Stretch.Uniform
            };
            _eyedropperBtn.Content = _eyedropperIcon;
            Grid.SetColumn(_eyedropperBtn, 4);
            codeRow.Children.Add(_eyedropperBtn);
            right.Children.Add(codeRow);

            _glassCard = new Border
            {
                Background = _tokens.CardBg,
                BorderBrush = _tokens.BorderSubtle,
                BorderThickness = new Thickness(1),
                CornerRadius = new CornerRadius(8),
                Padding = new Thickness(10, 7, 10, 6),
                Margin = new Thickness(0, 0, 0, 9),
                Child = MakeGlassSliderRow("Clear  \u2192  Frosted", _state.GlassFrost, _state.GlassEnabled,
                    out _renderSliderVisual, out _refreshSliderTheme, (v, isDrag) =>
                    {
                        _draggingFrost = isDrag;
                        Dispatch(new SetFrostLevelMsg { Frost = v });
                    })
            };
            right.Children.Add(_glassCard);

            var recStack = new StackPanel();
            var recHdr = new DockPanel { Margin = new Thickness(0, 0, 0, 5) };
            _saveRecentBtn = new Button
            {
                Content = "+ Save",
                Background = Brushes.Transparent,
                BorderThickness = new Thickness(0),
                Foreground = _tokens.AccentBrush,
                FontSize = 11.5,
                FontWeight = FontWeights.SemiBold,
                Cursor = Cursors.Hand
            };
            _saveRecentBtn.Click += (s, e) =>
            {
                string hx = ColorMath.ToHex(CurrentColor());
                PushRecentColor(hx);
                _svc.Worker.SaveRecentAsync(hx, _state.GlassEnabled, _state.GlassFrost);
                RebuildRecentSwatches();
                _saveRecentBtn.Content = "Saved \u2713";
                if (_saveFeedbackTimer == null)
                {
                    _saveFeedbackTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(1100) };
                    _saveFeedbackTimer.Tick += (ts, te) => { _saveFeedbackTimer.Stop(); _saveRecentBtn.Content = "+ Save"; };
                }
                _saveFeedbackTimer.Stop();
                _saveFeedbackTimer.Start();
            };
            DockPanel.SetDock(_saveRecentBtn, Dock.Right);
            recHdr.Children.Add(_saveRecentBtn);
            _recentHdrText = new TextBlock
            {
                Text = "Recent colors",
                Foreground = _tokens.TextSecondary,
                FontSize = 11.5,
                FontWeight = FontWeights.SemiBold,
                VerticalAlignment = VerticalAlignment.Center
            };
            recHdr.Children.Add(_recentHdrText);
            recStack.Children.Add(recHdr);

            _recentPanel = new StackPanel { Orientation = Orientation.Horizontal };
            RebuildRecentSwatches();
            recStack.Children.Add(_recentPanel);
            right.Children.Add(recStack);

            Grid.SetColumn(right, 2);
            cols.Children.Add(right);

            outer.Children.Add(cols);
            _rootBorder.Child = outer;
            Content = _rootBorder;
        }

        // --- Lazy Options Dropdown (All Production Items) ---
        private void EnsureOptionsPopupCreated()
        {
            if (_optionsPopup != null) return;
            _optionsMenuStack = new StackPanel();
            _optionsPopBorder = new Border
            {
                Background = _tokens.MenuBg,
                BorderBrush = _tokens.BorderStrong,
                BorderThickness = new Thickness(1),
                CornerRadius = new CornerRadius(8),
                Padding = new Thickness(4),
                MinWidth = 224,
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
                Child = _optionsPopBorder
            };
            _optionsPopup.Closed += (s, e) =>
            {
                _optionsPopupClosedAt = DateTime.UtcNow;
                if (_state.OptionsMenuOpen) Dispatch(new ToggleOptionsMenuMsg { Open = false });
                if (IsActive && Keyboard.FocusedElement == null) Focus();
            };
        }

        private void ToggleOptionsDropdown()
        {
            EnsureOptionsPopupCreated();
            if (_optionsPopup.IsOpen)
            {
                Dispatch(new ToggleOptionsMenuMsg { Open = false });
                return;
            }
            if ((DateTime.UtcNow - _optionsPopupClosedAt).TotalMilliseconds < 220) return;
            RebuildOptionsMenu();
            Dispatch(new ToggleOptionsMenuMsg { Open = true });
        }

        private void RebuildOptionsMenu()
        {
            _optionsMenuStack.Children.Clear();
            AddMenuRow(_state.DynamicEnabled ? "\u2713" : "", "Dynamic thumbnail", () =>
            {
                Dispatch(new ToggleDynamicMsg());
                Dispatch(new ToggleOptionsMenuMsg { Open = false });
            });
            AddMenuRow(NativeWin11.IsWatcherRunning() ? "\u2713" : "", "Background watcher", () =>
            {
                bool running = NativeWin11.IsWatcherRunning();
                _svc.Worker.RunBackgroundPython(@"engine\watcher.py", running ? "--stop" : "", !running);
                Dispatch(new ToggleOptionsMenuMsg { Open = false });
            });
            if (!_svc.IsStorePackage)
            {
                AddMenuRow(StoreStartupTask.HasLegacyRunKey() ? "\u2713" : "", "Start watcher with Windows", () =>
                {
                    bool on = StoreStartupTask.HasLegacyRunKey();
                    _svc.Worker.RunBackgroundPython(@"engine\context_menu.py", on ? "startup-off" : "startup-on", false);
                    if (!on && !NativeWin11.IsWatcherRunning())
                        _svc.Worker.RunBackgroundPython(@"engine\watcher.py", "", true);
                    Dispatch(new ToggleOptionsMenuMsg { Open = false });
                });
            }

            if (_state.TargetFolders != null && _state.TargetFolders.Count > 0)
            {
                AddMenuSeparator();
                AddMenuRow("", "Refresh thumbnail", () =>
                {
                    Dispatch(new ToggleOptionsMenuMsg { Open = false });
                    Dispatch(new RequestFolderVerbMsg { Verb = "refresh", OkLabel = "\u2713 Refreshed" });
                });
                AddMenuRow("", "Reset to default folder", () =>
                {
                    Dispatch(new ToggleOptionsMenuMsg { Open = false });
                    Dispatch(new RequestFolderVerbMsg { Verb = "reset", OkLabel = "\u2713 Reset" });
                });
            }

            AddMenuSeparator();
            if (!_svc.IsStorePackage)
            {
                AddMenuRow(IsModernMenuInstalled() ? "\u2713" : "", "Win11 modern right-click", () =>
                {
                    bool on = IsModernMenuInstalled();
                    Dispatch(new ToggleOptionsMenuMsg { Open = false });
                    _svc.Worker.RunBackgroundPython(@"engine\context_menu.py", on ? "uninstall-modern" : "install-modern", false);
                });
            }
            AddMenuRow(IsClassicMenuInstalled() ? "\u2713" : "", "Classic right-click menu", () =>
            {
                bool on = IsClassicMenuInstalled();
                Dispatch(new ToggleOptionsMenuMsg { Open = false });
                _svc.Worker.RunBackgroundPython(@"engine\context_menu.py", on ? "uninstall" : "install", false);
            });
            AddMenuSeparator();
            AddMenuRow("", "Folder Color Settings...", () =>
            {
                Dispatch(new ToggleOptionsMenuMsg { Open = false });
                if (_svc.IsStorePackage && StoreStartupTask.TryLaunchPackagedControlCenter(_svc.DataDir))
                    return;
                string exe = System.IO.Path.Combine(_svc.ExecRoot, "shell_ext", "FluentColorFlyout.exe");
                if (!File.Exists(exe)) exe = Process.GetCurrentProcess().MainModule.FileName;
                UnpackagedLauncher.Run(exe, "--settings", _svc.ExecRoot, false, false, 5000);
            });
        }

        private static bool IsClassicMenuInstalled()
        {
            try { using (var k = Registry.CurrentUser.OpenSubKey(@"Software\Classes\Directory\shell\FluentFolderColor")) return k != null; }
            catch { return false; }
        }

        private static bool IsModernMenuInstalled()
        {
            try
            {
                using (var k = Registry.CurrentUser.OpenSubKey(@"Software\Classes\Local Settings\Software\Microsoft\Windows\CurrentVersion\AppModel\Repository\Packages"))
                    return k != null && k.GetSubKeyNames().Any(n => n.StartsWith("FluentDynamicFolderIcons.ShellExt_", StringComparison.OrdinalIgnoreCase));
            }
            catch { return false; }
        }

        private void AddMenuSeparator()
        {
            _optionsMenuStack.Children.Add(new Border { Height = 1, Background = _tokens.BorderSubtle, Margin = new Thickness(8, 4, 8, 4) });
        }

        private void AddMenuRow(string prefix, string label, Action onClick)
        {
            var b = new Border { Background = Brushes.Transparent, CornerRadius = new CornerRadius(5), Padding = new Thickness(8, 6, 10, 6), Cursor = Cursors.Hand };
            var g = new Grid();
            g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(20) });
            g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            var p = new TextBlock { Text = prefix, Foreground = _tokens.AccentBrush, FontSize = 12, FontWeight = FontWeights.Bold, VerticalAlignment = VerticalAlignment.Center };
            var t = new TextBlock { Text = label, Foreground = _tokens.TextPrimary, FontSize = 12, VerticalAlignment = VerticalAlignment.Center };
            Grid.SetColumn(p, 0); Grid.SetColumn(t, 1);
            g.Children.Add(p); g.Children.Add(t);
            b.Child = g;
            b.MouseEnter += (s, e) => b.Background = _tokens.ControlHoverBg;
            b.MouseLeave += (s, e) => b.Background = Brushes.Transparent;
            b.MouseLeftButtonUp += (s, e) => onClick();
            _optionsMenuStack.Children.Add(b);
        }

        private Color CurrentColor() { return ColorMath.HsvToColor(_state.Hue, _state.Sat, _state.Val); }

        private void UpdateSv(Point pt)
        {
            double s = Math.Max(0.0, Math.Min(1.0, pt.X / Math.Max(1.0, _svCanvas.ActualWidth)));
            double v = 1.0 - Math.Max(0.0, Math.Min(1.0, pt.Y / Math.Max(1.0, _svCanvas.ActualHeight)));
            Dispatch(new SetColorHsvMsg { Hue = _state.Hue, Sat = s, Val = v });
        }

        private void UpdateHue(Point pt)
        {
            double half = _hueThumb.Width / 2.0;
            double usable = Math.Max(1.0, _hueCanvas.ActualWidth - _hueThumb.Width);
            double h = Math.Max(0.0, Math.Min(0.9999, (pt.X - half) / usable));
            Dispatch(new SetColorHsvMsg { Hue = h, Sat = _state.Sat, Val = _state.Val });
        }

        private void PositionThumbs()
        {
            if (_svCanvas != null && _svCanvas.ActualWidth > 0 && _svCanvas.ActualHeight > 0)
            {
                Canvas.SetLeft(_svThumb, _state.Sat * _svCanvas.ActualWidth - _svThumb.Width / 2.0);
                Canvas.SetTop(_svThumb, (1.0 - _state.Val) * _svCanvas.ActualHeight - _svThumb.Height / 2.0);
            }
            if (_hueCanvas != null && _hueCanvas.ActualWidth > 0 && _hueCanvas.ActualHeight > 0)
            {
                Canvas.SetLeft(_hueThumb, _state.Hue * (_hueCanvas.ActualWidth - _hueThumb.Width));
                Canvas.SetTop(_hueThumb, (_hueCanvas.ActualHeight - _hueThumb.Height) / 2.0);
            }
        }

        private void UpdateColorVisuals(bool skipCodeInput = false)
        {
            if (_svHueRect == null) return;
            Color pure = ColorMath.HsvToColor(_state.Hue, 1.0, 1.0);
            Color cur = CurrentColor();
            _svHueRect.Fill = ColorMath.FrozenSolid(pure);
            _hueThumb.Fill = ColorMath.FrozenSolid(pure);
            _svThumb.Fill = ColorMath.FrozenSolid(cur);
            PositionThumbs();
            if (!skipCodeInput) UpdateCodeInputText();
            if (_bigFolder != null)
            {
                int animFrost = Math.Max(0, Math.Min(100, (int)Math.Round(_frostSpring.X)));
                _bigFolder.Update(AnimatedFolderColor(), _state.GlassEnabled, animFrost, _state.DynamicEnabled);
            }
            if (_previewMeta != null)
            {
                _previewMeta.Text = _state.GlassEnabled
                    ? string.Format("{0} ({1}%)", FrostScale.Label(_state.GlassFrost), _state.GlassFrost)
                    : ("Solid  \u2022  " + ColorMath.ToHex(cur));
            }
        }

        private void UpdateCodeInputText()
        {
            if (_codeInput == null || _updatingInputs) return;
            _updatingInputs = true;
            try
            {
                Color c = CurrentColor();
                _codeInput.Text = _state.RgbMode
                    ? string.Format("{0}, {1}, {2}", c.R, c.G, c.B)
                    : ColorMath.ToHex(c);
            }
            finally { _updatingInputs = false; }
        }

        private void OnCodeChanged(object sender, TextChangedEventArgs e)
        {
            if (_updatingInputs) return;
            string txt = _codeInput.Text.Trim();
            Color parsed;
            bool ok = _state.RgbMode ? ColorMath.TryParseRgb(txt, out parsed) : ColorMath.TryParseHex(txt, out parsed);
            if (ok)
            {
                _updatingInputs = true;
                try
                {
                    double h, s, v;
                    ColorMath.RgbToHsv(parsed.R, parsed.G, parsed.B, out h, out s, out v);
                    var res = FlyoutReducer.Reduce(_state, new SetColorHsvMsg { Hue = h, Sat = s, Val = v });
                    _state = res.State;
                    RetargetColorSprings(parsed, animate: true);
                    UpdateColorVisuals(skipCodeInput: true);
                }
                finally { _updatingInputs = false; }
            }
        }

        private void TriggerScreenEyedropper()
        {
            if (_optionsPopup != null && _optionsPopup.IsOpen)
                _optionsPopup.IsOpen = false;
            _inModalDialog = true;
            Color? picked = null;
            try
            {
                picked = ScreenEyedropperWindow.Pick(this);
            }
            finally
            {
                _inModalDialog = false;
            }
            if (picked.HasValue)
            {
                double h, s, v;
                ColorMath.RgbToHsv(picked.Value.R, picked.Value.G, picked.Value.B, out h, out s, out v);
                Dispatch(new SetColorHsvMsg { Hue = h, Sat = s, Val = v });
            }
            try { Activate(); Focus(); } catch { }
            ResetActiveTimerIfVisible();
        }

        private void RebuildRecentSwatches()
        {
            if (_recentPanel == null) return;
            _recentPanel.Children.Clear();
            const double size = 20.0;
            const double outerSize = 26.0;
            foreach (string hex in _recentColors.Take(8))
            {
                Color c;
                if (!ColorMath.TryParseHex(hex, out c)) continue;
                string hCopy = hex.ToUpperInvariant();
                bool recIsGlass = false;
                _recentGlass.TryGetValue(hCopy, out recIsGlass);
                int savedFrost;
                bool hasFrost = _recentFrost.TryGetValue(hCopy, out savedFrost);
                bool isPinned = _pinnedColors.Contains(hCopy);

                var tip = hCopy;
                if (recIsGlass) tip += hasFrost ? string.Format(" (Glass {0}%)", savedFrost) : " (Glass)";
                if (isPinned) tip += " \u2022 Pinned";
                tip += " (Right-click to manage)";

                var swatchGrid = new Grid { Width = outerSize - 3, Height = outerSize - 3 };
                swatchGrid.Children.Add(new Ellipse
                {
                    Width = size, Height = size,
                    HorizontalAlignment = HorizontalAlignment.Center,
                    VerticalAlignment = VerticalAlignment.Center,
                    Fill = ColorMath.FrozenSolid(recIsGlass ? Color.FromArgb(0xB8, c.R, c.G, c.B) : c),
                    Stroke = ColorMath.FrozenSolid(recIsGlass ? Color.FromArgb(0xCC, 0xFF, 0xFF, 0xFF) : Color.FromArgb(55, 255, 255, 255)),
                    StrokeThickness = recIsGlass ? 1.4 : 1.0
                });

                if (isPinned)
                {
                    swatchGrid.Children.Add(new Ellipse
                    {
                        Width = 6, Height = 6,
                        HorizontalAlignment = HorizontalAlignment.Right,
                        VerticalAlignment = VerticalAlignment.Top,
                        Margin = new Thickness(0, 0, 0, 0),
                        Fill = _tokens.AccentBrush,
                        Stroke = ColorMath.FrozenSolid(_tokens.Dark ? Color.FromRgb(0x1E, 0x1E, 0x22) : Colors.White),
                        StrokeThickness = 1.0,
                        IsHitTestVisible = false
                    });
                }

                Brush restBorder = isPinned ? _tokens.AccentBrush : Brushes.Transparent;
                var outer = new Border
                {
                    Width = outerSize, Height = outerSize, CornerRadius = new CornerRadius(outerSize / 2.0),
                    BorderBrush = restBorder, BorderThickness = new Thickness(1.5),
                    Margin = new Thickness(0, 0, 4, 0), Cursor = Cursors.Hand,
                    ToolTip = tip,
                    Child = swatchGrid
                };

                var ctxMenu = new ContextMenu
                {
                    Background = _tokens.MenuBg,
                    BorderBrush = _tokens.BorderStrong,
                    BorderThickness = new Thickness(1),
                    Foreground = _tokens.TextPrimary
                };
                var miPin = new MenuItem
                {
                    Header = isPinned ? "Unpin color" : "Pin to front",
                    Foreground = _tokens.TextPrimary,
                    Background = Brushes.Transparent
                };
                miPin.Click += (s, e) => TogglePinRecentLocal(hCopy);
                var miRem = new MenuItem
                {
                    Header = "Remove",
                    Foreground = _tokens.TextPrimary,
                    Background = Brushes.Transparent
                };
                miRem.Click += (s, e) => RemoveRecentLocal(hCopy);
                ctxMenu.Items.Add(miPin);
                ctxMenu.Items.Add(miRem);
                ctxMenu.Opened += (s, e) => { _inModalDialog = true; };
                ctxMenu.Closed += (s, e) => { _inModalDialog = false; ResetActiveTimerIfVisible(); };
                outer.ContextMenu = ctxMenu;

                outer.MouseEnter += (s, e) => outer.BorderBrush = isPinned ? Brushes.White : _tokens.AccentBrush;
                outer.MouseLeave += (s, e) => outer.BorderBrush = restBorder;
                outer.MouseLeftButtonUp += (s, e) =>
                {
                    double h, sv, v;
                    ColorMath.RgbToHsv(c.R, c.G, c.B, out h, out sv, out v);
                    bool savedGlass;
                    bool? gOpt = _recentGlass.TryGetValue(hCopy, out savedGlass) ? (bool?)savedGlass : null;
                    int rf;
                    int? fOpt = _recentFrost.TryGetValue(hCopy, out rf) ? (int?)rf : null;
                    Dispatch(new PickRecentColorMsg { Hue = h, Sat = sv, Val = v, Glass = gOpt, Frost = fOpt });
                };
                _recentPanel.Children.Add(outer);
            }
        }

        private void TogglePinRecentLocal(string hex)
        {
            hex = hex.Trim().ToUpperInvariant();
            if (!hex.StartsWith("#")) hex = "#" + hex;

            var pinnedList = _recentColors.Where(x => _pinnedColors.Contains(x)).ToList();
            if (_pinnedColors.Contains(hex))
            {
                _pinnedColors.Remove(hex);
                pinnedList.RemoveAll(x => string.Equals(x, hex, StringComparison.OrdinalIgnoreCase));
            }
            else
            {
                pinnedList.RemoveAll(x => string.Equals(x, hex, StringComparison.OrdinalIgnoreCase));
                pinnedList.Insert(0, hex);
                if (pinnedList.Count > 4) pinnedList = pinnedList.Take(4).ToList();
                _pinnedColors = new HashSet<string>(pinnedList, StringComparer.OrdinalIgnoreCase);
            }

            var unpinned = _recentColors.Where(x => !_pinnedColors.Contains(x)).ToList();
            if (!_pinnedColors.Contains(hex) && !unpinned.Any(x => string.Equals(x, hex, StringComparison.OrdinalIgnoreCase)))
                unpinned.Insert(0, hex);

            var merged = new List<string>(pinnedList);
            merged.AddRange(unpinned);
            _recentColors = merged.Take(8).ToList();
            RebuildRecentSwatches();
            _svc.Worker.PinRecentAsync(hex);
        }

        private void RemoveRecentLocal(string hex)
        {
            hex = hex.Trim().ToUpperInvariant();
            if (!hex.StartsWith("#")) hex = "#" + hex;
            _recentColors.RemoveAll(x => string.Equals(x, hex, StringComparison.OrdinalIgnoreCase));
            _pinnedColors.Remove(hex);
            _recentGlass.Remove(hex);
            _recentFrost.Remove(hex);
            RebuildRecentSwatches();
            _svc.Worker.RemoveRecentAsync(hex);
        }

        private void PushRecentColor(string hex)
        {
            hex = hex.Trim().ToUpperInvariant();
            if (!hex.StartsWith("#")) hex = "#" + hex;
            var pinnedList = _recentColors.Where(x => _pinnedColors.Contains(x)).Take(4).ToList();
            var pinnedSet = new HashSet<string>(pinnedList, StringComparer.OrdinalIgnoreCase);
            var unpinned = _recentColors
                .Where(x => !pinnedSet.Contains(x) && !string.Equals(x, hex, StringComparison.OrdinalIgnoreCase))
                .ToList();
            if (!pinnedSet.Contains(hex))
                unpinned.Insert(0, hex);
            var merged = new List<string>(pinnedList);
            merged.AddRange(unpinned);
            _recentColors = merged.Take(8).ToList();
            _recentGlass[hex] = _state.GlassEnabled;
            _recentFrost[hex] = _state.GlassFrost;
        }

        private void TriggerApply()
        {
            if (_state.TargetFolders == null || _state.TargetFolders.Count == 0)
            {
                _inModalDialog = true;
                try
                {
                    string picked = FolderPickerHelper.BrowseFolder("Choose a folder to apply this color to (or right-click any folder in File Explorer)");
                    if (!string.IsNullOrEmpty(picked))
                    {
                        _state.TargetFolders = new[] { picked };
                        SyncViewFromState();
                        Dispatch(new RequestApplyMsg());
                        return;
                    }
                }
                finally { _inModalDialog = false; }

                string hx = ColorMath.ToHex(CurrentColor());
                PushRecentColor(hx);
                RebuildRecentSwatches();
                _svc.Worker.SaveRecentAsync(hx, _state.GlassEnabled, _state.GlassFrost);
                FlashApplyFeedback("\u2713 Saved");
                return;
            }
            Dispatch(new RequestApplyMsg());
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
                    if (_state.Phase == HostPhase.Visible) _applyBtn.Content = "Apply color";
                };
            }
            _appliedFeedbackTimer.Stop();
            _appliedFeedbackTimer.Start();
        }

        private Button MakeWinUIButton(string text, bool primary, Action onClick, double height, double fontSize, double radius = 6)
        {
            var btn = new Button
            {
                Content = text,
                Background = primary ? _tokens.AccentBrush : _tokens.ControlBg,
                Foreground = primary ? _tokens.AccentTextBrush : _tokens.TextPrimary,
                BorderBrush = _tokens.BorderSubtle,
                BorderThickness = new Thickness(primary ? 0 : 1),
                Height = height, FontSize = fontSize, FontWeight = FontWeights.SemiBold, Cursor = Cursors.Hand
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
            btn.MouseEnter += (s, e) => btn.Background = primary ? _tokens.AccentHoverBrush : _tokens.ControlHoverBg;
            btn.MouseLeave += (s, e) => btn.Background = primary ? _tokens.AccentBrush : _tokens.ControlBg;
            btn.Click += (s, e) => onClick();
            return btn;
        }

        private Border MakeSegmentedPill(string leftText, string rightText, bool initialRight, out Action<double, bool> renderVisual, out Action refreshTheme, Action<bool> onChanged)
        {
            bool curRight = initialRight;
            double curPos = initialRight ? 1.0 : 0.0;
            var outer = new Border
            {
                Background = _tokens.PillTrackBg, BorderBrush = _tokens.BorderSubtle, BorderThickness = new Thickness(1),
                CornerRadius = new CornerRadius(7), Padding = new Thickness(2.5), Height = 30
            };
            var host = new Grid { ClipToBounds = true };

            // Single sliding active pill indicator driven by SnappyPill spring
            var pillTranslate = new TranslateTransform(0, 0);
            var activePill = new Border
            {
                Background = _tokens.PillActiveBg,
                CornerRadius = new CornerRadius(5),
                HorizontalAlignment = HorizontalAlignment.Left,
                VerticalAlignment = VerticalAlignment.Stretch,
                IsHitTestVisible = false,
                RenderTransform = pillTranslate
            };
            host.Children.Add(activePill);

            var grid = new Grid();
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });

            var bLeft = new Border { CornerRadius = new CornerRadius(5), Background = Brushes.Transparent, Cursor = Cursors.Hand };
            var lblLeft = new TextBlock { Text = leftText, FontSize = 11.5, FontWeight = FontWeights.SemiBold, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center };
            bLeft.Child = lblLeft;
            Grid.SetColumn(bLeft, 0);

            var bRight = new Border { CornerRadius = new CornerRadius(5), Background = Brushes.Transparent, Cursor = Cursors.Hand };
            var lblRight = new TextBlock { Text = rightText, FontSize = 11.5, FontWeight = FontWeights.SemiBold, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center };
            bRight.Child = lblRight;
            Grid.SetColumn(bRight, 1);

            grid.Children.Add(bLeft); grid.Children.Add(bRight);
            host.Children.Add(grid);
            outer.Child = host;

            Action<double, bool> applyVisual = (pos, isRight) =>
            {
                curPos = pos;
                curRight = isRight;
                outer.Background = _tokens.PillTrackBg;
                outer.BorderBrush = _tokens.BorderSubtle;
                activePill.Background = _tokens.PillActiveBg;
                double halfW = host.ActualWidth / 2.0;
                if (halfW > 0)
                {
                    activePill.Width = halfW;
                    pillTranslate.X = Math.Max(-0.08, Math.Min(1.08, pos)) * halfW;
                }
                bLeft.Background = Brushes.Transparent;
                bRight.Background = Brushes.Transparent;
                lblLeft.Foreground = isRight ? _tokens.TextSecondary : _tokens.TextPrimary;
                lblRight.Foreground = isRight ? _tokens.TextPrimary : _tokens.TextSecondary;
            };
            host.SizeChanged += (s, e) => applyVisual(curPos, curRight);
            applyVisual(curPos, initialRight);
            renderVisual = applyVisual;
            refreshTheme = () => applyVisual(curPos, curRight);

            bLeft.MouseEnter += (s, e) => { if (curRight) bLeft.Background = _tokens.PillHoverBg; };
            bLeft.MouseLeave += (s, e) => { bLeft.Background = Brushes.Transparent; };
            bRight.MouseEnter += (s, e) => { if (!curRight) bRight.Background = _tokens.PillHoverBg; };
            bRight.MouseLeave += (s, e) => { bRight.Background = Brushes.Transparent; };

            bLeft.MouseLeftButtonUp += (s, e) => { if (!curRight) return; onChanged(false); };
            bRight.MouseLeftButtonUp += (s, e) => { if (curRight) return; onChanged(true); };
            return outer;
        }

        private static double FrostToTrackFraction(double frost)
        {
            var levels = FrostScale.Levels;
            if (frost <= levels[0]) return 0.0;
            int last = levels.Length - 1;
            if (frost >= levels[last]) return 1.0;
            for (int i = 0; i < last; i++)
            {
                if (frost <= levels[i + 1])
                {
                    double seg = (frost - levels[i]) / Math.Max(1.0, (double)(levels[i + 1] - levels[i]));
                    return (i + seg) / (double)last;
                }
            }
            return 1.0;
        }

        private UIElement MakeGlassSliderRow(string label, int initialVal, bool initialEnabled, out Action<double, int, bool> renderVisual, out Action refreshTheme, Action<int, bool> onChanged)
        {
            int curIdx = FrostScale.IndexOf(initialVal);
            double curAnimFrost = FrostScale.Levels[curIdx];
            bool isEnabled = initialEnabled;
            var container = new StackPanel();
            var top = new DockPanel { Margin = new Thickness(0, 0, 0, 3) };
            var valLbl = new TextBlock
            {
                Text = FrostScale.Levels[curIdx] + "%", Foreground = _tokens.AccentBrush,
                FontSize = 11, FontWeight = FontWeights.SemiBold, FontFamily = new FontFamily("Cascadia Mono, Consolas, Segoe UI"),
                VerticalAlignment = VerticalAlignment.Center
            };
            DockPanel.SetDock(valLbl, Dock.Right);
            top.Children.Add(valLbl);
            var titleLbl = new TextBlock { Text = label, Foreground = _tokens.TextSecondary, FontSize = 11.5, VerticalAlignment = VerticalAlignment.Center };
            top.Children.Add(titleLbl);
            container.Children.Add(top);

            var trackGrid = new Grid { Height = 24, Background = Brushes.Transparent, Cursor = Cursors.Hand };
            var bgTrack = new Border { Height = 4, CornerRadius = new CornerRadius(2), Background = _tokens.BorderStrong, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(8, 0, 8, 0), IsHitTestVisible = false };
            var fillTrack = new Border { Height = 4, CornerRadius = new CornerRadius(2), Background = _tokens.AccentBrush, HorizontalAlignment = HorizontalAlignment.Left, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(8, 0, 8, 0), IsHitTestVisible = false };

            var dotsCanvas = new Canvas { Background = Brushes.Transparent, IsHitTestVisible = false };
            var dots = new Ellipse[FrostScale.Levels.Length];
            for (int i = 0; i < FrostScale.Levels.Length; i++)
            {
                dots[i] = new Ellipse { Width = 3.5, Height = 3.5, Fill = _tokens.DotOff };
                dotsCanvas.Children.Add(dots[i]);
            }

            var thumbOuter = new Grid { Width = 17, Height = 17, IsHitTestVisible = false };
            var thumbRing = new Ellipse { Width = 17, Height = 17, Fill = _tokens.SliderThumbFill, Stroke = _tokens.BorderStrong, StrokeThickness = 1 };
            var thumbCore = new Ellipse { Width = 9.5, Height = 9.5, Fill = _tokens.AccentBrush };
            thumbOuter.Children.Add(thumbRing); thumbOuter.Children.Add(thumbCore);
            dotsCanvas.Children.Add(thumbOuter);

            trackGrid.Children.Add(bgTrack); trackGrid.Children.Add(fillTrack); trackGrid.Children.Add(dotsCanvas);

            bool pointerDown = false;
            Point downPt = new Point();
            bool activeDrag = false;

            Action updateVisual = () =>
            {
                valLbl.Text = FrostScale.Levels[curIdx] + "%";
                valLbl.Foreground = isEnabled ? _tokens.AccentBrush : _tokens.DisabledGray;
                titleLbl.Foreground = isEnabled ? _tokens.TextSecondary : _tokens.DisabledGray;
                bgTrack.Background = _tokens.BorderStrong;
                fillTrack.Background = isEnabled ? _tokens.AccentBrush : _tokens.DisabledGray;
                thumbRing.Fill = _tokens.SliderThumbFill;
                thumbRing.Stroke = _tokens.BorderStrong;
                thumbCore.Fill = isEnabled ? _tokens.AccentBrush : _tokens.DisabledGray;
                container.Opacity = isEnabled ? 1.0 : 0.46;
                trackGrid.IsEnabled = isEnabled;
                trackGrid.Cursor = isEnabled ? Cursors.Hand : Cursors.Arrow;

                double w = trackGrid.ActualWidth, h = trackGrid.ActualHeight;
                if (w <= 20) return;
                double left = 8.5, usable = w - 17.0;
                double frac = FrostToTrackFraction(curAnimFrost);
                fillTrack.Width = Math.Max(0, frac * usable);
                for (int i = 0; i < FrostScale.Levels.Length; i++)
                {
                    double dotFrac = i / (double)(FrostScale.Levels.Length - 1);
                    double x = left + dotFrac * usable;
                    Canvas.SetLeft(dots[i], x - 1.75);
                    Canvas.SetTop(dots[i], (h - 3.5) / 2.0);
                    dots[i].Fill = (isEnabled && dotFrac <= frac + 0.001) ? _tokens.DotOn : _tokens.DotOff;
                }
                Canvas.SetLeft(thumbOuter, left + frac * usable - 8.5);
                Canvas.SetTop(thumbOuter, (h - 17.0) / 2.0);
            };

            renderVisual = (animFrost, targetVal, en) =>
            {
                curAnimFrost = animFrost;
                curIdx = FrostScale.IndexOf(targetVal);
                isEnabled = en;
                updateVisual();
            };
            refreshTheme = updateVisual;

            Action<Point, bool> applyPt = (pt, isDrag) =>
            {
                if (!isEnabled) return;
                double usable = Math.Max(1.0, trackGrid.ActualWidth - 17.0);
                double frac = Math.Max(0.0, Math.Min(1.0, (pt.X - 8.5) / usable));
                int idx = (int)Math.Round(frac * (FrostScale.Levels.Length - 1));
                if (idx != curIdx)
                {
                    curIdx = idx;
                    onChanged(FrostScale.Levels[curIdx], isDrag);
                }
            };

            trackGrid.SizeChanged += (s, e) => updateVisual();
            trackGrid.MouseLeftButtonDown += (s, e) =>
            {
                if (!isEnabled) return;
                pointerDown = true;
                activeDrag = false;
                downPt = e.GetPosition(trackGrid);
                trackGrid.CaptureMouse();
                // Discrete click glides smoothly via FrostSlider spring
                applyPt(downPt, false);
            };
            trackGrid.MouseMove += (s, e) =>
            {
                if (!pointerDown) return;
                Point pt = e.GetPosition(trackGrid);
                if (!activeDrag && Math.Abs(pt.X - downPt.X) >= 3.0) activeDrag = true;
                if (activeDrag) applyPt(pt, true);
            };
            trackGrid.MouseLeftButtonUp += (s, e) => { pointerDown = false; activeDrag = false; _draggingFrost = false; trackGrid.ReleaseMouseCapture(); };
            trackGrid.LostMouseCapture += (s, e) => { pointerDown = false; activeDrag = false; _draggingFrost = false; };
            updateVisual();

            container.Children.Add(trackGrid);
            return container;
        }

        private static string GetStr(Dictionary<string, object> d, string key) { object v; return d.TryGetValue(key, out v) ? (v as string) : null; }
        private static int? GetInt(Dictionary<string, object> d, string key) { object v; return (d.TryGetValue(key, out v) && v is double) ? (int?)((int)Math.Round((double)v)) : null; }
        private static double GetDouble(Dictionary<string, object> d, string key, double def) { object v; return (d.TryGetValue(key, out v) && v is double) ? (double)v : def; }
    }
}
