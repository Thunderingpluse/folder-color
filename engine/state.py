"""
Persistent Folder Color State Store (config.json) — v2.4.0 Fail-Closed Transactional Store.

Blood Architecture (01_core_invariants_and_owners):
  - Single canonical owner for config.json persistence & schema (schema_version = 2).
  - Fail-closed recovery: retries transient sharing violations -> falls back to
    config.json.bak -> quarantines unreadable non-empty primary to
    config.json.corrupt-<ts> and raises ConfigCorruptError instead of silently
    overwriting user folders with {}.
  - Reentrant config_transaction(): 1 cross-process Windows mutex acquire -> 1 read ->
    N in-memory mutations -> 1 fsync'd atomic write + .bak mirror refresh.
  - 8-slot pinnable Recent Colors (up to 4 pinned favorites + glass + frost) and
    fail-closed Backup Export/Import (`backup_version = 1`).
  - 100% backward-compatible with v2.0–v2.3 config.json files and public APIs.
"""

from __future__ import annotations

import contextlib
import ctypes
import ctypes.wintypes as wt
import hashlib
import json
import os
import re
import shutil
import tempfile
import threading
import time
from datetime import datetime, timezone
from pathlib import Path
from typing import Callable, Dict, Iterable, Iterator, List, Optional, Tuple

ROOT_DIR = Path(__file__).resolve().parent.parent


def _resolve_data_dir() -> Path:
    """
    When installed from the Microsoft Store inside read-only C:\\Program Files\\WindowsApps,
    store all writable state (config.json, cache/, watcher.log, custom/glass icons) in
    hidden %USERPROFILE%\\.FolderColorData (never %LOCALAPPDATA%, which MSIX silently
    redirects into LocalCache\\Local\\ VFS) so File Explorer and unpackaged workers share
    one consistent directory. Outside WindowsApps (including staged runs & Standalone EXE),
    use ROOT_DIR directly.
    """
    if "windowsapps" in str(ROOT_DIR).lower() or not os.access(str(ROOT_DIR), os.W_OK):
        d = Path.home() / ".FolderColorData"
        d.mkdir(parents=True, exist_ok=True)
        try:
            k32 = ctypes.windll.kernel32
            attrs = int(k32.GetFileAttributesW(str(d)))
            if attrs != 0xFFFFFFFF and not (attrs & 0x02):
                k32.SetFileAttributesW(str(d), attrs | 0x02)
        except Exception:
            pass
        return d
    return ROOT_DIR


DATA_DIR = _resolve_data_dir()
CONFIG_PATH = DATA_DIR / "config.json"
CONFIG_BACKUP_PATH = DATA_DIR / "config.json.bak"
CACHE_DIR = DATA_DIR / "cache"

CONFIG_SCHEMA_VERSION = 2
DEFAULT_MAX_RECENT = 8
DEFAULT_MAX_PINNED = 4
BACKUP_VERSION = 1
DEFAULT_FROST_LEVELS = (0, 12, 25, 38, 50, 62, 75, 88, 100)
DEFAULT_RECENT_COLORS = ["#4F46E5", "#A569D7", "#7CD088", "#EE700E"]
_HEX_RE = re.compile(r"^#[0-9A-F]{6}$")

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


class ConfigCorruptError(RuntimeError):
    """Raised when both config.json and config.json.bak are unreadable/corrupt (fail-closed)."""


class BackupValidationError(ValueError):
    """Raised when an imported backup JSON file fails strict schema validation (fail-closed)."""


def _normalize_hex(hex_color: object) -> Optional[str]:
    if not isinstance(hex_color, str):
        return None
    h = hex_color.strip().upper()
    if not h.startswith("#"):
        h = "#" + h
    return h if _HEX_RE.match(h) else None


def _snap_frost(pct: int) -> int:
    return min(DEFAULT_FROST_LEVELS, key=lambda lv: abs(int(pct) - lv))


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


def _default_config() -> Dict:
    return {
        "schema_version": CONFIG_SCHEMA_VERSION,
        "folders": {},
        "recent_colors": list(DEFAULT_RECENT_COLORS),
        "recent_glass": {},
        "recent_frost": {},
        "pinned_colors": [],
    }


def _normalize_config(data: object) -> Optional[Dict]:
    if not isinstance(data, dict):
        return None
    out = dict(data)
    out.setdefault("schema_version", CONFIG_SCHEMA_VERSION)
    if not isinstance(out.get("folders"), dict):
        out["folders"] = {}
    if not isinstance(out.get("recent_colors"), list):
        out["recent_colors"] = list(DEFAULT_RECENT_COLORS)
    if not isinstance(out.get("recent_glass"), dict):
        out["recent_glass"] = {}
    if not isinstance(out.get("recent_frost"), dict):
        out["recent_frost"] = {}
    if not isinstance(out.get("pinned_colors"), list):
        out["pinned_colors"] = []
    return out


def _try_read_json_file(path: Path, retries: int = 5) -> Tuple[Optional[Dict], bool]:
    """
    Returns (parsed_dict_or_None, file_existed_and_nonempty).
    Retries transient PermissionError/OSError (AV/Explorer sharing violations).
    """
    if not path.exists():
        return None, False
    non_empty = False
    for attempt in range(retries):
        try:
            raw = path.read_text(encoding="utf-8-sig")
            if raw.strip():
                non_empty = True
            else:
                return None, False
            parsed = _normalize_config(json.loads(raw))
            if parsed is not None:
                return parsed, True
            return None, True
        except (PermissionError, OSError):
            non_empty = True
            time.sleep(0.02 * (attempt + 1))
        except (json.JSONDecodeError, UnicodeDecodeError, ValueError):
            return None, True
    return None, non_empty


def _atomic_write_json(path: Path, data: Dict, fsync: bool = True) -> None:
    path.parent.mkdir(parents=True, exist_ok=True)
    fd, tmp_name = tempfile.mkstemp(prefix=f".{path.name}_", suffix=".tmp", dir=str(path.parent))
    try:
        with os.fdopen(fd, "w", encoding="utf-8") as f:
            json.dump(data, f, indent=2)
            f.flush()
            if fsync:
                try:
                    os.fsync(f.fileno())
                except OSError:
                    pass
        last_err: Optional[OSError] = None
        for attempt in range(8):
            try:
                os.replace(tmp_name, path)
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


class TransactionalConfigStore:
    """
    Fail-closed, reentrant transactional store for config.json + config.json.bak.
    Tracks `write_count` for verification and diagnostics.
    """

    def __init__(
        self,
        config_path: Optional[Path] = None,
        lock_factory: Callable[[], contextlib.AbstractContextManager] = _config_lock,
        backup_path: Optional[Path] = None,
    ) -> None:
        self._explicit_config_path = Path(config_path) if config_path is not None else None
        self._explicit_backup_path = Path(backup_path) if backup_path is not None else None
        self._lock_factory = lock_factory
        self._tls = threading.local()
        self.write_count: int = 0

    @property
    def config_path(self) -> Path:
        return self._explicit_config_path if self._explicit_config_path is not None else CONFIG_PATH

    @property
    def backup_path(self) -> Path:
        if self._explicit_backup_path is not None:
            return self._explicit_backup_path
        if self._explicit_config_path is not None:
            return self._explicit_config_path.with_name(self._explicit_config_path.name + ".bak")
        # Follow CONFIG_PATH dynamically if caller monkeypatched state.CONFIG_PATH
        if CONFIG_PATH.parent == CONFIG_BACKUP_PATH.parent and CONFIG_BACKUP_PATH.name == CONFIG_PATH.name + ".bak":
            return CONFIG_BACKUP_PATH
        return CONFIG_PATH.with_name(CONFIG_PATH.name + ".bak")

    def _tx_depth(self) -> int:
        return int(getattr(self._tls, "depth", 0))

    def _tx_cfg(self) -> Optional[Dict]:
        return getattr(self._tls, "cfg", None)

    def _quarantine_corrupt_primary(self) -> None:
        try:
            cp = self.config_path
            if not cp.exists():
                return
            ts = int(time.time())
            q = cp.with_name(f"{cp.name}.corrupt-{ts}")
            if q.exists():
                q = cp.with_name(f"{cp.name}.corrupt-{ts}-{time.monotonic_ns() % 100000}")
            shutil.copy2(cp, q)
        except OSError:
            pass

    def _load_unlocked(self, allow_quarantine: bool = True) -> Dict:
        primary, primary_nonempty = _try_read_json_file(self.config_path)
        if primary is not None:
            return primary

        # Primary missing, empty, or corrupt -> attempt seamless recovery from .bak
        backup, _ = _try_read_json_file(self.backup_path)
        if backup is not None:
            quarantined = False
            if primary_nonempty and allow_quarantine:
                self._quarantine_corrupt_primary()
                quarantined = True
            try:
                from diag_log import log_event
                log_event("state", "config_bak_recovered", level="warn", detail={"quarantined": quarantined})
            except Exception:
                pass
            return backup

        if primary_nonempty:
            # FAIL-CLOSED: never silently overwrite unreadable non-empty user config with {}
            if allow_quarantine:
                self._quarantine_corrupt_primary()
            try:
                from diag_log import log_event
                log_event("state", "config_corrupt_quarantined", level="error", detail={"quarantined": bool(allow_quarantine)})
            except Exception:
                pass
            raise ConfigCorruptError(
                f"Both {self.config_path} and {self.backup_path} are unreadable/corrupt; "
                "refusing to silently overwrite user state."
            )

        return _default_config()

    def _save_unlocked(self, data: Dict) -> None:
        data["schema_version"] = CONFIG_SCHEMA_VERSION
        # 1. Commit primary atomically (temp + fsync + os.replace)
        _atomic_write_json(self.config_path, data, fsync=True)
        self.write_count += 1
        # 2. Refresh last-known-good .bak mirror atomically (best-effort)
        try:
            _atomic_write_json(self.backup_path, data, fsync=False)
        except OSError:
            pass

    def load(self) -> Dict:
        if self._tx_depth() > 0:
            cfg = self._tx_cfg()
            if cfg is not None:
                return cfg
        with self._lock_factory():
            return self._load_unlocked(allow_quarantine=False)

    def save(self, data: Dict) -> None:
        if self._tx_depth() > 0:
            cfg = self._tx_cfg()
            if cfg is not None:
                if cfg is not data:
                    cfg.clear()
                    cfg.update(data)
                self._tls.dirty = True
                return
        with self._lock_factory():
            self._save_unlocked(data)

    @contextlib.contextmanager
    def transaction(self) -> Iterator[Dict]:
        """
        Reentrant batch transaction:
          with store.transaction() as cfg:
              ...
        Acquires the mutex once, loads once, and commits atomically once on clean
        exit only if the config actually changed. Rolls back on exception.
        """
        depth = self._tx_depth()
        if depth > 0 and self._tx_cfg() is not None:
            self._tls.depth = depth + 1
            try:
                yield self._tls.cfg
            finally:
                self._tls.depth = depth
            return

        with self._lock_factory():
            cfg = self._load_unlocked(allow_quarantine=True)
            before_snapshot = json.dumps(cfg, sort_keys=True)
            self._tls.cfg = cfg
            self._tls.dirty = False
            self._tls.depth = 1
            try:
                yield cfg
            except Exception:
                # Rollback: discard in-memory mutations without touching disk
                raise
            else:
                after_snapshot = json.dumps(cfg, sort_keys=True)
                if getattr(self._tls, "dirty", False) or after_snapshot != before_snapshot:
                    self._save_unlocked(cfg)
            finally:
                self._tls.depth = 0
                self._tls.cfg = None
                self._tls.dirty = False

    def mark_dirty(self) -> None:
        if self._tx_depth() > 0:
            self._tls.dirty = True


_DEFAULT_STORE = TransactionalConfigStore()


def config_transaction() -> contextlib.AbstractContextManager[Dict]:
    """Open (or join) a reentrant fail-closed config.json transaction."""
    return _DEFAULT_STORE.transaction()


def get_config_write_count() -> int:
    """Diagnostic counter: number of atomic primary config.json writes performed."""
    return _DEFAULT_STORE.write_count


def reset_config_write_count() -> None:
    _DEFAULT_STORE.write_count = 0


def _load_config_unlocked() -> Dict:
    return _DEFAULT_STORE._load_unlocked(allow_quarantine=True)


def _save_config_unlocked(data: Dict) -> None:
    _DEFAULT_STORE._save_unlocked(data)


def load_config() -> Dict:
    return _DEFAULT_STORE.load()


def save_config(data: Dict) -> None:
    _DEFAULT_STORE.save(data)


def get_recent_colors(max_count: int = DEFAULT_MAX_RECENT) -> List[str]:
    cfg = load_config()
    pinned = []
    seen = set()
    for x in cfg.get("pinned_colors", []):
        nh = _normalize_hex(x)
        if nh and nh not in seen:
            seen.add(nh)
            pinned.append(nh)
    pinned = pinned[:DEFAULT_MAX_PINNED]
    rec = list(pinned)
    for x in cfg.get("recent_colors", []):
        nh = _normalize_hex(x)
        if nh and nh not in seen:
            seen.add(nh)
            rec.append(nh)
    if not rec:
        rec = list(DEFAULT_RECENT_COLORS)
    return rec[:max(len(pinned), int(max_count))]


def get_pinned_colors(max_count: int = DEFAULT_MAX_PINNED) -> List[str]:
    cfg = load_config()
    seen = set()
    out: List[str] = []
    for x in cfg.get("pinned_colors", []):
        nh = _normalize_hex(x)
        if nh and nh not in seen:
            seen.add(nh)
            out.append(nh)
    return out[:max(0, int(max_count))]


def get_recent_color_glass(hex_color: str) -> Optional[bool]:
    h = _normalize_hex(hex_color)
    if not h:
        return None
    cfg = load_config()
    rg = cfg.get("recent_glass", {})
    if isinstance(rg, dict):
        for k, v in rg.items():
            if _normalize_hex(k) == h:
                return bool(v)
    return None


def get_recent_color_frost(hex_color: str) -> Optional[int]:
    h = _normalize_hex(hex_color)
    if not h:
        return None
    cfg = load_config()
    rf = cfg.get("recent_frost", {})
    if isinstance(rf, dict):
        for k, v in rf.items():
            if _normalize_hex(k) == h and isinstance(v, (int, float)):
                return _snap_frost(int(round(v)))
    return None


def add_recent_color(
    hex_color: str,
    max_count: int = DEFAULT_MAX_RECENT,
    glass: Optional[bool] = None,
    frost: Optional[int] = None,
) -> List[str]:
    h = _normalize_hex(hex_color)
    if h is None:
        return get_recent_colors(max_count)
    with config_transaction() as cfg:
        seen_p = set()
        pinned_clean: List[str] = []
        for x in cfg.get("pinned_colors", []):
            nh = _normalize_hex(x)
            if nh and nh not in seen_p:
                seen_p.add(nh)
                pinned_clean.append(nh)
        pinned_clean = pinned_clean[:DEFAULT_MAX_PINNED]
        seen_p = set(pinned_clean)

        existing_rec = [
            nh for nh in (_normalize_hex(x) for x in cfg.get("recent_colors", []))
            if nh is not None
        ]
        unpinned = [r for r in existing_rec if r not in seen_p and r != h]
        if h not in seen_p:
            unpinned.insert(0, h)

        limit = max(len(pinned_clean), int(max_count))
        rec = (pinned_clean + unpinned)[:limit]
        active = set(rec)

        cfg["pinned_colors"] = pinned_clean
        cfg["recent_colors"] = rec

        rg = cfg.get("recent_glass", {})
        if not isinstance(rg, dict):
            rg = {}
        rg_norm = {
            nk: bool(v)
            for k, v in rg.items()
            for nk in (_normalize_hex(k),)
            if nk is not None
        }
        if glass is not None:
            rg_norm[h] = bool(glass)
        cfg["recent_glass"] = {k: v for k, v in rg_norm.items() if k in active}

        rf = cfg.get("recent_frost", {})
        if not isinstance(rf, dict):
            rf = {}
        rf_norm: Dict[str, int] = {}
        for k, v in rf.items():
            nk = _normalize_hex(k)
            if nk and isinstance(v, (int, float)):
                rf_norm[nk] = _snap_frost(int(round(v)))
        if frost is not None:
            rf_norm[h] = _snap_frost(int(frost))
        cfg["recent_frost"] = {k: v for k, v in rf_norm.items() if k in active}
        return rec


def toggle_pin_recent_color(
    hex_color: str,
    max_pinned: int = DEFAULT_MAX_PINNED,
    max_recent: int = DEFAULT_MAX_RECENT,
) -> Tuple[List[str], List[str], bool]:
    """Toggle pin status for `hex_color`. Returns (recent_colors, pinned_colors, is_now_pinned)."""
    h = _normalize_hex(hex_color)
    if h is None:
        return get_recent_colors(max_recent), get_pinned_colors(max_pinned), False
    with config_transaction() as cfg:
        seen_p = set()
        pinned: List[str] = []
        for x in cfg.get("pinned_colors", []):
            nh = _normalize_hex(x)
            if nh and nh not in seen_p:
                seen_p.add(nh)
                pinned.append(nh)
        rec = [
            nh for nh in (_normalize_hex(x) for x in cfg.get("recent_colors", []))
            if nh is not None
        ]

        if h in pinned:
            pinned = [p for p in pinned if p != h]
            now_pinned = False
        else:
            pinned.insert(0, h)
            pinned = pinned[:max(1, int(max_pinned))]
            now_pinned = True

        pinned_set = set(pinned)
        unpinned = []
        seen_u = set()
        for r in rec:
            if r not in pinned_set and r not in seen_u:
                seen_u.add(r)
                unpinned.append(r)
        if not now_pinned and h not in seen_u:
            unpinned.insert(0, h)

        merged = (pinned + unpinned)[:max(len(pinned), int(max_recent))]
        active = set(merged)
        cfg["pinned_colors"] = pinned
        cfg["recent_colors"] = merged
        if isinstance(cfg.get("recent_glass"), dict):
            cfg["recent_glass"] = {
                nk: bool(v)
                for k, v in cfg["recent_glass"].items()
                for nk in (_normalize_hex(k),)
                if nk in active
            }
        if isinstance(cfg.get("recent_frost"), dict):
            cfg["recent_frost"] = {
                nk: _snap_frost(int(round(v)))
                for k, v in cfg["recent_frost"].items()
                for nk in (_normalize_hex(k),)
                if nk in active and isinstance(v, (int, float))
            }
        return merged, pinned, now_pinned


def remove_recent_color(hex_color: str) -> Tuple[List[str], List[str]]:
    """Remove `hex_color` from recent_colors and pinned_colors and prune its metadata."""
    h = _normalize_hex(hex_color)
    if h is None:
        return get_recent_colors(), get_pinned_colors()
    with config_transaction() as cfg:
        rec = [
            nh for nh in (_normalize_hex(x) for x in cfg.get("recent_colors", []))
            if nh and nh != h
        ]
        pinned = [
            nh for nh in (_normalize_hex(x) for x in cfg.get("pinned_colors", []))
            if nh and nh != h
        ]
        active = set(rec)
        cfg["recent_colors"] = rec
        cfg["pinned_colors"] = pinned
        if isinstance(cfg.get("recent_glass"), dict):
            cfg["recent_glass"] = {
                nk: bool(v)
                for k, v in cfg["recent_glass"].items()
                for nk in (_normalize_hex(k),)
                if nk in active
            }
        if isinstance(cfg.get("recent_frost"), dict):
            cfg["recent_frost"] = {
                nk: _snap_frost(int(round(v)))
                for k, v in cfg["recent_frost"].items()
                for nk in (_normalize_hex(k),)
                if nk in active and isinstance(v, (int, float))
            }
        return rec, pinned


def build_backup_payload(cfg: Dict, app_version: str = "2.4.0") -> Dict:
    """Create a clean, portable, versioned backup dict from live config.json."""
    folders_out: List[Dict] = []
    for entry in cfg.get("folders", {}).values():
        if not isinstance(entry, dict) or not entry.get("path"):
            continue
        blur = _snap_frost(int(entry.get("glass_blur", 62)))
        folders_out.append({
            "path": str(entry["path"]),
            "color": str(entry.get("color", "purple")),
            "dynamic": bool(entry.get("dynamic", True)),
            "glass": bool(entry.get("glass", False)),
            "glass_blur": blur,
            "glass_transparency": 100 - blur,
        })
    folders_out.sort(key=lambda e: e["path"].lower())
    return {
        "backup_version": BACKUP_VERSION,
        "app_version": str(app_version),
        "exported_utc": datetime.now(timezone.utc).strftime("%Y-%m-%dT%H:%M:%SZ"),
        "pinned_colors": list(cfg.get("pinned_colors", [])),
        "recent_colors": list(cfg.get("recent_colors", [])),
        "recent_glass": dict(cfg.get("recent_glass", {})),
        "recent_frost": dict(cfg.get("recent_frost", {})),
        "folders": folders_out,
    }


def export_backup_file(dest_path: str | Path, app_version: str = "2.4.0") -> Dict:
    """Export current Folder Color state atomically to a portable JSON backup bundle."""
    cfg = load_config()
    payload = build_backup_payload(cfg, app_version=app_version)
    _atomic_write_json(Path(dest_path), payload, fsync=True)
    return payload


def validate_backup_payload(raw_data: object) -> Dict:
    """
    Fail-closed schema validator for imported backup JSON.
    Raises BackupValidationError on any structural/type error so caller never
    touches config.json with bad input.
    """
    if not isinstance(raw_data, dict):
        raise BackupValidationError("Backup root must be a JSON object.")
    ver = raw_data.get("backup_version")
    if ver != BACKUP_VERSION:
        raise BackupValidationError(f"Unsupported or missing backup_version: {ver!r}")
    folders = raw_data.get("folders")
    if not isinstance(folders, list):
        raise BackupValidationError("Backup 'folders' must be a list.")

    clean_folders: List[Dict] = []
    for idx, item in enumerate(folders):
        if not isinstance(item, dict):
            raise BackupValidationError(f"Folder entry #{idx} must be an object.")
        p = item.get("path")
        c = item.get("color")
        if not isinstance(p, str) or not p.strip():
            raise BackupValidationError(f"Folder entry #{idx} has invalid 'path'.")
        if not isinstance(c, str) or not c.strip():
            raise BackupValidationError(f"Folder entry #{idx} has invalid 'color'.")
        try:
            blur = _snap_frost(int(item.get("glass_blur", 62)))
        except (TypeError, ValueError) as exc:
            raise BackupValidationError(f"Folder entry #{idx} has invalid 'glass_blur'.") from exc
        clean_folders.append({
            "path": p.strip(),
            "color": c.strip(),
            "dynamic": bool(item.get("dynamic", True)),
            "glass": bool(item.get("glass", False)),
            "glass_blur": blur,
            "glass_transparency": 100 - blur,
        })

    raw_pinned = raw_data.get("pinned_colors", [])
    if not isinstance(raw_pinned, list):
        raise BackupValidationError("Backup 'pinned_colors' must be a list.")
    raw_recent = raw_data.get("recent_colors", [])
    if not isinstance(raw_recent, list):
        raise BackupValidationError("Backup 'recent_colors' must be a list.")

    pinned: List[str] = []
    seen_p = set()
    for x in raw_pinned:
        nh = _normalize_hex(x)
        if nh and nh not in seen_p:
            seen_p.add(nh)
            pinned.append(nh)
    pinned = pinned[:DEFAULT_MAX_PINNED]
    pinned_set = set(pinned)

    recent_unpinned: List[str] = []
    seen_u = set()
    for x in raw_recent:
        nh = _normalize_hex(x)
        if nh and nh not in pinned_set and nh not in seen_u:
            seen_u.add(nh)
            recent_unpinned.append(nh)
    merged_recent = (pinned + recent_unpinned)[:max(len(pinned), DEFAULT_MAX_RECENT)]
    active = set(merged_recent)

    rg_raw = raw_data.get("recent_glass", {})
    rg = {
        nk: bool(v)
        for k, v in (rg_raw.items() if isinstance(rg_raw, dict) else [])
        for nk in (_normalize_hex(k),)
        if nk in active
    }
    rf_raw = raw_data.get("recent_frost", {})
    rf = {
        nk: _snap_frost(int(round(v)))
        for k, v in (rf_raw.items() if isinstance(rf_raw, dict) else [])
        for nk in (_normalize_hex(k),)
        if nk in active and isinstance(v, (int, float))
    }

    return {
        "backup_version": BACKUP_VERSION,
        "pinned_colors": pinned,
        "recent_colors": merged_recent,
        "recent_glass": rg,
        "recent_frost": rf,
        "folders": clean_folders,
    }


def load_and_validate_backup(src_path: str | Path) -> Dict:
    """Read and strictly validate a backup JSON file (raises BackupValidationError on failure)."""
    p = Path(src_path)
    if not p.is_file():
        raise BackupValidationError(f"Backup file not found: {p}")
    try:
        raw_text = p.read_text(encoding="utf-8-sig")
    except OSError as exc:
        raise BackupValidationError(f"Could not read backup file: {exc}") from exc
    try:
        parsed = json.loads(raw_text)
    except (json.JSONDecodeError, ValueError) as exc:
        raise BackupValidationError(f"Invalid JSON in backup file: {exc}") from exc
    return validate_backup_payload(parsed)


def import_backup_state(clean_backup: Dict) -> Tuple[List[Dict], List[Dict]]:
    """
    Commit validated backup palette preferences (`pinned_colors`, `recent_colors`,
    `recent_glass`, `recent_frost`) in ONE config_transaction(), and partition
    backup folders into (existing_on_this_pc, missing_on_this_pc).
    """
    validated = validate_backup_payload(clean_backup)
    with config_transaction() as cfg:
        cfg["pinned_colors"] = list(validated["pinned_colors"])
        cfg["recent_colors"] = list(validated["recent_colors"])
        cfg["recent_glass"] = dict(validated["recent_glass"])
        cfg["recent_frost"] = dict(validated["recent_frost"])

    existing: List[Dict] = []
    missing: List[Dict] = []
    for entry in validated["folders"]:
        if os.path.isdir(entry["path"]):
            existing.append(entry)
        else:
            missing.append(entry)

    try:
        from diag_log import log_event
        log_event(
            "state",
            "backup_imported",
            detail={"existing": len(existing), "missing": len(missing)},
        )
    except Exception:
        pass
    return existing, missing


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
    with config_transaction() as cfg:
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
        return entry


def upsert_folders_batch(entries: Iterable[Dict]) -> int:
    """Commit multiple folder entry dicts in a single atomic config transaction."""
    count = 0
    with config_transaction() as cfg:
        folders = cfg.setdefault("folders", {})
        for item in entries:
            abs_path = os.path.abspath(str(item["path"]))
            key = normalize_folder_key(abs_path)
            folders[key] = {
                "path": abs_path,
                "color": item["color"],
                "dynamic": bool(item.get("dynamic", True)),
                "glass": bool(item.get("glass", False)),
                "glass_transparency": int(item.get("glass_transparency", 38)),
                "glass_blur": int(item.get("glass_blur", 62)),
                "last_hash": str(item.get("last_hash", "")),
                "last_ico": str(item.get("last_ico", "")),
            }
            count += 1
    return count


def remove_folder_entry(folder_path: str | Path, delete_cache: bool = False) -> None:
    key = normalize_folder_key(folder_path)
    with config_transaction() as cfg:
        if key in cfg["folders"]:
            del cfg["folders"][key]
    if delete_cache:
        cleanup_folder_cache(folder_path)


def remove_folders_batch(folder_paths: Iterable[str | Path], delete_cache: bool = False) -> int:
    """Remove multiple tracked folder entries in a single atomic config transaction."""
    paths = [str(p) for p in folder_paths]
    removed = 0
    with config_transaction() as cfg:
        folders = cfg.get("folders", {})
        for p in paths:
            key = normalize_folder_key(p)
            if key in folders:
                del folders[key]
                removed += 1
    if delete_cache:
        for p in paths:
            cleanup_folder_cache(p)
    return removed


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
    removed_count = 0
    with config_transaction() as cfg:
        folders = cfg.get("folders", {})
        for key in list(folders.keys()):
            p = folders[key].get("path", "")
            if not p or not os.path.isdir(p):
                del folders[key]
                removed_count += 1
    return removed_count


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
