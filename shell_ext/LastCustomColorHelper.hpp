// Folder Color v2.4.0.0 — Single Canonical C++17 Reader for "Last Custom Color" Menu Item
// Blood Architecture (01_core_invariants_and_owners):
//   - Zero external JSON library, zero heap bloat, 1 MB file size cap, < 0.2 ms local read.
//   - Reads config.json from dataDir, extracts the #1 custom color from `recent_colors`,
//     resolves its optional `recent_glass[hex]` and `recent_frost[hex]` metadata, and
//     checks whether a pre-rendered closed .ico already exists in icons\custom\ or icons\glass\.
//
// Compile requirements: MSVC /std:c++17 with UNICODE / _UNICODE.

#pragma once

#ifndef WIN32_LEAN_AND_MEAN
#define WIN32_LEAN_AND_MEAN
#endif

#include <windows.h>
#include <algorithm>
#include <cctype>
#include <cstdlib>
#include <string>

namespace folder_color {
namespace last_custom {

struct LastCustomStyle {
    std::wstring hexUpper;       // e.g. L"#4F46E5"
    std::wstring hexDigitsLower; // e.g. L"4f46e5"
    bool glass = false;
    int frost = 62;              // Snapped to {0, 12, 25, 38, 50, 62, 75, 88, 100}
    std::wstring cachedIcoPath;  // Full path to existing closed .ico, or empty if not cached yet
};

inline int SnapFrostLevel(int pct) {
    static const int kLevels[9] = { 0, 12, 25, 38, 50, 62, 75, 88, 100 };
    int best = kLevels[0];
    int bestDist = (pct >= best) ? (pct - best) : (best - pct);
    for (int i = 1; i < 9; ++i) {
        int d = (pct >= kLevels[i]) ? (pct - kLevels[i]) : (kLevels[i] - pct);
        if (d < bestDist) {
            bestDist = d;
            best = kLevels[i];
        }
    }
    return best;
}

inline bool IsValidHex6(const std::string& s) {
    if (s.size() != 7 || s[0] != '#') return false;
    for (size_t i = 1; i < 7; ++i) {
        unsigned char c = static_cast<unsigned char>(s[i]);
        if (!std::isxdigit(c)) return false;
    }
    return true;
}

inline std::string ToUpperAscii(std::string s) {
    for (char& c : s) {
        c = static_cast<char>(std::toupper(static_cast<unsigned char>(c)));
    }
    return s;
}

inline std::string ToLowerAscii(std::string s) {
    for (char& c : s) {
        c = static_cast<char>(std::tolower(static_cast<unsigned char>(c)));
    }
    return s;
}

inline std::wstring AsciiToWide(const std::string& s) {
    std::wstring w;
    w.reserve(s.size());
    for (char c : s) w.push_back(static_cast<wchar_t>(static_cast<unsigned char>(c)));
    return w;
}

inline void SkipJsonWs(const std::string& s, size_t& i) {
    while (i < s.size() && (s[i] == ' ' || s[i] == '\t' || s[i] == '\r' || s[i] == '\n')) ++i;
}

inline bool ReadJsonString(const std::string& s, size_t& i, std::string& out) {
    SkipJsonWs(s, i);
    if (i >= s.size() || s[i] != '"') return false;
    ++i;
    out.clear();
    while (i < s.size()) {
        char c = s[i++];
        if (c == '"') return true;
        if (c == '\\' && i < s.size()) {
            char e = s[i++];
            if (e == '"' || e == '\\' || e == '/') out.push_back(e);
            else if (e == 'b') out.push_back('\b');
            else if (e == 'f') out.push_back('\f');
            else if (e == 'n') out.push_back('\n');
            else if (e == 'r') out.push_back('\r');
            else if (e == 't') out.push_back('\t');
            else if (e == 'u' && i + 4 <= s.size()) {
                // Decode ASCII \u00XX escapes; skip non-ASCII safely
                char hexBuf[5] = { s[i], s[i + 1], s[i + 2], s[i + 3], 0 };
                unsigned long cp = std::strtoul(hexBuf, nullptr, 16);
                i += 4;
                if (cp < 0x80) out.push_back(static_cast<char>(cp));
                else out.push_back('?');
            }
        } else {
            out.push_back(c);
        }
    }
    return false;
}

inline bool SkipJsonValue(const std::string& s, size_t& i, int depth = 0) {
    if (depth > 32) return false;
    SkipJsonWs(s, i);
    if (i >= s.size()) return false;
    char c = s[i];
    if (c == '"') {
        std::string tmp;
        return ReadJsonString(s, i, tmp);
    }
    if (c == '{') {
        ++i;
        SkipJsonWs(s, i);
        if (i < s.size() && s[i] == '}') { ++i; return true; }
        while (i < s.size()) {
            std::string k;
            if (!ReadJsonString(s, i, k)) return false;
            SkipJsonWs(s, i);
            if (i >= s.size() || s[i] != ':') return false;
            ++i;
            if (!SkipJsonValue(s, i, depth + 1)) return false;
            SkipJsonWs(s, i);
            if (i < s.size() && s[i] == ',') { ++i; continue; }
            if (i < s.size() && s[i] == '}') { ++i; return true; }
            return false;
        }
        return false;
    }
    if (c == '[') {
        ++i;
        SkipJsonWs(s, i);
        if (i < s.size() && s[i] == ']') { ++i; return true; }
        while (i < s.size()) {
            if (!SkipJsonValue(s, i, depth + 1)) return false;
            SkipJsonWs(s, i);
            if (i < s.size() && s[i] == ',') { ++i; continue; }
            if (i < s.size() && s[i] == ']') { ++i; return true; }
            return false;
        }
        return false;
    }
    while (i < s.size() && s[i] != ',' && s[i] != '}' && s[i] != ']' &&
           s[i] != ' ' && s[i] != '\t' && s[i] != '\r' && s[i] != '\n') {
        ++i;
    }
    return true;
}

// Pure parser: extracts top-level `recent_colors[0]` + `recent_glass[hex]` + `recent_frost[hex]`
// directly from raw config.json text (handles UTF-8 BOM, arbitrary key order, nested `folders`).
inline bool ParseLastCustomFromJson(const std::string& rawJson, LastCustomStyle& out) {
    out = LastCustomStyle{};
    size_t i = 0;
    // Strip UTF-8 BOM if present
    if (rawJson.size() >= 3 &&
        static_cast<unsigned char>(rawJson[0]) == 0xEF &&
        static_cast<unsigned char>(rawJson[1]) == 0xBB &&
        static_cast<unsigned char>(rawJson[2]) == 0xBF) {
        i = 3;
    }
    SkipJsonWs(rawJson, i);
    if (i >= rawJson.size() || rawJson[i] != '{') return false;
    ++i;

    std::string firstHex;
    std::string glassHexFound;
    bool hasGlassMap = false;
    // Store raw slices of recent_glass & recent_frost to query once firstHex is known
    size_t glassObjStart = std::string::npos;
    size_t frostObjStart = std::string::npos;

    SkipJsonWs(rawJson, i);
    if (i < rawJson.size() && rawJson[i] == '}') return false;

    while (i < rawJson.size()) {
        std::string key;
        if (!ReadJsonString(rawJson, i, key)) return false;
        SkipJsonWs(rawJson, i);
        if (i >= rawJson.size() || rawJson[i] != ':') return false;
        ++i;
        SkipJsonWs(rawJson, i);

        if (key == "recent_colors" && i < rawJson.size() && rawJson[i] == '[') {
            ++i;
            SkipJsonWs(rawJson, i);
            while (i < rawJson.size() && rawJson[i] != ']') {
                std::string elem;
                if (rawJson[i] == '"' && ReadJsonString(rawJson, i, elem)) {
                    if (firstHex.empty() && IsValidHex6(elem)) {
                        firstHex = ToUpperAscii(elem);
                    }
                } else {
                    if (!SkipJsonValue(rawJson, i, 1)) return false;
                }
                SkipJsonWs(rawJson, i);
                if (i < rawJson.size() && rawJson[i] == ',') { ++i; SkipJsonWs(rawJson, i); continue; }
                break;
            }
            if (i < rawJson.size() && rawJson[i] == ']') ++i;
        } else if (key == "recent_glass" && i < rawJson.size() && rawJson[i] == '{') {
            glassObjStart = i;
            hasGlassMap = true;
            if (!SkipJsonValue(rawJson, i, 1)) return false;
        } else if (key == "recent_frost" && i < rawJson.size() && rawJson[i] == '{') {
            frostObjStart = i;
            if (!SkipJsonValue(rawJson, i, 1)) return false;
        } else {
            if (!SkipJsonValue(rawJson, i, 1)) return false;
        }

        SkipJsonWs(rawJson, i);
        if (i < rawJson.size() && rawJson[i] == ',') { ++i; continue; }
        if (i < rawJson.size() && rawJson[i] == '}') break;
        return false;
    }

    if (firstHex.empty()) return false;

    bool glassVal = false;
    if (hasGlassMap && glassObjStart != std::string::npos) {
        size_t j = glassObjStart + 1;
        SkipJsonWs(rawJson, j);
        while (j < rawJson.size() && rawJson[j] != '}') {
            std::string k;
            if (!ReadJsonString(rawJson, j, k)) break;
            SkipJsonWs(rawJson, j);
            if (j >= rawJson.size() || rawJson[j] != ':') break;
            ++j;
            SkipJsonWs(rawJson, j);
            size_t valStart = j;
            if (!SkipJsonValue(rawJson, j, 2)) break;
            if (ToUpperAscii(k) == firstHex) {
                std::string tok = rawJson.substr(valStart, j - valStart);
                if (tok.rfind("true", 0) == 0) glassVal = true;
                else if (tok.rfind("false", 0) == 0) glassVal = false;
                break;
            }
            SkipJsonWs(rawJson, j);
            if (j < rawJson.size() && rawJson[j] == ',') { ++j; SkipJsonWs(rawJson, j); continue; }
            break;
        }
    }

    int frostVal = 62;
    if (frostObjStart != std::string::npos) {
        size_t j = frostObjStart + 1;
        SkipJsonWs(rawJson, j);
        while (j < rawJson.size() && rawJson[j] != '}') {
            std::string k;
            if (!ReadJsonString(rawJson, j, k)) break;
            SkipJsonWs(rawJson, j);
            if (j >= rawJson.size() || rawJson[j] != ':') break;
            ++j;
            SkipJsonWs(rawJson, j);
            size_t valStart = j;
            if (!SkipJsonValue(rawJson, j, 2)) break;
            if (ToUpperAscii(k) == firstHex) {
                std::string tok = rawJson.substr(valStart, j - valStart);
                char* endp = nullptr;
                long parsed = std::strtol(tok.c_str(), &endp, 10);
                if (endp != tok.c_str()) {
                    frostVal = SnapFrostLevel(static_cast<int>(parsed));
                }
                break;
            }
            SkipJsonWs(rawJson, j);
            if (j < rawJson.size() && rawJson[j] == ',') { ++j; SkipJsonWs(rawJson, j); continue; }
            break;
        }
    }

    out.hexUpper = AsciiToWide(firstHex);
    out.hexDigitsLower = AsciiToWide(ToLowerAscii(firstHex.substr(1)));
    out.glass = glassVal;
    out.frost = frostVal;
    return true;
}

inline std::wstring ResolveCachedCustomIco(const std::wstring& dataDir, const LastCustomStyle& style) {
    if (dataDir.empty() || style.hexDigitsLower.empty()) return L"";
    std::wstring candidate;
    if (style.glass) {
        candidate = dataDir + L"\\icons\\glass\\custom_" + style.hexDigitsLower
                  + L"_frost" + std::to_wstring(SnapFrostLevel(style.frost)) + L".ico";
    } else {
        candidate = dataDir + L"\\icons\\custom\\custom_" + style.hexDigitsLower + L".ico";
    }
    DWORD attr = GetFileAttributesW(candidate.c_str());
    if (attr != INVALID_FILE_ATTRIBUTES && !(attr & FILE_ATTRIBUTE_DIRECTORY)) {
        return candidate;
    }
    return L"";
}

inline bool TryReadLastCustomStyle(const std::wstring& dataDir, LastCustomStyle& out) {
    out = LastCustomStyle{};
    if (dataDir.empty()) return false;
    std::wstring cfgPath = dataDir + L"\\config.json";
    HANDLE hFile = CreateFileW(
        cfgPath.c_str(),
        GENERIC_READ,
        FILE_SHARE_READ | FILE_SHARE_WRITE | FILE_SHARE_DELETE,
        nullptr,
        OPEN_EXISTING,
        FILE_ATTRIBUTE_NORMAL,
        nullptr);
    if (hFile == INVALID_HANDLE_VALUE) return false;

    LARGE_INTEGER liSize = {};
    std::string raw;
    if (GetFileSizeEx(hFile, &liSize) && liSize.QuadPart > 0 && liSize.QuadPart < 1024 * 1024) {
        raw.resize(static_cast<size_t>(liSize.QuadPart));
        DWORD readBytes = 0;
        if (ReadFile(hFile, &raw[0], static_cast<DWORD>(raw.size()), &readBytes, nullptr)) {
            raw.resize(readBytes);
        } else {
            raw.clear();
        }
    }
    CloseHandle(hFile);
    if (raw.empty()) return false;

    if (!ParseLastCustomFromJson(raw, out)) return false;
    out.cachedIcoPath = ResolveCachedCustomIco(dataDir, out);
    return true;
}

} // namespace last_custom
} // namespace folder_color
