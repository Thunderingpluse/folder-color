"""
Command-Line Entry Point for Right-Click Context Menu & Automation.

Supports both single-folder commands and batched multi-folder commands (so
selecting N folders in Explorer launches only ONE background Python process).

Usage:
  pythonw engine/cli.py apply "<folder>" <color_slug> [--static] [--preapplied-ico <ico>]
  pythonw engine/cli.py apply-batch <color_slug> <folder1> [folder2 ...] [--preapplied-ico <ico>]
  pythonw engine/cli.py refresh "<folder>"
  pythonw engine/cli.py refresh-batch <folder1> [folder2 ...]
  pythonw engine/cli.py refresh-all
  pythonw engine/cli.py reset "<folder>" [--already-reset]
  pythonw engine/cli.py reset-batch <folder1> [folder2 ...] [--already-reset]
"""

import argparse
import sys
from pathlib import Path

ENGINE_DIR = Path(__file__).resolve().parent
if str(ENGINE_DIR) not in sys.path:
    sys.path.insert(0, str(ENGINE_DIR))


def _start_watcher_if_needed(dynamic: bool) -> None:
    if not dynamic:
        return
    try:
        from watcher import ensure_watcher_running
        ensure_watcher_running(wait=False)
    except Exception:
        pass


def main() -> int:
    parser = argparse.ArgumentParser(description="Fluent Dynamic Folder Icons CLI")
    sub = parser.add_subparsers(dest="cmd", required=True)

    p_apply = sub.add_parser("apply", help="Apply a color to a single folder")
    p_apply.add_argument("folder", help="Target folder path")
    p_apply.add_argument("color", help="Color name or slug (e.g. purple, light_blue, #4F46E5)")
    p_apply.add_argument("--static", action="store_true", help="Use closed static icon instead of dynamic thumbnails")
    p_apply.add_argument("--glass", action="store_true", help="Render translucent frosted-glass folder style")
    p_apply.add_argument("--solid", action="store_true", help="Force classic solid Fluent folder style")
    p_apply.add_argument("--transparency", type=int, default=None, help="Glass transparency level 0..100")
    p_apply.add_argument("--blur", type=int, default=None, help="Glass frosted blur level 0..100")
    p_apply.add_argument("--preapplied-ico", default=None, help="Icon path already applied natively by C++ (avoids duplicate repaint)")

    p_ab = sub.add_parser("apply-batch", help="Apply a color to one or more folders in a single process")
    p_ab.add_argument("color", help="Color name or slug")
    p_ab.add_argument("folders", nargs="+", help="Target folder paths")
    p_ab.add_argument("--static", action="store_true")
    p_ab.add_argument("--glass", action="store_true")
    p_ab.add_argument("--solid", action="store_true")
    p_ab.add_argument("--transparency", type=int, default=None)
    p_ab.add_argument("--blur", type=int, default=None)
    p_ab.add_argument("--preapplied-ico", default=None)

    p_ref = sub.add_parser("refresh", help="Force-refresh a colored folder's thumbnail")
    p_ref.add_argument("folder", help="Target folder path")

    p_rb = sub.add_parser("refresh-batch", help="Force-refresh multiple folders in a single process")
    p_rb.add_argument("folders", nargs="+", help="Target folder paths")

    sub.add_parser("refresh-all", help="Refresh all registered colored folders")

    p_reset = sub.add_parser("reset", help="Reset folder back to default Windows icon")
    p_reset.add_argument("folder", help="Target folder path")
    p_reset.add_argument("--already-reset", action="store_true", help="Skip duplicate shell reset (already done natively)")

    p_reset_b = sub.add_parser("reset-batch", help="Reset multiple folders in a single process")
    p_reset_b.add_argument("folders", nargs="+", help="Target folder paths")
    p_reset_b.add_argument("--already-reset", action="store_true")

    args = parser.parse_args()

    if args.cmd == "reset" and args.already_reset:
        # Fast path: zero PIL / NumPy imports!
        from state import remove_folder_entry
        remove_folder_entry(args.folder, delete_cache=True)
        print(f"Cleaned tracking state for {args.folder}.")
        return 0

    if args.cmd == "reset-batch" and args.already_reset:
        from state import remove_folder_entry
        for f in args.folders:
            remove_folder_entry(f, delete_cache=True)
            print(f"Cleaned tracking state for {f}.")
        return 0

    if args.cmd in ("apply", "apply-batch"):
        from compositor import refresh_folder
        dynamic = not args.static
        glass = True if args.glass else (False if args.solid else None)
        folders = [args.folder] if args.cmd == "apply" else args.folders
        for f in folders:
            _, msg = refresh_folder(
                f,
                color_key=args.color,
                dynamic=dynamic,
                glass=glass,
                glass_transparency=args.transparency,
                glass_blur=args.blur,
                force=True,
                preapplied_ico=args.preapplied_ico,
            )
            print(msg)
        _start_watcher_if_needed(dynamic)
        return 0

    if args.cmd in ("refresh", "refresh-batch"):
        from compositor import refresh_folder
        folders = [args.folder] if args.cmd == "refresh" else args.folders
        for f in folders:
            _, msg = refresh_folder(f, force=True)
            print(msg)
        return 0

    if args.cmd == "refresh-all":
        from compositor import refresh_folder
        from state import list_folder_entries, prune_missing_folders
        prune_missing_folders()
        for entry in list_folder_entries():
            _, msg = refresh_folder(entry["path"], force=True)
            print(f"[{entry['path']}] {msg}")
        return 0

    if args.cmd in ("reset", "reset-batch"):
        from compositor import clear_folder_color
        folders = [args.folder] if args.cmd == "reset" else args.folders
        for f in folders:
            print(clear_folder_color(f))
        return 0

    return 1


if __name__ == "__main__":
    sys.exit(main())
