"""
Fast Persistent Stdio Worker for FluentColorFlyout.exe (v2.1.0).

Launched lazily while the Custom Color flyout is open and exits immediately
on {"cmd":"quit"} or stdin EOF. Preloads Pillow, NumPy, and the 512px geometry
cache so clicking 'Apply' executes in ~80-140 ms.

v2.1.0 Protocol Enhancements (Blood-inspired typed responses):
  - Echoes protocol version ("v": 1) and request "id"
  - Structured error codes ("code": OK | INVALID_COLOR | FOLDER_MISSING | PERMISSION_DENIED | INTERNAL_ERROR)
  - Timing telemetry ("elapsed_ms")
  - Fully backward-compatible with v2.0 requests
"""

import json
import os
import sys
import time
from pathlib import Path

ENGINE_DIR = Path(__file__).resolve().parent
if str(ENGINE_DIR) not in sys.path:
    sys.path.insert(0, str(ENGINE_DIR))

from compositor import clear_folder_color, refresh_folder
from generate_icons import (
    DEFAULT_GLASS_BLUR,
    _load_or_build_geom_cache_512,
    ensure_color_assets,
    snap_glass_level,
)
from palette import get_color
from state import add_recent_color


def _classify_error(exc: Exception) -> str:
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
                last_msg = "Applied."
                missing = [f for f in folders if not os.path.isdir(f)]
                if folders and len(missing) == len(folders):
                    resp = {
                        "v": 1, "id": req_id, "ok": False, "code": "FOLDER_MISSING",
                        "msg": "Target folder not found.",
                        "elapsed_ms": round((time.perf_counter() - t0) * 1000.0, 2),
                    }
                else:
                    for f in folders:
                        if not os.path.isdir(f):
                            continue
                        _, last_msg = refresh_folder(
                            f,
                            color_key=color,
                            dynamic=dynamic,
                            glass=glass,
                            glass_transparency=trans,
                            glass_blur=blur,
                            force=True,
                        )
                    if dynamic and not watcher_checked:
                        watcher_checked = True
                        try:
                            from watcher import ensure_watcher_running
                            ensure_watcher_running(wait=False)
                        except Exception:
                            pass
                    resp = {
                        "v": 1, "id": req_id, "ok": True, "code": "OK", "msg": last_msg,
                        "elapsed_ms": round((time.perf_counter() - t0) * 1000.0, 2),
                    }

            elif cmd == "refresh":
                last_msg = "Refreshed."
                for f in req.get("folders", []):
                    _, last_msg = refresh_folder(f, force=True)
                resp = {
                    "v": 1, "id": req_id, "ok": True, "code": "OK", "msg": last_msg,
                    "elapsed_ms": round((time.perf_counter() - t0) * 1000.0, 2),
                }

            elif cmd == "reset":
                last_msg = "Reset."
                for f in req.get("folders", []):
                    last_msg = clear_folder_color(f)
                resp = {
                    "v": 1, "id": req_id, "ok": True, "code": "OK", "msg": last_msg,
                    "elapsed_ms": round((time.perf_counter() - t0) * 1000.0, 2),
                }

            elif cmd == "save_recent":
                hx = req.get("color", "#4F46E5")
                glass = bool(req.get("glass", False))
                blur = snap_glass_level(int(req.get("blur", DEFAULT_GLASS_BLUR)))
                trans = 100 - blur
                add_recent_color(hx, max_count=4, glass=glass)
                ensure_color_assets(
                    get_color(hx),
                    glass=glass,
                    glass_transparency=trans,
                    glass_blur=blur,
                    need_open_layers=False,
                )
                resp = {
                    "v": 1, "id": req_id, "ok": True, "code": "OK", "msg": "Saved.",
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
