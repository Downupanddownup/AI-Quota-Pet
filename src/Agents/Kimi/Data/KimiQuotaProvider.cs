using System;
using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using AiQuotaPet.Contracts;

namespace AiQuotaPet.Agents.Kimi.Data
{
    public sealed class KimiQuotaProvider : IQuotaProvider
    {
        private readonly KimiAuthManager _auth = new KimiAuthManager();
        private readonly SemaphoreSlim _readGate = new SemaphoreSlim(1, 1);
        private readonly object _lock = new object();
        private CancellationTokenSource _activeCts;
        private bool _disposed;
        private double _cachedShortRemaining = double.NaN;
        private double _cachedShortReset;
        private DateTime _lastRingFetchUtc = DateTime.MinValue;

        public string LastSourceTag { get; private set; }
        public long LastReadElapsedMs { get; private set; }

        public async Task<QuotaSnapshot> ReadAsync(CancellationToken cancellation)
        {
            bool entered = false;
            try
            {
                await _readGate.WaitAsync(cancellation).ConfigureAwait(false);
                entered = true;
                cancellation.ThrowIfCancellationRequested();
                CancellationTokenSource linked;
                lock (_lock)
                {
                    if (_disposed) throw new ObjectDisposedException("KimiQuotaProvider");
                    _activeCts = CancellationTokenSource.CreateLinkedTokenSource(cancellation);
                    linked = _activeCts;
                }

                var sw = System.Diagnostics.Stopwatch.StartNew();
                try
                {
                    var snap = await ReadCoreAsync(linked.Token).ConfigureAwait(false);
                    sw.Stop();
                    LastReadElapsedMs = sw.ElapsedMilliseconds;
                    return snap;
                }
                finally
                {
                    lock (_lock)
                    {
                        if (object.ReferenceEquals(_activeCts, linked))
                        {
                            _activeCts.Dispose();
                            _activeCts = null;
                        }
                    }
                }
            }
            finally { if (entered) _readGate.Release(); }
        }

        private async Task<QuotaSnapshot> ReadCoreAsync(CancellationToken ct)
        {
            string explicitDesktopToken = Environment.GetEnvironmentVariable("DSHPET_KIMI_TOKEN");
            bool hasExplicitToken = !string.IsNullOrEmpty(explicitDesktopToken);
            string oauthWhy = null;

            if (!hasExplicitToken)
            {
                string oauth = await _auth.ReadKimiCodeOAuthTokenAsync(false, ct).ConfigureAwait(false);
                if (!string.IsNullOrEmpty(oauth))
                {
                    string currentToken = oauth;
                    for (int attempt = 0; attempt < 2; attempt++)
                    {
                        bool gotHttpError = false;
                        int httpStatus = 0;
                        try
                        {
                            string body = await _auth.FetchUsagesAsync(currentToken, ct).ConfigureAwait(false);
                            double shortRem;
                            var snap = KimiUsagesParser.BuildUsagesSnapshot(body, "kimi-oauth#" + ScopeFingerprint(currentToken), out shortRem);
                            if (snap.Status != SnapshotStatus.Unavailable || snap.ErrorCode != "month_total_missing")
                            {
                                CacheRing(shortRem, snap);
                                LastSourceTag = "kimi-code-oauth";
                                return snap;
                            }
                            oauthWhy = "month_total_missing";
                            break;
                        }
                        catch (OperationCanceledException) { throw; }
                        catch (KimiHttpException ex)
                        {
                            gotHttpError = true;
                            httpStatus = ex.StatusCode;
                            oauthWhy = "http_" + ex.StatusCode.ToString(CultureInfo.InvariantCulture);
                        }
                        catch (Exception)
                        {
                            oauthWhy = "usages_network_error";
                            break;
                        }
                        if (gotHttpError && attempt == 0 && httpStatus == 401)
                        {
                            string fresh = await _auth.ReadKimiCodeOAuthTokenAsync(true, ct).ConfigureAwait(false);
                            if (!string.IsNullOrEmpty(fresh)) { currentToken = fresh; continue; }
                        }
                        break;
                    }
                }

                string kimiKey = Environment.GetEnvironmentVariable("DSHPET_KIMI_CODE_KEY");
                if (!string.IsNullOrEmpty(kimiKey))
                {
                    try
                    {
                        string body = await _auth.FetchUsagesAsync(kimiKey, ct).ConfigureAwait(false);
                        double shortRem;
                        var snap = KimiUsagesParser.BuildUsagesSnapshot(body, "kimi-key#pool", out shortRem);
                        if (snap.Status != SnapshotStatus.Unavailable || snap.ErrorCode != "month_total_missing")
                        {
                            CacheRing(shortRem, snap);
                            LastSourceTag = "kimi-code-key";
                            return snap;
                        }
                    }
                    catch (OperationCanceledException) { throw; }
                    catch { }
                }
            }

            string desktopToken = await _auth.ReadDesktopTokenAsync(ct).ConfigureAwait(false);
            if (string.IsNullOrEmpty(desktopToken))
                return QuotaSnapshot.Failed("kimi", SnapshotStatus.NotLoggedIn, "no_credential");

            try
            {
                string bodyD = await _auth.FetchDesktopReadingAsync(desktopToken, ct).ConfigureAwait(false);
                var dp = KimiUsagesParser.ParseDesktopStats(bodyD);
                if (!dp.Ok) return QuotaSnapshot.Failed("kimi", SnapshotStatus.Unavailable, dp.ErrorCode);

                await EnsureRingCacheAsync(ct).ConfigureAwait(false);
                bool fresh;
                double cachedP5, cachedAt5;
                lock (_lock)
                {
                    fresh = (DateTime.UtcNow - _lastRingFetchUtc).TotalMinutes <= 10 && !double.IsNaN(_cachedShortRemaining);
                    cachedP5 = _cachedShortRemaining;
                    cachedAt5 = _cachedShortReset;
                }
                LastSourceTag = "kimi-desktop";
                return KimiUsagesParser.BuildDesktopSnapshot(dp, "kimi-desktop#" + ScopeFingerprint(desktopToken), cachedP5, cachedAt5, fresh);
            }
            catch (OperationCanceledException) { throw; }
            catch (KimiHttpException ex)
            {
                return QuotaSnapshot.Failed("kimi", ex.StatusCode == 401 || ex.StatusCode == 403 ? SnapshotStatus.NotLoggedIn : SnapshotStatus.Unavailable, "desktop_http_" + ex.StatusCode.ToString(CultureInfo.InvariantCulture));
            }
            catch (Exception)
            {
                return QuotaSnapshot.Failed("kimi", SnapshotStatus.Unavailable, "desktop_request_failed");
            }
        }

        private async Task EnsureRingCacheAsync(CancellationToken ct)
        {
            lock (_lock) { if ((DateTime.UtcNow - _lastRingFetchUtc).TotalSeconds < 60) return; }
            string token = await _auth.ReadKimiCodeOAuthTokenAsync(false, ct).ConfigureAwait(false);
            if (string.IsNullOrEmpty(token)) token = Environment.GetEnvironmentVariable("DSHPET_KIMI_CODE_KEY");
            if (string.IsNullOrEmpty(token)) return;
            try
            {
                string body = await _auth.FetchUsagesAsync(token, ct).ConfigureAwait(false);
                double p5, p7, at5, at7;
                if (KimiUsagesParser.ParseUsages(body, out p5, out p7, out at5, out at7))
                {
                    lock (_lock)
                    {
                        if (!double.IsNaN(p5)) _cachedShortRemaining = p5;
                        if (!double.IsNaN(at5)) _cachedShortReset = at5;
                        _lastRingFetchUtc = DateTime.UtcNow;
                    }
                }
            }
            catch (OperationCanceledException) { throw; }
            catch { }
        }

        private void CacheRing(double shortRem, QuotaSnapshot snap)
        {
            if (double.IsNaN(shortRem)) return;
            var m = snap.GetMetric("short_used");
            lock (_lock)
            {
                _cachedShortRemaining = shortRem;
                _cachedShortReset = m != null && m.ResetsAtUtc.HasValue ? KimiJson.ToUnix(m.ResetsAtUtc.Value) : double.NaN;
                _lastRingFetchUtc = DateTime.UtcNow;
            }
        }

        private static string ScopeFingerprint(string token)
        {
            string subject = null;
            try
            {
                string[] parts = token.Split('.');
                if (parts.Length >= 2)
                {
                    string p = parts[1].Replace('-', '+').Replace('_', '/');
                    while (p.Length % 4 != 0) p += "=";
                    string payload = Encoding.UTF8.GetString(Convert.FromBase64String(p));
                    subject = KimiJson.JsonStringAfter(payload, "\"sub\"", 0)
                              ?? KimiJson.JsonStringAfter(payload, "\"user_id\"", 0);
                }
            }
            catch { }
            using (var sha = SHA256.Create())
            {
                byte[] hash = sha.ComputeHash(Encoding.UTF8.GetBytes(subject ?? "account-scope"));
                var sb = new StringBuilder(12);
                for (int i = 0; i < 6; i++) sb.Append(hash[i].ToString("x2", CultureInfo.InvariantCulture));
                return sb.ToString();
            }
        }

        public Task SuspendAsync()
        {
            lock (_lock)
            {
                if (_activeCts != null) { try { _activeCts.Cancel(); } catch { } }
            }
            return Task.FromResult(0);
        }

        public void Dispose()
        {
            lock (_lock)
            {
                if (_disposed) return;
                _disposed = true;
                if (_activeCts != null) { try { _activeCts.Cancel(); } catch { } }
            }
        }
    }
}
