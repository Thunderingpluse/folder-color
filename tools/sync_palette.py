"""
Folder Color v2.4.0.0 — Single Canonical Palette Generator (Blood docs/invariants.md)

Reads the ONE canonical palette source (`engine/palette.py::PALETTE`) and generates:
  1. `shell_ext/GeneratedPalette.hpp`            (for FluentFolderMenu.cpp)
  2. `shell_ext/flyout_src/GeneratedPalette.cs`  (for Services.cs / FlyoutWindow.cs)

Run during `shell_ext/build_dll.cmd` (or with `--check` in automated tests to fail CI if
generated headers ever drift out of sync with `engine/palette.py`!).
"""

from __future__ import annotations

import argparse
import sys
from pathlib import Path
from typing import Sequence, Tuple


def render_cpp_header(entries: Sequence[Tuple[str, str, str]]) -> str:
    """entries = [(name, slug, accent_hex), ...]"""
    lines = [
        "// AUTO-GENERATED from engine/palette.py by tools/sync_palette.py — DO NOT EDIT BY HAND.",
        "// Single Canonical Owner (Blood docs/invariants.md): edit engine/palette.py and re-run sync_palette.py.",
        "",
        "#pragma once",
        "",
        "namespace folder_color::palette {",
        "",
        "struct ColorSpec {",
        "    const wchar_t* title;",
        "    const wchar_t* slug;",
        "    const wchar_t* icoFile;",
        "    const wchar_t* accentHex;",
        "};",
        "",
        "static constexpr ColorSpec kColors[] = {",
    ]
    for name, slug, accent in entries:
        ico = f"{name}.ico"
        lines.append(f'    {{ L"{name}", L"{slug}", L"{ico}", L"{accent}" }},')
    lines.extend([
        "};",
        "",
        "} // namespace folder_color::palette",
        "",
    ])
    return "\n".join(lines)


def render_cs_file(entries: Sequence[Tuple[str, str, str]]) -> str:
    lines = [
        "// AUTO-GENERATED from engine/palette.py by tools/sync_palette.py — DO NOT EDIT BY HAND.",
        "// Single Canonical Owner (Blood docs/invariants.md): edit engine/palette.py and re-run sync_palette.py.",
        "",
        "using System;",
        "using System.Collections.Generic;",
        "",
        "namespace FolderColor.Flyout.V1",
        "{",
        "    internal static class GeneratedPalette",
        "    {",
        "        public static readonly Dictionary<string, string> PresetSlugToHex =",
        "            new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)",
        "            {",
    ]
    for _, slug, accent in entries:
        lines.append(f'                {{ "{slug}", "{accent.upper()}" }},')
    lines.extend([
        "            };",
        "    }",
        "}",
        "",
    ])
    return "\n".join(lines)


def sync_palette(app_root: Path, check_only: bool = False) -> bool:
    engine_dir = app_root / "engine"
    if str(engine_dir) not in sys.path:
        sys.path.insert(0, str(engine_dir))
    from palette import PALETTE  # type: ignore[import-not-found]

    entries = [(c.name, c.slug, c.accent_hex) for c in PALETTE]
    targets = [
        (app_root / "shell_ext" / "GeneratedPalette.hpp", render_cpp_header(entries)),
        (app_root / "shell_ext" / "flyout_src" / "GeneratedPalette.cs", render_cs_file(entries)),
    ]

    in_sync = True
    for path, expected in targets:
        current = path.read_text(encoding="utf-8") if path.exists() else None
        if current != expected:
            in_sync = False
            if check_only:
                print(f"DRIFT: {path} is out of sync with engine/palette.py")
            else:
                path.parent.mkdir(parents=True, exist_ok=True)
                path.write_text(expected, encoding="utf-8", newline="\n")
                print(f"UPDATED: {path}")
    if in_sync and check_only:
        print(f"OK: All generated palette files match engine/palette.py ({len(entries)} presets).")
    return in_sync


def main() -> int:
    ap = argparse.ArgumentParser(description="Sync canonical engine/palette.py to C++ and C# headers")
    ap.add_argument("--app-root", type=Path, default=Path(__file__).resolve().parent.parent)
    ap.add_argument("--check", action="store_true", help="Exit non-zero if generated files drifted")
    args = ap.parse_args()
    ok = sync_palette(args.app_root, check_only=args.check)
    return 0 if (ok or not args.check) else 1


if __name__ == "__main__":
    sys.exit(main())
