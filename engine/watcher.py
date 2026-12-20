"""
Lightweight, Time-Bounded Event-Driven Background Watcher for Dynamic Colored Folders.

Key safety & efficiency guarantees:
  - Watches ONLY direct top-level file changes (bWatchSubtree=False) so nested
    folders, cache/, config.json, and watcher.log can NEVER cause feedback loops.
  - Hard active time limits: automatically exits after 15 minutes of inactivity
    OR 30 minutes total active session time (whichever comes first) so it never
    runs indefinitely in the background.
  - Strict tiny log cap (max 8 KB, truncated cleanly) + error backoff guard.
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
from typing import Dict

ENGINE_DIR = Path(__file__).resolve().parent
ROOT_DIR = ENGINE_DIR.parent
if str(ENGINE_DIR) not in sys.path:
    sys.path.insert(0, str(ENGINE_DIR))

from state import CONFIG_PATH, DATA_DIR, list_folder_entries, prune_missing_folders, prune_orphan_cache

WATCHED_ENGINE_FILES = (
    "compositor.py",
    "generate_icons.py",
    "palette.py",
    "win_shell.py",
    "state.py",
    "watcher.py",
)


def _engine_mtime_signature() -> tuple:
    sig = []
    for name in WATCHED_ENGINE_FILES:
        p = ENGINE_DIR / name
        try:
            sig.append(p.stat().st_mtime if p.exists() else 0.0)
        except OSError:
            sig.append(0.0)
    return tuple(sig)

LOG_PATH = DATA_DIR / "watcher.log"
MAX_LOG_BYTES = 8192              # Hard 8 KB log file limit
MAX_IDLE_SECONDS = 15 * 60        # Auto-stop after 15 minutes with no real folder changes
MAX_SESSION_SECONDS = 30 * 60     # Hard cap: 30 minutes max active runtime per session

MUTEX_NAME = "Local\\FluentFolderIconsWatcher_v1"
STOP_EVENT_NAME = "Local\\FluentFolderIconsWatcherStop_v1"

ERROR_ALREADY_EXISTS = 183
INVALID_HANDLE_VALUE = ctypes.c_void_p(-1).value
WAIT_OBJECT_0 = 0x00000000
WAIT_TIMEOUT = 0x00000102

FILE_NOTIFY_CHANGE_FILE_NAME = 0x00000001
FILE_NOTIFY_CHANGE_DIR_NAME = 0x00000002
FILE_NOTIFY_CHANGE_SIZE = 0x00000008
FILE_NOTIFY_CHANGE_LAST_WRITE = 0x00000010

WATCH_FILTER = (
    FILE_NOTIFY_CHANGE_FILE_NAME
    | FILE_NOTIFY_CHANGE_DIR_NAME
    | FILE_NOTIFY_CHANGE_SIZE
    | FILE_NOTIFY_CHANGE_LAST_WRITE
)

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

kernel32.FindFirstChangeNotificationW.argtypes = [wt.LPCWSTR, wt.BOOL, wt.DWORD]
kernel32.FindFirstChangeNotificationW.restype = wt.HANDLE

kernel32.FindNextChangeNotification.argtypes = [wt.HANDLE]
kernel32.FindNextChangeNotification.restype = wt.BOOL

kernel32.FindCloseChangeNotification.argtypes = [wt.HANDLE]
kernel32.FindCloseChangeNotification.restype = wt.BOOL

kernel32.WaitForSingleObject.argtypes = [wt.HANDLE, wt.DWORD]
kernel32.WaitForSingleObject.restype = wt.DWORD

SYNCHRONIZE = 0x00100000
EVENT_MODIFY_STATE = 0x0002

_log_lock = threading.Lock()


def _log(msg: str) -> None:
    with _log_lock:
        try:
            ts = datetime.now().strftime("%Y-%m-%d %H:%M:%S")
            line = f"[{ts}] {msg}\n"
            if LOG_PATH.exists() and LOG_PATH.stat().st_size > MAX_LOG_BYTES:
                # Keep only the most recent ~3 KB so the file stays strictly <= 8 KB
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
        time.sleep(0.15)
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


class FolderMonitorThread(threading.Thread):
    """Watches direct top-level changes in a single folder with debounce & self-write cooldown."""

    def __init__(self, folder_path: str, refresh_lock: threading.Lock, on_activity):
        super().__init__(daemon=True)
        self.folder_path = folder_path
        self.refresh_lock = refresh_lock
        self.on_activity = on_activity
        self.stop_flag = threading.Event()
        self._last_error = ""
        self._error_streak = 0

    def stop(self) -> None:
        self.stop_flag.set()

    def _drain_notifications(self, h_change, duration_s: float = 0.25) -> bool:
        end_t = time.time() + duration_s
        while time.time() < end_t and not self.stop_flag.is_set():
            if not kernel32.FindNextChangeNotification(h_change):
                return False
            if kernel32.WaitForSingleObject(h_change, 50) != WAIT_OBJECT_0:
                return True
        if self.stop_flag.is_set():
            return False
        return kernel32.FindNextChangeNotification(h_change)

    def run(self) -> None:
        from compositor import refresh_folder

        # bWatchSubtree = False: only watch direct children, never trigger on nested app/log files!
        h_change = kernel32.FindFirstChangeNotificationW(self.folder_path, False, WATCH_FILTER)
        if not h_change or h_change == INVALID_HANDLE_VALUE:
            _log(f"Could not watch folder: {self.folder_path}")
            return

        try:
            while not self.stop_flag.is_set():
                wait_res = kernel32.WaitForSingleObject(h_change, 600)
                if wait_res == WAIT_OBJECT_0:
                    # Interruptible debounce for file copy bursts
                    if self.stop_flag.wait(0.45):
                        break
                    if not self._drain_notifications(h_change, 0.15):
                        return
                    if self.stop_flag.is_set():
                        break

                    updated = False
                    with self.refresh_lock:
                        try:
                            updated, msg = refresh_folder(self.folder_path, force=False)
                            self._error_streak = 0
                            self._last_error = ""
                            if updated:
                                _log(f"[{self.folder_path}] {msg}")
                                self.on_activity()
                        except Exception as exc:
                            err_s = str(exc)
                            if err_s != self._last_error or self._error_streak == 0:
                                _log(f"Error refreshing {self.folder_path}: {err_s}")
                            self._last_error = err_s
                            self._error_streak += 1
                            # Circuit-breaker: back off on repeated error instead of spinning
                            if self._error_streak >= 2:
                                self.stop_flag.wait(30.0)

                    # Interruptible self-write cooldown: drain any desktop.ini change event we just caused
                    if updated and not self.stop_flag.is_set():
                        if self.stop_flag.wait(0.6):
                            break
                        if not self._drain_notifications(h_change, 0.2):
                            return
                elif wait_res == WAIT_TIMEOUT:
                    continue
                else:
                    break
        finally:
            kernel32.FindCloseChangeNotification(h_change)


def run_watcher_service() -> None:
    from compositor import refresh_folder

    mutex = kernel32.CreateMutexW(None, True, MUTEX_NAME)
    if not mutex or kernel32.GetLastError() == ERROR_ALREADY_EXISTS:
        if mutex:
            kernel32.CloseHandle(mutex)
        return

    stop_event = kernel32.CreateEventW(None, True, False, STOP_EVENT_NAME)
    refresh_lock = threading.Lock()
    monitors: Dict[str, FolderMonitorThread] = {}
    last_cfg_mtime = -1.0

    started_at = time.time()
    last_activity = [started_at]
    initial_code_sig = _engine_mtime_signature()

    def mark_activity():
        last_activity[0] = time.time()

    _log(f"Watcher started (idle limit: {MAX_IDLE_SECONDS // 60}m, max session: {MAX_SESSION_SECONDS // 60}m).")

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
            # Enforce hard active time limits so the watcher never runs indefinitely
            if (now - started_at) >= MAX_SESSION_SECONDS:
                _log("Auto-stopping: reached 30-minute hard session limit.")
                break
            if (now - last_activity[0]) >= MAX_IDLE_SECONDS:
                _log("Auto-stopping: 15 minutes idle with no folder changes.")
                break

            try:
                cfg_mtime = CONFIG_PATH.stat().st_mtime if CONFIG_PATH.exists() else 0.0
            except OSError:
                cfg_mtime = 0.0

            if cfg_mtime != last_cfg_mtime:
                last_cfg_mtime = cfg_mtime
                mark_activity()
                desired: Dict[str, str] = {}
                for entry in list_folder_entries():
                    p = entry.get("path", "")
                    if entry.get("dynamic", True) and p and os.path.isdir(p):
                        desired[os.path.normcase(p)] = p

                for key in list(monitors.keys()):
                    if key not in desired or not monitors[key].is_alive():
                        monitors[key].stop()
                        del monitors[key]

                for key, path_str in desired.items():
                    if key not in monitors:
                        with refresh_lock:
                            try:
                                updated, msg = refresh_folder(path_str, force=False)
                                if updated:
                                    _log(f"[Sync] [{path_str}] {msg}")
                            except Exception as exc:
                                _log(f"Sync error for {path_str}: {exc}")
                        t = FolderMonitorThread(path_str, refresh_lock, mark_activity)
                        t.start()
                        monitors[key] = t

            if stop_event:
                if kernel32.WaitForSingleObject(stop_event, 1500) == WAIT_OBJECT_0:
                    break
            else:
                time.sleep(1.5)
    finally:
        for mon in monitors.values():
            mon.stop()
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
