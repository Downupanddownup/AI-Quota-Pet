using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using System.Web.Script.Serialization;

namespace AiQuotaPet.Agents.Codex.Data
{
    public sealed class CodexAppServerSession : IDisposable
    {
        private static readonly JavaScriptSerializer Json = new JavaScriptSerializer();
        private readonly object _sync = new object();
        private readonly Dictionary<long, TaskCompletionSource<Dictionary<string, object>>> _pending =
            new Dictionary<long, TaskCompletionSource<Dictionary<string, object>>>();
        private long _nextId;
        private Process _process;
        private CancellationTokenSource _readerCts;
        private Task _readerTask;
        private bool _disposed;
        private int _notificationCount;
        private string _lastNotificationMethod = "";

        public int ProcessId { get; private set; }
        public DateTime StartedAtUtc { get; private set; }
        public int NotificationCount { get { return Volatile.Read(ref _notificationCount); } }
        public string LastNotificationMethod { get { return _lastNotificationMethod; } }

        public bool IsAlive
        {
            get
            {
                lock (_sync)
                {
                    try { return !_disposed && _process != null && !_process.HasExited; }
                    catch { return false; }
                }
            }
        }

        public static CodexAppServerSession Start(string codexExePath)
        {
            var s = new CodexAppServerSession();
            s.StartInternal(codexExePath);
            return s;
        }

        private void StartInternal(string codexExePath)
        {
            if (string.IsNullOrEmpty(codexExePath) || !File.Exists(codexExePath))
                throw new FileNotFoundException("codex.exe not found", codexExePath);

            var psi = new ProcessStartInfo(codexExePath, "app-server")
            {
                UseShellExecute = false,
                CreateNoWindow = true,
                RedirectStandardInput = true,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                StandardOutputEncoding = Encoding.UTF8
            };

            _process = new Process { StartInfo = psi, EnableRaisingEvents = true };
            _process.ErrorDataReceived += delegate { };
            _process.Start();
            _process.BeginErrorReadLine();
            ProcessId = _process.Id;
            StartedAtUtc = DateTime.UtcNow;
            _readerCts = new CancellationTokenSource();
            _readerTask = Task.Factory.StartNew(() => ReaderLoopAsync(_readerCts.Token), CancellationToken.None, TaskCreationOptions.DenyChildAttach, TaskScheduler.Default).Unwrap();
        }

        private async Task ReaderLoopAsync(CancellationToken token)
        {
            Exception failure = null;
            try
            {
                while (!token.IsCancellationRequested)
                {
                    StreamReader reader;
                    lock (_sync) { if (_process == null) break; reader = _process.StandardOutput; }
                    string line = await reader.ReadLineAsync().ConfigureAwait(false);
                    if (line == null) { failure = new IOException("app_server_eof"); break; }
                    if (line.Length == 0) continue;
                    Dictionary<string, object> msg;
                    try { msg = Json.Deserialize<Dictionary<string, object>>(line); }
                    catch { continue; }
                    if (msg == null) continue;

                    object idObj = msg.ContainsKey("id") ? msg["id"] : null;
                    string method = msg.ContainsKey("method") ? Convert.ToString(msg["method"], CultureInfo.InvariantCulture) : null;
                    if (idObj == null && method != null)
                    {
                        Interlocked.Increment(ref _notificationCount);
                        _lastNotificationMethod = method.Length > 80 ? method.Substring(0, 80) : method;
                        continue;
                    }

                    long id;
                    if (idObj == null || !long.TryParse(Convert.ToString(idObj, CultureInfo.InvariantCulture), out id)) continue;
                    TaskCompletionSource<Dictionary<string, object>> tcs = null;
                    lock (_pending)
                    {
                        if (_pending.TryGetValue(id, out tcs)) _pending.Remove(id);
                    }
                    if (tcs == null) continue;

                    if (msg.ContainsKey("error") && msg["error"] != null)
                        tcs.TrySetException(new InvalidOperationException("rpc_error"));
                    else
                    {
                        object resultObj;
                        var result = msg.TryGetValue("result", out resultObj) ? resultObj as Dictionary<string, object> : null;
                        tcs.TrySetResult(result ?? new Dictionary<string, object>());
                    }
                }
            }
            catch (Exception ex) { failure = ex; }
            finally
            {
                var keys = new List<long>();
                var vals = new List<TaskCompletionSource<Dictionary<string, object>>>();
                lock (_pending)
                {
                    foreach (var kv in _pending) { keys.Add(kv.Key); vals.Add(kv.Value); }
                    _pending.Clear();
                }
                for (int i = 0; i < vals.Count; i++)
                    vals[i].TrySetException(failure ?? new IOException("session_closed"));
            }
        }

        public async Task InitializeAsync(int timeoutMs, CancellationToken ct)
        {
            string sessionId = Guid.NewGuid().ToString("N");
            string name = "ai-quota-pet-" + sessionId.Substring(0, 6);
            await SendRequestAsync("initialize", new Dictionary<string, object>
            {
                { "clientInfo", new Dictionary<string, object> { { "name", name }, { "version", "1.0.0" } } }
            }, timeoutMs, ct).ConfigureAwait(false);

            await WriteLineAsync(Json.Serialize(new Dictionary<string, object> { { "method", "initialized" } }), ct).ConfigureAwait(false);
        }

        public Task<Dictionary<string, object>> SendRequestAsync(string method, Dictionary<string, object> param, int timeoutMs, CancellationToken ct)
        {
            long id = Interlocked.Increment(ref _nextId);
            var tcs = new TaskCompletionSource<Dictionary<string, object>>();
            lock (_pending) _pending[id] = tcs;

            string body = Json.Serialize(new Dictionary<string, object>
            {
                { "id", id }, { "method", method }, { "params", param ?? new Dictionary<string, object>() }
            });

            return SendCoreAsync(id, body, tcs, timeoutMs, ct);
        }

        private async Task<Dictionary<string, object>> SendCoreAsync(long id, string body, TaskCompletionSource<Dictionary<string, object>> tcs, int timeoutMs, CancellationToken ct)
        {
            try
            {
                await WriteLineAsync(body, ct).ConfigureAwait(false);
                return await WithTimeout(tcs.Task, timeoutMs, ct).ConfigureAwait(false);
            }
            catch
            {
                lock (_pending) _pending.Remove(id);
                throw;
            }
        }

        private Task WriteLineAsync(string line, CancellationToken ct)
        {
            StreamWriter writer;
            lock (_sync)
            {
                if (_disposed || _process == null || _process.HasExited) throw new IOException("app_server_exited");
                writer = _process.StandardInput;
                writer.WriteLine(line);
                writer.Flush();
            }
            ct.ThrowIfCancellationRequested();
            return Task.FromResult(0);
        }

        private static async Task<T> WithTimeout<T>(Task<T> task, int timeoutMs, CancellationToken ct)
        {
            var signal = new TaskCompletionSource<bool>();
            using (ct.Register(delegate { signal.TrySetResult(true); }, false))
            using (var timer = new Timer(delegate { signal.TrySetResult(true); }, null, timeoutMs, Timeout.Infinite))
            {
                Task winner = await Task.WhenAny(task, signal.Task).ConfigureAwait(false);
                if (!object.ReferenceEquals(winner, task))
                {
                    ct.ThrowIfCancellationRequested();
                    throw new TimeoutException("rpc_timeout");
                }
            }
            return await task.ConfigureAwait(false);
        }

        public void Dispose()
        {
            lock (_sync)
            {
                if (_disposed) return;
                _disposed = true;
                try { if (_readerCts != null) _readerCts.Cancel(); } catch { }
                if (_process != null)
                {
                    try { _process.StandardInput.Close(); } catch { }
                    try
                    {
                        if (!_process.WaitForExit(2000)) { _process.Kill(); _process.WaitForExit(2000); }
                    }
                    catch { }
                    try { _process.Dispose(); } catch { }
                    _process = null;
                }
            }
            if (_readerTask != null)
            {
                try { _readerTask.Wait(2000); } catch { }
            }
            if (_readerCts != null) { try { _readerCts.Dispose(); } catch { } }
        }
    }
}
