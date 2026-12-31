"""
Fast Persistent Stdio Worker for FluentColorFlyout.exe.

Launched automatically while the Custom Color flyout is open and exits
immediately when the flyout closes (stdin EOF). By preloading Pillow, NumPy,
and the 512px geometry cache while the user picks a color, clicking 'Apply'
executes in ~80-140 ms instead of cold-starting Python on every click.
"""

import json
import sys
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


def main() -> None:
    # Warm up 512px geometry cache + Pillow ICO/PNG plugins while user picks a color
    try:
        from PIL import IcoImagePlugin, PngImagePlugin  # noqa: F401
        _load_or_build_geom_cache_512()
    except Exception:
        pass

    sys.stdout.write('{"ready":true}\n')
    sys.stdout.flush()

    watcher_checked = False
    while True:
        raw = sys.stdin.readline()
        if not raw:
            break
        line = raw.strip()
        if not line:
            continue
        try:
            req = json.loads(line)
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
                for f in folders:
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
                resp = {"ok": True, "msg": last_msg}

            elif cmd == "refresh":
                last_msg = "Refreshed."
                for f in req.get("folders", []):
                    _, last_msg = refresh_folder(f, force=True)
                resp = {"ok": True, "msg": last_msg}

            elif cmd == "reset":
                last_msg = "Reset."
                for f in req.get("folders", []):
                    last_msg = clear_folder_color(f)
                resp = {"ok": True, "msg": last_msg}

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
                resp = {"ok": True, "msg": "Saved."}
            else:
                resp = {"ok": False, "msg": f"Unknown cmd: {cmd}"}
        except Exception as exc:
            resp = {"ok": False, "msg": str(exc)}

        sys.stdout.write(json.dumps(resp) + "\n")
        sys.stdout.flush()


if __name__ == "__main__":
    main()
