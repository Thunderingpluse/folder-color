// Native Lightweight Startup Launcher for Folder Color Dynamic Thumbnail Watcher
// Registered in HKCU\...\Run when the user enables login startup so Task Manager
// displays "Folder Color" with the crisp Fluent Purple Folder icon instead of pythonw.exe.

#define WIN32_LEAN_AND_MEAN
#include <windows.h>
#include <shellapi.h>
#include <string>
#include <vector>

#pragma comment(lib, "shell32.lib")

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

static std::wstring ResolvePythonwPath(const std::wstring& exeDir, const std::wstring& rootDir) {
    // 1. Prefer bundled portable runtime\pythonw.exe
    std::wstring bundled = rootDir + L"\\runtime\\pythonw.exe";
    if (GetFileAttributesW(bundled.c_str()) != INVALID_FILE_ATTRIBUTES) {
        return bundled;
    }
    // 2. Fallback to shell_ext\pythonw_path.txt (UTF-8 BOM-safe)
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

int WINAPI wWinMain(HINSTANCE, HINSTANCE, PWSTR, int) {
    std::wstring exeDir = GetExeDir();
    std::wstring rootDir = GetRootDir(exeDir);
    std::wstring pythonw = ResolvePythonwPath(exeDir, rootDir);
    std::wstring watcherPy = rootDir + L"\\engine\\watcher.py";

    std::wstring cmdLine = QuoteArg(pythonw) + L" " + QuoteArg(watcherPy);

    int argc = 0;
    LPWSTR* argv = CommandLineToArgvW(GetCommandLineW(), &argc);
    if (argv) {
        for (int i = 1; i < argc; ++i) {
            cmdLine += L" " + QuoteArg(argv[i]);
        }
        LocalFree(argv);
    }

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
            rootDir.c_str(),
            &si,
            &pi)) {
        CloseHandle(pi.hThread);
        CloseHandle(pi.hProcess);
        return 0;
    }
    return 1;
}
