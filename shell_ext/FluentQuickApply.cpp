// Folder Color v2.4.0.0 — Ultra-Fast Native C++ Classic Menu Action Runner.
// Uses shared DesktopIniHelper.hpp (single canonical owner) + HoverPrewarmHook.hpp
// for instant <10ms Custom Color Named Pipe summon on Classic Right-Click Menu.
//
// Usage:
//   FluentQuickApply.exe apply "<folder>" "<ico_path>" <color_slug>
//   FluentQuickApply.exe reset "<folder>"
//   FluentQuickApply.exe open-picker "<folder>" ["<folder2>" ...]

#define WIN32_LEAN_AND_MEAN
#include <windows.h>
#include <objbase.h>
#include <shellapi.h>
#include <shlobj.h>
#include <shlwapi.h>
#include <string>
#include <vector>

#include "DesktopIniHelper.hpp"
#include "HoverPrewarmHook.hpp"

#pragma comment(lib, "shell32.lib")
#pragma comment(lib, "shlwapi.lib")
#pragma comment(lib, "ole32.lib")

using folder_color::shell_common::QuoteArg;
using folder_color::shell_common::ReadPythonwPath;
using folder_color::shell_common::LaunchSilentProcess;
using folder_color::shell_common::ApplyIconToFolderNative;
using folder_color::shell_common::ResetFolderIconSafe;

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

    if (verb == L"open-picker") {
        POINT pt = {};
        GetCursorPos(&pt);
        std::vector<std::wstring> folders;
        for (int i = 2; i < argc; ++i) {
            if (argv[i] && argv[i][0] != L'\0') {
                folders.emplace_back(argv[i]);
            }
        }
        if (!folders.empty()) {
            // Instant <10ms warm Named Pipe summon when host is already alive
            if (!folder_color::shell_hook::TrySummonWarmHost(pt.x, pt.y, folders, 1200, 150)) {
                // Tier-0 cold fallback: launch Flyout directly (never drops a click)
                std::wstring flyoutExe = exeDir + L"\\FluentColorFlyout.exe";
                std::wstring args = L"--pos " + std::to_wstring(pt.x) + L" " + std::to_wstring(pt.y);
                for (const auto& f : folders) {
                    args += L" " + QuoteArg(f);
                }
                LaunchSilentProcess(flyoutExe, args, rootDir);
            }
        }
    } else if (verb == L"apply" && argc >= 5) {
        std::wstring icoPath = argv[3];
        std::wstring slug = argv[4];
        std::wstring pythonw = ReadPythonwPath(rootDir, exeDir);
        std::wstring cliPy = rootDir + L"\\engine\\cli.py";

        ApplyIconToFolderNative(folder, icoPath);

        std::wstring args = QuoteArg(cliPy) + L" apply " + QuoteArg(folder) + L" " + QuoteArg(slug) + L" --preapplied-ico " + QuoteArg(icoPath);
        LaunchSilentProcess(pythonw, args, rootDir);
    } else if (verb == L"reset") {
        std::wstring pythonw = ReadPythonwPath(rootDir, exeDir);
        std::wstring cliPy = rootDir + L"\\engine\\cli.py";

        ResetFolderIconSafe(folder);

        std::wstring args = QuoteArg(cliPy) + L" reset " + QuoteArg(folder) + L" --already-reset";
        LaunchSilentProcess(pythonw, args, rootDir);
    }

    LocalFree(argv);
    if (shouldUninit) CoUninitialize();
    return 0;
}
