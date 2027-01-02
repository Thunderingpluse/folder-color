"""
Windows Explorer Context Menu (Both Modern Win11 + Classic HKCU) & Startup Manager.

Supports TWO complementary right-click menus:
  1. Modern Windows 11 Top-Level Menu (Sparse MSIX + native IExplorerCommand DLL):
     Appears directly on the FIRST right-click in Windows 11 (no Shift key!).
  2. Classic HKCU Registry Menu (no Admin needed):
     Appears in Classic Explorer menu / Shift+Right-Click / Show more options.
"""

import subprocess
import sys
import winreg
from pathlib import Path

ENGINE_DIR = Path(__file__).resolve().parent
ROOT_DIR = ENGINE_DIR.parent
SHELL_EXT_DIR = ROOT_DIR / "shell_ext"
if str(ENGINE_DIR) not in sys.path:
    sys.path.insert(0, str(ENGINE_DIR))

ICONS_DIR = ROOT_DIR / "icons"

from palette import PALETTE
from watcher import get_pythonw_executable

MENU_KEY_NAME = "FluentFolderColor"
RUN_VALUE_NAME = "FluentFolderIconsWatcher"
MODERN_PKG_PREFIX = "FluentDynamicFolderIcons.ShellExt_"

SHELL_TARGETS = [
    (r"Software\Classes\Directory\shell", "%1"),
    (r"Software\Classes\Directory\Background\shell", "%V"),
]


def _delete_tree(root_hive, subkey_path: str) -> None:
    try:
        with winreg.OpenKey(root_hive, subkey_path, 0, winreg.KEY_READ | winreg.KEY_WRITE) as key:
            while True:
                try:
                    child = winreg.EnumKey(key, 0)
                except OSError:
                    break
                _delete_tree(root_hive, f"{subkey_path}\\{child}")
        winreg.DeleteKey(root_hive, subkey_path)
    except FileNotFoundError:
        pass


def _add_subitem(
    parent_shell_path: str,
    key_name: str,
    label: str,
    command: str,
    icon_path: str = "",
    sep_after: bool = False,
) -> None:
    item_path = f"{parent_shell_path}\\{key_name}"
    with winreg.CreateKey(winreg.HKEY_CURRENT_USER, item_path) as k:
        winreg.SetValueEx(k, "MUIVerb", 0, winreg.REG_SZ, label)
        if icon_path:
            winreg.SetValueEx(k, "Icon", 0, winreg.REG_SZ, icon_path)
        if sep_after:
            winreg.SetValueEx(k, "CommandFlags", 0, winreg.REG_DWORD, 0x40)
    with winreg.CreateKey(winreg.HKEY_CURRENT_USER, f"{item_path}\\command") as cmd_k:
        winreg.SetValueEx(cmd_k, "", 0, winreg.REG_SZ, command)


# --- Classic HKCU Context Menu ---
def is_context_menu_installed() -> bool:
    try:
        with winreg.OpenKey(
            winreg.HKEY_CURRENT_USER,
            f"{SHELL_TARGETS[0][0]}\\{MENU_KEY_NAME}",
            0,
            winreg.KEY_READ,
        ):
            return True
    except FileNotFoundError:
        return False


def install_context_menu() -> None:
    pythonw = get_pythonw_executable()
    cli_py = str((ENGINE_DIR / "cli.py").resolve())
    flyout_exe = (SHELL_EXT_DIR / "FluentColorFlyout.exe").resolve()
    quick_exe = (SHELL_EXT_DIR / "FluentQuickApply.exe").resolve()
    main_icon = str((ICONS_DIR / "Purple.ico").resolve())

    for base_path, arg_token in SHELL_TARGETS:
        menu_root = f"{base_path}\\{MENU_KEY_NAME}"
        _delete_tree(winreg.HKEY_CURRENT_USER, menu_root)

        with winreg.CreateKey(winreg.HKEY_CURRENT_USER, menu_root) as k:
            winreg.SetValueEx(k, "MUIVerb", 0, winreg.REG_SZ, "Folder Color")
            winreg.SetValueEx(k, "Icon", 0, winreg.REG_SZ, main_icon)
            winreg.SetValueEx(k, "SubCommands", 0, winreg.REG_SZ, "")

        sub_shell = f"{menu_root}\\shell"
        for idx, color in enumerate(PALETTE, start=10):
            ico_file = str((ICONS_DIR / f"{color.name}.ico").resolve())
            apply_cmd = (
                f'"{quick_exe}" apply "{arg_token}" "{ico_file}" {color.slug}'
                if quick_exe.exists()
                else f'"{pythonw}" "{cli_py}" apply "{arg_token}" {color.slug}'
            )
            _add_subitem(
                sub_shell,
                f"{idx:02d}_{color.slug}",
                color.name,
                apply_cmd,
                icon_path=ico_file,
                sep_after=(idx == 10 + len(PALETTE) - 1),
            )

        picker_cmd = (
            f'"{quick_exe}" open-picker "{arg_token}"'
            if quick_exe.exists()
            else f'"{flyout_exe}" "{arg_token}"'
        )
        _add_subitem(
            sub_shell,
            "90_OpenPicker",
            "Custom Color...",
            picker_cmd,
            icon_path=main_icon,
        )
        _add_subitem(
            sub_shell,
            "91_Refresh",
            "Refresh Dynamic Thumbnail",
            f'"{pythonw}" "{cli_py}" refresh "{arg_token}"',
            icon_path="shell32.dll,-16739",
        )
        reset_cmd = (
            f'"{quick_exe}" reset "{arg_token}"'
            if quick_exe.exists()
            else f'"{pythonw}" "{cli_py}" reset "{arg_token}"'
        )
        _add_subitem(
            sub_shell,
            "92_Reset",
            "Reset to Default Folder",
            reset_cmd,
            icon_path="imageres.dll,-3",
        )


def uninstall_context_menu() -> None:
    for base_path, _ in SHELL_TARGETS:
        _delete_tree(winreg.HKEY_CURRENT_USER, f"{base_path}\\{MENU_KEY_NAME}")


# --- Native Windows 11 Modern Context Menu (Sparse MSIX) ---
def is_modern_menu_installed() -> bool:
    """Fast (<1ms) registry check for the registered Sparse MSIX shell extension."""
    repo_path = r"Software\Classes\Local Settings\Software\Microsoft\Windows\CurrentVersion\AppModel\Repository\Packages"
    try:
        with winreg.OpenKey(winreg.HKEY_CURRENT_USER, repo_path, 0, winreg.KEY_READ) as k:
            i = 0
            while True:
                try:
                    name = winreg.EnumKey(k, i)
                except OSError:
                    break
                if name.startswith(MODERN_PKG_PREFIX):
                    return True
                i += 1
    except FileNotFoundError:
        pass
    return False


def install_modern_menu(restart_explorer: bool = True) -> tuple[bool, str]:
    script = SHELL_EXT_DIR / "install_modern_menu.ps1"
    if not script.exists():
        return False, f"Missing installer script: {script}"
    args = ["powershell.exe", "-NoProfile", "-ExecutionPolicy", "Bypass", "-File", str(script)]
    if not restart_explorer:
        args.append("-SkipExplorerRestart")
    res = subprocess.run(args, capture_output=True, text=True)
    if res.returncode == 0:
        return True, "Windows 11 Modern right-click menu installed!"
    err = (res.stderr or res.stdout or "Unknown error").strip()
    return False, f"Modern menu install failed: {err}"


def uninstall_modern_menu() -> tuple[bool, str]:
    script = SHELL_EXT_DIR / "uninstall_modern_menu.ps1"
    if not script.exists():
        return False, f"Missing uninstaller script: {script}"
    res = subprocess.run(
        ["powershell.exe", "-NoProfile", "-ExecutionPolicy", "Bypass", "-File", str(script)],
        capture_output=True,
        text=True,
    )
    if res.returncode == 0:
        return True, "Windows 11 Modern right-click menu removed."
    err = (res.stderr or res.stdout or "Unknown error").strip()
    return False, f"Modern menu uninstall failed: {err}"


# --- Windows Startup Toggle ---
def is_startup_enabled() -> bool:
    try:
        with winreg.OpenKey(
            winreg.HKEY_CURRENT_USER,
            r"Software\Microsoft\Windows\CurrentVersion\Run",
            0,
            winreg.KEY_READ,
        ) as k:
            winreg.QueryValueEx(k, RUN_VALUE_NAME)
            return True
    except FileNotFoundError:
        return False


def set_startup_enabled(enabled: bool) -> None:
    run_path = r"Software\Microsoft\Windows\CurrentVersion\Run"
    with winreg.CreateKey(winreg.HKEY_CURRENT_USER, run_path) as k:
        if enabled:
            watcher_exe = (SHELL_EXT_DIR / "FolderColorWatcher.exe").resolve()
            if watcher_exe.exists():
                cmd = f'"{watcher_exe}"'
            else:
                pythonw = get_pythonw_executable()
                watcher_py = str((ENGINE_DIR / "watcher.py").resolve())
                cmd = f'"{pythonw}" "{watcher_py}"'
            winreg.SetValueEx(k, RUN_VALUE_NAME, 0, winreg.REG_SZ, cmd)
        else:
            try:
                winreg.DeleteValue(k, RUN_VALUE_NAME)
            except FileNotFoundError:
                pass


if __name__ == "__main__":
    cmd = sys.argv[1].lower() if len(sys.argv) > 1 else "install"
    if cmd == "install":
        install_context_menu()
        print("Installed Classic 'Folder Color' right-click menu (Current User).")
    elif cmd == "uninstall":
        uninstall_context_menu()
        print("Removed Classic 'Folder Color' right-click menu.")
    elif cmd == "install-modern":
        ok, msg = install_modern_menu(restart_explorer=True)
        print(msg)
        sys.exit(0 if ok else 1)
    elif cmd == "uninstall-modern":
        ok, msg = uninstall_modern_menu()
        print(msg)
        sys.exit(0 if ok else 1)
    elif cmd == "startup-on":
        set_startup_enabled(True)
        print("Enabled automatic dynamic thumbnail watcher at Windows login.")
    elif cmd == "startup-off":
        set_startup_enabled(False)
        print("Disabled automatic watcher at Windows login.")
    else:
        print("Usage: context_menu.py [install|uninstall|install-modern|uninstall-modern|startup-on|startup-off]")
