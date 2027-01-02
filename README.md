# Folder Color

High-resolution **Windows 11 Fluent colored folder icons** with **automatic live file thumbnails** and a **9-level grain-free Liquid Glass** mode—integrated natively into both the **Windows 11 Modern Right-Click Menu** and the **Classic (`Shift + Right-Click`) Menu**, working on **any drive** (not limited to OneDrive).

---

## Features

- **15 High-Resolution Fluent Presets** — Supersampled (`2048×2048` → multi-resolution `256..16px` `.ico`) matching Windows 11's native Fluent folder geometry and lighting.
- **Dynamic Live File Thumbnails** — Automatically previews direct files inside colored folders (photos, PDFs, Office docs, videos, etc.) via Windows' native `IShellItemImageFactory`.
- **Instant WinUI 3 Custom Color & Liquid Glass Popup (`v2.1`)** — Opens instantaneously (`< 10 ms`) via **Hover Pre-Warm** + **Named Pipe** single-flight summon, **Multicore JIT**, and **non-blocking atomic Store staging** (zero fresh-install stall, auto-exits to 0 MB RAM after 15 s idle), featuring a translucent always-active 50% Windows 11 Acrylic "Studio Split" inspector anchored beside your cursor (in both Dark & Light mode):
  - Huge live 60 FPS interactive Fluent folder preview with Solid/Glass rendering and one-click **Files: On / Off** thumbnail preview toggle.
  - 2D Saturation/Brightness + Rainbow Hue + Hex/RGB input + **Screen Eyedropper** (11×11 live pixel loupe) + **8 Pinnable Recent Colors** + silky-smooth 1:1 title-bar window dragging.
  - Zero-jump **Solid | Glass** segmented switch with an always-visible 9-level grain-free **Clear → Frosted** WinUI 3 slider.
  - Selecting any preset color cleanly switches back to Solid; Glass is accessed exclusively via **Custom Color...**.
- **Native Windows 11 & Windows 10 Integration** — Appears directly on the first right-click in Windows 11 (`IExplorerCommand` + MSIX) and optionally in the Classic menu (`Shift + Right-Click`) on Windows 10/11.
- **Native Acrylic Control Center** — Opening **Folder Color** from the Microsoft Store or Start Menu opens a translucent Windows 11 Control Center to toggle Classic Right-Click Menu & login auto-start, manage the dynamic thumbnail watcher, restart Explorer, or bulk-refresh/reset folders—with zero UAC prompts.
- **Engine & Reliability (`v2.2`)** — Built for speed and safety across large folder collections:
  - **Fail-Closed Transactional Config (`config.json` + `.bak`):** Atomic writes with automatic `.bak` recovery and corrupt-file quarantine so user folder history is never silently wiped; multi-folder batches commit in **1** lock and **1** atomic write.
  - **Sound Cache Keys, In-Memory LRU & 50 MB Auto-Pruned Disk Cache:** Versioned SHA-256 icon digests, zero-roundtrip in-memory layers (`LAYER_LRU` + `PREVIEW_LRU`), and automatic startup pruning of unprotected caches while strictly protecting every active folder icon, recent color, and shipped preset (plus `cli.py cache-prune`).
  - **Parallel Coalesced Batch Apply:** Multi-folder right-click applies composite thumbnails concurrently (`ThreadPoolExecutor`) and fire **1** coalesced `SHCNE_UPDATEDIR` per unique parent directory (zero Explorer flicker).
  - **Monotonic Adaptive Zero-Handle Watcher:** Uses `time.monotonic_ns()` (immune to laptop sleep/NTP jumps), exponential backoff (`2s→120s`) on locked folders, adaptive scan cadence (`1.8s→4s→8s`), and `mtime` fast-skip.
- **Polish & Unification (`v2.3`)** — Refined native feel, zero duplication, and effortless maintenance:
  - **60 FPS Closed-Form Spring Motion:** Smooth analytic springs drive the **Solid | Glass** sliding pill, discrete 9-level **Frost** clicks (critically damped, zero overshoot), and **Recent Color / Hex** hero folder glides while keeping active drags 100% instant 1:1, respecting Windows animation settings, and returning to 0% idle CPU when settled.
  - **Classic Menu Instant Warm Summon:** Classic (`Shift + Right-Click`) **Custom Color...** summons the warm Named Pipe Flyout in `< 10 ms` (with Tier-0 cold fallback) while keeping preset clicks at 0 MB idle RAM.
  - **One-Click Cache Cleaner & Privacy-Safe Diagnostics:** Control Center includes **Clean Cache**, coalesced **Reset All** (`cli.py reset-all`), and **Copy Diagnostics** backed by a 64 KB bounded JSONL ring log (`diagnostics.jsonl`) with strictly zero personal folder paths or filenames.
  - **Single-Source Palette & Shell Helpers:** Automated `tools/sync_palette.py` codegen keeps Python, C++, and C# palettes 100% synchronized, and shared `shell_ext/DesktopIniHelper.hpp` unifies Modern and Classic shell helpers.
- **Cloud Safety & Power-User UX (`v2.4`)** — Zero-download cloud safety and faster daily workflows:
  - **OneDrive / Cloud-Only File Placeholder Safety:** Detects `OFFLINE` / `RECALL_ON_OPEN` / `RECALL_ON_DATA_ACCESS` placeholders via metadata-only Win32 attributes, skips `PIL.Image.open()`, and uses strictly cached thumbnails or file-type icons so cloud files are **never** force-downloaded.
  - **1-Click "Last Custom Color" in Modern Win11 Menu:** Shows `Last Custom (#HEX)` or `Last Custom (#HEX Glass)` directly above **Custom Color...** with its cached folder icon for instant re-application.
  - **Screen Eyedropper & 8-Slot Pinnable Recent Swatches:** Inline vector pipette launches a DPI-aware 11×11 live pixel loupe; right-click any of the 8 recent swatches to **Pin to front** (up to 4 pinned) or **Remove**, with saved Solid/Glass + Frost level restored on click.
  - **Colored Folders Manager & Fail-Closed Backup/Restore:** Control Center adds **Colored Folders (N)...** (inspect, open, or reset individual folders) plus atomic **Export Backup** / fail-closed **Import Backup** (`cli.py export-backup` / `import-backup --apply`).
  - **Hardened Microsoft Store MSIX Runtime:** Stores Store runtime data in hidden `%USERPROFILE%\.FolderColorData` (bypassing MSIX `%LOCALAPPDATA%` VFS split-brain, with automatic 1-time migration for existing Store users) and launches shell child processes with `PROC_THREAD_ATTRIBUTE_DESKTOP_APP_POLICY` breakaway.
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
