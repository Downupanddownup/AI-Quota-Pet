using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Net;
using System.Net.Http;
using System.Text;
using System.Threading;
using System.Threading.Tasks;

namespace AiQuotaPet.Agents.Kimi.Data
{
    public sealed class KimiHttpException : Exception
    {
        public int StatusCode { get; private set; }
        public KimiHttpException(int statusCode) : base("HTTP " + statusCode.ToString(CultureInfo.InvariantCulture))
        {
            StatusCode = statusCode;
        }
    }

    public sealed class KimiAuthManager
    {
        private static readonly HttpClient Http = CreateHttp();
        private static readonly Encoding L1 = Encoding.GetEncoding(28591);
        private readonly SemaphoreSlim _oauthSem = new SemaphoreSlim(1, 1);
        private readonly SemaphoreSlim _desktopSem = new SemaphoreSlim(1, 1);
        private int _kcFailUntilTick;
        private string _kcSelfAt;
        private double _kcSelfExp;
        private string _selfToken;
        private double _selfTokenExp;

        private static HttpClient CreateHttp()
        {
            try { ServicePointManager.SecurityProtocol |= SecurityProtocolType.Tls12; } catch { }
            return new HttpClient { Timeout = TimeSpan.FromSeconds(15) };
        }

        private static string Get(string name, string fallback)
        {
            string v = Environment.GetEnvironmentVariable(name);
            return string.IsNullOrEmpty(v) ? fallback : v;
        }

        public static string KimiLsDir
        {
            get { return Get("DSHPET_KIMI_LS", Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "kimi-desktop", "Local Storage", "leveldb")); }
        }

        public static string KimiStatsUrl
        {
            get { return Get("DSHPET_KIMI_URL", "https://www.kimi.com/apiv2/kimi.gateway.membership.v2.MembershipService/GetSubscriptionStats"); }
        }

        public static string KimiUsagesUrl
        {
            get { return Get("DSHPET_KIMI_USAGES_URL", "https://api.kimi.com/coding/v1/usages"); }
        }

        public static string KimiRefreshUrl
        {
            get { return Get("DSHPET_KIMI_REFRESH_URL", "https://auth.kimi.com/api/account.gateway.v1.AuthService/RefreshToken"); }
        }

        public static string KimiCodeOAuthTokenUrl
        {
            get
            {
                string explicitUrl = Get("DSHPET_KIMI_OAUTH_URL", "");
                if (!string.IsNullOrEmpty(explicitUrl)) return explicitUrl;
                string host = Get("KIMI_CODE_OAUTH_HOST", Get("KIMI_OAUTH_HOST", "https://auth.kimi.com"));
                return host.TrimEnd('/') + "/api/oauth/token";
            }
        }

        public static string KimiCodeOAuthClientId
        {
            get { return Get("DSHPET_KIMI_OAUTH_CLIENT", "17e5f671-d194-4dfb-9706-5516cb48c098"); }
        }

        public static string KimiCodeCredsPath
        {
            get { return Get("DSHPET_KIMI_CODE_CREDS", Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".kimi-code", "credentials", "kimi-code.json")); }
        }

        public async Task<string> FetchUsagesAsync(string key, CancellationToken ct)
        {
            using (var req = new HttpRequestMessage(HttpMethod.Get, KimiUsagesUrl))
            {
                req.Headers.TryAddWithoutValidation("Authorization", "Bearer " + key);
                req.Headers.TryAddWithoutValidation("Accept", "application/json");
                using (var resp = await Http.SendAsync(req, ct).ConfigureAwait(false))
                {
                    string body = await resp.Content.ReadAsStringAsync().ConfigureAwait(false);
                    if (!resp.IsSuccessStatusCode) throw new KimiHttpException((int)resp.StatusCode);
                    return body;
                }
            }
        }

        private async Task<string> FetchDesktopStatsAsync(string token, CancellationToken ct)
        {
            using (var req = new HttpRequestMessage(HttpMethod.Post, KimiStatsUrl))
            {
                req.Headers.TryAddWithoutValidation("Authorization", "Bearer " + token);
                req.Headers.TryAddWithoutValidation("Accept", "application/json");
                req.Headers.TryAddWithoutValidation("Connect-Protocol-Version", "1");
                req.Content = new StringContent("{}", Encoding.UTF8, "application/json");
                using (var resp = await Http.SendAsync(req, ct).ConfigureAwait(false))
                {
                    string body = await resp.Content.ReadAsStringAsync().ConfigureAwait(false);
                    if (!resp.IsSuccessStatusCode) throw new KimiHttpException((int)resp.StatusCode);
                    return body;
                }
            }
        }

        public async Task<string> FetchDesktopReadingAsync(string token, CancellationToken ct)
        {
            return await FetchDesktopStatsAsync(token, ct).ConfigureAwait(false);
        }

        private async Task<string> RefreshDesktopTokenAsync(string refreshToken, CancellationToken ct)
        {
            using (var req = new HttpRequestMessage(HttpMethod.Post, KimiRefreshUrl))
            {
                req.Headers.TryAddWithoutValidation("Accept", "application/json");
                req.Headers.TryAddWithoutValidation("Connect-Protocol-Version", "1");
                req.Content = new StringContent("{\"refreshToken\":\"" + KimiJson.JsonEsc(refreshToken) + "\"}", Encoding.UTF8, "application/json");
                using (var resp = await Http.SendAsync(req, ct).ConfigureAwait(false))
                {
                    string txt = await resp.Content.ReadAsStringAsync().ConfigureAwait(false);
                    if (!resp.IsSuccessStatusCode) throw new KimiHttpException((int)resp.StatusCode);
                    string at = KimiJson.JsonStringAfter(txt, "\"accessToken\"", 0);
                    if (string.IsNullOrEmpty(at)) throw new InvalidOperationException("no accessToken in refresh response");
                    return at;
                }
            }
        }

        private sealed class OAuthRefreshResult
        {
            public bool Ok;
            public int Status;
            public string AccessToken;
            public string RefreshToken;
            public double ExpUnix;
            public long ExpiresIn;
        }

        private async Task<OAuthRefreshResult> OAuthRefreshHttpAsync(string rt, CancellationToken ct)
        {
            var result = new OAuthRefreshResult();
            string body = "client_id=" + Uri.EscapeDataString(KimiCodeOAuthClientId) +
                          "&grant_type=refresh_token&refresh_token=" + Uri.EscapeDataString(rt);
            using (var req = new HttpRequestMessage(HttpMethod.Post, KimiCodeOAuthTokenUrl))
            {
                req.Headers.TryAddWithoutValidation("Accept", "application/json");
                req.Headers.TryAddWithoutValidation("User-Agent", "kimi-code-probe/1.0");
                req.Headers.TryAddWithoutValidation("X-Msh-Platform", "Windows");
                req.Headers.TryAddWithoutValidation("X-Msh-Version", "1.0.0");
                try
                {
                    string devFile = Path.GetFullPath(Path.Combine(KimiCodeCredsPath, "..", "..", "device_id"));
                    if (File.Exists(devFile))
                    {
                        string did = File.ReadAllText(devFile, Encoding.UTF8).Trim();
                        if (did.Length > 0) req.Headers.TryAddWithoutValidation("X-Msh-Device-Id", did);
                    }
                }
                catch { }
                req.Content = new StringContent(body, Encoding.UTF8, "application/x-www-form-urlencoded");
                using (var resp = await Http.SendAsync(req, ct).ConfigureAwait(false))
                {
                    string txt = await resp.Content.ReadAsStringAsync().ConfigureAwait(false);
                    result.Status = (int)resp.StatusCode;
                    if (!resp.IsSuccessStatusCode) return result;
                    result.AccessToken = KimiJson.JsonStringAfter(txt, "\"access_token\"", 0);
                    result.RefreshToken = KimiJson.JsonStringAfter(txt, "\"refresh_token\"", 0);
                    result.ExpiresIn = (long)KimiJson.JsonNumberAfter(txt, "\"expires_in\"", 0);
                    result.ExpUnix = KimiJson.NowUnix() + (result.ExpiresIn > 0 ? result.ExpiresIn : 900);
                    result.Ok = !string.IsNullOrEmpty(result.AccessToken);
                    return result;
                }
            }
        }

        public static bool PersistKimiCodeCreds(string path, string rtUsed, string atNew, string rtNew, double expNew, long expiresIn)
        {
            string cur = KimiJson.ReadTextShared(path);
            if (cur == null || KimiJson.JsonStringAfter(cur, "\"refresh_token\"", 0) != rtUsed) return false;
            string scope = KimiJson.JsonStringAfter(cur, "\"scope\"", 0) ?? "kimi-code";
            string ttype = KimiJson.JsonStringAfter(cur, "\"token_type\"", 0) ?? "Bearer";
            long expLong = (long)expNew;
            long expIn = expiresIn > 0 ? expiresIn : 900;
            string json = "{\"access_token\":\"" + KimiJson.JsonEsc(atNew) + "\",\"refresh_token\":\"" +
                          KimiJson.JsonEsc(string.IsNullOrEmpty(rtNew) ? rtUsed : rtNew) +
                          "\",\"expires_at\":" + expLong.ToString(CultureInfo.InvariantCulture) +
                          ",\"scope\":\"" + KimiJson.JsonEsc(scope) + "\",\"token_type\":\"" + KimiJson.JsonEsc(ttype) +
                          "\",\"expires_in\":" + expIn.ToString(CultureInfo.InvariantCulture) + "}";
            string tmp = path + ".pet-" + Guid.NewGuid().ToString("N") + ".tmp";
            try
            {
                File.WriteAllBytes(tmp, new UTF8Encoding(false).GetBytes(json));
                string check = KimiJson.ReadTextShared(path);
                if (check == null || KimiJson.JsonStringAfter(check, "\"refresh_token\"", 0) != rtUsed) return false;
                try { File.Replace(tmp, path, null); }
                catch { File.Copy(tmp, path, true); }
                return true;
            }
            catch
            {
                return false;
            }
            finally
            {
                try { if (File.Exists(tmp)) File.Delete(tmp); } catch { }
            }
        }

        public async Task<string> ReadKimiCodeOAuthTokenAsync(bool forceRefresh, CancellationToken ct)
        {
            string p = KimiCodeCredsPath;
            string raw = KimiJson.ReadTextShared(p);
            if (raw == null) return null;
            double now = KimiJson.NowUnix();
            string at = KimiJson.JsonStringAfter(raw, "\"access_token\"", 0);
            string rt = KimiJson.JsonStringAfter(raw, "\"refresh_token\"", 0);
            double exp = KimiJson.JsonNumberAfter(raw, "\"expires_at\"", 0);
            if (!forceRefresh && !string.IsNullOrEmpty(at) && !double.IsNaN(exp) && exp > now + 60) return at;
            if (string.IsNullOrEmpty(rt)) return null;

            await _oauthSem.WaitAsync(ct).ConfigureAwait(false);
            try
            {
                now = KimiJson.NowUnix();
                raw = KimiJson.ReadTextShared(p);
                if (raw == null) return null;
                at = KimiJson.JsonStringAfter(raw, "\"access_token\"", 0);
                rt = KimiJson.JsonStringAfter(raw, "\"refresh_token\"", 0);
                exp = KimiJson.JsonNumberAfter(raw, "\"expires_at\"", 0);
                if (!forceRefresh && !string.IsNullOrEmpty(at) && !double.IsNaN(exp) && exp > now + 60) return at;
                if (string.IsNullOrEmpty(rt)) return null;
                if (!forceRefresh && _kcFailUntilTick != 0 && unchecked(Environment.TickCount - _kcFailUntilTick) < 0)
                {
                    if (_kcSelfAt != null && _kcSelfExp > now + 20) return _kcSelfAt;
                    return null;
                }

                var r = await OAuthRefreshHttpAsync(rt, ct).ConfigureAwait(false);
                if (!r.Ok)
                {
                    if (r.Status == 400 || r.Status == 401)
                    {
                        await Task.Delay(400, ct).ConfigureAwait(false);
                        string disk = KimiJson.ReadTextShared(p);
                        if (disk != null)
                        {
                            string drt = KimiJson.JsonStringAfter(disk, "\"refresh_token\"", 0);
                            string dat = KimiJson.JsonStringAfter(disk, "\"access_token\"", 0);
                            double dexp = KimiJson.JsonNumberAfter(disk, "\"expires_at\"", 0);
                            if (!string.IsNullOrEmpty(drt) && drt != rt && !string.IsNullOrEmpty(dat) &&
                                !double.IsNaN(dexp) && dexp > now + 20)
                            {
                                _kcSelfAt = dat; _kcSelfExp = dexp;
                                return dat;
                            }
                        }
                    }
                    _kcFailUntilTick = unchecked(Environment.TickCount + 45000);
                    return null;
                }

                _kcFailUntilTick = 0;
                bool wrote = PersistKimiCodeCreds(p, rt, r.AccessToken, r.RefreshToken, r.ExpUnix, r.ExpiresIn);
                string finalAt = r.AccessToken;
                double finalExp = r.ExpUnix;
                if (!wrote)
                {
                    string diskNow = KimiJson.ReadTextShared(p);
                    if (diskNow != null)
                    {
                        string drt = KimiJson.JsonStringAfter(diskNow, "\"refresh_token\"", 0);
                        string dat = KimiJson.JsonStringAfter(diskNow, "\"access_token\"", 0);
                        double dexp = KimiJson.JsonNumberAfter(diskNow, "\"expires_at\"", 0);
                        if (!string.IsNullOrEmpty(drt) && drt != rt && !string.IsNullOrEmpty(dat) &&
                            !double.IsNaN(dexp) && dexp > now + 20)
                        {
                            finalAt = dat; finalExp = dexp;
                        }
                    }
                }
                _kcSelfAt = finalAt; _kcSelfExp = finalExp;
                return finalAt;
            }
            finally { _oauthSem.Release(); }
        }

        public async Task<string> ReadDesktopTokenAsync(CancellationToken ct)
        {
            string explicitToken = Get("DSHPET_KIMI_TOKEN", "");
            if (!string.IsNullOrEmpty(explicitToken)) return explicitToken;

            string ignoredRefresh;
            string bestRefresh = ScanLeveldb(out ignoredRefresh);
            await _desktopSem.WaitAsync(ct).ConfigureAwait(false);
            try
            {
                double now = KimiJson.NowUnix();
                string freshBest = ScanLeveldb(out bestRefresh);
                if (!string.IsNullOrEmpty(freshBest)) return freshBest;
                if (_selfToken != null && _selfTokenExp > now + 20) return _selfToken;
                if (!string.IsNullOrEmpty(bestRefresh) && KimiJson.JwtExp(bestRefresh) > now + 60)
                {
                    string fresh = await RefreshDesktopTokenAsync(bestRefresh, ct).ConfigureAwait(false);
                    _selfToken = fresh;
                    _selfTokenExp = KimiJson.JwtExp(fresh);
                    return fresh;
                }
                return null;
            }
            finally { _desktopSem.Release(); }
        }

        private static string ScanLeveldb(out string bestRefresh)
        {
            bestRefresh = null;
            string dir = KimiLsDir;
            if (!Directory.Exists(dir)) return null;
            string[] files;
            try { files = Directory.GetFiles(dir); } catch { return null; }
            Array.Sort(files, delegate(string a, string b)
            {
                return File.GetLastWriteTimeUtc(b).CompareTo(File.GetLastWriteTimeUtc(a));
            });

            double now = KimiJson.NowUnix();
            long bestRefreshExp = 0;
            foreach (string f in files)
            {
                try
                {
                    var fi = new FileInfo(f);
                    if (fi.Length == 0 || fi.Length > 8L * 1024 * 1024) continue;
                    byte[] bytes = KimiJson.ReadShared(f);
                    List<string> at = FindLsValues(bytes, "access_token");
                    List<string> rt = FindLsValues(bytes, "refresh_token");
                    if (at.Count == 0) at = HarvestTokens(bytes, "access_token");
                    if (rt.Count == 0) rt = HarvestTokens(bytes, "refresh_token");
                    string fileBest = null;
                    long fileBestExp = 0;
                    foreach (string tok in at)
                    {
                        if (KimiJson.JwtTyp(tok) == "refresh") continue;
                        long exp = KimiJson.JwtExp(tok);
                        if (exp <= now + 20) continue;
                        if (exp > fileBestExp) { fileBestExp = exp; fileBest = tok; }
                    }
                    foreach (string r in rt)
                    {
                        long rexp = KimiJson.JwtExp(r);
                        if (rexp > bestRefreshExp) { bestRefreshExp = rexp; bestRefresh = r; }
                    }
                    if (fileBest != null) return fileBest;
                }
                catch { }
            }
            return null;
        }

        private static int ReadVarint(byte[] b, ref int i)
        {
            int val = 0, shift = 0;
            while (i < b.Length)
            {
                byte c = b[i++];
                val |= (c & 0x7F) << shift;
                if ((c & 0x80) == 0) return val;
                shift += 7;
                if (shift > 35) break;
            }
            return -1;
        }

        private static string DecodeLsValue(byte[] v)
        {
            if (v.Length == 0) return "";
            if (v.Length >= 4 && v[1] == 0 && v[0] != 0) return Encoding.Unicode.GetString(v);
            if (v[0] == 0)
            {
                int n = v.Length - 1;
                if (n % 2 != 0) n--;
                return n <= 0 ? "" : Encoding.Unicode.GetString(v, 1, n);
            }
            if (v[0] == 1) return Encoding.UTF8.GetString(v, 1, v.Length - 1);
            return Encoding.UTF8.GetString(v);
        }

        private static List<string> FindLsValues(byte[] b, string key)
        {
            var found = new List<string>();
            byte[] k = Encoding.UTF8.GetBytes(key);
            for (int i = 0; i + k.Length < b.Length; i++)
            {
                if (b[i] != k[0]) continue;
                bool same = true;
                for (int j = 1; j < k.Length; j++) if (b[i + j] != k[j]) { same = false; break; }
                if (!same) continue;
                int p = i + k.Length;
                int len = ReadVarint(b, ref p);
                if (len <= 0 || len > 8192 || p + len > b.Length) continue;
                byte[] v = new byte[len];
                Array.Copy(b, p, v, 0, len);
                string sVal = DecodeLsValue(v);
                if (sVal.Length >= 40 && sVal.StartsWith("eyJ")) found.Add(sVal);
                i += k.Length - 1;
            }
            return found;
        }

        private static List<string> HarvestTokens(byte[] b, string key)
        {
            var found = new List<string>();
            string text = L1.GetString(b);
            int at = 0;
            while (at < text.Length)
            {
                at = text.IndexOf(key, at, StringComparison.Ordinal);
                if (at < 0) break;
                int start = at + key.Length;
                int win = Math.Min(text.Length - start, 2000);
                if (win > 60)
                {
                    string seg = text.Substring(start, win);
                    string hit = FirstJwt(seg) ?? FirstJwt(WideToNarrow(seg));
                    if (hit != null) found.Add(hit);
                }
                at = start;
            }
            return found;
        }

        private static string WideToNarrow(string s)
        {
            var sb = new StringBuilder(s.Length / 2 + 1);
            for (int i = 0; i + 1 < s.Length; i += 2)
            {
                if (s[i + 1] != '\0') return s;
                sb.Append(s[i]);
            }
            return sb.ToString();
        }

        private static string FirstJwt(string s)
        {
            int i = s.IndexOf("eyJ", StringComparison.Ordinal);
            while (i >= 0)
            {
                int j = i, dots = 0;
                while (j < s.Length)
                {
                    char c = s[j];
                    bool ok = (c >= 'A' && c <= 'Z') || (c >= 'a' && c <= 'z') ||
                              (c >= '0' && c <= '9') || c == '_' || c == '-' || c == '.';
                    if (!ok) break;
                    if (c == '.') dots++;
                    j++;
                }
                if (dots == 2 && j - i >= 60) return s.Substring(i, j - i);
                i = s.IndexOf("eyJ", i + 3, StringComparison.Ordinal);
            }
            return null;
        }
    }
}
