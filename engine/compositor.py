"""
Dynamic Colored Folder Thumbnail Compositor — v2.4.0.

Given one or many folders and a Fluent color:
  - Empty folder (or dynamic=False) -> applies the crisp closed colored .ico.
  - Non-empty folder (dynamic=True) -> extracts the real Windows thumbnail (or
    crisp file icon) of the representative file inside the folder (cached in
    PREVIEW_LRU), sandwiches it between zero-roundtrip in-memory back/front
    layers (LAYER_LRU), compiles a multi-resolution 256..16px .ico atomically
    with a schema-versioned SHA-256 content digest, updates desktop.ini, and
    notifies Windows File Explorer with coalesced SHCNE_UPDATEDIR repaints.
"""

from __future__ import annotations

import math
import os
from concurrent.futures import ThreadPoolExecutor
from dataclasses import dataclass
from pathlib import Path
from typing import TYPE_CHECKING, Dict, List, Optional, Sequence, Tuple

if TYPE_CHECKING:
    from PIL import Image

from cache_store import (
    LAYER_LRU,
    PREVIEW_LRU,
    RENDER_SCHEMA_VERSION,
    compute_sound_icon_digest,
)
from generate_icons import (
    DEFAULT_GLASS_BLUR,
    DEFAULT_GLASS_TRANSPARENCY,
    ensure_color_assets_with_layers,
    get_asset_paths,
    save_multires_ico,
    snap_glass_level,
)
from palette import FolderColor, get_color
from state import (
    CACHE_DIR,
    DEFAULT_MAX_RECENT,
    add_recent_color,
    cleanup_folder_cache,
    config_transaction,
    folder_id,
    get_folder_entry,
    get_recent_color_glass,
    load_config,
    normalize_folder_key,
    remove_folder_entry,
    remove_folders_batch,
    upsert_folder_entry,
)
from win_shell import (
    _read_desktop_ini,
    apply_folder_icon,
    get_shell_thumbnail,
    is_cloud_placeholder,
    is_hidden_or_system,
    notify_parent_dirs,
    reset_folder_icon,
    shlwapi,
)


def has_custom_icon_ini(folder_path: str | Path) -> bool:
    """Return True iff folder_path still has a desktop.ini specifying an IconResource/IconFile."""
    ini_path = Path(folder_path) / "desktop.ini"
    if not ini_path.is_file():
        return False
    try:
        txt, _ = _read_desktop_ini(ini_path)
        low = txt.lower()
        return ("iconresource=" in low) or ("iconfile=" in low)
    except OSError:
        return False


IGNORED_NAMES = {
    "desktop.ini",
    "thumbs.db",
    ".ds_store",
    "ehthumbs.db",
    "ehthumbs_vista.db",
}
IGNORED_EXTS = {".tmp", ".temp", ".crdownload", ".part", ".partial", ".lnk_tmp"}
DIRECT_IMAGE_EXTS = {".png", ".jpg", ".jpeg", ".webp", ".bmp", ".gif", ".tif", ".tiff"}


def _is_valid_preview_file(p: Path) -> bool:
    name_low = p.name.lower()
    if name_low in IGNORED_NAMES:
        return False
    if name_low.startswith("~$") or name_low.startswith("."):
        return False
    if p.suffix.lower() in IGNORED_EXTS:
        return False
    if is_hidden_or_system(p):
        return False
    return True


def find_representative_file(folder_path: str | Path) -> Optional[Path]:
    """
    Pick the best direct file inside folder_path to showcase as the folder's
    live preview (matching native Windows behavior):
      - Only inspects direct files inside this folder (never pulls random files
        out of nested subfolders).
      - If the folder is empty or contains only subfolders, returns None so it
        renders as a clean closed colored/glass folder.
    """
    folder = Path(folder_path)
    if not folder.is_dir():
        return None

    top_files = []
    try:
        for entry in folder.iterdir():
            if not _is_valid_preview_file(entry):
                continue
            if entry.is_file():
                try:
                    st = entry.stat()
                    top_files.append((st.st_mtime_ns, st.st_size, entry))
                except OSError:
                    pass
    except OSError:
        return None

    if top_files:
        top_files.sort(key=lambda item: item[0], reverse=True)
        return top_files[0][2]

    return None


def _compute_content_hash(
    color_slug: str,
    target_file: Optional[Path],
    glass: bool = False,
    glass_transparency: int = DEFAULT_GLASS_TRANSPARENCY,
    glass_blur: int = DEFAULT_GLASS_BLUR,
    dynamic: bool = True,
) -> str:
    """Compute a schema-versioned, length-framed SHA-256 content digest via cache_store."""
    _ = glass_transparency
    b_pct = snap_glass_level(glass_blur)
    if not dynamic or target_file is None:
        return compute_sound_icon_digest(
            color_slug=color_slug,
            glass=glass,
            glass_blur=b_pct,
            dynamic=dynamic,
            target_name=None,
        )
    try:
        st = target_file.stat()
        mtime_ns: Optional[int] = st.st_mtime_ns
        size: Optional[int] = st.st_size
    except OSError:
        mtime_ns = None
        size = None
    return compute_sound_icon_digest(
        color_slug=color_slug,
        glass=glass,
        glass_blur=b_pct,
        dynamic=True,
        target_name=target_file.name,
        target_mtime_ns=mtime_ns,
        target_size=size,
    )


def _extract_best_preview(target_file: Path) -> Optional["Image.Image"]:
    """
    Extract preview thumbnail with thread-safe PREVIEW_LRU caching keyed by
    (norm_abs_path, st_mtime_ns, st_size). Must be called from the main STA
    thread because non-image files invoke COM IShellItemImageFactory.

    OneDrive / Files-On-Demand cloud safety: if `is_cloud_placeholder(target_file)`
    is True, NEVER calls `PIL.Image.open()` and routes strictly to
    `get_shell_thumbnail(..., cloud_safe=True)` so cloud files are never hydrated.
    """
    cache_key: Optional[Tuple[str, int, int]] = None
    try:
        st = target_file.stat()
        cache_key = (os.path.normcase(os.path.abspath(str(target_file))), st.st_mtime_ns, st.st_size)
        cached = PREVIEW_LRU.get(cache_key)
        if cached is not None:
            return cached  # type: ignore[return-value]
    except OSError:
        pass

    cloud_placeholder = is_cloud_placeholder(target_file)
    img: Optional["Image.Image"] = None

    if cloud_placeholder:
        img = get_shell_thumbnail(target_file, size=256, cloud_safe=True)
        try:
            from diag_log import log_event
            log_event(
                "compositor",
                "cloud_placeholder_safe_preview",
                detail={"ext": target_file.suffix.lower()},
            )
        except Exception:
            pass
    else:
        if target_file.suffix.lower() in DIRECT_IMAGE_EXTS:
            try:
                from PIL import Image, ImageOps
                with Image.open(target_file) as im:
                    im = ImageOps.exif_transpose(im).convert("RGBA")
                    im.thumbnail((380, 380), Image.Resampling.LANCZOS)
                    img = im
            except Exception:
                img = None

        if img is None:
            img = get_shell_thumbnail(target_file, size=256, cloud_safe=False)

    if img is not None and cache_key is not None:
        PREVIEW_LRU.put(cache_key, img)
    return img


def _round_corners(img: "Image.Image", radius: int) -> "Image.Image":
    import numpy as np
    from PIL import Image, ImageDraw

    w, h = img.size
    r = min(radius, w // 4, h // 4)
    if r <= 0:
        return img
    mask = Image.new("L", (w, h), 0)
    draw = ImageDraw.Draw(mask)
    draw.rounded_rectangle([0, 0, w - 1, h - 1], radius=r, fill=255)
    out = img.copy()
    alpha = out.getchannel("A")
    # Multiply existing alpha by rounded-corner mask
    a_arr = (np.asarray(alpha, dtype=np.float32) * (np.asarray(mask, dtype=np.float32) / 255.0)).astype(np.uint8)
    out.putalpha(Image.fromarray(a_arr, mode="L"))
    return out


def composite_open_folder_image(
    color: FolderColor,
    preview_img: "Image.Image",
    glass: bool = False,
    glass_transparency: int = DEFAULT_GLASS_TRANSPARENCY,
    glass_blur: int = DEFAULT_GLASS_BLUR,
    back_img: Optional["Image.Image"] = None,
    front_img: Optional["Image.Image"] = None,
) -> "Image.Image":
    """
    Sandwich preview_img cleanly between the 512x512 colored back plate and open
    front pocket flap. Accepts preloaded in-memory `back_img` / `front_img` (or
    reads from LAYER_LRU) to eliminate redundant PNG disk decode roundtrips.
    Thread-safe: never mutates `back_img`, `front_img`, or `preview_img` in place.
    """
    import numpy as np
    from PIL import Image, ImageDraw, ImageFilter

    _ = glass_transparency
    b_pct = snap_glass_level(glass_blur)

    if back_img is not None and front_img is not None:
        back = back_img
        front = front_img
    else:
        layer_key = (RENDER_SCHEMA_VERSION, color.slug.lower(), bool(glass), b_pct)
        cached = LAYER_LRU.get(layer_key)
        if cached is not None:
            back, front = cached  # type: ignore[assignment]
        else:
            _, back_path, front_path = get_asset_paths(
                color, glass=glass, glass_transparency=100 - b_pct, glass_blur=b_pct
            )
            with Image.open(back_path) as b_im:
                back = b_im.convert("RGBA")
            with Image.open(front_path) as f_im:
                front = f_im.convert("RGBA")
            LAYER_LRU.put(layer_key, (back, front))

    src_preview = preview_img if preview_img.mode == "RGBA" else preview_img.convert("RGBA")
    w, h = src_preview.size
    if w <= 0 or h <= 0:
        result = back.copy()
        result.alpha_composite(front)
        return result
    arr = np.asarray(src_preview)
    alpha_ch = arr[:, :, 3]
    opaque_ratio = float(np.mean(alpha_ch > 235))
    corners_opaque = (
        int(alpha_ch[0, 0]) > 235
        and int(alpha_ch[0, w - 1]) > 235
        and int(alpha_ch[h - 1, 0]) > 235
        and int(alpha_ch[h - 1, w - 1]) > 235
    )
    aspect = w / max(1, h)

    # Fit cleanly inside the open folder cavity (cavity spans x: 40..472, y: 140..420)
    if opaque_ratio > 0.985 and corners_opaque:
        max_w = 344 if aspect >= 1.1 else 264
        max_h = 256
        thumb = src_preview.copy()
        thumb.thumbnail((max_w, max_h), Image.Resampling.LANCZOS)
        thumb = _round_corners(thumb, radius=14)
        border = Image.new("RGBA", thumb.size, (0, 0, 0, 0))
        bd = ImageDraw.Draw(border)
        r = min(14, thumb.width // 4, thumb.height // 4)
        bd.rounded_rectangle(
            [0, 0, thumb.width - 1, thumb.height - 1],
            radius=r,
            outline=(0, 0, 0, 34),
            width=2,
        )
        thumb.alpha_composite(border)
    else:
        max_w = 248
        max_h = 236
        thumb = src_preview.copy()
        thumb.thumbnail((max_w, max_h), Image.Resampling.LANCZOS)

    tw, th = thumb.size
    px = (512 - tw) // 2
    py = 152 if th >= 200 else 154 + (200 - th) // 3

    # Build a gentle soft drop shadow behind the preview onto the inner folder cavity
    thumb_alpha = thumb.getchannel("A")
    shadow_mask = Image.new("L", (512, 512), 0)
    shadow_mask.paste(thumb_alpha, (px, py + 7))
    shadow_mask = shadow_mask.filter(ImageFilter.GaussianBlur(radius=9))
    sh_arr = np.zeros((512, 512, 4), dtype=np.uint8)
    sh_arr[:, :, 3] = np.clip(np.asarray(shadow_mask, dtype=np.float32) * 0.24, 0, 255).astype(np.uint8)
    shadow_layer = Image.fromarray(sh_arr, mode="RGBA")

    # Clip thumbnail + shadow to the folder silhouette so nothing ever leaks outside
    back_a_raw = np.asarray(back.getchannel("A"), dtype=np.float32) / 255.0
    silhouette_mask = np.clip(back_a_raw * (18.0 if glass else 1.0), 0.0, 1.0)

    content_layer = Image.new("RGBA", (512, 512), (0, 0, 0, 0))
    content_layer.alpha_composite(shadow_layer)
    content_layer.alpha_composite(thumb, (px, py))

    c_arr = np.asarray(content_layer, dtype=np.float32).copy()
    c_arr[:, :, 3] *= silhouette_mask
    content_clipped = Image.fromarray(np.clip(c_arr, 0, 255).astype(np.uint8), mode="RGBA")

    if glass and b_pct > 0:
        # Crop-before-blur ROI optimization: only blur the lower flap region (+ kernel halo)
        blur_rad = max(0.8, 22.0 * (b_pct / 100.0))
        front_a = np.asarray(front.getchannel("A"), dtype=np.float32) / 255.0
        ys, xs = np.where(front_a > 0.03)
        if len(ys) > 0 and len(xs) > 0:
            pad = int(math.ceil(blur_rad * 2.5)) + 2
            y0_f, y1_f = int(ys.min()), int(ys.max()) + 1
            x0_f, x1_f = int(xs.min()), int(xs.max()) + 1
            ry0 = max(0, y0_f - pad)
            ry1 = min(512, y1_f + pad)
            rx0 = max(0, x0_f - pad)
            rx1 = min(512, x1_f + pad)

            roi_blurred = content_clipped.crop((rx0, ry0, rx1, ry1)).filter(
                ImageFilter.GaussianBlur(radius=blur_rad)
            )
            f_roi = np.asarray(roi_blurred, dtype=np.float32).copy()
            f_roi[:, :, 3] *= silhouette_mask[ry0:ry1, rx0:rx1]

            sy0, sy1 = y0_f - ry0, y1_f - ry0
            sx0, sx1 = x0_f - rx0, x1_f - rx0
            behind = np.clip((front_a[y0_f:y1_f, x0_f:x1_f] - 0.03) * 8.0, 0.0, 1.0)[..., None]
            c_arr[y0_f:y1_f, x0_f:x1_f] = (
                c_arr[y0_f:y1_f, x0_f:x1_f] * (1.0 - behind)
                + f_roi[sy0:sy1, sx0:sx1] * behind
            )
            content_final = Image.fromarray(np.clip(c_arr, 0, 255).astype(np.uint8), mode="RGBA")
        else:
            content_final = content_clipped
    else:
        content_final = content_clipped

    # Final stack: Back Plate -> Thumbnail -> Open Front Pocket Flap
    result = back.copy()
    result.alpha_composite(content_final)
    result.alpha_composite(front)
    return result


def _matches_preapplied(preapplied_ico: Optional[str], target_ico: Path) -> bool:
    if not preapplied_ico:
        return False
    return os.path.normcase(os.path.abspath(preapplied_ico)) == os.path.normcase(os.path.abspath(str(target_ico)))


def _resolve_folder_style(
    existing: Optional[Dict],
    recent_glass_map: Dict,
    color_key: Optional[str],
    dynamic: Optional[bool],
    glass: Optional[bool],
    glass_blur: Optional[int],
) -> Optional[Tuple[FolderColor, bool, bool, int, int]]:
    is_refresh_only = color_key is None
    if is_refresh_only:
        if existing is None:
            return None
        color_key = existing["color"]
    eff_dynamic = existing.get("dynamic", True) if (dynamic is None and existing) else (True if dynamic is None else bool(dynamic))
    color = get_color(color_key)

    if glass is None:
        if is_refresh_only:
            eff_glass = existing.get("glass", False) if existing else False
        elif color.slug.startswith("custom_"):
            h = color.accent_hex.strip().upper()
            if not h.startswith("#"):
                h = "#" + h
            eff_glass = bool(recent_glass_map[h]) if (isinstance(recent_glass_map, dict) and h in recent_glass_map) else False
        else:
            # Choosing any of the 15 preset colors always applies normal Solid Fluent style
            eff_glass = False
    else:
        eff_glass = bool(glass)

    if glass_blur is None:
        raw_blur = int(existing.get("glass_blur", DEFAULT_GLASS_BLUR)) if existing else DEFAULT_GLASS_BLUR
    else:
        raw_blur = int(glass_blur)
    eff_blur = snap_glass_level(raw_blur)
    eff_trans = 100 - eff_blur
    return color, eff_dynamic, eff_glass, eff_blur, eff_trans


def refresh_folder(
    folder_path: str | Path,
    color_key: Optional[str] = None,
    dynamic: Optional[bool] = None,
    glass: Optional[bool] = None,
    glass_transparency: Optional[int] = None,
    glass_blur: Optional[int] = None,
    force: bool = False,
    preapplied_ico: Optional[str] = None,
    require_existing_ini: bool = False,
    notify_parent: bool = True,
) -> Tuple[bool, str]:
    """
    Apply or refresh a single colored folder icon (solid or glass, static or dynamic).

    When require_existing_ini=True (used by the background watcher), if the
    folder's desktop.ini was moved or deleted externally, we NEVER recreate it
    (preventing ghost empty folders during moves) and instead untrack the path.

    Returns (updated: bool, message: str).
    """
    _ = glass_transparency
    abs_folder = os.path.abspath(str(folder_path))
    if not os.path.isdir(abs_folder):
        if require_existing_ini:
            remove_folder_entry(abs_folder)
        return False, f"Folder does not exist: {abs_folder}"

    if require_existing_ini and not has_custom_icon_ini(abs_folder):
        if not (Path(abs_folder) / "desktop.ini").exists():
            shlwapi.PathUnmakeSystemFolderW(abs_folder)
        remove_folder_entry(abs_folder)
        return False, "Folder icon moved or removed externally; untracked."

    cfg = load_config()
    existing = cfg.get("folders", {}).get(normalize_folder_key(abs_folder))
    resolved = _resolve_folder_style(
        existing, cfg.get("recent_glass", {}), color_key, dynamic, glass, glass_blur
    )
    if resolved is None:
        return False, "Folder is not registered with a color."

    color, eff_dynamic, eff_glass, eff_blur, eff_trans = resolved
    target_file = find_representative_file(abs_folder) if eff_dynamic else None
    need_open = bool(eff_dynamic and target_file is not None)

    closed_ico, back_img, front_img = ensure_color_assets_with_layers(
        color,
        glass=eff_glass,
        glass_transparency=eff_trans,
        glass_blur=eff_blur,
        need_open_layers=need_open,
        need_closed_ico=not need_open,
    )

    style_label = "Glass " if eff_glass else ""
    content_hash = _compute_content_hash(
        color.slug,
        target_file,
        glass=eff_glass,
        glass_transparency=eff_trans,
        glass_blur=eff_blur,
        dynamic=eff_dynamic,
    )

    if not eff_dynamic:
        if (
            not force
            and existing
            and existing.get("last_hash") == content_hash
            and existing.get("last_ico") == str(closed_ico)
        ):
            return False, "Already up to date (static)."
        cleanup_folder_cache(abs_folder)
        if not _matches_preapplied(preapplied_ico, closed_ico):
            apply_folder_icon(abs_folder, closed_ico, 0, notify_parent=notify_parent)
        with config_transaction():
            if color.slug.startswith("custom_"):
                add_recent_color(color.accent_hex, max_count=DEFAULT_MAX_RECENT, glass=eff_glass, frost=eff_blur)
            upsert_folder_entry(
                abs_folder, color.slug, dynamic=False, last_hash=content_hash, last_ico=str(closed_ico),
                glass=eff_glass, glass_transparency=eff_trans, glass_blur=eff_blur,
            )
        return True, f"Applied static {style_label}{color.name} icon."

    if target_file is None:
        if (
            not force
            and existing
            and existing.get("last_hash") == content_hash
            and existing.get("last_ico") == str(closed_ico)
        ):
            return False, "Already up to date (empty -> closed)."
        cleanup_folder_cache(abs_folder)
        if not _matches_preapplied(preapplied_ico, closed_ico):
            apply_folder_icon(abs_folder, closed_ico, 0, notify_parent=notify_parent)
        with config_transaction():
            if color.slug.startswith("custom_"):
                add_recent_color(color.accent_hex, max_count=DEFAULT_MAX_RECENT, glass=eff_glass, frost=eff_blur)
            upsert_folder_entry(
                abs_folder, color.slug, dynamic=True, last_hash=content_hash, last_ico=str(closed_ico),
                glass=eff_glass, glass_transparency=eff_trans, glass_blur=eff_blur,
            )
        return True, f"Folder empty -> applied closed {style_label}{color.name} icon."

    CACHE_DIR.mkdir(parents=True, exist_ok=True)
    fid = folder_id(abs_folder)
    ico_name = f"{fid}_{content_hash}.ico"
    ico_path = CACHE_DIR / ico_name

    if (
        not force
        and existing
        and existing.get("last_hash") == content_hash
        and ico_path.exists()
        and existing.get("last_ico") == str(ico_path)
    ):
        return False, f"Already up to date ({target_file.name})."

    preview_img = _extract_best_preview(target_file)
    if preview_img is None:
        closed_ico, _, _ = ensure_color_assets_with_layers(
            color,
            glass=eff_glass,
            glass_transparency=eff_trans,
            glass_blur=eff_blur,
            need_open_layers=False,
            need_closed_ico=True,
        )
        cleanup_folder_cache(abs_folder)
        apply_folder_icon(abs_folder, closed_ico, 0, notify_parent=notify_parent)
        with config_transaction():
            if color.slug.startswith("custom_"):
                add_recent_color(color.accent_hex, max_count=DEFAULT_MAX_RECENT, glass=eff_glass, frost=eff_blur)
            upsert_folder_entry(
                abs_folder, color.slug, dynamic=True, last_hash=content_hash, last_ico=str(closed_ico),
                glass=eff_glass, glass_transparency=eff_trans, glass_blur=eff_blur,
            )
        return True, f"Could not extract preview for {target_file.name}; applied closed {style_label}{color.name} icon."

    comp_512 = composite_open_folder_image(
        color,
        preview_img,
        glass=eff_glass,
        glass_transparency=eff_trans,
        glass_blur=eff_blur,
        back_img=back_img,
        front_img=front_img,
    )
    save_multires_ico(comp_512, ico_path)
    apply_folder_icon(abs_folder, ico_path, 0, notify_parent=notify_parent)
    cleanup_folder_cache(abs_folder, keep_filename=ico_name)
    with config_transaction():
        if color.slug.startswith("custom_"):
            add_recent_color(color.accent_hex, max_count=DEFAULT_MAX_RECENT, glass=eff_glass, frost=eff_blur)
        upsert_folder_entry(
            abs_folder, color.slug, dynamic=True, last_hash=content_hash, last_ico=str(ico_path),
            glass=eff_glass, glass_transparency=eff_trans, glass_blur=eff_blur,
        )
    return True, f"Dynamic {style_label}{color.name} thumbnail updated from '{target_file.name}'."


@dataclass
class _BatchPlan:
    index: int
    abs_folder: str
    color: FolderColor
    dynamic: bool
    glass: bool
    glass_blur: int
    glass_transparency: int
    content_hash: str
    ico_path: Path
    ico_keep_name: Optional[str]
    needs_render: bool
    target_file: Optional[Path] = None
    preview_img: Optional["Image.Image"] = None
    back_img: Optional["Image.Image"] = None
    front_img: Optional["Image.Image"] = None
    message: str = ""
    skip_shell_if_preapplied: bool = False
    error: Optional[str] = None


def refresh_folders_batch(
    folders: Sequence[str | Path],
    color_key: Optional[str] = None,
    dynamic: Optional[bool] = None,
    glass: Optional[bool] = None,
    glass_transparency: Optional[int] = None,
    glass_blur: Optional[int] = None,
    force: bool = False,
    preapplied_ico: Optional[str] = None,
    max_workers: int = 4,
    record_recent: bool = True,
) -> List[Tuple[str, bool, str]]:
    """
    4-Stage Structured Batch Pipeline (Blood std.tasks + coalesced repaints):
      Stage 1 (Main STA Thread): Single config load, layer asset prep (LAYER_LRU),
                                 and COM IShellItemImageFactory thumbnail extraction.
      Stage 2 (Bounded Pool):    Parallel 512px compositing + atomic .ico write
                                 (ThreadPoolExecutor max_workers=4; bypassed for <=1 job).
      Stage 3 (Coalesced Shell): apply_folder_icon(..., notify_parent=False) per folder,
                                 followed by ONE SHCNE_UPDATEDIR per unique parent dir.
      Stage 4 (Single Tx):       ONE config_transaction() committing all N entries + recent color.

    Returns a list of (abs_folder, updated, message) aligned to input `folders`.
    """
    _ = glass_transparency
    folder_list = [os.path.abspath(str(f)) for f in folders]
    if not folder_list:
        return []

    # Stage 1: Main STA thread — single config read, deduplicated assets, STA thumbnail extraction
    cfg = load_config()
    folders_map = cfg.get("folders", {})
    recent_glass_map = cfg.get("recent_glass", {})

    results: List[Optional[Tuple[str, bool, str]]] = [None] * len(folder_list)
    plans: List[_BatchPlan] = []
    # Cache per-batch asset calls so N folders sharing a color never repeat ensure_color_assets_with_layers
    batch_assets: Dict[Tuple[str, bool, int, bool, bool], Tuple[Path, Optional["Image.Image"], Optional["Image.Image"]]] = {}
    custom_recents: Dict[str, Tuple[bool, int]] = {}

    def _get_assets(
        col: FolderColor, g: bool, t_pct: int, b_pct: int, need_open: bool, need_closed: bool
    ) -> Tuple[Path, Optional["Image.Image"], Optional["Image.Image"]]:
        ak = (col.slug, g, b_pct, need_open, need_closed)
        hit = batch_assets.get(ak)
        if hit is not None:
            return hit
        res = ensure_color_assets_with_layers(
            col,
            glass=g,
            glass_transparency=t_pct,
            glass_blur=b_pct,
            need_open_layers=need_open,
            need_closed_ico=need_closed,
        )
        batch_assets[ak] = res
        return res

    for idx, abs_folder in enumerate(folder_list):
        if not os.path.isdir(abs_folder):
            results[idx] = (abs_folder, False, f"Folder does not exist: {abs_folder}")
            continue

        existing = folders_map.get(normalize_folder_key(abs_folder))
        resolved = _resolve_folder_style(
            existing, recent_glass_map, color_key, dynamic, glass, glass_blur
        )
        if resolved is None:
            results[idx] = (abs_folder, False, "Folder is not registered with a color.")
            continue

        color, eff_dynamic, eff_glass, eff_blur, eff_trans = resolved
        style_label = "Glass " if eff_glass else ""
        if record_recent and color.slug.startswith("custom_"):
            custom_recents[color.accent_hex.strip().upper()] = (eff_glass, eff_blur)

        target_file = find_representative_file(abs_folder) if eff_dynamic else None
        need_open = bool(eff_dynamic and target_file is not None)
        content_hash = _compute_content_hash(
            color.slug,
            target_file,
            glass=eff_glass,
            glass_transparency=eff_trans,
            glass_blur=eff_blur,
            dynamic=eff_dynamic,
        )

        if not eff_dynamic:
            closed_ico, _, _ = _get_assets(color, eff_glass, eff_trans, eff_blur, False, True)
            if (
                not force
                and existing
                and existing.get("last_hash") == content_hash
                and existing.get("last_ico") == str(closed_ico)
            ):
                results[idx] = (abs_folder, False, "Already up to date (static).")
                continue
            plans.append(_BatchPlan(
                index=idx,
                abs_folder=abs_folder,
                color=color,
                dynamic=False,
                glass=eff_glass,
                glass_blur=eff_blur,
                glass_transparency=eff_trans,
                content_hash=content_hash,
                ico_path=closed_ico,
                ico_keep_name=None,
                needs_render=False,
                message=f"Applied static {style_label}{color.name} icon.",
                skip_shell_if_preapplied=True,
            ))
            continue

        if target_file is None:
            closed_ico, _, _ = _get_assets(color, eff_glass, eff_trans, eff_blur, False, True)
            if (
                not force
                and existing
                and existing.get("last_hash") == content_hash
                and existing.get("last_ico") == str(closed_ico)
            ):
                results[idx] = (abs_folder, False, "Already up to date (empty -> closed).")
                continue
            plans.append(_BatchPlan(
                index=idx,
                abs_folder=abs_folder,
                color=color,
                dynamic=True,
                glass=eff_glass,
                glass_blur=eff_blur,
                glass_transparency=eff_trans,
                content_hash=content_hash,
                ico_path=closed_ico,
                ico_keep_name=None,
                needs_render=False,
                message=f"Folder empty -> applied closed {style_label}{color.name} icon.",
                skip_shell_if_preapplied=True,
            ))
            continue

        CACHE_DIR.mkdir(parents=True, exist_ok=True)
        fid = folder_id(abs_folder)
        ico_name = f"{fid}_{content_hash}.ico"
        ico_path = CACHE_DIR / ico_name

        if (
            not force
            and existing
            and existing.get("last_hash") == content_hash
            and ico_path.exists()
            and existing.get("last_ico") == str(ico_path)
        ):
            results[idx] = (abs_folder, False, f"Already up to date ({target_file.name}).")
            continue

        preview_img = _extract_best_preview(target_file)
        if preview_img is None:
            closed_ico, _, _ = _get_assets(color, eff_glass, eff_trans, eff_blur, False, True)
            plans.append(_BatchPlan(
                index=idx,
                abs_folder=abs_folder,
                color=color,
                dynamic=True,
                glass=eff_glass,
                glass_blur=eff_blur,
                glass_transparency=eff_trans,
                content_hash=content_hash,
                ico_path=closed_ico,
                ico_keep_name=None,
                needs_render=False,
                message=f"Could not extract preview for {target_file.name}; applied closed {style_label}{color.name} icon.",
            ))
            continue

        _, back_img, front_img = _get_assets(color, eff_glass, eff_trans, eff_blur, True, False)
        plans.append(_BatchPlan(
            index=idx,
            abs_folder=abs_folder,
            color=color,
            dynamic=True,
            glass=eff_glass,
            glass_blur=eff_blur,
            glass_transparency=eff_trans,
            content_hash=content_hash,
            ico_path=ico_path,
            ico_keep_name=ico_name,
            needs_render=True,
            target_file=target_file,
            preview_img=preview_img,
            back_img=back_img,
            front_img=front_img,
            message=f"Dynamic {style_label}{color.name} thumbnail updated from '{target_file.name}'.",
        ))

    # Stage 2: Parallel CPU/PIL compositing & atomic .ico write (bounded max_workers=4, isolated per folder)
    render_jobs = [p for p in plans if p.needs_render]

    def _render_job(plan: _BatchPlan) -> None:
        try:
            comp_512 = composite_open_folder_image(
                plan.color,
                plan.preview_img,  # type: ignore[arg-type]
                glass=plan.glass,
                glass_transparency=plan.glass_transparency,
                glass_blur=plan.glass_blur,
                back_img=plan.back_img,
                front_img=plan.front_img,
            )
            save_multires_ico(comp_512, plan.ico_path)
        except Exception as exc:
            plan.error = str(exc) or exc.__class__.__name__

    if len(render_jobs) == 1 or max_workers <= 1:
        for job in render_jobs:
            _render_job(job)
    elif len(render_jobs) > 1:
        workers = min(int(max_workers), len(render_jobs))
        with ThreadPoolExecutor(max_workers=workers) as pool:
            list(pool.map(_render_job, render_jobs))

    # Stage 3: Coalesced shell apply (notify_parent=False per folder -> ONE SHCNE_UPDATEDIR per unique parent)
    shell_applied: List[str] = []
    succeeded_plans: List[_BatchPlan] = []
    for plan in plans:
        if plan.error is not None:
            results[plan.index] = (plan.abs_folder, False, f"Error: {plan.error}")
            continue
        try:
            if plan.skip_shell_if_preapplied and _matches_preapplied(preapplied_ico, plan.ico_path):
                pass
            else:
                apply_folder_icon(plan.abs_folder, plan.ico_path, 0, notify_parent=False)
                shell_applied.append(plan.abs_folder)
        except Exception as exc:
            plan.error = str(exc) or exc.__class__.__name__
            results[plan.index] = (plan.abs_folder, False, f"Error: {plan.error}")
            continue
        cleanup_folder_cache(plan.abs_folder, keep_filename=plan.ico_keep_name)
        succeeded_plans.append(plan)
        results[plan.index] = (plan.abs_folder, True, plan.message)

    if shell_applied:
        notify_parent_dirs(shell_applied)

    # Stage 4: Single atomic config.json transaction for all healthy plans in the batch
    if succeeded_plans or custom_recents:
        with config_transaction():
            for hx, (g_flag, b_pct) in custom_recents.items():
                add_recent_color(hx, max_count=DEFAULT_MAX_RECENT, glass=g_flag, frost=b_pct)
            for plan in succeeded_plans:
                upsert_folder_entry(
                    plan.abs_folder,
                    plan.color.slug,
                    dynamic=plan.dynamic,
                    last_hash=plan.content_hash,
                    last_ico=str(plan.ico_path),
                    glass=plan.glass,
                    glass_transparency=plan.glass_transparency,
                    glass_blur=plan.glass_blur,
                )

    return [r if r is not None else (folder_list[i], False, "Skipped.") for i, r in enumerate(results)]


def clear_folder_color(folder_path: str | Path, notify_parent: bool = True) -> str:
    """Reset folder back to default Windows yellow folder and stop tracking it."""
    abs_folder = os.path.abspath(str(folder_path))
    reset_folder_icon(abs_folder, notify_parent=notify_parent)
    remove_folder_entry(abs_folder, delete_cache=True)
    return f"Restored default Windows folder icon for {abs_folder}."


def reset_folders_batch(
    folders: Sequence[str | Path],
    already_reset: bool = False,
) -> List[Tuple[str, str]]:
    """
    Reset N folders back to default Windows icons with:
      - ONE coalesced SHCNE_UPDATEDIR per unique parent directory (when not already_reset)
      - ONE atomic config_transaction() removing all N entries + deleting their cached icons
    """
    abs_folders = [os.path.abspath(str(f)) for f in folders]
    if not abs_folders:
        return []

    if not already_reset:
        for abs_folder in abs_folders:
            reset_folder_icon(abs_folder, notify_parent=False)
        notify_parent_dirs(abs_folders)

    remove_folders_batch(abs_folders, delete_cache=True)

    verb = "Cleaned tracking state for" if already_reset else "Restored default Windows folder icon for"
    return [(f, f"{verb} {f}.") for f in abs_folders]
