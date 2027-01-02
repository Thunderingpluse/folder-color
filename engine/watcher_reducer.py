"""
Pure Monotonic Watcher Reducer + Backoff + Adaptive Cadence — v2.4.0.

Blood Architecture (02_effects_and_state_machines + 04_watchers_backoff_and_concurrency):
  - 100% pure state machine (ZERO OS, Win32, filesystem, or wall-clock imports).
  - Explicit monotonic nanosecond timestamps (`now_ns = time.monotonic_ns()`),
    defensively clamped so backwards clock anomalies can never underflow or
    terminate a watcher session prematurely.
  - Per-folder exponential backoff on refresh errors (2s -> 4s -> 8s -> 16s ->
    32s -> 64s -> 120s), reset immediately on success or dir mtime change.
  - Adaptive zero-handle polling cadence (1.8s active -> 4.0s warm -> 8.0s quiet)
    + dir/ini mtime fast-skip with full integrity verify every 5th tick.
  - Hard invariants:
      1. Moved/deleted folder -> untrack only, never touch disk.
      2. Non-resurrection: if desktop.ini disappears or icon is removed -> NEVER refresh.
      3. 1-tick stability debounce for in-progress file copies/moves.
      4. Exponential backoff respected for failing/locked folders.
"""

from __future__ import annotations

from dataclasses import dataclass, field
from typing import Dict, List, Optional, Tuple

NS_PER_MS = 1_000_000
NS_PER_SEC = 1_000_000_000

MAX_IDLE_NS = 15 * 60 * NS_PER_SEC
MAX_SESSION_NS = 30 * 60 * NS_PER_SEC

# Adaptive zero-handle scan cadence
CADENCE_ACTIVE_NS = 1_800 * NS_PER_MS   # < 60s since last real activity
CADENCE_WARM_NS = 4_000 * NS_PER_MS     # 1..5 min quiet
CADENCE_QUIET_NS = 8_000 * NS_PER_MS    # 5..15 min quiet

# Full integrity scan every N fast-skipped ticks (catches in-place edits that don't bump dir mtime)
FULL_VERIFY_EVERY_N_TICKS = 5

# Exponential backoff on refresh error: 2s -> 4s -> 8s -> 16s -> 32s -> 64s -> 120s
BASE_BACKOFF_NS = 2 * NS_PER_SEC
MAX_BACKOFF_NS = 120 * NS_PER_SEC

FileSig = Tuple[Tuple[str, int, int], ...]  # Sorted ((name_low, mtime_ns, size), ...)


@dataclass
class FolderTrackState:
    path: str
    last_sig: Optional[FileSig] = None
    pending_sig: Optional[FileSig] = None
    last_dir_mtime_ns: Optional[int] = None
    last_ini_mtime_ns: Optional[int] = None
    skip_ticks: int = 0
    error_streak: int = 0
    next_retry_ns: int = 0
    needs_retry: bool = False


@dataclass
class WatcherState:
    started_ns: int
    last_activity_ns: int
    last_tick_ns: int
    folders: Dict[str, FolderTrackState] = field(default_factory=dict)
    stopped: bool = False
    stop_reason: str = ""


@dataclass(frozen=True)
class FolderProbe:
    """Result of a lightweight zero-handle probe of one tracked folder."""
    key: str
    path: str
    exists_dir: bool
    dir_mtime_ns: Optional[int]
    ini_exists: bool
    ini_mtime_ns: Optional[int]
    has_custom_ini: Optional[bool]  # None if fast-skipped (ini_mtime unchanged)
    file_sig: Optional[FileSig]     # None if fast-skipped or unreadable


@dataclass(frozen=True)
class Action:
    kind: str  # "refresh" | "untrack" | "unmake_system_and_untrack" | "stop"
    key: str = ""
    path: str = ""
    detail: str = ""


def compute_backoff_ns(error_streak: int) -> int:
    if error_streak <= 0:
        return 0
    exp = min(error_streak - 1, 6)
    return min(MAX_BACKOFF_NS, BASE_BACKOFF_NS * (1 << exp))


def recommended_poll_interval_ns(state: WatcherState, now_ns: int) -> int:
    """Adaptive cadence: fast right after user activity, gentle when idle."""
    quiet_ns = max(0, now_ns - state.last_activity_ns)
    if quiet_ns < 60 * NS_PER_SEC:
        return CADENCE_ACTIVE_NS
    if quiet_ns < 5 * 60 * NS_PER_SEC:
        return CADENCE_WARM_NS
    return CADENCE_QUIET_NS


def should_full_scan_folder(
    ft: FolderTrackState,
    cur_dir_mtime_ns: Optional[int],
    cur_ini_mtime_ns: Optional[int],
) -> bool:
    """
    Fast-skip helper for the boundary runner:
      - Always full-scan on first sight, pending debounce, or when dir/ini mtime changed.
      - Otherwise fast-skip up to FULL_VERIFY_EVERY_N_TICKS - 1 ticks (cutting disk/OneDrive I/O ~5x).
    """
    if ft.last_sig is None or ft.pending_sig is not None or ft.needs_retry:
        return True
    if cur_dir_mtime_ns is None or cur_dir_mtime_ns != ft.last_dir_mtime_ns:
        return True
    if cur_ini_mtime_ns != ft.last_ini_mtime_ns:
        return True
    return (ft.skip_ticks + 1) >= FULL_VERIFY_EVERY_N_TICKS


class WatcherReducer:
    """Pure, deterministic watcher state machine."""

    @staticmethod
    def sync_tracked_folders(state: WatcherState, now_ns: int, desired: Dict[str, str]) -> None:
        """Called when config.json changes: adds new dynamic folders and drops removed ones."""
        now_ns = max(now_ns, state.last_tick_ns)
        state.last_activity_ns = now_ns
        for old_k in list(state.folders.keys()):
            if old_k not in desired:
                del state.folders[old_k]
        for k, path in desired.items():
            if k not in state.folders:
                state.folders[k] = FolderTrackState(path=path)

    @staticmethod
    def record_refresh_result(state: WatcherState, now_ns: int, key: str, ok: bool, updated: bool) -> None:
        """Updates backoff/activity after the boundary executes a Refresh action."""
        now_ns = max(now_ns, state.last_tick_ns)
        ft = state.folders.get(key)
        if ft is None:
            return
        if ok:
            ft.error_streak = 0
            ft.next_retry_ns = 0
            ft.needs_retry = False
            if updated:
                state.last_activity_ns = now_ns
        else:
            ft.error_streak += 1
            ft.next_retry_ns = now_ns + compute_backoff_ns(ft.error_streak)
            ft.needs_retry = True

    @staticmethod
    def step(
        state: WatcherState,
        now_ns: int,
        probes: List[FolderProbe],
        stop_requested: bool = False,
        engine_changed_on_disk: bool = False,
    ) -> List[Action]:
        """
        Single deterministic watcher tick.
        Defensively clamps monotonic clock so backwards jumps can NEVER underflow or kill the session.
        """
        actions: List[Action] = []
        if state.stopped:
            return actions

        safe_now = max(now_ns, state.last_tick_ns)
        state.last_tick_ns = safe_now

        if stop_requested:
            state.stopped = True
            state.stop_reason = "stop_event"
            actions.append(Action("stop", detail="stop_event"))
            return actions

        if engine_changed_on_disk:
            state.stopped = True
            state.stop_reason = "engine_updated"
            actions.append(Action("stop", detail="engine_updated"))
            return actions

        if (safe_now - state.started_ns) >= MAX_SESSION_NS:
            state.stopped = True
            state.stop_reason = "max_session"
            actions.append(Action("stop", detail="max_session"))
            return actions

        if (safe_now - state.last_activity_ns) >= MAX_IDLE_NS:
            state.stopped = True
            state.stop_reason = "idle_timeout"
            actions.append(Action("stop", detail="idle_timeout"))
            return actions

        for pr in probes:
            ft = state.folders.get(pr.key)
            if ft is None:
                continue

            # INVARIANT 1 (Moved/Deleted): Never touch disk; cleanly untrack.
            if not pr.exists_dir:
                del state.folders[pr.key]
                actions.append(Action("untrack", key=pr.key, path=pr.path, detail="dir_missing"))
                continue

            # INVARIANT 2 (Non-Resurrection): If desktop.ini vanished or icon stripped -> NEVER refresh!
            if not pr.ini_exists:
                del state.folders[pr.key]
                actions.append(Action("unmake_system_and_untrack", key=pr.key, path=pr.path, detail="ini_deleted"))
                continue
            if pr.has_custom_ini is False:
                del state.folders[pr.key]
                actions.append(Action("untrack", key=pr.key, path=pr.path, detail="ini_icon_removed"))
                continue

            # Reset error backoff immediately if directory mtime visibly changed
            if (
                pr.dir_mtime_ns is not None
                and ft.last_dir_mtime_ns is not None
                and pr.dir_mtime_ns != ft.last_dir_mtime_ns
            ):
                ft.error_streak = 0
                ft.next_retry_ns = 0

            # Fast-skip tick (no full scan needed)
            if pr.file_sig is None:
                ft.skip_ticks += 1
                continue

            ft.skip_ticks = 0
            ft.last_dir_mtime_ns = pr.dir_mtime_ns
            ft.last_ini_mtime_ns = pr.ini_mtime_ns

            # First baseline snapshot (syncs folder once if needed, without 1-tick delay)
            if ft.last_sig is None:
                ft.last_sig = pr.file_sig
                if safe_now >= ft.next_retry_ns:
                    actions.append(Action("refresh", key=pr.key, path=pr.path, detail="initial_sync"))
                continue

            # Unchanged -> clear pending debounce, and retry if a previous refresh failed and backoff elapsed
            if pr.file_sig == ft.last_sig:
                ft.pending_sig = None
                if ft.needs_retry and safe_now >= ft.next_retry_ns:
                    actions.append(Action("refresh", key=pr.key, path=pr.path, detail="retry_after_backoff"))
                continue

            # INVARIANT 3 (1-tick copy/move stability debounce)
            if ft.pending_sig != pr.file_sig:
                ft.pending_sig = pr.file_sig
                continue

            # INVARIANT 4 (Exponential backoff on failing folder)
            if safe_now < ft.next_retry_ns:
                continue

            # Stable change confirmed -> emit refresh
            ft.pending_sig = None
            ft.last_sig = pr.file_sig
            actions.append(Action("refresh", key=pr.key, path=pr.path, detail="files_changed"))

        return actions
