// AUTO-GENERATED from engine/palette.py by tools/sync_palette.py — DO NOT EDIT BY HAND.
// Single Canonical Owner (Blood docs/invariants.md): edit engine/palette.py and re-run sync_palette.py.

#pragma once

namespace folder_color::palette {

struct ColorSpec {
    const wchar_t* title;
    const wchar_t* slug;
    const wchar_t* icoFile;
    const wchar_t* accentHex;
};

static constexpr ColorSpec kColors[] = {
    { L"Purple", L"purple", L"Purple.ico", L"#A569D7" },
    { L"Green", L"green", L"Green.ico", L"#7CD088" },
    { L"Pink", L"pink", L"Pink.ico", L"#FFABA5" },
    { L"Red", L"red", L"Red.ico", L"#E84434" },
    { L"Light Blue", L"light_blue", L"Light Blue.ico", L"#86C8F8" },
    { L"Orange", L"orange", L"Orange.ico", L"#EE700E" },
    { L"Teal", L"teal", L"Teal.ico", L"#78CFCC" },
    { L"Grey", L"grey", L"Grey.ico", L"#B8C0C4" },
    { L"Yellow", L"yellow", L"Yellow.ico", L"#FFDA72" },
    { L"Dark Blue", L"dark_blue", L"Dark Blue.ico", L"#307ADE" },
    { L"Indigo", L"indigo", L"Indigo.ico", L"#6066D8" },
    { L"Magenta", L"magenta", L"Magenta.ico", L"#DE4698" },
    { L"Dark Green", L"dark_green", L"Dark Green.ico", L"#2A925A" },
    { L"Brown", L"brown", L"Brown.ico", L"#AA724A" },
    { L"Charcoal", L"charcoal", L"Charcoal.ico", L"#545A64" },
};

} // namespace folder_color::palette
