"""
Zero-Handle, Monotonic, Adaptive Background Watcher for Dynamic Colored Folders (v2.4.0).

Thin Win32 / filesystem boundary driving the pure `WatcherReducer` state machine:
  - ZERO persistent directory handles: NEVER holds FindFirstChangeNotificationW
    or ReadDirectoryChangesW handles on any folder or parent folder, so moving,
    renaming, or deleting colored folders ALWAYS succeeds cleanly with ZERO
    leftover "ghost" folders.
  - Monotonic clock (`time.monotonic_ns()`): immune to laptop sleep/hibernation
    and NTP/DST wall-clock jumps.
  - Non-resurrecting guard + 1-tick copy debounce + exponential backoff (2s..120s)
    on locked/failing folders.
  - Adaptive zero-handle polling cadence (1.8s -> 4.0s -> 8.0s) + dir/ini mtime
    fast-skip (full verify every 5th tick) slashing idle disk/OneDrive I/O.
  - Lazy startup budgeted disk cache pruning (50 MB / 128 unprotected ICO cap).
  - Hard active limits (15m idle / 30m max session) and strict 8 KB log file cap.
"""

from __future__ import annotations

import ctypes
import ctypes.wintypes as wt
import os
import stat
import subprocess
import sys
import threading
import time
from datetime import datetime
from pathlib import Path
from typing import Dict, List, Optional, Tuple

ENGINE_DIR = Path(__file__).resolve().parent
ROOT_DIR = ENGINE_DIR.parent
if str(ENGINE_DIR) not in sys.path:
    sys.path.insert(0, str(ENGINE_DIR))

from cache_store import DEFAULT_CACHE_MAX_BYTES, prune_generated_caches
from diag_log import log_event
from state import (
    CONFIG_PATH,
    DATA_DIR,
    list_folder_entries,
    load_config,
    prune_missing_folders,
    remove_folder_entry,
)
from watcher_reducer import (
    MAX_IDLE_NS,
    MAX_SESSION_NS,
    NS_PER_MS,
    NS_PER_SEC,
    FolderProbe,
    WatcherReducer,
    WatcherState,
    compute_backoff_ns,
    recommended_poll_interval_ns,
    should_full_scan_folder,
)

WATCHED_ENGINE_FILES = (
    "cache_store.py",
    "compositor.py",
    "diag_log.py",
    "generate_icons.py",
    "palette.py",
    "win_shell.py",
    "state.py",
    "watcher_reducer.py",
    "watcher.py",
)

LOG_PATH = DATA_DIR / "watcher.log"
MAX_LOG_BYTES = 8192              # Hard 8 KB log file limit
MAX_IDLE_SECONDS = MAX_IDLE_NS // NS_PER_SEC
MAX_SESSION_SECONDS = MAX_SESSION_NS // NS_PER_SEC

MUTEX_NAME = "Local\\FluentFolderIconsWatcher_v1"
STOP_EVENT_NAME = "Local\\FluentFolderIconsWatcherStop_v1"

ERROR_ALREADY_EXISTS = 183
WAIT_OBJECT_0 = 0x00000000

SYNCHRONIZE = 0x00100000
EVENT_MODIFY_STATE = 0x0002

kernel32 = ctypes.windll.kernel32
kernel32.CreateMutexW.argtypes = [ctypes.c_void_p, wt.BOOL, wt.LPCWSTR]
kernel32.CreateMutexW.restype = wt.HANDLE

kernel32.OpenMutexW.argtypes = [wt.DWORD, wt.BOOL, wt.LPCWSTR]
kernel32.OpenMutexW.restype = wt.HANDLE

kernel32.CreateEventW.argtypes = [ctypes.c_void_p, wt.BOOL, wt.BOOL, wt.LPCWSTR]
kernel32.CreateEventW.restype = wt.HANDLE

kernel32.OpenEventW.argtypes = [wt.DWORD, wt.BOOL, wt.LPCWSTR]
kernel32.OpenEventW.restype = wt.HANDLE

kernel32.SetEvent.argtypes = [wt.HANDLE]
kernel32.SetEvent.restype = wt.BOOL

kernel32.CloseHandle.argtypes = [wt.HANDLE]
kernel32.CloseHandle.restype = wt.BOOL

kernel32.WaitForSingleObject.argtypes = [wt.HANDLE, wt.DWORD]
kernel32.WaitForSingleObject.restype = wt.DWORD

_log_lock = threading.Lock()


def _engine_mtime_signature() -> tuple:
    sig = []
    for name in WATCHED_ENGINE_FILES:
        p = ENGINE_DIR / name
        try:
            sig.append(p.stat().st_mtime_ns if p.exists() else 0)
        except OSError:
            sig.append(0)
    return tuple(sig)


def _log(msg: str) -> None:
    with _log_lock:
        try:
            LOG_PATH.parent.mkdir(parents=True, exist_ok=True)
            ts = datetime.now().strftime("%Y-%m-%d %H:%M:%S")
            line = f"[{ts}] {msg}\n"
            if LOG_PATH.exists() and LOG_PATH.stat().st_size > MAX_LOG_BYTES:
                tail = LOG_PATH.read_text(encoding="utf-8", errors="ignore")[-3072:]
                nl = tail.find("\n")
                if nl != -1:
                    tail = tail[nl + 1:]
                LOG_PATH.write_text(tail + line, encoding="utf-8")
            else:
                with open(LOG_PATH, "a", encoding="utf-8") as f:
                    f.write(line)
        except Exception:
            pass


def get_pythonw_executable() -> str:
    exe = Path(sys.executable)
    pythonw = exe.with_name("pythonw.exe")
    return str(pythonw if pythonw.exists() else exe)


def is_watcher_running() -> bool:
    h = kernel32.OpenMutexW(SYNCHRONIZE, False, MUTEX_NAME)
    if h:
        kernel32.CloseHandle(h)
        return True
    return False


def stop_watcher(wait_seconds: float = 3.0) -> bool:
    h_ev = kernel32.OpenEventW(EVENT_MODIFY_STATE, False, STOP_EVENT_NAME)
    if not h_ev:
        return not is_watcher_running()
    try:
        kernel32.SetEvent(h_ev)
    finally:
        kernel32.CloseHandle(h_ev)

    deadline_ns = time.monotonic_ns() + int(wait_seconds * NS_PER_SEC)
    while time.monotonic_ns() < deadline_ns:
        if not is_watcher_running():
            return True
        time.sleep(0.1)
    return not is_watcher_running()


def ensure_watcher_running(wait: bool = True) -> bool:
    """Start the time-bounded background watcher silently if not already running."""
    if is_watcher_running():
        return True
    pythonw = get_pythonw_executable()
    script = str(Path(__file__).resolve())
    creationflags = 0x00000008 | 0x08000000  # DETACHED_PROCESS | CREATE_NO_WINDOW
    subprocess.Popen(
        [pythonw, script],
        cwd=str(ROOT_DIR),
        creationflags=creationflags,
        close_fds=True,
    )
    if not wait:
        return True
    for _ in range(30):
        time.sleep(0.15)
        if is_watcher_running():
            return True
    return is_watcher_running()


def _scan_direct_files_sig(folder_path: str) -> Optional[Tuple[Tuple[str, int, int], ...]]:
    """
    Non-locking (<0.1 ms) snapshot of direct visible files inside folder_path.
    Uses a context-managed os.scandir() so NO directory handle is ever held open.
    Returns None if folder no longer exists or cannot be accessed.
    """
    from compositor import IGNORED_EXTS, IGNORED_NAMES

    items = []
    try:
        with os.scandir(folder_path) as it:
            for entry in it:
                name_low = entry.name.lower()
                if name_low in IGNORED_NAMES or name_low.startswith(("~$", ".")):
                    continue
                _, ext = os.path.splitext(name_low)
                if ext in IGNORED_EXTS:
                    continue
                try:
                    if not entry.is_file(follow_symlinks=False):
                        continue
                    st = entry.stat(follow_symlinks=False)
                    # Skip hidden/system files via Win32 st_file_attributes (zero extra syscall!)
                    attrs = getattr(st, "st_file_attributes", 0)
                    if attrs & (0x02 | 0x04):  # FILE_ATTRIBUTE_HIDDEN | FILE_ATTRIBUTE_SYSTEM
                        continue
                    items.append((name_low, st.st_mtime_ns, st.st_size))
                except OSError:
                    continue
    except OSError:
        return None
    items.sort()
    return tuple(items)


def _stat_config_mtime_ns() -> int:
    try:
        return CONFIG_PATH.stat().st_mtime_ns if CONFIG_PATH.exists() else 0
    except OSError:
        return 0


def run_watcher_service() -> None:
    from compositor import has_custom_icon_ini, refresh_folder
    from win_shell import shlwapi

    mutex = kernel32.CreateMutexW(None, True, MUTEX_NAME)
    if not mutex or kernel32.GetLastError() == ERROR_ALREADY_EXISTS:
        if mutex:
            kernel32.CloseHandle(mutex)
        return

    stop_event = kernel32.CreateEventW(None, True, False, STOP_EVENT_NAME)
    now0 = time.monotonic_ns()
    state = WatcherState(started_ns=now0, last_activity_ns=now0, last_tick_ns=now0)
    last_cfg_mtime_ns = -1
    initial_code_sig = _engine_mtime_signature()

    stop_reason = "normal"
    _log(
        f"Watcher started (v2.4.0 monotonic zero-handle; "
        f"idle: {MAX_IDLE_SECONDS // 60}m, max: {MAX_SESSION_SECONDS // 60}m)."
    )
    log_event(
        "watcher",
        "watcher_start",
        detail={"idle_min": MAX_IDLE_SECONDS // 60, "max_min": MAX_SESSION_SECONDS // 60},
    )

    # Startup maintenance: prune missing folder records + enforce 50 MB unprotected cache budget
    try:
        pruned_f = prune_missing_folders()
        if pruned_f:
            _log(f"Startup cleanup: untracked {pruned_f} moved/deleted folder(s).")
    except Exception as exc:
        _log(f"Startup folder prune skipped: {exc}")

    try:
        rep = prune_generated_caches(DATA_DIR, load_config(), max_bytes=DEFAULT_CACHE_MAX_BYTES)
        log_event(
            "watcher",
            "startup_cache_prune",
            detail={
                "deleted": rep.deleted_files,
                "freed_kb": round(rep.freed_bytes / 1024.0, 1),
                "protected": rep.protected_files,
            },
        )
        if rep.deleted_files > 0:
            _log(
                f"Startup cache prune: removed {rep.deleted_files} unprotected file(s), "
                f"freed {rep.freed_bytes / 1024.0:.1f} KB "
                f"(protected: {rep.protected_files})."
            )
    except Exception as exc:
        _log(f"Startup cache prune skipped: {exc}")

    try:
        while not state.stopped:
            stop_req = bool(stop_event and kernel32.WaitForSingleObject(stop_event, 0) == WAIT_OBJECT_0)
            engine_changed = _engine_mtime_signature() != initial_code_sig
            now_ns = time.monotonic_ns()

            # Reload tracked dynamic folders whenever config.json changes
            if not stop_req and not engine_changed:
                cfg_mtime_ns = _stat_config_mtime_ns()
                if cfg_mtime_ns != last_cfg_mtime_ns:
                    last_cfg_mtime_ns = cfg_mtime_ns
                    try:
                        new_desired: Dict[str, str] = {}
                        for entry in list_folder_entries():
                            p = entry.get("path", "")
                            if entry.get("dynamic", True) and p and os.path.isdir(p):
                                new_desired[os.path.normcase(p)] = p
                        WatcherReducer.sync_tracked_folders(state, now_ns, new_desired)
                    except Exception as exc:
                        _log(f"Config reload error (fail-closed): {exc}")

            # Build lightweight zero-handle FolderProbes (with mtime fast-skip!)
            probes: List[FolderProbe] = []
            if not stop_req and not engine_changed:
                for key, ft in list(state.folders.items()):
                    if stop_event and kernel32.WaitForSingleObject(stop_event, 0) == WAIT_OBJECT_0:
                        stop_req = True
                        break

                    path_str = ft.path
                    try:
                        st_dir = os.stat(path_str)
                        exists_dir = stat.S_ISDIR(st_dir.st_mode)
                        dir_mtime_ns: Optional[int] = st_dir.st_mtime_ns if exists_dir else None
                    except OSError:
                        exists_dir = False
                        dir_mtime_ns = None

                    if not exists_dir:
                        probes.append(FolderProbe(key, path_str, False, None, False, None, False, None))
                        continue

                    ini_path = os.path.join(path_str, "desktop.ini")
                    try:
                        st_ini = os.stat(ini_path)
                        ini_exists = stat.S_ISREG(st_ini.st_mode)
                        ini_mtime_ns: Optional[int] = st_ini.st_mtime_ns if ini_exists else None
                    except OSError:
                        ini_exists = False
                        ini_mtime_ns = None

                    if not ini_exists:
                        probes.append(FolderProbe(key, path_str, True, dir_mtime_ns, False, None, False, None))
                        continue

                    full_scan = should_full_scan_folder(ft, dir_mtime_ns, ini_mtime_ns)
                    if full_scan or ini_mtime_ns != ft.last_ini_mtime_ns:
                        has_custom: Optional[bool] = has_custom_icon_ini(path_str)
                    else:
                        has_custom = None

                    file_sig = None
                    if has_custom is not False and full_scan:
                        file_sig = _scan_direct_files_sig(path_str)

                    probes.append(
                        FolderProbe(
                            key=key,
                            path=path_str,
                            exists_dir=True,
                            dir_mtime_ns=dir_mtime_ns,
                            ini_exists=True,
                            ini_mtime_ns=ini_mtime_ns,
                            has_custom_ini=has_custom,
                            file_sig=file_sig,
                        )
                    )

            actions = WatcherReducer.step(
                state,
                time.monotonic_ns(),
                probes,
                stop_requested=stop_req,
                engine_changed_on_disk=engine_changed,
            )

            for act in actions:
                if act.kind == "stop":
                    stop_reason = act.detail or "stop_requested"
                    if act.detail == "engine_updated":
                        _log("Engine updated on disk; exiting watcher cleanly.")
                    elif act.detail == "max_session":
                        _log("Auto-stopping: reached 30-minute hard session limit.")
                    elif act.detail == "idle_timeout":
                        _log("Auto-stopping: 15 minutes idle with no folder changes.")
                    break

                elif act.kind == "untrack":
                    try:
                        remove_folder_entry(act.path)
                        last_cfg_mtime_ns = _stat_config_mtime_ns()
                    except Exception:
                        pass
                    _log(f"[{act.detail}] Untracked {act.path}")

                elif act.kind == "unmake_system_and_untrack":
                    if not (Path(act.path) / "desktop.ini").exists():
                        try:
                            shlwapi.PathUnmakeSystemFolderW(act.path)
                        except Exception:
                            pass
                    try:
                        remove_folder_entry(act.path)
                        last_cfg_mtime_ns = _stat_config_mtime_ns()
                    except Exception:
                        pass
                    _log(f"[Moved/Reset] desktop.ini gone; untracked {act.path}")

                elif act.kind == "refresh":
                    try:
                        updated, msg = refresh_folder(act.path, force=False, require_existing_ini=True)
                        WatcherReducer.record_refresh_result(
                            state, time.monotonic_ns(), act.key, ok=True, updated=updated
                        )
                        if updated:
                            tag = "[Sync] " if act.detail == "initial_sync" else ""
                            _log(f"{tag}[{act.path}] {msg}")
                            last_cfg_mtime_ns = _stat_config_mtime_ns()
                    except Exception as exc:
                        WatcherReducer.record_refresh_result(
                            state, time.monotonic_ns(), act.key, ok=False, updated=False
                        )
                        ft_err = state.folders.get(act.key)
                        streak = ft_err.error_streak if ft_err else 1
                        bo_s = compute_backoff_ns(streak) / NS_PER_SEC
                        if streak <= 2:
                            _log(f"Error refreshing {act.path} (backoff {bo_s:.0f}s): {exc}")
                        log_event(
                            "watcher",
                            "refresh_error_backoff",
                            level="warn",
                            detail={"error": type(exc).__name__, "streak": streak, "backoff_s": round(bo_s, 1)},
                        )

            if state.stopped:
                break

            wait_ms = max(100, int(recommended_poll_interval_ns(state, time.monotonic_ns()) // NS_PER_MS))
            if stop_event:
                if kernel32.WaitForSingleObject(stop_event, wait_ms) == WAIT_OBJECT_0:
                    stop_reason = "stop_event"
                    break
            else:
                time.sleep(wait_ms / 1000.0)
    finally:
        if stop_event:
            kernel32.CloseHandle(stop_event)
        kernel32.CloseHandle(mutex)
        log_event("watcher", "watcher_stop", detail={"reason": stop_reason})
        _log("Watcher stopped.")


if __name__ == "__main__":
    if "--stop" in sys.argv:
        ok = stop_watcher()
        print("Watcher stopped." if ok else "Could not stop watcher.")
    elif "--status" in sys.argv:
        print("RUNNING" if is_watcher_running() else "STOPPED")
    else:
        run_watcher_service()
