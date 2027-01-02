// Native Windows 11 Acrylic Standalone Installer for Fluent Dynamic Folder Icons
// Self-contained single-EXE setup: embeds a hermetically isolated portable Python 3.10 +
// Pillow + NumPy runtime plus the C++ Win11 Shell Extension, Sparse MSIX, WPF Flyout, and icons.
// Requires ZERO prerequisites (no Python, no pip, no VC++ Redist) on target Windows 10/11 PCs.
//
// CLI flags (optional, for silent automation / testing):
//   --silent             Run unattended without GUI
//   --dir "<path>"       Override install directory (default: %LOCALAPPDATA%\FluentDynamicFolderIcons)
//   --no-modern          Skip Windows 11 Modern Sparse MSIX menu
//   --no-classic         Skip Classic HKCU right-click menu
//   --no-restart         Skip restarting File Explorer after installing Modern menu
//   --startup            Enable watcher auto-start at Windows login
//   --uninstall          Uninstall existing installation

using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.IO.Compression;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Shapes;
using System.Windows.Shell;
using Microsoft.Win32;

[assembly: AssemblyTitle("Folder Color Setup")]
[assembly: AssemblyDescription("Standalone Installer for Folder Color")]
[assembly: AssemblyProduct("Folder Color")]
[assembly: AssemblyCompany("Atomic Lab")]
[assembly: AssemblyVersion("2.4.0.0")]
[assembly: AssemblyFileVersion("2.4.0.0")]

namespace FluentFolderIconsSetup
{
    public class Program
    {
        [STAThread]
        public static int Main(string[] args)
        {
            var opts = SetupOptions.Parse(args);
            if (opts.Silent)
            {
                var engine = new SetupEngine();
                if (opts.Uninstall)
                {
                    bool ok = engine.RunUninstall(opts.InstallDir, opts.RestartExplorer, opts.KeepColors, null, null);
                    return ok ? 0 : 1;
                }
                else
                {
                    string err;
                    bool ok = engine.RunInstall(opts, null, null, out err);
                    if (!ok && !string.IsNullOrEmpty(err))
                        Console.Error.WriteLine(err);
                    return ok ? 0 : 1;
                }
            }

            var app = new Application();
            app.ShutdownMode = ShutdownMode.OnMainWindowClose;
            var win = new SetupWindow(opts);
            app.Run(win);
            return 0;
        }
    }

    public class SetupOptions
    {
        public string InstallDir;
        public bool InstallModern;
        public bool InstallClassic = true;
        public bool EnableStartup = false;
        public bool RestartExplorer = true;
        public bool Silent = false;
        public bool Uninstall = false;
        public bool KeepColors = true;

        public static bool IsWindows11()
        {
            try
            {
                using (var k = Registry.LocalMachine.OpenSubKey(@"SOFTWARE\Microsoft\Windows NT\CurrentVersion"))
                {
                    if (k != null)
                    {
                        string buildStr = k.GetValue("CurrentBuildNumber") as string;
                        int build;
                        if (int.TryParse(buildStr, out build))
                            return build >= 22000;
                    }
                }
            }
            catch { }
            return Environment.OSVersion.Version.Build >= 22000;
        }

        public static string DefaultInstallDir()
        {
            string existing = DetectExistingInstallDir();
            if (!string.IsNullOrEmpty(existing)) return existing;
            return System.IO.Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                "FolderColor");
        }

        public static string DetectExistingInstallDir()
        {
            try
            {
                using (var k = Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\Windows\CurrentVersion\Uninstall\FluentDynamicFolderIcons"))
                {
                    if (k != null)
                    {
                        string loc = k.GetValue("InstallLocation") as string;
                        if (!string.IsNullOrEmpty(loc) && Directory.Exists(loc))
                            return loc;
                    }
                }
            }
            catch { }
            return null;
        }

        public static SetupOptions Parse(string[] args)
        {
            var o = new SetupOptions
            {
                InstallDir = DefaultInstallDir(),
                InstallModern = IsWindows11()
            };
            if (args == null) return o;
            for (int i = 0; i < args.Length; i++)
            {
                string a = args[i];
                if (string.Equals(a, "--silent", StringComparison.OrdinalIgnoreCase) || string.Equals(a, "/S", StringComparison.OrdinalIgnoreCase))
                    o.Silent = true;
                else if (string.Equals(a, "--uninstall", StringComparison.OrdinalIgnoreCase))
                    o.Uninstall = true;
                else if (string.Equals(a, "--no-modern", StringComparison.OrdinalIgnoreCase))
                    o.InstallModern = false;
                else if (string.Equals(a, "--no-classic", StringComparison.OrdinalIgnoreCase))
                    o.InstallClassic = false;
                else if (string.Equals(a, "--no-restart", StringComparison.OrdinalIgnoreCase))
                    o.RestartExplorer = false;
                else if (string.Equals(a, "--startup", StringComparison.OrdinalIgnoreCase))
                    o.EnableStartup = true;
                else if (string.Equals(a, "--reset-colors", StringComparison.OrdinalIgnoreCase))
                    o.KeepColors = false;
                else if (string.Equals(a, "--keep-colors", StringComparison.OrdinalIgnoreCase))
                    o.KeepColors = true;
                else if (string.Equals(a, "--dir", StringComparison.OrdinalIgnoreCase) && i + 1 < args.Length)
                    o.InstallDir = args[++i].Trim().Trim('"');
            }
            return o;
        }
    }

    internal static class Win11Theme
    {
        public const int GWL_STYLE = -16;
        public const int WS_CAPTION = 0x00C00000;
        public const int WS_SYSMENU = 0x00080000;
        public const int WS_THICKFRAME = 0x00040000;

        public const int DWMWA_USE_IMMERSIVE_DARK_MODE = 20;
        public const int DWMWA_WINDOW_CORNER_PREFERENCE = 33;
        public const int DWMWA_SYSTEMBACKDROP_TYPE = 38;
        public const int DWMWCP_ROUND = 2;
        public const int DWMSBT_MAINWINDOW = 2;
        public const int DWMSBT_TRANSIENTWINDOW = 3;

        [StructLayout(LayoutKind.Sequential)]
        public struct MARGINS { public int Left, Right, Top, Bottom; }

        [DllImport("dwmapi.dll")]
        public static extern int DwmExtendFrameIntoClientArea(IntPtr hWnd, ref MARGINS pMarInset);

        [DllImport("dwmapi.dll")]
        public static extern int DwmSetWindowAttribute(IntPtr hwnd, int attr, ref int attrValue, int attrSize);

        [DllImport("user32.dll", SetLastError = true)]
        public static extern int GetWindowLong(IntPtr hWnd, int nIndex);

        [DllImport("user32.dll", SetLastError = true)]
        public static extern int SetWindowLong(IntPtr hWnd, int nIndex, int dwNewLong);

        [DllImport("kernel32.dll", CharSet = CharSet.Unicode)]
        public static extern IntPtr OpenEvent(uint dwDesiredAccess, bool bInheritHandle, string lpName);

        [DllImport("kernel32.dll")]
        public static extern bool SetEvent(IntPtr hEvent);

        [DllImport("kernel32.dll", CharSet = CharSet.Unicode)]
        public static extern IntPtr OpenMutex(uint dwDesiredAccess, bool bInheritHandle, string lpName);

        [DllImport("kernel32.dll")]
        public static extern bool CloseHandle(IntPtr hObject);

        public static bool IsDarkMode()
        {
            try
            {
                using (var key = Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\Windows\CurrentVersion\Themes\Personalize"))
                {
                    if (key != null)
                    {
                        object v = key.GetValue("AppsUseLightTheme");
                        if (v is int) return ((int)v) == 0;
                    }
                }
            }
            catch { }
            return true;
        }

        public static Color GetAccentColor(bool dark)
        {
            try
            {
                using (var key = Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\Windows\DWM"))
                {
                    if (key != null)
                    {
                        object v = key.GetValue("AccentColor");
                        if (v is int)
                        {
                            int abgr = (int)v;
                            byte r = (byte)(abgr & 0xFF);
                            byte g = (byte)((abgr >> 8) & 0xFF);
                            byte b = (byte)((abgr >> 16) & 0xFF);
                            return Color.FromRgb(r, g, b);
                        }
                    }
                }
            }
            catch { }
            return dark ? Color.FromRgb(0xA5, 0x69, 0xD7) : Color.FromRgb(0x7C, 0x45, 0xB8);
        }

        public static void ApplyBackdrop(Window w, bool dark)
        {
            IntPtr hwnd = new WindowInteropHelper(w).Handle;
            if (hwnd == IntPtr.Zero) return;

            // Strip native caption/sysmenu so Windows never draws a duplicate X button above our custom header
            int style = GetWindowLong(hwnd, GWL_STYLE);
            style &= ~(WS_CAPTION | WS_SYSMENU | WS_THICKFRAME);
            SetWindowLong(hwnd, GWL_STYLE, style);

            var src = HwndSource.FromHwnd(hwnd);
            if (src != null && src.CompositionTarget != null)
                src.CompositionTarget.BackgroundColor = Colors.Transparent;
            var margins = new MARGINS { Left = -1, Right = -1, Top = -1, Bottom = -1 };
            DwmExtendFrameIntoClientArea(hwnd, ref margins);
            int d = dark ? 1 : 0;
            DwmSetWindowAttribute(hwnd, DWMWA_USE_IMMERSIVE_DARK_MODE, ref d, sizeof(int));
            int corner = DWMWCP_ROUND;
            DwmSetWindowAttribute(hwnd, DWMWA_WINDOW_CORNER_PREFERENCE, ref corner, sizeof(int));
            int bd = DWMSBT_TRANSIENTWINDOW;
            if (DwmSetWindowAttribute(hwnd, DWMWA_SYSTEMBACKDROP_TYPE, ref bd, sizeof(int)) != 0)
            {
                int mica = DWMSBT_MAINWINDOW;
                DwmSetWindowAttribute(hwnd, DWMWA_SYSTEMBACKDROP_TYPE, ref mica, sizeof(int));
            }
        }
    }

    public class SetupEngine
    {
        public const string AppVersion = "2.4.0";
        private const string PayloadResourceName = "FluentSetup.payload.zip";

        private static bool IsWatcherRunning()
        {
            IntPtr h = Win11Theme.OpenMutex(0x00100000, false, @"Local\FluentFolderIconsWatcher_v1");
            if (h != IntPtr.Zero) { Win11Theme.CloseHandle(h); return true; }
            return false;
        }

        private static void StopFlyoutHosts()
        {
            try
            {
                foreach (var p in Process.GetProcessesByName("FluentColorFlyout"))
                {
                    try { p.Kill(); p.WaitForExit(1500); } catch { }
                }
            }
            catch { }
        }

        private static void StopRunningComponents()
        {
            // Stop background watcher cleanly via Win32 event
            IntPtr ev = Win11Theme.OpenEvent(0x0002, false, @"Local\FluentFolderIconsWatcherStop_v1");
            if (ev != IntPtr.Zero)
            {
                Win11Theme.SetEvent(ev);
                Win11Theme.CloseHandle(ev);
                for (int i = 0; i < 20 && IsWatcherRunning(); i++)
                    Thread.Sleep(150);
            }

            // Close any open or pre-warmed flyout host so shell_ext\ upgrades never hit a file lock
            StopFlyoutHosts();
        }

        private static string Quote(string s)
        {
            if (s == null) return "\"\"";
            var sb = new StringBuilder();
            sb.Append('"');
            int bs = 0;
            for (int i = 0; i < s.Length; i++)
            {
                if (s[i] == '\\') bs++;
                else if (s[i] == '"') { sb.Append('\\', bs * 2 + 1); sb.Append('"'); bs = 0; }
                else { sb.Append('\\', bs); sb.Append(s[i]); bs = 0; }
            }
            sb.Append('\\', bs * 2);
            sb.Append('"');
            return sb.ToString();
        }

        private static int RunHidden(string exe, string args, string workDir, int timeoutMs, out string combinedOut)
        {
            var psi = new ProcessStartInfo(exe, args)
            {
                WorkingDirectory = workDir,
                UseShellExecute = false,
                CreateNoWindow = true,
                RedirectStandardOutput = true,
                RedirectStandardError = true
            };
            var sb = new StringBuilder();
            using (var p = Process.Start(psi))
            {
                p.OutputDataReceived += (s, e) => { if (e.Data != null) lock (sb) sb.AppendLine(e.Data); };
                p.ErrorDataReceived += (s, e) => { if (e.Data != null) lock (sb) sb.AppendLine(e.Data); };
                p.BeginOutputReadLine();
                p.BeginErrorReadLine();
                if (!p.WaitForExit(timeoutMs))
                {
                    try { p.Kill(); } catch { }
                    combinedOut = sb.ToString();
                    return -1;
                }
                p.WaitForExit();
                combinedOut = sb.ToString();
                return p.ExitCode;
            }
        }

        public static bool ValidateInstallDir(string rawDir, out string cleanDir, out string reason)
        {
            cleanDir = null;
            reason = null;
            if (string.IsNullOrWhiteSpace(rawDir))
            {
                reason = "Please choose a valid installation folder.";
                return false;
            }
            try
            {
                string full = System.IO.Path.GetFullPath(rawDir.Trim().TrimEnd('\\', '/'));
                string root = System.IO.Path.GetPathRoot(full).TrimEnd('\\', '/');
                if (string.Equals(full, root, StringComparison.OrdinalIgnoreCase))
                {
                    reason = "Cannot install directly to a drive root. Please choose a subfolder (e.g. C:\\FolderColor).";
                    return false;
                }
                string[] forbidden = new[]
                {
                    Environment.GetFolderPath(Environment.SpecialFolder.Windows),
                    Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles),
                    Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86),
                    Environment.GetFolderPath(Environment.SpecialFolder.UserProfile),
                    Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory),
                    Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData)
                };
                foreach (string fb in forbidden)
                {
                    if (!string.IsNullOrEmpty(fb) && string.Equals(full, fb.TrimEnd('\\', '/'), StringComparison.OrdinalIgnoreCase))
                    {
                        reason = "Please install into a dedicated subfolder (e.g. ...\\FolderColor).";
                        return false;
                    }
                }
                cleanDir = full;
                return true;
            }
            catch (Exception ex)
            {
                reason = "Invalid install path: " + ex.Message;
                return false;
            }
        }

        public bool RunInstall(SetupOptions opts, Action<int> onProgress, Action<string> onStatus, out string errorMsg)
        {
            errorMsg = null;
            Action<int, string> report = (pct, msg) =>
            {
                if (onProgress != null) onProgress(pct);
                if (onStatus != null) onStatus(msg);
            };

            try
            {
                string installDir;
                if (!ValidateInstallDir(opts.InstallDir, out installDir, out errorMsg))
                    return false;

                report(5, "Stopping any running background services...");
                StopRunningComponents();

                Directory.CreateDirectory(installDir);

                // Clean up any stale .old files left from a prior upgrade
                try
                {
                    string extDir = System.IO.Path.Combine(installDir, "shell_ext");
                    if (Directory.Exists(extDir))
                    {
                        foreach (string oldFile in Directory.GetFiles(extDir, "*.old"))
                        {
                            try { File.Delete(oldFile); } catch { }
                        }
                    }
                }
                catch { }

                report(10, "Extracting application & portable runtime...");
                Assembly asm = Assembly.GetExecutingAssembly();
                using (Stream resStream = asm.GetManifestResourceStream(PayloadResourceName))
                {
                    if (resStream == null)
                    {
                        errorMsg = "Embedded installer payload is missing.";
                        return false;
                    }

                    using (var zip = new ZipArchive(resStream, ZipArchiveMode.Read))
                    {
                        int total = Math.Max(1, zip.Entries.Count);
                        int done = 0;
                        long totalBytes = 0;

                        foreach (ZipArchiveEntry entry in zip.Entries)
                        {
                            done++;
                            string rel = entry.FullName.Replace('/', '\\');
                            if (string.IsNullOrEmpty(rel) || rel.EndsWith("\\"))
                            {
                                Directory.CreateDirectory(System.IO.Path.Combine(installDir, rel));
                                continue;
                            }

                            string destPath = System.IO.Path.GetFullPath(System.IO.Path.Combine(installDir, rel));
                            if (!destPath.StartsWith(installDir + "\\", StringComparison.OrdinalIgnoreCase))
                                continue;

                            // Preserve user's existing config.json on upgrades
                            if (string.Equals(rel, "config.json", StringComparison.OrdinalIgnoreCase) && File.Exists(destPath))
                                continue;

                            Directory.CreateDirectory(System.IO.Path.GetDirectoryName(destPath));

                            // If FluentFolderMenu.dll is locked by Explorer, rename it aside so extraction succeeds cleanly
                            if (File.Exists(destPath))
                            {
                                try
                                {
                                    File.SetAttributes(destPath, FileAttributes.Normal);
                                }
                                catch { }
                            }

                            try
                            {
                                entry.ExtractToFile(destPath, true);
                            }
                            catch (IOException)
                            {
                                string oldPath = destPath + ".old";
                                try { if (File.Exists(oldPath)) File.Delete(oldPath); } catch { }
                                File.Move(destPath, oldPath);
                                entry.ExtractToFile(destPath, true);
                            }
                            catch (UnauthorizedAccessException)
                            {
                                string oldPath = destPath + ".old";
                                try { if (File.Exists(oldPath)) File.Delete(oldPath); } catch { }
                                File.Move(destPath, oldPath);
                                entry.ExtractToFile(destPath, true);
                            }

                            totalBytes += entry.Length;
                            if (done % 25 == 0 || done == total)
                            {
                                int pct = 10 + (int)Math.Round(62.0 * done / total);
                                report(pct, string.Format("Extracting files ({0}/{1})...", done, total));
                            }
                        }

                        // Write BOM-free UTF-8 pythonw_path.txt pointing to our bundled portable runtime
                        report(74, "Configuring portable runtime...");
                        string pywPath = System.IO.Path.Combine(installDir, "runtime", "pythonw.exe");
                        string pyPath = System.IO.Path.Combine(installDir, "runtime", "python.exe");
                        string pywTxt = System.IO.Path.Combine(installDir, "shell_ext", "pythonw_path.txt");
                        File.WriteAllText(pywTxt, pywPath, new UTF8Encoding(false));

                        // Install Classic HKCU Right-Click Menu
                        string ctxPy = System.IO.Path.Combine(installDir, "engine", "context_menu.py");
                        if (opts.InstallClassic)
                        {
                            report(80, "Registering Classic right-click menu...");
                            string outStr;
                            int rc = RunHidden(pyPath, Quote(ctxPy) + " install", installDir, 20000, out outStr);
                            if (rc != 0)
                            {
                                errorMsg = "Classic menu registration failed:\n" + outStr.Trim();
                                return false;
                            }
                        }

                        // Install Windows 11 Modern Top-Level Right-Click Menu (Sparse MSIX)
                        if (opts.InstallModern && SetupOptions.IsWindows11())
                        {
                            report(86, "Installing Windows 11 Modern right-click menu (accept UAC if prompted)...");
                            string ps1 = System.IO.Path.Combine(installDir, "shell_ext", "install_modern_menu.ps1");
                            string psArgs = "-NoProfile -ExecutionPolicy Bypass -File " + Quote(ps1);
                            if (!opts.RestartExplorer) psArgs += " -SkipExplorerRestart";
                            string psOut;
                            int rc = RunHidden("powershell.exe", psArgs, installDir, 90000, out psOut);
                            if (rc != 0)
                            {
                                errorMsg = "Windows 11 Modern menu install did not complete:\n" + psOut.Trim() +
                                    "\n\n(The Classic / Shift+Right-Click menu is installed and ready to use.)";
                                // Still register uninstaller entry so the user can cleanly manage it
                                RegisterUninstaller(installDir, totalBytes);
                                return false;
                            }
                        }

                        // Enable or cleanly remove Startup registration based on user's checkbox
                        string dummy;
                        if (opts.EnableStartup)
                        {
                            report(94, "Enabling login startup for dynamic thumbnail watcher...");
                            RunHidden(pyPath, Quote(ctxPy) + " startup-on", installDir, 15000, out dummy);
                        }
                        else
                        {
                            RunHidden(pyPath, Quote(ctxPy) + " startup-off", installDir, 15000, out dummy);
                        }

                        // Register Windows Apps & Features uninstaller
                        report(97, "Registering Windows Apps & Features entry...");
                        RegisterUninstaller(installDir, totalBytes);
                    }
                }

                report(100, "Installation complete!");
                return true;
            }
            catch (Exception ex)
            {
                errorMsg = ex.Message;
                return false;
            }
        }

        private static void RegisterUninstaller(string installDir, long totalBytes)
        {
            try
            {
                string uninstExe = System.IO.Path.Combine(installDir, "Uninstall.exe");
                string icoPath = System.IO.Path.Combine(installDir, "icons", "Purple.ico");
                using (var k = Registry.CurrentUser.CreateSubKey(@"Software\Microsoft\Windows\CurrentVersion\Uninstall\FluentDynamicFolderIcons"))
                {
                    if (k != null)
                    {
                        k.SetValue("DisplayName", "Folder Color", RegistryValueKind.String);
                        k.SetValue("DisplayVersion", AppVersion, RegistryValueKind.String);
                        k.SetValue("Publisher", "Atomic Lab", RegistryValueKind.String);
                        k.SetValue("InstallLocation", installDir, RegistryValueKind.String);
                        k.SetValue("DisplayIcon", icoPath, RegistryValueKind.String);
                        k.SetValue("UninstallString", Quote(uninstExe), RegistryValueKind.String);
                        k.SetValue("QuietUninstallString", Quote(uninstExe) + " --silent", RegistryValueKind.String);
                        k.SetValue("EstimatedSize", (int)Math.Max(1024, totalBytes / 1024), RegistryValueKind.DWord);
                        k.SetValue("NoModify", 1, RegistryValueKind.DWord);
                        k.SetValue("NoRepair", 1, RegistryValueKind.DWord);
                    }
                }
            }
            catch { }
        }

        private const uint FILE_ATTRIBUTE_HIDDEN = 0x02;
        private const uint FILE_ATTRIBUTE_SYSTEM = 0x04;
        private const uint FILE_ATTRIBUTE_NORMAL = 0x80;
        private const int SHCNE_ATTRIBUTES = 0x00000800;
        private const int SHCNE_UPDATEITEM = 0x00002000;
        private const uint SHCNF_PATHW = 0x0005;
        private const uint SHCNF_FLUSH = 0x1000;
        private const uint SHCNF_FLUSHNOWAIT = 0x2000;

        [DllImport("kernel32.dll", CharSet = CharSet.Unicode)]
        private static extern bool SetFileAttributesW(string lpFileName, uint dwFileAttributes);

        [DllImport("kernel32.dll", CharSet = CharSet.Unicode)]
        private static extern bool WritePrivateProfileStringW(string lpAppName, string lpKeyName, string lpString, string lpFileName);

        [DllImport("kernel32.dll", CharSet = CharSet.Unicode)]
        private static extern uint GetPrivateProfileSectionNamesW(char[] lpszReturnBuffer, uint nSize, string lpFileName);

        [DllImport("kernel32.dll", CharSet = CharSet.Unicode)]
        private static extern uint GetPrivateProfileSectionW(string lpAppName, char[] lpReturnedString, uint nSize, string lpFileName);

        [DllImport("shlwapi.dll", CharSet = CharSet.Unicode)]
        private static extern bool PathUnmakeSystemFolderW(string pszPath);

        [DllImport("shell32.dll", CharSet = CharSet.Unicode)]
        private static extern void SHChangeNotify(int wEventId, uint uFlags, string dwItem1, string dwItem2);

        private static string UnescapeJsonString(string s)
        {
            var sb = new StringBuilder(s.Length);
            for (int i = 0; i < s.Length; i++)
            {
                char c = s[i];
                if (c == '\\' && i + 1 < s.Length)
                {
                    char next = s[++i];
                    switch (next)
                    {
                        case '\\': sb.Append('\\'); break;
                        case '"': sb.Append('"'); break;
                        case '/': sb.Append('/'); break;
                        case 'b': sb.Append('\b'); break;
                        case 'f': sb.Append('\f'); break;
                        case 'n': sb.Append('\n'); break;
                        case 'r': sb.Append('\r'); break;
                        case 't': sb.Append('\t'); break;
                        case 'u':
                            if (i + 4 < s.Length)
                            {
                                int code;
                                if (int.TryParse(s.Substring(i + 1, 4), System.Globalization.NumberStyles.HexNumber, null, out code))
                                {
                                    sb.Append((char)code);
                                    i += 4;
                                }
                            }
                            break;
                        default: sb.Append(next); break;
                    }
                }
                else
                {
                    sb.Append(c);
                }
            }
            return sb.ToString();
        }

        private static void ResetFolderIconSafe(string folderPath)
        {
            if (string.IsNullOrWhiteSpace(folderPath) || !Directory.Exists(folderPath))
                return;

            string iniPath = System.IO.Path.Combine(folderPath, "desktop.ini");
            if (File.Exists(iniPath))
            {
                SetFileAttributesW(iniPath, FILE_ATTRIBUTE_NORMAL);
                WritePrivateProfileStringW(".ShellClassInfo", "IconResource", null, iniPath);
                WritePrivateProfileStringW(".ShellClassInfo", "IconFile", null, iniPath);
                WritePrivateProfileStringW(".ShellClassInfo", "IconIndex", null, iniPath);
                WritePrivateProfileStringW(".ShellClassInfo", "ConfirmFileOp", null, iniPath);
                WritePrivateProfileStringW(null, null, null, iniPath);

                bool hasOtherKeys = false;
                var secNames = new char[4096];
                uint secLen = GetPrivateProfileSectionNamesW(secNames, (uint)secNames.Length, iniPath);
                int idx = 0;
                while (idx < (int)secLen && secNames[idx] != '\0')
                {
                    int end = Array.IndexOf(secNames, '\0', idx);
                    if (end <= idx) break;
                    string sec = new string(secNames, idx, end - idx);
                    var kvBuf = new char[4096];
                    if (GetPrivateProfileSectionW(sec, kvBuf, (uint)kvBuf.Length, iniPath) > 0 && kvBuf[0] != '\0')
                    {
                        hasOtherKeys = true;
                        break;
                    }
                    idx = end + 1;
                }

                if (hasOtherKeys)
                {
                    SetFileAttributesW(iniPath, FILE_ATTRIBUTE_HIDDEN | FILE_ATTRIBUTE_SYSTEM);
                }
                else
                {
                    try { File.Delete(iniPath); } catch { }
                    PathUnmakeSystemFolderW(folderPath);
                }
            }
            else
            {
                PathUnmakeSystemFolderW(folderPath);
            }

            SHChangeNotify(SHCNE_ATTRIBUTES, SHCNF_PATHW | SHCNF_FLUSHNOWAIT, folderPath, null);
            SHChangeNotify(SHCNE_UPDATEITEM, SHCNF_PATHW | SHCNF_FLUSH, folderPath, null);
        }

        private static void ResetAllTrackedFolders(string installDir)
        {
            try
            {
                string cfgPath = System.IO.Path.Combine(installDir, "config.json");
                if (!File.Exists(cfgPath)) return;
                string json = File.ReadAllText(cfgPath, Encoding.UTF8);
                var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                foreach (Match m in Regex.Matches(json, "\"path\"\\s*:\\s*\"((?:[^\"\\\\]|\\\\.)*)\""))
                {
                    string folderPath = UnescapeJsonString(m.Groups[1].Value);
                    if (!string.IsNullOrWhiteSpace(folderPath) && seen.Add(folderPath))
                    {
                        try { ResetFolderIconSafe(folderPath); } catch { }
                    }
                }
            }
            catch { }
        }

        private static void SafeDeleteDir(string path)
        {
            if (!Directory.Exists(path)) return;
            try { Directory.Delete(path, true); }
            catch
            {
                try
                {
                    foreach (string f in Directory.GetFiles(path, "*", SearchOption.AllDirectories))
                    {
                        try { File.SetAttributes(f, FileAttributes.Normal); File.Delete(f); } catch { }
                    }
                    Directory.Delete(path, true);
                }
                catch { }
            }
        }

        public bool RunUninstall(string installDir, bool restartExplorer, bool keepColors, Action<int> onProgress, Action<string> onStatus)
        {
            Action<int, string> report = (pct, msg) =>
            {
                if (onProgress != null) onProgress(pct);
                if (onStatus != null) onStatus(msg);
            };

            try
            {
                report(12, "Stopping background watcher...");
                StopRunningComponents();

                if (!keepColors)
                {
                    report(25, "Resetting all colored folders back to default...");
                    ResetAllTrackedFolders(installDir);
                }

                report(38, "Removing startup and Classic right-click menu...");
                try
                {
                    using (var k = Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\Windows\CurrentVersion\Run", true))
                        if (k != null) k.DeleteValue("FluentFolderIconsWatcher", false);
                }
                catch { }
                try { Registry.CurrentUser.DeleteSubKeyTree(@"Software\Classes\Directory\shell\FluentFolderColor", false); } catch { }
                try { Registry.CurrentUser.DeleteSubKeyTree(@"Software\Classes\Directory\Background\shell\FluentFolderColor", false); } catch { }

                report(60, "Removing Windows 11 Modern right-click menu...");
                string dummy;
                RunHidden("powershell.exe",
                    "-NoProfile -ExecutionPolicy Bypass -Command \"Get-AppxPackage -Name 'FluentDynamicFolderIcons.ShellExt' -ErrorAction SilentlyContinue | Remove-AppxPackage -ErrorAction SilentlyContinue\"",
                    Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), 20000, out dummy);

                if (restartExplorer)
                {
                    report(72, "Restarting File Explorer to clear shell cache...");
                    try
                    {
                        foreach (var exp in Process.GetProcessesByName("explorer"))
                        {
                            try { exp.Kill(); exp.WaitForExit(3000); } catch { }
                        }
                        Thread.Sleep(500);
                    }
                    catch { }
                }

                report(84, keepColors ? "Removing app files (retaining folder icons)..." : "Removing all installed files...");
                try { Registry.CurrentUser.DeleteSubKeyTree(@"Software\Microsoft\Windows\CurrentVersion\Uninstall\FluentDynamicFolderIcons", false); } catch { }

                if (!string.IsNullOrEmpty(installDir) && Directory.Exists(installDir) &&
                    File.Exists(System.IO.Path.Combine(installDir, "engine", "compositor.py")) &&
                    File.Exists(System.IO.Path.Combine(installDir, "runtime", "pythonw.exe")))
                {
                    if (keepColors)
                    {
                        // Keep ONLY icons\, cache\, and config.json so all custom folder colors stay intact
                        SafeDeleteDir(System.IO.Path.Combine(installDir, "engine"));
                        SafeDeleteDir(System.IO.Path.Combine(installDir, "runtime"));
                        SafeDeleteDir(System.IO.Path.Combine(installDir, "assets"));
                        SafeDeleteDir(System.IO.Path.Combine(installDir, "shell_ext"));
                        SafeDeleteDir(System.IO.Path.Combine(installDir, "previews"));
                        foreach (string fname in new[] { "README.md", "watcher.log", "diagnostics.jsonl", "Uninstall.exe" })
                        {
                            string fp = System.IO.Path.Combine(installDir, fname);
                            try { if (File.Exists(fp)) { File.SetAttributes(fp, FileAttributes.Normal); File.Delete(fp); } } catch { }
                        }
                    }
                    else
                    {
                        SafeDeleteDir(installDir);
                    }
                }

                if (restartExplorer)
                {
                    try
                    {
                        if (Process.GetProcessesByName("explorer").Length == 0)
                            Process.Start("explorer.exe");
                    }
                    catch { }
                }

                report(100, keepColors ? "Uninstalled cleanly (folder colors retained)." : "Uninstalled cleanly (all folder colors reset).");
                return true;
            }
            catch
            {
                return false;
            }
        }
    }

    public class SetupWindow : Window
    {
        private readonly SetupOptions _opts;
        private readonly bool _dark;
        private readonly SolidColorBrush _bgTint;
        private readonly SolidColorBrush _cardBg;
        private readonly SolidColorBrush _borderBrush;
        private readonly SolidColorBrush _textPrimary;
        private readonly SolidColorBrush _textSecondary;
        private readonly SolidColorBrush _accentBrush;

        private TextBox _pathBox;
        private CheckBox _cbModern;
        private CheckBox _cbClassic;
        private CheckBox _cbStartup;
        private ProgressBar _progress;
        private TextBlock _statusText;
        private Button _installBtn;
        private Button _uninstallBtn;
        private Button _closeBtn;
        private bool _busy = false;
        private bool _finished = false;

        public SetupWindow(SetupOptions opts)
        {
            _opts = opts;
            _dark = Win11Theme.IsDarkMode();
            _bgTint = new SolidColorBrush(_dark ? Color.FromArgb(0xB8, 0x18, 0x18, 0x1A) : Color.FromArgb(0xCC, 0xF5, 0xF5, 0xF8));
            _cardBg = new SolidColorBrush(_dark ? Color.FromArgb(0x78, 0x2A, 0x2A, 0x2E) : Color.FromArgb(0xDD, 0xFF, 0xFF, 0xFF));
            _borderBrush = new SolidColorBrush(_dark ? Color.FromArgb(0x2A, 0xFF, 0xFF, 0xFF) : Color.FromArgb(0x22, 0x00, 0x00, 0x00));
            _textPrimary = new SolidColorBrush(_dark ? Color.FromRgb(0xF5, 0xF5, 0xF7) : Color.FromRgb(0x18, 0x18, 0x1B));
            _textSecondary = new SolidColorBrush(_dark ? Color.FromRgb(0xAE, 0xAE, 0xB6) : Color.FromRgb(0x5B, 0x5B, 0x66));
            _accentBrush = new SolidColorBrush(Color.FromRgb(0xA5, 0x69, 0xD7));

            Title = "Folder Color Setup";
            Width = 500;
            SizeToContent = SizeToContent.Height;
            ResizeMode = ResizeMode.NoResize;
            WindowStyle = WindowStyle.SingleBorderWindow;
            WindowStartupLocation = WindowStartupLocation.CenterScreen;
            Background = Brushes.Transparent;
            FontFamily = new FontFamily("Segoe UI Variable Text, Segoe UI");
            UseLayoutRounding = true;

            var chrome = new WindowChrome
            {
                CaptionHeight = 0,
                GlassFrameThickness = new Thickness(-1),
                CornerRadius = new CornerRadius(10),
                ResizeBorderThickness = new Thickness(0),
                UseAeroCaptionButtons = false
            };
            WindowChrome.SetWindowChrome(this, chrome);

            BuildUi();
            SourceInitialized += (s, e) => Win11Theme.ApplyBackdrop(this, _dark);
        }

        private Canvas BuildFluentFolderBadge()
        {
            var c = new Canvas { Width = 44, Height = 35 };
            double sx = 44.0 / 100.0, sy = 35.0 / 79.0;
            c.Children.Add(new System.Windows.Shapes.Path
            {
                Data = Geometry.Parse("M 6,0 L 34,0 C 39,0 41,10 47,10 L 94,10 C 97.5,10 100,12.5 100,16 L 100,73 C 100,76.5 97.5,79 94,79 L 6,79 C 2.5,79 0,76.5 0,73 L 0,6 C 0,2.5 2.5,0 6,0 Z"),
                Fill = new SolidColorBrush(Color.FromRgb(0x86, 0x58, 0xC4)),
                RenderTransform = new ScaleTransform(sx, sy)
            });
            c.Children.Add(new System.Windows.Shapes.Path
            {
                Data = Geometry.Parse("M 6,18 L 36,18 C 41,18 43,12 48,12 L 94,12 C 97.5,12 100,14.5 100,18 L 100,73 C 100,76.5 97.5,79 94,79 L 6,79 C 2.5,79 0,76.5 0,73 L 0,24 C 0,20.5 2.5,18 6,18 Z"),
                Fill = new LinearGradientBrush(Color.FromRgb(0xBD, 0x7A, 0xE4), Color.FromRgb(0x8C, 0x54, 0xCC), 90),
                RenderTransform = new ScaleTransform(sx, sy)
            });
            return c;
        }

        private void BuildUi()
        {
            var root = new Border { Background = _bgTint, Padding = new Thickness(22, 18, 22, 20) };
            var stack = new StackPanel();

            // Header (draggable)
            var hdr = new DockPanel { Margin = new Thickness(0, 0, 0, 16), Background = Brushes.Transparent };
            hdr.MouseLeftButtonDown += (s, e) => { if (e.ButtonState == MouseButtonState.Pressed) DragMove(); };

            var xBtn = MakeBtn("\u2715", false, () => { if (!_busy) Close(); });
            xBtn.Width = 28;
            xBtn.Height = 28;
            xBtn.FontSize = 11;
            DockPanel.SetDock(xBtn, Dock.Right);
            hdr.Children.Add(xBtn);

            var badge = BuildFluentFolderBadge();
            badge.Margin = new Thickness(0, 0, 14, 0);
            DockPanel.SetDock(badge, Dock.Left);
            hdr.Children.Add(badge);

            var titleStack = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
            titleStack.Children.Add(new TextBlock
            {
                Text = "Folder Color",
                Foreground = _textPrimary,
                FontSize = 18,
                FontWeight = FontWeights.SemiBold
            });
            titleStack.Children.Add(new TextBlock
            {
                Text = "Version " + SetupEngine.AppVersion + "  \u2022  Standalone Installer (No Python required)",
                Foreground = _textSecondary,
                FontSize = 11.5,
                Margin = new Thickness(0, 2, 0, 0)
            });
            hdr.Children.Add(titleStack);
            stack.Children.Add(hdr);

            // Install Path Card
            var locCard = MakeCard();
            var locStack = new StackPanel();
            locStack.Children.Add(new TextBlock
            {
                Text = "Install location",
                Foreground = _textPrimary,
                FontSize = 12,
                FontWeight = FontWeights.SemiBold,
                Margin = new Thickness(0, 0, 0, 6)
            });
            var pathGrid = new Grid();
            pathGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            pathGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(8) });
            pathGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

            _pathBox = new TextBox
            {
                Text = _opts.InstallDir,
                Background = new SolidColorBrush(_dark ? Color.FromArgb(0x60, 0x12, 0x12, 0x14) : Colors.White),
                Foreground = _textPrimary,
                BorderBrush = _borderBrush,
                BorderThickness = new Thickness(1),
                Padding = new Thickness(8, 5, 8, 5),
                FontSize = 12,
                VerticalContentAlignment = VerticalAlignment.Center
            };
            Grid.SetColumn(_pathBox, 0);
            pathGrid.Children.Add(_pathBox);

            var browseBtn = MakeBtn("Browse...", false, () =>
            {
                using (var dlg = new System.Windows.Forms.FolderBrowserDialog())
                {
                    dlg.Description = "Choose installation folder";
                    dlg.SelectedPath = _pathBox.Text;
                    if (dlg.ShowDialog() == System.Windows.Forms.DialogResult.OK)
                    {
                        string sel = dlg.SelectedPath;
                        if (!sel.EndsWith("FolderColor", StringComparison.OrdinalIgnoreCase))
                            sel = System.IO.Path.Combine(sel, "FolderColor");
                        _pathBox.Text = sel;
                    }
                }
            });
            browseBtn.Height = 30;
            browseBtn.Padding = new Thickness(12, 0, 12, 0);
            Grid.SetColumn(browseBtn, 2);
            pathGrid.Children.Add(browseBtn);
            locStack.Children.Add(pathGrid);
            locCard.Child = locStack;
            stack.Children.Add(locCard);

            // Options Card
            var optCard = MakeCard();
            var optStack = new StackPanel();
            optStack.Children.Add(new TextBlock
            {
                Text = "Features to install",
                Foreground = _textPrimary,
                FontSize = 12,
                FontWeight = FontWeights.SemiBold,
                Margin = new Thickness(0, 0, 0, 8)
            });

            bool isWin11 = SetupOptions.IsWindows11();
            _cbModern = MakeCheck(
                isWin11
                    ? "Windows 11 Modern Right-Click Menu (appears directly on right-click)"
                    : "Windows 11 Modern Right-Click Menu (Requires Windows 11)",
                _opts.InstallModern && isWin11,
                isWin11);
            _cbClassic = MakeCheck("Classic Right-Click Menu (Windows 10 & Shift + Right-Click)", _opts.InstallClassic, true);
            _cbStartup = MakeCheck("Start Dynamic Thumbnail Watcher at login (optional \u2014 auto-starts on demand)", _opts.EnableStartup, true);

            optStack.Children.Add(_cbModern);
            optStack.Children.Add(_cbClassic);
            optStack.Children.Add(_cbStartup);
            optCard.Child = optStack;
            stack.Children.Add(optCard);

            // Progress + Status
            _statusText = new TextBlock
            {
                Text = "Ready to install. Includes 15 Fluent colors, 9-level Glass picker & live file thumbnails.",
                Foreground = _textSecondary,
                FontSize = 11.5,
                TextWrapping = TextWrapping.Wrap,
                Margin = new Thickness(2, 4, 2, 8)
            };
            stack.Children.Add(_statusText);

            _progress = new ProgressBar
            {
                Height = 6,
                Minimum = 0,
                Maximum = 100,
                Value = 0,
                Foreground = _accentBrush,
                Background = _borderBrush,
                BorderThickness = new Thickness(0),
                Margin = new Thickness(0, 0, 0, 16)
            };
            stack.Children.Add(_progress);

            // Bottom Action Bar
            bool alreadyInstalled = !string.IsNullOrEmpty(SetupOptions.DetectExistingInstallDir());
            var btnRow = new DockPanel();

            _installBtn = MakeBtn(alreadyInstalled ? "Update / Repair" : "Install", true, StartInstall);
            _installBtn.Height = 36;
            _installBtn.MinWidth = 132;
            _installBtn.Padding = new Thickness(18, 0, 18, 0);
            DockPanel.SetDock(_installBtn, Dock.Right);
            btnRow.Children.Add(_installBtn);

            _closeBtn = MakeBtn("Cancel", false, () => { if (!_busy) Close(); });
            _closeBtn.Height = 36;
            _closeBtn.MinWidth = 84;
            _closeBtn.Margin = new Thickness(0, 0, 8, 0);
            DockPanel.SetDock(_closeBtn, Dock.Right);
            btnRow.Children.Add(_closeBtn);

            if (alreadyInstalled)
            {
                _uninstallBtn = MakeBtn("Uninstall", false, StartUninstall);
                _uninstallBtn.Height = 36;
                _uninstallBtn.MinWidth = 92;
                DockPanel.SetDock(_uninstallBtn, Dock.Left);
                btnRow.Children.Add(_uninstallBtn);
            }

            stack.Children.Add(btnRow);
            root.Child = stack;
            Content = root;
        }

        private Border MakeCard()
        {
            return new Border
            {
                Background = _cardBg,
                BorderBrush = _borderBrush,
                BorderThickness = new Thickness(1),
                CornerRadius = new CornerRadius(8),
                Padding = new Thickness(12, 10, 12, 10),
                Margin = new Thickness(0, 0, 0, 10)
            };
        }

        private CheckBox MakeCheck(string text, bool isChecked, bool enabled)
        {
            return new CheckBox
            {
                Content = new TextBlock { Text = text, Foreground = enabled ? _textPrimary : _textSecondary, FontSize = 11.8, TextWrapping = TextWrapping.Wrap },
                IsChecked = isChecked,
                IsEnabled = enabled,
                Margin = new Thickness(0, 0, 0, 6),
                VerticalContentAlignment = VerticalAlignment.Center
            };
        }

        private Button MakeBtn(string text, bool primary, Action onClick)
        {
            var bg = primary ? _accentBrush : _cardBg;
            var fg = primary ? Brushes.White : _textPrimary;
            var btn = new Button
            {
                Content = text,
                Background = bg,
                Foreground = fg,
                BorderBrush = _borderBrush,
                BorderThickness = new Thickness(primary ? 0 : 1),
                FontSize = 12.5,
                FontWeight = FontWeights.SemiBold,
                Cursor = Cursors.Hand
            };
            var tpl = new ControlTemplate(typeof(Button));
            var b = new FrameworkElementFactory(typeof(Border));
            b.SetValue(Border.CornerRadiusProperty, new CornerRadius(6));
            b.SetBinding(Border.BackgroundProperty, new System.Windows.Data.Binding("Background") { RelativeSource = System.Windows.Data.RelativeSource.TemplatedParent });
            b.SetBinding(Border.BorderBrushProperty, new System.Windows.Data.Binding("BorderBrush") { RelativeSource = System.Windows.Data.RelativeSource.TemplatedParent });
            b.SetBinding(Border.BorderThicknessProperty, new System.Windows.Data.Binding("BorderThickness") { RelativeSource = System.Windows.Data.RelativeSource.TemplatedParent });
            b.SetBinding(Border.PaddingProperty, new System.Windows.Data.Binding("Padding") { RelativeSource = System.Windows.Data.RelativeSource.TemplatedParent });
            var cp = new FrameworkElementFactory(typeof(ContentPresenter));
            cp.SetValue(ContentPresenter.HorizontalAlignmentProperty, HorizontalAlignment.Center);
            cp.SetValue(ContentPresenter.VerticalAlignmentProperty, VerticalAlignment.Center);
            b.AppendChild(cp);
            tpl.VisualTree = b;
            btn.Template = tpl;
            btn.Click += (s, e) => onClick();
            return btn;
        }

        private void SetControlsEnabled(bool enabled)
        {
            _pathBox.IsEnabled = enabled;
            _cbModern.IsEnabled = enabled && SetupOptions.IsWindows11();
            _cbClassic.IsEnabled = enabled;
            _cbStartup.IsEnabled = enabled;
            _installBtn.IsEnabled = enabled;
            _closeBtn.IsEnabled = enabled;
            if (_uninstallBtn != null) _uninstallBtn.IsEnabled = enabled;
        }

        private void StartInstall()
        {
            if (_finished) { Close(); return; }
            if (_busy) return;
            _busy = true;
            SetControlsEnabled(false);

            _opts.InstallDir = _pathBox.Text.Trim();
            _opts.InstallModern = (_cbModern.IsChecked == true);
            _opts.InstallClassic = (_cbClassic.IsChecked == true);
            _opts.EnableStartup = (_cbStartup.IsChecked == true);

            Task.Run(() =>
            {
                var eng = new SetupEngine();
                string err;
                bool ok = eng.RunInstall(
                    _opts,
                    pct => Dispatcher.BeginInvoke((Action)(() => _progress.Value = pct)),
                    msg => Dispatcher.BeginInvoke((Action)(() => _statusText.Text = msg)),
                    out err);

                Dispatcher.BeginInvoke((Action)(() =>
                {
                    _busy = false;
                    if (ok)
                    {
                        _finished = true;
                        _progress.Value = 100;
                        _statusText.Foreground = new SolidColorBrush(Color.FromRgb(0x6C, 0xD9, 0x84));
                        _statusText.Text = "\u2713 Installed successfully! Right-click any folder to see 'Folder Color'.";
                        _installBtn.Content = "Finish";
                        _installBtn.IsEnabled = true;
                        _closeBtn.Visibility = Visibility.Collapsed;
                        if (_uninstallBtn != null) _uninstallBtn.Visibility = Visibility.Collapsed;
                    }
                    else
                    {
                        SetControlsEnabled(true);
                        _statusText.Foreground = new SolidColorBrush(Color.FromRgb(0xF8, 0x71, 0x71));
                        _statusText.Text = err ?? "Installation failed.";
                    }
                }));
            });
        }

        private bool ShowUninstallChoiceDialog(out bool keepColors)
        {
            keepColors = true;
            bool confirmed = false;
            bool chosenKeep = true;

            var dlg = new Window
            {
                Title = "Uninstall Folder Color",
                Width = 468,
                SizeToContent = SizeToContent.Height,
                ResizeMode = ResizeMode.NoResize,
                WindowStyle = WindowStyle.SingleBorderWindow,
                WindowStartupLocation = WindowStartupLocation.CenterOwner,
                Owner = this,
                Background = Brushes.Transparent,
                FontFamily = FontFamily,
                UseLayoutRounding = true
            };
            WindowChrome.SetWindowChrome(dlg, new WindowChrome
            {
                CaptionHeight = 0,
                GlassFrameThickness = new Thickness(-1),
                CornerRadius = new CornerRadius(10),
                ResizeBorderThickness = new Thickness(0),
                UseAeroCaptionButtons = false
            });
            dlg.SourceInitialized += (s, e) => Win11Theme.ApplyBackdrop(dlg, _dark);

            var root = new Border { Background = _bgTint, Padding = new Thickness(20, 18, 20, 18) };
            var stack = new StackPanel();

            var hdr = new DockPanel { Margin = new Thickness(0, 0, 0, 14), Background = Brushes.Transparent };
            hdr.MouseLeftButtonDown += (s, e) => { if (e.ButtonState == MouseButtonState.Pressed) dlg.DragMove(); };

            var xBtn = MakeBtn("\u2715", false, () => { confirmed = false; dlg.Close(); });
            xBtn.Width = 28; xBtn.Height = 28; xBtn.FontSize = 11;
            DockPanel.SetDock(xBtn, Dock.Right);
            hdr.Children.Add(xBtn);

            var titleStack = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
            titleStack.Children.Add(new TextBlock { Text = "Uninstall Folder Color", Foreground = _textPrimary, FontSize = 16, FontWeight = FontWeights.SemiBold });
            titleStack.Children.Add(new TextBlock { Text = "What would you like to do with your colored folders?", Foreground = _textSecondary, FontSize = 11.5, Margin = new Thickness(0, 2, 0, 0) });
            hdr.Children.Add(titleStack);
            stack.Children.Add(hdr);

            var rbKeep = new RadioButton { GroupName = "SetupUninstallColors", IsChecked = true, VerticalContentAlignment = VerticalAlignment.Center };
            var rbReset = new RadioButton { GroupName = "SetupUninstallColors", IsChecked = false, VerticalContentAlignment = VerticalAlignment.Center };

            Border cardKeep = null, cardReset = null;
            Action refreshBorders = () =>
            {
                bool k = (rbKeep.IsChecked == true);
                chosenKeep = k;
                if (cardKeep != null) { cardKeep.BorderBrush = k ? _accentBrush : _borderBrush; cardKeep.BorderThickness = new Thickness(k ? 1.5 : 1); }
                if (cardReset != null) { cardReset.BorderBrush = !k ? _accentBrush : _borderBrush; cardReset.BorderThickness = new Thickness(!k ? 1.5 : 1); }
            };

            Func<RadioButton, string, string, Border> makeOptCard = (rb, title, desc) =>
            {
                var sp = new StackPanel();
                rb.Content = new TextBlock { Text = title, Foreground = _textPrimary, FontSize = 12.6, FontWeight = FontWeights.SemiBold, TextWrapping = TextWrapping.Wrap };
                sp.Children.Add(rb);
                sp.Children.Add(new TextBlock { Text = desc, Foreground = _textSecondary, FontSize = 11.3, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(22, 4, 4, 0) });
                var bd = new Border { Background = _cardBg, BorderBrush = _borderBrush, BorderThickness = new Thickness(1), CornerRadius = new CornerRadius(8), Padding = new Thickness(12, 10, 12, 10), Margin = new Thickness(0, 0, 0, 10), Cursor = Cursors.Hand, Child = sp };
                bd.MouseLeftButtonUp += (s, e) => { rb.IsChecked = true; refreshBorders(); };
                rb.Checked += (s, e) => refreshBorders();
                return bd;
            };

            cardKeep = makeOptCard(rbKeep, "Retain all folder colors while uninstalling", "Keep all custom colors, thumbnails, and glass folder icons after Folder Color is removed. All app files and right-click menus are uninstalled.");
            cardReset = makeOptCard(rbReset, "Don't retain folder colors (reset all folders to default)", "Restore every colored folder back to the original Windows yellow folder icon and completely remove all icon files and app data.");
            stack.Children.Add(cardKeep);
            stack.Children.Add(cardReset);
            refreshBorders();

            var row = new DockPanel { Margin = new Thickness(0, 6, 0, 0) };
            var goBtn = MakeBtn("Uninstall", true, () => { confirmed = true; chosenKeep = (rbKeep.IsChecked == true); dlg.Close(); });
            goBtn.Height = 34; goBtn.MinWidth = 112; goBtn.Padding = new Thickness(16, 0, 16, 0);
            DockPanel.SetDock(goBtn, Dock.Right);
            row.Children.Add(goBtn);

            var cBtn = MakeBtn("Cancel", false, () => { confirmed = false; dlg.Close(); });
            cBtn.Height = 34; cBtn.MinWidth = 84; cBtn.Margin = new Thickness(0, 0, 8, 0);
            DockPanel.SetDock(cBtn, Dock.Right);
            row.Children.Add(cBtn);

            stack.Children.Add(row);
            root.Child = stack;
            dlg.Content = root;
            dlg.ShowDialog();

            keepColors = chosenKeep;
            return confirmed;
        }

        private void StartUninstall()
        {
            if (_busy) return;
            bool keepColors;
            if (!ShowUninstallChoiceDialog(out keepColors)) return;

            _busy = true;
            SetControlsEnabled(false);
            string dir = _pathBox.Text.Trim();

            Task.Run(() =>
            {
                var eng = new SetupEngine();
                bool ok = eng.RunUninstall(
                    dir,
                    _opts.RestartExplorer,
                    keepColors,
                    pct => Dispatcher.BeginInvoke((Action)(() => _progress.Value = pct)),
                    msg => Dispatcher.BeginInvoke((Action)(() => _statusText.Text = msg)));

                Dispatcher.BeginInvoke((Action)(() =>
                {
                    _busy = false;
                    if (ok)
                    {
                        _finished = true;
                        _progress.Value = 100;
                        _statusText.Foreground = new SolidColorBrush(Color.FromRgb(0x6C, 0xD9, 0x84));
                        _statusText.Text = keepColors
                            ? "\u2713 Folder Color uninstalled cleanly. Your folder colors have been retained."
                            : "\u2713 Folder Color uninstalled cleanly and all folder colors were reset to default.";
                        _installBtn.Content = "Finish";
                        _installBtn.IsEnabled = true;
                        _closeBtn.Visibility = Visibility.Collapsed;
                        if (_uninstallBtn != null) _uninstallBtn.Visibility = Visibility.Collapsed;
                    }
                    else
                    {
                        SetControlsEnabled(true);
                        _statusText.Text = "Uninstall encountered an issue.";
                    }
                }));
            });
        }
    }
}
