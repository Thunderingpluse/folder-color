// Ultra-fast Native C++ Instant Folder Icon Applier (for Classic Right-Click Menu).
// Applies preset .ico or safe Reset via Win32 Shell API in ~5 milliseconds (zero Python wait),
// then hands off config/dynamic-thumbnail sync asynchronously to cli.py.
//
// Usage:
//   FluentQuickApply.exe apply "<folder>" "<ico_path>" <color_slug>
//   FluentQuickApply.exe reset "<folder>"

#define WIN32_LEAN_AND_MEAN
#include <windows.h>
#include <objbase.h>
#include <shellapi.h>
#include <shlobj.h>
#include <shlwapi.h>
#include <string>
#include <vector>

#pragma comment(lib, "shell32.lib")
#pragma comment(lib, "shlwapi.lib")
#pragma comment(lib, "ole32.lib")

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

static std::wstring GetExeDir() {
    wchar_t buf[MAX_PATH * 2] = {};
    DWORD len = GetModuleFileNameW(nullptr, buf, _countof(buf));
    std::wstring path(buf, len);
    size_t pos = path.find_last_of(L"\\/");
    return (pos == std::wstring::npos) ? L"" : path.substr(0, pos);
}

static std::wstring GetRootDir(const std::wstring& exeDir) {
    size_t pos = exeDir.find_last_of(L"\\/");
    return (pos == std::wstring::npos) ? exeDir : exeDir.substr(0, pos);
}

static std::wstring ReadPythonwPath(const std::wstring& exeDir) {
    std::wstring bundled = GetRootDir(exeDir) + L"\\runtime\\pythonw.exe";
    if (GetFileAttributesW(bundled.c_str()) != INVALID_FILE_ATTRIBUTES) {
        return bundled;
    }
    std::wstring cfgPath = exeDir + L"\\pythonw_path.txt";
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
            int wlen = MultiByteToWideChar(CP_UTF8, 0, utf8.c_str(), (int)utf8.size(), nullptr, 0);
            if (wlen > 0) {
                std::wstring wpath(wlen, L'\0');
                MultiByteToWideChar(CP_UTF8, 0, utf8.c_str(), (int)utf8.size(), &wpath[0], wlen);
                if (GetFileAttributesW(wpath.c_str()) != INVALID_FILE_ATTRIBUTES)
                    return wpath;
            }
        } else {
            CloseHandle(hFile);
        }
    }
    return L"pythonw.exe";
}

static void LaunchDetached(const std::wstring& exe, const std::wstring& args, const std::wstring& workDir) {
    std::wstring cmdLine = QuoteArg(exe) + L" " + args;
    std::vector<wchar_t> cmdBuf(cmdLine.begin(), cmdLine.end());
    cmdBuf.push_back(L'\0');

    STARTUPINFOW si = {};
    si.cb = sizeof(si);
    si.dwFlags = STARTF_USESHOWWINDOW;
    si.wShowWindow = SW_HIDE;

    PROCESS_INFORMATION pi = {};
    if (CreateProcessW(nullptr, cmdBuf.data(), nullptr, nullptr, FALSE, CREATE_NO_WINDOW | DETACHED_PROCESS, nullptr, workDir.c_str(), &si, &pi)) {
        CloseHandle(pi.hThread);
        CloseHandle(pi.hProcess);
    }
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
    SetFileAttributesW(iniPath.c_str(), FILE_ATTRIBUTE_NORMAL);
    WritePrivateProfileStringW(L".ShellClassInfo", L"ConfirmFileOp", L"0", iniPath.c_str());
    WritePrivateProfileStringW(nullptr, nullptr, nullptr, iniPath.c_str());
    SetFileAttributesW(iniPath.c_str(), FILE_ATTRIBUTE_HIDDEN);
}

static void ResetFolderIconSafe(const std::wstring& folderPath) {
    std::wstring iniPath = folderPath;
    if (!iniPath.empty() && iniPath.back() != L'\\' && iniPath.back() != L'/') {
        iniPath += L"\\";
    }
    iniPath += L"desktop.ini";

    if (GetFileAttributesW(iniPath.c_str()) != INVALID_FILE_ATTRIBUTES) {
        SetFileAttributesW(iniPath.c_str(), FILE_ATTRIBUTE_NORMAL);
        // Strip ONLY icon keys so special-folder metadata (Desktop, Documents, etc.) stays intact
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

int WINAPI wWinMain(HINSTANCE, HINSTANCE, PWSTR, int) {
    HRESULT hrCom = CoInitializeEx(nullptr, COINIT_APARTMENTTHREADED);
    bool shouldUninit = SUCCEEDED(hrCom);

    int argc = 0;
    LPWSTR* argv = CommandLineToArgvW(GetCommandLineW(), &argc);
    if (!argv || argc < 3) {
        if (argv) LocalFree(argv);
        if (shouldUninit) CoUninitialize();
        return 1;
    }

    std::wstring verb = argv[1];
    std::wstring folder = argv[2];
    std::wstring exeDir = GetExeDir();
    std::wstring rootDir = GetRootDir(exeDir);
    std::wstring pythonw = ReadPythonwPath(exeDir);
    std::wstring cliPy = rootDir + L"\\engine\\cli.py";

    if (verb == L"apply" && argc >= 5) {
        std::wstring icoPath = argv[3];
        std::wstring slug = argv[4];

        if (GetFileAttributesW(icoPath.c_str()) != INVALID_FILE_ATTRIBUTES) {
            std::wstring iniPath = folder;
            if (!iniPath.empty() && iniPath.back() != L'\\' && iniPath.back() != L'/') {
                iniPath += L"\\";
            }
            iniPath += L"desktop.ini";
            bool isSpecialFolder = HasNonIconIniKeys(iniPath);

            SHFOLDERCUSTOMSETTINGS fcs = {};
            fcs.dwSize = sizeof(fcs);
            fcs.dwMask = FCSM_ICONFILE;
            fcs.pszIconFile = const_cast<LPWSTR>(icoPath.c_str());
            fcs.iIconIndex = 0;
            SHGetSetFolderCustomSettings(&fcs, folder.c_str(), FCS_FORCEWRITE);
            FinalizeDesktopIni(iniPath, isSpecialFolder);
            SHChangeNotify(SHCNE_ATTRIBUTES, SHCNF_PATHW | SHCNF_FLUSHNOWAIT, folder.c_str(), nullptr);
            SHChangeNotify(SHCNE_UPDATEITEM, SHCNF_PATHW | SHCNF_FLUSH, folder.c_str(), nullptr);
        }

        std::wstring args = QuoteArg(cliPy) + L" apply " + QuoteArg(folder) + L" " + QuoteArg(slug) + L" --preapplied-ico " + QuoteArg(icoPath);
        LaunchDetached(pythonw, args, rootDir);
    } else if (verb == L"reset") {
        ResetFolderIconSafe(folder);
        std::wstring args = QuoteArg(cliPy) + L" reset " + QuoteArg(folder) + L" --already-reset";
        LaunchDetached(pythonw, args, rootDir);
    }

    LocalFree(argv);
    if (shouldUninit) CoUninitialize();
    return 0;
}
