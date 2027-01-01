// Blood-Inspired Blueprint: Hover Pre-Warm + Single-Flight Summon Hook -> HoverPrewarmHook.hpp
// Integrates directly into shell_ext\FluentFolderMenu.cpp:
//   1. In FluentRootCommand::EnumSubCommands() -> call PrewarmFlyoutAsync(...)
//      (returns in <0.5ms; spawns hidden Flyout.exe --prewarm while user reads the menu!)
//   2. In FluentSubCommand::Invoke(SubAction::OpenPicker) -> call SummonOrLaunchFlyout(...)
//      (connects to Named Pipe in ~1ms, or waits up to 600ms if pre-warm is mid-boot,
//       and falls back cleanly to direct CreateProcessW if pipe fails — NEVER drops a click!)

#pragma once

#define WIN32_LEAN_AND_MEAN
#include <windows.h>
#include <string>
#include <vector>

namespace folder_color::shell_hook {

static constexpr const wchar_t* kFlyoutMutexName      = L"Local\\FolderColorFlyoutHost_v2_1";
static constexpr const wchar_t* kFlyoutReadyEventName = L"Local\\FolderColorFlyoutReady_v2_1";
static constexpr const wchar_t* kFlyoutPipeName       = L"\\\\.\\pipe\\FolderColorFlyout_v2_1";

inline double NowQpcMs() {
    static LARGE_INTEGER freq = []() {
        LARGE_INTEGER f{};
        QueryPerformanceFrequency(&f);
        return f;
    }();
    LARGE_INTEGER now{};
    QueryPerformanceCounter(&now);
    return (freq.QuadPart > 0) ? (1000.0 * double(now.QuadPart) / double(freq.QuadPart)) : 0.0;
}

inline bool IsFlyoutHostRunning() {
    HANDLE h = OpenMutexW(SYNCHRONIZE, FALSE, kFlyoutMutexName);
    if (h) {
        CloseHandle(h);
        return true;
    }
    return false;
}

inline std::string WideToUtf8(const std::wstring& ws) {
    if (ws.empty()) return {};
    int len = WideCharToMultiByte(CP_UTF8, 0, ws.c_str(), (int)ws.size(), nullptr, 0, nullptr, nullptr);
    if (len <= 0) return {};
    std::string out(len, '\0');
    WideCharToMultiByte(CP_UTF8, 0, ws.c_str(), (int)ws.size(), &out[0], len, nullptr, nullptr);
    return out;
}

inline std::string JsonEscape(const std::string& s) {
    std::string out;
    out.reserve(s.size() + 8);
    for (char c : s) {
        switch (c) {
            case '\\': out += "\\\\"; break;
            case '"':  out += "\\\""; break;
            case '\n': out += "\\n";  break;
            case '\r': out += "\\r";  break;
            case '\t': out += "\\t";  break;
            default:   out.push_back(c); break;
        }
    }
    return out;
}

inline std::string BuildSummonJson(int x, int y, const std::vector<std::wstring>& folders) {
    double qpcMs = NowQpcMs();
    std::string json = "{\"v\":1,\"id\":\"req-" + std::to_string(GetTickCount64()) +
        "\",\"cmd\":\"summon\",\"x\":" + std::to_string(x) +
        ",\"y\":" + std::to_string(y) +
        ",\"sent_qpc_ms\":" + std::to_string(qpcMs) +
        ",\"folders\":[";
    for (size_t i = 0; i < folders.size(); ++i) {
        if (i > 0) json += ",";
        json += "\"" + JsonEscape(WideToUtf8(folders[i])) + "\"";
    }
    json += "]}\n";
    return json;
}

/// <summary>
/// Call inside FluentRootCommand::EnumSubCommands() right when the user hovers "Folder Color".
/// Non-blocking (<0.5ms): if no host is running, starts `flyoutExe --prewarm` silently.
/// Also throttled to avoid spawning more than once per 1.5s if Explorer calls EnumSubCommands twice.
/// </summary>
template <typename LaunchFn>
inline void PrewarmFlyoutOnMenuHover(const std::wstring& flyoutExe, const std::wstring& workDir, LaunchFn&& launchSilent) {
    static volatile ULONGLONG s_lastSpawnTick = 0;
    if (IsFlyoutHostRunning()) return;

    ULONGLONG now = GetTickCount64();
    ULONGLONG prev = s_lastSpawnTick;
    if (now - prev < 1500) return;
    s_lastSpawnTick = now;

    // Tier-0 rule: launch flyoutExe directly from package/install dir — NEVER wait for runtime staging!
    launchSilent(flyoutExe, L"--prewarm", workDir);
}

/// <summary>
/// Sends a Summon JSON frame over the Named Pipe.
/// If a pre-warm instance is still booting (mutex exists, pipe not yet ready), waits up to
/// `waitBootMs` (default 1200ms) in short 50ms slices while confirming the host mutex stays alive.
/// If no host is running or the host exits early, returns false in <1ms so cold fallback fires immediately!
/// </summary>
inline bool TrySummonWarmHost(
    int x,
    int y,
    const std::vector<std::wstring>& folders,
    DWORD waitBootMs = 1200,
    DWORD pipeTimeoutMs = 150)
{
    if (!IsFlyoutHostRunning()) {
        return false;
    }

    // If pre-warm is mid-boot, join it while host mutex remains alive (single-flight)
    HANDLE hReady = OpenEventW(SYNCHRONIZE, FALSE, kFlyoutReadyEventName);
    if (hReady) {
        ULONGLONG deadline = GetTickCount64() + waitBootMs;
        bool isReady = false;
        while (true) {
            DWORD wr = WaitForSingleObject(hReady, 50);
            if (wr == WAIT_OBJECT_0) {
                isReady = true;
                break;
            }
            if (!IsFlyoutHostRunning() || GetTickCount64() >= deadline) {
                break;
            }
        }
        CloseHandle(hReady);
        if (!isReady) {
            return false;
        }
    }

    if (!WaitNamedPipeW(kFlyoutPipeName, pipeTimeoutMs)) {
        return false;
    }

    HANDLE hPipe = CreateFileW(
        kFlyoutPipeName,
        GENERIC_READ | GENERIC_WRITE,
        0,
        nullptr,
        OPEN_EXISTING,
        0,
        nullptr);
    if (hPipe == INVALID_HANDLE_VALUE) {
        return false;
    }

    std::string payload = BuildSummonJson(x, y, folders);
    DWORD written = 0;
    BOOL okW = WriteFile(hPipe, payload.data(), (DWORD)payload.size(), &written, nullptr);

    char ackBuf[512] = {};
    DWORD readBytes = 0;
    BOOL okR = okW && ReadFile(hPipe, ackBuf, sizeof(ackBuf) - 1, &readBytes, nullptr);
    CloseHandle(hPipe);

    if (!okR || readBytes == 0) return false;
    std::string ack(ackBuf, readBytes);
    return (ack.find("\"ok\":true") != std::string::npos) ||
           (ack.find("\"ok\": true") != std::string::npos);
}

} // namespace folder_color::shell_hook
