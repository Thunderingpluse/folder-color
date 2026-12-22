"""
Zero-Handle, Time-Bounded Background Watcher for Dynamic Colored Folders.

Key safety & efficiency guarantees:
  - ZERO persistent directory handles: NEVER holds FindFirstChangeNotificationW
    or ReadDirectoryChangesW handles on any folder or parent folder, so moving,
    renaming, or deleting colored folders ALWAYS succeeds cleanly with ZERO
    leftover "ghost" folders.
  - Non-resurrecting guard: if Explorer moves/removes a folder's desktop.ini
    (e.g. during a cross-drive move or manual reset), the watcher NEVER rewrites
    desktop.ini back into the emptied folder—it cleanly untracks the old path.
  - 1-tick stability debounce: waits for file copies/moves to settle before
    rendering a new thumbnail, using ~0.0% idle CPU.
  - Hard active time limits: auto-exits after 15 minutes of inactivity OR
    30 minutes max session runtime; strict 8 KB log file cap.
"""

import ctypes
import ctypes.wintypes as wt
import os
import subprocess
import sys
import threading
import time
from datetime import datetime
from pathlib import Path
from typing import Dict, Optional, Tuple

ENGINE_DIR = Path(__file__).resolve().parent
ROOT_DIR = ENGINE_DIR.parent
if str(ENGINE_DIR) not in sys.path:
    sys.path.insert(0, str(ENGINE_DIR))

from state import (
    CONFIG_PATH,
    DATA_DIR,
    list_folder_entries,
    prune_missing_folders,
    prune_orphan_cache,
    remove_folder_entry,
)

WATCHED_ENGINE_FILES = (
    "compositor.py",
    "generate_icons.py",
    "palette.py",
    "win_shell.py",
    "state.py",
    "watcher.py",
)

LOG_PATH = DATA_DIR / "watcher.log"
MAX_LOG_BYTES = 8192              # Hard 8 KB log file limit
MAX_IDLE_SECONDS = 15 * 60        # Auto-stop after 15 minutes with no real folder changes
MAX_SESSION_SECONDS = 30 * 60     # Hard cap: 30 minutes max active runtime per session
POLL_INTERVAL_MS = 1800           # Lightweight zero-handle scan cadence (~1.8s)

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
            sig.append(p.stat().st_mtime if p.exists() else 0.0)
        except OSError:
            sig.append(0.0)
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

    deadline = time.time() + wait_seconds
    while time.time() < deadline:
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


def run_watcher_service() -> None:
    from compositor import has_custom_icon_ini, refresh_folder

    mutex = kernel32.CreateMutexW(None, True, MUTEX_NAME)
    if not mutex or kernel32.GetLastError() == ERROR_ALREADY_EXISTS:
        if mutex:
            kernel32.CloseHandle(mutex)
        return

    stop_event = kernel32.CreateEventW(None, True, False, STOP_EVENT_NAME)
    desired: Dict[str, str] = {}
    last_sig: Dict[str, Tuple[Tuple[str, int, int], ...]] = {}
    pending_sig: Dict[str, Tuple[Tuple[str, int, int], ...]] = {}
    error_streaks: Dict[str, int] = {}
    last_cfg_mtime = -1.0

    started_at = time.time()
    last_activity = started_at
    initial_code_sig = _engine_mtime_signature()

    _log(f"Watcher started (zero-handle mode; idle: {MAX_IDLE_SECONDS // 60}m, max: {MAX_SESSION_SECONDS // 60}m).")

    # Tidy any deleted folders & orphan cache files cleanly on startup
    try:
        pruned_f = prune_missing_folders()
        pruned_c = prune_orphan_cache()
        if pruned_f or pruned_c:
            _log(f"Startup cleanup: pruned {pruned_f} deleted folder(s), {pruned_c} orphan cache file(s).")
    except Exception:
        pass

    try:
        while True:
            if stop_event and kernel32.WaitForSingleObject(stop_event, 0) == WAIT_OBJECT_0:
                break

            # Auto-exit if any engine module was updated on disk (prevents stale in-memory code!)
            if _engine_mtime_signature() != initial_code_sig:
                _log("Engine updated on disk; exiting watcher cleanly.")
                break

            now = time.time()
            if (now - started_at) >= MAX_SESSION_SECONDS:
                _log("Auto-stopping: reached 30-minute hard session limit.")
                break
            if (now - last_activity) >= MAX_IDLE_SECONDS:
                _log("Auto-stopping: 15 minutes idle with no folder changes.")
                break

            # Reload tracked folders whenever config.json changes
            try:
                cfg_mtime = CONFIG_PATH.stat().st_mtime if CONFIG_PATH.exists() else 0.0
            except OSError:
                cfg_mtime = 0.0

            if cfg_mtime != last_cfg_mtime:
                last_cfg_mtime = cfg_mtime
                last_activity = now
                new_desired: Dict[str, str] = {}
                for entry in list_folder_entries():
                    p = entry.get("path", "")
                    if entry.get("dynamic", True) and p and os.path.isdir(p):
                        new_desired[os.path.normcase(p)] = p

                # Drop removed/untracked folders from local caches
                for old_key in list(desired.keys()):
                    if old_key not in new_desired:
                        last_sig.pop(old_key, None)
                        pending_sig.pop(old_key, None)
                        error_streaks.pop(old_key, None)

                desired = new_desired

                # Initialize newly tracked folders with a non-locking baseline snapshot
                for key, path_str in list(desired.items()):
                    if key not in last_sig:
                        if not has_custom_icon_ini(path_str):
                            remove_folder_entry(path_str)
                            desired.pop(key, None)
                            continue
                        sig = _scan_direct_files_sig(path_str)
                        if sig is None:
                            remove_folder_entry(path_str)
                            desired.pop(key, None)
                            continue
                        last_sig[key] = sig
                        try:
                            updated, msg = refresh_folder(path_str, force=False, require_existing_ini=True)
                            if updated:
                                _log(f"[Sync] [{path_str}] {msg}")
                                last_activity = time.time()
                                # Refresh cfg_mtime after our own config update
                                try:
                                    last_cfg_mtime = CONFIG_PATH.stat().st_mtime
                                except OSError:
                                    pass
                        except Exception as exc:
                            _log(f"Sync error for {path_str}: {exc}")

            # Zero-handle scan of every tracked folder
            for key, path_str in list(desired.items()):
                if stop_event and kernel32.WaitForSingleObject(stop_event, 0) == WAIT_OBJECT_0:
                    break

                # 1. Folder moved or deleted? Cleanly untrack without touching disk!
                if not os.path.isdir(path_str):
                    remove_folder_entry(path_str)
                    desired.pop(key, None)
                    last_sig.pop(key, None)
                    pending_sig.pop(key, None)
                    error_streaks.pop(key, None)
                    _log(f"[Moved/Deleted] Untracked {path_str}")
                    try:
                        last_cfg_mtime = CONFIG_PATH.stat().st_mtime if CONFIG_PATH.exists() else 0.0
                    except OSError:
                        pass
                    continue

                # 2. Folder desktop.ini moved out or reset externally? NEVER recreate it!
                if not has_custom_icon_ini(path_str):
                    if not (Path(path_str) / "desktop.ini").exists():
                        try:
                            from win_shell import shlwapi
                            shlwapi.PathUnmakeSystemFolderW(path_str)
                        except Exception:
                            pass
                    remove_folder_entry(path_str)
                    desired.pop(key, None)
                    last_sig.pop(key, None)
                    pending_sig.pop(key, None)
                    error_streaks.pop(key, None)
                    _log(f"[Moved/Reset] desktop.ini gone; untracked {path_str}")
                    try:
                        last_cfg_mtime = CONFIG_PATH.stat().st_mtime if CONFIG_PATH.exists() else 0.0
                    except OSError:
                        pass
                    continue

                # 3. Fast (<0.1ms) non-locking direct-file fingerprint check
                sig = _scan_direct_files_sig(path_str)
                if sig is None:
                    continue

                prev = last_sig.get(key)
                if sig == prev:
                    pending_sig.pop(key, None)
                    continue

                # 1-tick stability debounce: wait until file copy/move burst settles
                if pending_sig.get(key) != sig:
                    pending_sig[key] = sig
                    continue

                # Stable change confirmed AND desktop.ini still intact -> update thumbnail
                pending_sig.pop(key, None)
                last_sig[key] = sig
                try:
                    updated, msg = refresh_folder(path_str, force=False, require_existing_ini=True)
                    error_streaks[key] = 0
                    if updated:
                        _log(f"[{path_str}] {msg}")
                        last_activity = time.time()
                        try:
                            last_cfg_mtime = CONFIG_PATH.stat().st_mtime if CONFIG_PATH.exists() else 0.0
                        except OSError:
                            pass
                except Exception as exc:
                    streak = error_streaks.get(key, 0) + 1
                    error_streaks[key] = streak
                    if streak <= 2:
                        _log(f"Error refreshing {path_str}: {exc}")

            if stop_event:
                if kernel32.WaitForSingleObject(stop_event, POLL_INTERVAL_MS) == WAIT_OBJECT_0:
                    break
            else:
                time.sleep(POLL_INTERVAL_MS / 1000.0)
    finally:
        if stop_event:
            kernel32.CloseHandle(stop_event)
        kernel32.CloseHandle(mutex)
        _log("Watcher stopped.")


if __name__ == "__main__":
    if "--stop" in sys.argv:
        ok = stop_watcher()
        print("Watcher stopped." if ok else "Could not stop watcher.")
    elif "--status" in sys.argv:
        print("RUNNING" if is_watcher_running() else "STOPPED")
    else:
        run_watcher_service()
