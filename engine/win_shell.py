"""
Windows 11 Shell Integration Helpers (Pure Python + Win32 ctypes) — v2.4.0.

Provides:
  1. Real Windows file thumbnail & icon extraction via COM IShellItemImageFactory
     with OneDrive / Files-On-Demand cloud placeholder safety (zero forced hydration).
  2. Official folder icon application via SHGetSetFolderCustomSettings + desktop.ini.
  3. Immediate Explorer refresh via SHChangeNotify.
  4. Folder reset (restores native Windows yellow dynamic folder).
"""

from __future__ import annotations

import ctypes
import ctypes.wintypes as wt
import os
from pathlib import Path
from typing import TYPE_CHECKING, List, Optional, Sequence, Set

if TYPE_CHECKING:
    from PIL import Image

# --- Win32 Constants ---
COINIT_APARTMENTTHREADED = 0x2

SIIGBF_RESIZETOFIT = 0x00000000
SIIGBF_BIGGERSIZEOK = 0x00000001
SIIGBF_MEMORYONLY = 0x00000002
SIIGBF_ICONONLY = 0x00000004
SIIGBF_THUMBNAILONLY = 0x00000008
SIIGBF_INCACHEONLY = 0x00000010

DIB_RGB_COLORS = 0
BI_RGB = 0

FILE_ATTRIBUTE_READONLY = 0x01
FILE_ATTRIBUTE_HIDDEN = 0x02
FILE_ATTRIBUTE_SYSTEM = 0x04
FILE_ATTRIBUTE_NORMAL = 0x80
FILE_ATTRIBUTE_OFFLINE = 0x00001000
FILE_ATTRIBUTE_RECALL_ON_OPEN = 0x00040000
FILE_ATTRIBUTE_RECALL_ON_DATA_ACCESS = 0x00400000
FILE_ATTRIBUTE_PINNED = 0x00080000
FILE_ATTRIBUTE_UNPINNED = 0x00100000
INVALID_FILE_ATTRIBUTES = 0xFFFFFFFF

CLOUD_PLACEHOLDER_MASK = (
    FILE_ATTRIBUTE_OFFLINE
    | FILE_ATTRIBUTE_RECALL_ON_OPEN
    | FILE_ATTRIBUTE_RECALL_ON_DATA_ACCESS
)

SHCNE_ATTRIBUTES = 0x00000800
SHCNE_UPDATEDIR = 0x00001000
SHCNE_UPDATEITEM = 0x00002000
SHCNF_PATHW = 0x0005
SHCNF_FLUSH = 0x1000
SHCNF_FLUSHNOWAIT = 0x2000

FCS_FORCEWRITE = 0x00000002
FCSM_ICONFILE = 0x00000010


class GUID(ctypes.Structure):
    _fields_ = [
        ("Data1", wt.DWORD),
        ("Data2", wt.WORD),
        ("Data3", wt.WORD),
        ("Data4", ctypes.c_ubyte * 8),
    ]

    @classmethod
    def from_string(cls, s: str) -> "GUID":
        import uuid
        u = uuid.UUID(s)
        data4 = (ctypes.c_ubyte * 8)(*u.bytes[8:])
        return cls(u.time_low, u.time_mid, u.time_hi_version, data4)


IID_IShellItemImageFactory = GUID.from_string("{BCC18B79-BA16-442F-80C4-8A59C30C463B}")


class SIZE(ctypes.Structure):
    _fields_ = [("cx", wt.LONG), ("cy", wt.LONG)]


class BITMAP(ctypes.Structure):
    _fields_ = [
        ("bmType", wt.LONG),
        ("bmWidth", wt.LONG),
        ("bmHeight", wt.LONG),
        ("bmWidthBytes", wt.LONG),
        ("bmPlanes", wt.WORD),
        ("bmBitsPixel", wt.WORD),
        ("bmBits", ctypes.c_void_p),
    ]


class BITMAPINFOHEADER(ctypes.Structure):
    _fields_ = [
        ("biSize", wt.DWORD),
        ("biWidth", wt.LONG),
        ("biHeight", wt.LONG),
        ("biPlanes", wt.WORD),
        ("biBitCount", wt.WORD),
        ("biCompression", wt.DWORD),
        ("biSizeImage", wt.DWORD),
        ("biXPelsPerMeter", wt.LONG),
        ("biYPelsPerMeter", wt.LONG),
        ("biClrUsed", wt.DWORD),
        ("biClrImportant", wt.DWORD),
    ]


class SHFOLDERCUSTOMSETTINGS(ctypes.Structure):
    _fields_ = [
        ("dwSize", wt.DWORD),
        ("dwMask", wt.DWORD),
        ("pvid", ctypes.c_void_p),
        ("pszWebViewTemplate", wt.LPWSTR),
        ("cchWebViewTemplate", wt.DWORD),
        ("pszWebViewTemplateVersion", wt.LPWSTR),
        ("pszInfoTip", wt.LPWSTR),
        ("cchInfoTip", wt.DWORD),
        ("pclsid", ctypes.c_void_p),
        ("dwFlags", wt.DWORD),
        ("pszIconFile", wt.LPWSTR),
        ("cchIconFile", wt.DWORD),
        ("iIconIndex", ctypes.c_int),
        ("pszLogo", wt.LPWSTR),
        ("cchLogo", wt.DWORD),
    ]


# --- DLL Bindings ---
ole32 = ctypes.windll.ole32
shell32 = ctypes.windll.shell32
gdi32 = ctypes.windll.gdi32
user32 = ctypes.windll.user32
kernel32 = ctypes.windll.kernel32
shlwapi = ctypes.windll.shlwapi

shell32.SHCreateItemFromParsingName.argtypes = [
    wt.LPCWSTR,
    ctypes.c_void_p,
    ctypes.POINTER(GUID),
    ctypes.POINTER(ctypes.c_void_p),
]
shell32.SHCreateItemFromParsingName.restype = ctypes.c_long

shell32.SHGetSetFolderCustomSettings.argtypes = [
    ctypes.POINTER(SHFOLDERCUSTOMSETTINGS),
    wt.LPCWSTR,
    wt.DWORD,
]
shell32.SHGetSetFolderCustomSettings.restype = ctypes.c_long

shell32.SHChangeNotify.argtypes = [wt.LONG, wt.UINT, ctypes.c_void_p, ctypes.c_void_p]
shell32.SHChangeNotify.restype = None

gdi32.GetObjectW.argtypes = [wt.HGDIOBJ, ctypes.c_int, ctypes.c_void_p]
gdi32.GetObjectW.restype = ctypes.c_int

gdi32.GetDIBits.argtypes = [
    wt.HDC,
    wt.HBITMAP,
    wt.UINT,
    wt.UINT,
    ctypes.c_void_p,
    ctypes.POINTER(BITMAPINFOHEADER),
    wt.UINT,
]
gdi32.GetDIBits.restype = ctypes.c_int

gdi32.DeleteObject.argtypes = [wt.HGDIOBJ]
gdi32.DeleteObject.restype = wt.BOOL

user32.GetDC.argtypes = [wt.HWND]
user32.GetDC.restype = wt.HDC

user32.ReleaseDC.argtypes = [wt.HWND, wt.HDC]
user32.ReleaseDC.restype = ctypes.c_int

kernel32.GetFileAttributesW.argtypes = [wt.LPCWSTR]
kernel32.GetFileAttributesW.restype = wt.DWORD

kernel32.SetFileAttributesW.argtypes = [wt.LPCWSTR, wt.DWORD]
kernel32.SetFileAttributesW.restype = wt.BOOL

shlwapi.PathMakeSystemFolderW.argtypes = [wt.LPCWSTR]
shlwapi.PathMakeSystemFolderW.restype = wt.BOOL

shlwapi.PathUnmakeSystemFolderW.argtypes = [wt.LPCWSTR]
shlwapi.PathUnmakeSystemFolderW.restype = wt.BOOL


def _hbitmap_to_pil(hbm: wt.HBITMAP) -> Optional["Image.Image"]:
    """Convert a Win32 HBITMAP (32-bit BGRA) to a clean straight-alpha RGBA PIL Image."""
    import numpy as np
    from PIL import Image

    bm = BITMAP()
    if gdi32.GetObjectW(hbm, ctypes.sizeof(bm), ctypes.byref(bm)) == 0:
        return None
    w, h = int(bm.bmWidth), int(bm.bmHeight)
    if w <= 0 or h <= 0:
        return None

    bmi = BITMAPINFOHEADER()
    bmi.biSize = ctypes.sizeof(BITMAPINFOHEADER)
    bmi.biWidth = w
    bmi.biHeight = -h  # Top-down DIB
    bmi.biPlanes = 1
    bmi.biBitCount = 32
    bmi.biCompression = BI_RGB

    buf = (ctypes.c_ubyte * (w * h * 4))()
    hdc = user32.GetDC(None)
    try:
        rows = gdi32.GetDIBits(hdc, hbm, 0, h, buf, ctypes.byref(bmi), DIB_RGB_COLORS)
    finally:
        user32.ReleaseDC(None, hdc)

    if rows == 0:
        return None

    arr = np.frombuffer(buf, dtype=np.uint8).reshape((h, w, 4)).copy()
    # BGRA -> RGBA
    rgba = arr[:, :, [2, 1, 0, 3]]

    # Many shell thumbnail providers (e.g. JPEG/BMP/video) leave the alpha channel all 0
    if np.all(rgba[:, :, 3] == 0) and np.any(rgba[:, :, :3] > 0):
        rgba[:, :, 3] = 255
    else:
        # Un-premultiply if premultiplied (safe heuristic: if any RGB > alpha, it's already straight)
        alpha = rgba[:, :, 3]
        rgb = rgba[:, :, :3]
        has_partial = np.any((alpha > 0) & (alpha < 255))
        if has_partial and not np.any(rgb > alpha[:, :, None]):
            a_f = alpha.astype(np.float32) / 255.0
            safe_a = np.where(a_f > 1e-4, a_f, 1.0)[..., None]
            unpremul = np.clip(np.round(rgb.astype(np.float32) / safe_a), 0, 255).astype(np.uint8)
            rgba[:, :, :3] = np.where(alpha[:, :, None] > 0, unpremul, 0)

    return Image.fromarray(rgba, mode="RGBA")


def _trim_transparent_borders(img: "Image.Image") -> "Image.Image":
    """Crop away excess transparent margin around an extracted shell icon/thumbnail."""
    import numpy as np

    rgba = np.asarray(img)
    alpha = rgba[:, :, 3]
    ys, xs = np.where(alpha > 8)
    if len(xs) == 0 or len(ys) == 0:
        return img
    x0, x1 = int(xs.min()), int(xs.max()) + 1
    y0, y1 = int(ys.min()), int(ys.max()) + 1
    return img.crop((x0, y0, x1, y1))


def is_cloud_placeholder_attrs(attrs: int) -> bool:
    """
    Pure predicate: return True iff Win32 file attributes indicate an unhydrated
    cloud-only placeholder (OneDrive / iCloud / Dropbox Files-On-Demand).
    """
    if attrs == INVALID_FILE_ATTRIBUTES or attrs < 0:
        return False
    return bool(attrs & CLOUD_PLACEHOLDER_MASK)


def is_cloud_placeholder(path: str | Path) -> bool:
    """
    Query Win32 GetFileAttributesW (metadata-only, NEVER hydrates Files-On-Demand)
    and return True if `path` is an unhydrated cloud placeholder.
    """
    attrs = int(kernel32.GetFileAttributesW(str(path)))
    return is_cloud_placeholder_attrs(attrs)


def thumbnail_attempt_flags(cloud_safe: bool) -> List[int]:
    """
    Return the ordered IShellItemImageFactory::GetImage flag attempts.

    When `cloud_safe=True` (cloud placeholder):
      1. Try Windows' already-cached thumbnail ONLY (SIIGBF_INCACHEONLY) — zero download.
      2. Fall back to crisp file-type icon (SIIGBF_ICONONLY) — zero download.
      NEVER passes uncached SIIGBF_THUMBNAILONLY or bare SIIGBF_RESIZETOFIT.

    When `cloud_safe=False` (normal local file):
      Standard 3-attempt sequence (content thumbnail -> crisp file icon -> generic fit).
    """
    if cloud_safe:
        return [
            SIIGBF_THUMBNAILONLY | SIIGBF_INCACHEONLY | SIIGBF_BIGGERSIZEOK | SIIGBF_RESIZETOFIT,
            SIIGBF_ICONONLY | SIIGBF_BIGGERSIZEOK | SIIGBF_RESIZETOFIT,
        ]
    return [
        SIIGBF_THUMBNAILONLY | SIIGBF_BIGGERSIZEOK | SIIGBF_RESIZETOFIT,
        SIIGBF_ICONONLY | SIIGBF_BIGGERSIZEOK | SIIGBF_RESIZETOFIT,
        SIIGBF_RESIZETOFIT,
    ]


def get_shell_thumbnail(
    file_path: str | Path,
    size: int = 256,
    cloud_safe: Optional[bool] = None,
) -> Optional[Image.Image]:
    """
    Extract the real Windows 11 thumbnail (or crisp high-res file icon fallback)
    for any file using IShellItemImageFactory::GetImage.

    When `cloud_safe` is True (or auto-detected via `is_cloud_placeholder`),
    restricts shell queries to cached thumbnails + file-type icons so cloud-only
    files are NEVER downloaded/hydrated over the network.
    """
    abs_path = os.path.abspath(str(file_path))
    if not os.path.exists(abs_path):
        return None
    if cloud_safe is None:
        cloud_safe = is_cloud_placeholder(abs_path)

    hr_init = ole32.CoInitializeEx(None, COINIT_APARTMENTTHREADED)
    should_uninit = hr_init in (0, 1)  # S_OK or S_FALSE

    factory_ptr = ctypes.c_void_p()
    try:
        hr = shell32.SHCreateItemFromParsingName(
            abs_path,
            None,
            ctypes.byref(IID_IShellItemImageFactory),
            ctypes.byref(factory_ptr),
        )
        if hr != 0 or not factory_ptr.value:
            return None

        # Read COM vtable
        vtable = ctypes.cast(factory_ptr, ctypes.POINTER(ctypes.POINTER(ctypes.c_void_p))).contents
        release_fn = ctypes.WINFUNCTYPE(wt.ULONG, ctypes.c_void_p)(vtable[2])

        # On 64-bit Windows, SIZE (8 bytes) is passed in a single register as packed uint64 (cy<<32 | cx).
        if ctypes.sizeof(ctypes.c_void_p) == 8:
            get_image_fn = ctypes.WINFUNCTYPE(
                ctypes.c_long,
                ctypes.c_void_p,
                ctypes.c_uint64,
                ctypes.c_int,
                ctypes.POINTER(wt.HBITMAP),
            )(vtable[3])
            size_arg = (int(size) << 32) | (int(size) & 0xFFFFFFFF)
        else:
            get_image_fn = ctypes.WINFUNCTYPE(
                ctypes.c_long,
                ctypes.c_void_p,
                SIZE,
                ctypes.c_int,
                ctypes.POINTER(wt.HBITMAP),
            )(vtable[3])
            size_arg = SIZE(int(size), int(size))

        try:
            attempts = thumbnail_attempt_flags(bool(cloud_safe))
            for flags in attempts:
                hbm = wt.HBITMAP()
                hr_img = get_image_fn(factory_ptr, size_arg, flags, ctypes.byref(hbm))
                if hr_img == 0 and hbm.value:
                    try:
                        img = _hbitmap_to_pil(hbm)
                        if img is not None:
                            return _trim_transparent_borders(img)
                    finally:
                        gdi32.DeleteObject(hbm)
            return None
        finally:
            release_fn(factory_ptr)
    finally:
        if should_uninit:
            ole32.CoUninitialize()


def is_hidden_or_system(path: str | Path) -> bool:
    attrs = kernel32.GetFileAttributesW(str(path))
    if attrs == 0xFFFFFFFF:
        return False
    return bool(attrs & (FILE_ATTRIBUTE_HIDDEN | FILE_ATTRIBUTE_SYSTEM))


def coalesce_parent_dirs(folder_paths: Sequence[str | Path]) -> List[str]:
    """
    Deduplicate parent directories (case-insensitive on Windows) while preserving order,
    so Explorer receives ONE SHCNE_UPDATEDIR per unique parent at the end of a batch.
    """
    seen: Set[str] = set()
    parents: List[str] = []
    for f in folder_paths:
        abs_f = os.path.abspath(str(f))
        parent = os.path.dirname(abs_f)
        if not parent or parent == abs_f:
            continue
        norm_p = os.path.normcase(parent)
        if norm_p not in seen:
            seen.add(norm_p)
            parents.append(parent)
    return parents


def notify_parent_dirs(folder_paths: Sequence[str | Path]) -> int:
    """Fire ONE deduplicated SHCNE_UPDATEDIR per unique parent directory; returns count fired."""
    parents = coalesce_parent_dirs(folder_paths)
    for parent in parents:
        shell32.SHChangeNotify(SHCNE_UPDATEDIR, SHCNF_PATHW | SHCNF_FLUSH, parent, None)
    return len(parents)


def notify_explorer(folder_path: str | Path, notify_parent: bool = True) -> None:
    """Tell Windows File Explorer & Desktop to repaint the folder icon immediately."""
    abs_folder = os.path.abspath(str(folder_path))
    parent = os.path.dirname(abs_folder)
    shell32.SHChangeNotify(SHCNE_ATTRIBUTES, SHCNF_PATHW | SHCNF_FLUSHNOWAIT, abs_folder, None)
    item_flags = SHCNF_PATHW | (SHCNF_FLUSH if notify_parent else SHCNF_FLUSHNOWAIT)
    shell32.SHChangeNotify(SHCNE_UPDATEITEM, item_flags, abs_folder, None)
    if notify_parent and parent and parent != abs_folder:
        shell32.SHChangeNotify(SHCNE_UPDATEDIR, SHCNF_PATHW | SHCNF_FLUSHNOWAIT, parent, None)


def _has_non_icon_ini_settings(ini_path: Path) -> bool:
    """Return True if desktop.ini contains non-icon metadata (e.g. Windows special folders)."""
    if not ini_path.is_file():
        return False
    icon_keys = {"iconresource", "iconfile", "iconindex", "confirmfileop"}
    try:
        text, _ = _read_desktop_ini(ini_path)
    except OSError:
        return False
    in_shell_info = False
    for line in text.splitlines():
        s = line.strip()
        if not s or s.startswith((";", "#")):
            continue
        if s.startswith("[") and s.endswith("]"):
            in_shell_info = s.lower() == "[.shellclassinfo]"
            continue
        if in_shell_info and "=" in s:
            if s.split("=", 1)[0].strip().lower() in icon_keys:
                continue
        return True
    return False


def _finalize_desktop_ini(abs_folder: str, is_special_folder: bool) -> None:
    """
    For normal user folders, add ConfirmFileOp=0 and use FILE_ATTRIBUTE_HIDDEN only
    (without FILE_ATTRIBUTE_SYSTEM) so Windows renders the exact custom icon while
    NEVER popping up 'desktop.ini is a system file, are you sure you want to delete it?'.
    Windows special folders (Desktop/Documents/Pictures) keep their original +H +S flags.
    """
    ini_path = Path(abs_folder) / "desktop.ini"
    if not ini_path.is_file():
        return
    if is_special_folder:
        kernel32.SetFileAttributesW(str(ini_path), FILE_ATTRIBUTE_HIDDEN | FILE_ATTRIBUTE_SYSTEM)
        return

    try:
        kernel32.SetFileAttributesW(str(ini_path), FILE_ATTRIBUTE_NORMAL)
        text, enc = _read_desktop_ini(ini_path)
        lines = text.splitlines()
        has_confirm = any(
            ln.strip().lower().startswith("confirmfileop=") for ln in lines
        )
        if not has_confirm:
            out_lines: list[str] = []
            inserted = False
            for ln in lines:
                out_lines.append(ln)
                if not inserted and ln.strip().lower() == "[.shellclassinfo]":
                    out_lines.append("ConfirmFileOp=0")
                    inserted = True
            if not inserted:
                out_lines.append("[.ShellClassInfo]")
                out_lines.append("ConfirmFileOp=0")
            ini_path.write_bytes(("\r\n".join(out_lines) + "\r\n").encode(enc))
    except OSError:
        pass
    finally:
        # Hidden only (no SYSTEM bit): stays invisible by default, zero delete warning!
        kernel32.SetFileAttributesW(str(ini_path), FILE_ATTRIBUTE_HIDDEN)


def apply_folder_icon(
    folder_path: str | Path,
    ico_path: str | Path,
    icon_index: int = 0,
    notify_parent: bool = True,
) -> None:
    """
    Assign a custom .ico to a Windows folder using SHGetSetFolderCustomSettings
    (with desktop.ini fallback) and immediately notify Explorer.
    """
    abs_folder = os.path.abspath(str(folder_path))
    abs_ico = os.path.abspath(str(ico_path))
    if not os.path.isdir(abs_folder):
        raise FileNotFoundError(f"Folder not found: {abs_folder}")

    ini_path = Path(abs_folder) / "desktop.ini"
    is_special = _has_non_icon_ini_settings(ini_path)

    fcs = SHFOLDERCUSTOMSETTINGS()
    fcs.dwSize = ctypes.sizeof(SHFOLDERCUSTOMSETTINGS)
    fcs.dwMask = FCSM_ICONFILE
    fcs.pszIconFile = abs_ico
    fcs.cchIconFile = 0
    fcs.iIconIndex = int(icon_index)

    hr = shell32.SHGetSetFolderCustomSettings(ctypes.byref(fcs), abs_folder, FCS_FORCEWRITE)
    if hr != 0:
        # Clean manual desktop.ini fallback that PRESERVES existing special-folder metadata
        enc = "utf-16"
        lines: list[str] = []
        if ini_path.exists():
            kernel32.SetFileAttributesW(str(ini_path), FILE_ATTRIBUTE_NORMAL)
            try:
                existing_txt, enc = _read_desktop_ini(ini_path)
                lines = existing_txt.splitlines()
            except OSError:
                lines = []

        icon_line = f"IconResource={abs_ico},{icon_index}"
        out_lines: list[str] = []
        in_shell = False
        found_section = False
        wrote_icon = False
        for ln in lines:
            s = ln.strip()
            if s.startswith("[") and s.endswith("]"):
                if in_shell and not wrote_icon:
                    out_lines.append(icon_line)
                    wrote_icon = True
                in_shell = s.lower() == "[.shellclassinfo]"
                if in_shell:
                    found_section = True
                out_lines.append(ln)
            elif in_shell and "=" in s and s.split("=", 1)[0].strip().lower() in ("iconresource", "iconfile", "iconindex"):
                if not wrote_icon:
                    out_lines.append(icon_line)
                    wrote_icon = True
            else:
                out_lines.append(ln)

        if in_shell and not wrote_icon:
            out_lines.append(icon_line)
        elif not found_section:
            out_lines.append("[.ShellClassInfo]")
            out_lines.append(icon_line)

        ini_path.write_bytes(("\r\n".join(out_lines) + "\r\n").encode(enc))
        shlwapi.PathMakeSystemFolderW(abs_folder)

    _finalize_desktop_ini(abs_folder, is_special)
    notify_explorer(abs_folder, notify_parent=notify_parent)


def _read_desktop_ini(ini_path: Path) -> tuple[str, str]:
    """Read desktop.ini preserving its original encoding (utf-16 / utf-8-sig / cp1252)."""
    raw = ini_path.read_bytes()
    if raw.startswith((b"\xff\xfe", b"\xfe\xff")):
        return raw.decode("utf-16", errors="replace"), "utf-16"
    if raw.startswith(b"\xef\xbb\xbf"):
        return raw.decode("utf-8-sig", errors="replace"), "utf-8-sig"
    try:
        return raw.decode("utf-8"), "utf-8"
    except UnicodeDecodeError:
        return raw.decode("cp1252", errors="replace"), "cp1252"


def reset_folder_icon(folder_path: str | Path, notify_parent: bool = True) -> None:
    """
    Safely remove ONLY our custom folder icon keys from desktop.ini.
    Preserves Windows special-folder metadata (LocalizedResourceName, FolderType,
    ViewState, etc.) on folders like Desktop, Documents, Pictures, or Downloads.
    Deletes desktop.ini only if no other meaningful settings remain.
    """
    abs_folder = os.path.abspath(str(folder_path))
    ini_path = Path(abs_folder) / "desktop.ini"
    icon_keys = {"iconresource", "iconfile", "iconindex", "confirmfileop"}

    if ini_path.exists():
        kernel32.SetFileAttributesW(str(ini_path), FILE_ATTRIBUTE_NORMAL)
        try:
            text, enc = _read_desktop_ini(ini_path)
        except OSError:
            text, enc = "", "utf-16"

        # Group lines by section and strip icon keys from [.ShellClassInfo]
        sections: list[tuple[Optional[str], list[str]]] = []
        cur_header: Optional[str] = None
        cur_lines: list[str] = []
        in_shell_info = False

        for line in text.splitlines():
            s = line.strip()
            if s.startswith("[") and s.endswith("]"):
                if cur_header is not None or cur_lines:
                    sections.append((cur_header, cur_lines))
                cur_header = line
                cur_lines = []
                in_shell_info = s.lower() == "[.shellclassinfo]"
            else:
                if in_shell_info and "=" in s:
                    k = s.split("=", 1)[0].strip().lower()
                    if k in icon_keys:
                        continue
                cur_lines.append(line)
        if cur_header is not None or cur_lines:
            sections.append((cur_header, cur_lines))

        kept_blocks: list[str] = []
        has_other_settings = False
        for hdr, lines in sections:
            meaningful = [ln for ln in lines if ln.strip() and not ln.strip().startswith((";", "#"))]
            if meaningful:
                has_other_settings = True
                if hdr is not None:
                    kept_blocks.append(hdr)
                kept_blocks.extend(lines)

        if has_other_settings:
            new_text = "\r\n".join(kept_blocks) + "\r\n"
            try:
                ini_path.write_bytes(new_text.encode(enc))
                kernel32.SetFileAttributesW(str(ini_path), FILE_ATTRIBUTE_HIDDEN | FILE_ATTRIBUTE_SYSTEM)
            except OSError:
                pass
        else:
            try:
                ini_path.unlink()
            except OSError:
                pass
            shlwapi.PathUnmakeSystemFolderW(abs_folder)
    else:
        shlwapi.PathUnmakeSystemFolderW(abs_folder)

    notify_explorer(abs_folder, notify_parent=notify_parent)
