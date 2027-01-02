// Folder Color v2.4.0.0 — Production (Single-Instance Pre-Warm Host, Multicore JIT & Named Pipe IPC)
// Blood-Inspired Blueprint: Single-Instance Hover Pre-Warm Host + Multicore JIT + Named Pipe IPC

using System;
using System.IO;
using System.IO.Pipes;
using System.Runtime;
using System.Text;
using System.Threading;
using System.Threading.Tasks;

namespace FolderColor.Flyout.V1
{
    public sealed class PrewarmHost : IDisposable
    {
        private readonly string _mutexName;
        private readonly string _readyEventName;
        private readonly string _pipeName;

        private Mutex _instanceMutex;
        private EventWaitHandle _readyEvent;
        private CancellationTokenSource _cts;
        private bool _ownsInstance;

        public string PipeName { get { return _pipeName; } }
        public string ReadyEventName { get { return _readyEventName; } }

        public PrewarmHost(string suffix = "")
        {
            _mutexName      = @"Local\FolderColorFlyoutHost_v2_1" + suffix;
            _readyEventName = @"Local\FolderColorFlyoutReady_v2_1" + suffix;
            _pipeName       = "FolderColorFlyout_v2_1" + suffix;
        }

        /// <summary>
        /// Call at the VERY TOP of Program.Main() before touching any WPF types.
        /// Caches JIT-compiled native methods in profileDir\flyout_v21.jit across launches.
        /// </summary>
        public static void EnableMulticoreJit(string profileDir)
        {
            try
            {
                if (!Directory.Exists(profileDir)) Directory.CreateDirectory(profileDir);
                ProfileOptimization.SetProfileRoot(profileDir);
                ProfileOptimization.StartProfile("flyout_v21.jit");
            }
            catch { }
        }

        public bool TryAcquireSingleInstance()
        {
            bool createdNew;
            _instanceMutex = new Mutex(true, _mutexName, out createdNew);
            _ownsInstance = createdNew;
            if (!createdNew)
            {
                _instanceMutex.Dispose();
                _instanceMutex = null;
                return false;
            }
            _readyEvent = new EventWaitHandle(false, EventResetMode.ManualReset, _readyEventName);
            _readyEvent.Reset();
            return true;
        }

        public static bool IsHostRunning(string suffix = "")
        {
            string mtxName = @"Local\FolderColorFlyoutHost_v2_1" + suffix;
            try
            {
                Mutex existing;
                if (Mutex.TryOpenExisting(mtxName, out existing))
                {
                    existing.Dispose();
                    return true;
                }
            }
            catch { }
            return false;
        }

        public static bool TrySendToExisting(string suffix, string jsonLine, int waitBootMs, out string reply)
        {
            reply = null;
            string readyEv = @"Local\FolderColorFlyoutReady_v2_1" + suffix;
            string pipe = "FolderColorFlyout_v2_1" + suffix;
            try
            {
                try
                {
                    using (var ev = EventWaitHandle.OpenExisting(readyEv))
                    {
                        if (!ev.WaitOne(waitBootMs)) return false;
                    }
                }
                catch { }

                using (var client = new NamedPipeClientStream(".", pipe, PipeDirection.InOut))
                {
                    client.Connect(300);
                    using (var writer = new StreamWriter(client, new UTF8Encoding(false), 4096, leaveOpen: true) { AutoFlush = true })
                    using (var reader = new StreamReader(client, Encoding.UTF8, false, 4096, leaveOpen: true))
                    {
                        writer.WriteLine(jsonLine);
                        reply = reader.ReadLine();
                        return !string.IsNullOrEmpty(reply);
                    }
                }
            }
            catch
            {
                return false;
            }
        }

        public void StartListening(Func<string, Task<string>> onJsonMessageAsync)
        {
            if (!_ownsInstance) throw new InvalidOperationException("Instance mutex not acquired.");
            _cts = new CancellationTokenSource();

            Task.Run(async () =>
            {
                bool firstSignaled = false;
                while (!_cts.IsCancellationRequested)
                {
                    try
                    {
                        using (var server = new NamedPipeServerStream(
                            _pipeName,
                            PipeDirection.InOut,
                            NamedPipeServerStream.MaxAllowedServerInstances,
                            PipeTransmissionMode.Byte,
                            PipeOptions.Asynchronous))
                        {
                            if (!firstSignaled)
                            {
                                firstSignaled = true;
                                _readyEvent.Set();
                            }

                            await server.WaitForConnectionAsync(_cts.Token).ConfigureAwait(false);
                            using (var reader = new StreamReader(server, Encoding.UTF8, false, 4096, leaveOpen: true))
                            using (var writer = new StreamWriter(server, new UTF8Encoding(false), 4096, leaveOpen: true) { AutoFlush = true })
                            {
                                string line = await reader.ReadLineAsync().ConfigureAwait(false);
                                if (!string.IsNullOrWhiteSpace(line))
                                {
                                    string reply = await onJsonMessageAsync(line).ConfigureAwait(false);
                                    if (!string.IsNullOrEmpty(reply))
                                        await writer.WriteLineAsync(reply).ConfigureAwait(false);
                                }
                            }
                        }
                    }
                    catch (OperationCanceledException)
                    {
                        break;
                    }
                    catch
                    {
                        if (!_cts.IsCancellationRequested)
                            Thread.Sleep(20);
                    }
                }
            });
        }

        public void Dispose()
        {
            try { if (_cts != null) _cts.Cancel(); } catch { }
            try { if (_readyEvent != null) { _readyEvent.Reset(); _readyEvent.Dispose(); } } catch { }
            if (_ownsInstance && _instanceMutex != null)
            {
                try { _instanceMutex.ReleaseMutex(); } catch { }
            }
            try { if (_instanceMutex != null) _instanceMutex.Dispose(); } catch { }
        }
    }
}
