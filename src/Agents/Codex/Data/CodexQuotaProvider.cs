using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using AiQuotaPet.Contracts;

namespace AiQuotaPet.Agents.Codex.Data
{
    public sealed class CodexQuotaProvider : IQuotaProvider
    {
        private readonly object _sync = new object();
        private readonly SemaphoreSlim _readGate = new SemaphoreSlim(1, 1);
        private readonly bool _persistentSession;
        private readonly int _readTimeoutMs;
        private CodexAppServerSession _session;
        private long _lifecycleSeq;
        private volatile bool _disposed;
        private int _spawnCount;
        private int _reuseCount;
        private long _lastReadElapsedMs;

        public long LastReadElapsedMs { get { return Interlocked.Read(ref _lastReadElapsedMs); } }
        public string LastLocatorSource { get; private set; }
        public string LastModeDescription
        {
            get { return _persistentSession ? "persistent_while_visible" : "on_demand_per_read"; }
        }

        public int SpawnCount { get { return Interlocked.CompareExchange(ref _spawnCount, 0, 0); } }
        public int ReuseCount { get { return Interlocked.CompareExchange(ref _reuseCount, 0, 0); } }
        public bool HasLiveSession { get { lock (_sync) { return _session != null && _session.IsAlive; } } }
        public int CurrentSessionPid { get { lock (_sync) { return _session != null ? _session.ProcessId : 0; } } }
        public int SessionNotifications { get { lock (_sync) { return _session != null ? _session.NotificationCount : 0; } } }
        public string LastNotificationMethod { get { lock (_sync) { return _session != null ? _session.LastNotificationMethod : ""; } } }

        public CodexQuotaProvider(bool persistentSession, int readTimeoutMs)
        {
            _persistentSession = persistentSession;
            _readTimeoutMs = readTimeoutMs > 2000 ? readTimeoutMs : 20000;
        }

        public async Task<QuotaSnapshot> ReadAsync(CancellationToken cancellation)
        {
            long seq = Interlocked.Increment(ref _lifecycleSeq);
            bool entered = false;
            try
            {
                await _readGate.WaitAsync(cancellation).ConfigureAwait(false);
                entered = true;
                cancellation.ThrowIfCancellationRequested();
                if (_disposed) throw new ObjectDisposedException("CodexQuotaProvider");

                var sw = Stopwatch.StartNew();
                CodexAppServerSession session = await GetOrCreateSessionAsync(cancellation).ConfigureAwait(false);
                Dictionary<string, object> result;
                try
                {
                    if (!session.IsAlive) throw new IOException("session_dead");
                    result = await session.SendRequestAsync("account/rateLimits/read", new Dictionary<string, object>(), _readTimeoutMs, cancellation).ConfigureAwait(false);
                }
                catch (OperationCanceledException)
                {
                    if (cancellation.IsCancellationRequested) throw;
                    ResetSessionIfCurrent(seq);
                    return QuotaSnapshot.Failed("codex", SnapshotStatus.Timeout, "rpc_canceled");
                }
                catch (TimeoutException)
                {
                    ResetSessionIfCurrent(seq);
                    return QuotaSnapshot.Failed("codex", SnapshotStatus.Timeout, "rpc_timeout");
                }
                catch (Exception)
                {
                    ResetSessionIfCurrent(seq);
                    return QuotaSnapshot.Failed("codex", SnapshotStatus.Unavailable, "app_server_unavailable");
                }

                sw.Stop();
                Interlocked.Exchange(ref _lastReadElapsedMs, sw.ElapsedMilliseconds);
                if (!_persistentSession) ResetSessionIfCurrent(seq);
                return CodexRateLimitsParser.Parse(result);
            }
            finally
            {
                if (entered) _readGate.Release();
            }
        }

        private async Task<CodexAppServerSession> GetOrCreateSessionAsync(CancellationToken ct)
        {
            lock (_sync)
            {
                if (_session != null && _session.IsAlive)
                {
                    Interlocked.Increment(ref _reuseCount);
                    return _session;
                }
                CloseSessionNoLock();
            }

            string source;
            string exe = CodexLocator.ResolveWithSource(out source);
            LastLocatorSource = source;
            if (string.IsNullOrEmpty(exe)) throw new FileNotFoundException("codex.exe missing");

            var created = CodexAppServerSession.Start(exe);
            lock (_sync)
            {
                if (_disposed) { created.Dispose(); throw new ObjectDisposedException("CodexQuotaProvider"); }
                _session = created;
                Interlocked.Increment(ref _spawnCount);
            }

            try
            {
                await created.InitializeAsync(15000, ct).ConfigureAwait(false);
            }
            catch
            {
                lock (_sync) { if (object.ReferenceEquals(_session, created)) CloseSessionNoLock(); }
                created.Dispose();
                throw;
            }
            return created;
        }

        private void ResetSessionIfCurrent(long seq)
        {
            if (Interlocked.Read(ref _lifecycleSeq) != seq) return;
            lock (_sync)
            {
                if (Interlocked.Read(ref _lifecycleSeq) != seq) return;
                CloseSessionNoLock();
            }
        }

        public async Task SuspendAsync()
        {
            long seq = Interlocked.Increment(ref _lifecycleSeq);
            bool entered = false;
            try
            {
                await _readGate.WaitAsync().ConfigureAwait(false);
                entered = true;
                if (seq != Interlocked.Read(ref _lifecycleSeq)) return;
                lock (_sync)
                {
                    if (seq != Interlocked.Read(ref _lifecycleSeq)) return;
                    CloseSessionNoLock();
                }
            }
            finally { if (entered) _readGate.Release(); }
        }

        private void CloseSessionNoLock()
        {
            if (_session != null)
            {
                try { _session.Dispose(); } catch { }
                _session = null;
            }
        }

        public void Dispose()
        {
            lock (_sync)
            {
                if (_disposed) return;
                _disposed = true;
                Interlocked.Increment(ref _lifecycleSeq);
                CloseSessionNoLock();
            }
        }
    }
}
