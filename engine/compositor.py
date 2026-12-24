"""
Dynamic Colored Folder Thumbnail Compositor.

Given a folder and a Fluent color:
  - Empty folder (or dynamic=False) -> applies the crisp closed colored .ico.
  - Non-empty folder (dynamic=True) -> extracts the real Windows thumbnail (or
    crisp file icon) of the representative file inside the folder, sandwiches it
    between the colored back plate and open front pocket flap, compiles a
    multi-resolution 256..16px .ico with a cache-busting content hash, updates
    desktop.ini, and notifies Windows File Explorer immediately.
"""

from __future__ import annotations

import hashlib
import math
import os
from pathlib import Path
from typing import TYPE_CHECKING, Optional, Tuple

if TYPE_CHECKING:
    from PIL import Image

from generate_icons import (
    DEFAULT_GLASS_BLUR,
    DEFAULT_GLASS_TRANSPARENCY,
    ensure_color_assets,
    get_asset_paths,
    save_multires_ico,
    snap_glass_level,
)
from palette import FolderColor, get_color
from state import (
    CACHE_DIR,
    add_recent_color,
    cleanup_folder_cache,
    folder_id,
    get_folder_entry,
    get_recent_color_glass,
    remove_folder_entry,
    upsert_folder_entry,
)
from win_shell import (
    _read_desktop_ini,
    apply_folder_icon,
    get_shell_thumbnail,
    is_hidden_or_system,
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
) -> str:
    b_pct = snap_glass_level(glass_blur)
    style_tag = f"glass_frost{b_pct}" if glass else "solid"
    if target_file is None:
        return f"{color_slug}_{style_tag}_empty"
    try:
        st = target_file.stat()
        sig = f"{color_slug}|{style_tag}|{target_file.name}|{st.st_mtime_ns}|{st.st_size}"
    except OSError:
        sig = f"{color_slug}|{style_tag}|{target_file.name}"
    return hashlib.sha1(sig.encode("utf-8")).hexdigest()[:12]


def _extract_best_preview(target_file: Path) -> Optional[Image.Image]:
    """
    For direct raster images, load at high resolution with EXIF orientation applied
    for razor-sharp 512px compositing. For everything else (PDF, Office, video,
    code, etc.), extract the native Windows 11 shell thumbnail/icon.
    """
    if target_file.suffix.lower() in DIRECT_IMAGE_EXTS:
        try:
            from PIL import Image, ImageOps
            with Image.open(target_file) as im:
                im = ImageOps.exif_transpose(im).convert("RGBA")
                im.thumbnail((380, 380), Image.Resampling.LANCZOS)
                return im
        except Exception:
            pass

    return get_shell_thumbnail(target_file, size=256)


def _round_corners(img: Image.Image, radius: int) -> Image.Image:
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
    preview_img: Image.Image,
    glass: bool = False,
    glass_transparency: int = DEFAULT_GLASS_TRANSPARENCY,
    glass_blur: int = DEFAULT_GLASS_BLUR,
) -> Image.Image:
    """
    Sandwich preview_img cleanly between the 512x512 colored back plate and open
    front pocket flap. In glass mode, softly blurs ONLY the front-flap ROI of the
    preview sitting behind the translucent front glass flap (~2x faster).
    """
    import numpy as np
    from PIL import Image, ImageDraw, ImageFilter

    b_pct = snap_glass_level(glass_blur)
    _, back_path, front_path = get_asset_paths(
        color, glass=glass, glass_transparency=100 - b_pct, glass_blur=b_pct
    )
    back = Image.open(back_path).convert("RGBA")
    front = Image.open(front_path).convert("RGBA")

    if preview_img.mode != "RGBA":
        preview_img = preview_img.convert("RGBA")
    w, h = preview_img.size
    if w <= 0 or h <= 0:
        result = back.copy()
        result.alpha_composite(front)
        return result
    arr = np.asarray(preview_img)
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
        # Full rectangular photo / rendered document page: generous showcase inside the pocket
        max_w = 344 if aspect >= 1.1 else 264
        max_h = 256
        thumb = preview_img.copy()
        thumb.thumbnail((max_w, max_h), Image.Resampling.LANCZOS)
        thumb = _round_corners(thumb, radius=14)
        # Subtle crisp 1px border so white pages/photos separate cleanly from light cavity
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
        # Transparent Windows file icon (Word, Excel, PDF, etc.) -> match Screenshot 2 proportions
        max_w = 248
        max_h = 236
        thumb = preview_img.copy()
        thumb.thumbnail((max_w, max_h), Image.Resampling.LANCZOS)

    tw, th = thumb.size
    # Center horizontally; anchor top nicely inside the visible cavity window so
    # the upper ~60% peeks cleanly above the open front flap (flap top is at y ~268..292)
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
    # (Even at 0% clear glass, binarize the silhouette so contents stay 100% crisp)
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

            # Blend only inside the flap bounding box (slice relative to ROI)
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
) -> Tuple[bool, str]:
    """
    Apply or refresh a colored folder icon (solid or glass, static or dynamic).

    When require_existing_ini=True (used by the background watcher), if the
    folder's desktop.ini was moved or deleted externally, we NEVER recreate it
    (preventing ghost empty folders during moves) and instead untrack the path.

    Returns (updated: bool, message: str).
    """
    abs_folder = os.path.abspath(str(folder_path))
    if not os.path.isdir(abs_folder):
        if require_existing_ini:
            remove_folder_entry(abs_folder)
        return False, f"Folder does not exist: {abs_folder}"

    if require_existing_ini and not has_custom_icon_ini(abs_folder):
        # Clear Read-Only system-folder flag if no desktop.ini remains so moves/rmdir never hit WinError 5
        if not (Path(abs_folder) / "desktop.ini").exists():
            shlwapi.PathUnmakeSystemFolderW(abs_folder)
        remove_folder_entry(abs_folder)
        return False, "Folder icon moved or removed externally; untracked."

    existing = get_folder_entry(abs_folder)
    is_refresh_only = color_key is None
    if is_refresh_only:
        if existing is None:
            return False, "Folder is not registered with a color."
        color_key = existing["color"]
    if dynamic is None:
        dynamic = existing.get("dynamic", True) if existing else True
    color = get_color(color_key)
    if glass is None:
        if is_refresh_only:
            # Refresh / watcher preserves the folder's current Glass or Solid style
            glass = existing.get("glass", False) if existing else False
        elif color.slug.startswith("custom_"):
            rg = get_recent_color_glass(color.accent_hex)
            glass = rg if rg is not None else False
        else:
            # Choosing any of the 15 preset colors always applies normal Solid Fluent style
            glass = False

    if glass_blur is None:
        glass_blur = int(existing.get("glass_blur", DEFAULT_GLASS_BLUR)) if existing else DEFAULT_GLASS_BLUR
    glass_blur = snap_glass_level(glass_blur)
    glass_transparency = 100 - glass_blur

    target_file = find_representative_file(abs_folder) if dynamic else None
    need_open = bool(dynamic and target_file is not None)

    closed_ico = ensure_color_assets(
        color,
        glass=glass,
        glass_transparency=glass_transparency,
        glass_blur=glass_blur,
        need_open_layers=need_open,
        need_closed_ico=not need_open,
    )
    if color.slug.startswith("custom_"):
        add_recent_color(color.accent_hex, max_count=4, glass=glass)

    style_label = "Glass " if glass else ""

    def _matches_preapplied(target_ico: Path) -> bool:
        if not preapplied_ico:
            return False
        return os.path.normcase(os.path.abspath(preapplied_ico)) == os.path.normcase(os.path.abspath(str(target_ico)))

    if not dynamic:
        new_hash = f"{color.slug}_{f'glass_frost{glass_blur}' if glass else 'solid'}_static"
        if (
            not force
            and existing
            and existing.get("last_hash") == new_hash
            and existing.get("last_ico") == str(closed_ico)
        ):
            return False, "Already up to date (static)."
        cleanup_folder_cache(abs_folder)
        if not _matches_preapplied(closed_ico):
            apply_folder_icon(abs_folder, closed_ico, 0)
        upsert_folder_entry(
            abs_folder, color.slug, dynamic=False, last_hash=new_hash, last_ico=str(closed_ico),
            glass=glass, glass_transparency=glass_transparency, glass_blur=glass_blur,
        )
        return True, f"Applied static {style_label}{color.name} icon."

    content_hash = _compute_content_hash(
        color.slug, target_file, glass=glass, glass_transparency=glass_transparency, glass_blur=glass_blur
    )

    if target_file is None:
        if (
            not force
            and existing
            and existing.get("last_hash") == content_hash
            and existing.get("last_ico") == str(closed_ico)
        ):
            return False, "Already up to date (empty -> closed)."
        cleanup_folder_cache(abs_folder)
        if not _matches_preapplied(closed_ico):
            apply_folder_icon(abs_folder, closed_ico, 0)
        upsert_folder_entry(
            abs_folder, color.slug, dynamic=True, last_hash=content_hash, last_ico=str(closed_ico),
            glass=glass, glass_transparency=glass_transparency, glass_blur=glass_blur,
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
        closed_ico = ensure_color_assets(
            color,
            glass=glass,
            glass_transparency=glass_transparency,
            glass_blur=glass_blur,
            need_open_layers=False,
            need_closed_ico=True,
        )
        cleanup_folder_cache(abs_folder)
        apply_folder_icon(abs_folder, closed_ico, 0)
        upsert_folder_entry(
            abs_folder, color.slug, dynamic=True, last_hash=content_hash, last_ico=str(closed_ico),
            glass=glass, glass_transparency=glass_transparency, glass_blur=glass_blur,
        )
        return True, f"Could not extract preview for {target_file.name}; applied closed {style_label}{color.name} icon."

    comp_512 = composite_open_folder_image(
        color, preview_img, glass=glass, glass_transparency=glass_transparency, glass_blur=glass_blur
    )
    save_multires_ico(comp_512, ico_path)
    apply_folder_icon(abs_folder, ico_path, 0)
    cleanup_folder_cache(abs_folder, keep_filename=ico_name)
    upsert_folder_entry(
        abs_folder, color.slug, dynamic=True, last_hash=content_hash, last_ico=str(ico_path),
        glass=glass, glass_transparency=glass_transparency, glass_blur=glass_blur,
    )
    return True, f"Dynamic {style_label}{color.name} thumbnail updated from '{target_file.name}'."


def clear_folder_color(folder_path: str | Path) -> str:
    """Reset folder back to default Windows yellow folder and stop tracking it."""
    abs_folder = os.path.abspath(str(folder_path))
    reset_folder_icon(abs_folder)
    remove_folder_entry(abs_folder, delete_cache=True)
    return f"Restored default Windows folder icon for {abs_folder}."
