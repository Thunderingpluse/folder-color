"""
Sound Cache Keys, Bounded Thread-Safe LRU & Budgeted Disk Cache Pruner — v2.4.0.

Blood Architecture (03_caching_and_budget_pruning):
  - Versioned, domain-prefixed, length-framed, variant-tagged SHA-256 icon digests
    (RENDER_SCHEMA_VERSION = 2) so render upgrades auto-invalidate stale caches
    and separator characters can never collide.
  - Thread-safe O(1) BoundedLruCache singletons:
      * LAYER_LRU   (max 16): decoded 512x512 (back_rgba, front_rgba) folder layers
      * PREVIEW_LRU (max 32): extracted file thumbnails keyed by (norm_path, mtime_ns, size)
  - Unified budgeted disk cache pruner (`prune_generated_caches`):
      * Tracks cache/*.ico, icons/custom/*.ico, icons/glass/*.ico, assets/custom_*.png,
        and assets/*_frost*.png.
      * Strictly protects every active folder's last_ico & open layers, recent_colors,
        and NEVER touches shipped 15-preset icons or assets.
"""

from __future__ import annotations

import hashlib
import os
import threading
from collections import OrderedDict
from dataclasses import dataclass
from pathlib import Path
from typing import Callable, Dict, Generic, List, Optional, Set, Tuple, TypeVar

K = TypeVar("K")
V = TypeVar("V")

# Bump whenever Fluent geometry, Liquid Glass shading, shadow, or thumbnail framing changes!
RENDER_SCHEMA_VERSION = 2

DEFAULT_CACHE_MAX_BYTES = 50 * 1024 * 1024  # 50 MB
DEFAULT_MAX_UNPROTECTED_ICOS = 128

_GLASS_LEVELS = (0, 12, 25, 38, 50, 62, 75, 88, 100)


def _frame_str(s: str) -> bytes:
    b = s.encode("utf-8")
    return f"{len(b)}:".encode("ascii") + b + b";"


def compute_sound_icon_digest(
    color_slug: str,
    glass: bool,
    glass_blur: int,
    dynamic: bool,
    target_name: Optional[str] = None,
    target_mtime_ns: Optional[int] = None,
    target_size: Optional[int] = None,
    schema_version: int = RENDER_SCHEMA_VERSION,
) -> str:
    """
    Sound, collision-resistant icon cache key:
      - Explicit domain + schema version (`fc.ico.v<N>;`)
      - Variant-tagged fields (`G:1:<blur>` vs `G:0`, `D:1` vs `D:0`, `F:some:...` vs `F:none`)
      - Length-framed UTF-8 strings (zero separator collisions)
      - SHA-256 truncated to 16 hex chars (64-bit collision resistance, short Windows filenames)
    """
    h = hashlib.sha256()
    h.update(f"fc.ico.v{schema_version};".encode("ascii"))
    h.update(b"C:")
    h.update(_frame_str(color_slug.lower()))
    h.update(f"G:1:{int(glass_blur)};".encode("ascii") if glass else b"G:0;")
    h.update(b"D:1;" if dynamic else b"D:0;")
    if target_name is None:
        h.update(b"F:none;")
    else:
        h.update(b"F:some:")
        h.update(_frame_str(target_name))
        h.update(f"M:{target_mtime_ns if target_mtime_ns is not None else -1};".encode("ascii"))
        h.update(f"S:{target_size if target_size is not None else -1};".encode("ascii"))
    return h.hexdigest()[:16]


class BoundedLruCache(Generic[K, V]):
    """
    Thread-safe O(1) count- and optional weight-bounded LRU cache.
    Rejects oversized items (weight > max_weight) without evicting live entries.
    """

    def __init__(self, max_entries: int = 16, max_weight: Optional[int] = None) -> None:
        if max_entries <= 0:
            raise ValueError("max_entries must be > 0")
        self.max_entries = max_entries
        self.max_weight = max_weight
        self._lock = threading.RLock()
        self._store: "OrderedDict[K, Tuple[V, int]]" = OrderedDict()
        self._total_weight = 0
        self.hits = 0
        self.misses = 0
        self.evictions = 0

    @property
    def total_weight(self) -> int:
        with self._lock:
            return self._total_weight

    def __len__(self) -> int:
        with self._lock:
            return len(self._store)

    def get(self, key: K) -> Optional[V]:
        with self._lock:
            item = self._store.get(key)
            if item is None:
                self.misses += 1
                return None
            self._store.move_to_end(key)
            self.hits += 1
            return item[0]

    def put(self, key: K, value: V, weight: int = 1) -> bool:
        if weight < 0:
            weight = 0
        with self._lock:
            if self.max_weight is not None and weight > self.max_weight:
                return False  # Reject oversized item without evicting live entries

            existing = self._store.pop(key, None)
            if existing is not None:
                self._total_weight -= existing[1]

            self._store[key] = (value, weight)
            self._total_weight += weight
            self._evict_if_needed_unlocked()
            return True

    def get_or_load(self, key: K, loader: Callable[[], V], weight: int = 1) -> V:
        val = self.get(key)
        if val is not None:
            return val
        val = loader()
        self.put(key, val, weight=weight)
        return val

    def clear(self) -> None:
        with self._lock:
            self._store.clear()
            self._total_weight = 0

    def stats(self) -> Dict[str, int]:
        with self._lock:
            return {
                "entries": len(self._store),
                "max_entries": self.max_entries,
                "total_weight": self._total_weight,
                "hits": self.hits,
                "misses": self.misses,
                "evictions": self.evictions,
            }

    def _evict_if_needed_unlocked(self) -> None:
        while self._store and (
            len(self._store) > self.max_entries
            or (self.max_weight is not None and self._total_weight > self.max_weight)
        ):
            _, (_, w) = self._store.popitem(last=False)
            self._total_weight -= w
            self.evictions += 1


# Module-level thread-safe singletons shared across compositor, generate_icons, worker_stdio & watcher
LAYER_LRU: BoundedLruCache[Tuple[int, str, bool, int], Tuple[object, object]] = BoundedLruCache(max_entries=16)
PREVIEW_LRU: BoundedLruCache[Tuple[str, int, int], object] = BoundedLruCache(max_entries=32)


def get_cache_stats() -> Dict[str, Dict[str, int]]:
    return {
        "layer_lru": LAYER_LRU.stats(),
        "preview_lru": PREVIEW_LRU.stats(),
    }


@dataclass
class PruneReport:
    scanned_files: int = 0
    protected_files: int = 0
    deleted_files: int = 0
    freed_bytes: int = 0
    remaining_unprotected_bytes: int = 0


def _norm(p: Path | str) -> str:
    return os.path.normcase(os.path.abspath(str(p)))


def _is_generated_asset(path: Path, data_dir: Path) -> bool:
    """Only touch generated cache/custom/glass artifacts — NEVER shipped preset assets."""
    try:
        rel = path.relative_to(data_dir)
    except ValueError:
        return False
    parts = [p.lower() for p in rel.parts]
    if not parts:
        return False
    name = path.name.lower()
    if parts[0] == "cache" and name.endswith(".ico"):
        return True
    if len(parts) >= 2 and parts[0] == "icons" and parts[1] in ("custom", "glass") and name.endswith(".ico"):
        return True
    if parts[0] == "assets" and (name.startswith("custom_") or "_frost" in name) and name.endswith(".png"):
        return True
    return False


def collect_protected_paths(cfg: Dict, data_dir: Path) -> Set[str]:
    """
    Build the ironclad protection set:
      1. Every tracked folder's `last_ico` in config.json
      2. Active tracked folders' custom/glass open layer PNGs & closed .ico
      3. Matching custom/glass icons & open layers for `recent_colors` & `pinned_colors`
    """
    protected: Set[str] = set()
    folders = cfg.get("folders", {})
    if isinstance(folders, dict):
        for entry in folders.values():
            if not isinstance(entry, dict):
                continue
            ico = entry.get("last_ico", "")
            if ico:
                protected.add(_norm(ico))
            slug = str(entry.get("color", "")).lower()
            glass = bool(entry.get("glass", False))
            try:
                blur = int(entry.get("glass_blur", 62))
            except (TypeError, ValueError):
                blur = 62
            if slug and (slug.startswith("custom_") or glass):
                suffix = f"_frost{blur}" if glass else ""
                protected.add(_norm(data_dir / "assets" / f"{slug}{suffix}_back.png"))
                protected.add(_norm(data_dir / "assets" / f"{slug}{suffix}_front.png"))
                if glass:
                    protected.add(_norm(data_dir / "icons" / "glass" / f"{slug}_frost{blur}.ico"))
                elif slug.startswith("custom_"):
                    protected.add(_norm(data_dir / "icons" / "custom" / f"{slug}.ico"))

    recent_glass = cfg.get("recent_glass", {})
    if not isinstance(recent_glass, dict):
        recent_glass = {}
    recent_colors = list(cfg.get("recent_colors", []) or [])
    pinned_colors = list(cfg.get("pinned_colors", []) or [])
    for hx in (recent_colors + pinned_colors):
        if isinstance(hx, str) and hx.startswith("#") and len(hx) == 7:
            slug = "custom_" + hx[1:].lower()
            protected.add(_norm(data_dir / "icons" / "custom" / f"{slug}.ico"))
            protected.add(_norm(data_dir / "assets" / f"{slug}_back.png"))
            protected.add(_norm(data_dir / "assets" / f"{slug}_front.png"))
            if recent_glass.get(hx.upper(), False):
                for lvl in _GLASS_LEVELS:
                    protected.add(_norm(data_dir / "icons" / "glass" / f"{slug}_frost{lvl}.ico"))
                    protected.add(_norm(data_dir / "assets" / f"{slug}_frost{lvl}_back.png"))
                    protected.add(_norm(data_dir / "assets" / f"{slug}_frost{lvl}_front.png"))
    return protected


def prune_generated_caches(
    data_dir: Path,
    cfg: Dict,
    max_bytes: int = DEFAULT_CACHE_MAX_BYTES,
    max_unprotected_icos: int = DEFAULT_MAX_UNPROTECTED_ICOS,
    dry_run: bool = False,
) -> PruneReport:
    """
    Unified budgeted disk cache pruner:
      - NEVER deletes any path in `collect_protected_paths(cfg, data_dir)` or any shipped preset.
      - Evicts oldest-mtime unprotected generated files until BOTH:
          total_unprotected_bytes <= max_bytes AND unprotected_ico_count <= max_unprotected_icos.
    """
    data_dir = Path(data_dir)
    report = PruneReport()
    protected = collect_protected_paths(cfg, data_dir)

    candidates: List[Tuple[int, int, Path]] = []  # (mtime_ns, size, path)
    scan_roots = [
        data_dir / "cache",
        data_dir / "icons" / "custom",
        data_dir / "icons" / "glass",
        data_dir / "assets",
    ]
    for root in scan_roots:
        if not root.is_dir():
            continue
        try:
            entries = list(root.iterdir())
        except OSError:
            continue
        for p in entries:
            if not p.is_file():
                continue
            if not _is_generated_asset(p, data_dir):
                continue
            report.scanned_files += 1
            if _norm(p) in protected:
                report.protected_files += 1
                continue
            try:
                st = p.stat()
                candidates.append((st.st_mtime_ns, st.st_size, p))
            except OSError:
                continue

    # Oldest first (disk LRU eviction)
    candidates.sort(key=lambda item: item[0])
    total_bytes = sum(sz for _, sz, _ in candidates)
    ico_count = sum(1 for _, _, p in candidates if p.suffix.lower() == ".ico")

    for _, sz, p in candidates:
        if total_bytes <= max_bytes and ico_count <= max_unprotected_icos:
            break
        if not dry_run:
            try:
                p.unlink()
            except OSError:
                continue
        report.deleted_files += 1
        report.freed_bytes += sz
        total_bytes -= sz
        if p.suffix.lower() == ".ico":
            ico_count -= 1

    report.remaining_unprotected_bytes = max(0, total_bytes)
    return report
