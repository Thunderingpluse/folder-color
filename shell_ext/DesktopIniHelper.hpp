// Folder Color v2.4.0.0 — Single Canonical C++ Shell Helper (Blood docs/invariants.md)
// Shared by FluentFolderMenu.cpp (Modern Win11 Menu) and FluentQuickApply.cpp (Classic Menu).

#pragma once

#define WIN32_LEAN_AND_MEAN
#include <windows.h>
#include <shlobj.h>
#include <shlwapi.h>
#include <string>
#include <vector>

namespace folder_color::shell_common {

inline std::wstring QuoteArg(const std::wstring& arg) {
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

inline std::wstring BuildDesktopIniPath(const std::wstring& folderPath) {
    std::wstring iniPath = folderPath;
    if (!iniPath.empty() && iniPath.back() != L'\\' && iniPath.back() != L'/') {
        iniPath += L"\\";
    }
    iniPath += L"desktop.ini";
    return iniPath;
}

inline std::wstring ReadPythonwPath(const std::wstring& rootDir, const std::wstring& shellExtDir) {
    // 1. Prefer bundled portable runtime\pythonw.exe (Store MSIX & Standalone EXE)
    std::wstring bundled = rootDir + L"\\runtime\\pythonw.exe";
    if (GetFileAttributesW(bundled.c_str()) != INVALID_FILE_ATTRIBUTES) {
        return bundled;
    }
    // 2. Fallback to shell_ext\pythonw_path.txt (dev workspace)
    std::wstring cfgPath = shellExtDir + L"\\pythonw_path.txt";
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
                    if (GetFileAttributesW(wpath.c_str()) != INVALID_FILE_ATTRIBUTES)
                        return wpath;
                }
            }
        } else {
            CloseHandle(hFile);
        }
    }
    return L"pythonw.exe";
}

inline void LaunchSilentProcess(const std::wstring& exe, const std::wstring& args, const std::wstring& workDir) {
    std::wstring cmdLine = QuoteArg(exe) + (args.empty() ? L"" : (L" " + args));
    std::vector<wchar_t> cmdBuf(cmdLine.begin(), cmdLine.end());
    cmdBuf.push_back(L'\0');

    STARTUPINFOW si = {};
    si.cb = sizeof(si);
    si.dwFlags = STARTF_USESHOWWINDOW;
    si.wShowWindow = SW_HIDE;

    PROCESS_INFORMATION pi = {};
    if (CreateProcessW(
            nullptr, cmdBuf.data(), nullptr, nullptr, FALSE,
            CREATE_NO_WINDOW | DETACHED_PROCESS, nullptr,
            workDir.empty() ? nullptr : workDir.c_str(), &si, &pi)) {
        CloseHandle(pi.hThread);
        CloseHandle(pi.hProcess);
    }
}

/// <summary>
/// Launch a background process with explicit MSIX Desktop App Breakaway
/// (PROC_THREAD_ATTRIBUTE_DESKTOP_APP_POLICY = BREAKAWAY_ENABLE_PROCESS_TREE | BREAKAWAY_OVERRIDE)
/// so child Python / Flyout processes spawned from the MSIX COM surrogate never inherit
/// MSIX file-system or registry virtualization. Falls back cleanly to LaunchSilentProcess.
/// </summary>
inline void LaunchUnpackagedSilentProcess(const std::wstring& exe, const std::wstring& args, const std::wstring& workDir) {
    constexpr DWORD_PTR kAttrDesktopAppPolicy = 0x00020012; // PROC_THREAD_ATTRIBUTE_DESKTOP_APP_POLICY
    DWORD policy = 0x01 | 0x04; // PROCESS_CREATION_DESKTOP_APP_BREAKAWAY_ENABLE_PROCESS_TREE | OVERRIDE

    SIZE_T attrSize = 0;
    InitializeProcThreadAttributeList(nullptr, 1, 0, &attrSize);
    if (attrSize == 0) {
        LaunchSilentProcess(exe, args, workDir);
        return;
    }

    std::vector<BYTE> attrBuf(attrSize, 0);
    auto attrList = reinterpret_cast<LPPROC_THREAD_ATTRIBUTE_LIST>(attrBuf.data());
    if (!InitializeProcThreadAttributeList(attrList, 1, 0, &attrSize)) {
        LaunchSilentProcess(exe, args, workDir);
        return;
    }

    bool launched = false;
    if (UpdateProcThreadAttribute(attrList, 0, kAttrDesktopAppPolicy, &policy, sizeof(policy), nullptr, nullptr)) {
        std::wstring cmdLine = QuoteArg(exe) + (args.empty() ? L"" : (L" " + args));
        std::vector<wchar_t> cmdBuf(cmdLine.begin(), cmdLine.end());
        cmdBuf.push_back(L'\0');

        STARTUPINFOEXW si = {};
        si.StartupInfo.cb = sizeof(STARTUPINFOEXW);
        si.StartupInfo.dwFlags = STARTF_USESHOWWINDOW;
        si.StartupInfo.wShowWindow = SW_HIDE;
        si.lpAttributeList = attrList;

        PROCESS_INFORMATION pi = {};
        if (CreateProcessW(
                nullptr, cmdBuf.data(), nullptr, nullptr, FALSE,
                EXTENDED_STARTUPINFO_PRESENT | CREATE_NO_WINDOW | DETACHED_PROCESS, nullptr,
                workDir.empty() ? nullptr : workDir.c_str(), &si.StartupInfo, &pi)) {
            CloseHandle(pi.hThread);
            CloseHandle(pi.hProcess);
            launched = true;
        }
    }

    DeleteProcThreadAttributeList(attrList);
    if (!launched) {
        LaunchSilentProcess(exe, args, workDir);
    }
}

/// <summary>
/// Single canonical check for Windows special-folder desktop.ini metadata
/// (LocalizedResourceName, FolderType, ViewState, etc.).
/// </summary>
inline bool HasNonIconIniKeys(const std::wstring& iniPath) {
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

/// <summary>
/// Normal user folders: ConfirmFileOp=0 + HIDDEN only (zero delete confirmation popups).
/// Windows special folders (Desktop/Documents/Pictures): preserve +H +S and shell metadata.
/// </summary>
inline void FinalizeDesktopIni(const std::wstring& iniPath, bool isSpecialFolder) {
    if (GetFileAttributesW(iniPath.c_str()) == INVALID_FILE_ATTRIBUTES) {
        return;
    }
    if (isSpecialFolder) {
        SetFileAttributesW(iniPath.c_str(), FILE_ATTRIBUTE_HIDDEN | FILE_ATTRIBUTE_SYSTEM);
        return;
    }
    SetFileAttributesW(iniPath.c_str(), FILE_ATTRIBUTE_NORMAL);
    WritePrivateProfileStringW(L".ShellClassInfo", L"ConfirmFileOp", L"0", iniPath.c_str());
    WritePrivateProfileStringW(nullptr, nullptr, nullptr, iniPath.c_str());
    SetFileAttributesW(iniPath.c_str(), FILE_ATTRIBUTE_HIDDEN);
}

inline bool ApplyIconToFolderNative(const std::wstring& folderPath, const std::wstring& cleanIcoPath) {
    if (cleanIcoPath.empty() || GetFileAttributesW(cleanIcoPath.c_str()) == INVALID_FILE_ATTRIBUTES) {
        return false;
    }
    std::wstring iniPath = BuildDesktopIniPath(folderPath);
    bool isSpecialFolder = HasNonIconIniKeys(iniPath);

    SHFOLDERCUSTOMSETTINGS fcs = {};
    fcs.dwSize = sizeof(fcs);
    fcs.dwMask = FCSM_ICONFILE;
    fcs.pszIconFile = const_cast<LPWSTR>(cleanIcoPath.c_str());
    fcs.cchIconFile = 0;
    fcs.iIconIndex = 0;

    SHGetSetFolderCustomSettings(&fcs, folderPath.c_str(), FCS_FORCEWRITE);
    FinalizeDesktopIni(iniPath, isSpecialFolder);
    SHChangeNotify(SHCNE_ATTRIBUTES, SHCNF_PATHW | SHCNF_FLUSHNOWAIT, folderPath.c_str(), nullptr);
    SHChangeNotify(SHCNE_UPDATEITEM, SHCNF_PATHW | SHCNF_FLUSH, folderPath.c_str(), nullptr);
    return true;
}

inline void ResetFolderIconSafe(const std::wstring& folderPath) {
    std::wstring iniPath = BuildDesktopIniPath(folderPath);
    if (GetFileAttributesW(iniPath.c_str()) != INVALID_FILE_ATTRIBUTES) {
        SetFileAttributesW(iniPath.c_str(), FILE_ATTRIBUTE_NORMAL);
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

} // namespace folder_color::shell_common
