# Folder Color

High-resolution **Windows 11 Fluent colored folder icons** with **automatic live file thumbnails** and a **9-level grain-free Liquid Glass** mode—integrated natively into both the **Windows 11 Modern Right-Click Menu** and the **Classic (`Shift + Right-Click`) Menu**, working on **any drive** (not limited to OneDrive).

---

## Features

- **15 High-Resolution Fluent Presets** — Supersampled (`2048×2048` → multi-resolution `256..16px` `.ico`) matching Windows 11's native Fluent folder geometry and lighting.
- **Dynamic Live File Thumbnails** — Automatically previews direct files inside colored folders (photos, PDFs, Office docs, videos, etc.) via Windows' native `IShellItemImageFactory`.
- **Instant WinUI 3 Custom Color & Liquid Glass Popup (`v2.1`)** — Opens instantaneously (`< 10 ms`) via **Hover Pre-Warm** + **Named Pipe** single-flight summon, **Multicore JIT**, and **non-blocking atomic Store staging** (zero fresh-install stall, auto-exits to 0 MB RAM after 15 s idle), featuring a translucent always-active 50% Windows 11 Acrylic "Studio Split" inspector anchored beside your cursor (in both Dark & Light mode):
  - Huge live 60 FPS interactive Fluent folder preview with Solid/Glass rendering and one-click **Files: On / Off** thumbnail preview toggle.
  - 2D Saturation/Brightness + Rainbow Hue + Hex/RGB input + 4 Recent colors + silky-smooth 1:1 window dragging.
  - Zero-jump **Solid | Glass** segmented switch with an always-visible 9-level grain-free **Clear → Frosted** WinUI 3 slider.
  - Selecting any preset color cleanly switches back to Solid; Glass is accessed exclusively via **Custom Color...**.
- **Native Windows 11 & Windows 10 Integration** — Appears directly on the first right-click in Windows 11 (`IExplorerCommand` + MSIX) and optionally in the Classic menu (`Shift + Right-Click`) on Windows 10/11.
- **Native Acrylic Control Center** — Opening **Folder Color** from the Microsoft Store or Start Menu opens a translucent Windows 11 Control Center to toggle Classic Right-Click Menu & login auto-start, manage the dynamic thumbnail watcher, restart Explorer, or bulk-refresh/reset folders—with zero UAC prompts.
- **Safe, Clean & Lightweight** — Zero telemetry, 100% offline:
  - **No Delete Confirmation Popups** — Normal colored folders use `ConfirmFileOp=0` with Hidden-only `desktop.ini` (preserving `+H +S` and shell metadata on Windows special folders like Desktop/Documents/Pictures).
  - **Zero-Handle Watcher & Persistent Cache** — Never locks folders during move/rename/delete, keeps dynamic thumbnails intact when folders are moved, auto-stops after 15m idle / 30m max, and caps `watcher.log` at 8 KB.
  - **Retain or Reset on Uninstall** — Standalone uninstaller asks whether to keep your folder colors or cleanly reset all colored folders back to Windows defaults.

---

## Preview

![Folder Color for Windows 11](store_assets/HeroBanner_1920x1080.png)

![21 Colored & Liquid Glass Folders in File Explorer](store_assets/Screenshot_1_Explorer_ExtraLarge.png)

![Native Windows 11 Right-Click Menu](store_assets/Screenshot_2_RightClick_Menu.png)

![Custom Color & 9-Level Liquid Glass V2 Flyout (Light Mode)](store_assets/Screenshot_3_Glass_Color_Flyout.png)

![Custom Color & 9-Level Liquid Glass V2 Flyout (Dark Mode)](store_assets/Screenshot_5_V2_Dark_Mode_Flyout.png)

![Colored & Glass Folders on Windows 11 Desktop](store_assets/Screenshot_4_Desktop_Wallpaper.png)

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
