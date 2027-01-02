// Folder Color v2.4.0.0 — Pure Blood State + Msg -> Cmds Reducer for ControlCenterWindow
// Replaces ad-hoc `_ready`, `_busy`, `_isClosing` booleans in ControlCenterWindow.cs with a
// deterministic, unit-testable state machine matching FlyoutState.cs.

using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;

namespace FolderColor.Flyout.V1
{
    public enum ControlCenterPhase
    {
        Bootstrapping,  // Staging Store runtime on first open
        Ready,          // Interactive; all controls enabled
        Busy,           // Running async operation (SaveSettings / Watcher / RefreshAll / ResetAll / Prune / Diagnostics)
        Closing         // Window shutting down
    }

    public sealed class ControlCenterState
    {
        public ControlCenterPhase Phase { get; set; }
        public bool BootstrapDone { get; set; }
        public bool IsStore { get; set; }
        public bool ClassicMenuEnabled { get; set; }
        public bool StartupEnabled { get; set; }
        public bool WatcherRunning { get; set; }
        public int StageProgressPct { get; set; }
        public bool ShowStageBar { get; set; }
        public string StatusText { get; set; }
        public bool StatusIsOk { get; set; }
        public string ActiveOp { get; set; }

        public static ControlCenterState Initial(bool isStore, bool classicEnabled, bool startupEnabled, bool watcherRunning)
        {
            return new ControlCenterState
            {
                Phase = ControlCenterPhase.Bootstrapping,
                BootstrapDone = false,
                IsStore = isStore,
                ClassicMenuEnabled = classicEnabled,
                StartupEnabled = startupEnabled,
                WatcherRunning = watcherRunning,
                StageProgressPct = 0,
                ShowStageBar = false,
                StatusText = isStore ? "Preparing local Folder Color runtime..." : "Ready.",
                StatusIsOk = false,
                ActiveOp = "bootstrap"
            };
        }

        public ControlCenterState Clone() { return (ControlCenterState)MemberwiseClone(); }
    }

    // --- Messages ---
    public abstract class CcMsg { }
    public sealed class CcBootstrapProgressMsg : CcMsg { public int Pct; public string Message; }
    public sealed class CcBootstrapCompletedMsg : CcMsg { public bool StartupEnabled; public bool WatcherRunning; }
    public sealed class CcSaveSettingsRequestedMsg : CcMsg { public bool WantClassic; public bool WantStartup; }
    public sealed class CcToggleWatcherRequestedMsg : CcMsg { }
    public sealed class CcRestartExplorerRequestedMsg : CcMsg { }
    public sealed class CcPickFolderRequestedMsg : CcMsg { }
    public sealed class CcRefreshAllRequestedMsg : CcMsg { }
    public sealed class CcResetAllConfirmedMsg : CcMsg { }
    public sealed class CcPruneCacheRequestedMsg : CcMsg { }
    public sealed class CcCopyDiagnosticsRequestedMsg : CcMsg { }
    public sealed class CcExportBackupRequestedMsg : CcMsg { }
    public sealed class CcImportBackupRequestedMsg : CcMsg { }
    public sealed class CcManageFoldersRequestedMsg : CcMsg { }
    public sealed class CcOperationCompletedMsg : CcMsg
    {
        public string Op;
        public string StatusMessage;
        public bool StatusIsOk;
        public bool? ClassicEnabled;
        public bool? StartupEnabled;
        public bool? WatcherRunning;
    }
    public sealed class CcCloseRequestedMsg : CcMsg { }

    // --- Commands ---
    public abstract class CcCmd { }
    public sealed class CcRunSaveSettingsCmd : CcCmd { public bool WantClassic; public bool WantStartup; }
    public sealed class CcRunToggleWatcherCmd : CcCmd { public bool CurrentlyRunning; }
    public sealed class CcRunRestartExplorerCmd : CcCmd { }
    public sealed class CcRunPickFolderCmd : CcCmd { }
    public sealed class CcRunRefreshAllCmd : CcCmd { }
    public sealed class CcRunResetAllBatchCmd : CcCmd { }       // Routes to `cli.py reset-all` (coalesced batch)
    public sealed class CcRunPruneCacheCmd : CcCmd { }          // Routes to `cli.py cache-prune --max-mb 50`
    public sealed class CcRunCopyDiagnosticsCmd : CcCmd { }     // Routes to `cli.py diagnostics` -> Clipboard
    public sealed class CcRunExportBackupCmd : CcCmd { }        // Routes to `cli.py export-backup`
    public sealed class CcRunImportBackupCmd : CcCmd { }        // Routes to `cli.py import-backup --apply`
    public sealed class CcRunManageFoldersCmd : CcCmd { }       // Opens Colored Folders modal manager
    public sealed class CcCloseWindowCmd : CcCmd { }

    public sealed class CcReduceResult
    {
        public readonly ControlCenterState State;
        public readonly IReadOnlyList<CcCmd> Commands;
        public CcReduceResult(ControlCenterState state, List<CcCmd> cmds)
        {
            State = state;
            Commands = new ReadOnlyCollection<CcCmd>(cmds);
        }
    }

    public static class ControlCenterReducer
    {
        public static CcReduceResult Reduce(ControlCenterState cur, CcMsg msg)
        {
            var next = cur.Clone();
            var cmds = new List<CcCmd>();

            if (cur.Phase == ControlCenterPhase.Closing)
                return new CcReduceResult(next, cmds);

            if (msg is CcCloseRequestedMsg)
            {
                next.Phase = ControlCenterPhase.Closing;
                cmds.Add(new CcCloseWindowCmd());
                return new CcReduceResult(next, cmds);
            }

            var bp = msg as CcBootstrapProgressMsg;
            var bc = msg as CcBootstrapCompletedMsg;
            var oc = msg as CcOperationCompletedMsg;

            if (bp != null)
            {
                if (!cur.BootstrapDone)
                {
                    next.ShowStageBar = true;
                    next.StageProgressPct = Math.Max(0, Math.Min(100, bp.Pct));
                    if (cur.Phase == ControlCenterPhase.Bootstrapping)
                    {
                        next.StatusText = bp.Message ?? next.StatusText;
                        next.StatusIsOk = false;
                    }
                }
            }
            else if (bc != null)
            {
                next.BootstrapDone = true;
                next.ShowStageBar = false;
                next.StageProgressPct = 100;
                next.StartupEnabled = bc.StartupEnabled;
                next.WatcherRunning = bc.WatcherRunning;
                if (cur.Phase == ControlCenterPhase.Bootstrapping)
                {
                    next.Phase = ControlCenterPhase.Ready;
                    next.ActiveOp = null;
                    next.StatusText = "\u2713 Ready! Right-click any folder in File Explorer to use Folder Color.";
                    next.StatusIsOk = true;
                }
            }
            else if (oc != null)
            {
                if (cur.Phase == ControlCenterPhase.Busy)
                {
                    next.Phase = next.BootstrapDone ? ControlCenterPhase.Ready : ControlCenterPhase.Bootstrapping;
                    next.ActiveOp = null;
                    if (oc.ClassicEnabled.HasValue) next.ClassicMenuEnabled = oc.ClassicEnabled.Value;
                    if (oc.StartupEnabled.HasValue) next.StartupEnabled = oc.StartupEnabled.Value;
                    if (oc.WatcherRunning.HasValue) next.WatcherRunning = oc.WatcherRunning.Value;
                    next.StatusText = oc.StatusMessage ?? "Done.";
                    next.StatusIsOk = oc.StatusIsOk;
                }
            }
            else if (msg is CcRestartExplorerRequestedMsg)
            {
                // Allowed even during bootstrap as long as not already Busy
                if (cur.Phase != ControlCenterPhase.Busy)
                {
                    next.Phase = ControlCenterPhase.Busy;
                    next.ActiveOp = "restart_explorer";
                    next.StatusText = "Restarting File Explorer to refresh right-click menu...";
                    next.StatusIsOk = false;
                    cmds.Add(new CcRunRestartExplorerCmd());
                }
            }
            else if (cur.Phase == ControlCenterPhase.Ready)
            {
                var ss = msg as CcSaveSettingsRequestedMsg;
                if (ss != null)
                {
                    next.Phase = ControlCenterPhase.Busy;
                    next.ActiveOp = "save_settings";
                    next.StatusText = "Applying settings...";
                    next.StatusIsOk = false;
                    cmds.Add(new CcRunSaveSettingsCmd { WantClassic = ss.WantClassic, WantStartup = ss.WantStartup });
                }
                else if (msg is CcToggleWatcherRequestedMsg)
                {
                    next.Phase = ControlCenterPhase.Busy;
                    next.ActiveOp = "toggle_watcher";
                    next.StatusText = cur.WatcherRunning ? "Stopping watcher..." : "Starting watcher...";
                    next.StatusIsOk = false;
                    cmds.Add(new CcRunToggleWatcherCmd { CurrentlyRunning = cur.WatcherRunning });
                }
                else if (msg is CcPickFolderRequestedMsg)
                {
                    cmds.Add(new CcRunPickFolderCmd());
                }
                else if (msg is CcRefreshAllRequestedMsg)
                {
                    next.Phase = ControlCenterPhase.Busy;
                    next.ActiveOp = "refresh_all";
                    next.StatusText = "Refreshing all dynamic folder thumbnails...";
                    next.StatusIsOk = false;
                    cmds.Add(new CcRunRefreshAllCmd());
                }
                else if (msg is CcResetAllConfirmedMsg)
                {
                    next.Phase = ControlCenterPhase.Busy;
                    next.ActiveOp = "reset_all";
                    next.StatusText = "Resetting all tracked folders to default...";
                    next.StatusIsOk = false;
                    cmds.Add(new CcRunResetAllBatchCmd());
                }
                else if (msg is CcPruneCacheRequestedMsg)
                {
                    next.Phase = ControlCenterPhase.Busy;
                    next.ActiveOp = "prune_cache";
                    next.StatusText = "Cleaning unused icon cache files...";
                    next.StatusIsOk = false;
                    cmds.Add(new CcRunPruneCacheCmd());
                }
                else if (msg is CcCopyDiagnosticsRequestedMsg)
                {
                    next.Phase = ControlCenterPhase.Busy;
                    next.ActiveOp = "copy_diag";
                    next.StatusText = "Collecting privacy-safe diagnostics...";
                    next.StatusIsOk = false;
                    cmds.Add(new CcRunCopyDiagnosticsCmd());
                }
                else if (msg is CcExportBackupRequestedMsg)
                {
                    next.Phase = ControlCenterPhase.Busy;
                    next.ActiveOp = "export_backup";
                    next.StatusText = "Exporting Folder Color backup...";
                    next.StatusIsOk = false;
                    cmds.Add(new CcRunExportBackupCmd());
                }
                else if (msg is CcImportBackupRequestedMsg)
                {
                    next.Phase = ControlCenterPhase.Busy;
                    next.ActiveOp = "import_backup";
                    next.StatusText = "Importing Folder Color backup...";
                    next.StatusIsOk = false;
                    cmds.Add(new CcRunImportBackupCmd());
                }
                else if (msg is CcManageFoldersRequestedMsg)
                {
                    cmds.Add(new CcRunManageFoldersCmd());
                }
            }

            return new CcReduceResult(next, cmds);
        }
    }
}
