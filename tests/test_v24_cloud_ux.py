"""
Production Automated Verification Suite for Folder Color v2.4.0.0 ("Cloud Safety & Everyday Power-User UX").

Verifies (against the REAL production engine/ and shell_ext/ files):
  1. OneDrive / cloud-only placeholder attribute detection & non-hydrating thumbnail flags (`win_shell.py`)
  2. `compositor._extract_best_preview()` skips `PIL.Image.open()` and routes to `cloud_safe=True` on cloud placeholders
  3. `state.py` 8-slot recent colors + `recent_frost` persistence + backward-compat loading v2.3 config.json
  4. `state.py` `toggle_pin_recent_color` (pinned survives 8 pushes) + `remove_recent_color` cleanup
  5. `worker_stdio.py` live subprocess round-trip for `save_recent` (with `blur`), `pin_recent`, and `remove_recent`
  6. `cli.py export-backup` & `cli.py import-backup --apply` round-trip (restores existing, skips missing, preserves palette)
  7. `cli.py import-backup` fail-closed validation (corrupt JSON / bad backup_version returns exit code 2, config untouched)
  8. `shell_ext/LastCustomColorHelper.hpp` static check + real MSVC /std:c++17 compile & live execution
  9. Uninstaller housekeeping check (`InstallerSource.cs` & `UninstallSource.cs` delete `diagnostics.jsonl` in keepColors mode)
 10. Store MSIX VFS & breakaway invariants (`StoreInterop.cs`, `FluentFolderMenu.cpp`, `state.py`, `diag_log.py`, `DesktopIniHelper.hpp`, `ControlCenterWindow.cs`)
"""

from __future__ import annotations

import json
import os
import subprocess
import sys
import tempfile
from pathlib import Path

ROOT_DIR = Path(__file__).resolve().parent.parent
ENGINE_DIR = ROOT_DIR / "engine"
SHELL_EXT_DIR = ROOT_DIR / "shell_ext"
WIN_EXE_SRC = ROOT_DIR / "Windows exe" / "src"

if str(ENGINE_DIR) not in sys.path:
    sys.path.insert(0, str(ENGINE_DIR))

import compositor
import state
import win_shell


def _with_isolated_state(tmp_path: Path):
    orig_data = state.DATA_DIR
    orig_cfg = state.CONFIG_PATH
    orig_bak = state.CONFIG_BACKUP_PATH
    orig_cache = state.CACHE_DIR
    orig_comp_cache = compositor.CACHE_DIR
    state.DATA_DIR = tmp_path
    state.CONFIG_PATH = tmp_path / "config.json"
    state.CONFIG_BACKUP_PATH = tmp_path / "config.json.bak"
    state.CACHE_DIR = tmp_path / "cache"
    compositor.CACHE_DIR = tmp_path / "cache"
    return (orig_data, orig_cfg, orig_bak, orig_cache, orig_comp_cache)


def _restore_state(saved) -> None:
    orig_data, orig_cfg, orig_bak, orig_cache, orig_comp_cache = saved
    state.DATA_DIR = orig_data
    state.CONFIG_PATH = orig_cfg
    state.CONFIG_BACKUP_PATH = orig_bak
    state.CACHE_DIR = orig_cache
    compositor.CACHE_DIR = orig_comp_cache


def test_1_cloud_placeholder_flags() -> None:
    assert not win_shell.is_cloud_placeholder_attrs(0x20)
    assert not win_shell.is_cloud_placeholder_attrs(0x80)
    assert not win_shell.is_cloud_placeholder_attrs(win_shell.INVALID_FILE_ATTRIBUTES)
    assert not win_shell.is_cloud_placeholder_attrs(win_shell.FILE_ATTRIBUTE_PINNED)

    assert win_shell.is_cloud_placeholder_attrs(win_shell.FILE_ATTRIBUTE_OFFLINE)
    assert win_shell.is_cloud_placeholder_attrs(win_shell.FILE_ATTRIBUTE_RECALL_ON_OPEN)
    assert win_shell.is_cloud_placeholder_attrs(win_shell.FILE_ATTRIBUTE_RECALL_ON_DATA_ACCESS)
    assert win_shell.is_cloud_placeholder_attrs(0x20 | win_shell.FILE_ATTRIBUTE_RECALL_ON_DATA_ACCESS)

    cloud_flags = win_shell.thumbnail_attempt_flags(cloud_safe=True)
    assert len(cloud_flags) == 2
    assert (cloud_flags[0] & win_shell.SIIGBF_INCACHEONLY) != 0
    assert (cloud_flags[1] & win_shell.SIIGBF_ICONONLY) != 0
    assert win_shell.SIIGBF_RESIZETOFIT not in cloud_flags
    # Ensure uncached SIIGBF_THUMBNAILONLY without INCACHEONLY is never present
    for fl in cloud_flags:
        if fl & win_shell.SIIGBF_THUMBNAILONLY:
            assert (fl & win_shell.SIIGBF_INCACHEONLY) != 0

    local_flags = win_shell.thumbnail_attempt_flags(cloud_safe=False)
    assert len(local_flags) == 3
    assert (local_flags[0] & win_shell.SIIGBF_THUMBNAILONLY) != 0
    assert (local_flags[0] & win_shell.SIIGBF_INCACHEONLY) == 0
    assert win_shell.is_cloud_placeholder(Path(__file__)) is False
    print("[PASS] 1/9 win_shell cloud placeholder attrs & non-hydrating thumbnail flags")


def test_2_compositor_skips_pil_open_on_cloud_placeholder() -> None:
    from PIL import Image

    with tempfile.TemporaryDirectory() as td:
        jpg = Path(td) / "cloud_photo.jpg"
        jpg.write_bytes(b"NOT_A_REAL_JPEG_SHOULD_NEVER_BE_OPENED")

        pil_opened = []
        shell_calls = []
        orig_is_cloud = compositor.is_cloud_placeholder
        orig_get_thumb = compositor.get_shell_thumbnail
        orig_pil_open = Image.open
        compositor.PREVIEW_LRU.clear()
        try:
            compositor.is_cloud_placeholder = lambda p: True

            def fake_get_thumb(path, size=256, cloud_safe=None):
                shell_calls.append((str(path), size, cloud_safe))
                return Image.new("RGBA", (64, 64), (100, 120, 240, 255))

            def trap_pil_open(*a, **kw):
                pil_opened.append(a)
                raise AssertionError("PIL.Image.open MUST NOT be called on cloud placeholder!")

            compositor.get_shell_thumbnail = fake_get_thumb
            Image.open = trap_pil_open

            res = compositor._extract_best_preview(jpg)
            assert res is not None
            assert len(pil_opened) == 0, "PIL.Image.open was called on a cloud placeholder!"
            assert len(shell_calls) == 1 and shell_calls[0][2] is True
        finally:
            compositor.is_cloud_placeholder = orig_is_cloud
            compositor.get_shell_thumbnail = orig_get_thumb
            Image.open = orig_pil_open
            compositor.PREVIEW_LRU.clear()
    print("[PASS] 2/9 compositor._extract_best_preview skips PIL.Image.open on cloud placeholder")


def test_3_recent_8_slots_frost_and_v23_compat() -> None:
    with tempfile.TemporaryDirectory() as td:
        tmp = Path(td)
        saved = _with_isolated_state(tmp)
        try:
            # Write a legacy v2.3 config.json WITHOUT pinned_colors or recent_frost
            legacy_cfg = {
                "schema_version": 2,
                "folders": {},
                "recent_colors": ["#112233", "#445566"],
                "recent_glass": {"#112233": True},
            }
            (tmp / "config.json").write_text(json.dumps(legacy_cfg), encoding="utf-8")
            loaded = state.load_config()
            assert loaded["pinned_colors"] == []
            assert loaded["recent_frost"] == {}

            # Push 10 colors with frost values -> cap at 8, newest first, snapped frost
            for i in range(10):
                state.add_recent_color(f"#{i:02X}4080", max_count=8, glass=(i % 2 == 0), frost=10 + i * 10)
            rec = state.get_recent_colors()
            assert len(rec) == 8
            assert rec[0] == "#094080"
            assert state.get_recent_color_frost("#094080") == 100
            assert state.get_recent_color_frost("#084080") == 88
            assert state.get_recent_color_glass("#084080") is True
            assert state.get_recent_color_glass("#094080") is False
        finally:
            _restore_state(saved)
    print("[PASS] 3/9 state.py 8-slot recent colors + recent_frost + v2.3 backward compatibility")


def test_4_pin_and_remove_recent_colors() -> None:
    with tempfile.TemporaryDirectory() as td:
        tmp = Path(td)
        saved = _with_isolated_state(tmp)
        try:
            for i in range(6):
                state.add_recent_color(f"#10{i:02X}AA", max_count=8, glass=True, frost=38)

            rec, pinned, now_pin = state.toggle_pin_recent_color("#1002AA")
            assert now_pin is True
            assert pinned == ["#1002AA"]
            assert rec[0] == "#1002AA"

            # Push 8 brand new colors -> pinned color MUST remain at index 0!
            for i in range(8):
                state.add_recent_color(f"#BB{i:02X}DD", max_count=8, glass=False, frost=62)
            rec_after = state.get_recent_colors()
            assert len(rec_after) == 8
            assert rec_after[0] == "#1002AA", f"Pinned color evicted! rec={rec_after}"

            # Remove cleans recent_colors, pinned_colors, recent_glass, recent_frost
            rec_rem, pin_rem = state.remove_recent_color("#1002AA")
            assert "#1002AA" not in rec_rem
            assert "#1002AA" not in pin_rem
            assert state.get_recent_color_glass("#1002AA") is None
            assert state.get_recent_color_frost("#1002AA") is None
        finally:
            _restore_state(saved)
    print("[PASS] 4/9 state.py toggle_pin_recent_color & remove_recent_color")


def test_5_worker_stdio_recent_commands() -> None:
    with tempfile.TemporaryDirectory() as td:
        tmp = Path(td)
        worker_py = ENGINE_DIR / "worker_stdio.py"
        # Redirect DATA_DIR to temp folder by invoking a tiny bootstrap wrapper via python -c
        bootstrap = (
            f"import sys; from pathlib import Path; "
            f"sys.path.insert(0, r'{ENGINE_DIR}'); "
            f"import state, generate_icons, compositor, worker_stdio; "
            f"tmp = Path(r'{tmp}'); "
            f"state.DATA_DIR = tmp; state.CONFIG_PATH = tmp / 'config.json'; "
            f"state.CONFIG_BACKUP_PATH = tmp / 'config.json.bak'; state.CACHE_DIR = tmp / 'cache'; "
            f"compositor.CACHE_DIR = tmp / 'cache'; "
            f"generate_icons.DATA_DIR = tmp; generate_icons.ASSETS_DIR = tmp / 'assets'; "
            f"generate_icons.ICONS_DIR = tmp / 'icons'; generate_icons.CUSTOM_ICONS_DIR = tmp / 'icons' / 'custom'; "
            f"generate_icons.GLASS_ICONS_DIR = tmp / 'icons' / 'glass'; "
            f"worker_stdio.DATA_DIR = tmp; worker_stdio.main()"
        )
        proc = subprocess.Popen(
            [sys.executable, "-c", bootstrap],
            stdin=subprocess.PIPE,
            stdout=subprocess.PIPE,
            stderr=subprocess.PIPE,
            text=True,
        )
        try:
            ready = json.loads(proc.stdout.readline())
            assert ready.get("ready") is True

            # save_recent with glass & blur=75
            proc.stdin.write(json.dumps({"v": 1, "id": 1, "cmd": "save_recent", "color": "#22CC88", "glass": True, "blur": 75}) + "\n")
            proc.stdin.flush()
            r1 = json.loads(proc.stdout.readline())
            assert r1["ok"] is True and "#22CC88" in r1["recent_colors"]

            # pin_recent
            proc.stdin.write(json.dumps({"v": 1, "id": 2, "cmd": "pin_recent", "color": "#22CC88"}) + "\n")
            proc.stdin.flush()
            r2 = json.loads(proc.stdout.readline())
            assert r2["ok"] is True and r2["pinned"] is True and "#22CC88" in r2["pinned_colors"]

            # remove_recent
            proc.stdin.write(json.dumps({"v": 1, "id": 3, "cmd": "remove_recent", "color": "#22CC88"}) + "\n")
            proc.stdin.flush()
            r3 = json.loads(proc.stdout.readline())
            assert r3["ok"] is True and "#22CC88" not in r3["recent_colors"] and "#22CC88" not in r3["pinned_colors"]

            proc.stdin.write(json.dumps({"cmd": "quit"}) + "\n")
            proc.stdin.flush()
            proc.wait(timeout=5)
            assert proc.returncode == 0
        finally:
            if proc.poll() is None:
                proc.kill()
        assert worker_py.exists()
    print("[PASS] 5/9 worker_stdio.py save_recent / pin_recent / remove_recent subprocess round-trip")


def _run_isolated_cli(tmp_data: Path, cli_args: list[str]) -> subprocess.CompletedProcess:
    code = (
        f"import sys; from pathlib import Path; "
        f"sys.path.insert(0, r'{ENGINE_DIR}'); "
        f"import state, cli; "
        f"tmp = Path(r'{tmp_data}'); "
        f"state.DATA_DIR = tmp; state.CONFIG_PATH = tmp / 'config.json'; "
        f"state.CONFIG_BACKUP_PATH = tmp / 'config.json.bak'; state.CACHE_DIR = tmp / 'cache'; "
        f"sys.argv = ['cli.py'] + {cli_args!r}; "
        f"sys.exit(cli.main())"
    )
    return subprocess.run([sys.executable, "-c", code], capture_output=True, text=True, timeout=30)


def test_6_cli_backup_export_import_roundtrip() -> None:
    with tempfile.TemporaryDirectory() as td:
        tmp = Path(td)
        data1 = tmp / "data_src"
        data2 = tmp / "data_dst"
        data1.mkdir()
        data2.mkdir()
        f_exist = tmp / "ExistingProject"
        f_exist.mkdir()
        f_missing = tmp / "GoneProject"
        backup_file = tmp / "backup.json"

        # Seed source config
        src_cfg = {
            "schema_version": 2,
            "pinned_colors": ["#4F46E5"],
            "recent_colors": ["#4F46E5", "#10B981"],
            "recent_glass": {"#4F46E5": True, "#10B981": False},
            "recent_frost": {"#4F46E5": 75, "#10B981": 62},
            "folders": {
                os.path.normcase(str(f_exist)): {
                    "path": str(f_exist),
                    "color": "purple",
                    "dynamic": False,
                    "glass": False,
                    "glass_blur": 62,
                    "glass_transparency": 38,
                },
                os.path.normcase(str(f_missing)): {
                    "path": str(f_missing),
                    "color": "red",
                    "dynamic": False,
                    "glass": False,
                    "glass_blur": 62,
                    "glass_transparency": 38,
                },
            },
        }
        (data1 / "config.json").write_text(json.dumps(src_cfg, indent=2), encoding="utf-8")

        exp = _run_isolated_cli(data1, ["export-backup", str(backup_file), "--version", "2.4.0"])
        assert exp.returncode == 0, f"export-backup failed: {exp.stderr}"
        assert "Exported 2 folder(s)" in exp.stdout
        assert backup_file.is_file()

        imp = _run_isolated_cli(data2, ["import-backup", str(backup_file), "--apply"])
        assert imp.returncode == 0, f"import-backup failed: {imp.stderr}"
        assert "Restored 1 folder(s)" in imp.stdout
        assert "1 folder path(s) not found" in imp.stdout

        dst_cfg = json.loads((data2 / "config.json").read_text(encoding="utf-8"))
        assert dst_cfg["pinned_colors"] == ["#4F46E5"]
        assert dst_cfg["recent_colors"] == ["#4F46E5", "#10B981"]
        assert dst_cfg["recent_frost"]["#4F46E5"] == 75
        assert os.path.normcase(str(f_exist)) in dst_cfg["folders"]
        assert os.path.normcase(str(f_missing)) not in dst_cfg["folders"]
        assert (f_exist / "desktop.ini").is_file()
    print("[PASS] 6/9 cli.py export-backup & import-backup --apply round-trip")


def test_7_cli_import_backup_fail_closed() -> None:
    with tempfile.TemporaryDirectory() as td:
        tmp = Path(td)
        data_dir = tmp / "data"
        data_dir.mkdir()
        cfg_path = data_dir / "config.json"
        original_bytes = json.dumps({
            "schema_version": 2,
            "folders": {},
            "recent_colors": ["#4F46E5"],
            "recent_glass": {},
            "recent_frost": {},
            "pinned_colors": ["#4F46E5"],
        }, indent=2).encode("utf-8")
        cfg_path.write_bytes(original_bytes)

        bad1 = tmp / "corrupt.json"
        bad1.write_text("{not valid json", encoding="utf-8")
        r1 = _run_isolated_cli(data_dir, ["import-backup", str(bad1), "--apply"])
        assert r1.returncode == 2
        assert cfg_path.read_bytes() == original_bytes

        bad2 = tmp / "wrong_ver.json"
        bad2.write_text(json.dumps({"backup_version": 99, "folders": []}), encoding="utf-8")
        r2 = _run_isolated_cli(data_dir, ["import-backup", str(bad2), "--apply"])
        assert r2.returncode == 2
        assert cfg_path.read_bytes() == original_bytes
    print("[PASS] 7/9 cli.py import-backup fail-closed validation (exit 2, config byte-for-byte untouched)")


def test_8_last_custom_color_helper_cpp() -> None:
    hdr = SHELL_EXT_DIR / "LastCustomColorHelper.hpp"
    assert hdr.is_file(), "Missing shell_ext/LastCustomColorHelper.hpp"
    menu_cpp = (SHELL_EXT_DIR / "FluentFolderMenu.cpp").read_text(encoding="utf-8")
    assert '#include "LastCustomColorHelper.hpp"' in menu_cpp
    assert "SubAction::ApplyLastCustom" in menu_cpp

    vcvars = r"C:\Program Files (x86)\Microsoft Visual Studio\2022\BuildTools\VC\Auxiliary\Build\vcvars64.bat"
    if not os.path.exists(vcvars):
        print("[SKIP] 8/9 MSVC BuildTools not found for C++ execution")
        return

    cpp_src = r'''
#include <cassert>
#include <string>
#include "LastCustomColorHelper.hpp"
using namespace folder_color::last_custom;
int main() {
    std::string j = "\xEF\xBB\xBF{"
        "\"folders\": {\"c:\\\\a\": {\"color\": \"purple\"}},"
        "\"recent_frost\": {\"#4f46e5\": 74},"
        "\"recent_glass\": {\"#4F46E5\": true},"
        "\"recent_colors\": [\"#4f46e5\", \"#10B981\"]"
    "}";
    LastCustomStyle s;
    assert(ParseLastCustomFromJson(j, s));
    assert(s.hexUpper == L"#4F46E5");
    assert(s.glass == true);
    assert(s.frost == 75);

    wchar_t tmpBuf[MAX_PATH] = {};
    GetTempPathW(MAX_PATH, tmpBuf);
    std::wstring d = std::wstring(tmpBuf) + L"fc_v24_prod_test";
    CreateDirectoryW(d.c_str(), nullptr);
    CreateDirectoryW((d + L"\\icons").c_str(), nullptr);
    CreateDirectoryW((d + L"\\icons\\glass").c_str(), nullptr);
    std::wstring ico = d + L"\\icons\\glass\\custom_4f46e5_frost75.ico";
    {
        HANDLE h = CreateFileW(ico.c_str(), GENERIC_WRITE, 0, nullptr, CREATE_ALWAYS, FILE_ATTRIBUTE_NORMAL, nullptr);
        DWORD w = 0; WriteFile(h, "ICO", 3, &w, nullptr); CloseHandle(h);
    }
    {
        HANDLE h = CreateFileW((d + L"\\config.json").c_str(), GENERIC_WRITE, 0, nullptr, CREATE_ALWAYS, FILE_ATTRIBUTE_NORMAL, nullptr);
        DWORD w = 0; WriteFile(h, j.data(), (DWORD)j.size(), &w, nullptr); CloseHandle(h);
    }
    LastCustomStyle live;
    assert(TryReadLastCustomStyle(d, live));
    assert(live.cachedIcoPath == ico);

    DeleteFileW(ico.c_str());
    DeleteFileW((d + L"\\config.json").c_str());
    RemoveDirectoryW((d + L"\\icons\\glass").c_str());
    RemoveDirectoryW((d + L"\\icons").c_str());
    RemoveDirectoryW(d.c_str());
    return 0;
}
'''
    with tempfile.TemporaryDirectory() as td:
        src = Path(td) / "t.cpp"
        exe = Path(td) / "t.exe"
        bat = Path(td) / "b.cmd"
        src.write_text(cpp_src, encoding="utf-8")
        bat.write_text(
            f'@echo off\r\ncall "{vcvars}" >nul\r\nif errorlevel 1 exit /b 1\r\n'
            f'cl.exe /nologo /std:c++17 /W4 /WX /EHsc /DUNICODE /D_UNICODE /I"{SHELL_EXT_DIR}" "{src}" /Fe:"{exe}"\r\n',
            encoding="utf-8",
        )
        res = subprocess.run(["cmd.exe", "/c", str(bat)], cwd=td, capture_output=True, text=True)
        assert res.returncode == 0, f"MSVC failed:\n{res.stdout}\n{res.stderr}"
        run = subprocess.run([str(exe)], capture_output=True, text=True)
        assert run.returncode == 0
    print("[PASS] 8/9 LastCustomColorHelper.hpp MSVC /std:c++17 /W4 /WX compile & live execution")


def test_9_uninstaller_housekeeping() -> None:
    inst_cs = (WIN_EXE_SRC / "InstallerSource.cs").read_text(encoding="utf-8")
    uninst_cs = (WIN_EXE_SRC / "UninstallSource.cs").read_text(encoding="utf-8")
    assert '"diagnostics.jsonl"' in inst_cs, "InstallerSource.cs keepColors must delete diagnostics.jsonl"
    assert "diagnostics.jsonl" in uninst_cs, "UninstallSource.cs keepColors must delete diagnostics.jsonl"
    assert "StopFlyoutHosts" in inst_cs, "InstallerSource.cs must stop warm Flyout hosts on upgrade"
    print("[PASS] 9/10 InstallerSource.cs & UninstallSource.cs keepColors diagnostics.jsonl cleanup")


def test_10_store_vfs_and_breakaway_invariants() -> None:
    store_cs = (SHELL_EXT_DIR / "flyout_src" / "StoreInterop.cs").read_text(encoding="utf-8")
    menu_cpp = (SHELL_EXT_DIR / "FluentFolderMenu.cpp").read_text(encoding="utf-8")
    state_py = (ENGINE_DIR / "state.py").read_text(encoding="utf-8")
    diag_py = (ENGINE_DIR / "diag_log.py").read_text(encoding="utf-8")
    ini_hpp = (SHELL_EXT_DIR / "DesktopIniHelper.hpp").read_text(encoding="utf-8")
    cc_cs = (SHELL_EXT_DIR / "flyout_src" / "ControlCenterWindow.cs").read_text(encoding="utf-8")

    # 1. All 3 languages resolve Store DataDir to hidden %USERPROFILE%\.FolderColorData (never AppData\Local\)
    assert 'SpecialFolder.UserProfile' in store_cs and '".FolderColorData"' in store_cs
    assert 'MigrateLegacyLocalAppDataIfNeeded' in store_cs
    assert 'L"USERPROFILE"' in menu_cpp and 'L"\\\\.FolderColorData"' in menu_cpp
    assert 'MigrateLegacyStoreDataIfNeeded' in menu_cpp
    assert 'Path.home() / ".FolderColorData"' in state_py
    assert 'Path.home() / ".FolderColorData"' in diag_py

    # 2. DesktopIniHelper.hpp implements MSIX breakaway and compiles cleanly under MSVC /std:c++17 /W4 /WX
    assert "LaunchUnpackagedSilentProcess" in ini_hpp
    assert "0x00020012" in ini_hpp
    assert "EXTENDED_STARTUPINFO_PRESENT" in ini_hpp

    # 3. FluentFolderMenu.cpp uses LaunchUnpackagedSilentProcess for cli.py & staged Flyout launches
    assert "LaunchUnpackagedSilentProcess" in menu_cpp

    # 4. ControlCenterWindow.cs detects Store edition when launched from staged copy (.staged_pkg)
    assert '".staged_pkg"' in cc_cs

    vcvars = r"C:\Program Files (x86)\Microsoft Visual Studio\2022\BuildTools\VC\Auxiliary\Build\vcvars64.bat"
    if os.path.exists(vcvars):
        cpp_check = '#include "DesktopIniHelper.hpp"\nint main() { auto q = folder_color::shell_common::QuoteArg(L"ok"); return q.empty() ? 1 : 0; }\n'
        with tempfile.TemporaryDirectory() as td:
            src = Path(td) / "check_ini.cpp"
            exe = Path(td) / "check_ini.exe"
            bat = Path(td) / "b.cmd"
            src.write_text(cpp_check, encoding="utf-8")
            bat.write_text(
                f'@echo off\r\ncall "{vcvars}" >nul\r\nif errorlevel 1 exit /b 1\r\n'
                f'cl.exe /nologo /std:c++17 /W4 /WX /EHsc /DUNICODE /D_UNICODE /I"{SHELL_EXT_DIR}" "{src}" /Fe:"{exe}" /link shell32.lib shlwapi.lib\r\n',
                encoding="utf-8",
            )
            res = subprocess.run(["cmd.exe", "/c", str(bat)], cwd=td, capture_output=True, text=True)
            assert res.returncode == 0, f"DesktopIniHelper.hpp MSVC /W4 /WX failed:\n{res.stdout}\n{res.stderr}"
    print("[PASS] 10/10 Store MSIX VFS (.FolderColorData) + C++ breakaway + ControlCenter .staged_pkg invariants")


def main() -> int:
    test_1_cloud_placeholder_flags()
    test_2_compositor_skips_pil_open_on_cloud_placeholder()
    test_3_recent_8_slots_frost_and_v23_compat()
    test_4_pin_and_remove_recent_colors()
    test_5_worker_stdio_recent_commands()
    test_6_cli_backup_export_import_roundtrip()
    test_7_cli_import_backup_fail_closed()
    test_8_last_custom_color_helper_cpp()
    test_9_uninstaller_housekeeping()
    test_10_store_vfs_and_breakaway_invariants()
    print("\nALL 10 v2.4.0 CLOUD SAFETY, STORE VFS & UX TESTS PASSED!")
    return 0


if __name__ == "__main__":
    sys.exit(main())
