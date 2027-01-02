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
#include "DesktopIniHelper.hpp"
#include "GeneratedPalette.hpp"
#include "LastCustomColorHelper.hpp"

#pragma comment(lib, "ole32.lib")
#pragma comment(lib, "shell32.lib")
#pragma comment(lib, "shlwapi.lib")
#pragma comment(lib, "advapi32.lib")

using folder_color::shell_common::QuoteArg;
using folder_color::shell_common::BuildDesktopIniPath;
using folder_color::shell_common::LaunchSilentProcess;
using folder_color::shell_common::LaunchUnpackagedSilentProcess;

// CLSID: {7F4B2C91-3D5E-4A89-9E12-6B8C1F4D9A01}
static const GUID CLSID_FluentFolderMenu =
    { 0x7f4b2c91, 0x3d5e, 0x4a89, { 0x9e, 0x12, 0x6b, 0x8c, 0x1f, 0x4d, 0x9a, 0x01 } };

static HMODULE g_hModule = nullptr;
static long g_cDllRef = 0;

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

static void MarkDirectoryHiddenW(const std::wstring& dir) {
    DWORD attr = GetFileAttributesW(dir.c_str());
    if (attr != INVALID_FILE_ATTRIBUTES && !(attr & FILE_ATTRIBUTE_HIDDEN)) {
        SetFileAttributesW(dir.c_str(), attr | FILE_ATTRIBUTE_HIDDEN);
    }
}

static std::wstring GetDataDir(const std::wstring& rootDir) {
    // When packaged inside Microsoft Store read-only WindowsApps, store all mutable state,
    // staged executable runtime, and persistent icon copies in hidden %USERPROFILE%\.FolderColorData
    // (never %LOCALAPPDATA%, which MSIX silently redirects into LocalCache\Local\ VFS!).
    if (IsStorePackageRoot(rootDir)) {
        wchar_t userProf[MAX_PATH * 2] = {};
        DWORD n = GetEnvironmentVariableW(L"USERPROFILE", userProf, _countof(userProf));
        if (n > 0 && n < _countof(userProf)) {
            std::wstring dataDir = std::wstring(userProf, n) + L"\\.FolderColorData";
            CreateDirectoryW(dataDir.c_str(), nullptr);
            MarkDirectoryHiddenW(dataDir);
            return dataDir;
        }
    }
    return rootDir;
}

static void CopyDirNoOverwriteSilent(const std::wstring& srcDir, const std::wstring& dstDir) {
    DWORD sa = GetFileAttributesW(srcDir.c_str());
    if (sa == INVALID_FILE_ATTRIBUTES || !(sa & FILE_ATTRIBUTE_DIRECTORY)) return;
    CreateDirectoryW(dstDir.c_str(), nullptr);
    WIN32_FIND_DATAW fd = {};
    HANDLE hFind = FindFirstFileW((srcDir + L"\\*").c_str(), &fd);
    if (hFind == INVALID_HANDLE_VALUE) return;
    do {
        if (wcscmp(fd.cFileName, L".") == 0 || wcscmp(fd.cFileName, L"..") == 0) continue;
        std::wstring sp = srcDir + L"\\" + fd.cFileName;
        std::wstring dp = dstDir + L"\\" + fd.cFileName;
        if (fd.dwFileAttributes & FILE_ATTRIBUTE_DIRECTORY) {
            CopyDirNoOverwriteSilent(sp, dp);
        } else {
            CopyFileW(sp.c_str(), dp.c_str(), TRUE); // fail-if-exists: never overwrite newer files
        }
    } while (FindNextFileW(hFind, &fd));
    FindClose(hFind);
}

static void MigrateLegacyStoreDataIfNeeded(const std::wstring& dataDir) {
    std::wstring targetCfg = dataDir + L"\\config.json";
    if (GetFileAttributesW(targetCfg.c_str()) != INVALID_FILE_ATTRIBUTES) return;

    wchar_t localApp[MAX_PATH * 2] = {};
    DWORD n = GetEnvironmentVariableW(L"LOCALAPPDATA", localApp, _countof(localApp));
    if (n == 0 || n >= _countof(localApp)) return;
    std::wstring legacyDir = std::wstring(localApp, n) + L"\\FolderColorData";
    if (_wcsicmp(legacyDir.c_str(), dataDir.c_str()) == 0) return;

    std::wstring legacyCfg = legacyDir + L"\\config.json";
    if (GetFileAttributesW(legacyCfg.c_str()) == INVALID_FILE_ATTRIBUTES) return;

    CopyFileW(legacyCfg.c_str(), targetCfg.c_str(), TRUE);
    std::wstring legacyBak = legacyDir + L"\\config.json.bak";
    if (GetFileAttributesW(legacyBak.c_str()) != INVALID_FILE_ATTRIBUTES) {
        CopyFileW(legacyBak.c_str(), (dataDir + L"\\config.json.bak").c_str(), TRUE);
    }
    CreateDirectoryW((dataDir + L"\\icons").c_str(), nullptr);
    CopyDirNoOverwriteSilent(legacyDir + L"\\icons\\custom", dataDir + L"\\icons\\custom");
    CopyDirNoOverwriteSilent(legacyDir + L"\\icons\\glass", dataDir + L"\\icons\\glass");
    CopyDirNoOverwriteSilent(legacyDir + L"\\cache", dataDir + L"\\cache");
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
           FileExistsNonEmptyW(dataDir + L"\\engine\\cli.py") &&
           FileExistsNonEmptyW(dataDir + L"\\engine\\cache_store.py") &&
           FileExistsNonEmptyW(dataDir + L"\\engine\\watcher_reducer.py") &&
           FileExistsNonEmptyW(dataDir + L"\\engine\\diag_log.py");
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
        MarkDirectoryHiddenW(dataDir);
        MigrateLegacyStoreDataIfNeeded(dataDir);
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
            FileExistsNonEmptyW(stageEng + L"\\cli.py") &&
            FileExistsNonEmptyW(stageEng + L"\\cache_store.py") &&
            FileExistsNonEmptyW(stageEng + L"\\watcher_reducer.py") &&
            FileExistsNonEmptyW(stageEng + L"\\diag_log.py")) {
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

static void ResolveFlyoutLaunchTarget(std::wstring& outExe, std::wstring& outWorkDir, bool& outUnpackaged) {
    std::wstring rootDir = GetRootDir();
    std::wstring dataDir = GetDataDir(rootDir);
    if (IsStorePackageRoot(rootDir) && IsStoreRuntimeStaged(rootDir, dataDir)) {
        std::wstring stagedFlyout = dataDir + L"\\shell_ext\\FluentColorFlyout.exe";
        if (FileExistsNonEmptyW(stagedFlyout)) {
            outExe = stagedFlyout;
            outWorkDir = dataDir;
            outUnpackaged = true;
            return;
        }
    }
    outExe = ResolveTier0FlyoutExe();
    outWorkDir = rootDir;
    outUnpackaged = false;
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

static HRESULT DupCoTaskStr(const std::wstring& s, LPWSTR* ppOut) {
    if (!ppOut) return E_POINTER;
    size_t bytes = (s.size() + 1) * sizeof(wchar_t);
    LPWSTR mem = static_cast<LPWSTR>(CoTaskMemAlloc(bytes));
    if (!mem) return E_OUTOFMEMORY;
    memcpy(mem, s.c_str(), bytes);
    *ppOut = mem;
    return S_OK;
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

    return folder_color::shell_common::ApplyIconToFolderNative(folderPath, cleanIco);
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
        LaunchUnpackagedSilentProcess(p->exePath, p->args, p->workDir);
        delete p;
    }
    InterlockedDecrement(&g_cDllRef);
    return 0;
}

static void LaunchWithAutoStage(const std::wstring& rootDir, const std::wstring& exePath, const std::wstring& args, const std::wstring& workDir) {
    std::wstring dataDir = GetDataDir(rootDir);
    if (!IsStorePackageRoot(rootDir) || IsStoreRuntimeStaged(rootDir, dataDir)) {
        LaunchUnpackagedSilentProcess(exePath, args, workDir);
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
    ApplyLastCustom,
};

// --- Individual Sub-Command Item ---
class FluentSubCommand final : public IExplorerCommand {
public:
    FluentSubCommand(
        SubAction action,
        std::wstring title,
        std::wstring iconPath,
        std::wstring colorSlug,
        IUnknown* pSite,
        bool glass = false,
        int frost = 62)
        : m_ref(1),
          m_action(action),
          m_title(std::move(title)),
          m_iconPath(std::move(iconPath)),
          m_colorSlug(std::move(colorSlug)),
          m_site(pSite),
          m_glass(glass),
          m_frost(folder_color::last_custom::SnapFrostLevel(frost)) {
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
        std::wstring pythonw = IsStorePackageRoot(rootDir)
            ? (execRoot + L"\\runtime\\pythonw.exe")
            : folder_color::shell_common::ReadPythonwPath(rootDir, dllDir);
        std::wstring cliPy = execRoot + L"\\engine\\cli.py";

        if (m_action == SubAction::OpenPicker) {
            POINT pt = {};
            GetCursorPos(&pt);
            // v2.1.0 Fast Path (~3-10ms): summon pre-warmed host over Named Pipe (waits up to 1200ms while host mutex stays alive)
            if (folder_color::shell_hook::TrySummonWarmHost(pt.x, pt.y, folders, 1200, 150)) {
                return S_OK;
            }
            // Cold Fallback: prefer staged unpackaged Flyout when Store is already staged,
            // else Tier-0 direct launch (preserves WindowsApps\ read ACL for first-ever staging).
            std::wstring flyoutExe, flyoutWorkDir;
            bool unpackagedFlyout = false;
            ResolveFlyoutLaunchTarget(flyoutExe, flyoutWorkDir, unpackagedFlyout);
            std::wstring args = L"--pos " + std::to_wstring(pt.x) + L" " + std::to_wstring(pt.y);
            for (const auto& folder : folders) {
                args += L" " + QuoteArg(folder);
            }
            if (unpackagedFlyout) {
                LaunchUnpackagedSilentProcess(flyoutExe, args, flyoutWorkDir);
            } else {
                LaunchSilentProcess(flyoutExe, args, flyoutWorkDir);
            }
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
                folder_color::shell_common::ResetFolderIconSafe(folder);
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
        } else if (m_action == SubAction::ApplyLastCustom) {
            std::wstring cleanIco = m_iconPath;
            size_t comma = cleanIco.rfind(L',');
            if (comma != std::wstring::npos) cleanIco = cleanIco.substr(0, comma);

            bool isCachedCustomIco =
                (StrStrIW(cleanIco.c_str(), L"\\icons\\custom\\") != nullptr ||
                 StrStrIW(cleanIco.c_str(), L"\\icons\\glass\\") != nullptr) &&
                GetFileAttributesW(cleanIco.c_str()) != INVALID_FILE_ATTRIBUTES;

            bool allPreapplied = false;
            if (isCachedCustomIco) {
                std::wstring customSlug;
                if (m_colorSlug.size() == 7 && m_colorSlug[0] == L'#') {
                    customSlug = L"custom_";
                    for (size_t k = 1; k < 7; ++k) {
                        wchar_t wc = m_colorSlug[k];
                        if (wc >= L'A' && wc <= L'Z') wc = static_cast<wchar_t>(wc - L'A' + L'a');
                        customSlug.push_back(wc);
                    }
                }
                allPreapplied = true;
                for (const auto& folder : folders) {
                    if (!m_glass && !customSlug.empty() &&
                        IsSameSolidDynamicAlreadyActive(rootDir, folder, customSlug)) {
                        allPreapplied = false;
                        continue;
                    }
                    if (!folder_color::shell_common::ApplyIconToFolderNative(folder, cleanIco)) {
                        allPreapplied = false;
                    }
                }
            }

            std::wstring args = QuoteArg(cliPy) + L" apply-batch " + QuoteArg(m_colorSlug);
            for (const auto& folder : folders) {
                args += L" " + QuoteArg(folder);
            }
            if (m_glass) {
                args += L" --glass --blur " + std::to_wstring(m_frost) +
                        L" --transparency " + std::to_wstring(100 - m_frost);
            } else {
                args += L" --solid";
            }
            if (allPreapplied && isCachedCustomIco) {
                args += L" --preapplied-ico " + QuoteArg(cleanIco);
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
    bool m_glass;
    int m_frost;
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

        // v2.1.0 Hover Pre-Warm (non-blocking <0.5ms):
        // Silently warms FluentColorFlyout.exe off-screen while the user reads the submenu.
        // Uses unpackaged breakaway when Store runtime is already staged; preserves package
        // identity on first-ever Store right-click so WindowsApps\ staging has read access.
        std::wstring flyoutExe, flyoutWorkDir;
        bool unpackagedFlyout = false;
        ResolveFlyoutLaunchTarget(flyoutExe, flyoutWorkDir, unpackagedFlyout);
        folder_color::shell_hook::PrewarmFlyoutOnMenuHover(
            flyoutExe,
            flyoutWorkDir,
            unpackagedFlyout ? LaunchUnpackagedSilentProcess : LaunchSilentProcess);

        std::wstring iconsDir = GetRootDir() + L"\\icons\\";
        std::vector<IExplorerCommand*> items;

        auto addItem = [&](FluentSubCommand* cmd) {
            if (cmd) items.push_back(cmd);
        };
        for (const auto& c : folder_color::palette::kColors) {
            addItem(new (std::nothrow) FluentSubCommand(
                SubAction::ApplyColor, c.title, iconsDir + c.icoFile + L",0", c.slug, m_site));
        }

        addItem(new (std::nothrow) FluentSubCommand(
            SubAction::Separator, L"", L"", L"", m_site));

        folder_color::last_custom::LastCustomStyle lastStyle;
        if (folder_color::last_custom::TryReadLastCustomStyle(GetDataDir(GetRootDir()), lastStyle)) {
            std::wstring label = L"Last Custom (" + lastStyle.hexUpper + (lastStyle.glass ? L" Glass)" : L")");
            std::wstring iconSpec = !lastStyle.cachedIcoPath.empty()
                ? (lastStyle.cachedIcoPath + L",0")
                : (iconsDir + L"Purple.ico,0");
            addItem(new (std::nothrow) FluentSubCommand(
                SubAction::ApplyLastCustom, label, iconSpec, lastStyle.hexUpper, m_site, lastStyle.glass, lastStyle.frost));
        }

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
