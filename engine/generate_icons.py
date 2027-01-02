"""
High-Resolution Windows 11 Fluent Folder Icon Generator.

Renders 15 Windows 11 Fluent-style colored folder icons at 2048x2048 (8x
supersampling for 256px output) using exact Bezier geometry, multi-stop
gradients, specular top-edge bevel highlights, ambient seam shadows, and
rounded 3D bottom lips.

Outputs for each color:
  - icons/<Color Name>.ico        (multi-size: 256, 128, 64, 48, 32, 24, 16)
  - assets/<slug>_closed.png      (512x512 closed folder)
  - assets/<slug>_back.png        (512x512 open folder back plate + cavity)
  - assets/<slug>_front.png       (512x512 open folder front pocket flap)
"""

from __future__ import annotations

import math
import os
import shutil
import sys
import tempfile
import threading
import time
from pathlib import Path
from typing import TYPE_CHECKING, List, Optional, Sequence, Tuple

if TYPE_CHECKING:
    import numpy as np
    from PIL import Image

from cache_store import LAYER_LRU, RENDER_SCHEMA_VERSION
from palette import PALETTE, FolderColor
from state import DATA_DIR

np = None
Image = None
ImageDraw = None
ImageFilter = None


def _ensure_img_libs():
    global np, Image, ImageDraw, ImageFilter
    if np is None:
        import numpy as _np_mod
        from PIL import Image as _Img, ImageDraw as _ImgDraw, ImageFilter as _ImgFilter
        np = _np_mod
        Image = _Img
        ImageDraw = _ImgDraw
        ImageFilter = _ImgFilter
    return np, Image, ImageDraw, ImageFilter

ROOT_DIR = Path(__file__).resolve().parent.parent
ICONS_DIR = ROOT_DIR / "icons"
USER_ICONS_DIR = DATA_DIR / "icons"
CUSTOM_ICONS_DIR = USER_ICONS_DIR / "custom"
GLASS_ICONS_DIR = USER_ICONS_DIR / "glass"
ASSETS_DIR = ROOT_DIR / "assets"
USER_ASSETS_DIR = DATA_DIR / "assets"
PREVIEWS_DIR = ROOT_DIR / "previews"

# Supersampled render canvas (2048x2048 -> downsampled to 512 and 256..16)
CANVAS = 2048
ICO_SIZES = [(256, 256), (128, 128), (64, 64), (48, 48), (32, 32), (24, 24), (16, 16)]

# Folder bounding box on the 2048x2048 canvas (matches 158x125 = 1.264 aspect)
FX0 = 112.0
FX1 = 1936.0
FW = FX1 - FX0          # 1824.0
FH = 1444.0             # aspect 1.263
FY0 = 304.0
FY1 = FY0 + FH          # 1748.0
CORNER_R = 104.0        # outer rounded corner radius (~7.2% of H)


def cubic_bezier(
    p0: Tuple[float, float],
    p1: Tuple[float, float],
    p2: Tuple[float, float],
    p3: Tuple[float, float],
    steps: int = 36,
) -> List[Tuple[float, float]]:
    pts = []
    for i in range(steps + 1):
        t = i / steps
        mt = 1.0 - t
        x = (mt**3) * p0[0] + 3 * (mt**2) * t * p1[0] + 3 * mt * (t**2) * p2[0] + (t**3) * p3[0]
        y = (mt**3) * p0[1] + 3 * (mt**2) * t * p1[1] + 3 * mt * (t**2) * p2[1] + (t**3) * p3[1]
        pts.append((x, y))
    return pts


def arc_points(
    cx: float,
    cy: float,
    r: float,
    start_deg: float,
    end_deg: float,
    steps: int = 24,
) -> List[Tuple[float, float]]:
    pts = []
    for i in range(steps + 1):
        ang = math.radians(start_deg + (end_deg - start_deg) * (i / steps))
        pts.append((cx + r * math.cos(ang), cy + r * math.sin(ang)))
    return pts


def rasterize_polygon_mask(points: Sequence[Tuple[float, float]], size: int = CANVAS) -> np.ndarray:
    _ensure_img_libs()
    img = Image.new("L", (size, size), 0)
    draw = ImageDraw.Draw(img)
    draw.polygon(points, fill=255)
    return np.asarray(img, dtype=np.float32) / 255.0


def build_back_plate_polygon() -> List[Tuple[float, float]]:
    """Back plate with left-aligned Fluent tab sloping smoothly down to rear lip."""
    r = CORNER_R
    y_lip = FY0 + 0.132 * FH
    x_tab_end = FX0 + 0.345 * FW
    x_slope_end = FX0 + 0.458 * FW

    pts: List[Tuple[float, float]] = []
    # Top-left corner of tab (180 -> 270 deg)
    pts.extend(arc_points(FX0 + r, FY0 + r, r, 180, 270))
    # Top of tab -> smooth Fluent slope down to rear lip
    pts.extend(
        cubic_bezier(
            (x_tab_end - 44.0, FY0),
            (x_tab_end + 34.0, FY0),
            (x_slope_end - 56.0, y_lip),
            (x_slope_end + 30.0, y_lip),
            steps=48,
        )
    )
    # Top-right corner of rear lip (270 -> 360 deg)
    pts.extend(arc_points(FX1 - r, y_lip + r, r, 270, 360))
    # Bottom-right corner (0 -> 90 deg)
    pts.extend(arc_points(FX1 - r, FY1 - r, r, 0, 90))
    # Bottom-left corner (90 -> 180 deg)
    pts.extend(arc_points(FX0 + r, FY1 - r, r, 90, 180))
    return pts


def build_inner_cavity_polygon() -> List[Tuple[float, float]]:
    """Lighter inner sheet / folder interior visible inside an open folder."""
    inset_x = 0.028 * FW
    ix0 = FX0 + inset_x
    ix1 = FX1 - inset_x
    iy0 = FY0 + 0.178 * FH
    iy1 = FY1 - 0.06 * FH
    r = 56.0

    pts: List[Tuple[float, float]] = []
    pts.extend(arc_points(ix0 + r, iy0 + r, r, 180, 270))
    pts.extend(arc_points(ix1 - r, iy0 + r, r, 270, 360))
    pts.extend(arc_points(ix1 - r, iy1 - r, r, 0, 90))
    pts.extend(arc_points(ix0 + r, iy1 - r, r, 90, 180))
    return pts


def build_front_flap_polygon(y_left_frac: float, y_right_frac: float) -> Tuple[List[Tuple[float, float]], np.ndarray]:
    """
    Front flap with signature Windows 11 Fluent step-up contour (lower on left,
    smooth S-curve stepping up toward the right).

    Returns (polygon_points, y_top_curve_by_x) where y_top_curve_by_x is a
    1D array of length CANVAS giving the exact top contour Y at every X column.
    """
    r = CORNER_R
    y_left = FY0 + y_left_frac * FH
    y_right = FY0 + y_right_frac * FH

    x_step_start = FX0 + 0.355 * FW
    x_step_end = FX0 + 0.468 * FW

    # Exact cubic Bezier for the step-up curve
    curve_pts = cubic_bezier(
        (x_step_start - 36.0, y_left),
        (x_step_start + 54.0, y_left),
        (x_step_end - 54.0, y_right),
        (x_step_end + 36.0, y_right),
        steps=64,
    )

    pts: List[Tuple[float, float]] = []
    # Top-left corner (180 -> 270 deg)
    pts.extend(arc_points(FX0 + r, y_left + r, r, 180, 270))
    # Smooth step-up S-curve across center
    pts.extend(curve_pts)
    # Top-right corner (270 -> 360 deg)
    pts.extend(arc_points(FX1 - r, y_right + r, r, 270, 360))
    # Bottom-right corner (0 -> 90 deg)
    pts.extend(arc_points(FX1 - r, FY1 - r, r, 0, 90))
    # Bottom-left corner (90 -> 180 deg)
    pts.extend(arc_points(FX0 + r, FY1 - r, r, 90, 180))

    # Build lookup array y_top(x) across full canvas width for crisp highlight bevel
    _ensure_img_libs()
    xs = np.arange(CANVAS, dtype=np.float32)
    cx = np.array([p[0] for p in curve_pts], dtype=np.float32)
    cy = np.array([p[1] for p in curve_pts], dtype=np.float32)
    y_curve = np.interp(xs, cx, cy, left=y_left, right=y_right)

    # Adjust top contour for the rounded top-left and top-right corners
    dx_l = (FX0 + r) - xs
    left_corner = (xs >= FX0) & (xs < FX0 + r)
    y_curve[left_corner] = y_left + r - np.sqrt(np.maximum(0.0, r * r - dx_l[left_corner] ** 2))

    dx_r = xs - (FX1 - r)
    right_corner = (xs > FX1 - r) & (xs <= FX1)
    y_curve[right_corner] = y_right + r - np.sqrt(np.maximum(0.0, r * r - dx_r[right_corner] ** 2))

    return pts, y_curve


def vertical_gradient_2(c0: Tuple[int, int, int], c1: Tuple[int, int, int], t: np.ndarray) -> np.ndarray:
    _ensure_img_libs()
    t_c = np.clip(t, 0.0, 1.0)[..., None]
    a = np.array(c0, dtype=np.float32)
    diff = np.array(c1, dtype=np.float32) - a
    out = t_c * diff
    out += a
    return out


def vertical_gradient_3(
    c0: Tuple[int, int, int],
    c1: Tuple[int, int, int],
    c2: Tuple[int, int, int],
    t: np.ndarray,
) -> np.ndarray:
    _ensure_img_libs()
    t_c = np.clip(t, 0.0, 1.0)
    a = np.array(c0, dtype=np.float32)
    b = np.array(c1, dtype=np.float32)
    c = np.array(c2, dtype=np.float32)
    # Single-pass piecewise linear interpolation: avoids allocating two full (H,W,3) arrays
    u1 = np.minimum(t_c * 2.0, 1.0)[..., None]
    u2 = np.maximum((t_c - 0.5) * 2.0, 0.0)[..., None]
    out = u1 * (b - a)
    out += a
    out += u2 * (c - b)
    return out


def alpha_composite(dst_rgba: np.ndarray, src_rgba: np.ndarray) -> np.ndarray:
    """Porter-Duff Source-Over compositing in float32 [0..255] RGB, [0..1] alpha (in-place optimized)."""
    _ensure_img_libs()
    sa = src_rgba[..., 3:4]
    inv_sa = 1.0 - sa
    da_scaled = dst_rgba[..., 3:4] * inv_sa
    out_a = sa + da_scaled
    out = np.empty_like(src_rgba)
    out[..., 3:4] = out_a
    # Compute numerator in-place inside out[..., :3]
    np.multiply(src_rgba[..., :3], sa, out=out[..., :3])
    out[..., :3] += dst_rgba[..., :3] * da_scaled
    # Divide only where out_a > 1e-6 (safe & fast)
    inv_a = np.where(out_a > 1e-6, 1.0 / np.maximum(out_a, 1e-6), 0.0)
    out[..., :3] *= inv_a
    return out


def make_soft_shadow(mask: np.ndarray, offset_y: float, blur_radius: float, opacity: float) -> np.ndarray:
    """Create a clean soft drop shadow RGBA layer from a float mask."""
    _ensure_img_libs()
    m_img = Image.fromarray(np.clip(mask * 255.0, 0, 255).astype(np.uint8), mode="L")
    shifted = Image.new("L", m_img.size, 0)
    shifted.paste(m_img, (0, int(round(offset_y))))
    blurred = shifted.filter(ImageFilter.GaussianBlur(radius=blur_radius))
    a = (np.asarray(blurred, dtype=np.float32) / 255.0) * opacity
    rgb = np.zeros((mask.shape[0], mask.shape[1], 3), dtype=np.float32)
    return np.concatenate([rgb, a[..., None]], axis=-1)


def rgba_float_to_pil(rgba: np.ndarray) -> Image.Image:
    _ensure_img_libs()
    out = np.empty_like(rgba, dtype=np.uint8)
    out[..., :3] = np.clip(np.round(rgba[..., :3]), 0, 255).astype(np.uint8)
    out[..., 3] = np.clip(np.round(rgba[..., 3] * 255.0), 0, 255).astype(np.uint8)
    return Image.fromarray(out, mode="RGBA")


def render_front_flap_layer(
    color: FolderColor,
    mask: np.ndarray,
    y_curve: np.ndarray,
    y_min_frac: float,
    yy: np.ndarray,
    xx: np.ndarray,
    seam_shadow: np.ndarray | None = None,
) -> np.ndarray:
    """Render a shaded Fluent front flap (closed or open pocket) with bevel and 3D bottom lip."""
    y_start = FY0 + y_min_frac * FH
    t_v = (yy - y_start) / max(1.0, (FY1 - y_start))
    # Subtle warm/cool diagonal sheen across the folder surface (Fluent lighting)
    t_h = (xx - FX0) / FW
    t_grad = np.clip(t_v * 0.92 + t_h * 0.08, 0.0, 1.0)

    rgb = vertical_gradient_3(color.front_top, color.front_mid, color.front_bottom, t_grad)

    # Distance downward from the top curved contour of this flap
    dy_top = yy - y_curve[None, :]

    # Crisp luminous top bevel highlight (~18px band on 2048 canvas -> ~2.2px at 256px)
    hl_strength = np.exp(-((dy_top - 10.0) / 11.0) ** 2) * 0.72
    hl_rgb = np.array(color.highlight, dtype=np.float32)
    rgb = rgb * (1.0 - hl_strength[..., None]) + hl_rgb * hl_strength[..., None]

    # Very subtle inner top ambient sheen just below the highlight
    sheen = np.exp(-((dy_top - 42.0) / 48.0) ** 2) * 0.06
    rgb = rgb * (1.0 - sheen[..., None]) + 255.0 * sheen[..., None]

    # Signature Windows 11 darker 3D bottom lip (~36px on 2048 canvas -> ~4.5px at 256px)
    dy_bot = FY1 - yy
    lip_blend = np.clip((38.0 - dy_bot) / 26.0, 0.0, 1.0) ** 1.5
    lip_rgb = np.array(color.bottom_lip, dtype=np.float32)
    rgb = rgb * (1.0 - lip_blend[..., None] * 0.78) + lip_rgb * (lip_blend[..., None] * 0.78)

    # Subtle bottom-edge specular rim right above the lip for extra polish
    rim = np.exp(-((dy_bot - 42.0) / 8.0) ** 2) * 0.09
    rgb = rgb * (1.0 - rim[..., None]) + hl_rgb * rim[..., None]

    flap_rgba = np.concatenate([rgb, mask[..., None]], axis=-1)

    if seam_shadow is not None:
        return alpha_composite(seam_shadow, flap_rgba)

    return flap_rgba


def render_folder_family(
    color: FolderColor,
    back_mask: np.ndarray,
    inner_mask: np.ndarray,
    closed_mask: np.ndarray,
    closed_y_curve: np.ndarray,
    open_mask: np.ndarray,
    open_y_curve: np.ndarray,
    outer_shadow: np.ndarray,
    closed_seam_shadow: np.ndarray,
    open_seam_shadow: np.ndarray,
    yy: np.ndarray,
    xx: np.ndarray,
) -> Tuple[Image.Image, Image.Image, Image.Image]:
    """Return (closed_512, open_back_512, open_front_512) RGBA PIL Images."""
    # --- 1. Back plate ---
    t_back = (yy - FY0) / FH
    back_rgb = vertical_gradient_2(color.tab_top, color.tab_bottom, np.clip(t_back * 1.35, 0.0, 1.0))

    # Subtle top-tab edge highlight
    dy_tab = yy - FY0
    tab_hl = np.exp(-((dy_tab - 8.0) / 10.0) ** 2) * 0.28 * (xx < FX0 + 0.39 * FW)
    hl_col = np.array(color.highlight, dtype=np.float32)
    back_rgb = back_rgb * (1.0 - tab_hl[..., None]) + hl_col * tab_hl[..., None]

    back_rgba = np.concatenate([back_rgb, back_mask[..., None]], axis=-1)
    back_with_shadow = alpha_composite(outer_shadow, back_rgba)

    # --- 2. Closed folder (Back plate + seam shadow + Closed front flap) ---
    closed_flap = render_front_flap_layer(
        color, closed_mask, closed_y_curve, 0.148, yy, xx, seam_shadow=closed_seam_shadow
    )
    closed_flap[..., 3] = np.where(closed_mask > 0.01, closed_flap[..., 3], closed_flap[..., 3] * back_mask)
    closed_full = alpha_composite(back_with_shadow, closed_flap)

    # --- 3. Open folder back (Back plate + bright recessed inner sheet/cavity) ---
    y_in0 = FY0 + 0.178 * FH
    y_in1 = FY1 - 0.06 * FH
    t_in = (yy - y_in0) / max(1.0, (y_in1 - y_in0))
    inner_rgb = vertical_gradient_2(color.inner_top, color.inner_bottom, t_in)

    # Subtle recessed top shadow on the inner sheet so it sits realistically inside the back shell
    dy_in_top = yy - y_in0
    in_shadow = np.exp(-(np.maximum(0.0, dy_in_top) / 26.0)) * 0.12
    inner_rgb = inner_rgb * (1.0 - in_shadow[..., None])

    inner_rgba = np.concatenate([inner_rgb, inner_mask[..., None]], axis=-1)
    open_back_full = alpha_composite(back_with_shadow, inner_rgba)

    # --- 4. Open folder front pocket (transparent everywhere else; overlays thumbnail!) ---
    open_front_full = render_front_flap_layer(
        color, open_mask, open_y_curve, 0.532, yy, xx, seam_shadow=open_seam_shadow
    )
    open_front_full[..., 3] = np.where(open_mask > 0.01, open_front_full[..., 3], open_front_full[..., 3] * back_mask)

    # Downsample cleanly from 2048 -> 512 using LANCZOS
    closed_512 = rgba_float_to_pil(closed_full).resize((512, 512), Image.Resampling.LANCZOS)
    open_back_512 = rgba_float_to_pil(open_back_full).resize((512, 512), Image.Resampling.LANCZOS)
    open_front_512 = rgba_float_to_pil(open_front_full).resize((512, 512), Image.Resampling.LANCZOS)

    return closed_512, open_back_512, open_front_512


def _atomic_replace_file(tmp_path: Path, out_path: Path) -> None:
    """Atomically replace out_path with tmp_path; falls back to lock-safe tombstone swap if Explorer holds it."""
    last_err: Optional[OSError] = None
    for attempt in range(5):
        try:
            os.replace(str(tmp_path), str(out_path))
            return
        except (PermissionError, OSError) as exc:
            last_err = exc
            time.sleep(0.015 * (attempt + 1))

    # Lock-safe tombstone fallback (Blood install.ps1 pattern)
    try:
        tombstone = out_path.with_name(f".{out_path.name}.old-{time.monotonic_ns() % 1_000_000_000}")
        os.replace(str(out_path), str(tombstone))
        os.replace(str(tmp_path), str(out_path))
        return
    except OSError:
        pass

    if last_err is not None:
        raise last_err


def _save_png_atomic(img: Image.Image, out_path: Path, compress_level: int = 1) -> None:
    out_path.parent.mkdir(parents=True, exist_ok=True)
    fd, tmp_name = tempfile.mkstemp(prefix=f".{out_path.stem}_", suffix=".png.tmp", dir=str(out_path.parent))
    os.close(fd)
    tmp_path = Path(tmp_name)
    try:
        img.save(str(tmp_path), format="PNG", compress_level=compress_level)
        _atomic_replace_file(tmp_path, out_path)
    except Exception:
        try:
            tmp_path.unlink()
        except OSError:
            pass
        raise


def save_multires_ico(img_512: Image.Image, out_path: Path) -> None:
    """Save a crisp multi-resolution Windows .ico (256 down to 16px, 32-bit RGBA) atomically."""
    _ensure_img_libs()
    # Explicitly import ICO + PNG plugins so Pillow skips scanning 40+ unused format plugins (~75ms saved!)
    from PIL import IcoImagePlugin, PngImagePlugin  # noqa: F401
    out_path = Path(out_path)
    out_path.parent.mkdir(parents=True, exist_ok=True)

    img_256 = img_512 if img_512.size == (256, 256) else img_512.resize((256, 256), Image.Resampling.LANCZOS)
    img_128 = img_256.resize((128, 128), Image.Resampling.LANCZOS)
    img_64 = img_128.resize((64, 64), Image.Resampling.LANCZOS)
    img_48 = img_128.resize((48, 48), Image.Resampling.LANCZOS)
    img_32 = img_64.resize((32, 32), Image.Resampling.LANCZOS)
    img_24 = img_48.resize((24, 24), Image.Resampling.LANCZOS)
    img_16 = img_32.resize((16, 16), Image.Resampling.LANCZOS)

    fd, tmp_name = tempfile.mkstemp(prefix=f".{out_path.stem}_", suffix=".ico.tmp", dir=str(out_path.parent))
    os.close(fd)
    tmp_path = Path(tmp_name)
    try:
        img_256.save(
            str(tmp_path),
            format="ICO",
            append_images=[img_128, img_64, img_48, img_32, img_24, img_16],
        )
        _atomic_replace_file(tmp_path, out_path)
    except Exception:
        try:
            tmp_path.unlink()
        except OSError:
            pass
        raise


def build_sample_doc_icon(size: int = 256) -> Image.Image:
    """Generate a crisp sample PDF/Document card for preview contact sheets."""
    _ensure_img_libs()
    img = Image.new("RGBA", (size, size), (0, 0, 0, 0))
    d = ImageDraw.Draw(img)
    # White page with folded corner
    x0, y0, x1, y1 = int(size * 0.20), int(size * 0.08), int(size * 0.80), int(size * 0.92)
    fold = int(size * 0.16)
    poly = [(x0, y0), (x1 - fold, y0), (x1, y0 + fold), (x1, y1), (x0, y1)]
    d.polygon(poly, fill=(248, 249, 252, 255), outline=(215, 220, 228, 255))
    d.polygon([(x1 - fold, y0), (x1, y0 + fold), (x1 - fold, y0 + fold)], fill=(224, 228, 236, 255))
    # Subtle text lines
    for i in range(4):
        ly = y0 + int(size * (0.20 + i * 0.085))
        lx1 = x1 - int(size * (0.18 if i == 0 else 0.10))
        d.rounded_rectangle([x0 + 18, ly, lx1, ly + 8], radius=4, fill=(208, 214, 224, 255))
    # Red PDF accent bar
    by0 = y0 + int(size * 0.56)
    d.rounded_rectangle([x0 - 8, by0, x1 + 8, by0 + int(size * 0.18)], radius=8, fill=(214, 34, 34, 255))
    return img


def render_preview_sheets() -> None:
    """Create dark-mode contact sheets showing all 15 closed & dynamic-open icons."""
    _ensure_img_libs()
    PREVIEWS_DIR.mkdir(parents=True, exist_ok=True)
    cols = 5
    rows = math.ceil(len(PALETTE) / cols)
    cell_w, cell_h = 240, 240
    pad = 24
    sheet_w = cols * cell_w + pad * 2
    sheet_h = rows * cell_h + pad * 2

    # 1. Closed showcase sheet
    sheet_closed = Image.new("RGBA", (sheet_w, sheet_h), (25, 25, 25, 255))
    # 2. Open + sample thumbnail showcase sheet
    sheet_open = Image.new("RGBA", (sheet_w, sheet_h), (25, 25, 25, 255))
    sample_doc = build_sample_doc_icon(240)

    for idx, color in enumerate(PALETTE):
        r, c = divmod(idx, cols)
        ox = pad + c * cell_w
        oy = pad + r * cell_h

        closed_img = Image.open(ASSETS_DIR / f"{color.slug}_closed.png").resize((200, 200), Image.Resampling.LANCZOS)
        sheet_closed.alpha_composite(closed_img, (ox + 20, oy + 20))

        back_img = Image.open(ASSETS_DIR / f"{color.slug}_back.png").convert("RGBA")
        front_img = Image.open(ASSETS_DIR / f"{color.slug}_front.png").convert("RGBA")
        comp = back_img.copy()
        # Sandwich sample doc in the open slot
        doc_resized = sample_doc.resize((250, 250), Image.Resampling.LANCZOS)
        comp.alpha_composite(doc_resized, (131, 146))
        comp.alpha_composite(front_img, (0, 0))
        comp_sm = comp.resize((200, 200), Image.Resampling.LANCZOS)
        sheet_open.alpha_composite(comp_sm, (ox + 20, oy + 20))

    sheet_closed.save(PREVIEWS_DIR / "preview_closed_15_colors.png")
    sheet_open.save(PREVIEWS_DIR / "preview_open_dynamic_15_colors.png")


GEOM_CACHE_512 = ASSETS_DIR / "_geom_cache_512.npz"
GLASS_LEVELS = (0, 12, 25, 38, 50, 62, 75, 88, 100)
DEFAULT_GLASS_TRANSPARENCY = 38
DEFAULT_GLASS_BLUR = 62


def _clamp_pct(val: int) -> int:
    return max(0, min(100, int(round(val))))


def snap_glass_level(val: int) -> int:
    """Snap any 0..100 frost percentage to the nearest of the 9 canonical slider stops."""
    v = _clamp_pct(val)
    return min(GLASS_LEVELS, key=lambda lv: abs(lv - v))


def _glass_tag(transparency: int, blur: int) -> str:
    b = snap_glass_level(blur)
    return f"frost{b}"


def get_closed_ico_path(
    color: FolderColor,
    glass: bool = False,
    glass_transparency: int = DEFAULT_GLASS_TRANSPARENCY,
    glass_blur: int = DEFAULT_GLASS_BLUR,
) -> Path:
    if glass:
        tag = _glass_tag(glass_transparency, glass_blur)
        return GLASS_ICONS_DIR / f"{color.slug}_{tag}.ico"
    if color.slug.startswith("custom_"):
        return CUSTOM_ICONS_DIR / f"{color.slug}.ico"
    # In Store WindowsApps mode, copy preset .ico to persistent %USERPROFILE%\.FolderColorData\icons\
    # so colored folders stay intact across Microsoft Store version updates!
    bundled = ICONS_DIR / f"{color.name}.ico"
    if DATA_DIR != ROOT_DIR:
        persistent = USER_ICONS_DIR / f"{color.name}.ico"
        if not persistent.exists() and bundled.exists():
            USER_ICONS_DIR.mkdir(parents=True, exist_ok=True)
            try:
                shutil.copy2(bundled, persistent)
            except OSError:
                return bundled
        return persistent if persistent.exists() else bundled
    return bundled


def get_asset_paths(
    color: FolderColor,
    glass: bool = False,
    glass_transparency: int = DEFAULT_GLASS_TRANSPARENCY,
    glass_blur: int = DEFAULT_GLASS_BLUR,
) -> Tuple[Path, Path, Path]:
    suffix = f"_{_glass_tag(glass_transparency, glass_blur)}" if glass else ""
    # Bundled 15 solid preset layers live read-only in ASSETS_DIR; custom/glass layers live in writable USER_ASSETS_DIR
    base_dir = USER_ASSETS_DIR if (glass or color.slug.startswith("custom_")) else ASSETS_DIR
    return (
        base_dir / f"{color.slug}{suffix}_closed.png",
        base_dir / f"{color.slug}{suffix}_back.png",
        base_dir / f"{color.slug}{suffix}_front.png",
    )


def _compute_inner_edge_ring(mask: np.ndarray, width_px: float = 3.0) -> np.ndarray:
    """Compute a smooth inward-facing Fresnel glass rim highlight along a shape's boundary."""
    np, Image, _, ImageFilter = _ensure_img_libs()
    m_img = Image.fromarray(np.clip(mask * 255.0, 0, 255).astype(np.uint8), mode="L")
    blurred = m_img.filter(ImageFilter.GaussianBlur(radius=width_px))
    b = np.asarray(blurred, dtype=np.float32) / 255.0
    return np.clip((mask - b) * 2.6, 0.0, 1.0) * mask


_FAST_GEOM_CACHE = None


def _load_or_build_geom_cache_512():
    """
    Load precomputed 512x512 (2x supersampled over 256px ICO) geometry masks &
    shadows from disk in ~5 ms instead of recomputing 7 GaussianBlurs (~2.5 s)
    on every CLI invocation.
    """
    global _FAST_GEOM_CACHE
    if _FAST_GEOM_CACHE is not None:
        return _FAST_GEOM_CACHE

    np, Image, _, _ = _ensure_img_libs()

    ASSETS_DIR.mkdir(parents=True, exist_ok=True)
    sz = 512
    sc = sz / float(CANVAS)  # 0.25

    if GEOM_CACHE_512.exists():
        try:
            d = np.load(str(GEOM_CACHE_512))
            bm = d["bm"].astype(np.float32) / 255.0
            im = d["im"].astype(np.float32) / 255.0
            cm = d["cm"].astype(np.float32) / 255.0
            om = d["om"].astype(np.float32) / 255.0
            osh_a = d["osh_a"].astype(np.float32) / 255.0
            csh_a = d["csh_a"].astype(np.float32) / 255.0
            opsh_a = d["opsh_a"].astype(np.float32) / 255.0
            bm_rim = d["bm_rim"].astype(np.float32) / 255.0
            cm_rim = d["cm_rim"].astype(np.float32) / 255.0
            om_rim = d["om_rim"].astype(np.float32) / 255.0
            im_rim = d["im_rim"].astype(np.float32) / 255.0
            cy_s = d["cy_s"].astype(np.float32)
            oy_s = d["oy_s"].astype(np.float32)
            yy_s, xx_s = np.mgrid[0:sz, 0:sz].astype(np.float32)
            _FAST_GEOM_CACHE = (
                bm, im, cm, cy_s, om, oy_s, osh_a, csh_a, opsh_a,
                bm_rim, cm_rim, om_rim, im_rim, yy_s, xx_s, sc
            )
            return _FAST_GEOM_CACHE
        except Exception:
            pass

    # Build once at 1024x1024 and downsample cleanly to 512x512 for razor-sharp AA masks
    hi = 1024
    hi_sc = hi / float(CANVAS)

    def sc_pts(pts):
        return [(x * hi_sc, y * hi_sc) for x, y in pts]

    def down_mask(m_hi: np.ndarray) -> np.ndarray:
        img = Image.fromarray(np.clip(np.round(m_hi * 255.0), 0, 255).astype(np.uint8), mode="L")
        return np.asarray(img.resize((sz, sz), Image.Resampling.LANCZOS), dtype=np.float32) / 255.0

    bm = down_mask(rasterize_polygon_mask(sc_pts(build_back_plate_polygon()), size=hi))
    im = down_mask(rasterize_polygon_mask(sc_pts(build_inner_cavity_polygon()), size=hi))
    cp, cy = build_front_flap_polygon(0.232, 0.148)
    cm = down_mask(rasterize_polygon_mask(sc_pts(cp), size=hi))
    cy_s = (cy[::4] * sc).astype(np.float32)
    op, oy = build_front_flap_polygon(0.600, 0.532)
    om = down_mask(rasterize_polygon_mask(sc_pts(op), size=hi))
    oy_s = (oy[::4] * sc).astype(np.float32)

    osh_a = make_soft_shadow(bm, offset_y=6.5, blur_radius=8.5, opacity=0.28)[..., 3]
    csh_a = make_soft_shadow(cm, offset_y=-2.5, blur_radius=6.0, opacity=0.22)[..., 3]
    opsh_a = make_soft_shadow(om, offset_y=-2.5, blur_radius=6.0, opacity=0.22)[..., 3]

    bm_rim = _compute_inner_edge_ring(bm, width_px=2.8)
    cm_rim = _compute_inner_edge_ring(cm, width_px=3.0)
    om_rim = _compute_inner_edge_ring(om, width_px=3.0)
    im_rim = _compute_inner_edge_ring(im, width_px=1.8)

    def u8(a):
        return np.clip(np.round(a * 255.0), 0, 255).astype(np.uint8)

    np.savez(
        str(GEOM_CACHE_512),
        bm=u8(bm), im=u8(im), cm=u8(cm), om=u8(om),
        osh_a=u8(osh_a), csh_a=u8(csh_a), opsh_a=u8(opsh_a),
        bm_rim=u8(bm_rim), cm_rim=u8(cm_rim), om_rim=u8(om_rim), im_rim=u8(im_rim),
        cy_s=cy_s, oy_s=oy_s,
    )

    yy_s, xx_s = np.mgrid[0:sz, 0:sz].astype(np.float32)
    _FAST_GEOM_CACHE = (
        bm, im, cm, cy_s, om, oy_s, osh_a, csh_a, opsh_a,
        bm_rim, cm_rim, om_rim, im_rim, yy_s, xx_s, sc
    )
    return _FAST_GEOM_CACHE


def ensure_color_assets_with_layers(
    color: FolderColor,
    glass: bool = False,
    glass_transparency: int = DEFAULT_GLASS_TRANSPARENCY,
    glass_blur: int = DEFAULT_GLASS_BLUR,
    need_open_layers: bool = True,
    need_closed_ico: bool = True,
) -> Tuple[Path, Optional[Image.Image], Optional[Image.Image]]:
    """
    Ensure closed .ico and/or 512x512 open PNG layers exist for `color` (solid or
    silky 9-level glass), returning `(ico_path, back_pil, front_pil)` directly in
    memory via `LAYER_LRU` — zero PNG write -> Image.open() roundtrip!
    """
    b_pct = snap_glass_level(glass_blur)
    t_pct = 100 - b_pct
    ico_path = get_closed_ico_path(color, glass=glass, glass_transparency=t_pct, glass_blur=b_pct)
    _, back_png, front_png = get_asset_paths(color, glass=glass, glass_transparency=t_pct, glass_blur=b_pct)

    layer_key = (RENDER_SCHEMA_VERSION, color.slug.lower(), bool(glass), b_pct)
    cached_back: Optional[Image.Image] = None
    cached_front: Optional[Image.Image] = None

    if need_open_layers:
        cached = LAYER_LRU.get(layer_key)
        if cached is not None:
            cached_back, cached_front = cached  # type: ignore[assignment]

    need_closed = need_closed_ico and not ico_path.exists()
    open_files_exist = back_png.exists() and front_png.exists()
    need_open_render = need_open_layers and cached_back is None and not open_files_exist

    if not need_closed and not need_open_render:
        if need_open_layers and cached_back is None:
            _, ImgMod, _, _ = _ensure_img_libs()
            with ImgMod.open(back_png) as b_im:
                cached_back = b_im.convert("RGBA")
            with ImgMod.open(front_png) as f_im:
                cached_front = f_im.convert("RGBA")
            LAYER_LRU.put(layer_key, (cached_back, cached_front))
        return ico_path, cached_back, cached_front

    np, _, _, _ = _ensure_img_libs()
    if need_closed:
        ico_path.parent.mkdir(parents=True, exist_ok=True)
    if need_open_render:
        back_png.parent.mkdir(parents=True, exist_ok=True)

    (
        bm, im, cm, cy_s, om, oy_s, osh_a, csh_a, opsh_a,
        bm_rim, cm_rim, om_rim, im_rim, yy_s, xx_s, sc
    ) = _load_or_build_geom_cache_512()
    fx0, fw, fy0, fh, fy1 = FX0 * sc, FW * sc, FY0 * sc, FH * sc, FY1 * sc
    zeros3 = np.zeros((512, 512, 3), dtype=np.float32)
    osh = np.concatenate([zeros3, osh_a[..., None]], axis=-1)
    csh = np.concatenate([zeros3, csh_a[..., None]], axis=-1) if need_closed else None
    opsh = np.concatenate([zeros3, opsh_a[..., None]], axis=-1) if need_open_render else None

    if not glass:
        def _render_flap_fast(mask, y_curve, y_min_frac, seam_shadow):
            y_start = fy0 + y_min_frac * fh
            t_v = (yy_s - y_start) / max(1.0, (fy1 - y_start))
            t_h = (xx_s - fx0) / fw
            t_grad = np.clip(t_v * 0.92 + t_h * 0.08, 0.0, 1.0)
            rgb = vertical_gradient_3(color.front_top, color.front_mid, color.front_bottom, t_grad)
            dy_top = yy_s - y_curve[None, :]
            hl_strength = np.exp(-((dy_top - 2.5) / 2.8) ** 2) * 0.72
            hl_rgb = np.array(color.highlight, dtype=np.float32)
            rgb = rgb * (1.0 - hl_strength[..., None]) + hl_rgb * hl_strength[..., None]
            sheen = np.exp(-((dy_top - 10.5) / 12.0) ** 2) * 0.06
            rgb = rgb * (1.0 - sheen[..., None]) + 255.0 * sheen[..., None]
            dy_bot = fy1 - yy_s
            lip_blend = np.clip((9.5 - dy_bot) / 6.5, 0.0, 1.0) ** 1.5
            lip_rgb = np.array(color.bottom_lip, dtype=np.float32)
            rgb = rgb * (1.0 - lip_blend[..., None] * 0.78) + lip_rgb * (lip_blend[..., None] * 0.78)
            rim = np.exp(-((dy_bot - 10.5) / 2.0) ** 2) * 0.09
            rgb = rgb * (1.0 - rim[..., None]) + hl_rgb * rim[..., None]
            flap_rgba = np.concatenate([rgb, mask[..., None]], axis=-1)
            return alpha_composite(seam_shadow, flap_rgba)

        t_back = (yy_s - fy0) / fh
        back_rgb = vertical_gradient_2(color.tab_top, color.tab_bottom, np.clip(t_back * 1.35, 0.0, 1.0))
        dy_tab = yy_s - fy0
        tab_hl = np.exp(-((dy_tab - 2.0) / 2.5) ** 2) * 0.28 * (xx_s < fx0 + 0.39 * fw)
        hl_col = np.array(color.highlight, dtype=np.float32)
        back_rgb = back_rgb * (1.0 - tab_hl[..., None]) + hl_col * tab_hl[..., None]
        back_with_shadow = alpha_composite(osh, np.concatenate([back_rgb, bm[..., None]], axis=-1))

        if need_closed:
            closed_flap = _render_flap_fast(cm, cy_s, 0.148, csh)
            closed_flap[..., 3] = np.where(cm > 0.01, closed_flap[..., 3], closed_flap[..., 3] * bm)
            closed_512 = rgba_float_to_pil(alpha_composite(back_with_shadow, closed_flap))
            save_multires_ico(closed_512, ico_path)

        if need_open_render:
            y_in0 = fy0 + 0.178 * fh
            y_in1 = fy1 - 0.06 * fh
            t_in = (yy_s - y_in0) / max(1.0, (y_in1 - y_in0))
            inner_rgb = vertical_gradient_2(color.inner_top, color.inner_bottom, t_in)
            dy_in_top = yy_s - y_in0
            in_shadow = np.exp(-(np.maximum(0.0, dy_in_top) / 6.5)) * 0.12
            inner_rgb = inner_rgb * (1.0 - in_shadow[..., None])
            open_back_512 = rgba_float_to_pil(alpha_composite(back_with_shadow, np.concatenate([inner_rgb, im[..., None]], axis=-1)))

            open_front_full = _render_flap_fast(om, oy_s, 0.532, opsh)
            open_front_full[..., 3] = np.where(om > 0.01, open_front_full[..., 3], open_front_full[..., 3] * bm)
            open_front_512 = rgba_float_to_pil(open_front_full)

            _save_png_atomic(open_back_512, back_png, compress_level=1)
            _save_png_atomic(open_front_512, front_png, compress_level=1)
            cached_back, cached_front = open_back_512, open_front_512
            LAYER_LRU.put(layer_key, (cached_back, cached_front))
    else:
        # === 100% GRAIN-FREE SILKY-SMOOTH LIQUID GLASS (9 Levels: 0% Clear -> 100% Silky Frosted) ===
        # Zero noise/grain. Smooth progressive milky-tinted glass veil + crisp Samsung One UI
        # luminous rim + silky specular sheen, paired with 9-level Gaussian blur over inner files.
        frost_f = b_pct / 100.0

        white = np.array([255.0, 255.0, 255.0], dtype=np.float32)
        hl_col = np.array(color.highlight, dtype=np.float32)
        glass_rim_tint = white * (0.76 + 0.20 * frost_f) + hl_col * (0.24 - 0.20 * frost_f)

        # Silky opacity progression: crystal-clear tinted glass (0%) -> rich smooth frosted veil (100%)
        front_top_a = 0.20 + 0.62 * (frost_f ** 0.85)    # 0%->0.20, 50%->0.54, 100%->0.82
        front_bot_a = 0.28 + 0.60 * (frost_f ** 0.85)    # 0%->0.28, 50%->0.61, 100%->0.88
        back_tab_a = 0.24 + 0.58 * (frost_f ** 0.85)     # 0%->0.24, 50%->0.56, 100%->0.82

        # Smooth milky frost tint lift (zero noise, clean Samsung One UI glass glow)
        frost_lift = 0.04 + 0.42 * (frost_f ** 1.05)

        glass_outer_shadow = osh.copy()
        glass_outer_shadow[..., 3] *= (0.34 + 0.44 * frost_f)

        t_back = np.clip((yy_s - fy0) / fh, 0.0, 1.0)
        back_rgb = vertical_gradient_2(color.tab_top, color.tab_bottom, np.clip(t_back * 1.25, 0.0, 1.0))
        back_rgb = back_rgb * (1.0 - frost_lift * 0.70) + white * (frost_lift * 0.70)
        u_x = np.clip((xx_s - fx0) / fw, 0.0, 1.0)
        tab_sheen = np.clip(1.0 - (u_x * 1.4 + t_back * 1.6), 0.0, 1.0) ** 2.0 * (0.32 - 0.16 * frost_f)
        back_rgb = back_rgb * (1.0 - tab_sheen[..., None]) + white * tab_sheen[..., None]
        back_rgb = back_rgb * (1.0 - bm_rim[..., None] * 0.76) + glass_rim_tint * (bm_rim[..., None] * 0.76)

        back_with_shadow = None
        if need_open_render:
            back_alpha_open = bm * np.clip(back_tab_a - 0.04 * t_back + bm_rim * 0.48, 0.0, 0.96)
            back_with_shadow = alpha_composite(glass_outer_shadow, np.concatenate([back_rgb, back_alpha_open[..., None]], axis=-1))

        back_closed_with_shadow = None
        if need_closed:
            # Keep back plate very sheer behind closed front pane so 0% stays truly crystal-clear tinted glass
            back_alpha_closed = bm * np.where(
                cm > 0.5,
                np.clip(back_tab_a * 0.16 + bm_rim * 0.24, 0.0, 0.62),
                np.clip(back_tab_a + bm_rim * 0.48, 0.0, 0.96),
            )
            back_closed_with_shadow = alpha_composite(glass_outer_shadow, np.concatenate([back_rgb, back_alpha_closed[..., None]], axis=-1))

        def _render_glass_flap(mask, rim_mask, y_curve, y_min_frac, a_top, a_bot):
            # Slice computation strictly to the active vertical band of the flap (~35-62% fewer pixels!)
            y_start = fy0 + y_min_frac * fh
            r0 = max(0, int(y_start) - 10)
            r1 = min(512, int(fy1) + 12)
            yy = yy_s[r0:r1, :]
            xx = xx_s[r0:r1, :]
            m_sl = mask[r0:r1, :]
            rm_sl = rim_mask[r0:r1, :]

            t_v = np.clip((yy - y_start) / max(1.0, (fy1 - y_start)), 0.0, 1.0)
            t_h = np.clip((xx - fx0) / fw, 0.0, 1.0)

            rgb = vertical_gradient_3(color.front_top, color.front_mid, color.front_bottom, np.clip(t_v * 0.90 + t_h * 0.10, 0.0, 1.0))
            rgb *= (1.0 - frost_lift)
            rgb += white * frost_lift

            # Silky crystal reflection sweep (crisp at 0%, wide velvety satin glow at 100%, 0% grain)
            diag = np.clip(1.0 - (t_h * 0.95 + t_v * 1.15), 0.0, 1.0) ** (1.2 + 1.3 * frost_f)
            ribbon = np.exp(-(((t_h * 0.72 + t_v * 0.55) - 0.38) / (0.06 + 0.18 * frost_f)) ** 2) * (0.34 - 0.18 * frost_f)
            satin = np.exp(-(((t_v - 0.30) / 0.44) ** 2)) * (0.14 * frost_f)
            sheen = np.clip(diag * (0.34 - 0.12 * frost_f) + ribbon + satin, 0.0, 0.46)
            rgb += (white - rgb) * sheen[..., None]

            # Razor-sharp luminous top bevel along the curved Fluent contour
            dy_top = yy - y_curve[None, :]
            top_bevel = np.exp(-((dy_top - 2.0) / 2.3) ** 2) * 0.94
            rgb += (glass_rim_tint - rgb) * top_bevel[..., None]

            # Clean Liquid Glass edge rim around all 4 rounded sides
            rgb += (glass_rim_tint - rgb) * (rm_sl[..., None] * 0.80)

            # Subtle internal glass light bounce along the rounded bottom edge
            dy_bot = fy1 - yy
            bot_glow = np.exp(-((dy_bot - 8.5) / 4.2) ** 2) * (0.28 - 0.06 * frost_f)
            rgb += (glass_rim_tint - rgb) * bot_glow[..., None]

            body_a = a_top + (a_bot - a_top) * t_v
            alpha = m_sl * np.clip(body_a + top_bevel * 0.58 + rm_sl * 0.50 + sheen * 0.15, 0.0, 0.96)

            full = np.zeros((512, 512, 4), dtype=np.float32)
            full[r0:r1, :, :3] = rgb
            full[r0:r1, :, 3] = alpha
            return full

        if need_closed:
            closed_glass_flap = _render_glass_flap(cm, cm_rim, cy_s, 0.148, front_top_a, front_bot_a)
            c_sh = csh.copy()
            c_sh[..., 3] *= (0.18 + 0.28 * frost_f) * bm * (1.0 - cm)
            closed_512 = rgba_float_to_pil(alpha_composite(alpha_composite(back_closed_with_shadow, c_sh), closed_glass_flap))
            save_multires_ico(closed_512, ico_path)

        if need_open_render:
            y_in0 = fy0 + 0.178 * fh
            y_in1 = fy1 - 0.06 * fh
            t_in = np.clip((yy_s - y_in0) / max(1.0, (y_in1 - y_in0)), 0.0, 1.0)
            inner_rgb = vertical_gradient_2(color.inner_top, color.inner_bottom, t_in) * (0.60 - 0.24 * frost_f) + white * (0.40 + 0.24 * frost_f)
            inner_rgb = inner_rgb * (1.0 - im_rim[..., None] * 0.55) + white * (im_rim[..., None] * 0.55)
            inner_alpha = im * np.clip((0.12 + 0.24 * frost_f) + im_rim * 0.34, 0.0, 0.62)
            open_back_512 = rgba_float_to_pil(alpha_composite(back_with_shadow, np.concatenate([inner_rgb, inner_alpha[..., None]], axis=-1)))

            open_glass_flap = _render_glass_flap(om, om_rim, oy_s, 0.532, max(0.18, front_top_a - 0.02), front_bot_a)
            o_sh = opsh.copy()
            o_sh[..., 3] *= (0.18 + 0.26 * frost_f) * bm * (1.0 - om)
            open_front_512 = rgba_float_to_pil(alpha_composite(o_sh, open_glass_flap))

            _save_png_atomic(open_back_512, back_png, compress_level=1)
            _save_png_atomic(open_front_512, front_png, compress_level=1)
            cached_back, cached_front = open_back_512, open_front_512
            LAYER_LRU.put(layer_key, (cached_back, cached_front))

    if need_open_layers and cached_back is None and open_files_exist:
        _, ImgMod, _, _ = _ensure_img_libs()
        with ImgMod.open(back_png) as b_im:
            cached_back = b_im.convert("RGBA")
        with ImgMod.open(front_png) as f_im:
            cached_front = f_im.convert("RGBA")
        LAYER_LRU.put(layer_key, (cached_back, cached_front))

    return ico_path, cached_back, cached_front


def ensure_color_assets(
    color: FolderColor,
    glass: bool = False,
    glass_transparency: int = DEFAULT_GLASS_TRANSPARENCY,
    glass_blur: int = DEFAULT_GLASS_BLUR,
    need_open_layers: bool = True,
    need_closed_ico: bool = True,
) -> Path:
    """
    Ensure closed .ico and/or 512x512 open PNG layers exist for `color` (solid or
    silky 9-level glass). Only renders the exact layers needed by the caller!
    """
    ico_path, _, _ = ensure_color_assets_with_layers(
        color,
        glass=glass,
        glass_transparency=glass_transparency,
        glass_blur=glass_blur,
        need_open_layers=need_open_layers,
        need_closed_ico=need_closed_ico,
    )
    return ico_path


def generate_all() -> None:
    _ensure_img_libs()
    ICONS_DIR.mkdir(parents=True, exist_ok=True)
    ASSETS_DIR.mkdir(parents=True, exist_ok=True)

    print("Precomputing 2048x2048 Fluent vector masks and shared shadows...", flush=True)
    back_mask = rasterize_polygon_mask(build_back_plate_polygon())
    inner_mask = rasterize_polygon_mask(build_inner_cavity_polygon())
    closed_poly, closed_y_curve = build_front_flap_polygon(0.232, 0.148)
    closed_mask = rasterize_polygon_mask(closed_poly)
    open_poly, open_y_curve = build_front_flap_polygon(0.600, 0.532)
    open_mask = rasterize_polygon_mask(open_poly)

    outer_shadow = make_soft_shadow(back_mask, offset_y=26.0, blur_radius=34.0, opacity=0.28)
    closed_seam_shadow = make_soft_shadow(closed_mask, offset_y=-10.0, blur_radius=24.0, opacity=0.22)
    open_seam_shadow = make_soft_shadow(open_mask, offset_y=-10.0, blur_radius=24.0, opacity=0.22)

    yy, xx = np.mgrid[0:CANVAS, 0:CANVAS].astype(np.float32)

    for color in PALETTE:
        print(f"Rendering {color.name} ({color.slug})...", flush=True)
        closed_512, open_back_512, open_front_512 = render_folder_family(
            color,
            back_mask,
            inner_mask,
            closed_mask,
            closed_y_curve,
            open_mask,
            open_y_curve,
            outer_shadow,
            closed_seam_shadow,
            open_seam_shadow,
            yy,
            xx,
        )
        closed_512.save(ASSETS_DIR / f"{color.slug}_closed.png")
        open_back_512.save(ASSETS_DIR / f"{color.slug}_back.png")
        open_front_512.save(ASSETS_DIR / f"{color.slug}_front.png")
        save_multires_ico(closed_512, ICONS_DIR / f"{color.name}.ico")

    print("Generating showcase contact sheets...", flush=True)
    render_preview_sheets()
    print(f"Done! Generated {len(PALETTE)} high-res folder icon sets.", flush=True)


if __name__ == "__main__":
    generate_all()
