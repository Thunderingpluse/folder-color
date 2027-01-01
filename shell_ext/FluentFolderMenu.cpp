// Native Windows 11 Modern Context Menu Shell Extension (IExplorerCommand)
// Provides a top-level cascading "Folder Color" menu directly in the Windows 11
// modern right-click menu (for both Directory items and Directory\Background).

#define WIN32_LEAN_AND_MEAN
#include <windows.h>
#include <shobjidl.h>
#include <shlobj.h>
#include <shlwapi.h>
#include <new>
#include <string>
#include <vector>

#include "AtomicStoreStager.hpp"
#include "HoverPrewarmHook.hpp"

#pragma comment(lib, "ole32.lib")
#pragma comment(lib, "shell32.lib")
#pragma comment(lib, "shlwapi.lib")
#pragma comment(lib, "advapi32.lib")

// CLSID: {7F4B2C91-3D5E-4A89-9E12-6B8C1F4D9A01}
static const GUID CLSID_FluentFolderMenu =
    { 0x7f4b2c91, 0x3d5e, 0x4a89, { 0x9e, 0x12, 0x6b, 0x8c, 0x1f, 0x4d, 0x9a, 0x01 } };

static HMODULE g_hModule = nullptr;
static long g_cDllRef = 0;

struct ColorSpec {
    const wchar_t* title;
    const wchar_t* slug;
    const wchar_t* icoFile;
};

static const ColorSpec kColors[] = {
    { L"Purple",     L"purple",     L"Purple.ico" },
    { L"Green",      L"green",      L"Green.ico" },
    { L"Pink",       L"pink",       L"Pink.ico" },
    { L"Red",        L"red",        L"Red.ico" },
    { L"Light Blue", L"light_blue", L"Light Blue.ico" },
    { L"Orange",     L"orange",     L"Orange.ico" },
    { L"Teal",       L"teal",       L"Teal.ico" },
    { L"Grey",       L"grey",       L"Grey.ico" },
    { L"Yellow",     L"yellow",     L"Yellow.ico" },
    { L"Dark Blue",  L"dark_blue",  L"Dark Blue.ico" },
    { L"Indigo",     L"indigo",     L"Indigo.ico" },
    { L"Magenta",    L"magenta",    L"Magenta.ico" },
    { L"Dark Green", L"dark_green", L"Dark Green.ico" },
    { L"Brown",      L"brown",      L"Brown.ico" },
    { L"Charcoal",   L"charcoal",   L"Charcoal.ico" },
};

static std::wstring QuoteArg(const std::wstring& arg) {
    std::wstring out = L"\"";
    size_t backslashes = 0;
    for (wchar_t ch : arg) {
        if (ch == L'\\') {
            ++backslashes;
        } else if (ch == L'"') {
            out.append(backslashes * 2 + 1, L'\\');
            out.push_back(L'"');
            backslashes = 0;
        } else {
            out.append(backslashes, L'\\');
            out.push_back(ch);
            backslashes = 0;
        }
    }
    out.append(backslashes * 2, L'\\');
    out.push_back(L'"');
    return out;
}

static std::wstring GetDllDir() {
    wchar_t buf[MAX_PATH * 2] = {};
    DWORD len = GetModuleFileNameW(g_hModule, buf, _countof(buf));
    if (len == 0) return L"";
    std::wstring path(buf, len);
    size_t pos = path.find_last_of(L"\\/");
    return (pos == std::wstring::npos) ? L"" : path.substr(0, pos);
}

static std::wstring GetRootDir() {
    std::wstring dllDir = GetDllDir();
    size_t pos = dllDir.find_last_of(L"\\/");
    return (pos == std::wstring::npos) ? dllDir : dllDir.substr(0, pos);
}

static bool IsStorePackageRoot(const std::wstring& rootDir) {
    return StrStrIW(rootDir.c_str(), L"WindowsApps") != nullptr;
}

static std::wstring GetDataDir(const std::wstring& rootDir) {
    // When packaged inside Microsoft Store read-only WindowsApps, store all mutable state,
    // staged executable runtime, and persistent preset icon copies in %LOCALAPPDATA%\FolderColorData
    if (IsStorePackageRoot(rootDir)) {
        wchar_t localApp[MAX_PATH * 2] = {};
        DWORD n = GetEnvironmentVariableW(L"LOCALAPPDATA", localApp, _countof(localApp));
        if (n > 0 && n < _countof(localApp)) {
            std::wstring dataDir = std::wstring(localApp, n) + L"\\FolderColorData";
            CreateDirectoryW(dataDir.c_str(), nullptr);
            return dataDir;
        }
    }
    return rootDir;
}

static std::wstring GetPackageFolderName(const std::wstring& rootDir) {
    std::wstring trimmed = rootDir;
    while (!trimmed.empty() && (trimmed.back() == L'\\' || trimmed.back() == L'/'))
        trimmed.pop_back();
    size_t pos = trimmed.find_last_of(L"\\/");
    return (pos == std::wstring::npos) ? trimmed : trimmed.substr(pos + 1);
}

static bool FileExistsNonEmptyW(const std::wstring& path) {
    WIN32_FILE_ATTRIBUTE_DATA fad = {};
    if (!GetFileAttributesExW(path.c_str(), GetFileExInfoStandard, &fad)) return false;
    if (fad.dwFileAttributes & FILE_ATTRIBUTE_DIRECTORY) return false;
    return (fad.nFileSizeHigh > 0 || fad.nFileSizeLow > 0);
}

static bool VerifyCriticalStagedFiles(const std::wstring& dataDir) {
    return FileExistsNonEmptyW(dataDir + L"\\runtime\\python.exe") &&
           FileExistsNonEmptyW(dataDir + L"\\runtime\\pythonw.exe") &&
           FileExistsNonEmptyW(dataDir + L"\\engine\\worker_stdio.py") &&
           FileExistsNonEmptyW(dataDir + L"\\engine\\cli.py");
}

static void DeleteDirRecursiveSilent(const std::wstring& dir) {
    WIN32_FIND_DATAW fd = {};
    HANDLE h = FindFirstFileW((dir + L"\\*").c_str(), &fd);
    if (h != INVALID_HANDLE_VALUE) {
        do {
            if (wcscmp(fd.cFileName, L".") == 0 || wcscmp(fd.cFileName, L"..") == 0) continue;
            std::wstring p = dir + L"\\" + fd.cFileName;
            if (fd.dwFileAttributes & FILE_ATTRIBUTE_DIRECTORY) DeleteDirRecursiveSilent(p);
            else DeleteFileW(p.c_str());
        } while (FindNextFileW(h, &fd));
        FindClose(h);
    }
    RemoveDirectoryW(dir.c_str());
}

static void ReapStagingArtifactsW(const std::wstring& dataDir) {
    folder_color::atomic_stage::ReapUnlockedTombstones(dataDir);
    WIN32_FIND_DATAW fd = {};
    HANDLE h = FindFirstFileW((dataDir + L"\\.staged_pkg.tmp-*").c_str(), &fd);
    if (h != INVALID_HANDLE_VALUE) {
        do {
            if (!(fd.dwFileAttributes & FILE_ATTRIBUTE_DIRECTORY))
                DeleteFileW((dataDir + L"\\" + fd.cFileName).c_str());
        } while (FindNextFileW(h, &fd));
        FindClose(h);
    }
    h = FindFirstFileW((dataDir + L"\\.stage-engine-*").c_str(), &fd);
    if (h != INVALID_HANDLE_VALUE) {
        do {
            if (fd.dwFileAttributes & FILE_ATTRIBUTE_DIRECTORY)
                DeleteDirRecursiveSilent(dataDir + L"\\" + fd.cFileName);
        } while (FindNextFileW(h, &fd));
        FindClose(h);
    }
}

static bool IsStoreRuntimeStaged(const std::wstring& rootDir, const std::wstring& dataDir) {
    if (!IsStorePackageRoot(rootDir) || dataDir == rootDir) return true;
    if (!VerifyCriticalStagedFiles(dataDir)) {
        return false;
    }
    std::wstring markerPath = dataDir + L"\\.staged_pkg";
    HANDLE hFile = CreateFileW(markerPath.c_str(), GENERIC_READ, FILE_SHARE_READ, nullptr, OPEN_EXISTING, FILE_ATTRIBUTE_NORMAL, nullptr);
    if (hFile == INVALID_HANDLE_VALUE) return false;
    char buf[512] = {};
    DWORD rb = 0;
    BOOL ok = ReadFile(hFile, buf, sizeof(buf) - 1, &rb, nullptr);
    CloseHandle(hFile);
    if (!ok || rb == 0) return false;
    std::string s(buf, rb);
    while (!s.empty() && (s.back() == '\r' || s.back() == '\n' || s.back() == ' ')) s.pop_back();
    int wlen = MultiByteToWideChar(CP_UTF8, 0, s.c_str(), (int)s.size(), nullptr, 0);
    if (wlen <= 0) return false;
    std::wstring recorded(wlen, L'\0');
    MultiByteToWideChar(CP_UTF8, 0, s.c_str(), (int)s.size(), &recorded[0], wlen);
    return _wcsicmp(recorded.c_str(), GetPackageFolderName(rootDir).c_str()) == 0;
}

static void CopyDirRecursiveSilent(const std::wstring& srcDir, const std::wstring& dstDir, bool recurseSubdirs) {
    CreateDirectoryW(dstDir.c_str(), nullptr);
    WIN32_FIND_DATAW fd = {};
    HANDLE hFind = FindFirstFileW((srcDir + L"\\*").c_str(), &fd);
    if (hFind == INVALID_HANDLE_VALUE) return;
    do {
        if (wcscmp(fd.cFileName, L".") == 0 || wcscmp(fd.cFileName, L"..") == 0) continue;
        std::wstring sp = srcDir + L"\\" + fd.cFileName;
        std::wstring dp = dstDir + L"\\" + fd.cFileName;
        if (fd.dwFileAttributes & FILE_ATTRIBUTE_DIRECTORY) {
            if (recurseSubdirs) CopyDirRecursiveSilent(sp, dp, true);
        } else {
            folder_color::atomic_stage::CopyFileLockSafe(sp, dp);
        }
    } while (FindNextFileW(hFind, &fd));
    FindClose(hFind);
    folder_color::atomic_stage::ReapUnlockedTombstones(dstDir);
}

static void EnsureStoreRuntimeStaged(const std::wstring& rootDir, const std::wstring& dataDir) {
    if (!IsStorePackageRoot(rootDir) || dataDir == rootDir) return;
    if (IsStoreRuntimeStaged(rootDir, dataDir)) return;

    HANDLE hMtx = CreateMutexW(nullptr, FALSE, L"Local\\FolderColorStoreStageLock_v2_1");
    if (hMtx) WaitForSingleObject(hMtx, 30000);
    if (!IsStoreRuntimeStaged(rootDir, dataDir)) {
        CreateDirectoryW(dataDir.c_str(), nullptr);
        std::wstring stageEng = dataDir + L"\\.stage-engine-" + std::to_wstring(GetCurrentProcessId());
        DeleteDirRecursiveSilent(stageEng);

        CopyDirRecursiveSilent(rootDir + L"\\engine", stageEng, true);
        CopyDirRecursiveSilent(rootDir + L"\\runtime", dataDir + L"\\runtime", true);
        CopyDirRecursiveSilent(rootDir + L"\\assets", dataDir + L"\\assets", true);
        CopyDirRecursiveSilent(rootDir + L"\\icons", dataDir + L"\\icons", false);
        CreateDirectoryW((dataDir + L"\\shell_ext").c_str(), nullptr);
        const wchar_t* exes[] = { L"FluentColorFlyout.exe", L"FluentQuickApply.exe", L"FolderColorWatcher.exe" };
        for (const wchar_t* ex : exes) {
            std::wstring sp = rootDir + L"\\shell_ext\\" + ex;
            std::wstring dp = dataDir + L"\\shell_ext\\" + ex;
            if (GetFileAttributesW(sp.c_str()) != INVALID_FILE_ATTRIBUTES) {
                folder_color::atomic_stage::CopyFileLockSafe(sp, dp);
            }
        }

        // Promote staged engine\ only if critical scripts verified intact
        if (FileExistsNonEmptyW(stageEng + L"\\worker_stdio.py") &&
            FileExistsNonEmptyW(stageEng + L"\\cli.py")) {
            CopyDirRecursiveSilent(stageEng, dataDir + L"\\engine", true);
        }
        DeleteDirRecursiveSilent(stageEng);

        // Verify all critical files exist and are non-empty before atomic marker commit
        if (VerifyCriticalStagedFiles(dataDir)) {
            std::wstring pkgName = GetPackageFolderName(rootDir);
            std::string u8 = folder_color::shell_hook::WideToUtf8(pkgName);
            if (!u8.empty()) {
                folder_color::atomic_stage::WriteMarkerAtomic(dataDir + L"\\.staged_pkg", u8);
            }
        }
        ReapStagingArtifactsW(dataDir);
    }
    if (hMtx) {
        ReleaseMutex(hMtx);
        CloseHandle(hMtx);
    }
}

static std::wstring ResolveTier0FlyoutExe() {
    // Tier-0 rule: launch FluentColorFlyout.exe directly from the package/install dir
    // so Custom Color NEVER stalls waiting on copying Python runtime/.
    return GetDllDir() + L"\\FluentColorFlyout.exe";
}

static std::wstring EnsurePersistentPresetIco(const std::wstring& rootDir, const std::wstring& cleanIco) {
    std::wstring dataDir = GetDataDir(rootDir);
    if (dataDir == rootDir) return cleanIco;
    size_t slash = cleanIco.find_last_of(L"\\/");
    if (slash == std::wstring::npos) return cleanIco;
    std::wstring fileName = cleanIco.substr(slash + 1);
    std::wstring iconsDir = dataDir + L"\\icons";
    CreateDirectoryW(iconsDir.c_str(), nullptr);
    std::wstring dest = iconsDir + L"\\" + fileName;
    if (GetFileAttributesW(dest.c_str()) == INVALID_FILE_ATTRIBUTES) {
        CopyFileW(cleanIco.c_str(), dest.c_str(), FALSE);
    }
    return (GetFileAttributesW(dest.c_str()) != INVALID_FILE_ATTRIBUTES) ? dest : cleanIco;
}

static std::wstring ReadPythonwPath() {
    // 1. Prefer bundled portable runtime\pythonw.exe (Store MSIX & Standalone EXE)
    std::wstring bundled = GetRootDir() + L"\\runtime\\pythonw.exe";
    if (GetFileAttributesW(bundled.c_str()) != INVALID_FILE_ATTRIBUTES) {
        return bundled;
    }
    // 2. Fallback to shell_ext\pythonw_path.txt (dev workspace)
    std::wstring cfgPath = GetDllDir() + L"\\pythonw_path.txt";
    HANDLE hFile = CreateFileW(cfgPath.c_str(), GENERIC_READ, FILE_SHARE_READ, nullptr, OPEN_EXISTING, FILE_ATTRIBUTE_NORMAL, nullptr);
    if (hFile != INVALID_HANDLE_VALUE) {
        char buf[1024] = {};
        DWORD readBytes = 0;
        if (ReadFile(hFile, buf, sizeof(buf) - 1, &readBytes, nullptr) && readBytes > 0) {
            CloseHandle(hFile);
            std::string utf8(buf, readBytes);
            if (utf8.size() >= 3 &&
                (unsigned char)utf8[0] == 0xEF &&
                (unsigned char)utf8[1] == 0xBB &&
                (unsigned char)utf8[2] == 0xBF) {
                utf8.erase(0, 3);
            }
            while (!utf8.empty() && (utf8.back() == '\r' || utf8.back() == '\n' || utf8.back() == ' '))
                utf8.pop_back();
            if (!utf8.empty()) {
                int wlen = MultiByteToWideChar(CP_UTF8, 0, utf8.c_str(), (int)utf8.size(), nullptr, 0);
                if (wlen > 0) {
                    std::wstring wpath(wlen, L'\0');
                    MultiByteToWideChar(CP_UTF8, 0, utf8.c_str(), (int)utf8.size(), &wpath[0], wlen);
                    if (GetFileAttributesW(wpath.c_str()) != INVALID_FILE_ATTRIBUTES) {
                        return wpath;
                    }
                }
            }
        } else {
            CloseHandle(hFile);
        }
    }
    return L"pythonw.exe";
}

static HRESULT DupCoTaskStr(const std::wstring& s, LPWSTR* ppOut) {
    if (!ppOut) return E_POINTER;
    size_t bytes = (s.size() + 1) * sizeof(wchar_t);
    LPWSTR mem = static_cast<LPWSTR>(CoTaskMemAlloc(bytes));
    if (!mem) return E_OUTOFMEMORY;
    memcpy(mem, s.c_str(), bytes);
    *ppOut = mem;
    return S_OK;
}

static std::wstring BuildDesktopIniPath(const std::wstring& folderPath) {
    std::wstring iniPath = folderPath;
    if (!iniPath.empty() && iniPath.back() != L'\\' && iniPath.back() != L'/') {
        iniPath += L"\\";
    }
    iniPath += L"desktop.ini";
    return iniPath;
}

static bool IsSameSolidDynamicAlreadyActive(const std::wstring& rootDir, const std::wstring& folderPath, const std::wstring& slug) {
    // Check if desktop.ini already points into our cache\ folder AND config.json already has this exact solid color
    std::wstring iniPath = BuildDesktopIniPath(folderPath);
    wchar_t curIco[MAX_PATH * 2] = {};
    if (GetPrivateProfileStringW(L".ShellClassInfo", L"IconResource", L"", curIco, _countof(curIco), iniPath.c_str()) == 0) {
        return false;
    }
    std::wstring dataDir = GetDataDir(rootDir);
    std::wstring curIcoStr(curIco);
    std::wstring cacheMarker = dataDir + L"\\cache\\";
    if (StrStrIW(curIcoStr.c_str(), cacheMarker.c_str()) == nullptr) {
        return false;
    }

    // Quick read of config.json to verify color & solid match (avoids closed->open flicker on re-click)
    std::wstring cfgPath = dataDir + L"\\config.json";
    HANDLE hFile = CreateFileW(cfgPath.c_str(), GENERIC_READ, FILE_SHARE_READ | FILE_SHARE_WRITE, nullptr, OPEN_EXISTING, FILE_ATTRIBUTE_NORMAL, nullptr);
    if (hFile == INVALID_HANDLE_VALUE) return false;
    DWORD sz = GetFileSize(hFile, nullptr);
    std::string json;
    if (sz > 0 && sz < 1024 * 1024) {
        json.resize(sz);
        DWORD readBytes = 0;
        if (ReadFile(hFile, &json[0], sz, &readBytes, nullptr)) json.resize(readBytes);
        else json.clear();
    }
    CloseHandle(hFile);
    if (json.empty()) return false;

    // Normalize trailing backslash (keep drive root like "E:\") to match Python's os.path.abspath
    std::wstring normFolder = folderPath;
    while (normFolder.size() > 3 && (normFolder.back() == L'\\' || normFolder.back() == L'/')) {
        normFolder.pop_back();
    }
    int u8len = WideCharToMultiByte(CP_UTF8, 0, normFolder.c_str(), (int)normFolder.size(), nullptr, 0, nullptr, nullptr);
    if (u8len <= 0) return false;
    std::string u8path(u8len, '\0');
    WideCharToMultiByte(CP_UTF8, 0, normFolder.c_str(), (int)normFolder.size(), &u8path[0], u8len, nullptr, nullptr);
    std::string key;
    key.push_back('"');
    for (char c : u8path) {
        if (c >= 'A' && c <= 'Z') c = static_cast<char>(c - 'A' + 'a');
        if (c == '\\') key += "\\\\";
        else if (c == '"') key += "\\\"";
        else key.push_back(c);
    }
    key.push_back('"');

    size_t pos = json.find(key);
    if (pos == std::string::npos) return false;
    size_t braceOpen = json.find('{', pos + key.size());
    size_t braceClose = (braceOpen != std::string::npos) ? json.find('}', braceOpen) : std::string::npos;
    if (braceOpen == std::string::npos || braceClose == std::string::npos) return false;
    std::string block = json.substr(braceOpen, braceClose - braceOpen + 1);

    std::string slugA;
    for (wchar_t wc : slug) slugA.push_back(static_cast<char>(wc));
    std::string colorNeedle = "\"color\": \"" + slugA + "\"";
    bool sameColor = (block.find(colorNeedle) != std::string::npos);
    bool isSolid = (block.find("\"glass\": false") != std::string::npos);
    return sameColor && isSolid;
}

static bool HasNonIconIniKeys(const std::wstring& iniPath) {
    if (GetFileAttributesW(iniPath.c_str()) == INVALID_FILE_ATTRIBUTES) {
        return false;
    }
    wchar_t secNames[4096] = {};
    DWORD secLen = GetPrivateProfileSectionNamesW(secNames, _countof(secNames), iniPath.c_str());
    if (secLen == 0) return false;

    const wchar_t* sec = secNames;
    while (*sec) {
        bool isShellInfo = (_wcsicmp(sec, L".ShellClassInfo") == 0);
        wchar_t kvBuf[4096] = {};
        if (GetPrivateProfileSectionW(sec, kvBuf, _countof(kvBuf), iniPath.c_str()) > 0) {
            const wchar_t* entry = kvBuf;
            while (*entry) {
                if (!isShellInfo) return true;
                const wchar_t* eq = wcschr(entry, L'=');
                std::wstring key = eq ? std::wstring(entry, eq - entry) : std::wstring(entry);
                if (_wcsicmp(key.c_str(), L"IconResource") != 0 &&
                    _wcsicmp(key.c_str(), L"IconFile") != 0 &&
                    _wcsicmp(key.c_str(), L"IconIndex") != 0 &&
                    _wcsicmp(key.c_str(), L"ConfirmFileOp") != 0) {
                    return true;
                }
                entry += wcslen(entry) + 1;
            }
        }
        sec += wcslen(sec) + 1;
    }
    return false;
}

static void FinalizeDesktopIni(const std::wstring& iniPath, bool isSpecialFolder) {
    if (GetFileAttributesW(iniPath.c_str()) == INVALID_FILE_ATTRIBUTES) {
        return;
    }
    if (isSpecialFolder) {
        SetFileAttributesW(iniPath.c_str(), FILE_ATTRIBUTE_HIDDEN | FILE_ATTRIBUTE_SYSTEM);
        return;
    }
    // Normal user folder: add ConfirmFileOp=0 and keep HIDDEN only (no SYSTEM bit)
    // so Windows renders the exact icon without 'desktop.ini is a system file' delete prompts.
    SetFileAttributesW(iniPath.c_str(), FILE_ATTRIBUTE_NORMAL);
    WritePrivateProfileStringW(L".ShellClassInfo", L"ConfirmFileOp", L"0", iniPath.c_str());
    WritePrivateProfileStringW(nullptr, nullptr, nullptr, iniPath.c_str());
    SetFileAttributesW(iniPath.c_str(), FILE_ATTRIBUTE_HIDDEN);
}

static bool ApplyPresetIconInstant(const std::wstring& rootDir, const std::wstring& folderPath, const std::wstring& icoPath, const std::wstring& slug) {
    // Strip optional ",0" index suffix
    std::wstring cleanIco = icoPath;
    size_t comma = cleanIco.rfind(L',');
    if (comma != std::wstring::npos) {
        cleanIco = cleanIco.substr(0, comma);
    }
    if (cleanIco.empty() || GetFileAttributesW(cleanIco.c_str()) == INVALID_FILE_ATTRIBUTES) {
        return false;
    }

    // Avoid flashing closed->open when user re-clicks the exact same solid preset on a dynamic folder
    if (IsSameSolidDynamicAlreadyActive(rootDir, folderPath, slug)) {
        return false;
    }

    std::wstring iniPath = BuildDesktopIniPath(folderPath);
    bool isSpecialFolder = HasNonIconIniKeys(iniPath);

    SHFOLDERCUSTOMSETTINGS fcs = {};
    fcs.dwSize = sizeof(fcs);
    fcs.dwMask = FCSM_ICONFILE;
    fcs.pszIconFile = const_cast<LPWSTR>(cleanIco.c_str());
    fcs.cchIconFile = 0;
    fcs.iIconIndex = 0;

    SHGetSetFolderCustomSettings(&fcs, folderPath.c_str(), FCS_FORCEWRITE);
    FinalizeDesktopIni(iniPath, isSpecialFolder);
    SHChangeNotify(SHCNE_ATTRIBUTES, SHCNF_PATHW | SHCNF_FLUSHNOWAIT, folderPath.c_str(), nullptr);
    SHChangeNotify(SHCNE_UPDATEITEM, SHCNF_PATHW | SHCNF_FLUSH, folderPath.c_str(), nullptr);
    return true;
}

static void ResetFolderIconInstant(const std::wstring& folderPath) {
    std::wstring iniPath = BuildDesktopIniPath(folderPath);
    if (GetFileAttributesW(iniPath.c_str()) != INVALID_FILE_ATTRIBUTES) {
        SetFileAttributesW(iniPath.c_str(), FILE_ATTRIBUTE_NORMAL);
        // Strip ONLY icon keys so Windows special-folder metadata (Desktop, Documents, etc.) stays safe
        WritePrivateProfileStringW(L".ShellClassInfo", L"IconResource", nullptr, iniPath.c_str());
        WritePrivateProfileStringW(L".ShellClassInfo", L"IconFile", nullptr, iniPath.c_str());
        WritePrivateProfileStringW(L".ShellClassInfo", L"IconIndex", nullptr, iniPath.c_str());
        WritePrivateProfileStringW(L".ShellClassInfo", L"ConfirmFileOp", nullptr, iniPath.c_str());
        WritePrivateProfileStringW(nullptr, nullptr, nullptr, iniPath.c_str());

        bool hasOtherKeys = false;
        wchar_t secNames[4096] = {};
        DWORD secLen = GetPrivateProfileSectionNamesW(secNames, _countof(secNames), iniPath.c_str());
        if (secLen > 0) {
            const wchar_t* sec = secNames;
            while (*sec) {
                wchar_t kvBuf[4096] = {};
                if (GetPrivateProfileSectionW(sec, kvBuf, _countof(kvBuf), iniPath.c_str()) > 0 && kvBuf[0] != L'\0') {
                    hasOtherKeys = true;
                    break;
                }
                sec += wcslen(sec) + 1;
            }
        }

        if (hasOtherKeys) {
            SetFileAttributesW(iniPath.c_str(), FILE_ATTRIBUTE_HIDDEN | FILE_ATTRIBUTE_SYSTEM);
        } else {
            DeleteFileW(iniPath.c_str());
            PathUnmakeSystemFolderW(folderPath.c_str());
        }
    } else {
        PathUnmakeSystemFolderW(folderPath.c_str());
    }
    SHChangeNotify(SHCNE_ATTRIBUTES, SHCNF_PATHW | SHCNF_FLUSHNOWAIT, folderPath.c_str(), nullptr);
    SHChangeNotify(SHCNE_UPDATEITEM, SHCNF_PATHW | SHCNF_FLUSH, folderPath.c_str(), nullptr);
}

static void LaunchSilentProcess(const std::wstring& exe, const std::wstring& args, const std::wstring& workDir) {
    std::wstring cmdLine = QuoteArg(exe) + L" " + args;
    std::vector<wchar_t> cmdBuf(cmdLine.begin(), cmdLine.end());
    cmdBuf.push_back(L'\0');

    STARTUPINFOW si = {};
    si.cb = sizeof(si);
    si.dwFlags = STARTF_USESHOWWINDOW;
    si.wShowWindow = SW_HIDE;

    PROCESS_INFORMATION pi = {};
    if (CreateProcessW(
            nullptr,
            cmdBuf.data(),
            nullptr,
            nullptr,
            FALSE,
            CREATE_NO_WINDOW | DETACHED_PROCESS,
            nullptr,
            workDir.empty() ? nullptr : workDir.c_str(),
            &si,
            &pi)) {
        CloseHandle(pi.hThread);
        CloseHandle(pi.hProcess);
    }
}

struct StagedLaunchParams {
    std::wstring rootDir;
    std::wstring dataDir;
    std::wstring exePath;
    std::wstring args;
    std::wstring workDir;
};

static DWORD WINAPI StagedLaunchThreadProc(LPVOID lpParam) {
    StagedLaunchParams* p = static_cast<StagedLaunchParams*>(lpParam);
    if (p) {
        EnsureStoreRuntimeStaged(p->rootDir, p->dataDir);
        LaunchSilentProcess(p->exePath, p->args, p->workDir);
        delete p;
    }
    InterlockedDecrement(&g_cDllRef);
    return 0;
}

static void LaunchWithAutoStage(const std::wstring& rootDir, const std::wstring& exePath, const std::wstring& args, const std::wstring& workDir) {
    std::wstring dataDir = GetDataDir(rootDir);
    if (!IsStorePackageRoot(rootDir) || IsStoreRuntimeStaged(rootDir, dataDir)) {
        LaunchSilentProcess(exePath, args, workDir);
        return;
    }
    StagedLaunchParams* params = new (std::nothrow) StagedLaunchParams{ rootDir, dataDir, exePath, args, workDir };
    if (!params) return;
    InterlockedIncrement(&g_cDllRef);
    HANDLE hThread = CreateThread(nullptr, 0, StagedLaunchThreadProc, params, 0, nullptr);
    if (hThread) {
        CloseHandle(hThread);
    } else {
        InterlockedDecrement(&g_cDllRef);
        delete params;
    }
}

static std::wstring GetFolderPathFromSite(IUnknown* pSite) {
    if (!pSite) return L"";
    std::wstring result;
    IServiceProvider* pSp = nullptr;
    if (SUCCEEDED(pSite->QueryInterface(IID_PPV_ARGS(&pSp))) && pSp) {
        IShellBrowser* pBrowser = nullptr;
        if (SUCCEEDED(pSp->QueryService(SID_STopLevelBrowser, IID_PPV_ARGS(&pBrowser))) && pBrowser) {
            IShellView* pView = nullptr;
            if (SUCCEEDED(pBrowser->QueryActiveShellView(&pView)) && pView) {
                IFolderView* pFolderView = nullptr;
                if (SUCCEEDED(pView->QueryInterface(IID_PPV_ARGS(&pFolderView))) && pFolderView) {
                    IPersistFolder2* pPersist = nullptr;
                    if (SUCCEEDED(pFolderView->GetFolder(IID_PPV_ARGS(&pPersist))) && pPersist) {
                        LPITEMIDLIST pidl = nullptr;
                        if (SUCCEEDED(pPersist->GetCurFolder(&pidl)) && pidl) {
                            wchar_t pathBuf[MAX_PATH * 2] = {};
                            if (SHGetPathFromIDListW(pidl, pathBuf)) {
                                result = pathBuf;
                            }
                            CoTaskMemFree(pidl);
                        }
                        pPersist->Release();
                    }
                    pFolderView->Release();
                }
                pView->Release();
            }
            pBrowser->Release();
        }
        pSp->Release();
    }
    return result;
}

static std::vector<std::wstring> ExtractTargetFolders(IShellItemArray* psiItemArray, IUnknown* pSite) {
    std::vector<std::wstring> folders;
    if (psiItemArray) {
        DWORD count = 0;
        if (SUCCEEDED(psiItemArray->GetCount(&count))) {
            for (DWORD i = 0; i < count; ++i) {
                IShellItem* pItem = nullptr;
                if (SUCCEEDED(psiItemArray->GetItemAt(i, &pItem)) && pItem) {
                    SFGAOF attrs = 0;
                    if (SUCCEEDED(pItem->GetAttributes(SFGAO_FOLDER | SFGAO_FILESYSTEM, &attrs)) &&
                        (attrs & SFGAO_FOLDER) && (attrs & SFGAO_FILESYSTEM)) {
                        LPWSTR pszPath = nullptr;
                        if (SUCCEEDED(pItem->GetDisplayName(SIGDN_FILESYSPATH, &pszPath)) && pszPath) {
                            folders.emplace_back(pszPath);
                            CoTaskMemFree(pszPath);
                        }
                    }
                    pItem->Release();
                }
            }
        }
    }
    if (folders.empty() && pSite) {
        std::wstring bgFolder = GetFolderPathFromSite(pSite);
        if (!bgFolder.empty()) {
            folders.push_back(bgFolder);
        }
    }
    return folders;
}

enum class SubAction {
    OpenPicker,
    Refresh,
    Reset,
    Separator,
    ApplyColor,
};

// --- Individual Sub-Command Item ---
class FluentSubCommand final : public IExplorerCommand {
public:
    FluentSubCommand(SubAction action, std::wstring title, std::wstring iconPath, std::wstring colorSlug, IUnknown* pSite)
        : m_ref(1), m_action(action), m_title(std::move(title)), m_iconPath(std::move(iconPath)), m_colorSlug(std::move(colorSlug)), m_site(pSite) {
        InterlockedIncrement(&g_cDllRef);
        if (m_site) m_site->AddRef();
    }

    ~FluentSubCommand() {
        if (m_site) m_site->Release();
        InterlockedDecrement(&g_cDllRef);
    }

    // IUnknown
    IFACEMETHODIMP QueryInterface(REFIID riid, void** ppv) override {
        if (!ppv) return E_POINTER;
        if (riid == IID_IUnknown || riid == IID_IExplorerCommand) {
            *ppv = static_cast<IExplorerCommand*>(this);
            AddRef();
            return S_OK;
        }
        *ppv = nullptr;
        return E_NOINTERFACE;
    }

    IFACEMETHODIMP_(ULONG) AddRef() override { return InterlockedIncrement(&m_ref); }
    IFACEMETHODIMP_(ULONG) Release() override {
        ULONG c = InterlockedDecrement(&m_ref);
        if (c == 0) delete this;
        return c;
    }

    // IExplorerCommand
    IFACEMETHODIMP GetTitle(IShellItemArray*, LPWSTR* ppszName) override {
        if (m_action == SubAction::Separator) {
            if (ppszName) *ppszName = nullptr;
            return S_FALSE;
        }
        return DupCoTaskStr(m_title, ppszName);
    }

    IFACEMETHODIMP GetIcon(IShellItemArray*, LPWSTR* ppszIcon) override {
        if (m_iconPath.empty()) {
            if (ppszIcon) *ppszIcon = nullptr;
            return E_NOTIMPL;
        }
        return DupCoTaskStr(m_iconPath, ppszIcon);
    }

    IFACEMETHODIMP GetToolTip(IShellItemArray*, LPWSTR* ppszInfotip) override {
        if (ppszInfotip) *ppszInfotip = nullptr;
        return E_NOTIMPL;
    }

    IFACEMETHODIMP GetCanonicalName(GUID* pguidCommandName) override {
        if (pguidCommandName) *pguidCommandName = GUID_NULL;
        return E_NOTIMPL;
    }

    IFACEMETHODIMP GetState(IShellItemArray*, BOOL, EXPCMDSTATE* pCmdState) override {
        if (!pCmdState) return E_POINTER;
        *pCmdState = ECS_ENABLED;
        return S_OK;
    }

    IFACEMETHODIMP Invoke(IShellItemArray* psiItemArray, IBindCtx*) override {
        if (m_action == SubAction::Separator) return S_OK;

        std::vector<std::wstring> folders = ExtractTargetFolders(psiItemArray, m_site);
        if (folders.empty()) return S_OK;

        std::wstring dllDir = GetDllDir();
        std::wstring rootDir = GetRootDir();
        std::wstring execRoot = IsStorePackageRoot(rootDir) ? GetDataDir(rootDir) : rootDir;
        std::wstring pythonw = IsStorePackageRoot(rootDir) ? (execRoot + L"\\runtime\\pythonw.exe") : ReadPythonwPath();
        std::wstring cliPy = execRoot + L"\\engine\\cli.py";

        if (m_action == SubAction::OpenPicker) {
            POINT pt = {};
            GetCursorPos(&pt);
            // v2.1.0 Fast Path (~3-10ms): summon pre-warmed host over Named Pipe (waits up to 1200ms while host mutex stays alive)
            if (folder_color::shell_hook::TrySummonWarmHost(pt.x, pt.y, folders, 1200, 150)) {
                return S_OK;
            }
            // Tier-0 Cold Fallback: launch Flyout directly (zero runtime/ staging stall, never drops a click!)
            std::wstring flyoutExe = ResolveTier0FlyoutExe();
            std::wstring args = L"--pos " + std::to_wstring(pt.x) + L" " + std::to_wstring(pt.y);
            for (const auto& folder : folders) {
                args += L" " + QuoteArg(folder);
            }
            LaunchSilentProcess(flyoutExe, args, rootDir);
            return S_OK;
        }

        // Batch all selected folders into ONE background cli.py process (zero config.json race, N-times less overhead)
        if (m_action == SubAction::Refresh) {
            std::wstring args = QuoteArg(cliPy) + L" refresh-batch";
            for (const auto& folder : folders) {
                args += L" " + QuoteArg(folder);
            }
            LaunchWithAutoStage(rootDir, pythonw, args, execRoot);
        } else if (m_action == SubAction::Reset) {
            std::wstring args = QuoteArg(cliPy) + L" reset-batch --already-reset";
            for (const auto& folder : folders) {
                ResetFolderIconInstant(folder);
                args += L" " + QuoteArg(folder);
            }
            LaunchWithAutoStage(rootDir, pythonw, args, execRoot);
        } else if (m_action == SubAction::ApplyColor) {
            std::wstring cleanIco = m_iconPath;
            size_t comma = cleanIco.rfind(L',');
            if (comma != std::wstring::npos) cleanIco = cleanIco.substr(0, comma);
            std::wstring persistentIco = EnsurePersistentPresetIco(rootDir, cleanIco);

            bool allPreapplied = true;
            for (const auto& folder : folders) {
                if (!ApplyPresetIconInstant(rootDir, folder, persistentIco, m_colorSlug)) {
                    allPreapplied = false;
                }
            }

            std::wstring args = QuoteArg(cliPy) + L" apply-batch " + QuoteArg(m_colorSlug);
            for (const auto& folder : folders) {
                args += L" " + QuoteArg(folder);
            }
            if (allPreapplied && !persistentIco.empty()) {
                args += L" --preapplied-ico " + QuoteArg(persistentIco);
            }
            LaunchWithAutoStage(rootDir, pythonw, args, execRoot);
        }
        return S_OK;
    }

    IFACEMETHODIMP GetFlags(EXPCMDFLAGS* pFlags) override {
        if (!pFlags) return E_POINTER;
        *pFlags = (m_action == SubAction::Separator) ? ECF_ISSEPARATOR : ECF_DEFAULT;
        return S_OK;
    }

    IFACEMETHODIMP EnumSubCommands(IEnumExplorerCommand** ppEnum) override {
        if (ppEnum) *ppEnum = nullptr;
        return E_NOTIMPL;
    }

private:
    long m_ref;
    SubAction m_action;
    std::wstring m_title;
    std::wstring m_iconPath;
    std::wstring m_colorSlug;
    IUnknown* m_site;
};

// --- Enumerator for Sub-Commands ---
class FluentEnumCommands final : public IEnumExplorerCommand {
public:
    explicit FluentEnumCommands(std::vector<IExplorerCommand*> items)
        : m_ref(1), m_items(std::move(items)), m_index(0) {
        InterlockedIncrement(&g_cDllRef);
    }

    ~FluentEnumCommands() {
        for (auto* cmd : m_items) {
            if (cmd) cmd->Release();
        }
        InterlockedDecrement(&g_cDllRef);
    }

    IFACEMETHODIMP QueryInterface(REFIID riid, void** ppv) override {
        if (!ppv) return E_POINTER;
        if (riid == IID_IUnknown || riid == IID_IEnumExplorerCommand) {
            *ppv = static_cast<IEnumExplorerCommand*>(this);
            AddRef();
            return S_OK;
        }
        *ppv = nullptr;
        return E_NOINTERFACE;
    }

    IFACEMETHODIMP_(ULONG) AddRef() override { return InterlockedIncrement(&m_ref); }
    IFACEMETHODIMP_(ULONG) Release() override {
        ULONG c = InterlockedDecrement(&m_ref);
        if (c == 0) delete this;
        return c;
    }

    IFACEMETHODIMP Next(ULONG celt, IExplorerCommand** pUICommand, ULONG* pceltFetched) override {
        ULONG fetched = 0;
        while (fetched < celt && m_index < m_items.size()) {
            IExplorerCommand* cmd = m_items[m_index++];
            cmd->AddRef();
            pUICommand[fetched++] = cmd;
        }
        if (pceltFetched) *pceltFetched = fetched;
        return (fetched == celt) ? S_OK : S_FALSE;
    }

    IFACEMETHODIMP Skip(ULONG celt) override {
        if (m_index + celt <= m_items.size()) {
            m_index += celt;
            return S_OK;
        }
        m_index = m_items.size();
        return S_FALSE;
    }

    IFACEMETHODIMP Reset() override {
        m_index = 0;
        return S_OK;
    }

    IFACEMETHODIMP Clone(IEnumExplorerCommand** ppenum) override {
        if (ppenum) *ppenum = nullptr;
        return E_NOTIMPL;
    }

private:
    long m_ref;
    std::vector<IExplorerCommand*> m_items;
    size_t m_index;
};

// --- Root Top-Level Command ("Folder Color") ---
class FluentRootCommand final : public IExplorerCommand, public IObjectWithSite {
public:
    FluentRootCommand() : m_ref(1), m_site(nullptr) {
        InterlockedIncrement(&g_cDllRef);
    }

    ~FluentRootCommand() {
        if (m_site) m_site->Release();
        InterlockedDecrement(&g_cDllRef);
    }

    IFACEMETHODIMP QueryInterface(REFIID riid, void** ppv) override {
        if (!ppv) return E_POINTER;
        if (riid == IID_IUnknown || riid == IID_IExplorerCommand) {
            *ppv = static_cast<IExplorerCommand*>(this);
            AddRef();
            return S_OK;
        }
        if (riid == IID_IObjectWithSite) {
            *ppv = static_cast<IObjectWithSite*>(this);
            AddRef();
            return S_OK;
        }
        *ppv = nullptr;
        return E_NOINTERFACE;
    }

    IFACEMETHODIMP_(ULONG) AddRef() override { return InterlockedIncrement(&m_ref); }
    IFACEMETHODIMP_(ULONG) Release() override {
        ULONG c = InterlockedDecrement(&m_ref);
        if (c == 0) delete this;
        return c;
    }

    // IObjectWithSite
    IFACEMETHODIMP SetSite(IUnknown* pUnkSite) override {
        if (m_site) m_site->Release();
        m_site = pUnkSite;
        if (m_site) m_site->AddRef();
        return S_OK;
    }

    IFACEMETHODIMP GetSite(REFIID riid, void** ppvSite) override {
        if (!m_site) {
            if (ppvSite) *ppvSite = nullptr;
            return E_FAIL;
        }
        return m_site->QueryInterface(riid, ppvSite);
    }

    // IExplorerCommand
    IFACEMETHODIMP GetTitle(IShellItemArray*, LPWSTR* ppszName) override {
        return DupCoTaskStr(L"Folder Color", ppszName);
    }

    IFACEMETHODIMP GetIcon(IShellItemArray*, LPWSTR* ppszIcon) override {
        std::wstring iconPath = GetRootDir() + L"\\icons\\Purple.ico,0";
        return DupCoTaskStr(iconPath, ppszIcon);
    }

    IFACEMETHODIMP GetToolTip(IShellItemArray*, LPWSTR* ppszInfotip) override {
        return DupCoTaskStr(L"Change folder color with Fluent Dynamic Folder Icons", ppszInfotip);
    }

    IFACEMETHODIMP GetCanonicalName(GUID* pguidCommandName) override {
        if (!pguidCommandName) return E_POINTER;
        *pguidCommandName = CLSID_FluentFolderMenu;
        return S_OK;
    }

    IFACEMETHODIMP GetState(IShellItemArray* psiItemArray, BOOL, EXPCMDSTATE* pCmdState) override {
        if (!pCmdState) return E_POINTER;
        // Enable for filesystem folders or directory background
        if (psiItemArray) {
            auto folders = ExtractTargetFolders(psiItemArray, m_site);
            *pCmdState = folders.empty() ? ECS_HIDDEN : ECS_ENABLED;
        } else {
            *pCmdState = ECS_ENABLED;
        }
        return S_OK;
    }

    IFACEMETHODIMP Invoke(IShellItemArray*, IBindCtx*) override {
        return S_OK;
    }

    IFACEMETHODIMP GetFlags(EXPCMDFLAGS* pFlags) override {
        if (!pFlags) return E_POINTER;
        *pFlags = ECF_HASSUBCOMMANDS;
        return S_OK;
    }

    IFACEMETHODIMP EnumSubCommands(IEnumExplorerCommand** ppEnum) override {
        if (!ppEnum) return E_POINTER;

        // v2.1.0 Hover Pre-Warm (Tier-0, non-blocking <0.5ms):
        // Silently warms FluentColorFlyout.exe off-screen while the user reads the submenu.
        folder_color::shell_hook::PrewarmFlyoutOnMenuHover(
            ResolveTier0FlyoutExe(),
            GetRootDir(),
            LaunchSilentProcess);

        std::wstring iconsDir = GetRootDir() + L"\\icons\\";
        std::vector<IExplorerCommand*> items;

        auto addItem = [&](FluentSubCommand* cmd) {
            if (cmd) items.push_back(cmd);
        };
        for (const auto& c : kColors) {
            addItem(new (std::nothrow) FluentSubCommand(
                SubAction::ApplyColor, c.title, iconsDir + c.icoFile + L",0", c.slug, m_site));
        }

        addItem(new (std::nothrow) FluentSubCommand(
            SubAction::Separator, L"", L"", L"", m_site));
        addItem(new (std::nothrow) FluentSubCommand(
            SubAction::OpenPicker, L"Custom Color...", iconsDir + L"Purple.ico,0", L"", m_site));
        addItem(new (std::nothrow) FluentSubCommand(
            SubAction::Refresh, L"Refresh Dynamic Thumbnail", L"shell32.dll,-16739", L"", m_site));
        addItem(new (std::nothrow) FluentSubCommand(
            SubAction::Reset, L"Reset to Default Folder", L"imageres.dll,-3", L"", m_site));

        auto* enumerator = new (std::nothrow) FluentEnumCommands(std::move(items));
        if (!enumerator) return E_OUTOFMEMORY;
        *ppEnum = enumerator;
        return S_OK;
    }

private:
    long m_ref;
    IUnknown* m_site;
};

// --- COM Class Factory ---
class FluentClassFactory final : public IClassFactory {
public:
    FluentClassFactory() : m_ref(1) { InterlockedIncrement(&g_cDllRef); }
    ~FluentClassFactory() { InterlockedDecrement(&g_cDllRef); }

    IFACEMETHODIMP QueryInterface(REFIID riid, void** ppv) override {
        if (!ppv) return E_POINTER;
        if (riid == IID_IUnknown || riid == IID_IClassFactory) {
            *ppv = static_cast<IClassFactory*>(this);
            AddRef();
            return S_OK;
        }
        *ppv = nullptr;
        return E_NOINTERFACE;
    }

    IFACEMETHODIMP_(ULONG) AddRef() override { return InterlockedIncrement(&m_ref); }
    IFACEMETHODIMP_(ULONG) Release() override {
        ULONG c = InterlockedDecrement(&m_ref);
        if (c == 0) delete this;
        return c;
    }

    IFACEMETHODIMP CreateInstance(IUnknown* pUnkOuter, REFIID riid, void** ppv) override {
        if (!ppv) return E_POINTER;
        *ppv = nullptr;
        if (pUnkOuter) return CLASS_E_NOAGGREGATION;
        auto* cmd = new (std::nothrow) FluentRootCommand();
        if (!cmd) return E_OUTOFMEMORY;
        HRESULT hr = cmd->QueryInterface(riid, ppv);
        cmd->Release();
        return hr;
    }

    IFACEMETHODIMP LockServer(BOOL fLock) override {
        if (fLock) InterlockedIncrement(&g_cDllRef);
        else InterlockedDecrement(&g_cDllRef);
        return S_OK;
    }

private:
    long m_ref;
};

BOOL APIENTRY DllMain(HMODULE hModule, DWORD ul_reason_for_call, LPVOID) {
    if (ul_reason_for_call == DLL_PROCESS_ATTACH) {
        g_hModule = hModule;
        DisableThreadLibraryCalls(hModule);
    }
    return TRUE;
}

STDAPI DllCanUnloadNow() {
    return (g_cDllRef == 0) ? S_OK : S_FALSE;
}

STDAPI DllGetClassObject(REFCLSID rclsid, REFIID riid, LPVOID* ppv) {
    if (!ppv) return E_POINTER;
    *ppv = nullptr;
    if (rclsid != CLSID_FluentFolderMenu) return CLASS_E_CLASSNOTAVAILABLE;
    auto* factory = new (std::nothrow) FluentClassFactory();
    if (!factory) return E_OUTOFMEMORY;
    HRESULT hr = factory->QueryInterface(riid, ppv);
    factory->Release();
    return hr;
}
