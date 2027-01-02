// Folder Color v2.4.0.0 — Production Store Runtime Atomic Stager, Unpackaged Breakaway Launcher (with Stdio Pipes),
// WinRT StartupTask & FolderPicker.
// WinRT (Windows.winmd) and WinForms (FolderBrowserDialog) are strictly isolated inside NoInlining methods
// so the Flyout --prewarm and Custom Color hot path NEVER loads WinRT or WinForms metadata!

using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;
using Microsoft.Win32;
using Microsoft.Win32.SafeHandles;

namespace FolderColor.Flyout.V1
{
    internal interface IStdioWorkerProcess : IDisposable
    {
        StreamWriter StandardInput { get; }
        StreamReader StandardOutput { get; }
        bool HasExited { get; }
        int ExitCode { get; }
        bool WaitForExit(int timeoutMs);
        void Kill();
    }

    internal sealed class ManagedStdioProcess : IStdioWorkerProcess
    {
        private readonly Process _proc;

        public ManagedStdioProcess(Process proc)
        {
            _proc = proc;
        }

        public StreamWriter StandardInput { get { return _proc.StandardInput; } }
        public StreamReader StandardOutput { get { return _proc.StandardOutput; } }
        public bool HasExited
        {
            get
            {
                try { return _proc.HasExited; }
                catch { return true; }
            }
        }

        public int ExitCode
        {
            get
            {
                try { return _proc.HasExited ? _proc.ExitCode : -1; }
                catch { return -1; }
            }
        }

        public bool WaitForExit(int timeoutMs)
        {
            try { return _proc.WaitForExit(timeoutMs); }
            catch { return true; }
        }

        public void Kill()
        {
            try { if (!_proc.HasExited) _proc.Kill(); } catch { }
        }

        public void Dispose()
        {
            try { _proc.Dispose(); } catch { }
        }
    }

    internal sealed class UnpackagedStdioProcess : IStdioWorkerProcess
    {
        private IntPtr _hProcess;
        private readonly StreamWriter _stdin;
        private readonly StreamReader _stdout;
        private bool _disposed;

        internal UnpackagedStdioProcess(IntPtr hProcess, StreamWriter stdin, StreamReader stdout)
        {
            _hProcess = hProcess;
            _stdin = stdin;
            _stdout = stdout;
        }

        public StreamWriter StandardInput { get { return _stdin; } }
        public StreamReader StandardOutput { get { return _stdout; } }

        public bool HasExited
        {
            get
            {
                if (_disposed || _hProcess == IntPtr.Zero) return true;
                return UnpackagedLauncher.WaitHandleSignaled(_hProcess, 0);
            }
        }

        public int ExitCode
        {
            get
            {
                if (_disposed || _hProcess == IntPtr.Zero) return -1;
                return UnpackagedLauncher.GetHandleExitCode(_hProcess);
            }
        }

        public bool WaitForExit(int timeoutMs)
        {
            if (_disposed || _hProcess == IntPtr.Zero) return true;
            return UnpackagedLauncher.WaitHandleSignaled(_hProcess, timeoutMs < 0 ? 0 : timeoutMs);
        }

        public void Kill()
        {
            if (_disposed || _hProcess == IntPtr.Zero) return;
            UnpackagedLauncher.TerminateHandle(_hProcess);
        }

        public void Dispose()
        {
            if (_disposed) return;
            _disposed = true;
            try { _stdin.Dispose(); } catch { }
            try { _stdout.Dispose(); } catch { }
            if (_hProcess != IntPtr.Zero)
            {
                UnpackagedLauncher.CloseNativeHandle(_hProcess);
                _hProcess = IntPtr.Zero;
            }
        }
    }

    internal static class StoreRuntimeStager
    {
        public static string FindPackageRoot()
        {
            string exeDir = AppDomain.CurrentDomain.BaseDirectory.TrimEnd('\\', '/');
            if (Directory.Exists(Path.Combine(exeDir, "engine"))) return exeDir;
            string parent = Path.GetDirectoryName(exeDir);
            if (!string.IsNullOrEmpty(parent) && Directory.Exists(Path.Combine(parent, "engine"))) return parent;
            return exeDir;
        }

        public static bool IsWindowsAppsPath(string path)
        {
            return !string.IsNullOrEmpty(path) && path.IndexOf("WindowsApps", StringComparison.OrdinalIgnoreCase) >= 0;
        }

        public static string GetDataDir(string pkgRoot)
        {
            if (IsWindowsAppsPath(pkgRoot))
            {
                return Path.Combine(
                    Environment.GetFolderPath(Environment.SpecialFolder.UserProfile),
                    ".FolderColorData");
            }
            return pkgRoot;
        }

        private static void MarkDirectoryHidden(string dir)
        {
            try
            {
                var attrs = File.GetAttributes(dir);
                if ((attrs & FileAttributes.Hidden) == 0)
                    File.SetAttributes(dir, attrs | FileAttributes.Hidden);
            }
            catch { }
        }

        private static void CopyDirNoOverwrite(string srcDir, string dstDir)
        {
            if (!Directory.Exists(srcDir)) return;
            try
            {
                Directory.CreateDirectory(dstDir);
                foreach (string f in Directory.GetFiles(srcDir))
                {
                    string dst = Path.Combine(dstDir, Path.GetFileName(f));
                    if (!File.Exists(dst))
                    {
                        try { File.Copy(f, dst, false); } catch { }
                    }
                }
                foreach (string sub in Directory.GetDirectories(srcDir))
                    CopyDirNoOverwrite(sub, Path.Combine(dstDir, Path.GetFileName(sub)));
            }
            catch { }
        }

        /// <summary>
        /// 1-time seamless upgrade migration for existing Store v2.1 users:
        /// copies legacy %LOCALAPPDATA%\FolderColorData (which MSIX transparently merges with
        /// LocalCache\Local\FolderColorData inside a packaged process) into %USERPROFILE%\.FolderColorData
        /// without ever overwriting newer files.
        /// </summary>
        private static void MigrateLegacyLocalAppDataIfNeeded(string dataDir)
        {
            try
            {
                string targetCfg = Path.Combine(dataDir, "config.json");
                if (File.Exists(targetCfg)) return;

                string legacyDir = Path.Combine(
                    Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                    "FolderColorData");
                if (string.Equals(legacyDir, dataDir, StringComparison.OrdinalIgnoreCase)) return;

                string legacyCfg = Path.Combine(legacyDir, "config.json");
                if (!File.Exists(legacyCfg)) return;

                try { File.Copy(legacyCfg, targetCfg, false); } catch { }
                string legacyBak = Path.Combine(legacyDir, "config.json.bak");
                string targetBak = Path.Combine(dataDir, "config.json.bak");
                if (File.Exists(legacyBak) && !File.Exists(targetBak))
                {
                    try { File.Copy(legacyBak, targetBak, false); } catch { }
                }

                CopyDirNoOverwrite(Path.Combine(legacyDir, "icons", "custom"), Path.Combine(dataDir, "icons", "custom"));
                CopyDirNoOverwrite(Path.Combine(legacyDir, "icons", "glass"), Path.Combine(dataDir, "icons", "glass"));
                CopyDirNoOverwrite(Path.Combine(legacyDir, "cache"), Path.Combine(dataDir, "cache"));
            }
            catch { }
        }

        public static string GetPkgMarkerName(string pkgRoot)
        {
            return Path.GetFileName(pkgRoot.TrimEnd('\\', '/'));
        }

        private static bool FileExistsNonEmpty(string path)
        {
            try
            {
                var fi = new FileInfo(path);
                return fi.Exists && fi.Length > 0;
            }
            catch { return false; }
        }

        public static bool VerifyCriticalFiles(string dataDir)
        {
            return FileExistsNonEmpty(Path.Combine(dataDir, "runtime", "python.exe"))
                && FileExistsNonEmpty(Path.Combine(dataDir, "runtime", "pythonw.exe"))
                && FileExistsNonEmpty(Path.Combine(dataDir, "engine", "worker_stdio.py"))
                && FileExistsNonEmpty(Path.Combine(dataDir, "engine", "cli.py"))
                && FileExistsNonEmpty(Path.Combine(dataDir, "engine", "cache_store.py"))
                && FileExistsNonEmpty(Path.Combine(dataDir, "engine", "watcher_reducer.py"))
                && FileExistsNonEmpty(Path.Combine(dataDir, "engine", "diag_log.py"));
        }

        public static bool IsAlreadyStaged(string pkgRoot, string dataDir)
        {
            if (!IsWindowsAppsPath(pkgRoot) || string.Equals(pkgRoot, dataDir, StringComparison.OrdinalIgnoreCase))
                return true;
            if (!VerifyCriticalFiles(dataDir))
                return false;

            string markerPath = Path.Combine(dataDir, ".staged_pkg");
            if (!File.Exists(markerPath)) return false;
            try
            {
                string recorded = File.ReadAllText(markerPath, Encoding.UTF8).Trim();
                return string.Equals(recorded, GetPkgMarkerName(pkgRoot), StringComparison.OrdinalIgnoreCase);
            }
            catch { return false; }
        }

        /// <summary>
        /// Blood-inspired crash-safe, lock-safe atomic Tier-1 Store staging:
        ///   - Serialized by Local\FolderColorStoreStageLock_v2_1 mutex (single-flight)
        ///   - Stages engine\ into dataDir\.stage-engine-<pid>\ and verifies before promoting
        ///   - Leaf-renames locked files to .<name>.old-<tick> (tombstone swap)
        ///   - Verifies critical runtime & engine files are non-empty before committing .staged_pkg
        ///   - Commits .staged_pkg atomically via temp file + MoveFileExW(REPLACE_EXISTING | WRITE_THROUGH)
        ///   - Reaps unlocked .*.old-* tombstones, .staged_pkg.tmp-*, and orphaned .stage-engine-* dirs
        /// </summary>
        public static bool EnsureStaged(string pkgRoot, string dataDir, Action<int, string> onProgress)
        {
            if (IsAlreadyStaged(pkgRoot, dataDir))
            {
                if (onProgress != null) onProgress(100, "Portable runtime ready.");
                return true;
            }

            bool createdNew;
            using (var mtx = new Mutex(false, @"Local\FolderColorStoreStageLock_v2_1", out createdNew))
            {
                bool locked = false;
                try
                {
                    try { locked = mtx.WaitOne(30000); }
                    catch (AbandonedMutexException) { locked = true; }

                    if (IsAlreadyStaged(pkgRoot, dataDir))
                    {
                        if (onProgress != null) onProgress(100, "Portable runtime ready.");
                        return true;
                    }

                    Directory.CreateDirectory(dataDir);
                    MarkDirectoryHidden(dataDir);
                    MigrateLegacyLocalAppDataIfNeeded(dataDir);
                    int pid = Process.GetCurrentProcess().Id;
                    string stageEngineDir = Path.Combine(dataDir, ".stage-engine-" + pid);

                    var copyJobs = new List<Tuple<string, string>>();
                    Action<string, string, bool> collect = null;
                    collect = (srcDir, dstDir, recurse) =>
                    {
                        if (!Directory.Exists(srcDir)) return;
                        foreach (string f in Directory.GetFiles(srcDir))
                            copyJobs.Add(Tuple.Create(f, Path.Combine(dstDir, Path.GetFileName(f))));
                        if (recurse)
                        {
                            foreach (string sub in Directory.GetDirectories(srcDir))
                                collect(sub, Path.Combine(dstDir, Path.GetFileName(sub)), true);
                        }
                    };

                    // Stage engine into isolated temp dir first so partial failures never mix old/new .py files
                    if (Directory.Exists(stageEngineDir))
                        try { Directory.Delete(stageEngineDir, true); } catch { }
                    collect(Path.Combine(pkgRoot, "engine"), stageEngineDir, true);
                    collect(Path.Combine(pkgRoot, "runtime"), Path.Combine(dataDir, "runtime"), true);
                    collect(Path.Combine(pkgRoot, "assets"), Path.Combine(dataDir, "assets"), true);
                    collect(Path.Combine(pkgRoot, "icons"), Path.Combine(dataDir, "icons"), false);

                    string extSrc = Path.Combine(pkgRoot, "shell_ext");
                    string extDst = Path.Combine(dataDir, "shell_ext");
                    foreach (string exe in new[] { "FluentColorFlyout.exe", "FluentQuickApply.exe", "FolderColorWatcher.exe" })
                    {
                        string sp = Path.Combine(extSrc, exe);
                        if (File.Exists(sp))
                            copyJobs.Add(Tuple.Create(sp, Path.Combine(extDst, exe)));
                    }

                    int total = Math.Max(1, copyJobs.Count);
                    for (int i = 0; i < copyJobs.Count; i++)
                    {
                        string src = copyJobs[i].Item1;
                        string dst = copyJobs[i].Item2;
                        string parent = Path.GetDirectoryName(dst);
                        if (!string.IsNullOrEmpty(parent)) Directory.CreateDirectory(parent);
                        CopyFileLockSafe(src, dst);

                        if (onProgress != null && (i % 40 == 0 || i == copyJobs.Count - 1))
                        {
                            int pct = (int)Math.Round(95.0 * (i + 1) / total);
                            onProgress(pct, string.Format("Preparing local runtime ({0}/{1})...", i + 1, total));
                        }
                    }

                    // Verify staged engine files before promoting into live dataDir\engine\
                    if (FileExistsNonEmpty(Path.Combine(stageEngineDir, "worker_stdio.py")) &&
                        FileExistsNonEmpty(Path.Combine(stageEngineDir, "cli.py")) &&
                        FileExistsNonEmpty(Path.Combine(stageEngineDir, "cache_store.py")) &&
                        FileExistsNonEmpty(Path.Combine(stageEngineDir, "watcher_reducer.py")) &&
                        FileExistsNonEmpty(Path.Combine(stageEngineDir, "diag_log.py")))
                    {
                        PromoteDirLockSafe(stageEngineDir, Path.Combine(dataDir, "engine"));
                    }
                    try { if (Directory.Exists(stageEngineDir)) Directory.Delete(stageEngineDir, true); } catch { }

                    // Verify all critical files exist and are non-empty before writing .staged_pkg!
                    if (!VerifyCriticalFiles(dataDir))
                    {
                        ReapStagingArtifacts(dataDir);
                        return false;
                    }

                    string marker = Path.Combine(dataDir, ".staged_pkg");
                    string tmpMarker = marker + ".tmp-" + pid;
                    File.WriteAllText(tmpMarker, GetPkgMarkerName(pkgRoot), new UTF8Encoding(false));
                    if (!NativeWin11.MoveFileExW(tmpMarker, marker, NativeWin11.MOVEFILE_REPLACE_EXISTING | NativeWin11.MOVEFILE_WRITE_THROUGH))
                    {
                        try { File.Copy(tmpMarker, marker, true); } catch { }
                        try { File.Delete(tmpMarker); } catch { }
                    }

                    ReapStagingArtifacts(dataDir);
                    if (onProgress != null) onProgress(100, "Portable runtime ready.");
                    return IsAlreadyStaged(pkgRoot, dataDir);
                }
                catch { return false; }
                finally
                {
                    if (locked) { try { mtx.ReleaseMutex(); } catch { } }
                }
            }
        }

        private static void PromoteDirLockSafe(string srcDir, string dstDir)
        {
            Directory.CreateDirectory(dstDir);
            foreach (string f in Directory.GetFiles(srcDir))
                CopyFileLockSafe(f, Path.Combine(dstDir, Path.GetFileName(f)));
            foreach (string sub in Directory.GetDirectories(srcDir))
                PromoteDirLockSafe(sub, Path.Combine(dstDir, Path.GetFileName(sub)));
        }

        private static void CopyFileLockSafe(string src, string dst)
        {
            try
            {
                File.Copy(src, dst, true);
            }
            catch
            {
                try
                {
                    string dir = Path.GetDirectoryName(dst) ?? "";
                    string leaf = Path.GetFileName(dst);
                    string tombstone = Path.Combine(dir, "." + leaf + ".old-" + (uint)Environment.TickCount);
                    if (NativeWin11.MoveFileExW(dst, tombstone, NativeWin11.MOVEFILE_REPLACE_EXISTING))
                        File.Copy(src, dst, true);
                }
                catch { }
            }
        }

        private static void ReapStagingArtifacts(string root)
        {
            try
            {
                foreach (string f in Directory.GetFiles(root, ".*.old-*", SearchOption.AllDirectories))
                    try { File.Delete(f); } catch { }
            }
            catch { }
            try
            {
                foreach (string f in Directory.GetFiles(root, ".staged_pkg.tmp-*", SearchOption.TopDirectoryOnly))
                    try { File.Delete(f); } catch { }
            }
            catch { }
            try
            {
                foreach (string d in Directory.GetDirectories(root, ".stage-engine-*", SearchOption.TopDirectoryOnly))
                    try { Directory.Delete(d, true); } catch { }
            }
            catch { }
        }
    }

    internal static class UnpackagedLauncher
    {
        private const uint EXTENDED_STARTUPINFO_PRESENT = 0x00080000;
        private const uint CREATE_NO_WINDOW = 0x08000000;
        private const int PROC_THREAD_ATTRIBUTE_HANDLE_LIST = 0x00020002;
        private const int PROC_THREAD_ATTRIBUTE_DESKTOP_APP_POLICY = 0x00020012;
        private const uint DESKTOP_APP_BREAKAWAY_FLAGS = 0x01 | 0x04;
        private const uint STARTF_USESHOWWINDOW = 0x00000001;
        private const uint STARTF_USESTDHANDLES = 0x00000100;
        private const short SW_HIDE = 0;
        private const short SW_SHOWNORMAL = 1;
        private const uint HANDLE_FLAG_INHERIT = 0x00000001;
        private const uint GENERIC_WRITE = 0x40000000;
        private const uint FILE_SHARE_READ = 0x00000001;
        private const uint FILE_SHARE_WRITE = 0x00000002;
        private const uint OPEN_EXISTING = 3;
        private const uint FILE_ATTRIBUTE_NORMAL = 0x80;
        private const uint WAIT_OBJECT_0 = 0x00000000;
        private static readonly IntPtr INVALID_HANDLE_VALUE = new IntPtr(-1);

        [StructLayout(LayoutKind.Sequential)]
        private struct SECURITY_ATTRIBUTES
        {
            public int nLength;
            public IntPtr lpSecurityDescriptor;
            [MarshalAs(UnmanagedType.Bool)]
            public bool bInheritHandle;
        }

        [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
        private struct STARTUPINFO
        {
            public int cb;
            public string lpReserved, lpDesktop, lpTitle;
            public int dwX, dwY, dwXSize, dwYSize, dwXCountChars, dwYCountChars, dwFillAttribute;
            public uint dwFlags;
            public short wShowWindow, cbReserved2;
            public IntPtr lpReserved2, hStdInput, hStdOutput, hStdError;
        }

        [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
        private struct STARTUPINFOEX
        {
            public STARTUPINFO StartupInfo;
            public IntPtr lpAttributeList;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct PROCESS_INFORMATION
        {
            public IntPtr hProcess, hThread;
            public int dwProcessId, dwThreadId;
        }

        [DllImport("kernel32.dll", SetLastError = true)]
        private static extern bool CreatePipe(out IntPtr hReadPipe, out IntPtr hWritePipe, ref SECURITY_ATTRIBUTES lpPipeAttributes, uint nSize);

        [DllImport("kernel32.dll", SetLastError = true)]
        private static extern bool SetHandleInformation(IntPtr hObject, uint dwMask, uint dwFlags);

        [DllImport("kernel32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
        private static extern IntPtr CreateFileW(
            string lpFileName, uint dwDesiredAccess, uint dwShareMode,
            ref SECURITY_ATTRIBUTES lpSecurityAttributes, uint dwCreationDisposition,
            uint dwFlagsAndAttributes, IntPtr hTemplateFile);

        [DllImport("kernel32.dll", SetLastError = true)]
        private static extern bool InitializeProcThreadAttributeList(IntPtr lpAttributeList, int dwAttributeCount, int dwFlags, ref IntPtr lpSize);

        [DllImport("kernel32.dll", SetLastError = true)]
        private static extern bool UpdateProcThreadAttribute(IntPtr lpAttributeList, uint dwFlags, IntPtr Attribute, IntPtr lpValue, IntPtr cbSize, IntPtr lpPreviousValue, IntPtr lpReturnSize);

        [DllImport("kernel32.dll", SetLastError = true)]
        private static extern void DeleteProcThreadAttributeList(IntPtr lpAttributeList);

        [DllImport("kernel32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
        private static extern bool CreateProcessW(
            string lpApplicationName, StringBuilder lpCommandLine, IntPtr lpProcessAttributes, IntPtr lpThreadAttributes,
            bool bInheritHandles, uint dwCreationFlags, IntPtr lpEnvironment, string lpCurrentDirectory,
            ref STARTUPINFOEX lpStartupInfo, out PROCESS_INFORMATION lpProcessInformation);

        [DllImport("kernel32.dll", SetLastError = true)]
        private static extern uint WaitForSingleObject(IntPtr hHandle, uint dwMilliseconds);

        [DllImport("kernel32.dll", SetLastError = true)]
        private static extern bool GetExitCodeProcess(IntPtr hProcess, out uint lpExitCode);

        [DllImport("kernel32.dll", SetLastError = true)]
        private static extern bool TerminateProcess(IntPtr hProcess, uint uExitCode);

        [DllImport("kernel32.dll", SetLastError = true)]
        private static extern bool CloseHandle(IntPtr hObject);

        internal static bool WaitHandleSignaled(IntPtr h, int timeoutMs)
        {
            return WaitForSingleObject(h, (uint)Math.Max(0, timeoutMs)) == WAIT_OBJECT_0;
        }

        internal static int GetHandleExitCode(IntPtr h)
        {
            uint code = 0;
            if (GetExitCodeProcess(h, out code))
                return unchecked((int)code);
            return -1;
        }

        internal static void TerminateHandle(IntPtr h)
        {
            try { TerminateProcess(h, 1); } catch { }
        }

        internal static void CloseNativeHandle(IntPtr h)
        {
            try { CloseHandle(h); } catch { }
        }

        public static string Quote(string s)
        {
            if (s == null) return "\"\"";
            var sb = new StringBuilder();
            sb.Append('"');
            int bs = 0;
            for (int i = 0; i < s.Length; i++)
            {
                char ch = s[i];
                if (ch == '\\') bs++;
                else if (ch == '"') { sb.Append('\\', bs * 2 + 1); sb.Append('"'); bs = 0; }
                else { sb.Append('\\', bs); sb.Append(ch); bs = 0; }
            }
            sb.Append('\\', bs * 2);
            sb.Append('"');
            return sb.ToString();
        }

        /// <summary>
        /// Launches a child process with MSIX DESKTOP_APP_BREAKAWAY_FLAGS + anonymous stdin/stdout pipes
        /// (stderr redirected to NUL) and PROC_THREAD_ATTRIBUTE_HANDLE_LIST so ONLY the 3 stdio handles inherit.
        /// Used for worker_stdio.py on Microsoft Store installs so Python never inherits MSIX VFS virtualization.
        /// </summary>
        public static IStdioWorkerProcess StartWithStdioRedirect(string exePath, string args, string workDir)
        {
            IntPtr inRead = IntPtr.Zero, inWrite = IntPtr.Zero;
            IntPtr outRead = IntPtr.Zero, outWrite = IntPtr.Zero;
            IntPtr nulErr = IntPtr.Zero;
            IntPtr attrList = IntPtr.Zero;
            IntPtr policyPtr = IntPtr.Zero;
            IntPtr handleListPtr = IntPtr.Zero;
            bool attrInited = false;

            try
            {
                var sa = new SECURITY_ATTRIBUTES
                {
                    nLength = Marshal.SizeOf(typeof(SECURITY_ATTRIBUTES)),
                    lpSecurityDescriptor = IntPtr.Zero,
                    bInheritHandle = true
                };

                if (!CreatePipe(out inRead, out inWrite, ref sa, 0)) return null;
                if (!CreatePipe(out outRead, out outWrite, ref sa, 0)) return null;

                // Parent ends MUST NOT be inherited
                SetHandleInformation(inWrite, HANDLE_FLAG_INHERIT, 0);
                SetHandleInformation(outRead, HANDLE_FLAG_INHERIT, 0);

                // Redirect stderr to NUL so child stderr never blocks on a full pipe buffer
                nulErr = CreateFileW("NUL", GENERIC_WRITE, FILE_SHARE_READ | FILE_SHARE_WRITE, ref sa, OPEN_EXISTING, FILE_ATTRIBUTE_NORMAL, IntPtr.Zero);
                if (nulErr == INVALID_HANDLE_VALUE) nulErr = IntPtr.Zero;

                int handleCount = (nulErr != IntPtr.Zero) ? 3 : 2;
                handleListPtr = Marshal.AllocHGlobal(IntPtr.Size * handleCount);
                Marshal.WriteIntPtr(handleListPtr, 0, inRead);
                Marshal.WriteIntPtr(handleListPtr, IntPtr.Size, outWrite);
                if (nulErr != IntPtr.Zero)
                    Marshal.WriteIntPtr(handleListPtr, IntPtr.Size * 2, nulErr);

                IntPtr attrSize = IntPtr.Zero;
                InitializeProcThreadAttributeList(IntPtr.Zero, 2, 0, ref attrSize);
                if (attrSize != IntPtr.Zero)
                {
                    attrList = Marshal.AllocHGlobal(attrSize);
                    if (InitializeProcThreadAttributeList(attrList, 2, 0, ref attrSize))
                    {
                        attrInited = true;
                        policyPtr = Marshal.AllocHGlobal(sizeof(uint));
                        Marshal.WriteInt32(policyPtr, unchecked((int)DESKTOP_APP_BREAKAWAY_FLAGS));
                        UpdateProcThreadAttribute(
                            attrList, 0, (IntPtr)PROC_THREAD_ATTRIBUTE_DESKTOP_APP_POLICY,
                            policyPtr, (IntPtr)sizeof(uint), IntPtr.Zero, IntPtr.Zero);
                        UpdateProcThreadAttribute(
                            attrList, 0, (IntPtr)PROC_THREAD_ATTRIBUTE_HANDLE_LIST,
                            handleListPtr, (IntPtr)(IntPtr.Size * handleCount), IntPtr.Zero, IntPtr.Zero);
                    }
                }

                var siEx = new STARTUPINFOEX();
                siEx.StartupInfo.cb = Marshal.SizeOf(typeof(STARTUPINFOEX));
                siEx.StartupInfo.dwFlags = STARTF_USESHOWWINDOW | STARTF_USESTDHANDLES;
                siEx.StartupInfo.wShowWindow = SW_HIDE;
                siEx.StartupInfo.hStdInput = inRead;
                siEx.StartupInfo.hStdOutput = outWrite;
                siEx.StartupInfo.hStdError = (nulErr != IntPtr.Zero) ? nulErr : outWrite;
                siEx.lpAttributeList = attrInited ? attrList : IntPtr.Zero;

                uint flags = CREATE_NO_WINDOW | (attrInited ? EXTENDED_STARTUPINFO_PRESENT : 0u);
                string cmdStr = Quote(exePath) + (string.IsNullOrEmpty(args) ? "" : (" " + args));
                var cmdBuf = new StringBuilder(cmdStr);
                PROCESS_INFORMATION pi;

                if (!CreateProcessW(null, cmdBuf, IntPtr.Zero, IntPtr.Zero, true, flags, IntPtr.Zero, workDir, ref siEx, out pi))
                    return null;

                // Close child-side ends and thread handle immediately in parent
                CloseHandle(pi.hThread);
                CloseHandle(inRead); inRead = IntPtr.Zero;
                CloseHandle(outWrite); outWrite = IntPtr.Zero;
                if (nulErr != IntPtr.Zero) { CloseHandle(nulErr); nulErr = IntPtr.Zero; }

                // Transfer ownership of parent pipe ends to SafeFileHandle-backed streams
                var inSafe = new SafeFileHandle(inWrite, true); inWrite = IntPtr.Zero;
                var outSafe = new SafeFileHandle(outRead, true); outRead = IntPtr.Zero;

                var stdin = new StreamWriter(new FileStream(inSafe, FileAccess.Write, 4096, false), new UTF8Encoding(false), 4096);
                var stdout = new StreamReader(new FileStream(outSafe, FileAccess.Read, 4096, false), Encoding.UTF8, false, 4096);
                return new UnpackagedStdioProcess(pi.hProcess, stdin, stdout);
            }
            catch
            {
                return null;
            }
            finally
            {
                if (attrInited && attrList != IntPtr.Zero) DeleteProcThreadAttributeList(attrList);
                if (attrList != IntPtr.Zero) Marshal.FreeHGlobal(attrList);
                if (policyPtr != IntPtr.Zero) Marshal.FreeHGlobal(policyPtr);
                if (handleListPtr != IntPtr.Zero) Marshal.FreeHGlobal(handleListPtr);
                if (inRead != IntPtr.Zero) CloseHandle(inRead);
                if (inWrite != IntPtr.Zero) CloseHandle(inWrite);
                if (outRead != IntPtr.Zero) CloseHandle(outRead);
                if (outWrite != IntPtr.Zero) CloseHandle(outWrite);
                if (nulErr != IntPtr.Zero) CloseHandle(nulErr);
            }
        }

        public static int RunAndCaptureStdout(string exePath, string args, string workDir, bool isStorePackage, int timeoutMs, out string stdout)
        {
            stdout = "";
            if (isStorePackage)
            {
                using (var proc = StartWithStdioRedirect(exePath, args, workDir))
                {
                    if (proc == null) return -1;
                    try { proc.StandardInput.Close(); } catch { }
                    var readTask = System.Threading.Tasks.Task.Run(() =>
                    {
                        try { return proc.StandardOutput.ReadToEnd(); }
                        catch { return ""; }
                    });
                    if (!proc.WaitForExit(Math.Max(1000, timeoutMs)))
                    {
                        proc.Kill();
                        return -1;
                    }
                    if (readTask.Wait(2000)) stdout = readTask.Result ?? "";
                    return proc.ExitCode;
                }
            }

            try
            {
                var psi = new ProcessStartInfo(exePath, args)
                {
                    WorkingDirectory = workDir,
                    UseShellExecute = false,
                    CreateNoWindow = true,
                    RedirectStandardOutput = true,
                    RedirectStandardError = true,
                    StandardOutputEncoding = Encoding.UTF8
                };
                using (var p = Process.Start(psi))
                {
                    if (p == null) return -1;
                    p.ErrorDataReceived += (s, e) => { };
                    p.BeginErrorReadLine();
                    var readTask = System.Threading.Tasks.Task.Run(() =>
                    {
                        try { return p.StandardOutput.ReadToEnd(); }
                        catch { return ""; }
                    });
                    if (!p.WaitForExit(Math.Max(1000, timeoutMs)))
                    {
                        try { p.Kill(); } catch { }
                        return -1;
                    }
                    if (readTask.Wait(2000)) stdout = readTask.Result ?? "";
                    return p.ExitCode;
                }
            }
            catch { return -1; }
        }

        public static int Run(string exePath, string args, string workDir, bool hidden, bool wait, int timeoutMs)
        {
            string cmdStr = Quote(exePath) + (string.IsNullOrEmpty(args) ? "" : (" " + args));
            IntPtr attrList = IntPtr.Zero;
            IntPtr policyPtr = IntPtr.Zero;
            bool attrInited = false;
            try
            {
                IntPtr size = IntPtr.Zero;
                InitializeProcThreadAttributeList(IntPtr.Zero, 1, 0, ref size);
                if (size != IntPtr.Zero)
                {
                    attrList = Marshal.AllocHGlobal(size);
                    if (InitializeProcThreadAttributeList(attrList, 1, 0, ref size))
                    {
                        attrInited = true;
                        policyPtr = Marshal.AllocHGlobal(sizeof(uint));
                        Marshal.WriteInt32(policyPtr, unchecked((int)DESKTOP_APP_BREAKAWAY_FLAGS));
                        UpdateProcThreadAttribute(
                            attrList, 0, (IntPtr)PROC_THREAD_ATTRIBUTE_DESKTOP_APP_POLICY,
                            policyPtr, (IntPtr)sizeof(uint), IntPtr.Zero, IntPtr.Zero);
                    }
                }

                var siEx = new STARTUPINFOEX();
                siEx.StartupInfo.cb = Marshal.SizeOf(typeof(STARTUPINFOEX));
                siEx.StartupInfo.dwFlags = STARTF_USESHOWWINDOW;
                siEx.StartupInfo.wShowWindow = hidden ? SW_HIDE : SW_SHOWNORMAL;
                siEx.lpAttributeList = attrInited ? attrList : IntPtr.Zero;

                uint flags = (attrInited ? EXTENDED_STARTUPINFO_PRESENT : 0u) | (hidden ? CREATE_NO_WINDOW : 0u);
                PROCESS_INFORMATION pi;
                var cmdBuf = new StringBuilder(cmdStr);
                if (CreateProcessW(null, cmdBuf, IntPtr.Zero, IntPtr.Zero, false, flags, IntPtr.Zero, workDir, ref siEx, out pi))
                {
                    try
                    {
                        if (wait)
                        {
                            WaitForSingleObject(pi.hProcess, (uint)Math.Max(1000, timeoutMs));
                            uint code = 0;
                            GetExitCodeProcess(pi.hProcess, out code);
                            return unchecked((int)code);
                        }
                        return 0;
                    }
                    finally
                    {
                        CloseHandle(pi.hThread);
                        CloseHandle(pi.hProcess);
                    }
                }
            }
            catch { }
            finally
            {
                if (attrInited && attrList != IntPtr.Zero) DeleteProcThreadAttributeList(attrList);
                if (attrList != IntPtr.Zero) Marshal.FreeHGlobal(attrList);
                if (policyPtr != IntPtr.Zero) Marshal.FreeHGlobal(policyPtr);
            }

            try
            {
                var psi = new ProcessStartInfo(exePath, args)
                {
                    WorkingDirectory = workDir,
                    UseShellExecute = false,
                    CreateNoWindow = hidden
                };
                using (var p = Process.Start(psi))
                {
                    if (wait && p != null)
                    {
                        p.WaitForExit(timeoutMs);
                        return p.HasExited ? p.ExitCode : -1;
                    }
                    return 0;
                }
            }
            catch { return -1; }
        }
    }

    internal static class StoreStartupTask
    {
        public const string TaskId = "FolderColorWatcherStartup";
        private const int APPMODEL_ERROR_NO_PACKAGE = 15700;

        [DllImport("kernel32.dll", CharSet = CharSet.Unicode)]
        private static extern int GetCurrentPackageFullName(ref int packageFullNameLength, StringBuilder packageFullName);

        public static bool HasPackageIdentity()
        {
            try
            {
                int len = 0;
                int rc = GetCurrentPackageFullName(ref len, null);
                return rc != APPMODEL_ERROR_NO_PACKAGE;
            }
            catch { return false; }
        }

        public static bool HasLegacyRunKey()
        {
            try
            {
                using (var k = Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\Windows\CurrentVersion\Run"))
                    return k != null && k.GetValue("FluentFolderIconsWatcher") != null;
            }
            catch { return false; }
        }

        public static string GetPackageFamilyNameFromMarker(string dataDir)
        {
            try
            {
                string marker = Path.Combine(dataDir, ".staged_pkg");
                if (!File.Exists(marker)) return null;
                string fullName = File.ReadAllText(marker, Encoding.UTF8).Trim();
                int firstUnderscore = fullName.IndexOf('_');
                int pubSep = fullName.LastIndexOf("__", StringComparison.Ordinal);
                if (firstUnderscore > 0 && pubSep > firstUnderscore)
                {
                    string name = fullName.Substring(0, firstUnderscore);
                    string pubId = fullName.Substring(pubSep + 2);
                    if (!string.IsNullOrEmpty(name) && !string.IsNullOrEmpty(pubId))
                        return name + "_" + pubId;
                }
            }
            catch { }
            return null;
        }

        public static bool TryLaunchPackagedControlCenter(string dataDir)
        {
            try
            {
                string pfn = GetPackageFamilyNameFromMarker(dataDir);
                if (string.IsNullOrEmpty(pfn)) return false;
                string uri = @"shell:AppsFolder\" + pfn + "!FolderColorApp";
                Process.Start(new ProcessStartInfo("explorer.exe", uri) { UseShellExecute = true });
                return true;
            }
            catch { return false; }
        }

        [MethodImpl(MethodImplOptions.NoInlining)]
        public static string GetState()
        {
            try
            {
                var task = Windows.ApplicationModel.StartupTask.GetAsync(TaskId).AsTask().GetAwaiter().GetResult();
                return task != null ? task.State.ToString() : "Unavailable";
            }
            catch { return "Unavailable"; }
        }

        [MethodImpl(MethodImplOptions.NoInlining)]
        public static bool IsEnabled()
        {
            string st = GetState();
            return string.Equals(st, "Enabled", StringComparison.OrdinalIgnoreCase)
                || string.Equals(st, "EnabledByPolicy", StringComparison.OrdinalIgnoreCase);
        }

        [MethodImpl(MethodImplOptions.NoInlining)]
        public static string SetEnabled(bool enable)
        {
            try
            {
                var task = Windows.ApplicationModel.StartupTask.GetAsync(TaskId).AsTask().GetAwaiter().GetResult();
                if (task == null) return "Unavailable";
                if (enable)
                {
                    var state = task.RequestEnableAsync().AsTask().GetAwaiter().GetResult();
                    return state.ToString();
                }
                else
                {
                    task.Disable();
                    return "Disabled";
                }
            }
            catch { return "Unavailable"; }
        }
    }

    internal static class FolderPickerHelper
    {
        [MethodImpl(MethodImplOptions.NoInlining)]
        public static string BrowseFolder(string description)
        {
            using (var dlg = new System.Windows.Forms.FolderBrowserDialog())
            {
                dlg.Description = description;
                if (dlg.ShowDialog() == System.Windows.Forms.DialogResult.OK && Directory.Exists(dlg.SelectedPath))
                    return Path.GetFullPath(dlg.SelectedPath);
            }
            return null;
        }
    }
}
