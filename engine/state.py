"""
Persistent Folder Color State Store (config.json).

Tracks all colored folders, their chosen color slug, whether dynamic live
thumbnails are enabled, and cache metadata. Uses a Windows named mutex plus
atomic file replacement with retry so concurrent shell invocations, the flyout
worker, and the background watcher can never race or lose updates.
"""

import contextlib
import ctypes
import ctypes.wintypes as wt
import hashlib
import json
import os
import tempfile
import time
from pathlib import Path
from typing import Dict, Iterator, List, Optional

ROOT_DIR = Path(__file__).resolve().parent.parent


def _resolve_data_dir() -> Path:
    """
    When installed from the Microsoft Store inside read-only C:\\Program Files\\WindowsApps,
    store all writable state (config.json, cache/, watcher.log, custom/glass icons) in
    %LOCALAPPDATA%\\FolderColorData so File Explorer can always read icon files and they
    survive Store version updates. Outside WindowsApps, use ROOT_DIR directly.
    """
    if "windowsapps" in str(ROOT_DIR).lower() or not os.access(str(ROOT_DIR), os.W_OK):
        base = Path(os.environ.get("LOCALAPPDATA") or (Path.home() / "AppData" / "Local"))
        d = base / "FolderColorData"
        d.mkdir(parents=True, exist_ok=True)
        return d
    return ROOT_DIR


DATA_DIR = _resolve_data_dir()
CONFIG_PATH = DATA_DIR / "config.json"
CACHE_DIR = DATA_DIR / "cache"

_CONFIG_MUTEX_NAME = "Local\\FluentFolderIconsConfigLock_v1"
_WAIT_TIMEOUT_MS = 5000

_kernel32 = ctypes.windll.kernel32
_kernel32.CreateMutexW.argtypes = [ctypes.c_void_p, wt.BOOL, wt.LPCWSTR]
_kernel32.CreateMutexW.restype = wt.HANDLE
_kernel32.WaitForSingleObject.argtypes = [wt.HANDLE, wt.DWORD]
_kernel32.WaitForSingleObject.restype = wt.DWORD
_kernel32.ReleaseMutex.argtypes = [wt.HANDLE]
_kernel32.ReleaseMutex.restype = wt.BOOL
_kernel32.CloseHandle.argtypes = [wt.HANDLE]
_kernel32.CloseHandle.restype = wt.BOOL


@contextlib.contextmanager
def _config_lock() -> Iterator[None]:
    """Cross-process Windows mutex guarding config.json read-modify-write."""
    h = _kernel32.CreateMutexW(None, False, _CONFIG_MUTEX_NAME)
    acquired = False
    if h:
        res = _kernel32.WaitForSingleObject(h, _WAIT_TIMEOUT_MS)
        # WAIT_OBJECT_0 (0x0) or WAIT_ABANDONED (0x80) both grant ownership
        acquired = res in (0x00000000, 0x00000080)
    try:
        yield
    finally:
        if h:
            if acquired:
                _kernel32.ReleaseMutex(h)
            _kernel32.CloseHandle(h)


def normalize_folder_key(folder_path: str | Path) -> str:
    return os.path.normcase(os.path.abspath(str(folder_path)))


def folder_id(folder_path: str | Path) -> str:
    key = normalize_folder_key(folder_path)
    return hashlib.sha1(key.encode("utf-8")).hexdigest()[:12]


DEFAULT_RECENT_COLORS = ["#4F46E5", "#A569D7", "#7CD088", "#EE700E"]


def _load_config_unlocked() -> Dict:
    if not CONFIG_PATH.exists():
        return {"folders": {}, "recent_colors": list(DEFAULT_RECENT_COLORS), "recent_glass": {}}
    last_exc = None
    for attempt in range(5):
        try:
            data = json.loads(CONFIG_PATH.read_text(encoding="utf-8"))
            if not isinstance(data, dict):
                return {"folders": {}, "recent_colors": list(DEFAULT_RECENT_COLORS), "recent_glass": {}}
            data.setdefault("folders", {})
            data.setdefault("recent_colors", list(DEFAULT_RECENT_COLORS))
            data.setdefault("recent_glass", {})
            return data
        except (PermissionError, OSError) as exc:
            last_exc = exc
            time.sleep(0.02 * (attempt + 1))
        except Exception:
            return {"folders": {}, "recent_colors": list(DEFAULT_RECENT_COLORS), "recent_glass": {}}
    _ = last_exc
    return {"folders": {}, "recent_colors": list(DEFAULT_RECENT_COLORS), "recent_glass": {}}


def _save_config_unlocked(data: Dict) -> None:
    DATA_DIR.mkdir(parents=True, exist_ok=True)
    fd, tmp_name = tempfile.mkstemp(prefix=".cfg_", suffix=".tmp", dir=str(DATA_DIR))
    try:
        with os.fdopen(fd, "w", encoding="utf-8") as f:
            json.dump(data, f, indent=2)
        last_err: Optional[OSError] = None
        for attempt in range(8):
            try:
                os.replace(tmp_name, CONFIG_PATH)
                return
            except (PermissionError, OSError) as exc:
                last_err = exc
                time.sleep(0.02 * (attempt + 1))
        if last_err is not None:
            raise last_err
    except Exception:
        try:
            os.unlink(tmp_name)
        except OSError:
            pass
        raise


def load_config() -> Dict:
    with _config_lock():
        return _load_config_unlocked()


def get_recent_colors(max_count: int = 4) -> List[str]:
    cfg = load_config()
    rec = [str(c).upper() for c in cfg.get("recent_colors", []) if isinstance(c, str) and c.startswith("#") and len(c) == 7]
    if not rec:
        rec = list(DEFAULT_RECENT_COLORS)
    return rec[:max_count]


def get_recent_color_glass(hex_color: str) -> Optional[bool]:
    h = hex_color.strip().upper()
    if not h.startswith("#"):
        h = "#" + h
    cfg = load_config()
    rg = cfg.get("recent_glass", {})
    if isinstance(rg, dict) and h in rg:
        return bool(rg[h])
    return None


def add_recent_color(hex_color: str, max_count: int = 4, glass: Optional[bool] = None) -> List[str]:
    h = hex_color.strip().upper()
    if not h.startswith("#"):
        h = "#" + h
    if len(h) != 7:
        return get_recent_colors(max_count)
    with _config_lock():
        cfg = _load_config_unlocked()
        rec = [str(c).upper() for c in cfg.get("recent_colors", []) if isinstance(c, str) and c.upper() != h]
        rec.insert(0, h)
        rec = rec[:max_count]
        cfg["recent_colors"] = rec
        if glass is not None:
            rg = cfg.get("recent_glass", {})
            if not isinstance(rg, dict):
                rg = {}
            rg[h] = bool(glass)
            cfg["recent_glass"] = {k: v for k, v in rg.items() if k in rec}
        _save_config_unlocked(cfg)
        return rec


def save_config(data: Dict) -> None:
    with _config_lock():
        _save_config_unlocked(data)


def get_folder_entry(folder_path: str | Path) -> Optional[Dict]:
    cfg = load_config()
    return cfg["folders"].get(normalize_folder_key(folder_path))


def upsert_folder_entry(
    folder_path: str | Path,
    color_slug: str,
    dynamic: bool = True,
    last_hash: str = "",
    last_ico: str = "",
    glass: bool = False,
    glass_transparency: int = 38,
    glass_blur: int = 62,
) -> Dict:
    abs_path = os.path.abspath(str(folder_path))
    key = normalize_folder_key(abs_path)
    with _config_lock():
        cfg = _load_config_unlocked()
        entry = {
            "path": abs_path,
            "color": color_slug,
            "dynamic": bool(dynamic),
            "glass": bool(glass),
            "glass_transparency": int(glass_transparency),
            "glass_blur": int(glass_blur),
            "last_hash": last_hash,
            "last_ico": last_ico,
        }
        cfg["folders"][key] = entry
        _save_config_unlocked(cfg)
        return entry


def remove_folder_entry(folder_path: str | Path, delete_cache: bool = False) -> None:
    key = normalize_folder_key(folder_path)
    with _config_lock():
        cfg = _load_config_unlocked()
        if key in cfg["folders"]:
            del cfg["folders"][key]
            _save_config_unlocked(cfg)
    if delete_cache:
        cleanup_folder_cache(folder_path)


def list_folder_entries() -> List[Dict]:
    cfg = load_config()
    entries = list(cfg["folders"].values())
    entries.sort(key=lambda e: e.get("path", "").lower())
    return entries


def cleanup_folder_cache(folder_path: str | Path, keep_filename: Optional[str] = None) -> None:
    if not CACHE_DIR.exists():
        return
    fid = folder_id(folder_path)
    prefix = f"{fid}_"
    for p in CACHE_DIR.iterdir():
        if p.name.startswith(prefix) and p.name != keep_filename:
            try:
                p.unlink()
            except OSError:
                pass


def prune_missing_folders() -> int:
    """Remove tracked folders that no longer exist at their old path without deleting moved .ico caches."""
    removed_paths: List[str] = []
    with _config_lock():
        cfg = _load_config_unlocked()
        folders = cfg.get("folders", {})
        for key in list(folders.keys()):
            p = folders[key].get("path", "")
            if not p or not os.path.isdir(p):
                removed_paths.append(p or key)
                del folders[key]
        if removed_paths:
            _save_config_unlocked(cfg)
    return len(removed_paths)


def prune_orphan_cache() -> int:
    """Delete any .ico in cache/ not referenced by any currently tracked folder."""
    if not CACHE_DIR.exists():
        return 0
    cfg = load_config()
    active_names = set()
    for entry in cfg.get("folders", {}).values():
        ico = entry.get("last_ico", "")
        if ico:
            active_names.add(os.path.normcase(os.path.basename(ico)))
    removed = 0
    for p in CACHE_DIR.iterdir():
        if p.is_file() and p.suffix.lower() == ".ico":
            if os.path.normcase(p.name) not in active_names:
                try:
                    p.unlink()
                    removed += 1
                except OSError:
                    pass
    return removed
