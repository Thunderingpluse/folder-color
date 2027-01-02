"""
Command-Line Entry Point for Right-Click Context Menu & Automation (v2.4.0).

Supports single-folder commands, batched multi-folder commands (using the
4-stage parallel batch pipeline with coalesced Explorer repaints & single
config_transaction()), disk cache pruning, reset-all, backup export/import,
and privacy-safe diagnostics.

Usage:
  pythonw engine/cli.py apply "<folder>" <color_slug> [--static] [--preapplied-ico <ico>]
  pythonw engine/cli.py apply-batch <color_slug> <folder1> [folder2 ...] [--preapplied-ico <ico>]
  pythonw engine/cli.py refresh "<folder>"
  pythonw engine/cli.py refresh-batch <folder1> [folder2 ...]
  pythonw engine/cli.py refresh-all
  pythonw engine/cli.py reset "<folder>" [--already-reset]
  pythonw engine/cli.py reset-batch <folder1> [folder2 ...] [--already-reset]
  pythonw engine/cli.py reset-all
  pythonw engine/cli.py cache-prune [--max-mb 50] [--max-icos 128] [--dry-run]
  pythonw engine/cli.py export-backup "<dest.json>" [--version 2.4.0]
  pythonw engine/cli.py import-backup "<src.json>" [--apply]
  pythonw engine/cli.py diagnostics [--version 2.4.0] [--edition Standalone]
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

    sub.add_parser("reset-all", help="Reset all registered colored folders back to default Windows icons")

    p_prune = sub.add_parser("cache-prune", help="Prune unprotected generated icon/layer caches within disk budget")
    p_prune.add_argument("--max-mb", type=float, default=50.0, help="Maximum unprotected generated cache size in MB (default: 50)")
    p_prune.add_argument("--max-icos", type=int, default=128, help="Maximum unprotected generated .ico file count (default: 128)")
    p_prune.add_argument("--dry-run", action="store_true", help="Inspect without deleting any files")

    p_exp = sub.add_parser("export-backup", help="Export colored folders & saved palette to a portable JSON backup")
    p_exp.add_argument("dest", help="Destination JSON file path")
    p_exp.add_argument("--version", default="2.4.0", help="App version string")

    p_imp = sub.add_parser("import-backup", help="Validate & restore colored folders & saved palette from backup JSON")
    p_imp.add_argument("src", help="Source backup JSON file path")
    p_imp.add_argument("--apply", action="store_true", help="Re-apply colors to folders that exist on this PC")

    p_diag = sub.add_parser("diagnostics", help="Emit privacy-safe JSON diagnostics bundle (zero personal paths)")
    p_diag.add_argument("--version", default="2.4.0", help="App version string")
    p_diag.add_argument("--edition", default="Standalone", help="App edition (Microsoft Store or Standalone)")
    p_diag.add_argument("--limit", type=int, default=25, help="Maximum recent diagnostic events to include")

    args = parser.parse_args()

    if args.cmd == "export-backup":
        # Fast path: zero PIL / NumPy imports!
        from state import export_backup_file
        payload = export_backup_file(args.dest, app_version=args.version)
        print(
            f"Exported {len(payload.get('folders', []))} folder(s) and "
            f"{len(payload.get('recent_colors', []))} saved color(s)."
        )
        return 0

    if args.cmd == "import-backup":
        # Fail-closed validation first (zero PIL / NumPy imports if invalid!)
        from state import BackupValidationError, import_backup_state, load_and_validate_backup
        try:
            clean = load_and_validate_backup(args.src)
        except BackupValidationError as exc:
            print(f"Invalid backup file: {exc}", file=sys.stderr)
            return 2
        existing, missing = import_backup_state(clean)
        restored_count = 0
        any_dynamic = False
        if args.apply and existing:
            from collections import defaultdict
            from compositor import refresh_folders_batch

            groups = defaultdict(list)
            for entry in existing:
                key = (
                    entry["color"],
                    bool(entry["dynamic"]),
                    bool(entry["glass"]),
                    int(entry["glass_blur"]),
                )
                groups[key].append(entry["path"])
                if entry["dynamic"]:
                    any_dynamic = True

            for (color_key, dyn, glass_flag, blur_pct), grp_paths in groups.items():
                outcomes = refresh_folders_batch(
                    grp_paths,
                    color_key=color_key,
                    dynamic=dyn,
                    glass=glass_flag,
                    glass_transparency=100 - blur_pct,
                    glass_blur=blur_pct,
                    force=True,
                    record_recent=False,
                )
                restored_count += sum(1 for _, ok, _ in outcomes if ok)
            _start_watcher_if_needed(any_dynamic)
        print(
            f"Restored {restored_count} folder(s) and {len(clean.get('recent_colors', []))} saved color(s) "
            f"({len(missing)} folder path(s) not found on this PC)."
        )
        return 0

    if args.cmd == "diagnostics":
        # Fast path: zero PIL / NumPy imports!
        from cache_store import prune_generated_caches
        from diag_log import DIAG_LOG_PATH, build_privacy_safe_diagnostics
        from state import DATA_DIR, load_config
        from watcher import is_watcher_running
        cfg = load_config()
        rep = prune_generated_caches(DATA_DIR, cfg, dry_run=True)
        cache_report = {
            "scanned_files": rep.scanned_files,
            "protected_files": rep.protected_files,
            "unprotected_kb": round((rep.remaining_unprotected_bytes + rep.freed_bytes) / 1024.0, 1),
            "reclaimable_files": rep.deleted_files,
            "reclaimable_kb": round(rep.freed_bytes / 1024.0, 1),
        }
        print(
            build_privacy_safe_diagnostics(
                version=args.version,
                edition=args.edition,
                tracked_folder_count=len(cfg.get("folders", {})),
                watcher_running=is_watcher_running(),
                cache_report=cache_report,
                log_path=DIAG_LOG_PATH,
                recent_limit=max(1, int(args.limit)),
            )
        )
        return 0

    if args.cmd == "cache-prune":
        # Fast path: zero PIL / NumPy imports!
        from cache_store import prune_generated_caches
        from state import DATA_DIR, load_config
        max_bytes = max(0, int(args.max_mb * 1024 * 1024))
        rep = prune_generated_caches(
            DATA_DIR,
            load_config(),
            max_bytes=max_bytes,
            max_unprotected_icos=max(0, int(args.max_icos)),
            dry_run=bool(args.dry_run),
        )
        mode = "DRY-RUN" if args.dry_run else "PRUNED"
        print(
            f"[{mode}] scanned={rep.scanned_files} protected={rep.protected_files} "
            f"deleted={rep.deleted_files} freed={rep.freed_bytes / 1024.0:.1f} KB "
            f"remaining_unprotected={rep.remaining_unprotected_bytes / 1024.0:.1f} KB"
        )
        return 0

    if args.cmd == "reset" and args.already_reset:
        # Fast path: zero PIL / NumPy imports!
        from state import remove_folder_entry
        remove_folder_entry(args.folder, delete_cache=True)
        print(f"Cleaned tracking state for {args.folder}.")
        return 0

    if args.cmd == "reset-batch" and args.already_reset:
        # Fast path: zero PIL / NumPy imports + single config_transaction()!
        from state import remove_folders_batch
        remove_folders_batch(args.folders, delete_cache=True)
        for f in args.folders:
            print(f"Cleaned tracking state for {f}.")
        return 0

    if args.cmd in ("apply", "apply-batch"):
        from compositor import refresh_folders_batch
        dynamic = not args.static
        glass = True if args.glass else (False if args.solid else None)
        folders = [args.folder] if args.cmd == "apply" else args.folders
        outcomes = refresh_folders_batch(
            folders,
            color_key=args.color,
            dynamic=dynamic,
            glass=glass,
            glass_transparency=args.transparency,
            glass_blur=args.blur,
            force=True,
            preapplied_ico=args.preapplied_ico,
        )
        for _, _, msg in outcomes:
            print(msg)
        _start_watcher_if_needed(dynamic)
        return 0

    if args.cmd in ("refresh", "refresh-batch"):
        from compositor import refresh_folders_batch
        folders = [args.folder] if args.cmd == "refresh" else args.folders
        outcomes = refresh_folders_batch(folders, force=True)
        for _, _, msg in outcomes:
            print(msg)
        return 0

    if args.cmd == "refresh-all":
        from compositor import refresh_folders_batch
        from state import list_folder_entries, prune_missing_folders
        prune_missing_folders()
        entries = list_folder_entries()
        paths = [entry["path"] for entry in entries if entry.get("path")]
        outcomes = refresh_folders_batch(paths, force=True)
        for path, _, msg in outcomes:
            print(f"[{path}] {msg}")
        return 0

    if args.cmd == "reset-all":
        from compositor import reset_folders_batch
        from state import list_folder_entries, prune_missing_folders
        prune_missing_folders()
        entries = list_folder_entries()
        paths = [entry["path"] for entry in entries if entry.get("path")]
        outcomes = reset_folders_batch(paths, already_reset=False)
        print(f"Restored {len(outcomes)} folder(s) to default Windows icons.")
        return 0

    if args.cmd in ("reset", "reset-batch"):
        from compositor import reset_folders_batch
        folders = [args.folder] if args.cmd == "reset" else args.folders
        for _, msg in reset_folders_batch(folders, already_reset=bool(args.already_reset)):
            print(msg)
        return 0

    return 1


if __name__ == "__main__":
    sys.exit(main())
