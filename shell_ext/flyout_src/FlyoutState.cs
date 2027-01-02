// Folder Color v2.4.0.0 — Production (Pure State + Msg -> Cmds Reducer)
// Blood-Inspired Blueprint: pkg/ui State + Msg -> Cmds Reducer -> FlyoutState.cs
// Pure, deterministic state machine. Zero Win32/WPF calls inside Reduce().

using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;

namespace FolderColor.Flyout.V1
{
    public enum HostPhase
    {
        WarmHidden,   // Pre-warmed off-screen; 15s idle self-exit timer running
        Visible,      // Active on screen for TargetFolders
        Applying,     // Waiting on worker_stdio.py / Tier-1 staging gate
        Exited        // Process shutting down cleanly
    }

    public sealed class FlyoutState
    {
        public HostPhase Phase { get; set; }
        public IReadOnlyList<string> TargetFolders { get; set; }
        public int? AnchorX { get; set; }
        public int? AnchorY { get; set; }
        public bool DarkMode { get; set; }

        public double Hue { get; set; }          // [0, 1)
        public double Sat { get; set; }          // [0, 1]
        public double Val { get; set; }          // [0, 1]
        public bool DynamicEnabled { get; set; }
        public bool GlassEnabled { get; set; }
        public int GlassFrost { get; set; }      // Snapped to FrostScale.Levels
        public bool RgbMode { get; set; }
        public bool ArmedToDismiss { get; set; }
        public bool OptionsMenuOpen { get; set; }
        public bool StagingReady { get; set; }
        public int PendingApplySeq { get; set; }

        public static FlyoutState InitialWarm(bool darkMode, bool stagingReady)
        {
            return new FlyoutState
            {
                Phase = HostPhase.WarmHidden,
                TargetFolders = new string[0],
                DarkMode = darkMode,
                Hue = 243.0 / 360.0,
                Sat = 0.69,
                Val = 0.90,
                DynamicEnabled = true,
                GlassEnabled = false,
                GlassFrost = 62,
                RgbMode = false,
                ArmedToDismiss = false,
                OptionsMenuOpen = false,
                StagingReady = stagingReady,
                PendingApplySeq = 0
            };
        }

        public FlyoutState Clone() { return (FlyoutState)MemberwiseClone(); }
    }

    // --- Messages (Inputs) ---
    public abstract class FlyoutMsg { }

    public sealed class SummonMsg : FlyoutMsg
    {
        public string RequestId;
        public int? AnchorX;
        public int? AnchorY;
        public IReadOnlyList<string> Folders;
        public bool DarkMode;
        public double InitialHue, InitialSat, InitialVal;
        public bool InitialDynamic, InitialGlass;
        public int InitialFrost;
        public double SentQpcMs;
    }

    public sealed class ArmDismissMsg : FlyoutMsg { }
    public sealed class SetColorHsvMsg : FlyoutMsg { public double Hue, Sat, Val; }
    public sealed class PickPresetColorMsg : FlyoutMsg { public double Hue, Sat, Val; }
    public sealed class PickRecentColorMsg : FlyoutMsg { public double Hue, Sat, Val; public bool? Glass; public int? Frost; }
    public sealed class SetGlassModeMsg : FlyoutMsg { public bool Glass; }
    public sealed class SetFrostLevelMsg : FlyoutMsg { public int Frost; }
    public sealed class ToggleDynamicMsg : FlyoutMsg { }
    public sealed class ToggleRgbModeMsg : FlyoutMsg { }
    public sealed class ToggleOptionsMenuMsg : FlyoutMsg { public bool Open; }
    public sealed class RequestApplyMsg : FlyoutMsg { }
    public sealed class RequestFolderVerbMsg : FlyoutMsg { public string Verb; public string OkLabel; }
    public sealed class ApplyCompletedMsg : FlyoutMsg { public int Seq; public bool Ok; public string Message; public string OkLabel; }
    public sealed class StagingCompletedMsg : FlyoutMsg { public bool Ok; }
    public sealed class WindowDeactivatedMsg : FlyoutMsg { }
    public sealed class EscapePressedMsg : FlyoutMsg { }
    public sealed class CloseRequestedMsg : FlyoutMsg { }
    public sealed class ActiveInactivityTimeoutMsg : FlyoutMsg { }
    public sealed class WarmIdleTimeoutMsg : FlyoutMsg { }
    public sealed class ShutdownMsg : FlyoutMsg { }

    // --- Commands (Side Effects Executed at the Boundary) ---
    public abstract class FlyoutCmd { }

    public sealed class ShowAndPositionWindowCmd : FlyoutCmd { public int? X; public int? Y; public bool ThemeChanged; }
    public sealed class HideWindowToWarmCmd : FlyoutCmd { }
    public sealed class ExitProcessCmd : FlyoutCmd { }
    public sealed class SendSummonAckCmd : FlyoutCmd { public string RequestId; public double SentQpcMs; }
    public sealed class StartOrKeepWarmWorkerCmd : FlyoutCmd { }
    public sealed class StopWarmWorkerCmd : FlyoutCmd { }
    public sealed class StartBackgroundStagingCmd : FlyoutCmd { }
    public sealed class ScheduleArmDismissCmd : FlyoutCmd { public int DelayMs; }
    public sealed class ResetActiveIdleTimerCmd : FlyoutCmd { public int Seconds; }
    public sealed class StartWarmExitTimerCmd : FlyoutCmd { public int Seconds; }
    public sealed class CancelWarmExitTimerCmd : FlyoutCmd { }
    public sealed class DispatchApplyToWorkerCmd : FlyoutCmd
    {
        public int Seq;
        public string Verb;
        public string OkLabel;
        public IReadOnlyList<string> Folders;
        public double Hue, Sat, Val;
        public bool Dynamic, Glass;
        public int Frost;
    }
    public sealed class ShowToastCmd : FlyoutCmd { public string Text; public bool IsError; }

    public sealed class ReduceResult
    {
        public readonly FlyoutState State;
        public readonly IReadOnlyList<FlyoutCmd> Commands;
        public ReduceResult(FlyoutState state, List<FlyoutCmd> cmds)
        {
            State = state;
            Commands = new ReadOnlyCollection<FlyoutCmd>(cmds);
        }
    }

    /// <summary>
    /// Pure Blood-style reducer: Reduce(state, msg) -> (nextState, cmds).
    /// Zero side effects, zero static globals, zero UI thread dependencies.
    /// </summary>
    public static class FlyoutReducer
    {
        public const int ArmDismissDelayMs = 350;
        public const int ActiveIdleSeconds = 30;
        public const int WarmIdleExitSeconds = 15;

        public static ReduceResult Reduce(FlyoutState cur, FlyoutMsg msg)
        {
            var next = cur.Clone();
            var cmds = new List<FlyoutCmd>();

            if (cur.Phase == HostPhase.Exited)
                return new ReduceResult(next, cmds);

            var s = msg as SummonMsg;
            if (s != null)
            {
                bool themeChanged = (cur.DarkMode != s.DarkMode);
                next.Phase = HostPhase.Visible;
                next.TargetFolders = s.Folders ?? new string[0];
                next.AnchorX = s.AnchorX;
                next.AnchorY = s.AnchorY;
                next.DarkMode = s.DarkMode;
                next.Hue = s.InitialHue;
                next.Sat = s.InitialSat;
                next.Val = s.InitialVal;
                next.DynamicEnabled = s.InitialDynamic;
                next.GlassEnabled = s.InitialGlass;
                next.GlassFrost = FrostScale.Snap(s.InitialFrost);
                next.ArmedToDismiss = false;
                next.OptionsMenuOpen = false;

                cmds.Add(new CancelWarmExitTimerCmd());
                cmds.Add(new ShowAndPositionWindowCmd { X = s.AnchorX, Y = s.AnchorY, ThemeChanged = themeChanged });
                cmds.Add(new SendSummonAckCmd { RequestId = s.RequestId, SentQpcMs = s.SentQpcMs });
                cmds.Add(new ResetActiveIdleTimerCmd { Seconds = ActiveIdleSeconds });
                if (next.TargetFolders.Count > 0)
                    cmds.Add(new ScheduleArmDismissCmd { DelayMs = ArmDismissDelayMs });
                if (!next.StagingReady)
                    cmds.Add(new StartBackgroundStagingCmd());
                else
                    cmds.Add(new StartOrKeepWarmWorkerCmd());
                return new ReduceResult(next, cmds);
            }

            if (msg is ArmDismissMsg)
            {
                if (cur.Phase == HostPhase.Visible) next.ArmedToDismiss = true;
            }
            else if (msg is SetColorHsvMsg)
            {
                var c = (SetColorHsvMsg)msg;
                next.Hue = c.Hue; next.Sat = c.Sat; next.Val = c.Val;
                cmds.Add(new ResetActiveIdleTimerCmd { Seconds = ActiveIdleSeconds });
            }
            else if (msg is PickPresetColorMsg)
            {
                var p = (PickPresetColorMsg)msg;
                next.Hue = p.Hue; next.Sat = p.Sat; next.Val = p.Val;
                next.GlassEnabled = false; // Preset always reverts to Solid
                cmds.Add(new ResetActiveIdleTimerCmd { Seconds = ActiveIdleSeconds });
            }
            else if (msg is PickRecentColorMsg)
            {
                var r = (PickRecentColorMsg)msg;
                next.Hue = r.Hue; next.Sat = r.Sat; next.Val = r.Val;
                if (r.Glass.HasValue) next.GlassEnabled = r.Glass.Value;
                if (r.Frost.HasValue) next.GlassFrost = FrostScale.Snap(r.Frost.Value);
                cmds.Add(new ResetActiveIdleTimerCmd { Seconds = ActiveIdleSeconds });
            }
            else if (msg is SetGlassModeMsg)
            {
                next.GlassEnabled = ((SetGlassModeMsg)msg).Glass;
                cmds.Add(new ResetActiveIdleTimerCmd { Seconds = ActiveIdleSeconds });
            }
            else if (msg is SetFrostLevelMsg)
            {
                next.GlassFrost = FrostScale.Snap(((SetFrostLevelMsg)msg).Frost);
                cmds.Add(new ResetActiveIdleTimerCmd { Seconds = ActiveIdleSeconds });
            }
            else if (msg is ToggleDynamicMsg)
            {
                next.DynamicEnabled = !cur.DynamicEnabled;
                cmds.Add(new ResetActiveIdleTimerCmd { Seconds = ActiveIdleSeconds });
            }
            else if (msg is ToggleRgbModeMsg)
            {
                next.RgbMode = !cur.RgbMode;
                cmds.Add(new ResetActiveIdleTimerCmd { Seconds = ActiveIdleSeconds });
            }
            else if (msg is ToggleOptionsMenuMsg)
            {
                next.OptionsMenuOpen = ((ToggleOptionsMenuMsg)msg).Open;
                cmds.Add(new ResetActiveIdleTimerCmd { Seconds = ActiveIdleSeconds });
            }
            else if (msg is StagingCompletedMsg)
            {
                var st = (StagingCompletedMsg)msg;
                next.StagingReady = st.Ok;
                if (st.Ok && cur.Phase == HostPhase.Visible)
                    cmds.Add(new StartOrKeepWarmWorkerCmd());
            }
            else if (msg is RequestApplyMsg)
            {
                if (cur.Phase == HostPhase.Visible && cur.TargetFolders.Count > 0)
                {
                    next.Phase = HostPhase.Applying;
                    next.PendingApplySeq = cur.PendingApplySeq + 1;
                    cmds.Add(new ResetActiveIdleTimerCmd { Seconds = ActiveIdleSeconds });
                    cmds.Add(new DispatchApplyToWorkerCmd
                    {
                        Seq = next.PendingApplySeq,
                        Verb = "apply",
                        OkLabel = "\u2713 Applied",
                        Folders = cur.TargetFolders,
                        Hue = cur.Hue,
                        Sat = cur.Sat,
                        Val = cur.Val,
                        Dynamic = cur.DynamicEnabled,
                        Glass = cur.GlassEnabled,
                        Frost = cur.GlassFrost
                    });
                }
            }
            else if (msg is RequestFolderVerbMsg)
            {
                var v = (RequestFolderVerbMsg)msg;
                if (cur.Phase == HostPhase.Visible && cur.TargetFolders.Count > 0)
                {
                    next.Phase = HostPhase.Applying;
                    next.PendingApplySeq = cur.PendingApplySeq + 1;
                    cmds.Add(new ResetActiveIdleTimerCmd { Seconds = ActiveIdleSeconds });
                    cmds.Add(new DispatchApplyToWorkerCmd
                    {
                        Seq = next.PendingApplySeq,
                        Verb = v.Verb,
                        OkLabel = v.OkLabel,
                        Folders = cur.TargetFolders,
                        Hue = cur.Hue,
                        Sat = cur.Sat,
                        Val = cur.Val,
                        Dynamic = cur.DynamicEnabled,
                        Glass = cur.GlassEnabled,
                        Frost = cur.GlassFrost
                    });
                }
            }
            else if (msg is ApplyCompletedMsg)
            {
                var ac = (ApplyCompletedMsg)msg;
                if (ac.Seq == cur.PendingApplySeq && cur.Phase == HostPhase.Applying)
                {
                    next.Phase = HostPhase.Visible;
                    string lbl = !string.IsNullOrEmpty(ac.OkLabel) ? ac.OkLabel : "\u2713 Applied";
                    cmds.Add(new ShowToastCmd { Text = ac.Ok ? lbl : (ac.Message ?? "Failed"), IsError = !ac.Ok });
                    cmds.Add(new ResetActiveIdleTimerCmd { Seconds = ActiveIdleSeconds });
                }
            }
            else if (msg is EscapePressedMsg)
            {
                if (cur.OptionsMenuOpen)
                    next.OptionsMenuOpen = false;
                else if (cur.Phase == HostPhase.Visible)
                    ReturnToWarm(next, cmds);
            }
            else if (msg is CloseRequestedMsg)
            {
                if (cur.Phase == HostPhase.Visible)
                    ReturnToWarm(next, cmds);
            }
            else if (msg is WindowDeactivatedMsg)
            {
                if (cur.Phase == HostPhase.Visible && cur.ArmedToDismiss && !cur.OptionsMenuOpen)
                    ReturnToWarm(next, cmds);
            }
            else if (msg is ActiveInactivityTimeoutMsg)
            {
                if (cur.Phase == HostPhase.Visible)
                    ReturnToWarm(next, cmds);
            }
            else if (msg is WarmIdleTimeoutMsg)
            {
                if (cur.Phase == HostPhase.WarmHidden)
                {
                    next.Phase = HostPhase.Exited;
                    cmds.Add(new StopWarmWorkerCmd());
                    cmds.Add(new ExitProcessCmd());
                }
            }
            else if (msg is ShutdownMsg)
            {
                next.Phase = HostPhase.Exited;
                cmds.Add(new StopWarmWorkerCmd());
                cmds.Add(new ExitProcessCmd());
            }

            return new ReduceResult(next, cmds);
        }

        private static void ReturnToWarm(FlyoutState next, List<FlyoutCmd> cmds)
        {
            next.Phase = HostPhase.WarmHidden;
            next.ArmedToDismiss = false;
            next.OptionsMenuOpen = false;
            cmds.Add(new HideWindowToWarmCmd());
            cmds.Add(new StartWarmExitTimerCmd { Seconds = WarmIdleExitSeconds });
        }
    }
}
