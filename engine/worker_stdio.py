"""
Fast Persistent Stdio Worker for FluentColorFlyout.exe (v2.4.0).

Launched lazily while the Custom Color flyout is open and exits immediately
on {"cmd":"quit"} or stdin EOF. Preloads Pillow, NumPy, and the 512px geometry
cache so clicking 'Apply' executes in ~80-140 ms, and retains bounded in-memory
LRU caches (`LAYER_LRU`, `PREVIEW_LRU`) across rapid color/frost tweaks.

v2.2.0 Enhancements (Blood Architecture):
  - Routes multi-folder apply/refresh/reset through structured 4-stage batch
    pipelines (parallel compositing, coalesced SHCNE_UPDATEDIR, single config tx)
  - Echoes protocol version ("v": 1), request "id", structured error "code",
    and "elapsed_ms" (100% backward-compatible with v2.0/v2.1 requests)
  - Adds diagnostic "stats" and "cache_prune" commands
"""

import json
import os
import sys
import time
from pathlib import Path

ENGINE_DIR = Path(__file__).resolve().parent
if str(ENGINE_DIR) not in sys.path:
    sys.path.insert(0, str(ENGINE_DIR))

from cache_store import get_cache_stats, prune_generated_caches
from compositor import refresh_folders_batch, reset_folders_batch
from diag_log import log_event
from generate_icons import (
    DEFAULT_GLASS_BLUR,
    _load_or_build_geom_cache_512,
    ensure_color_assets,
    snap_glass_level,
)
from palette import get_color
from state import (
    DATA_DIR,
    DEFAULT_MAX_RECENT,
    ConfigCorruptError,
    add_recent_color,
    get_config_write_count,
    load_config,
    remove_recent_color,
    toggle_pin_recent_color,
)


def _classify_error(exc: Exception) -> str:
    if isinstance(exc, ConfigCorruptError):
        return "CONFIG_CORRUPT"
    if isinstance(exc, PermissionError):
        return "PERMISSION_DENIED"
    if isinstance(exc, FileNotFoundError):
        return "FOLDER_MISSING"
    if isinstance(exc, ValueError):
        return "INVALID_COLOR"
    return "INTERNAL_ERROR"


def main() -> None:
    # Warm up 512px geometry cache + Pillow ICO/PNG plugins while user picks a color
    try:
        from PIL import IcoImagePlugin, PngImagePlugin  # noqa: F401
        _load_or_build_geom_cache_512()
    except Exception:
        pass

    sys.stdout.write('{"v":1,"ready":true}\n')
    sys.stdout.flush()

    watcher_checked = False
    while True:
        raw = sys.stdin.readline()
        if not raw:
            break
        line = raw.strip()
        if not line:
            continue

        t0 = time.perf_counter()
        req_id = None
        try:
            req = json.loads(line)
            req_id = req.get("id")
            cmd = req.get("cmd", "")
            if cmd == "quit":
                break

            if cmd == "apply":
                folders = req.get("folders", [])
                color = req.get("color", "#4F46E5")
                dynamic = bool(req.get("dynamic", True))
                glass = bool(req.get("glass", False))
                blur = snap_glass_level(int(req.get("blur", DEFAULT_GLASS_BLUR)))
                trans = 100 - blur
                valid_folders = [f for f in folders if os.path.isdir(f)]
                if folders and not valid_folders:
                    resp = {
                        "v": 1, "id": req_id, "ok": False, "code": "FOLDER_MISSING",
                        "msg": "Target folder not found.",
                        "elapsed_ms": round((time.perf_counter() - t0) * 1000.0, 2),
                    }
                else:
                    outcomes = refresh_folders_batch(
                        valid_folders,
                        color_key=color,
                        dynamic=dynamic,
                        glass=glass,
                        glass_transparency=trans,
                        glass_blur=blur,
                        force=True,
                    )
                    last_msg = outcomes[-1][2] if outcomes else "Applied."
                    if dynamic and not watcher_checked:
                        watcher_checked = True
                        try:
                            from watcher import ensure_watcher_running
                            ensure_watcher_running(wait=False)
                        except Exception:
                            pass
                    elapsed = round((time.perf_counter() - t0) * 1000.0, 2)
                    resp = {
                        "v": 1, "id": req_id, "ok": True, "code": "OK", "msg": last_msg,
                        "elapsed_ms": elapsed,
                    }
                    log_event(
                        "worker",
                        "batch_apply",
                        ms=elapsed,
                        detail={"count": len(valid_folders), "ok": True, "code": "OK", "glass": glass, "dynamic": dynamic},
                    )

            elif cmd == "refresh":
                outcomes = refresh_folders_batch(req.get("folders", []), force=True)
                last_msg = outcomes[-1][2] if outcomes else "Refreshed."
                resp = {
                    "v": 1, "id": req_id, "ok": True, "code": "OK", "msg": last_msg,
                    "elapsed_ms": round((time.perf_counter() - t0) * 1000.0, 2),
                }

            elif cmd == "reset":
                reset_targets = req.get("folders", [])
                outcomes = reset_folders_batch(reset_targets, already_reset=False)
                last_msg = outcomes[-1][1] if outcomes else "Reset."
                elapsed = round((time.perf_counter() - t0) * 1000.0, 2)
                resp = {
                    "v": 1, "id": req_id, "ok": True, "code": "OK", "msg": last_msg,
                    "elapsed_ms": elapsed,
                }
                log_event(
                    "worker",
                    "batch_reset",
                    ms=elapsed,
                    detail={"count": len(reset_targets), "ok": True, "code": "OK"},
                )

            elif cmd == "save_recent":
                hx = req.get("color", "#4F46E5")
                glass = bool(req.get("glass", False))
                blur = snap_glass_level(int(req.get("blur", DEFAULT_GLASS_BLUR)))
                trans = 100 - blur
                rec = add_recent_color(hx, max_count=DEFAULT_MAX_RECENT, glass=glass, frost=blur)
                ensure_color_assets(
                    get_color(hx),
                    glass=glass,
                    glass_transparency=trans,
                    glass_blur=blur,
                    need_open_layers=False,
                )
                resp = {
                    "v": 1, "id": req_id, "ok": True, "code": "OK", "msg": "Saved.",
                    "recent_colors": rec,
                    "elapsed_ms": round((time.perf_counter() - t0) * 1000.0, 2),
                }

            elif cmd == "pin_recent":
                hx = req.get("color", "")
                rec, pinned, now_pinned = toggle_pin_recent_color(hx)
                resp = {
                    "v": 1, "id": req_id, "ok": True, "code": "OK",
                    "pinned": now_pinned,
                    "recent_colors": rec,
                    "pinned_colors": pinned,
                    "elapsed_ms": round((time.perf_counter() - t0) * 1000.0, 2),
                }

            elif cmd == "remove_recent":
                hx = req.get("color", "")
                rec, pinned = remove_recent_color(hx)
                resp = {
                    "v": 1, "id": req_id, "ok": True, "code": "OK",
                    "recent_colors": rec,
                    "pinned_colors": pinned,
                    "elapsed_ms": round((time.perf_counter() - t0) * 1000.0, 2),
                }

            elif cmd == "stats":
                resp = {
                    "v": 1, "id": req_id, "ok": True, "code": "OK", "msg": "Stats.",
                    "cache_stats": get_cache_stats(),
                    "config_writes": get_config_write_count(),
                    "elapsed_ms": round((time.perf_counter() - t0) * 1000.0, 2),
                }

            elif cmd == "cache_prune":
                max_mb = float(req.get("max_mb", 50.0))
                dry_run = bool(req.get("dry_run", False))
                rep = prune_generated_caches(
                    DATA_DIR,
                    load_config(),
                    max_bytes=max(0, int(max_mb * 1024 * 1024)),
                    dry_run=dry_run,
                )
                resp = {
                    "v": 1, "id": req_id, "ok": True, "code": "OK",
                    "msg": f"Deleted {rep.deleted_files} file(s), freed {rep.freed_bytes} bytes.",
                    "report": {
                        "scanned_files": rep.scanned_files,
                        "protected_files": rep.protected_files,
                        "deleted_files": rep.deleted_files,
                        "freed_bytes": rep.freed_bytes,
                        "remaining_unprotected_bytes": rep.remaining_unprotected_bytes,
                    },
                    "elapsed_ms": round((time.perf_counter() - t0) * 1000.0, 2),
                }

            else:
                resp = {
                    "v": 1, "id": req_id, "ok": False, "code": "UNKNOWN_CMD",
                    "msg": f"Unknown cmd: {cmd}",
                    "elapsed_ms": round((time.perf_counter() - t0) * 1000.0, 2),
                }
        except Exception as exc:
            resp = {
                "v": 1, "id": req_id, "ok": False, "code": _classify_error(exc),
                "msg": str(exc),
                "elapsed_ms": round((time.perf_counter() - t0) * 1000.0, 2),
            }

        sys.stdout.write(json.dumps(resp) + "\n")
        sys.stdout.flush()


if __name__ == "__main__":
    main()
