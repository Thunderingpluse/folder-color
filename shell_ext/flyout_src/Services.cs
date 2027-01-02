// Folder Color v2.4.0.0 — Production Service Interfaces & Live Implementations
// Blood-inspired needs/provide boundaries + single-flight atomic Store staging + MSIX-breakaway warm stdio Python worker.

using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Media;

namespace FolderColor.Flyout.V1
{
    public sealed class FolderSavedStyle
    {
        public double Hue = 243.0 / 360.0;
        public double Sat = 0.69;
        public double Val = 0.90;
        public bool Dynamic = true;
        public bool Glass = false;
        public int Frost = 62;
    }

    public sealed class WorkerReply
    {
        public bool Ok;
        public string Code;
        public string Message;
        public double ElapsedMs;
    }

    public interface IClockService { double NowMs { get; } }
    public interface IThemeService { bool IsDarkMode(); Color GetAccentColor(bool darkMode); }
    public interface IConfigService
    {
        FolderSavedStyle LoadFolderStyle(IReadOnlyList<string> folders);
        List<string> LoadRecentColors(out Dictionary<string, bool> recentGlass);
        List<string> LoadRecentColors(
            out Dictionary<string, bool> recentGlass,
            out Dictionary<string, int> recentFrost,
            out HashSet<string> pinnedColors);
    }
    public interface IStagingService
    {
        bool IsStaged { get; }
        Task<bool> EnsureStagedAsync(CancellationToken ct);
    }
    public interface IWorkerService : IDisposable
    {
        void WarmUpAsync();
        Task<WorkerReply> ExecuteAsync(
            int seq, string verb, IReadOnlyList<string> folders,
            string hexColor, bool dynamic, bool glass, int frost, CancellationToken ct);
        void SaveRecentAsync(string hexColor, bool glass, int frost);
        void PinRecentAsync(string hexColor);
        void RemoveRecentAsync(string hexColor);
        void RunBackgroundPython(string scriptRelPath, string args, bool windowless);
        void Stop();
    }

    public sealed class FlyoutServices
    {
        public IClockService Clock;
        public IThemeService Theme;
        public IConfigService Config;
        public IStagingService Staging;
        public IWorkerService Worker;
        public string PkgRoot;
        public string ExecRoot;
        public string DataDir;
        public bool IsStorePackage;
    }

    // --- Lightweight Order-Independent JSON Parser (shared by Pipe + Config) ---
    public sealed class MiniJson
    {
        private readonly string _s;
        private int _i;
        private MiniJson(string s) { _s = s; }

        public static object Parse(string s)
        {
            if (string.IsNullOrEmpty(s)) return null;
            return new MiniJson(s).ReadValue();
        }

        public static string Escape(string s)
        {
            if (s == null) return "\"\"";
            return "\"" + s
                .Replace("\\", "\\\\")
                .Replace("\"", "\\\"")
                .Replace("\r", "\\r")
                .Replace("\n", "\\n")
                .Replace("\t", "\\t") + "\"";
        }

        private void SkipWs() { while (_i < _s.Length && char.IsWhiteSpace(_s[_i])) _i++; }

        private object ReadValue()
        {
            SkipWs();
            if (_i >= _s.Length) return null;
            char c = _s[_i];
            if (c == '{') return ReadObject();
            if (c == '[') return ReadArray();
            if (c == '"') return ReadString();
            if (c == 't' && _i + 4 <= _s.Length && _s.Substring(_i, 4) == "true") { _i += 4; return true; }
            if (c == 'f' && _i + 5 <= _s.Length && _s.Substring(_i, 5) == "false") { _i += 5; return false; }
            if (c == 'n' && _i + 4 <= _s.Length && _s.Substring(_i, 4) == "null") { _i += 4; return null; }
            return ReadNumber();
        }

        private Dictionary<string, object> ReadObject()
        {
            var d = new Dictionary<string, object>(StringComparer.OrdinalIgnoreCase);
            _i++;
            SkipWs();
            if (_i < _s.Length && _s[_i] == '}') { _i++; return d; }
            while (_i < _s.Length)
            {
                SkipWs();
                string k = ReadString();
                SkipWs();
                if (_i < _s.Length && _s[_i] == ':') _i++;
                object v = ReadValue();
                if (k != null) d[k] = v;
                SkipWs();
                if (_i < _s.Length && _s[_i] == ',') { _i++; continue; }
                if (_i < _s.Length && _s[_i] == '}') { _i++; break; }
                break;
            }
            return d;
        }

        private List<object> ReadArray()
        {
            var list = new List<object>();
            _i++;
            SkipWs();
            if (_i < _s.Length && _s[_i] == ']') { _i++; return list; }
            while (_i < _s.Length)
            {
                list.Add(ReadValue());
                SkipWs();
                if (_i < _s.Length && _s[_i] == ',') { _i++; continue; }
                if (_i < _s.Length && _s[_i] == ']') { _i++; break; }
                break;
            }
            return list;
        }

        private string ReadString()
        {
            if (_i >= _s.Length || _s[_i] != '"') return null;
            _i++;
            var sb = new StringBuilder();
            while (_i < _s.Length)
            {
                char c = _s[_i++];
                if (c == '"') return sb.ToString();
                if (c == '\\' && _i < _s.Length)
                {
                    char e = _s[_i++];
                    if (e == '"' || e == '\\' || e == '/') sb.Append(e);
                    else if (e == 'b') sb.Append('\b');
                    else if (e == 'f') sb.Append('\f');
                    else if (e == 'n') sb.Append('\n');
                    else if (e == 'r') sb.Append('\r');
                    else if (e == 't') sb.Append('\t');
                    else if (e == 'u' && _i + 4 <= _s.Length)
                    {
                        int code;
                        if (int.TryParse(_s.Substring(_i, 4), System.Globalization.NumberStyles.HexNumber, null, out code))
                            sb.Append((char)code);
                        _i += 4;
                    }
                }
                else sb.Append(c);
            }
            return sb.ToString();
        }

        private object ReadNumber()
        {
            int start = _i;
            while (_i < _s.Length && ("-0123456789.eE+".IndexOf(_s[_i]) >= 0)) _i++;
            string tok = _s.Substring(start, _i - start);
            double dv;
            if (double.TryParse(tok, System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out dv))
                return dv;
            return 0.0;
        }
    }

    public sealed class LiveClockService : IClockService
    {
        public double NowMs { get { return Stopwatch.GetTimestamp() * 1000.0 / Stopwatch.Frequency; } }
    }

    public sealed class LiveThemeService : IThemeService
    {
        private readonly bool? _overrideDark;
        public LiveThemeService(bool? overrideDark = null) { _overrideDark = overrideDark; }
        public bool IsDarkMode() { return _overrideDark.HasValue ? _overrideDark.Value : NativeWin11.IsWindowsDarkMode(); }
        public Color GetAccentColor(bool darkMode) { return NativeWin11.GetWindowsAccentColor(darkMode); }
    }

    public sealed class LiveConfigService : IConfigService
    {
        private readonly string _dataDir;

        public LiveConfigService(string dataDir) { _dataDir = dataDir; }

        public List<string> LoadRecentColors(out Dictionary<string, bool> recentGlass)
        {
            Dictionary<string, int> dummyFrost;
            HashSet<string> dummyPinned;
            return LoadRecentColors(out recentGlass, out dummyFrost, out dummyPinned);
        }

        public List<string> LoadRecentColors(
            out Dictionary<string, bool> recentGlass,
            out Dictionary<string, int> recentFrost,
            out HashSet<string> pinnedColors)
        {
            var result = new List<string> { "#4F46E5", "#A569D7", "#7CD088", "#EE700E" };
            recentGlass = new Dictionary<string, bool>(StringComparer.OrdinalIgnoreCase);
            recentFrost = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
            pinnedColors = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            string cfgPath = Path.Combine(_dataDir, "config.json");
            if (!File.Exists(cfgPath)) return result;
            try
            {
                var root = MiniJson.Parse(File.ReadAllText(cfgPath, Encoding.UTF8)) as Dictionary<string, object>;
                if (root == null) return result;

                var pinnedOrder = new List<string>();
                object pcObj;
                if (root.TryGetValue("pinned_colors", out pcObj) && pcObj is List<object>)
                {
                    foreach (object item in (List<object>)pcObj)
                    {
                        string hx = item as string;
                        if (!string.IsNullOrEmpty(hx) && hx.Length == 7 && hx[0] == '#')
                        {
                            string u = hx.ToUpperInvariant();
                            if (pinnedColors.Add(u) && pinnedOrder.Count < 4)
                                pinnedOrder.Add(u);
                        }
                    }
                }

                object rcObj;
                if (root.TryGetValue("recent_colors", out rcObj) && rcObj is List<object>)
                {
                    var unpinned = new List<string>();
                    var seen = new HashSet<string>(pinnedOrder, StringComparer.OrdinalIgnoreCase);
                    foreach (object item in (List<object>)rcObj)
                    {
                        string hx = item as string;
                        if (!string.IsNullOrEmpty(hx) && hx.Length == 7 && hx[0] == '#')
                        {
                            string u = hx.ToUpperInvariant();
                            if (seen.Add(u)) unpinned.Add(u);
                        }
                    }
                    var merged = new List<string>(pinnedOrder);
                    merged.AddRange(unpinned);
                    if (merged.Count > 0) result = merged.Take(8).ToList();
                }
                else if (pinnedOrder.Count > 0)
                {
                    var merged = new List<string>(pinnedOrder);
                    foreach (string d in result)
                        if (!pinnedColors.Contains(d)) merged.Add(d);
                    result = merged.Take(8).ToList();
                }

                object rgObj;
                if (root.TryGetValue("recent_glass", out rgObj) && rgObj is Dictionary<string, object>)
                {
                    foreach (var kv in (Dictionary<string, object>)rgObj)
                        if (kv.Value is bool) recentGlass[kv.Key.ToUpperInvariant()] = (bool)kv.Value;
                }

                object rfObj;
                if (root.TryGetValue("recent_frost", out rfObj) && rfObj is Dictionary<string, object>)
                {
                    foreach (var kv in (Dictionary<string, object>)rfObj)
                        if (kv.Value is double) recentFrost[kv.Key.ToUpperInvariant()] = FrostScale.Snap((int)Math.Round((double)kv.Value));
                }
            }
            catch { }
            return result;
        }

        public FolderSavedStyle LoadFolderStyle(IReadOnlyList<string> folders)
        {
            var style = new FolderSavedStyle();
            if (folders == null || folders.Count == 0) return style;
            string cfgPath = Path.Combine(_dataDir, "config.json");
            if (!File.Exists(cfgPath)) return style;
            try
            {
                var root = MiniJson.Parse(File.ReadAllText(cfgPath, Encoding.UTF8)) as Dictionary<string, object>;
                object foldersObj;
                if (root == null || !root.TryGetValue("folders", out foldersObj) || !(foldersObj is Dictionary<string, object>))
                    return style;

                string target = folders[0];
                var foldersDict = (Dictionary<string, object>)foldersObj;
                Dictionary<string, object> match = null;
                object directObj;
                if (foldersDict.TryGetValue(target, out directObj) && directObj is Dictionary<string, object>)
                    match = (Dictionary<string, object>)directObj;
                else
                {
                    foreach (var kv in foldersDict)
                    {
                        var entry = kv.Value as Dictionary<string, object>;
                        object pObj;
                        if (entry != null && entry.TryGetValue("path", out pObj) &&
                            string.Equals(pObj as string, target, StringComparison.OrdinalIgnoreCase))
                        {
                            match = entry;
                            break;
                        }
                    }
                }

                if (match != null)
                {
                    object v;
                    if (match.TryGetValue("dynamic", out v) && v is bool) style.Dynamic = (bool)v;
                    if (match.TryGetValue("glass", out v) && v is bool) style.Glass = (bool)v;
                    if (match.TryGetValue("glass_blur", out v) && v is double) style.Frost = FrostScale.Snap((int)Math.Round((double)v));
                    if (match.TryGetValue("color", out v) && v is string)
                    {
                        string colKey = (string)v;
                        string hexToLoad = null;
                        if (colKey.StartsWith("custom_", StringComparison.OrdinalIgnoreCase))
                            hexToLoad = "#" + colKey.Substring(7);
                        else if (GeneratedPalette.PresetSlugToHex.ContainsKey(colKey))
                            hexToLoad = GeneratedPalette.PresetSlugToHex[colKey];
                        Color c;
                        if (!string.IsNullOrEmpty(hexToLoad) && ColorMath.TryParseHex(hexToLoad, out c))
                            ColorMath.RgbToHsv(c.R, c.G, c.B, out style.Hue, out style.Sat, out style.Val);
                    }
                }
            }
            catch { }
            return style;
        }
    }

    public sealed class LiveAtomicStagingService : IStagingService
    {
        private readonly string _pkgRoot;
        private readonly string _dataDir;
        private readonly object _lock = new object();
        private Task<bool> _inflight;
        private volatile bool _staged;

        public bool IsStaged { get { return _staged; } }

        public LiveAtomicStagingService(string pkgRoot, string dataDir)
        {
            _pkgRoot = pkgRoot;
            _dataDir = dataDir;
            _staged = StoreRuntimeStager.IsAlreadyStaged(_pkgRoot, _dataDir);
        }

        public Task<bool> EnsureStagedAsync(CancellationToken ct)
        {
            if (_staged) return Task.FromResult(true);
            lock (_lock)
            {
                if (_staged) return Task.FromResult(true);
                if (_inflight == null || _inflight.IsCompleted)
                {
                    _inflight = Task.Run(() =>
                    {
                        bool ok = StoreRuntimeStager.EnsureStaged(_pkgRoot, _dataDir, null);
                        if (ok) _staged = true;
                        return ok;
                    }, ct);
                }
                return _inflight;
            }
        }
    }

    public sealed class LiveWorkerService : IWorkerService
    {
        private readonly string _execRoot;
        private readonly bool _isStorePackage;
        private readonly IStagingService _staging;
        private readonly object _lock = new object();
        private IStdioWorkerProcess _workerProc;
        private IStdioWorkerProcess _startingProc;
        private Task _startingTask;
        private volatile bool _disposed;

        // Optional test hooks for deterministic unit testing of single-flight boot & fallback avoidance
        internal Func<IStdioWorkerProcess> TestWorkerSpawner;
        internal Action TestFallbackInvoked;

        public LiveWorkerService(string execRoot, bool isStorePackage, IStagingService staging)
        {
            _execRoot = execRoot;
            _isStorePackage = isStorePackage;
            _staging = staging;
        }

        private string ResolvePython(bool windowless)
        {
            string bundled = Path.Combine(_execRoot, "runtime", windowless ? "pythonw.exe" : "python.exe");
            if (File.Exists(bundled)) return bundled;
            string cfg = Path.Combine(_execRoot, "shell_ext", "pythonw_path.txt");
            if (File.Exists(cfg))
            {
                string pyw = File.ReadAllText(cfg, Encoding.UTF8).Trim().TrimStart('\uFEFF');
                if (File.Exists(pyw))
                {
                    if (windowless) return pyw;
                    string py = Path.Combine(Path.GetDirectoryName(pyw), "python.exe");
                    return File.Exists(py) ? py : pyw;
                }
            }
            return windowless ? "pythonw.exe" : "python.exe";
        }

        private static string PySingleQuoteEsc(string s)
        {
            return (s ?? "").Replace("\\", "\\\\").Replace("'", "\\'");
        }

        private static string ReadLineWithTimeout(StreamReader reader, int timeoutMs)
        {
            var t = Task.Run(() => { try { return reader.ReadLine(); } catch { return null; } });
            return t.Wait(timeoutMs) ? t.Result : null;
        }

        private IStdioWorkerProcess SpawnWorkerProcess()
        {
            if (TestWorkerSpawner != null)
                return TestWorkerSpawner();

            string workerPy = Path.Combine(_execRoot, "engine", "worker_stdio.py");
            if (!File.Exists(workerPy)) return null;
            string pyExe = ResolvePython(false);
            string pyArgs = UnpackagedLauncher.Quote(workerPy);

            // On Microsoft Store (MSIX), launch worker_stdio.py with DESKTOP_APP_BREAKAWAY_FLAGS + stdio pipes
            // so Python never inherits MSIX AppData/VFS virtualization!
            if (_isStorePackage)
                return UnpackagedLauncher.StartWithStdioRedirect(pyExe, pyArgs, _execRoot);

            var psi = new ProcessStartInfo(pyExe, pyArgs)
            {
                WorkingDirectory = _execRoot,
                UseShellExecute = false,
                CreateNoWindow = true,
                RedirectStandardInput = true,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                StandardOutputEncoding = Encoding.UTF8
            };
            Process p = Process.Start(psi);
            if (p == null) return null;
            p.ErrorDataReceived += (s, e) => { };
            p.BeginErrorReadLine();
            return new ManagedStdioProcess(p);
        }

        public void WarmUpAsync()
        {
            if (_disposed || !_staging.IsStaged) return;
            lock (_lock)
            {
                if (_disposed || (_workerProc != null && !_workerProc.HasExited) ||
                    (_startingTask != null && !_startingTask.IsCompleted))
                    return;

                _startingTask = Task.Run(() => BootWorkerSingleFlight());
            }
        }

        private void BootWorkerSingleFlight()
        {
            IStdioWorkerProcess p = null;
            try
            {
                p = SpawnWorkerProcess();
                if (p == null) return;

                lock (_lock)
                {
                    if (_disposed)
                    {
                        p.Kill();
                        p.Dispose();
                        return;
                    }
                    _startingProc = p;
                }

                // Wait for {"v":1,"ready":true} outside _lock so Stop() never deadlocks
                string ready = ReadLineWithTimeout(p.StandardOutput, 10000);

                lock (_lock)
                {
                    if (_startingProc == p) _startingProc = null;
                    if (!string.IsNullOrEmpty(ready) && !_disposed && !p.HasExited)
                    {
                        _workerProc = p;
                    }
                    else
                    {
                        p.Kill();
                        p.Dispose();
                    }
                }
            }
            catch
            {
                lock (_lock)
                {
                    if (_startingProc == p) _startingProc = null;
                }
                if (p != null) { p.Kill(); p.Dispose(); }
            }
        }

        private bool SendLine(string jsonLine, int timeoutMs = 15000)
        {
            lock (_lock)
            {
                if (_workerProc == null || _workerProc.HasExited) return false;
                try
                {
                    _workerProc.StandardInput.WriteLine(jsonLine);
                    _workerProc.StandardInput.Flush();
                    string resp = ReadLineWithTimeout(_workerProc.StandardOutput, timeoutMs);
                    if (resp == null)
                    {
                        _workerProc.Kill();
                        _workerProc.Dispose();
                        _workerProc = null;
                        return false;
                    }
                    return resp.Contains("\"ok\": true") || resp.Contains("\"ok\":true");
                }
                catch
                {
                    if (_workerProc != null) { _workerProc.Kill(); _workerProc.Dispose(); _workerProc = null; }
                    return false;
                }
            }
        }

        public async Task<WorkerReply> ExecuteAsync(
            int seq, string verb, IReadOnlyList<string> folders,
            string hexColor, bool dynamic, bool glass, int frost, CancellationToken ct)
        {
            var sw = Stopwatch.StartNew();
            if (!_staging.IsStaged)
            {
                bool stagedOk = await _staging.EnsureStagedAsync(ct).ConfigureAwait(false);
                if (!stagedOk)
                    return new WorkerReply { Ok = false, Code = "STAGING_FAILED", Message = "Staging failed", ElapsedMs = sw.Elapsed.TotalMilliseconds };
            }

            // Ensure a worker boot is in flight (e.g., right after staging finishes), then await in-flight boot
            // up to 1500ms so early Apply clicks never wastefully spawn a duplicate cold cli.py!
            Task waitBoot = null;
            lock (_lock)
            {
                if (!_disposed && (_workerProc == null || _workerProc.HasExited))
                {
                    if (_startingTask == null || _startingTask.IsCompleted)
                        _startingTask = Task.Run(() => BootWorkerSingleFlight());
                    waitBoot = _startingTask;
                }
            }
            if (waitBoot != null && !waitBoot.IsCompleted)
            {
                try { await Task.WhenAny(waitBoot, Task.Delay(1500, ct)).ConfigureAwait(false); }
                catch { }
            }

            return await Task.Run(() =>
            {
                string foldersJson = "[" + string.Join(",", folders.Select(MiniJson.Escape)) + "]";
                int gTrans = 100 - frost;
                string req = (verb == "apply")
                    ? string.Format("{{\"v\":1,\"id\":{0},\"cmd\":\"apply\",\"folders\":{1},\"color\":{2},\"dynamic\":{3},\"glass\":{4},\"transparency\":{5},\"blur\":{6}}}",
                        seq, foldersJson, MiniJson.Escape(hexColor), dynamic ? "true" : "false", glass ? "true" : "false", gTrans, frost)
                    : string.Format("{{\"v\":1,\"id\":{0},\"cmd\":{1},\"folders\":{2}}}",
                        seq, MiniJson.Escape(verb), foldersJson);

                bool ok = SendLine(req);
                if (!ok)
                {
                    if (TestFallbackInvoked != null) TestFallbackInvoked();
                    string cliPy = Path.Combine(_execRoot, "engine", "cli.py");
                    if (File.Exists(cliPy))
                    {
                        var args = new List<string> { UnpackagedLauncher.Quote(cliPy) };
                        if (verb == "apply")
                        {
                            args.Add("apply-batch");
                            args.Add(UnpackagedLauncher.Quote(hexColor));
                            foreach (string f in folders) args.Add(UnpackagedLauncher.Quote(f));
                            if (!dynamic) args.Add("--static");
                            args.Add(glass ? "--glass" : "--solid");
                            if (glass) { args.Add("--transparency"); args.Add(gTrans.ToString()); args.Add("--blur"); args.Add(frost.ToString()); }
                        }
                        else
                        {
                            args.Add(verb + "-batch");
                            foreach (string f in folders) args.Add(UnpackagedLauncher.Quote(f));
                        }
                        string argLine = string.Join(" ", args);
                        if (_isStorePackage)
                        {
                            ok = (UnpackagedLauncher.Run(ResolvePython(false), argLine, _execRoot, true, true, 15000) == 0);
                        }
                        else
                        {
                            try
                            {
                                var psi = new ProcessStartInfo(ResolvePython(false), argLine)
                                {
                                    WorkingDirectory = _execRoot,
                                    UseShellExecute = false,
                                    CreateNoWindow = true
                                };
                                using (var p = Process.Start(psi))
                                {
                                    p.WaitForExit(15000);
                                    ok = (p.ExitCode == 0);
                                }
                            }
                            catch { ok = false; }
                        }
                    }
                    if (!_disposed) WarmUpAsync();
                }

                return new WorkerReply
                {
                    Ok = ok,
                    Code = ok ? "OK" : "INTERNAL_ERROR",
                    Message = ok ? "Applied" : "Error",
                    ElapsedMs = sw.Elapsed.TotalMilliseconds
                };
            }, ct).ConfigureAwait(false);
        }

        public void SaveRecentAsync(string hexColor, bool glass, int frost)
        {
            Task.Run(async () =>
            {
                if (!_staging.IsStaged)
                    await _staging.EnsureStagedAsync(CancellationToken.None).ConfigureAwait(false);

                Task waitBoot = null;
                lock (_lock) { if (_workerProc == null) waitBoot = _startingTask; }
                if (waitBoot != null && !waitBoot.IsCompleted)
                    await Task.WhenAny(waitBoot, Task.Delay(1500)).ConfigureAwait(false);

                string req = string.Format("{{\"v\":1,\"cmd\":\"save_recent\",\"color\":{0},\"glass\":{1},\"transparency\":{2},\"blur\":{3}}}",
                    MiniJson.Escape(hexColor), glass ? "true" : "false", 100 - frost, frost);
                if (!SendLine(req))
                {
                    string engEsc = PySingleQuoteEsc(Path.Combine(_execRoot, "engine"));
                    string py = "import sys; sys.path.insert(0, '" + engEsc + "'); from state import add_recent_color; from palette import get_color; from generate_icons import ensure_color_assets; add_recent_color('" + PySingleQuoteEsc(hexColor) + "', 8, glass=" + (glass ? "True" : "False") + ", frost=" + frost + "); ensure_color_assets(get_color('" + PySingleQuoteEsc(hexColor) + "'), glass=" + (glass ? "True" : "False") + ", glass_blur=" + frost + ", need_open_layers=False)";
                    RunPythonInternal(ResolvePython(false), "-c " + UnpackagedLauncher.Quote(py), true);
                }
            });
        }

        public void PinRecentAsync(string hexColor)
        {
            Task.Run(async () =>
            {
                if (!_staging.IsStaged)
                    await _staging.EnsureStagedAsync(CancellationToken.None).ConfigureAwait(false);

                Task waitBoot = null;
                lock (_lock) { if (_workerProc == null) waitBoot = _startingTask; }
                if (waitBoot != null && !waitBoot.IsCompleted)
                    await Task.WhenAny(waitBoot, Task.Delay(1500)).ConfigureAwait(false);

                string req = string.Format("{{\"v\":1,\"cmd\":\"pin_recent\",\"color\":{0}}}", MiniJson.Escape(hexColor));
                if (!SendLine(req))
                {
                    string engEsc = PySingleQuoteEsc(Path.Combine(_execRoot, "engine"));
                    string py = "import sys; sys.path.insert(0, '" + engEsc + "'); from state import toggle_pin_recent_color; toggle_pin_recent_color('" + PySingleQuoteEsc(hexColor) + "')";
                    RunPythonInternal(ResolvePython(false), "-c " + UnpackagedLauncher.Quote(py), true);
                }
            });
        }

        public void RemoveRecentAsync(string hexColor)
        {
            Task.Run(async () =>
            {
                if (!_staging.IsStaged)
                    await _staging.EnsureStagedAsync(CancellationToken.None).ConfigureAwait(false);

                Task waitBoot = null;
                lock (_lock) { if (_workerProc == null) waitBoot = _startingTask; }
                if (waitBoot != null && !waitBoot.IsCompleted)
                    await Task.WhenAny(waitBoot, Task.Delay(1500)).ConfigureAwait(false);

                string req = string.Format("{{\"v\":1,\"cmd\":\"remove_recent\",\"color\":{0}}}", MiniJson.Escape(hexColor));
                if (!SendLine(req))
                {
                    string engEsc = PySingleQuoteEsc(Path.Combine(_execRoot, "engine"));
                    string py = "import sys; sys.path.insert(0, '" + engEsc + "'); from state import remove_recent_color; remove_recent_color('" + PySingleQuoteEsc(hexColor) + "')";
                    RunPythonInternal(ResolvePython(false), "-c " + UnpackagedLauncher.Quote(py), true);
                }
            });
        }

        public void RunBackgroundPython(string scriptRelPath, string args, bool windowless)
        {
            Task.Run(() =>
            {
                if (!_staging.IsStaged) _staging.EnsureStagedAsync(CancellationToken.None).GetAwaiter().GetResult();
                string script = Path.Combine(_execRoot, scriptRelPath);
                if (!File.Exists(script)) return;
                string exe = ResolvePython(windowless);
                string argLine = UnpackagedLauncher.Quote(script) + (string.IsNullOrEmpty(args) ? "" : (" " + args));
                RunPythonInternal(exe, argLine, !windowless);
            });
        }

        private void RunPythonInternal(string exe, string argLine, bool wait)
        {
            try
            {
                if (_isStorePackage)
                {
                    UnpackagedLauncher.Run(exe, argLine, _execRoot, true, wait, wait ? 20000 : 5000);
                }
                else
                {
                    var psi = new ProcessStartInfo(exe, argLine)
                    {
                        WorkingDirectory = _execRoot,
                        UseShellExecute = false,
                        CreateNoWindow = true
                    };
                    using (var p = Process.Start(psi))
                    {
                        if (wait && p != null) p.WaitForExit(20000);
                    }
                }
            }
            catch { }
        }

        public void Stop()
        {
            IStdioWorkerProcess toStop = null;
            IStdioWorkerProcess toKill = null;
            lock (_lock)
            {
                toStop = _workerProc; _workerProc = null;
                toKill = _startingProc; _startingProc = null;
            }
            if (toKill != null) { toKill.Kill(); toKill.Dispose(); }
            if (toStop != null)
            {
                try
                {
                    if (!toStop.HasExited)
                    {
                        toStop.StandardInput.WriteLine("{\"cmd\":\"quit\"}");
                        toStop.StandardInput.Flush();
                        toStop.StandardInput.Close();
                        if (!toStop.WaitForExit(300)) toStop.Kill();
                    }
                }
                catch { toStop.Kill(); }
                finally { toStop.Dispose(); }
            }
        }

        public void Dispose()
        {
            _disposed = true;
            Stop();
        }
    }
}
