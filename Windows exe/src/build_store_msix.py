"""
Build Script for Microsoft Store Full Self-Contained MSIX Package:
  e:\Coding work\Antigravity\S1\Windows Folder Icons\Windows exe\FolderColor_Store_2.4.0.0_x64.msix

Uses your official Microsoft Partner Center Product Identity:
  Name:                 AtomicLab.FolderColor
  Publisher:            CN=91B9E384-EB4E-4830-8975-BD4E656D7F37
  PublisherDisplayName: Atomic Lab
  Version:              2.4.0.0

Note: Microsoft Store signs MSIX packages automatically upon upload, so the Store
submission MSIX is intentionally unsigned.
"""

import shutil
import subprocess
import sys
import tempfile
import zipfile
from pathlib import Path

SRC_DIR = Path(__file__).resolve().parent
OUT_DIR = SRC_DIR.parent
APP_ROOT = OUT_DIR.parent
if str(SRC_DIR) not in sys.path:
    sys.path.insert(0, str(SRC_DIR))

from build_installer import stage_portable_runtime, verify_isolated_runtime

SDK_BIN = Path(r"C:\Program Files (x86)\Windows Kits\10\bin\10.0.26100.0\x64")
MAKEAPPX = SDK_BIN / "makeappx.exe"
MAKEPRI = SDK_BIN / "makepri.exe"

VERSION = "2.4.0.0"
OUT_MSIX = OUT_DIR / f"FolderColor_Store_{VERSION}_x64.msix"

STORE_MANIFEST = f"""<?xml version="1.0" encoding="utf-8"?>
<Package
    xmlns="http://schemas.microsoft.com/appx/manifest/foundation/windows10"
    xmlns:uap="http://schemas.microsoft.com/appx/manifest/uap/windows10"
    xmlns:uap10="http://schemas.microsoft.com/appx/manifest/uap/windows10/10"
    xmlns:rescap="http://schemas.microsoft.com/appx/manifest/foundation/windows10/restrictedcapabilities"
    xmlns:desktop="http://schemas.microsoft.com/appx/manifest/desktop/windows10"
    xmlns:desktop4="http://schemas.microsoft.com/appx/manifest/desktop/windows10/4"
    xmlns:desktop5="http://schemas.microsoft.com/appx/manifest/desktop/windows10/5"
    xmlns:com="http://schemas.microsoft.com/appx/manifest/com/windows10"
    IgnorableNamespaces="uap uap10 rescap desktop desktop4 desktop5 com">

  <Identity
      Name="AtomicLab.FolderColor"
      Publisher="CN=91B9E384-EB4E-4830-8975-BD4E656D7F37"
      Version="{VERSION}"
      ProcessorArchitecture="x64" />

  <Properties>
    <DisplayName>Folder Color</DisplayName>
    <PublisherDisplayName>Atomic Lab</PublisherDisplayName>
    <Logo>PackageAssets\\StoreLogo.png</Logo>
  </Properties>

  <Dependencies>
    <TargetDeviceFamily Name="Windows.Desktop" MinVersion="10.0.19041.0" MaxVersionTested="10.0.26100.0" />
  </Dependencies>

  <Resources>
    <Resource Language="en-us" />
  </Resources>

  <Applications>
    <Application
        Id="FolderColorApp"
        Executable="shell_ext\\FluentColorFlyout.exe"
        uap10:TrustLevel="mediumIL"
        uap10:RuntimeBehavior="win32App">
      <uap:VisualElements
          DisplayName="Folder Color"
          Description="High-resolution Windows 11 colored folders with automatic live file thumbnails and 9-level grain-free Liquid Glass"
          BackgroundColor="transparent"
          Square150x150Logo="PackageAssets\\Square150x150Logo.png"
          Square44x44Logo="PackageAssets\\Square44x44Logo.png" />
      <Extensions>
        <com:Extension Category="windows.comServer">
          <com:ComServer>
            <com:SurrogateServer DisplayName="Folder Color Context Menu">
              <com:Class
                  Id="7F4B2C91-3D5E-4A89-9E12-6B8C1F4D9A01"
                  Path="shell_ext\\FluentFolderMenu.dll"
                  ThreadingModel="STA" />
            </com:SurrogateServer>
          </com:ComServer>
        </com:Extension>
        <desktop4:Extension Category="windows.fileExplorerContextMenus">
          <desktop4:FileExplorerContextMenus>
            <desktop5:ItemType Type="Directory">
              <desktop5:Verb Id="FluentFolderColor" Clsid="7F4B2C91-3D5E-4A89-9E12-6B8C1F4D9A01" />
            </desktop5:ItemType>
            <desktop5:ItemType Type="Directory\\Background">
              <desktop5:Verb Id="FluentFolderColorBg" Clsid="7F4B2C91-3D5E-4A89-9E12-6B8C1F4D9A01" />
            </desktop5:ItemType>
          </desktop4:FileExplorerContextMenus>
        </desktop4:Extension>
        <desktop:Extension
            Category="windows.startupTask"
            Executable="shell_ext\\FluentColorFlyout.exe"
            uap10:TrustLevel="mediumIL"
            uap10:RuntimeBehavior="win32App"
            uap10:Parameters="--startup-watcher">
          <desktop:StartupTask
              TaskId="FolderColorWatcherStartup"
              Enabled="false"
              DisplayName="Folder Color" />
        </desktop:Extension>
      </Extensions>
    </Application>
  </Applications>

  <Capabilities>
    <rescap:Capability Name="runFullTrust" />
  </Capabilities>
</Package>
"""


def stage_store_payload(stage: Path) -> None:
    # 1. AppxManifest.xml
    (stage / "AppxManifest.xml").write_text(STORE_MANIFEST, encoding="utf-8")

    # 2. MSIX visual PackageAssets (kept separate from lowercase assets/ folder layers!)
    shutil.copytree(APP_ROOT / "shell_ext" / "package" / "Assets", stage / "PackageAssets")

    # 3. engine/*.py
    eng_dst = stage / "engine"
    eng_dst.mkdir(parents=True, exist_ok=True)
    for py in (APP_ROOT / "engine").glob("*.py"):
        shutil.copy2(py, eng_dst / py.name)

    # 4. icons/*.ico (15 high-res preset Fluent icons)
    ico_dst = stage / "icons"
    ico_dst.mkdir(parents=True, exist_ok=True)
    for ico in (APP_ROOT / "icons").glob("*.ico"):
        shutil.copy2(ico, ico_dst / ico.name)

    # 5. assets/: _geom_cache_512.npz + 15 preset _back.png / _front.png
    ast_dst = stage / "assets"
    ast_dst.mkdir(parents=True, exist_ok=True)
    for f in (APP_ROOT / "assets").iterdir():
        if not f.is_file():
            continue
        n = f.name.lower()
        if n == "_geom_cache_512.npz" or (
            not n.startswith("custom_")
            and "_frost" not in n
            and (n.endswith("_back.png") or n.endswith("_front.png"))
        ):
            shutil.copy2(f, ast_dst / f.name)

    # 6. shell_ext/ runtime binaries only (no self-signed cert/sparse MSIX/PS1 needed in Store MSIX)
    ext_dst = stage / "shell_ext"
    ext_dst.mkdir(parents=True, exist_ok=True)
    for name in (
        "FluentFolderMenu.dll",
        "FluentQuickApply.exe",
        "FolderColorWatcher.exe",
        "FluentColorFlyout.exe",
    ):
        src = APP_ROOT / "shell_ext" / name
        if not src.exists():
            raise FileNotFoundError(f"Missing binary: {src}")
        shutil.copy2(src, ext_dst / name)


def build_pri(stage: Path, work: Path) -> None:
    priconfig = work / "priconfig.xml"
    # Only index Assets\ so makepri stays clean and never tries indexing Python/DLL files
    res = subprocess.run(
        [str(MAKEPRI), "createconfig", "/cf", str(priconfig), "/dq", "en-US", "/o"],
        capture_output=True, text=True,
    )
    if res.returncode != 0:
        raise RuntimeError(f"makepri createconfig failed:\n{res.stdout}\n{res.stderr}")

    pri_out = stage / "resources.pri"
    # Build PRI cleanly from a small shadow dir containing only AppxManifest.xml + PackageAssets\
    pri_src = work / "pri_src"
    pri_src.mkdir()
    shutil.copy2(stage / "AppxManifest.xml", pri_src / "AppxManifest.xml")
    shutil.copytree(stage / "PackageAssets", pri_src / "PackageAssets")

    res2 = subprocess.run(
        [
            str(MAKEPRI), "new",
            "/pr", str(pri_src),
            "/cf", str(priconfig),
            "/mn", str(pri_src / "AppxManifest.xml"),
            "/of", str(pri_out),
            "/o",
        ],
        capture_output=True, text=True,
    )
    if res2.returncode != 0:
        raise RuntimeError(f"makepri new failed:\n{res2.stdout}\n{res2.stderr}")
    print("[OK] Generated resources.pri for AtomicLab.FolderColor")


def main() -> int:
    work = Path(tempfile.mkdtemp(prefix="fc_store_msix_"))
    stage = work / "pkg"
    stage.mkdir()
    try:
        print("1/5 Staging hermetically isolated portable Python 3.10 + Pillow + NumPy runtime...")
        stage_portable_runtime(stage)
        print("2/5 Staging Microsoft Store MSIX payload (AtomicLab.FolderColor)...")
        stage_store_payload(stage)
        print("3/5 Running isolated zero-PATH smoke test...")
        verify_isolated_runtime(stage)
        # Strip any __pycache__ generated during smoke test so temp build-dir .pyc paths never enter the MSIX
        for pc in stage.rglob("__pycache__"):
            shutil.rmtree(pc, ignore_errors=True)
        print("4/5 Generating resources.pri...")
        build_pri(stage, work)
        print("5/5 Packing unsigned Store MSIX with makeappx.exe (strict validation enabled!)...")
        res = subprocess.run(
            [str(MAKEAPPX), "pack", "/d", str(stage), "/p", str(OUT_MSIX), "/o"],
            capture_output=True, text=True,
        )
        if res.returncode != 0:
            raise RuntimeError(f"makeappx pack failed:\n{res.stdout}\n{res.stderr}")

        with zipfile.ZipFile(OUT_MSIX, "r") as zf:
            names = set(zf.namelist())
            for req in (
                "AppxManifest.xml",
                "resources.pri",
                "shell_ext/FluentColorFlyout.exe",
                "shell_ext/FluentFolderMenu.dll",
                "shell_ext/FluentQuickApply.exe",
                "shell_ext/FolderColorWatcher.exe",
                "runtime/pythonw.exe",
                "runtime/python.exe",
                "runtime/python310._pth",
                "engine/compositor.py",
                "engine/cache_store.py",
                "engine/watcher_reducer.py",
                "engine/diag_log.py",
                "icons/Purple.ico",
                "assets/_geom_cache_512.npz",
            ):
                assert req in names, f"Missing from Store MSIX: {req}"
            assert not any("__pycache__" in n for n in names), "MSIX must not contain __pycache__"
            assert not any(n.startswith("tests/") for n in names), "MSIX must not contain tests/"
            print(f"[OK] Verified {len(names)} files inside {OUT_MSIX.name} ({OUT_MSIX.stat().st_size / 1e6:.2f} MB)")
        return 0
    finally:
        shutil.rmtree(work, ignore_errors=True)


if __name__ == "__main__":
    sys.exit(main())
