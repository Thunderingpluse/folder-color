// Standalone Uninstaller for Fluent Dynamic Folder Icons
// Registered in HKCU\...\Uninstall\FluentDynamicFolderIcons so Windows Settings -> Installed Apps works cleanly.

using System;
using System.Diagnostics;
using System.IO;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Threading;
using System.Windows;
using Microsoft.Win32;

[assembly: AssemblyTitle("Folder Color")]
[assembly: AssemblyDescription("Folder Color Uninstaller")]
[assembly: AssemblyProduct("Folder Color")]
[assembly: AssemblyCompany("Folder Color")]
[assembly: AssemblyVersion("1.0.3.0")]
[assembly: AssemblyFileVersion("1.0.3.0")]

namespace FluentFolderIconsUninstall
{
    public class Program
    {
        private const uint EVENT_MODIFY_STATE = 0x0002;
        private const uint SYNCHRONIZE = 0x00100000;

        [DllImport("kernel32.dll", CharSet = CharSet.Unicode)]
        private static extern IntPtr OpenEvent(uint dwDesiredAccess, bool bInheritHandle, string lpName);

        [DllImport("kernel32.dll")]
        private static extern bool SetEvent(IntPtr hEvent);

        [DllImport("kernel32.dll", CharSet = CharSet.Unicode)]
        private static extern IntPtr OpenMutex(uint dwDesiredAccess, bool bInheritHandle, string lpName);

        [DllImport("kernel32.dll")]
        private static extern bool CloseHandle(IntPtr hObject);

        private static bool IsWatcherRunning()
        {
            IntPtr h = OpenMutex(SYNCHRONIZE, false, @"Local\FluentFolderIconsWatcher_v1");
            if (h != IntPtr.Zero) { CloseHandle(h); return true; }
            return false;
        }

        private static void StopWatcher()
        {
            IntPtr ev = OpenEvent(EVENT_MODIFY_STATE, false, @"Local\FluentFolderIconsWatcherStop_v1");
            if (ev != IntPtr.Zero)
            {
                SetEvent(ev);
                CloseHandle(ev);
                for (int i = 0; i < 20 && IsWatcherRunning(); i++)
                    Thread.Sleep(150);
            }
        }

        private static void KillFlyoutProcesses()
        {
            try
            {
                foreach (var p in Process.GetProcessesByName("FluentColorFlyout"))
                {
                    try { p.Kill(); p.WaitForExit(1000); } catch { }
                }
            }
            catch { }
        }

        private static void DeleteRegTree(string subKey)
        {
            try { Registry.CurrentUser.DeleteSubKeyTree(subKey, false); } catch { }
        }

        [STAThread]
        public static int Main(string[] args)
        {
            bool silent = false;
            bool skipRestart = false;
            if (args != null)
            {
                foreach (string a in args)
                {
                    if (string.Equals(a, "--silent", StringComparison.OrdinalIgnoreCase) ||
                        string.Equals(a, "/S", StringComparison.OrdinalIgnoreCase))
                        silent = true;
                    else if (string.Equals(a, "--no-restart", StringComparison.OrdinalIgnoreCase))
                        skipRestart = true;
                }
            }

            if (!silent)
            {
                var res = MessageBox.Show(
                    "Remove Folder Color and both right-click menus from this PC?",
                    "Uninstall Folder Color",
                    MessageBoxButton.YesNo,
                    MessageBoxImage.Question);
                if (res != MessageBoxResult.Yes)
                    return 0;
            }

            string installDir = AppDomain.CurrentDomain.BaseDirectory.TrimEnd('\\', '/');

            // 1. Stop background watcher & flyout
            StopWatcher();
            KillFlyoutProcesses();

            // 2. Remove Startup entry
            try
            {
                using (var k = Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\Windows\CurrentVersion\Run", true))
                {
                    if (k != null) k.DeleteValue("FluentFolderIconsWatcher", false);
                }
            }
            catch { }

            // 3. Remove Classic HKCU right-click menu
            DeleteRegTree(@"Software\Classes\Directory\shell\FluentFolderColor");
            DeleteRegTree(@"Software\Classes\Directory\Background\shell\FluentFolderColor");

            // 4. Remove Windows 11 Modern Sparse MSIX package if present
            try
            {
                var psi = new ProcessStartInfo("powershell.exe",
                    "-NoProfile -ExecutionPolicy Bypass -Command \"Get-AppxPackage -Name 'FluentDynamicFolderIcons.ShellExt' -ErrorAction SilentlyContinue | Remove-AppxPackage -ErrorAction SilentlyContinue\"")
                {
                    UseShellExecute = false,
                    CreateNoWindow = true
                };
                using (var p = Process.Start(psi))
                {
                    if (p != null) p.WaitForExit(15000);
                }
            }
            catch { }

            // 5. Remove Windows Installed Apps registry entry
            DeleteRegTree(@"Software\Microsoft\Windows\CurrentVersion\Uninstall\FluentDynamicFolderIcons");

            // 6. Restart File Explorer so the menu cache is cleared & FluentFolderMenu.dll is unlocked for deletion
            if (!skipRestart)
            {
                try
                {
                    foreach (var exp in Process.GetProcessesByName("explorer"))
                    {
                        try { exp.Kill(); exp.WaitForExit(3000); } catch { }
                    }
                    Thread.Sleep(450);
                }
                catch { }

                try
                {
                    if (Process.GetProcessesByName("explorer").Length == 0)
                        Process.Start("explorer.exe");
                }
                catch { }
            }

            // Show completion message BEFORE scheduling self-delete so Uninstall.exe exits immediately
            // before rmdir runs (prevents leftover Uninstall.exe if user waits >2s to click OK!)
            if (!silent)
            {
                MessageBox.Show(
                    "Folder Color has been removed cleanly.",
                    "Uninstall Complete",
                    MessageBoxButton.OK,
                    MessageBoxImage.Information);
            }

            // 7. Schedule retry-safe self-removal of installDir right as Uninstall.exe exits
            if (Directory.Exists(installDir) &&
                File.Exists(Path.Combine(installDir, "engine", "compositor.py")) &&
                File.Exists(Path.Combine(installDir, "runtime", "pythonw.exe")) &&
                File.Exists(Path.Combine(installDir, "Uninstall.exe")))
            {
                try
                {
                    string safeDir = installDir.Replace("\"", "");
                    string cmd = "/c for /L %i in (1,1,8) do (ping 127.0.0.1 -n 2 >nul & rmdir /s /q \"" + safeDir + "\" 2>nul & if not exist \"" + safeDir + "\" exit /b 0)";
                    Process.Start(new ProcessStartInfo("cmd.exe", cmd)
                    {
                        UseShellExecute = false,
                        CreateNoWindow = true,
                        WorkingDirectory = Path.GetTempPath()
                    });
                }
                catch { }
            }
            return 0;
        }
    }
}
