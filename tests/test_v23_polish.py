"""
Folder Color v2.3.0.0 — Automated Polish & Unification Verification Suite.

Verifies all v2.3.0 upgrades against the REAL repository files:
  1. Single canonical palette drift gate (`tools/sync_palette.py --check`)
  2. Single canonical C++ helper deduplication (`DesktopIniHelper.hpp`, `open-picker` verb)
  3. Canonical `GeneratedPalette` usage in C++ and C# (zero duplicate 15-color tables)
  4. Bounded 64 KB JSONL ring diagnostics (`engine/diag_log.py`) & zero-path privacy enforcement
  5. Live `cli.py reset-all` (coalesced batch) & `cli.py diagnostics` on isolated temp state
  6. Classic menu `90_OpenPicker` fast-path wiring (`engine/context_menu.py`)
  7. Unified `2.3.0` / `2.3.0.0` version & header consistency across all source/manifest files

Run:
  python tests\\test_v23_polish.py
"""

from __future__ import annotations

import json
import os
import re
import subprocess
import sys
import tempfile
from pathlib import Path

ROOT_DIR = Path(__file__).resolve().parent.parent
ENGINE_DIR = ROOT_DIR / "engine"
SHELL_EXT_DIR = ROOT_DIR / "shell_ext"
TOOLS_DIR = ROOT_DIR / "tools"
if str(ENGINE_DIR) not in sys.path:
    sys.path.insert(0, str(ENGINE_DIR))


def test_palette_sync_check_passes() -> None:
    res = subprocess.run(
        [sys.executable, str(TOOLS_DIR / "sync_palette.py"), "--check"],
        cwd=str(ROOT_DIR),
        capture_output=True,
        text=True,
    )
    assert res.returncode == 0, f"sync_palette.py --check failed:\n{res.stdout}\n{res.stderr}"
    assert "OK:" in res.stdout, f"Unexpected sync_palette output: {res.stdout}"


def test_desktop_ini_helper_deduplication_and_open_picker() -> None:
    helper = (SHELL_EXT_DIR / "DesktopIniHelper.hpp").read_text(encoding="utf-8")
    menu_cpp = (SHELL_EXT_DIR / "FluentFolderMenu.cpp").read_text(encoding="utf-8")
    quick_cpp = (SHELL_EXT_DIR / "FluentQuickApply.cpp").read_text(encoding="utf-8")

    assert "inline bool HasNonIconIniKeys(" in helper
    assert "inline void FinalizeDesktopIni(" in helper
    assert "inline bool ApplyIconToFolderNative(" in helper
    assert "inline void ResetFolderIconSafe(" in helper

    for name, src in (("FluentFolderMenu.cpp", menu_cpp), ("FluentQuickApply.cpp", quick_cpp)):
        assert '#include "DesktopIniHelper.hpp"' in src, f"{name} must include DesktopIniHelper.hpp"
        assert "HasNonIconIniKeys(const std::wstring&" not in src, f"{name} still defines duplicate HasNonIconIniKeys"
        assert "FinalizeDesktopIni(const std::wstring&" not in src, f"{name} still defines duplicate FinalizeDesktopIni"
        assert "QuoteArg(const std::wstring&" not in src, f"{name} still defines duplicate QuoteArg"
        assert "ResetFolderIconSafe(const std::wstring&" not in src, f"{name} still defines duplicate ResetFolderIconSafe"

    assert '#include "HoverPrewarmHook.hpp"' in quick_cpp
    assert 'L"open-picker"' in quick_cpp
    assert "TrySummonWarmHost(" in quick_cpp
    assert "PrewarmFlyoutOnMenuHover" not in quick_cpp, "Preset clicks must NOT pre-warm WPF (0 MB idle RAM)"


def test_generated_palette_single_owner_in_cpp_and_cs() -> None:
    menu_cpp = (SHELL_EXT_DIR / "FluentFolderMenu.cpp").read_text(encoding="utf-8")
    services_cs = (SHELL_EXT_DIR / "flyout_src" / "Services.cs").read_text(encoding="utf-8")
    gen_hpp = (SHELL_EXT_DIR / "GeneratedPalette.hpp").read_text(encoding="utf-8")
    gen_cs = (SHELL_EXT_DIR / "flyout_src" / "GeneratedPalette.cs").read_text(encoding="utf-8")

    assert '#include "GeneratedPalette.hpp"' in menu_cpp
    assert "folder_color::palette::kColors" in menu_cpp
    assert "static const ColorSpec kColors[]" not in menu_cpp

    assert "GeneratedPalette.PresetSlugToHex" in services_cs
    assert 'private static readonly Dictionary<string, string> PresetSlugToHex' not in services_cs

    assert 'L"Light Blue", L"light_blue", L"Light Blue.ico", L"#86C8F8"' in gen_hpp
    assert '{ "light_blue", "#86C8F8" }' in gen_cs


def test_classic_context_menu_wires_open_picker() -> None:
    ctx_src = (ENGINE_DIR / "context_menu.py").read_text(encoding="utf-8")
    assert 'open-picker "{arg_token}"' in ctx_src


def test_diag_log_ring_cap_and_zero_path_privacy() -> None:
    import diag_log

    with tempfile.TemporaryDirectory(prefix="fc_v23_diag_") as td:
        lp = Path(td) / "diagnostics.jsonl"
        for i in range(700):
            diag_log.append_event(
                lp,
                component="watcher",
                event="tick_check",
                ms=4.2,
                detail={
                    "idx": i,
                    "path": r"C:\Users\SecretPerson\PrivateTaxes",
                    "note": r"E:\SecretFolder\report.docx",
                    "ok": True,
                },
                max_bytes=4096,
            )
        assert lp.exists()
        assert lp.stat().st_size <= 4096 + 512, f"diagnostics.jsonl exceeded ring cap: {lp.stat().st_size}"

        raw_log = lp.read_text(encoding="utf-8")
        assert "SecretPerson" not in raw_log, "Private user path leaked into diagnostics.jsonl!"
        assert "PrivateTaxes" not in raw_log, "Private folder name leaked into diagnostics.jsonl!"
        assert "SecretFolder" not in raw_log, "Path-like string leaked into diagnostics.jsonl!"

        recent = diag_log.read_recent_events(lp, limit=10)
        assert len(recent) == 10
        assert recent[-1]["detail"]["idx"] == 699
        assert "path" not in recent[-1]["detail"]
        assert recent[-1]["detail"]["note"] == "<redacted_path>"

        bundle_str = diag_log.build_privacy_safe_diagnostics(
            version="2.3.0",
            edition="Microsoft Store",
            tracked_folder_count=22,
            watcher_running=False,
            cache_report={"scanned_files": 30, "protected_files": 22, "unprotected_kb": 12.5},
            log_path=lp,
            recent_limit=5,
        )
        bundle = json.loads(bundle_str)
        assert bundle["version"] == "2.3.0"
        assert bundle["edition"] == "Microsoft Store"
        assert bundle["tracked_folders"] == 22
        assert len(bundle["recent_events"]) == 5
        assert "SecretPerson" not in bundle_str and "C:\\Users\\" not in bundle_str


def test_cli_reset_all_and_diagnostics_isolated() -> None:
    """Run real cli.py reset-all and diagnostics logic against isolated temp state & folders."""
    import compositor
    import diag_log
    import state

    orig_cfg = state.CONFIG_PATH
    orig_bak = state.CONFIG_BACKUP_PATH
    orig_cache = state.CACHE_DIR
    orig_diag = diag_log.DIAG_LOG_PATH

    with tempfile.TemporaryDirectory(prefix="fc_v23_cli_") as td:
        base = Path(td)
        state.CONFIG_PATH = base / "config.json"
        state.CONFIG_BACKUP_PATH = base / "config.json.bak"
        state.CACHE_DIR = base / "cache"
        state.CACHE_DIR.mkdir(parents=True, exist_ok=True)
        diag_log.DIAG_LOG_PATH = base / "diagnostics.jsonl"

        try:
            f1 = base / "AlphaSecretName"
            f2 = base / "BetaSecretName"
            f1.mkdir()
            f2.mkdir()

            outcomes = compositor.refresh_folders_batch(
                [str(f1), str(f2)],
                color_key="purple",
                dynamic=False,
                glass=False,
                force=True,
            )
            assert len(outcomes) == 2 and all(ok for _, ok, _ in outcomes)
            assert (f1 / "desktop.ini").exists() and (f2 / "desktop.ini").exists()
            assert len(state.list_folder_entries()) == 2

            # Execute cli.py reset-all code path via reset_folders_batch
            state.reset_config_write_count()
            entries = state.list_folder_entries()
            paths = [e["path"] for e in entries if e.get("path")]
            reset_res = compositor.reset_folders_batch(paths, already_reset=False)
            assert len(reset_res) == 2
            assert not (f1 / "desktop.ini").exists() and not (f2 / "desktop.ini").exists()
            assert len(state.list_folder_entries()) == 0
            assert state.get_config_write_count() == 1, "reset-all must commit in 1 atomic config write"

            # Verify diagnostics payload has zero personal folder paths
            diag_log.log_event("test", "reset_all_done", detail={"count": 2}, log_path=diag_log.DIAG_LOG_PATH)
            snap = diag_log.build_privacy_safe_diagnostics(
                version="2.3.0",
                edition="Standalone",
                tracked_folder_count=len(state.list_folder_entries()),
                watcher_running=False,
                cache_report={"scanned_files": 0, "protected_files": 0},
                log_path=diag_log.DIAG_LOG_PATH,
            )
            parsed = json.loads(snap)
            assert parsed["version"] == "2.3.0"
            assert parsed["tracked_folders"] == 0
            assert "AlphaSecretName" not in snap and "BetaSecretName" not in snap
        finally:
            state.CONFIG_PATH = orig_cfg
            state.CONFIG_BACKUP_PATH = orig_bak
            state.CACHE_DIR = orig_cache
            diag_log.DIAG_LOG_PATH = orig_diag


def test_cli_diagnostics_subprocess_stdout() -> None:
    res = subprocess.run(
        [sys.executable, str(ENGINE_DIR / "cli.py"), "diagnostics", "--version", "2.3.0", "--edition", "Standalone"],
        cwd=str(ROOT_DIR),
        capture_output=True,
        text=True,
    )
    assert res.returncode == 0, f"cli.py diagnostics failed: {res.stderr}"
    payload = json.loads(res.stdout)
    assert payload["app"] == "Folder Color"
    assert payload["version"] == "2.3.0"
    assert payload["edition"] == "Standalone"
    assert "cache" in payload and "recent_events" in payload
    # Ensure user's home directory / username never appears in clipboard bundle
    home_str = str(Path.home())
    assert home_str.lower() not in res.stdout.lower(), "Home path leaked in cli.py diagnostics!"


def test_unified_v230_version_and_headers() -> None:
    msix_py = (ROOT_DIR / "Windows exe" / "src" / "build_store_msix.py").read_text(encoding="utf-8")
    m = re.search(r'VERSION\s*=\s*"(\d+\.\d+\.\d+)\.0"', msix_py)
    assert m is not None, "Could not parse VERSION from build_store_msix.py"
    short_ver = m.group(1)
    full_ver = f"{short_ver}.0"

    checks = [
        (SHELL_EXT_DIR / "flyout_src" / "AssemblyInfo.cs", f'AssemblyVersion("{full_ver}")'),
        (SHELL_EXT_DIR / "flyout_src" / "ControlCenterWindow.cs", f"Version {short_ver}"),
        (SHELL_EXT_DIR / "FluentFolder.rc", f'VALUE "FileVersion",      "{full_ver}\\0"'),
        (SHELL_EXT_DIR / "package" / "AppxManifest.xml", f'Version="{full_ver}"'),
        (ROOT_DIR / "Windows exe" / "src" / "build_store_msix.py", f'VERSION = "{full_ver}"'),
        (ROOT_DIR / "Windows exe" / "src" / "InstallerSource.cs", f'public const string AppVersion = "{short_ver}";'),
        (ROOT_DIR / "Windows exe" / "src" / "UninstallSource.cs", f'AssemblyVersion("{full_ver}")'),
    ]
    for path, needle in checks:
        txt = path.read_text(encoding="utf-8")
        assert needle in txt, f"Missing expected unified version marker {needle!r} in {path}"

    # Verify zero stale v2.0 / v2.1 / v2.2 top-line headers remain in shell_ext/flyout_src/*.cs
    for cs in (SHELL_EXT_DIR / "flyout_src").glob("*.cs"):
        first_line = cs.read_text(encoding="utf-8").splitlines()[0]
        assert not re.search(r"v2\.[012]\.", first_line), f"Stale header in {cs.name}: {first_line}"


if __name__ == "__main__":
    tests = [
        test_palette_sync_check_passes,
        test_desktop_ini_helper_deduplication_and_open_picker,
        test_generated_palette_single_owner_in_cpp_and_cs,
        test_classic_context_menu_wires_open_picker,
        test_diag_log_ring_cap_and_zero_path_privacy,
        test_cli_reset_all_and_diagnostics_isolated,
        test_cli_diagnostics_subprocess_stdout,
        test_unified_v230_version_and_headers,
    ]
    for fn in tests:
        fn()
        print(f"PASS  {fn.__name__}")
    print(f"\nAll {len(tests)} v2.3.0 polish & unification tests PASSED.")
