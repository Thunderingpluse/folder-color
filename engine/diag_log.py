"""
Structured Bounded JSONL Diagnostics Log (v2.4.0 — Blood pkg/log pattern).

Zero external dependencies. Keeps `DATA_DIR/diagnostics.jsonl` strictly capped at
64 KB with atomic rotation, and produces privacy-safe support snapshots containing
ZERO personal folder paths, usernames, or filenames.
"""

from __future__ import annotations

import ctypes
import json
import os
import platform
import re
import tempfile
import threading
from datetime import datetime, timezone
from pathlib import Path
from typing import Any, Dict, List, Optional

ROOT_DIR = Path(__file__).resolve().parent.parent


def _resolve_data_dir() -> Path:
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
DIAG_LOG_PATH = DATA_DIR / "diagnostics.jsonl"

MAX_DIAG_BYTES = 64 * 1024        # Hard 64 KB cap
KEEP_AFTER_ROTATE_BYTES = 32 * 1024

_diag_lock = threading.Lock()
_PATH_LIKE_RE = re.compile(r"([A-Za-z]:[\\/]|\\\\[^\\]+\\|/Users/|\\Users\\)", re.IGNORECASE)


def _utc_iso() -> str:
    return datetime.now(timezone.utc).strftime("%Y-%m-%dT%H:%M:%SZ")


def _sanitize_value(val: Any) -> Any:
    """Defense-in-depth sanitizer ensuring personal file paths never enter diagnostics."""
    if isinstance(val, str):
        if _PATH_LIKE_RE.search(val):
            return "<redacted_path>"
        return val[:200]
    if isinstance(val, (int, float, bool)) or val is None:
        return val
    if isinstance(val, dict):
        return _sanitize_detail(val)
    if isinstance(val, (list, tuple)):
        return [_sanitize_value(v) for v in val[:20]]
    return str(val)[:120]


def _sanitize_detail(detail: Optional[Dict[str, Any]]) -> Optional[Dict[str, Any]]:
    if not detail:
        return None
    out: Dict[str, Any] = {}
    for k, v in detail.items():
        ks = str(k)
        if ks.lower() in ("path", "folder", "folders", "file", "filename", "filepath", "user", "username"):
            continue
        out[ks] = _sanitize_value(v)
    return out or None


def append_event(
    log_path: Path,
    component: str,
    event: str,
    level: str = "info",
    ms: Optional[float] = None,
    detail: Optional[Dict[str, Any]] = None,
    max_bytes: int = MAX_DIAG_BYTES,
) -> None:
    """
    Append one structured JSONL record to `log_path`, atomically rotating to keep the
    newest half whenever the file crosses `max_bytes`. Never raises to caller.
    """
    rec: Dict[str, Any] = {
        "ts": _utc_iso(),
        "level": str(level),
        "component": str(component),
        "event": str(event),
    }
    if ms is not None:
        rec["ms"] = round(float(ms), 2)
    clean_detail = _sanitize_detail(detail)
    if clean_detail:
        rec["detail"] = clean_detail
    line = json.dumps(rec, separators=(",", ":")) + "\n"
    line_bytes = line.encode("utf-8")

    with _diag_lock:
        try:
            log_path.parent.mkdir(parents=True, exist_ok=True)
            cur_size = log_path.stat().st_size if log_path.exists() else 0
            if cur_size + len(line_bytes) > max_bytes and log_path.exists():
                raw = log_path.read_bytes()
                keep_cap = max(128, min(KEEP_AFTER_ROTATE_BYTES, max_bytes // 2))
                keep = raw[-min(len(raw), keep_cap):]
                nl = keep.find(b"\n")
                if nl != -1:
                    keep = keep[nl + 1:]
                fd, tmp = tempfile.mkstemp(prefix=".diag_", suffix=".tmp", dir=str(log_path.parent))
                try:
                    with os.fdopen(fd, "wb") as f:
                        f.write(keep)
                        f.write(line_bytes)
                    os.replace(tmp, log_path)
                except Exception:
                    try:
                        os.unlink(tmp)
                    except OSError:
                        pass
            else:
                with open(log_path, "ab") as f:
                    f.write(line_bytes)
        except Exception:
            pass


def log_event(
    component: str,
    event: str,
    level: str = "info",
    ms: Optional[float] = None,
    detail: Optional[Dict[str, Any]] = None,
    log_path: Optional[Path] = None,
) -> None:
    """Convenience wrapper writing to DATA_DIR/diagnostics.jsonl (never raises)."""
    append_event(
        log_path=log_path or DIAG_LOG_PATH,
        component=component,
        event=event,
        level=level,
        ms=ms,
        detail=detail,
    )


def read_recent_events(log_path: Optional[Path] = None, limit: int = 25) -> List[Dict[str, Any]]:
    target = log_path or DIAG_LOG_PATH
    if not target.exists():
        return []
    try:
        lines = target.read_text(encoding="utf-8", errors="ignore").splitlines()
    except OSError:
        return []
    out: List[Dict[str, Any]] = []
    for ln in lines[-max(1, limit):]:
        ln = ln.strip()
        if not ln:
            continue
        try:
            obj = json.loads(ln)
            if isinstance(obj, dict):
                out.append(obj)
        except json.JSONDecodeError:
            continue
    return out


def build_privacy_safe_diagnostics(
    version: str,
    edition: str,
    tracked_folder_count: int,
    watcher_running: bool,
    cache_report: Dict[str, Any],
    log_path: Optional[Path] = None,
    recent_limit: int = 25,
) -> str:
    """
    Build a concise, clipboard-ready JSON diagnostics bundle containing ZERO personal
    folder paths or usernames (safe for users to paste into GitHub issues or Store support).
    """
    payload = {
        "app": "Folder Color",
        "version": str(version),
        "edition": str(edition),
        "os": f"Windows {platform.release()} ({platform.version()})",
        "arch": platform.machine(),
        "tracked_folders": int(tracked_folder_count),
        "watcher_running": bool(watcher_running),
        "cache": _sanitize_detail(cache_report) or {},
        "recent_events": read_recent_events(log_path or DIAG_LOG_PATH, limit=recent_limit),
    }
    return json.dumps(payload, indent=2)
