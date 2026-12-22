# Folder Color

High-resolution **Windows 11 Fluent colored folder icons** with **automatic live file thumbnails** and a **9-level grain-free Liquid Glass** mode—integrated natively into both the **Windows 11 Modern Right-Click Menu** and the **Classic (`Shift + Right-Click`) Menu**, working on **any drive** (not limited to OneDrive).

---

## Features

- **15 High-Resolution Fluent Presets** — Supersampled (`2048×2048` → multi-resolution `256..16px` `.ico`) matching Windows 11's native Fluent folder geometry and lighting.
- **Dynamic Live File Thumbnails** — Automatically previews direct files inside colored folders (photos, PDFs, Office docs, videos, etc.) via Windows' native `IShellItemImageFactory`.
- **Custom Color & 9-Level Liquid Glass Flyout** — Borderless translucent Windows 11 Acrylic picker anchored beside your cursor:
  - 2D Saturation/Brightness + Rainbow Hue + Hex/RGB input + 4 Recent colors.
  - Toggle **Glass / Translucent** with a silky grain-free 9-level **Clear → Frosted** WinUI 3 slider.
  - Selecting any preset color cleanly switches back to Solid; Glass is accessed exclusively via **Custom Color...**.
- **Native Windows 11 & Windows 10 Integration** — Appears directly on the first right-click in Windows 11 (`IExplorerCommand` + Sparse MSIX) and in the Classic menu on Windows 10/11. Hidden from the Start Menu (`AppListEntry="none"`).
- **Safe & Lightweight** — Zero telemetry, 100% offline, safe `desktop.ini` reset (preserves Windows special-folder metadata like Desktop/Documents/Pictures), and a time-bounded zero-handle watcher (never locks folders during move/rename/delete, auto-stops after 15m idle / 30m max, capped 8 KB log).

---

## Preview

![Folder Color for Windows 11](store_assets/HeroBanner_1920x1080.png)

![9-Level Grain-Free Liquid Glass](store_assets/Screenshot_3_Liquid_Glass_9Levels_1920x1080.png)

![Native Right-Click Menu & Acrylic Color Picker](store_assets/Screenshot_4_RightClick_And_Flyout_1920x1080.png)

![15 High-Resolution Fluent Colors](store_assets/Screenshot_1_Fluent_Palette_1920x1080.png)

---

## Download & Install (No Python Required)

- **Microsoft Store:** [**Folder Color by Atomic Lab**](https://apps.microsoft.com/detail/9NKFSZM8C6VT) *(recommended for Windows 11 — Microsoft-signed, zero UAC, automatic updates)*
- **Direct Standalone Installer (GitHub Releases):**
  1. Go to [**Releases**](https://github.com/Thunderingpluse/folder-color/releases/latest) and download **`FolderColor_Setup.exe`**.
  2. Run **`FolderColor_Setup.exe`** and click **Install** (includes an isolated portable runtime—no Python or external dependencies needed).
  3. Uninstall anytime from **Windows Settings → Apps → Installed apps** or by re-running the installer.

---

## Build From Source

Requirements (Windows 10/11 x64):
- Python 3.10+ (`pip install pillow numpy`)
- Visual Studio Build Tools 2022 (`cl.exe`, `rc.exe`)
- .NET Framework 4.x (`csc.exe`, pre-installed on Windows)
- Windows 11 SDK (`makeappx.exe`, `signtool.exe` — only needed if repacking `FluentFolderMenu.msix`)

```bat
:: 1. Build native C++ shell extension & helpers
shell_ext\build_dll.cmd

:: 2. Build standalone FolderColor_Setup.exe (bundles isolated Python runtime)
python "Windows exe\src\build_installer.py"

:: 3. Build Microsoft Store MSIX package (AtomicLab.FolderColor)
python "Windows exe\src\build_store_msix.py"
```

---

## Privacy & License

- **Privacy:** 100% offline, zero data collection — see [PRIVACY.md](PRIVACY.md).
- **License:** [MIT License](LICENSE).
