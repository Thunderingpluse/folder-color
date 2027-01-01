// Blood-Inspired Blueprint: Lock-Safe Atomic Store Staging -> AtomicStoreStager.hpp
// Modeled directly on Blood's tools/install/install.ps1:
//   - Tier 0 (0ms): FluentColorFlyout.exe runs directly from read-only package (never waits on copy!)
//   - Tier 1 (Background): Stages runtime/, engine/, assets/, icons/ into .stage-<pkg>-<pid>
//   - Lock-safe swap: If an existing file is locked (e.g., Explorer memory-mapping an .ico or DLL),
//     leaf-renames the locked file to .<name>.old-<tick> and puts the new file in place.
//   - Atomic commit: Writes .staged_pkg via temp file + MoveFileExW(REPLACE_EXISTING | WRITE_THROUGH).
//   - Reaping: Opportunistically cleans unlocked .*.old-* tombstones and stale .stage-* folders.

#pragma once

#define WIN32_LEAN_AND_MEAN
#include <windows.h>
#include <shlwapi.h>
#include <string>

namespace folder_color::atomic_stage {

inline bool CopyFileLockSafe(const std::wstring& src, const std::wstring& dst) {
    if (CopyFileW(src.c_str(), dst.c_str(), FALSE)) {
        return true;
    }
    // Blood install.ps1 tombstone trick: leaf-rename locked live file out of the way!
    DWORD err = GetLastError();
    if (err == ERROR_SHARING_VIOLATION || err == ERROR_ACCESS_DENIED || err == ERROR_LOCK_VIOLATION) {
        size_t slash = dst.find_last_of(L"\\/");
        std::wstring dir = (slash == std::wstring::npos) ? L"" : dst.substr(0, slash + 1);
        std::wstring leaf = (slash == std::wstring::npos) ? dst : dst.substr(slash + 1);
        std::wstring tombstone = dir + L"." + leaf + L".old-" + std::to_wstring(GetTickCount64());
        if (MoveFileExW(dst.c_str(), tombstone.c_str(), MOVEFILE_REPLACE_EXISTING)) {
            return CopyFileW(src.c_str(), dst.c_str(), FALSE) != FALSE;
        }
    }
    return false;
}

inline void ReapUnlockedTombstones(const std::wstring& dir) {
    WIN32_FIND_DATAW fd{};
    HANDLE h = FindFirstFileW((dir + L"\\.*.old-*").c_str(), &fd);
    if (h == INVALID_HANDLE_VALUE) return;
    do {
        if (!(fd.dwFileAttributes & FILE_ATTRIBUTE_DIRECTORY)) {
            DeleteFileW((dir + L"\\" + fd.cFileName).c_str());
        }
    } while (FindNextFileW(h, &fd));
    FindClose(h);
}

inline bool WriteMarkerAtomic(const std::wstring& markerPath, const std::string& utf8Content) {
    std::wstring tmpPath = markerPath + L".tmp-" + std::to_wstring(GetCurrentProcessId());
    HANDLE h = CreateFileW(
        tmpPath.c_str(),
        GENERIC_WRITE,
        0,
        nullptr,
        CREATE_ALWAYS,
        FILE_ATTRIBUTE_NORMAL,
        nullptr);
    if (h == INVALID_HANDLE_VALUE) return false;

    DWORD wb = 0;
    BOOL ok = WriteFile(h, utf8Content.data(), (DWORD)utf8Content.size(), &wb, nullptr);
    FlushFileBuffers(h);
    CloseHandle(h);
    if (!ok || wb != utf8Content.size()) {
        DeleteFileW(tmpPath.c_str());
        return false;
    }

    if (!MoveFileExW(tmpPath.c_str(), markerPath.c_str(),
                     MOVEFILE_REPLACE_EXISTING | MOVEFILE_WRITE_THROUGH)) {
        DeleteFileW(tmpPath.c_str());
        return false;
    }
    return true;
}

// High-level Tier-1 background staging contract:
//   1. Acquire Local\FolderColorStoreStageLock_v2_1 mutex.
//   2. Re-check .staged_pkg marker (single-flight: skip if another thread finished).
//   3. Copy runtime/, engine/, assets/, icons/ into dataDir\.stage-<pid>\.
//   4. Verify required files: runtime\pythonw.exe, engine\worker_stdio.py, engine\cli.py.
//   5. Promote staged trees into dataDir using CopyFileLockSafe / directory swap.
//   6. Commit dataDir\.staged_pkg via WriteMarkerAtomic().
//   7. Reap unlocked .*.old-* tombstones and remove .stage-<pid>\.
//   8. Release mutex and signal Flyout's StagingCompletedMsg.

} // namespace folder_color::atomic_stage
