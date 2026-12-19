"""
Windows 11 Fluent Folder Icon Color Palette (15 Colors).

The first 9 colors are precision-sampled from Microsoft's Windows 11 / OneDrive
Fluent colored folder icons, followed by 6 complementary Fluent shades.
"""

import colorsys
import re
from dataclasses import dataclass
from typing import Dict, List, Tuple

RGB = Tuple[int, int, int]


@dataclass(frozen=True)
class FolderColor:
    name: str
    slug: str
    tab_top: RGB       # Upper back plate / tab top
    tab_bottom: RGB    # Lower back plate shadow
    inner_top: RGB     # Open-folder interior cavity top
    inner_bottom: RGB  # Open-folder interior cavity bottom
    front_top: RGB     # Front flap top gradient stop
    front_mid: RGB     # Front flap middle gradient stop
    front_bottom: RGB  # Front flap bottom gradient stop
    highlight: RGB     # Top specular bevel highlight along front flap edge
    bottom_lip: RGB    # Subtle darker rounded bottom rim for 3D Fluent depth
    accent_hex: str    # Representative swatch color for UI


PALETTE: List[FolderColor] = [
    # --- 9 Core Colors Matching Your Screenshots ---
    FolderColor(
        name="Purple",
        slug="purple",
        tab_top=(134, 88, 196),
        tab_bottom=(104, 62, 164),
        inner_top=(219, 186, 248),
        inner_bottom=(196, 152, 238),
        front_top=(189, 122, 228),
        front_mid=(165, 105, 215),
        front_bottom=(140, 84, 204),
        highlight=(232, 192, 252),
        bottom_lip=(113, 62, 178),
        accent_hex="#A569D7",
    ),
    FolderColor(
        name="Green",
        slug="green",
        tab_top=(91, 194, 107),
        tab_bottom=(66, 162, 84),
        inner_top=(198, 239, 196),
        inner_bottom=(168, 224, 168),
        front_top=(171, 227, 166),
        front_mid=(138, 209, 142),
        front_bottom=(106, 193, 121),
        highlight=(216, 248, 212),
        bottom_lip=(80, 166, 98),
        accent_hex="#7CD088",
    ),
    FolderColor(
        name="Pink",
        slug="pink",
        tab_top=(245, 128, 118),
        tab_bottom=(222, 98, 92),
        inner_top=(255, 221, 216),
        inner_bottom=(255, 198, 192),
        front_top=(255, 193, 183),
        front_mid=(255, 172, 166),
        front_bottom=(252, 148, 148),
        highlight=(255, 228, 222),
        bottom_lip=(228, 116, 118),
        accent_hex="#FFABA5",
    ),
    FolderColor(
        name="Red",
        slug="red",
        tab_top=(214, 47, 31),
        tab_bottom=(176, 30, 22),
        inner_top=(252, 168, 154),
        inner_bottom=(242, 132, 118),
        front_top=(248, 90, 62),
        front_mid=(232, 68, 52),
        front_bottom=(214, 46, 42),
        highlight=(255, 156, 136),
        bottom_lip=(178, 30, 30),
        accent_hex="#E84434",
    ),
    FolderColor(
        name="Light Blue",
        slug="light_blue",
        tab_top=(114, 179, 235),
        tab_bottom=(82, 148, 212),
        inner_top=(202, 234, 255),
        inner_bottom=(174, 218, 252),
        front_top=(154, 215, 252),
        front_mid=(134, 200, 248),
        front_bottom=(112, 184, 240),
        highlight=(208, 238, 255),
        bottom_lip=(82, 154, 218),
        accent_hex="#86C8F8",
    ),
    FolderColor(
        name="Orange",
        slug="orange",
        tab_top=(229, 96, 0),
        tab_bottom=(192, 74, 0),
        inner_top=(255, 196, 132),
        inner_bottom=(252, 166, 88),
        front_top=(250, 136, 26),
        front_mid=(238, 112, 14),
        front_bottom=(224, 88, 4),
        highlight=(255, 186, 104),
        bottom_lip=(190, 68, 0),
        accent_hex="#EE700E",
    ),
    FolderColor(
        name="Teal",
        slug="teal",
        tab_top=(93, 198, 201),
        tab_bottom=(66, 164, 168),
        inner_top=(198, 244, 242),
        inner_bottom=(166, 230, 228),
        front_top=(142, 228, 220),
        front_mid=(120, 207, 204),
        front_bottom=(98, 186, 188),
        highlight=(198, 248, 244),
        bottom_lip=(72, 158, 162),
        accent_hex="#78CFCC",
    ),
    FolderColor(
        name="Grey",
        slug="grey",
        tab_top=(150, 163, 167),
        tab_bottom=(120, 132, 138),
        inner_top=(220, 225, 228),
        inner_bottom=(200, 208, 212),
        front_top=(198, 202, 204),
        front_mid=(184, 192, 196),
        front_bottom=(170, 182, 188),
        highlight=(228, 232, 234),
        bottom_lip=(140, 152, 158),
        accent_hex="#B8C0C4",
    ),
    FolderColor(
        name="Yellow",
        slug="yellow",
        tab_top=(250, 186, 24),
        tab_bottom=(222, 152, 10),
        inner_top=(254, 230, 166),
        inner_bottom=(250, 214, 128),
        front_top=(255, 228, 142),
        front_mid=(255, 218, 114),
        front_bottom=(252, 204, 78),
        highlight=(255, 244, 196),
        bottom_lip=(226, 166, 28),
        accent_hex="#FFDA72",
    ),
    # --- 6 Expanded Fluent Colors ---
    FolderColor(
        name="Dark Blue",
        slug="dark_blue",
        tab_top=(32, 102, 196),
        tab_bottom=(20, 74, 154),
        inner_top=(146, 196, 248),
        inner_bottom=(112, 168, 236),
        front_top=(68, 146, 240),
        front_mid=(48, 122, 222),
        front_bottom=(30, 98, 198),
        highlight=(142, 198, 255),
        bottom_lip=(20, 74, 164),
        accent_hex="#307ADE",
    ),
    FolderColor(
        name="Indigo",
        slug="indigo",
        tab_top=(76, 82, 192),
        tab_bottom=(54, 58, 152),
        inner_top=(178, 182, 246),
        inner_bottom=(148, 154, 234),
        front_top=(118, 126, 234),
        front_mid=(96, 102, 216),
        front_bottom=(76, 80, 196),
        highlight=(178, 184, 252),
        bottom_lip=(56, 60, 162),
        accent_hex="#6066D8",
    ),
    FolderColor(
        name="Magenta",
        slug="magenta",
        tab_top=(196, 46, 128),
        tab_bottom=(158, 28, 100),
        inner_top=(248, 174, 214),
        inner_bottom=(238, 138, 194),
        front_top=(238, 96, 172),
        front_mid=(222, 70, 152),
        front_bottom=(198, 46, 130),
        highlight=(255, 168, 216),
        bottom_lip=(162, 30, 104),
        accent_hex="#DE4698",
    ),
    FolderColor(
        name="Dark Green",
        slug="dark_green",
        tab_top=(26, 126, 76),
        tab_bottom=(16, 94, 56),
        inner_top=(148, 214, 176),
        inner_bottom=(112, 192, 148),
        front_top=(58, 168, 108),
        front_mid=(42, 146, 90),
        front_bottom=(26, 122, 72),
        highlight=(136, 216, 170),
        bottom_lip=(16, 94, 54),
        accent_hex="#2A925A",
    ),
    FolderColor(
        name="Brown",
        slug="brown",
        tab_top=(148, 94, 58),
        tab_bottom=(114, 68, 40),
        inner_top=(222, 186, 160),
        inner_bottom=(202, 158, 128),
        front_top=(192, 134, 92),
        front_mid=(170, 114, 74),
        front_bottom=(148, 94, 56),
        highlight=(228, 186, 154),
        bottom_lip=(116, 70, 40),
        accent_hex="#AA724A",
    ),
    FolderColor(
        name="Charcoal",
        slug="charcoal",
        tab_top=(64, 70, 78),
        tab_bottom=(44, 48, 56),
        inner_top=(138, 144, 154),
        inner_bottom=(110, 118, 128),
        front_top=(102, 110, 120),
        front_mid=(84, 90, 100),
        front_bottom=(66, 72, 80),
        highlight=(150, 158, 168),
        bottom_lip=(44, 48, 56),
        accent_hex="#545A64",
    ),
]

COLORS_BY_SLUG: Dict[str, FolderColor] = {c.slug: c for c in PALETTE}
COLORS_BY_NAME: Dict[str, FolderColor] = {c.name.lower(): c for c in PALETTE}
_HEX_RE = re.compile(r"^(?:#|custom_)?([0-9a-fA-F]{6})$")


def _clamp_rgb(r: float, g: float, b: float) -> RGB:
    return (
        max(0, min(255, int(round(r * 255.0)))),
        max(0, min(255, int(round(g * 255.0)))),
        max(0, min(255, int(round(b * 255.0)))),
    )


def _hsv_to_rgb255(h: float, s: float, v: float) -> RGB:
    r, g, b = colorsys.hsv_to_rgb(h % 1.0, max(0.0, min(1.0, s)), max(0.0, min(1.0, v)))
    return _clamp_rgb(r, g, b)


def is_custom_hex_key(key: str) -> bool:
    return bool(_HEX_RE.match(key.strip()))


def normalize_hex(key: str) -> str:
    m = _HEX_RE.match(key.strip())
    if not m:
        raise ValueError(f"Invalid hex color: {key!r}")
    return f"#{m.group(1).upper()}"


def make_custom_color(hex_key: str) -> FolderColor:
    """Derive an authentic Windows 11 Fluent 7-stop folder shade family from any #RRGGBB."""
    hex_str = normalize_hex(hex_key)
    hex6 = hex_str[1:]
    r = int(hex6[0:2], 16) / 255.0
    g = int(hex6[2:4], 16) / 255.0
    b = int(hex6[4:6], 16) / 255.0
    h, s, v = colorsys.rgb_to_hsv(r, g, b)

    # Derive harmonious Fluent stops preserving the user's exact mid-tone hue/color
    front_mid = (int(hex6[0:2], 16), int(hex6[2:4], 16), int(hex6[4:6], 16))
    front_top = _hsv_to_rgb255(h, s * 0.88, min(1.0, v * 1.11 + 0.04))
    front_bottom = _hsv_to_rgb255(h, min(1.0, s * 1.08), max(0.08, v * 0.87))

    tab_top = _hsv_to_rgb255(h, min(1.0, s * 1.10), max(0.06, v * 0.82))
    tab_bottom = _hsv_to_rgb255(h, min(1.0, s * 1.14), max(0.04, v * 0.66))

    # Bright recessed interior cavity (harmonized pastel tint for open thumbnails)
    inner_top = _hsv_to_rgb255(h, s * 0.38, min(1.0, max(0.55, v * 0.50 + 0.50)))
    inner_bottom = _hsv_to_rgb255(h, s * 0.50, min(0.98, max(0.45, v * 0.55 + 0.38)))

    # Crisp specular top highlight bevel & darker 3D bottom lip
    highlight = _hsv_to_rgb255(h, s * 0.42, min(1.0, max(0.62, v * 0.45 + 0.55)))
    bottom_lip = _hsv_to_rgb255(h, min(1.0, s * 1.15), max(0.04, v * 0.70))

    return FolderColor(
        name=hex_str,
        slug=f"custom_{hex6.lower()}",
        tab_top=tab_top,
        tab_bottom=tab_bottom,
        inner_top=inner_top,
        inner_bottom=inner_bottom,
        front_top=front_top,
        front_mid=front_mid,
        front_bottom=front_bottom,
        highlight=highlight,
        bottom_lip=bottom_lip,
        accent_hex=hex_str,
    )


def get_color(key: str) -> FolderColor:
    raw = key.strip()
    k = raw.lower().replace("-", "_").replace(" ", "_")
    if k in COLORS_BY_SLUG:
        return COLORS_BY_SLUG[k]
    k_name = raw.lower()
    if k_name in COLORS_BY_NAME:
        return COLORS_BY_NAME[k_name]
    if is_custom_hex_key(raw):
        return make_custom_color(raw)
    raise KeyError(f"Unknown folder color: {key!r}")
