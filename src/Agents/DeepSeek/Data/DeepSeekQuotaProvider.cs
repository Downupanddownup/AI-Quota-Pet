using System;
using System.Globalization;
using System.IO;
using System.Net;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Security.Cryptography;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using AiQuotaPet.Contracts;

namespace AiQuotaPet.Agents.DeepSeek.Data
{
    /// <summary>
    /// Observation-only provider: reads the local DSH grant, confirms the stable account fingerprint, and queries the one
    /// trusted platform origin. It never writes the wallet ledger and never logs token material.
    /// </summary>
    public sealed class DeepSeekQuotaProvider : IQuotaProvider
    {
        private sealed class HttpCapture
        {
            public int Status;
            public string Body;
            public bool Failed;
            public bool Timeout;
            public string ErrorCode;
            public int RetryAfterSeconds;
        }

        private readonly string _credentialPath;
        private readonly DeepSeekRuntimeStore _runtime;
        private readonly HttpClient _http;
        private readonly SemaphoreSlim _readGate = new SemaphoreSlim(1, 1);
        private readonly object _sync = new object();
        private readonly Func<DateTime> _utcNow;
        private readonly Func<bool> _hostProbe;
        private CancellationTokenSource _activeCts;
        private string _cachedTokenHash;
        private string _cachedFingerprint;
        private volatile bool _disposed;

        public DeepSeekQuotaProvider(string dataDir = null, string credentialPath = null,
            Func<DateTime> utcNow = null, HttpMessageHandler handler = null, Func<bool> hostProbe = null)
        {
            try { ServicePointManager.SecurityProtocol |= SecurityProtocolType.Tls12; } catch { }
            _credentialPath = string.IsNullOrEmpty(credentialPath) ? DeepSeekCredentialReader.ResolveDefaultCredentialPath() : credentialPath;
            string runtimePath = Path.Combine(DeepSeekPaths.ResolveDataDir(dataDir), "deepseek-runtime.json");
            _runtime = new DeepSeekRuntimeStore(runtimePath);
            _utcNow = utcNow ?? (delegate { return DateTime.UtcNow; });
            _hostProbe = hostProbe ?? DeepSeekHostProbe.IsRunning;
            HttpMessageHandler h = handler ?? CreateHandler();
            _http = new HttpClient(h, true);
            try { _http.Timeout = TimeSpan.FromMilliseconds(-1); } catch { }
        }

        private static HttpClientHandler CreateHandler()
        {
            var h = new HttpClientHandler();
            h.AllowAutoRedirect = false;
            h.AutomaticDecompression = DecompressionMethods.GZip | DecompressionMethods.Deflate;
            h.UseCookies = false;
            return h;
        }

        public async Task<QuotaSnapshot> ReadAsync(CancellationToken cancellation)
        {
            await _readGate.WaitAsync(cancellation).ConfigureAwait(false);
            try
            {
                if (_disposed) return Fail(SnapshotStatus.Unavailable, "disposed", 0);
                cancellation.ThrowIfCancellationRequested();
                return await ReadCoreAsync(cancellation).ConfigureAwait(false);
            }
            finally { _readGate.Release(); }
        }

        private async Task<QuotaSnapshot> ReadCoreAsync(CancellationToken cancellation)
        {
            bool hostAlive;
            try { hostAlive = _hostProbe(); } catch { hostAlive = false; }
            if (!hostAlive) return Fail(SnapshotStatus.Unavailable, "host_not_running", DeepSeekProtocol.HostDownRetrySeconds);

            DateTime now = UtcNow();
            DateTime notBefore = _runtime.GetRetryNotBeforeUtc();
            if (now < notBefore)
            {
                int remain = (int)Math.Ceiling((notBefore - now).TotalSeconds);
                if (remain < 1) remain = 1;
                return Fail(SnapshotStatus.Unavailable, "backoff", remain);
            }

            DeepSeekCredentialReadResult read = DeepSeekCredentialReader.ReadFile(_credentialPath);
            if (read.Status == DeepSeekCredentialStatus.Missing) return Fail(SnapshotStatus.NotLoggedIn, "no_credential", 0);
            if (read.Status != DeepSeekCredentialStatus.Ok || read.Grant == null)
                return Fail(SnapshotStatus.IdentityUnconfirmed, "credential_invalid", 0);
            DeepSeekGrant grant = read.Grant;
            if (grant.Version != 1 || string.IsNullOrEmpty(grant.Token))
                return Fail(SnapshotStatus.IdentityUnconfirmed, "credential_invalid", 0);
            if (!string.Equals(grant.Issuer, DeepSeekProtocol.OfficialOrigin, StringComparison.OrdinalIgnoreCase))
                return Fail(SnapshotStatus.IdentityUnconfirmed, "untrusted_issuer", 0);

            string tokenHash = Sha256Hex(grant.Token);
            string fingerprint = null;
            lock (_sync)
            {
                if (string.Equals(_cachedTokenHash, tokenHash, StringComparison.Ordinal)) fingerprint = _cachedFingerprint;
            }

            if (string.IsNullOrEmpty(fingerprint))
            {
                HttpCapture profile = await GetAsync(DeepSeekProtocol.OriginUrl(DeepSeekProtocol.ProfilePath),
                    grant.Token, cancellation, DeepSeekProtocol.ProfileTimeoutMs).ConfigureAwait(false);
                if (profile.Timeout) return Fail(SnapshotStatus.IdentityUnconfirmed, "identity_timeout", 0);
                if (profile.Failed) return Fail(SnapshotStatus.IdentityUnconfirmed, profile.ErrorCode ?? "identity_failed", 0);
                if (profile.Status == 401) return Fail(SnapshotStatus.AuthInvalid, "auth_invalid", 0);
                if (profile.Status == 429)
                {
                    int sec = ApplyRateLimit(profile.RetryAfterSeconds);
                    return Fail(SnapshotStatus.IdentityUnconfirmed, "rate_limited", sec);
                }
                if (profile.Status >= 300 && profile.Status < 400)
                    return Fail(SnapshotStatus.IdentityUnconfirmed, "redirect_refused", 0);
                if (profile.Status < 200 || profile.Status >= 300)
                    return Fail(SnapshotStatus.IdentityUnconfirmed, "identity_http_" + profile.Status.ToString(CultureInfo.InvariantCulture), 0);
                DeepSeekProfileParseResult parsedProfile = DeepSeekBalanceParser.ParseProfile(profile.Body);
                if (parsedProfile.Outcome == DeepSeekParseOutcome.AuthInvalid) return Fail(SnapshotStatus.AuthInvalid, "auth_invalid", 0);
                if (parsedProfile.Outcome != DeepSeekParseOutcome.Ok || string.IsNullOrEmpty(parsedProfile.AccountId))
                    return Fail(SnapshotStatus.IdentityUnconfirmed, "identity_unconfirmed", 0);
                fingerprint = Sha256Hex("deepseek-account-id:" + parsedProfile.AccountId);
                lock (_sync)
                {
                    _cachedTokenHash = tokenHash;
                    _cachedFingerprint = fingerprint;
                }
            }

            HttpCapture balance = await GetAsync(DeepSeekProtocol.OriginUrl(DeepSeekProtocol.BalancePath),
                grant.Token, cancellation, DeepSeekProtocol.BalanceTimeoutMs).ConfigureAwait(false);
            if (balance.Timeout) return Fail(SnapshotStatus.Timeout, "balance_timeout", 0);
            if (balance.Failed) return Fail(SnapshotStatus.Unavailable, balance.ErrorCode ?? "balance_request_failed", 0);
            if (balance.Status == 401) return Fail(SnapshotStatus.AuthInvalid, "auth_invalid", 0);
            if (balance.Status == 429)
            {
                int sec = ApplyRateLimit(balance.RetryAfterSeconds);
                return Fail(SnapshotStatus.Unavailable, "rate_limited", sec);
            }
            if (balance.Status >= 300 && balance.Status < 400) return Fail(SnapshotStatus.Unavailable, "redirect_refused", 0);
            if (balance.Status < 200 || balance.Status >= 300)
                return Fail(SnapshotStatus.Unavailable, "balance_http_" + balance.Status.ToString(CultureInfo.InvariantCulture), 0);

            DeepSeekBalanceParseResult parsed = DeepSeekBalanceParser.ParseBalance(balance.Body);
            if (parsed.Outcome == DeepSeekParseOutcome.AuthInvalid) return Fail(SnapshotStatus.AuthInvalid, "auth_invalid", 0);
            if (parsed.Outcome == DeepSeekParseOutcome.NoCny) return Fail(SnapshotStatus.Unavailable, "cny_missing", 0);
            if (parsed.Outcome != DeepSeekParseOutcome.Ok) return Fail(SnapshotStatus.Unavailable, "balance_invalid", 0);

            DateTime observed = UtcNow();
            return BuildSuccess(parsed.TotalCny, parsed.TotalCnyRaw, fingerprint, observed);
        }

        private async Task<HttpCapture> GetAsync(string url, string token, CancellationToken cancellation, int timeoutMs)
        {
            var capture = new HttpCapture();
            using (var timeoutCts = new CancellationTokenSource())
            using (var linked = CancellationTokenSource.CreateLinkedTokenSource(cancellation, timeoutCts.Token))
            {
                timeoutCts.CancelAfter(timeoutMs);
                lock (_sync) { _activeCts = linked; }
                try
                {
                    using (var req = new HttpRequestMessage(HttpMethod.Get, url))
                    {
                        AddHeaders(req, token);
                        using (HttpResponseMessage resp = await _http.SendAsync(req, HttpCompletionOption.ResponseHeadersRead, linked.Token).ConfigureAwait(false))
                        {
                            capture.Status = (int)resp.StatusCode;
                            capture.RetryAfterSeconds = ReadRetryAfter(resp);
                            if (resp.Content == null) { capture.Body = ""; return capture; }
                            long? len = resp.Content.Headers.ContentLength;
                            if (len.HasValue && len.Value > DeepSeekProtocol.MaxResponseBytes)
                            {
                                capture.Failed = true;
                                capture.ErrorCode = "body_too_large";
                                return capture;
                            }
                            using (Stream stream = await resp.Content.ReadAsStreamAsync().ConfigureAwait(false))
                            using (var ms = new MemoryStream())
                            {
                                byte[] buffer = new byte[8192];
                                while (true)
                                {
                                    int read = await stream.ReadAsync(buffer, 0, buffer.Length, linked.Token).ConfigureAwait(false);
                                    if (read <= 0) break;
                                    if (ms.Length + read > DeepSeekProtocol.MaxResponseBytes)
                                    {
                                        capture.Failed = true;
                                        capture.ErrorCode = "body_too_large";
                                        capture.Body = null;
                                        return capture;
                                    }
                                    ms.Write(buffer, 0, read);
                                }
                                capture.Body = Encoding.UTF8.GetString(ms.ToArray());
                            }
                            return capture;
                        }
                    }
                }
                catch (OperationCanceledException)
                {
                    if (cancellation.IsCancellationRequested) throw;
                    if (timeoutCts.IsCancellationRequested) { capture.Timeout = true; return capture; }
                    // SuspendAsync cancelled this request without the caller leaving; let PetCore discard it as cancelled.
                    throw new OperationCanceledException(linked.Token);
                }
                catch (Exception ex)
                {
                    capture.Failed = true;
                    capture.ErrorCode = "network_" + ex.GetType().Name;
                    return capture;
                }
                finally
                {
                    lock (_sync) { if (object.ReferenceEquals(_activeCts, linked)) _activeCts = null; }
                }
            }
        }

        private void AddHeaders(HttpRequestMessage req, string token)
        {
            req.Headers.TryAddWithoutValidation("x-dsh-auth-token", token);
            req.Headers.TryAddWithoutValidation("x-client-bundle-id", "");
            req.Headers.TryAddWithoutValidation("x-client-platform", "desktop-win");
            req.Headers.TryAddWithoutValidation("x-client-version", DeepSeekProtocol.ClientVersion);
            req.Headers.TryAddWithoutValidation("x-client-locale", DeepSeekProtocol.ClientLocale);
            int offset = (int)TimeZoneInfo.Local.GetUtcOffset(_utcNow()).TotalSeconds;
            req.Headers.TryAddWithoutValidation("x-client-timezone-offset", offset.ToString(CultureInfo.InvariantCulture));
            req.Headers.TryAddWithoutValidation("accept", "*/*");
            req.Headers.TryAddWithoutValidation("accept-language", "*");
            req.Headers.TryAddWithoutValidation("sec-fetch-mode", "cors");
            req.Headers.TryAddWithoutValidation("user-agent", DeepSeekProtocol.UserAgent);
        }

        private int ReadRetryAfter(HttpResponseMessage response)
        {
            try
            {
                RetryConditionHeaderValue ra = response.Headers.RetryAfter;
                if (ra != null)
                {
                    if (ra.Delta.HasValue) return (int)Math.Ceiling(ra.Delta.Value.TotalSeconds);
                    if (ra.Date.HasValue) return (int)Math.Ceiling((ra.Date.Value - UtcNow()).TotalSeconds);
                }
            }
            catch { }
            return 0;
        }

        private int ApplyRateLimit(int retryAfterSeconds)
        {
            int sec = retryAfterSeconds > 0 ? retryAfterSeconds : DeepSeekProtocol.DefaultRateLimitBackoffSeconds;
            if (sec < 1) sec = 1;
            try { _runtime.SetRetryNotBeforeUtc(UtcNow().AddSeconds(sec)); } catch { }
            return sec;
        }

        private DateTime UtcNow()
        {
            DateTime now = _utcNow();
            return now.Kind == DateTimeKind.Utc ? now : now.ToUniversalTime();
        }

        private QuotaSnapshot BuildSuccess(decimal total, string totalRaw, string fingerprint, DateTime observed)
        {
            var snap = new QuotaSnapshot
            {
                AgentId = DeepSeekProtocol.AgentId,
                ScopeKey = "deepseek-account:" + fingerprint,
                ModeKey = "deepseek-cny",
                ObservedAtUtc = observed,
                Status = SnapshotStatus.Ok
            };
            snap.Metrics.Add(new MetricValue
            {
                Key = DeepSeekProtocol.MetricBalance, Label = "余额", Unit = "¥", Value = (double)total,
                RawValue = totalRaw, ValueKind = "balance", Status = MetricStatus.Ok
            });
            snap.Metrics.Add(new MetricValue
            {
                Key = DeepSeekProtocol.MetricTodayRecorded, Label = "今日已记", Unit = "¥", Value = 0d,
                RawValue = "0", ValueKind = "recorded", Status = MetricStatus.Ok
            });
            snap.RawMetrics[DeepSeekProtocol.MetricBalance] = totalRaw;
            snap.RawMetrics[DeepSeekProtocol.MetricTodayRecorded] = "0";
            snap.Info[DeepSeekProtocol.InfoWalletFingerprint] = fingerprint;
            string stamp = observed.ToString("o", CultureInfo.InvariantCulture);
            snap.Info[DeepSeekProtocol.InfoLastSuccessAtUtc] = stamp;
            snap.Info[DeepSeekProtocol.InfoDayStartedAtUtc] = stamp;
            return snap;
        }

        private QuotaSnapshot Fail(SnapshotStatus status, string errorCode, int retryAfterSeconds)
        {
            var snap = new QuotaSnapshot
            {
                AgentId = DeepSeekProtocol.AgentId,
                ScopeKey = "deepseek-account",
                ModeKey = "deepseek-cny",
                ObservedAtUtc = UtcNow(),
                Status = status,
                ErrorCode = errorCode ?? "",
                RetryAfterSeconds = retryAfterSeconds
            };
            return snap;
        }

        public Task SuspendAsync()
        {
            lock (_sync)
            {
                if (_activeCts != null)
                {
                    try { _activeCts.Cancel(); } catch { }
                }
            }
            return Task.FromResult(0);
        }

        public void Dispose()
        {
            if (_disposed) return;
            _disposed = true;
            lock (_sync)
            {
                if (_activeCts != null) { try { _activeCts.Cancel(); } catch { } }
            }
            try { _http.Dispose(); } catch { }
            try { _readGate.Dispose(); } catch { }
        }

        private static string Sha256Hex(string text)
        {
            using (SHA256 sha = SHA256.Create())
            {
                byte[] bytes = sha.ComputeHash(Encoding.UTF8.GetBytes(text ?? ""));
                var sb = new StringBuilder(bytes.Length * 2);
                for (int i = 0; i < bytes.Length; i++) sb.Append(bytes[i].ToString("x2", CultureInfo.InvariantCulture));
                return sb.ToString();
            }
        }
    }
}
