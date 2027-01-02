"""
Build Script for FluentDynamicFolderIcons_Setup.exe (Standalone Zero-Prerequisite Installer).

Stages:
  1. Hermetically isolated portable Python 3.10 + Pillow + NumPy (+ numpy.libs) runtime
     using python310._pth (zero conflict with any system Python on target PCs).
  2. Runs an isolated smoke test (empty PATH, -I) proving the portable runtime works standalone.
  3. Compiles Uninstall.exe and bundles the clean app payload into payload.zip.
  4. Compiles FluentDynamicFolderIcons_Setup.exe embedding payload.zip as a managed resource.
"""

import os
import shutil
import subprocess
import sys
import tempfile
import zipfile
from pathlib import Path

SRC_DIR = Path(__file__).resolve().parent
OUT_DIR = SRC_DIR.parent
APP_ROOT = OUT_DIR.parent

CSC_EXE = Path(r"C:\Windows\Microsoft.NET\Framework64\v4.0.30319\csc.exe")
WPF_DIR = Path(r"C:\Windows\Microsoft.NET\Framework64\v4.0.30319\WPF")
ICON_PATH = APP_ROOT / "icons" / "Purple.ico"
OUT_EXE = OUT_DIR / "FolderColor_Setup.exe"

PY_ROOT = Path(sys.executable).resolve().parent
import PIL
import numpy

PIL_DIR = Path(PIL.__file__).resolve().parent
NP_DIR = Path(numpy.__file__).resolve().parent
SITE_PACKAGES = PIL_DIR.parent
NP_LIBS_DIR = SITE_PACKAGES / "numpy.libs"

SKIP_LIB_DIRS = {
    "__pycache__",
    "site-packages",
    "test",
    "tests",
    "tkinter",
    "idlelib",
    "turtledemo",
    "ensurepip",
    "lib2to3",
    "pydoc_data",
    "venv",
    "xmlrpc",
    "curses",
    "dbm",
    "sqlite3",
    "wsgiref",
    "msilib",
}

SKIP_DLL_PREFIXES = (
    "tk",
    "tcl",
    "_tkinter",
    "sqlite",
    "_sqlite",
    "_test",
    "libcrypto",
    "libssl",
    "_ssl",
    "_bz2",
    "_lzma",
    "pyexpat",
    "winsound",
)

SKIP_NP_DIRS = {"__pycache__", "tests", "testing", "f2py", "distutils", "doc", "typing"}


def copy_filtered(src: Path, dst: Path, skip_dirs: set[str], skip_ext: tuple[str, ...] = (".pyc", ".pyo", ".pdb", ".lib", ".a", ".h", ".c", ".pxd")):
    for root, dirs, files in os.walk(src):
        dirs[:] = [d for d in dirs if d.lower() not in skip_dirs]
        rel = Path(root).relative_to(src)
        target_dir = dst / rel
        target_dir.mkdir(parents=True, exist_ok=True)
        for fname in files:
            low = fname.lower()
            if any(low.endswith(ext) for ext in skip_ext):
                continue
            shutil.copy2(Path(root) / fname, target_dir / fname)


def stage_portable_runtime(stage_root: Path) -> Path:
    rt = stage_root / "runtime"
    rt.mkdir(parents=True, exist_ok=True)

    # 1. Core Python binaries & CRT DLLs
    for name in ("python.exe", "pythonw.exe", "python3.dll", "python310.dll", "vcruntime140.dll", "vcruntime140_1.dll"):
        src = PY_ROOT / name
        if src.exists():
            shutil.copy2(src, rt / name)

    # 2. Filtered DLLs (.pyd / .dll needed by stdlib, ctypes, PIL, numpy)
    dlls_dst = rt / "DLLs"
    dlls_dst.mkdir(parents=True, exist_ok=True)
    for f in (PY_ROOT / "DLLs").iterdir():
        if not f.is_file():
            continue
        low = f.name.lower()
        if not low.endswith((".pyd", ".dll")):
            continue
        if any(low.startswith(pref) for pref in SKIP_DLL_PREFIXES):
            continue
        shutil.copy2(f, dlls_dst / f.name)

    # 3. Filtered Python stdlib
    copy_filtered(PY_ROOT / "Lib", rt / "Lib", SKIP_LIB_DIRS)

    # 4. site-packages: PIL + trimmed numpy + numpy.libs
    sp_dst = rt / "Lib" / "site-packages"
    sp_dst.mkdir(parents=True, exist_ok=True)
    copy_filtered(PIL_DIR, sp_dst / "PIL", {"__pycache__", "tests"})
    copy_filtered(NP_DIR, sp_dst / "numpy", SKIP_NP_DIRS)
    if NP_LIBS_DIR.exists():
        copy_filtered(NP_LIBS_DIR, sp_dst / "numpy.libs", {"__pycache__"}, skip_ext=(".pyc", ".pyo"))

    # 5. Hermetic isolation via python310._pth (ignores any host system Python / PYTHONPATH!)
    pth_content = "\r\n".join([
        ".",
        "DLLs",
        "Lib",
        "Lib\\site-packages",
        "import site",
    ]) + "\r\n"
    (rt / "python310._pth").write_text(pth_content, encoding="ascii")
    return rt


def stage_app_payload(stage_root: Path) -> None:
    # 1. engine/*.py
    eng_dst = stage_root / "engine"
    eng_dst.mkdir(parents=True, exist_ok=True)
    for py in (APP_ROOT / "engine").glob("*.py"):
        shutil.copy2(py, eng_dst / py.name)

    # 2. icons/*.ico (the 15 high-res preset Fluent icons)
    ico_dst = stage_root / "icons"
    ico_dst.mkdir(parents=True, exist_ok=True)
    for ico in (APP_ROOT / "icons").glob("*.ico"):
        shutil.copy2(ico, ico_dst / ico.name)

    # 3. assets/: 15 preset _back.png / _front.png + _geom_cache_512.npz (skip unused _closed.png & personal custom_*)
    ast_dst = stage_root / "assets"
    ast_dst.mkdir(parents=True, exist_ok=True)
    for f in (APP_ROOT / "assets").iterdir():
        if not f.is_file():
            continue
        n = f.name.lower()
        if n == "_geom_cache_512.npz" or (not n.startswith("custom_") and (n.endswith("_back.png") or n.endswith("_front.png"))):
            shutil.copy2(f, ast_dst / f.name)

    # 4. shell_ext/ runtime binaries, MSIX, cert & PS1 scripts (no .cpp/.cs/.cmd build sources)
    ext_dst = stage_root / "shell_ext"
    ext_dst.mkdir(parents=True, exist_ok=True)
    for name in (
        "FluentFolderMenu.dll",
        "FluentQuickApply.exe",
        "FolderColorWatcher.exe",
        "FluentColorFlyout.exe",
        "FluentFolderMenu.msix",
        "FluentDynamicFolderIcons.cer",
        "install_modern_menu.ps1",
        "uninstall_modern_menu.ps1",
    ):
        src = APP_ROOT / "shell_ext" / name
        if not src.exists():
            raise FileNotFoundError(f"Missing required binary/asset: {src}")
        shutil.copy2(src, ext_dst / name)

    # 5. README.md
    readme = APP_ROOT / "README.md"
    if readme.exists():
        shutil.copy2(readme, stage_root / "README.md")


def compile_uninstaller(stage_root: Path) -> None:
    out_uninst = stage_root / "Uninstall.exe"
    cmd = [
        str(CSC_EXE),
        "/nologo",
        "/target:winexe",
        "/optimize+",
        "/warn:4",
        f"/out:{out_uninst}",
        f"/win32icon:{ICON_PATH}",
        f"/r:{WPF_DIR / 'PresentationFramework.dll'}",
        f"/r:{WPF_DIR / 'PresentationCore.dll'}",
        f"/r:{WPF_DIR / 'WindowsBase.dll'}",
        "/r:System.Xaml.dll",
        str(SRC_DIR / "UninstallSource.cs"),
    ]
    res = subprocess.run(cmd, capture_output=True, text=True)
    if res.returncode != 0:
        raise RuntimeError(f"Uninstall.exe compile failed:\n{res.stdout}\n{res.stderr}")
    print(f"[OK] Compiled Uninstall.exe ({out_uninst.stat().st_size // 1024} KB)")


def verify_isolated_runtime(stage_root: Path) -> None:
    """Prove the staged portable runtime works with ZERO host Python on PATH!"""
    rt_py = stage_root / "runtime" / "python.exe"
    env = {
        "SystemRoot": os.environ.get("SystemRoot", r"C:\Windows"),
        "WINDIR": os.environ.get("WINDIR", r"C:\Windows"),
        "TEMP": tempfile.gettempdir(),
        "TMP": tempfile.gettempdir(),
        "PATH": r"C:\Windows\System32;C:\Windows",
    }
    test_code = (
        f"import sys, os; sys.path.insert(0, r'{stage_root / 'engine'}'); "
        "import numpy, PIL; from PIL import Image, IcoImagePlugin, PngImagePlugin; "
        "import state, cache_store, diag_log, win_shell, palette, generate_icons, compositor, watcher_reducer, watcher, context_menu; "
        "assert os.path.normcase(sys.executable).startswith(os.path.normcase(r'" + str(stage_root / "runtime") + "')); "
        "assert os.path.normcase(numpy.__file__).startswith(os.path.normcase(r'" + str(stage_root / "runtime") + "')); "
        "assert os.path.normcase(PIL.__file__).startswith(os.path.normcase(r'" + str(stage_root / "runtime") + "')); "
        "col = palette.get_color('#3B82F6'); "
        "ico = generate_icons.ensure_color_assets(col, glass=True, glass_blur=62, need_open_layers=True); "
        "assert ico.exists(); "
        "img = Image.new('RGBA', (100, 100), (20, 180, 90, 255)); "
        "comp = compositor.composite_open_folder_image(col, img, glass=True, glass_blur=62); "
        "assert comp.size == (512, 512); "
        "print('ISOLATED_RUNTIME_OK')"
    )
    res = subprocess.run([str(rt_py), "-B", "-c", test_code], env=env, capture_output=True, text=True)
    if res.returncode != 0 or "ISOLATED_RUNTIME_OK" not in res.stdout:
        raise RuntimeError(f"Isolated runtime smoke test FAILED!\nSTDOUT: {res.stdout}\nSTDERR: {res.stderr}")
    # Clean up test icons/assets and any __pycache__ generated inside stage_root during smoke test
    for sub in (stage_root / "icons" / "glass", stage_root / "icons" / "custom"):
        if sub.exists():
            shutil.rmtree(sub, ignore_errors=True)
    for pc in stage_root.rglob("__pycache__"):
        shutil.rmtree(pc, ignore_errors=True)
    for f in (stage_root / "assets").glob("custom_*"):
        f.unlink(missing_ok=True)
    print("[OK] Isolated portable runtime smoke test PASSED (0 host Python dependencies)!")


def build_zip(stage_root: Path, zip_path: Path) -> None:
    count = 0
    with zipfile.ZipFile(zip_path, "w", compression=zipfile.ZIP_DEFLATED, compresslevel=9) as zf:
        for root, _, files in os.walk(stage_root):
            for fname in files:
                full = Path(root) / fname
                rel = full.relative_to(stage_root).as_posix()
                zf.write(full, rel)
                count += 1
    print(f"[OK] Packed {count} files into payload.zip ({zip_path.stat().st_size / 1e6:.2f} MB)")


def compile_installer(zip_path: Path) -> None:
    cmd = [
        str(CSC_EXE),
        "/nologo",
        "/target:winexe",
        "/optimize+",
        "/warn:4",
        f"/out:{OUT_EXE}",
        f"/win32icon:{ICON_PATH}",
        f"/resource:{zip_path},FluentSetup.payload.zip",
        f"/r:{WPF_DIR / 'PresentationFramework.dll'}",
        f"/r:{WPF_DIR / 'PresentationCore.dll'}",
        f"/r:{WPF_DIR / 'WindowsBase.dll'}",
        "/r:System.Xaml.dll",
        "/r:System.IO.Compression.dll",
        "/r:System.IO.Compression.FileSystem.dll",
        "/r:System.Windows.Forms.dll",
        str(SRC_DIR / "InstallerSource.cs"),
    ]
    res = subprocess.run(cmd, capture_output=True, text=True)
    if res.returncode != 0:
        raise RuntimeError(f"Installer compile failed:\n{res.stdout}\n{res.stderr}")
    print(f"[OK] Built standalone installer: {OUT_EXE} ({OUT_EXE.stat().st_size / 1e6:.2f} MB)")


def main() -> int:
    work = Path(tempfile.mkdtemp(prefix="fluent_setup_build_"))
    stage = work / "stage"
    stage.mkdir()
    zip_path = work / "payload.zip"
    try:
        print("1/5 Staging hermetically isolated portable Python 3.10 + Pillow + NumPy runtime...")
        stage_portable_runtime(stage)
        print("2/5 Staging clean Fluent Dynamic Folder Icons payload...")
        stage_app_payload(stage)
        print("3/5 Compiling Uninstall.exe...")
        compile_uninstaller(stage)
        print("4/5 Running isolated zero-PATH smoke test...")
        verify_isolated_runtime(stage)
        print("5/5 Packing payload & compiling FolderColor_Setup.exe...")
        build_zip(stage, zip_path)
        compile_installer(zip_path)
        return 0
    finally:
        shutil.rmtree(work, ignore_errors=True)


if __name__ == "__main__":
    sys.exit(main())
