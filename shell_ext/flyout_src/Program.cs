// Folder Color v2.1.0.0 — Production Entry Point
// Multicore JIT enabled on line 1 of Main() before touching WPF.
// Supports:
//   --prewarm               : Hidden single-instance Named Pipe host (hover pre-warm -> <10ms summon, 15s idle exit)
//   --pos X Y <folders...>  : Direct summon (forwards to running warm host if active, else hosts & displays immediately)
//   --settings / (no args)  : Opens Control Center (Store & Standalone)
//   --startup-watcher       : Silent MSIX StartupTask watcher bootstrap
//   --run-unit-tests        : Pure FlyoutReducer unit tests (zero UI)

using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Windows;

namespace FolderColor.Flyout.V1
{
    public static class Program
    {
        [STAThread]
        public static int Main(string[] args)
        {
            // 1. Enable .NET Multicore JIT BEFORE touching any WPF or UI assemblies
            string localData = Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                "FolderColorData");
            PrewarmHost.EnableMulticoreJit(Path.Combine(localData, "jit_cache"));

            bool prewarmMode = false;
            bool forceSettings = false;
            bool startupWatcher = false;
            bool runUnitTests = false;
            string labSuffix = "";
            bool? overrideDark = null;
            int? anchorX = null, anchorY = null;
            var folders = new List<string>();

            if (args != null)
            {
                for (int i = 0; i < args.Length; i++)
                {
                    string a = args[i];
                    if (string.Equals(a, "--prewarm", StringComparison.OrdinalIgnoreCase))
                        prewarmMode = true;
                    else if (string.Equals(a, "--settings", StringComparison.OrdinalIgnoreCase))
                        forceSettings = true;
                    else if (string.Equals(a, "--startup-watcher", StringComparison.OrdinalIgnoreCase))
                        startupWatcher = true;
                    else if (string.Equals(a, "--run-unit-tests", StringComparison.OrdinalIgnoreCase))
                        runUnitTests = true;
                    else if (string.Equals(a, "--lab-suffix", StringComparison.OrdinalIgnoreCase) && i + 1 < args.Length)
                        labSuffix = args[++i];
                    else if (string.Equals(a, "--theme", StringComparison.OrdinalIgnoreCase) && i + 1 < args.Length)
                    {
                        string t = args[++i];
                        if (string.Equals(t, "dark", StringComparison.OrdinalIgnoreCase)) overrideDark = true;
                        else if (string.Equals(t, "light", StringComparison.OrdinalIgnoreCase)) overrideDark = false;
                    }
                    else if (string.Equals(a, "--pos", StringComparison.OrdinalIgnoreCase) && i + 2 < args.Length)
                    {
                        int x, y;
                        if (int.TryParse(args[i + 1], out x) && int.TryParse(args[i + 2], out y))
                        {
                            anchorX = x; anchorY = y;
                        }
                        i += 2;
                    }
                    else if (!a.StartsWith("--"))
                    {
                        string cand = a.Trim().Trim('"');
                        if (Directory.Exists(cand))
                            folders.Add(Path.GetFullPath(cand));
                    }
                }
            }

            if (runUnitTests)
                return RunReducerUnitTests();

            if (startupWatcher)
            {
                RunStartupWatcherSilent();
                return 0;
            }

            if (forceSettings || (!prewarmMode && folders.Count == 0 && string.IsNullOrEmpty(labSuffix)))
            {
                var ccApp = new Application();
                ccApp.ShutdownMode = ShutdownMode.OnMainWindowClose;
                ccApp.Run(new ControlCenterWindow());
                return 0;
            }

            string pkgRoot = StoreRuntimeStager.FindPackageRoot();
            bool fromWindowsApps = StoreRuntimeStager.IsWindowsAppsPath(pkgRoot);
            bool hasStagedMarker = File.Exists(Path.Combine(pkgRoot, ".staged_pkg"));
            bool isStore = fromWindowsApps || hasStagedMarker;
            string dataDir = StoreRuntimeStager.GetDataDir(pkgRoot);
            string execRoot = fromWindowsApps ? dataDir : pkgRoot;

            var host = new PrewarmHost(labSuffix);
            if (!host.TryAcquireSingleInstance())
            {
                if (!prewarmMode)
                {
                    string json = BuildSummonJson(anchorX, anchorY, folders);
                    string reply;
                    PrewarmHost.TrySendToExisting(labSuffix, json, 600, out reply);
                }
                return 0;
            }

            var staging = new LiveAtomicStagingService(pkgRoot, dataDir);
            var services = new FlyoutServices
            {
                Clock = new LiveClockService(),
                Theme = new LiveThemeService(overrideDark),
                Config = new LiveConfigService(dataDir),
                Staging = staging,
                Worker = new LiveWorkerService(execRoot, isStore, staging),
                PkgRoot = pkgRoot,
                ExecRoot = execRoot,
                DataDir = dataDir,
                IsStorePackage = isStore
            };

            try
            {
                var app = new Application();
                app.ShutdownMode = ShutdownMode.OnExplicitShutdown;

                var win = new FlyoutWindowV1(services, !string.IsNullOrEmpty(labSuffix));
                if (prewarmMode)
                {
                    win.WarmUpHidden();
                    host.StartListening(win.HandlePipeJsonAsync);
                }
                else
                {
                    host.StartListening(win.HandlePipeJsonAsync);
                    win.SummonDirect(folders, anchorX, anchorY);
                }

                app.Run();
                return 0;
            }
            finally
            {
                services.Worker.Dispose();
                host.Dispose();
            }
        }

        private static void RunStartupWatcherSilent()
        {
            try
            {
                string pkgRoot = StoreRuntimeStager.FindPackageRoot();
                bool isStore = StoreRuntimeStager.IsWindowsAppsPath(pkgRoot);
                string dataDir = StoreRuntimeStager.GetDataDir(pkgRoot);
                if (isStore) StoreRuntimeStager.EnsureStaged(pkgRoot, dataDir, null);

                string execRoot = isStore ? dataDir : pkgRoot;
                string watcherPy = Path.Combine(execRoot, "engine", "watcher.py");
                string pyw = Path.Combine(execRoot, "runtime", "pythonw.exe");
                if (!File.Exists(pyw)) pyw = "pythonw.exe";

                if (isStore && StoreStartupTask.HasLegacyRunKey())
                {
                    string py = Path.Combine(execRoot, "runtime", "python.exe");
                    string ctxPy = Path.Combine(execRoot, "engine", "context_menu.py");
                    if (File.Exists(py) && File.Exists(ctxPy))
                        UnpackagedLauncher.Run(py, UnpackagedLauncher.Quote(ctxPy) + " startup-off", execRoot, true, true, 10000);
                }

                if (File.Exists(watcherPy) && !NativeWin11.IsWatcherRunning())
                    UnpackagedLauncher.Run(pyw, UnpackagedLauncher.Quote(watcherPy), execRoot, true, false, 5000);
            }
            catch { }
        }

        private static string BuildSummonJson(int? x, int? y, List<string> folders)
        {
            string xy = (x.HasValue && y.HasValue)
                ? string.Format(CultureInfo.InvariantCulture, "\"x\":{0},\"y\":{1},", x.Value, y.Value)
                : "";
            string arr = "[" + string.Join(",", folders.Select(MiniJson.Escape)) + "]";
            return "{\"v\":1,\"id\":\"cli\",\"cmd\":\"summon\"," + xy + "\"folders\":" + arr + "}";
        }

        private sealed class FakeStagedService : IStagingService
        {
            public bool IsStaged { get { return true; } }
            public System.Threading.Tasks.Task<bool> EnsureStagedAsync(System.Threading.CancellationToken ct)
            {
                return System.Threading.Tasks.Task.FromResult(true);
            }
        }

        private sealed class DelayedFakeStdioWorker : IStdioWorkerProcess
        {
            private readonly System.IO.Pipes.AnonymousPipeServerStream _inServer;
            private readonly System.IO.Pipes.AnonymousPipeClientStream _inClient;
            private readonly System.IO.Pipes.AnonymousPipeServerStream _outServer;
            private readonly System.IO.Pipes.AnonymousPipeClientStream _outClient;
            private readonly StreamWriter _stdin;
            private readonly StreamReader _stdout;
            private volatile bool _exited;

            public DelayedFakeStdioWorker(int bootDelayMs)
            {
                _inServer = new System.IO.Pipes.AnonymousPipeServerStream(System.IO.Pipes.PipeDirection.Out);
                _inClient = new System.IO.Pipes.AnonymousPipeClientStream(System.IO.Pipes.PipeDirection.In, _inServer.GetClientHandleAsString());
                _outServer = new System.IO.Pipes.AnonymousPipeServerStream(System.IO.Pipes.PipeDirection.Out);
                _outClient = new System.IO.Pipes.AnonymousPipeClientStream(System.IO.Pipes.PipeDirection.In, _outServer.GetClientHandleAsString());
                _stdin = new StreamWriter(_inServer, new System.Text.UTF8Encoding(false)) { AutoFlush = true };
                _stdout = new StreamReader(_outClient, System.Text.Encoding.UTF8);

                System.Threading.Tasks.Task.Run(() =>
                {
                    try
                    {
                        System.Threading.Thread.Sleep(bootDelayMs);
                        using (var w = new StreamWriter(_outServer, new System.Text.UTF8Encoding(false)) { AutoFlush = true })
                        using (var r = new StreamReader(_inClient, System.Text.Encoding.UTF8))
                        {
                            w.WriteLine("{\"v\":1,\"ready\":true}");
                            string line;
                            while ((line = r.ReadLine()) != null)
                            {
                                if (line.Contains("\"quit\"")) break;
                                w.WriteLine("{\"v\":1,\"ok\":true,\"code\":\"OK\"}");
                            }
                        }
                    }
                    catch { }
                    finally { _exited = true; }
                });
            }

            public StreamWriter StandardInput { get { return _stdin; } }
            public StreamReader StandardOutput { get { return _stdout; } }
            public bool HasExited { get { return _exited; } }
            public bool WaitForExit(int timeoutMs) { return true; }
            public void Kill() { _exited = true; }
            public void Dispose()
            {
                _exited = true;
                try { _stdin.Dispose(); } catch { }
                try { _stdout.Dispose(); } catch { }
                try { _inClient.Dispose(); } catch { }
                try { _outServer.Dispose(); } catch { }
                try { _inServer.Dispose(); } catch { }
                try { _outClient.Dispose(); } catch { }
            }
        }

        private static int RunReducerUnitTests()
        {
            try
            {
                // 1. Reducer core transitions + rapid double-summon
                var s0 = FlyoutState.InitialWarm(darkMode: true, stagingReady: false);
                var r1 = FlyoutReducer.Reduce(s0, new SummonMsg
                {
                    RequestId = "t1", AnchorX = 400, AnchorY = 300, Folders = new[] { @"E:\Demo1" },
                    DarkMode = false, InitialHue = 0.5, InitialSat = 0.8, InitialVal = 0.9,
                    InitialDynamic = true, InitialGlass = true, InitialFrost = 49
                });
                if (r1.State.Phase != HostPhase.Visible || r1.State.DarkMode || r1.State.GlassFrost != 50) return 1;
                if (!r1.Commands.OfType<StartBackgroundStagingCmd>().Any()) return 2;

                // Rapid second summon cleanly updates target folder & emits fresh ACK without duplicate state
                var r1b = FlyoutReducer.Reduce(r1.State, new SummonMsg
                {
                    RequestId = "t2", AnchorX = 520, AnchorY = 340, Folders = new[] { @"E:\Demo2" },
                    DarkMode = true, InitialHue = 0.2, InitialSat = 0.7, InitialVal = 0.8,
                    InitialDynamic = false, InitialGlass = false, InitialFrost = 62
                });
                if (r1b.State.Phase != HostPhase.Visible || r1b.State.TargetFolders[0] != @"E:\Demo2") return 10;
                if (r1b.Commands.OfType<SendSummonAckCmd>().First().RequestId != "t2") return 11;

                var r2 = FlyoutReducer.Reduce(r1.State, new PickPresetColorMsg { Hue = 0.1, Sat = 0.9, Val = 0.95 });
                if (r2.State.GlassEnabled) return 3;

                var r3 = FlyoutReducer.Reduce(r2.State, new ToggleOptionsMenuMsg { Open = true });
                var r4 = FlyoutReducer.Reduce(r3.State, new EscapePressedMsg());
                if (r4.State.Phase != HostPhase.Visible || r4.State.OptionsMenuOpen) return 4;

                var r5 = FlyoutReducer.Reduce(r4.State, new EscapePressedMsg());
                if (r5.State.Phase != HostPhase.WarmHidden) return 5;

                var r6 = FlyoutReducer.Reduce(r5.State, new WarmIdleTimeoutMsg());
                if (r6.State.Phase != HostPhase.Exited) return 6;

                // 2. Early Apply awaits in-flight worker boot (single spawn, zero cold cli.py fallback!)
                int spawns = 0, fallbacks = 0;
                using (var svc = new LiveWorkerService(".", false, new FakeStagedService()))
                {
                    svc.TestWorkerSpawner = () => { System.Threading.Interlocked.Increment(ref spawns); return new DelayedFakeStdioWorker(250); };
                    svc.TestFallbackInvoked = () => { System.Threading.Interlocked.Increment(ref fallbacks); };
                    svc.WarmUpAsync();
                    System.Threading.Thread.Sleep(40); // Apply arrives mid-boot!
                    var rep = svc.ExecuteAsync(1, "apply", new[] { @"E:\Demo" }, "#4F46E5", true, false, 62, System.Threading.CancellationToken.None)
                        .GetAwaiter().GetResult();
                    if (!rep.Ok || spawns != 1 || fallbacks != 0) return 12;
                }

                // 3. Verify Win32 UnpackagedLauncher.StartWithStdioRedirect pipe + handle-list + breakaway flags live
                using (var p = UnpackagedLauncher.StartWithStdioRedirect("cmd.exe", "/c echo STDIO_BREAKAWAY_OK", Environment.CurrentDirectory))
                {
                    if (p == null) return 13;
                    string line = p.StandardOutput.ReadLine();
                    if (line == null || !line.Contains("STDIO_BREAKAWAY_OK")) return 14;
                    p.WaitForExit(3000);
                }

                return 0;
            }
            catch { return 99; }
        }
    }
}
