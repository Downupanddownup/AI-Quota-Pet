using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Imaging;
using System.Globalization;
using System.IO;
using System.Net;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using AiQuotaPet.Agents.Codex;
using AiQuotaPet.Agents.DeepSeek;
using AiQuotaPet.Agents.DeepSeek.Data;
using AiQuotaPet.Agents.DeepSeek.Policy;
using AiQuotaPet.Agents.DeepSeek.View;
using AiQuotaPet.Agents.Kimi;
using AiQuotaPet.Contracts;
using AiQuotaPet.Core;
using AiQuotaPet.Presentation;
using AiQuotaPet.Rules;
using AiQuotaPet.Storage;

namespace AiQuotaPet.Tests
{
    internal static class DeepSeekTests
    {
        public static void RunAll(Action<bool, string> c, string tempRoot, string assetsDir)
        {
            string root = Path.Combine(tempRoot, "deepseek-tests");
            Directory.CreateDirectory(root);
            TestCredentialAndParsing(c, root);
            TestProvider(c, root);
            TestPolicyAndLedger(c, root);
            TestCoreIntegration(c, root, assetsDir);
            TestQuickSwitchAndVisibility(c, root, assetsDir);
            TestViewAndPreview(c, root, assetsDir);
            TestBoardFormatTiers(c);
            TestIsolationAndSettings(c, root, assetsDir);
        }

        // ---------------- parsing / credentials ----------------

        private static void TestCredentialAndParsing(Action<bool, string> c, string root)
        {
            string dir = Path.Combine(root, "parsing");
            Directory.CreateDirectory(dir);
            string token = FakeToken();
            string credPath = Path.Combine(dir, ".credentials.yaml");
            File.WriteAllText(credPath, CredentialYaml(token, DeepSeekProtocol.OfficialOrigin));
            DeepSeekCredentialReadResult cred = DeepSeekCredentialReader.ReadFile(credPath);
            c(cred.Status == DeepSeekCredentialStatus.Ok && cred.Grant != null && cred.Grant.Token == token &&
              cred.Grant.Version == 1 && cred.Grant.Issuer == DeepSeekProtocol.OfficialOrigin,
              "DeepSeek credential reader reads the one grant record without touching refs/other records");

            File.WriteAllText(credPath, "version: 1\nrefs:\n  OTHER: x\nrecords:\n  other/record:\n    kind: grant\n    payload:\n      token: nope\n");
            c(DeepSeekCredentialReader.ReadFile(credPath).Status == DeepSeekCredentialStatus.Missing,
                "missing DeepSeek grant is reported as Missing");
            File.WriteAllText(credPath, CredentialYaml(token, DeepSeekProtocol.OfficialOrigin, "api-key", 1));
            c(DeepSeekCredentialReader.ReadFile(credPath).Status == DeepSeekCredentialStatus.Invalid,
                "record with wrong kind is rejected");

            DeepSeekBalanceParseResult ok = DeepSeekBalanceParser.ParseBalance(BalanceEnvelope(
                "{\"normal_wallets\":[{\"currency\":\"CNY\",\"balance\":\"81.9478256400000000\"},{\"currency\":\"USD\",\"balance\":\"3.50\"}],\"bonus_wallets\":[{\"currency\":\"CNY\",\"balance\":\"0.2972684400000000\"}]}"));
            c(ok.Outcome == DeepSeekParseOutcome.Ok && ok.TotalCny == 82.24509408m,
                "balance parser sums CNY recharge and bonus wallets and ignores USD");
            c(DeepSeekBalanceParser.ParseBalance("{\"code\":40003}").Outcome == DeepSeekParseOutcome.AuthInvalid,
                "top-level 40003 is authorization invalid");
            c(DeepSeekBalanceParser.ParseBalance(BalanceEnvelope("{\"normal_wallets\":[{\"currency\":\"USD\",\"balance\":\"1\"}],\"bonus_wallets\":[]}")).Outcome == DeepSeekParseOutcome.NoCny,
                "no CNY wallet is NoCny, never zero/exhausted");
            c(DeepSeekBalanceParser.ParseBalance("<html>429</html>").Outcome == DeepSeekParseOutcome.Failed,
                "non-JSON balance body is a failure");
            c(DeepSeekBalanceParser.ParseBalance(BalanceEnvelope("{\"normal_wallets\":[{\"currency\":\"CNY\",\"balance\":\"NaN\"}],\"bonus_wallets\":[]}")).Outcome == DeepSeekParseOutcome.Failed,
                "malformed decimal is rejected");

            DeepSeekProfileParseResult profile = DeepSeekBalanceParser.ParseProfile(ProfileJson("acct-1"));
            c(profile.Outcome == DeepSeekParseOutcome.Ok && profile.AccountId == "acct-1", "profile parser keeps only stable id");
            c(DeepSeekBalanceParser.ParseProfile(ProfileJson(null)).Outcome != DeepSeekParseOutcome.Ok, "missing account id is not confirmed identity");

            c(DeepSeekHostProbe.IsMainCommandLine("\"C:\\App\\DeepSeek Harness.exe\" --updated"), "Harness main process classifier accepts the main executable");
            c(!DeepSeekHostProbe.IsMainCommandLine("\"DeepSeek Harness.exe\" --type=renderer --user-data-dir=x"), "renderer helper is not the host");
            c(!DeepSeekHostProbe.IsMainCommandLine("\"DeepSeek Harness.exe\" --type=utility --utility-sub-type=network.mojom.NetworkService"), "utility helper is not the host");
            c(!DeepSeekHostProbe.IsMainCommandLine("\"DeepSeek Harness.exe\" --expose-internals \"C:\\x\\app.asar\\dsh\""), "DSH host helper is not the user-facing main process");
            c(!DeepSeekHostProbe.IsMainCommandLine("\"DeepSeek Harness.exe\" \"C:\\x\\resources\\app.asar\\dsh\\index.js\""), "app.asar child is not the main process");
        }

        // ---------------- provider ----------------

        private static void TestProvider(Action<bool, string> c, string root)
        {
            string dir = Path.Combine(root, "provider");
            Directory.CreateDirectory(dir);
            string token = FakeToken();
            string credPath = Path.Combine(dir, ".credentials.yaml");
            File.WriteAllText(credPath, CredentialYaml(token, DeepSeekProtocol.OfficialOrigin));

            int profileCalls = 0, balanceCalls = 0;
            var handler = new DeepSeekTestHttpHandler(delegate(HttpRequestMessage req)
            {
                string path = req.RequestUri.AbsolutePath;
                if (path.EndsWith("/auth-api/v0/users/current", StringComparison.Ordinal)) { profileCalls++; return JsonResp(200, ProfileJson("acct-1")); }
                if (path.EndsWith("/api/v0/users/get_user_summary", StringComparison.Ordinal)) { balanceCalls++; return JsonResp(200, BalanceEnvelope("{\"normal_wallets\":[{\"currency\":\"CNY\",\"balance\":\"82.94\"}],\"bonus_wallets\":[{\"currency\":\"CNY\",\"balance\":\"0.30\"}]}")); }
                return JsonResp(404, "{}");
            });
            DateTime now = new DateTime(2027, 1, 1, 7, 0, 0, DateTimeKind.Utc);
            using (var provider = new DeepSeekQuotaProvider(Path.Combine(dir, "run"), credPath, delegate { return now; }, handler, delegate { return true; }))
            {
                QuotaSnapshot snap = provider.ReadAsync(CancellationToken.None).GetAwaiter().GetResult();
                c(snap.Status == SnapshotStatus.Ok && snap.GetMetric(DeepSeekProtocol.MetricBalance).RawValue == "83.24",
                    "provider reads recharge+bonus as exact CNY total");
                c(profileCalls == 1 && balanceCalls == 1, "provider confirms identity once then queries balance");
                c(handler.Requests.Count == 2 && handler.Requests[0].Url.StartsWith(DeepSeekProtocol.OfficialOrigin, StringComparison.Ordinal) &&
                  handler.Requests[1].Url.StartsWith(DeepSeekProtocol.OfficialOrigin, StringComparison.Ordinal) && profileCalls == 1 && balanceCalls == 1,
                    "provider only calls the fixed official platform origin (profile then balance)");
                TestRequestInfo first = handler.Requests[0];
                c(Header(first, "x-dsh-auth-token") == token && Header(first, "x-client-platform") == "desktop-win" &&
                  Header(first, "x-client-version") == DeepSeekProtocol.ClientVersion && Header(first, "x-client-locale") == "zh_CN" &&
                  Header(first, "user-agent") == "node" && Header(first, "accept") == "*/*",
                    "provider sends DSH-style identity headers without logging them");
                c(!string.IsNullOrEmpty(Value(snap.Info, DeepSeekProtocol.InfoWalletFingerprint)) &&
                  !ContainsToken(snap, token), "provider stores only an opaque wallet fingerprint, never the token");
                QuotaSnapshot again = provider.ReadAsync(CancellationToken.None).GetAwaiter().GetResult();
                c(again.Status == SnapshotStatus.Ok && profileCalls == 1 && balanceCalls == 2, "identity is cached while balance is re-read");
            }

            // untrusted issuer: never send the token anywhere
            string badCred = Path.Combine(dir, "untrusted.yaml");
            File.WriteAllText(badCred, CredentialYaml(token, "https://evil.example"));
            var unusedHandler = new DeepSeekTestHttpHandler(delegate(HttpRequestMessage req) { return JsonResp(200, "{}"); });
            using (var provider = new DeepSeekQuotaProvider(Path.Combine(dir, "run-untrusted"), badCred, null, unusedHandler, delegate { return true; }))
            {
                QuotaSnapshot snap = provider.ReadAsync(CancellationToken.None).GetAwaiter().GetResult();
                c(snap.Status == SnapshotStatus.IdentityUnconfirmed && snap.ErrorCode == "untrusted_issuer" && unusedHandler.Requests.Count == 0,
                    "untrusted issuer is rejected before any network request");
            }

            // missing credential and host-down never touch the network
            string missingCred = Path.Combine(dir, "missing.yaml");
            var noCredHandler = new DeepSeekTestHttpHandler(delegate(HttpRequestMessage req) { return JsonResp(200, "{}"); });
            using (var provider = new DeepSeekQuotaProvider(Path.Combine(dir, "run-nocred"), missingCred, null, noCredHandler, delegate { return true; }))
            {
                QuotaSnapshot snap = provider.ReadAsync(CancellationToken.None).GetAwaiter().GetResult();
                c(snap.Status == SnapshotStatus.NotLoggedIn && snap.ErrorCode == "no_credential" && noCredHandler.Requests.Count == 0,
                    "missing credential is NotLoggedIn with no request");
            }
            var downHandler = new DeepSeekTestHttpHandler(delegate(HttpRequestMessage req) { return JsonResp(200, "{}"); });
            using (var provider = new DeepSeekQuotaProvider(Path.Combine(dir, "run-down"), credPath, null, downHandler, delegate { return false; }))
            {
                QuotaSnapshot snap = provider.ReadAsync(CancellationToken.None).GetAwaiter().GetResult();
                c(snap.Status == SnapshotStatus.Unavailable && snap.ErrorCode == "host_not_running" && snap.RetryAfterSeconds == 2 && downHandler.Requests.Count == 0,
                    "host not running stops before credential read and asks for a short local recheck, no network");
            }

            // 401 and top-level 40003 are authorization failures
            var h401 = new DeepSeekTestHttpHandler(delegate(HttpRequestMessage req)
            {
                if (req.RequestUri.AbsolutePath.EndsWith("/users/current", StringComparison.Ordinal)) return JsonResp(200, ProfileJson("acct-401"));
                return JsonResp(401, "{}");
            });
            using (var provider = new DeepSeekQuotaProvider(Path.Combine(dir, "run-401"), credPath, null, h401, delegate { return true; }))
            {
                QuotaSnapshot snap = provider.ReadAsync(CancellationToken.None).GetAwaiter().GetResult();
                c(snap.Status == SnapshotStatus.AuthInvalid && snap.ErrorCode == "auth_invalid", "HTTP 401 on balance is AuthInvalid");
            }
            var h40003 = new DeepSeekTestHttpHandler(delegate(HttpRequestMessage req) { return JsonResp(200, "{\"code\":40003}"); });
            using (var provider = new DeepSeekQuotaProvider(Path.Combine(dir, "run-40003"), credPath, null, h40003, delegate { return true; }))
            {
                QuotaSnapshot snap = provider.ReadAsync(CancellationToken.None).GetAwaiter().GetResult();
                c(snap.Status == SnapshotStatus.AuthInvalid, "top-level 40003 on profile is AuthInvalid");
            }

            // CNY missing / identity failure
            var hNoCny = new DeepSeekTestHttpHandler(delegate(HttpRequestMessage req)
            {
                if (req.RequestUri.AbsolutePath.EndsWith("/users/current", StringComparison.Ordinal)) return JsonResp(200, ProfileJson("acct-nocny"));
                return JsonResp(200, BalanceEnvelope("{\"normal_wallets\":[{\"currency\":\"USD\",\"balance\":\"1\"}],\"bonus_wallets\":[]}"));
            });
            using (var provider = new DeepSeekQuotaProvider(Path.Combine(dir, "run-nocny"), credPath, null, hNoCny, delegate { return true; }))
            {
                QuotaSnapshot snap = provider.ReadAsync(CancellationToken.None).GetAwaiter().GetResult();
                c(snap.Status == SnapshotStatus.Unavailable && snap.ErrorCode == "cny_missing" && !snap.HasUsableMetrics,
                    "no confirmable CNY reading is Unavailable, not zero/exhausted");
            }
            var hIdentityFail = new DeepSeekTestHttpHandler(delegate(HttpRequestMessage req) { return JsonResp(500, "{}"); });
            using (var provider = new DeepSeekQuotaProvider(Path.Combine(dir, "run-idfail"), credPath, null, hIdentityFail, delegate { return true; }))
            {
                QuotaSnapshot snap = provider.ReadAsync(CancellationToken.None).GetAwaiter().GetResult();
                c(snap.Status == SnapshotStatus.IdentityUnconfirmed && !snap.HasUsableMetrics, "profile failure becomes IdentityUnconfirmed, shown as dash");
            }

            // redirect and 429 cooldown
            var hRedirect = new DeepSeekTestHttpHandler(delegate(HttpRequestMessage req)
            {
                if (req.RequestUri.AbsolutePath.EndsWith("/users/current", StringComparison.Ordinal)) return JsonResp(200, ProfileJson("acct-redir"));
                var resp = new HttpResponseMessage(HttpStatusCode.Found);
                resp.Headers.Location = new Uri("https://evil.example/steal");
                return resp;
            });
            using (var provider = new DeepSeekQuotaProvider(Path.Combine(dir, "run-redir"), credPath, null, hRedirect, delegate { return true; }))
            {
                QuotaSnapshot snap = provider.ReadAsync(CancellationToken.None).GetAwaiter().GetResult();
                c(snap.Status == SnapshotStatus.Unavailable && snap.ErrorCode == "redirect_refused" && hRedirect.Requests.Count == 2,
                    "redirect response is refused and never followed");
            }

            DateTime clock = new DateTime(2027, 1, 1, 7, 0, 0, DateTimeKind.Utc);
            int profile429 = 0, balance429 = 0;
            var h429 = new DeepSeekTestHttpHandler(delegate(HttpRequestMessage req)
            {
                if (req.RequestUri.AbsolutePath.EndsWith("/users/current", StringComparison.Ordinal)) { profile429++; return JsonResp(200, ProfileJson("acct-429")); }
                balance429++;
                if (balance429 == 1) return RateLimitedResp(5);
                return JsonResp(200, BalanceEnvelope("{\"normal_wallets\":[{\"currency\":\"CNY\",\"balance\":\"50.00\"}],\"bonus_wallets\":[]}"));
            });
            string run429 = Path.Combine(dir, "run-429");
            using (var provider = new DeepSeekQuotaProvider(run429, credPath, delegate { return clock; }, h429, delegate { return true; }))
            {
                QuotaSnapshot r1 = provider.ReadAsync(CancellationToken.None).GetAwaiter().GetResult();
                c(r1.Status == SnapshotStatus.Unavailable && r1.ErrorCode == "rate_limited" && r1.RetryAfterSeconds == 5,
                    "first 429 enters cooldown and reports Retry-After");
                c(profile429 == 1 && balance429 == 1, "429 happened after identity confirmation");
                var restartHandler = new DeepSeekTestHttpHandler(delegate(HttpRequestMessage req) { return JsonResp(200, "{}"); });
                using (var providerRestart = new DeepSeekQuotaProvider(run429, credPath, delegate { return clock; }, restartHandler, delegate { return true; }))
                {
                    QuotaSnapshot rr = providerRestart.ReadAsync(CancellationToken.None).GetAwaiter().GetResult();
                    c(rr.Status == SnapshotStatus.Unavailable && rr.ErrorCode == "backoff" && restartHandler.Requests.Count == 0,
                        "persisted cooldown is honored after the data module restarts, with no network");
                }
                clock = clock.AddSeconds(2);
                QuotaSnapshot r2 = provider.ReadAsync(CancellationToken.None).GetAwaiter().GetResult();
                c(r2.Status == SnapshotStatus.Unavailable && r2.ErrorCode == "backoff" && r2.RetryAfterSeconds >= 2 && balance429 == 1,
                    "cooldown blocks balance network and reports remaining wait");
                clock = clock.AddSeconds(5);
                QuotaSnapshot r3 = provider.ReadAsync(CancellationToken.None).GetAwaiter().GetResult();
                c(r3.Status == SnapshotStatus.Ok && r3.GetMetric(DeepSeekProtocol.MetricBalance).RawValue == "50.00" && balance429 == 2,
                    "after cooldown the next read succeeds without identity re-fetch");
            }
        }

        // ---------------- policy + ledger ----------------

        private static void TestPolicyAndLedger(Action<bool, string> c, string root)
        {
            string dir = Path.Combine(root, "policy");
            Directory.CreateDirectory(dir);
            DateTime t0 = new DateTime(2027, 1, 1, 7, 0, 0, DateTimeKind.Utc);

            // baseline, normal drop, entry suppression, recharge clears nothing, next drop animates
            string path1 = Path.Combine(dir, "ledger-1.json");
            var pol1 = new DeepSeekQuotaPolicy(20m, new DeepSeekLedger(path1));
            QuotaDecision d = pol1.Evaluate(null, MakeSnap("100.00", t0, "fp1"));
            c(d.State == SustainedState.Normal && d.IsBaselineOnly && !d.HasConsumption, "first read builds baseline without consumption");
            QuotaSnapshot s2 = MakeSnap("99.40", t0.AddSeconds(30), "fp1");
            d = pol1.Evaluate(null, s2);
            c(d.HasConsumption && d.Deltas.Count == 1 && Math.Abs(d.Deltas[0].Delta - 0.60) < 1e-9 && Today(s2) == "0.60",
                "same-day drop adds exact decimal difference and triggers consumption");
            pol1.OnAgentActivated();
            QuotaSnapshot s3 = MakeSnap("99.00", t0.AddSeconds(60), "fp1");
            d = pol1.Evaluate(null, s3);
            c(Today(s3) == "1.00" && !d.HasConsumption, "catch-up after activation posts the difference but suppresses blink");
            QuotaSnapshot s4 = MakeSnap("99.10", t0.AddSeconds(90), "fp1");
            d = pol1.Evaluate(null, s4);
            c(Today(s4) == "1.00" && !d.HasConsumption && d.State == SustainedState.Normal, "recharge raises baseline without reducing cumulative and without consumption");
            QuotaSnapshot s5 = MakeSnap("98.60", t0.AddSeconds(120), "fp1");
            d = pol1.Evaluate(null, s5);
            c(Today(s5) == "1.50" && d.HasConsumption && Math.Abs(d.Deltas[0].Delta - 0.50) < 1e-9, "drop after recharge compares to the new baseline and animates");

            // thresholds, exhaustion, recovery above threshold
            string path2 = Path.Combine(dir, "ledger-2.json");
            var pol2 = new DeepSeekQuotaPolicy(20m, new DeepSeekLedger(path2));
            QuotaSnapshot b = MakeSnap("20.00", t0, "fp2"); d = pol2.Evaluate(null, b);
            c(d.State == SustainedState.Normal, "exactly 20.00 CNY is normal");
            QuotaSnapshot l = MakeSnap("19.99", t0.AddSeconds(30), "fp2"); d = pol2.Evaluate(null, l);
            c(d.State == SustainedState.Low, "19.99 CNY is low");
            QuotaSnapshot up = MakeSnap("20.00", t0.AddSeconds(60), "fp2"); d = pol2.Evaluate(null, up);
            c(d.State == SustainedState.Normal && !d.HasConsumption, "recharging back to 20.00 clears low state");
            QuotaSnapshot zero = MakeSnap("0.00", t0.AddSeconds(90), "fp2"); d = pol2.Evaluate(null, zero);
            c(d.State == SustainedState.Exhausted, "confirmed zero is exhausted");
            QuotaSnapshot up2 = MakeSnap("25.00", t0.AddSeconds(120), "fp2"); d = pol2.Evaluate(null, up2);
            c(d.State == SustainedState.Normal && !d.HasConsumption, "recharge from zero clears exhausted state");

            // failure recovery suppresses blink but posts difference; auth failure carries over
            string path3 = Path.Combine(dir, "ledger-3.json");
            var pol3 = new DeepSeekQuotaPolicy(20m, new DeepSeekLedger(path3));
            pol3.Evaluate(null, MakeSnap("100.00", t0, "fp3"));
            QuotaDecision fail = pol3.Evaluate(null, QuotaSnapshot.Failed("deepseek", SnapshotStatus.AuthInvalid, "auth_invalid"));
            c(fail.State == SustainedState.Offline, "auth failure policy state is offline");
            QuotaSnapshot rec = MakeSnap("95.00", t0.AddSeconds(60), "fp3");
            d = pol3.Evaluate(null, rec);
            c(Today(rec) == "5.00" && !d.HasConsumption && d.State == SustainedState.Normal, "first success after failure posts catch-up without blink");

            // duplicate and out-of-order results
            string path4 = Path.Combine(dir, "ledger-4.json");
            var pol4 = new DeepSeekQuotaPolicy(20m, new DeepSeekLedger(path4));
            pol4.Evaluate(null, MakeSnap("100.00", t0, "fp4"));
            QuotaSnapshot a1 = MakeSnap("99.00", t0.AddSeconds(30), "fp4"); pol4.Evaluate(null, a1);
            QuotaSnapshot dup = MakeSnap("99.00", t0.AddSeconds(30), "fp4"); d = pol4.Evaluate(null, dup);
            c(Today(dup) == "1.00" && !d.HasConsumption, "duplicate timestamp does not count twice");
            QuotaSnapshot newer = MakeSnap("98.00", t0.AddSeconds(60), "fp4"); pol4.Evaluate(null, newer);
            QuotaSnapshot stale = MakeSnap("97.50", t0.AddSeconds(45), "fp4"); d = pol4.Evaluate(null, stale);
            c(Today(stale) == "2.00" && Balance(stale) == "98.00" && !d.HasConsumption,
                "older out-of-order response neither overwrites newer value nor counts twice");

            // micro deductions: 10 x 0.001 = 0.010, persisted across ledger reload
            string path5 = Path.Combine(dir, "ledger-5.json");
            var pol5 = new DeepSeekQuotaPolicy(20m, new DeepSeekLedger(path5));
            pol5.Evaluate(null, MakeSnap("82.940", t0, "fp5"));
            decimal run = 82.940m;
            DateTime tx = t0;
            QuotaSnapshot lastMicro = null;
            for (int i = 0; i < 10; i++)
            {
                tx = tx.AddSeconds(30);
                run -= 0.001m;
                QuotaSnapshot ms = MakeSnap(run.ToString(CultureInfo.InvariantCulture), tx, "fp5");
                pol5.Evaluate(null, ms);
                lastMicro = ms;
            }
            c(decimal.Parse(Today(lastMicro), CultureInfo.InvariantCulture) == 0.01m, "ten micro deductions of 0.001 accumulate to 0.01 (no 0.004 tolerance)");
            var pol5b = new DeepSeekQuotaPolicy(20m, new DeepSeekLedger(path5));
            QuotaSnapshot afterReload = MakeSnap((run - 0.001m).ToString(CultureInfo.InvariantCulture), tx.AddSeconds(30), "fp5");
            d = pol5b.Evaluate(null, afterReload);
            c(decimal.Parse(Today(afterReload), CultureInfo.InvariantCulture) == 0.011m && !d.HasConsumption,
                "ledger persists exact cumulative and first success after restart posts catch-up without blink");

            // cross-day reset and cross-identity scope
            string path6 = Path.Combine(dir, "ledger-6.json");
            var pol6 = new DeepSeekQuotaPolicy(20m, new DeepSeekLedger(path6));
            DateTime d1 = new DateTime(2027, 1, 1, 23, 50, 0, DateTimeKind.Local).ToUniversalTime();
            DateTime d2 = new DateTime(2027, 1, 2, 0, 10, 0, DateTimeKind.Local).ToUniversalTime();
            pol6.Evaluate(null, MakeSnap("100.00", d1, "fp6a"));
            QuotaSnapshot nextDay = MakeSnap("50.00", d2, "fp6a"); d = pol6.Evaluate(null, nextDay);
            c(Today(nextDay) == "0" && !d.HasConsumption && d.State == SustainedState.Normal, "new local day rebuilds baseline and starts today at zero");
            QuotaSnapshot otherWallet = MakeSnap("30.00", d2.AddSeconds(30), "fp6b"); d = pol6.Evaluate(null, otherWallet);
            c(Today(otherWallet) == "0" && !d.HasConsumption && d.State == SustainedState.Normal,
                "different wallet fingerprint starts a separate scope without cross-identity catch-up");

            // successful read for a new wallet must not clear the other wallet's history
            string ledgerText = File.ReadAllText(path6);
            c(ledgerText.Contains("fp6a") && ledgerText.Contains("fp6b"), "ledger keeps both wallet scopes");
        }

        // ---------------- core integration ----------------

        private static void TestCoreIntegration(Action<bool, string> c, string root, string assetsDir)
        {
            string dir = Path.Combine(root, "core");
            Directory.CreateDirectory(dir);
            var mod = new DeepSeekCoreTestModule(Path.Combine(dir, "ledger.json"));
            var beta = new FakeAgentModule("beta", "乙", "Beta.exe", true);
            beta.Provider.SetFallback(FakeQuotaProvider.MakeSnap("beta", 30, 30), 10);
            mod.Provider.SetFallback(MakeSnap("100.00", DateTime.UtcNow, "fp-core"), 10);
            using (var core = new PetCore(new List<IAgentModule> { mod, beta }, new ExactProcessMatcher(), new AssetSource(assetsDir),
                new SettingsStore(Path.Combine(dir, "settings.json"))) { AutoRefreshEnabled = false })
            {
                core.StartupSelect("deepseek");
                c(WaitUntil(delegate { return core.GetFrameSnapshot() != null && !core.GetFrameSnapshot().IsUpdating; }, 2000), "DeepSeek core baseline load completes");
                CharacterFrame f = core.GetFrameSnapshot();
                c(Balance(f.Snapshot) == "100.00" && Today(f.Snapshot) == "0", "core displays provider balance and baseline today=0");

                mod.Provider.SetFallback(MakeSnap("99.50", DateTime.UtcNow, "fp-core"), 10);
                core.RefreshCurrentNow();
                c(WaitUntil(delegate { return !core.GetFrameSnapshot().IsUpdating; }, 2000), "drop refresh completes");
                f = core.GetFrameSnapshot();
                c(Today(f.Snapshot) == "0.50" && f.ShortAction == ShortActionKind.Consume, "core invokes consume on an accepted drop");

                Thread.Sleep(250); // let the short consume action finish
                mod.Provider.SetFallback(MakeSnap("99.00", DateTime.UtcNow, "fp-core"), 10);
                core.OnWindowFacts(MakeWin("Beta.exe", 0x2222));
                Thread.Sleep(40);
                core.OnWindowFacts(MakeWin("DeepSeek Harness.exe", 0x1111));
                c(WaitUntil(delegate { return core.CurrentAgentId == "deepseek" && !core.GetFrameSnapshot().IsUpdating; }, 2000), "switch back refresh completes");
                f = core.GetFrameSnapshot();
                c(Today(f.Snapshot) == "1.00" && f.ShortAction != ShortActionKind.Consume, "switch-back posts catch-up but does not replay blink");

                mod.Provider.SetFallback(QuotaSnapshot.Failed("deepseek", SnapshotStatus.IdentityUnconfirmed, "identity_unconfirmed"), 10);
                core.RefreshCurrentNow();
                c(WaitUntil(delegate { return !core.GetFrameSnapshot().IsUpdating; }, 2000), "identity failure refresh completes");
                f = core.GetFrameSnapshot();
                c(f.State == SustainedState.Offline && !f.Snapshot.HasUsableMetrics, "identity-unconfirmed hides old balance instead of showing a stale wallet");

                mod.Provider.SetFallback(QuotaSnapshot.Failed("deepseek", SnapshotStatus.AuthInvalid, "auth_invalid"), 10);
                core.RefreshCurrentNow();
                c(WaitUntil(delegate { return !core.GetFrameSnapshot().IsUpdating; }, 2000), "auth-invalid refresh completes");
                f = core.GetFrameSnapshot();
                c(f.State == SustainedState.Offline && !f.Snapshot.HasUsableMetrics, "auth-invalid also hides old balance");

                mod.Provider.SetFallback(QuotaSnapshot.Failed("deepseek", SnapshotStatus.Unavailable, "host_not_running"), 10);
                core.RefreshCurrentNow();
                c(WaitUntil(delegate { return !core.GetFrameSnapshot().IsUpdating; }, 2000), "transient failure refresh completes");
                f = core.GetFrameSnapshot();
                c(f.State == SustainedState.Offline && f.IsStale && f.Snapshot.HasUsableMetrics && Balance(f.Snapshot) == "99.00" &&
                  !string.IsNullOrEmpty(Value(f.Snapshot.Info, DeepSeekProtocol.InfoLastSuccessAtUtc)),
                    "transient failure keeps old value and its independent last-success timestamp");

                mod.Provider.SetFallback(MakeSnap("98.00", DateTime.UtcNow, "fp-core"), 10);
                core.RefreshCurrentNow();
                c(WaitUntil(delegate { return !core.GetFrameSnapshot().IsUpdating; }, 2000), "recovery refresh completes");
                f = core.GetFrameSnapshot();
                c(Today(f.Snapshot) == "2.00" && f.ShortAction != ShortActionKind.Consume && f.State == SustainedState.Normal,
                    "failure recovery posts catch-up without replaying blink");
            }
        }

        // ---------------- quick switch / visibility ----------------

        private static void TestQuickSwitchAndVisibility(Action<bool, string> c, string root, string assetsDir)
        {
            string dir = Path.Combine(root, "race");
            Directory.CreateDirectory(dir);
            var pa = new HangingProvider();
            var pb = new HangingProvider();
            var ma = new HangingModule("alpha", "Alpha.exe", pa);
            var mb = new HangingModule("beta", "Beta.exe", pb);
            pa.SetFallback(FakeQuotaProvider.MakeSnap("alpha", 20, 30), 10);
            pb.SetFallback(FakeQuotaProvider.MakeSnap("beta", 30, 30), 10);
            using (var core = new PetCore(new List<IAgentModule> { ma, mb }, new ExactProcessMatcher(), new AssetSource(assetsDir),
                new SettingsStore(Path.Combine(dir, "settings.json"))) { AutoRefreshEnabled = false })
            {
                core.StartupSelect("alpha");
                c(WaitUntil(delegate { return !core.GetFrameSnapshot().IsUpdating; }, 2000), "quick-switch baseline read completes");
                c(pa.TotalCalls == 1, "baseline provider call count is one");

                pa.SetFallback(FakeQuotaProvider.MakeSnap("alpha", 50, 30), 700); // deliberately ignores cancellation
                core.RefreshCurrentNow(); // slow alpha request in flight
                Thread.Sleep(60);
                core.OnWindowFacts(MakeWin("Beta.exe", 0x220022));
                Thread.Sleep(20);
                pa.SetFallback(FakeQuotaProvider.MakeSnap("alpha", 12, 30), 20);
                core.OnWindowFacts(MakeWin("Alpha.exe", 0x110011)); // back while IsUpdating is still true
                bool gotFresh = WaitUntil(delegate { return pa.TotalCalls >= 3 && !core.GetFrameSnapshot().IsUpdating; }, 2500);
                CharacterFrame f = core.GetFrameSnapshot();
                c(gotFresh && core.CurrentAgentId == "alpha" && Math.Abs(f.Snapshot.GetMetric("long_used").Value.Value - 12) < 1e-9,
                    "rebuild pending auto refresh after cancelled in-flight read; fresh result arrives without 30s wait");
                c(pa.TotalCalls == 3, "late old result does not trigger a duplicate read");

                // hidden window must not issue a new provider read
                int beforeHide = pa.TotalCalls;
                core.SetWindowVisible(false);
                core.RefreshCurrentNow();
                Thread.Sleep(80);
                c(pa.TotalCalls == beforeHide, "manual refresh while the pet window is hidden performs no provider read");
                core.SetWindowVisible(true);
                c(WaitUntil(delegate { return pa.TotalCalls > beforeHide && !core.GetFrameSnapshot().IsUpdating; }, 2000),
                    "showing the pet again actively refreshes the current role");
            }

            // RetryAfterSeconds hint drives a quick auto retry when the host comes back.
            string dirRetry = Path.Combine(root, "race-retry");
            Directory.CreateDirectory(dirRetry);
            var pr = new HangingProvider();
            var mr = new HangingModule("alpha", "Alpha.exe", pr);
            QuotaSnapshot hostDown = QuotaSnapshot.Failed("alpha", SnapshotStatus.Unavailable, "host_not_running");
            hostDown.RetryAfterSeconds = 1;
            pr.SetFallback(hostDown, 10);
            using (var core = new PetCore(new List<IAgentModule> { mr }, new ExactProcessMatcher(), new AssetSource(assetsDir),
                new SettingsStore(Path.Combine(dirRetry, "settings.json"))) { AutoRefreshEnabled = true })
            {
                core.StartupSelect("alpha");
                c(WaitUntil(delegate { return !core.GetFrameSnapshot().IsUpdating; }, 2000), "host-down failure is applied");
                pr.SetFallback(FakeQuotaProvider.MakeSnap("alpha", 25, 30), 10);
                bool retried = false;
                DateTime end = DateTime.UtcNow.AddMilliseconds(2800);
                while (DateTime.UtcNow < end)
                {
                    core.Tick();
                    if (pr.TotalCalls >= 2 && !core.GetFrameSnapshot().IsUpdating)
                    {
                        retried = true;
                        break;
                    }
                    Thread.Sleep(40);
                }
                c(retried && core.GetFrameSnapshot().Snapshot.GetMetric("long_used").Value.Value == 25,
                    "RetryAfterSeconds hint schedules a quick auto retry after the host returns (no 30s wait)");
            }
        }

        // ---------------- view / preview / summary ----------------

        private static void TestViewAndPreview(Action<bool, string> c, string root, string assetsDir)
        {
            string dir = Path.Combine(root, "view");
            Directory.CreateDirectory(dir);

            // Asset isolation: release copies must match the GPT-delivered bytes.
            string sourceImages = Path.GetFullPath(Path.Combine(assetsDir, "..", "..", "..", "need", "鲸鱼娘程序设计", "GPT差分草稿", "run-01", "images"));
            string[] names = { "normal", "consume", "low", "offline", "fallback" };
            bool hashesOk = true;
            bool sourceAvailable = Directory.Exists(sourceImages);
            foreach (string n in names)
            {
                string a = Path.Combine(assetsDir, "deepseek", "default", "images", n + ".png");
                if (!File.Exists(a)) { hashesOk = false; continue; }
                if (sourceAvailable)
                {
                    string b = Path.Combine(sourceImages, n + ".png");
                    if (!File.Exists(b) || Sha256File(a) != Sha256File(b)) hashesOk = false;
                }
            }
            c(hashesOk, "DeepSeek release images exist and match GPT delivered bytes" + (sourceAvailable ? "" : " (source dir unavailable, existence only)"));

            var module = new DeepSeekModule(20, Path.Combine(dir, "data"));
            var catalog = new SkinCatalog();
            var assets = new AssetSource(assetsDir);
            var skins = catalog.GetSkins(assets, module, true);
            c(skins.Count >= 1 && skins[0].SkinId == "default" && skins[0].IsAvailable && skins[0].Renderer == "deepseek-balance" &&
              skins[0].CanvasWidth == 1789 && skins[0].CanvasHeight == 1318 && Math.Abs(skins[0].BodyCenterX - 894.5f) < 0.01f,
                "DeepSeek default skin is discovered with its own renderer and geometry");

            using (var view = new DeepSeekCharacterView(assets))
            {
                Bitmap normal = RenderView(view, MakeViewFrame("82.94", "1.20", false, SustainedState.Normal, ShortActionKind.None, 0f));
                Bitmap longAmount = RenderView(view, MakeViewFrame("12345.67", "123.45", false, SustainedState.Normal, ShortActionKind.None, 0f));
                Bitmap mirrored = RenderView(view, MakeViewFrame("82.94", "1.20", true, SustainedState.Normal, ShortActionKind.None, 0f));
                Bitmap low = RenderView(view, MakeViewFrame("12.34", "0.80", false, SustainedState.Low, ShortActionKind.None, 0f));
                Bitmap offline = RenderView(view, MakeViewFrame(null, null, false, SustainedState.Offline, ShortActionKind.None, 0f));
                Bitmap consume = RenderView(view, MakeViewFrame("82.94", "1.20", false, SustainedState.Normal, ShortActionKind.Consume, 0.4f));
                c(CountNonTransparent(normal) > 10000 && CountNonTransparent(longAmount) > 10000 && CountNonTransparent(mirrored) > 10000,
                    "DeepSeek view renders real skin pixels at 340-high for normal, long amount and mirror");
                c(CountDiff(normal, longAmount) > 100, "view draws different tablet amounts for different balances");
                c(CountDiff(normal, mirrored) > 1000, "mirrored view differs from unmirrored view");
                c(CountNonTransparent(low) > 10000 && CountNonTransparent(offline) > 10000 && CountNonTransparent(consume) > 10000,
                    "low, offline and consume states render");
                c(view.HasUsableSkinFrame, "view reports usable skin frame after drawing");
                normal.Dispose(); longAmount.Dispose(); mirrored.Dispose(); low.Dispose(); offline.Dispose(); consume.Dispose();
            }

            // real (non-preview) summary and hover use exact amounts and the full wording
            var realFrame = MakeViewFrame("82.94", "1.20", false, SustainedState.Normal, ShortActionKind.None, 0f);
            realFrame.IsTestMode = false;
            string summary = module.BuildSummary(realFrame);
            string hover = module.BuildHoverText(realFrame);
            c(summary.Contains("¥82.94") && summary.Contains("今日已记") && summary.Contains("¥1.20") && !summary.Contains("%"),
                "DeepSeek tray summary uses module-owned currency text, not legacy percentages");
            c(hover.Contains("今日已记") && hover.Contains("按同日钱包余额下降估算，含其他应用对该钱包的消耗") && hover.Contains("余额：¥82.94"),
                "DeepSeek hover text contains full label and accounting caveat");

            using (var core = new PetCore(new List<IAgentModule> { new DeepSeekModule(20, Path.Combine(dir, "preview-data")) },
                new ExactProcessMatcher(), new AssetSource(assetsDir), new SettingsStore(Path.Combine(dir, "preview-settings.json"))) { AutoRefreshEnabled = false })
            {
                IList<PreviewMenuItem> items = core.GetPreviewMenuItems();
                bool ownItems = items.Count >= 8;
                foreach (PreviewMenuItem item in items)
                {
                    if (item.Label.Contains("周剩余") || item.Label.Contains("5小时") || item.Label.Contains("Codex")) ownItems = false;
                }
                c(ownItems, "DeepSeek preview menu is module-owned and has no Codex percentage wording");
                core.PreviewScenarioForAgent("deepseek", "normal");
                CharacterFrame pf = core.GetFrameSnapshot();
                c(core.IsPreviewActive && pf.IsTestMode && pf.Snapshot.AgentId == "deepseek" && Balance(pf.Snapshot) == "82.94" &&
                  core.GetAgentUiSummary(pf).Contains("测试预览") && core.GetAgentUiHoverText().Contains("今日已记"),
                    "DeepSeek preview renders its own currency sample and UI text");
                using (var bmp = new Bitmap(462, 340, PixelFormat.Format32bppArgb))
                using (var ds = new DrawSurface(bmp))
                {
                    ds.Clear();
                    core.DrawCurrent(ds);
                    c(CountNonTransparent(bmp) > 10000, "core draws DeepSeek preview through its real view");
                }
                core.PreviewScenarioForAgent("deepseek", "offline");
                c(core.GetFrameSnapshot().IsTestMode && core.GetFrameSnapshot().State == SustainedState.Offline, "DeepSeek offline preview works");
                core.ExitPreview();
            }
        }

        // ---------------- board tiered currency format ----------------

        private static void TestBoardFormatTiers(Action<bool, string> c)
        {
            c(DeepSeekUiText.FormatBoardBalance(82.94m) == "¥82.94" &&
              DeepSeekUiText.FormatBoardBalance(999.99m) == "¥999.99",
                "board balance keeps exact two decimals below 1000");
            c(DeepSeekUiText.FormatBoardBalance(1000m) == "¥1.00K" &&
              DeepSeekUiText.FormatBoardBalance(1314m) == "¥1.31K" &&
              DeepSeekUiText.FormatBoardBalance(1315m) == "¥1.32K" &&
              DeepSeekUiText.FormatBoardBalance(12340m) == "¥12.3K",
                "board balance uses fixed-length K tiers for thousands");
            c(DeepSeekUiText.FormatBoardBalance(100000m) == "¥100K" &&
              DeepSeekUiText.FormatBoardBalance(300100m) == "¥300K" &&
              DeepSeekUiText.FormatBoardBalance(1234567m) == "¥1.23M",
                "board balance uses integer K for hundred-thousands and M for millions");
            c(DeepSeekUiText.FormatBoardToday(45.2m) == "¥45.20" &&
              DeepSeekUiText.FormatBoardToday(123.45m) == "¥123.45" &&
              DeepSeekUiText.FormatBoardToday(1234m) == "¥1.23K",
                "board today keeps exact decimals for normal amounts and tiers only for extreme values");
            c(DeepSeekUiText.FormatYuan(1234.5m) == "¥1,234.50",
                "exact FormatYuan for hover and summary remains unchanged");
        }

        // ---------------- isolation / settings ----------------

        private static void TestIsolationAndSettings(Action<bool, string> c, string root, string assetsDir)
        {
            string dir = Path.Combine(root, "isolation");
            Directory.CreateDirectory(dir);

            // Missing DeepSeek art must not disable Kimi/Codex.
            string noDeep = Path.Combine(dir, "assets-no-deepseek");
            CopyDir(assetsDir, noDeep);
            string deepDeep = Path.Combine(noDeep, "deepseek");
            if (Directory.Exists(deepDeep)) Directory.Delete(deepDeep, true);
            var deepMod1 = new DeepSeekModule(20, Path.Combine(dir, "deep-data-1"));
            using (var core = new PetCore(new List<IAgentModule> { new KimiModule(10), new CodexModule(10, false), deepMod1 },
                new ExactProcessMatcher(), new AssetSource(noDeep), new SettingsStore(Path.Combine(dir, "no-deep-settings.json"))) { AutoRefreshEnabled = false })
            {
                c(core.GetSkinMenuItems("kimi", false).Count > 0 && core.GetSkinMenuItems("codex", false).Count > 0 &&
                  core.GetAgentRuntimeDisabledReason("kimi").Length == 0 && core.GetAgentRuntimeDisabledReason("codex").Length == 0,
                    "missing DeepSeek art leaves Kimi and Codex skins available");
                c(core.GetAgentRuntimeDisabledReason("deepseek").Length > 0 && !core.IsAgentEnabled("deepseek"),
                    "missing DeepSeek art disables only the whale-girl role");
            }

            // Corrupt only DeepSeek default layout: role falls back to healthy sibling skin (v2), other roles unaffected.
            string badDeep = Path.Combine(dir, "assets-bad-deepseek-layout");
            CopyDir(assetsDir, badDeep);
            File.WriteAllText(Path.Combine(badDeep, "deepseek", "default", "layout.json"), "{not valid json");
            using (var core = new PetCore(new List<IAgentModule> { new KimiModule(10), new CodexModule(10, false), new DeepSeekModule(20, Path.Combine(dir, "deep-data-2")) },
                new ExactProcessMatcher(), new AssetSource(badDeep), new SettingsStore(Path.Combine(dir, "bad-deep-settings.json"))) { AutoRefreshEnabled = false })
            {
                c(core.GetAgentRuntimeDisabledReason("codex").Length == 0 && core.GetAgentRuntimeDisabledReason("kimi").Length == 0 &&
                  core.GetAgentRuntimeDisabledReason("deepseek").Length == 0 && core.IsAgentEnabled("deepseek"),
                    "corrupt DeepSeek default layout falls back to healthy v2 skin without disabling role");
                core.PreviewScenarioForAgent("deepseek", "normal");
                c(core.GetFrameSnapshot() != null && core.GetFrameSnapshot().AgentId == "deepseek", "DeepSeek preview works on fallback skin when default layout corrupt");
                core.ExitPreview();
                core.PreviewScenarioForAgent("codex", "normal");
                c(core.GetFrameSnapshot() != null && core.GetFrameSnapshot().AgentId == "codex", "Codex preview still works with corrupt DeepSeek default layout");
                core.ExitPreview();
            }

            // Corrupt every DeepSeek skin layout: only DeepSeek becomes unavailable, other roles still scan and preview normally.
            string badAllDeep = Path.Combine(dir, "assets-bad-all-deepseek-layouts");
            CopyDir(assetsDir, badAllDeep);
            foreach (string skinDir in Directory.GetDirectories(Path.Combine(badAllDeep, "deepseek")))
                File.WriteAllText(Path.Combine(skinDir, "layout.json"), "{not valid json");
            using (var core = new PetCore(new List<IAgentModule> { new KimiModule(10), new CodexModule(10, false), new DeepSeekModule(20, Path.Combine(dir, "deep-data-2b")) },
                new ExactProcessMatcher(), new AssetSource(badAllDeep), new SettingsStore(Path.Combine(dir, "bad-all-deep-settings.json"))) { AutoRefreshEnabled = false })
            {
                c(core.GetAgentRuntimeDisabledReason("codex").Length == 0 && core.GetAgentRuntimeDisabledReason("kimi").Length == 0 &&
                  core.GetAgentRuntimeDisabledReason("deepseek").Length > 0,
                    "corrupt all DeepSeek layouts disables only DeepSeek");
                core.PreviewScenarioForAgent("codex", "normal");
                c(core.GetFrameSnapshot() != null && core.GetFrameSnapshot().AgentId == "codex", "Codex preview still works with all DeepSeek layouts corrupt");
                core.ExitPreview();
            }

            // Reverse: missing Kimi/Codex art must not disable DeepSeek.
            string onlyDeep = Path.Combine(dir, "assets-only-deepseek");
            CopyDir(Path.Combine(assetsDir, "deepseek"), Path.Combine(onlyDeep, "deepseek"));
            using (var core = new PetCore(new List<IAgentModule> { new KimiModule(10), new CodexModule(10, false), new DeepSeekModule(20, Path.Combine(dir, "deep-data-3")) },
                new ExactProcessMatcher(), new AssetSource(onlyDeep), new SettingsStore(Path.Combine(dir, "only-deep-settings.json"))) { AutoRefreshEnabled = false })
            {
                c(core.IsAgentEnabled("deepseek") && core.GetAgentRuntimeDisabledReason("deepseek").Length == 0,
                    "DeepSeek stays enabled when Kimi/Codex art is absent");
                core.PreviewScenarioForAgent("deepseek", "normal");
                c(core.GetFrameSnapshot() != null && core.GetFrameSnapshot().IsTestMode, "DeepSeek preview still works when other role art is absent");
                core.ExitPreview();
            }

            // Settings default / normalization / round-trip.
            string settingsPath = Path.Combine(dir, "settings.json");
            var store = new SettingsStore(settingsPath);
            PetSettings s = new PetSettings();
            c(Math.Abs(s.DeepSeekLowBalanceCny - 20.0) < 1e-9, "DeepSeek low-balance setting defaults to 20 CNY");
            s.DeepSeekLowBalanceCny = 15.5;
            c(store.Save(s), "settings with DeepSeekLowBalanceCny save");
            c(Math.Abs(store.Load().DeepSeekLowBalanceCny - 15.5) < 1e-9, "DeepSeekLowBalanceCny round-trips");
            s.DeepSeekLowBalanceCny = -1;
            store.Save(s);
            c(Math.Abs(store.Load().DeepSeekLowBalanceCny - 20.0) < 1e-9, "invalid DeepSeekLowBalanceCny falls back to 20");
        }

        // ---------------- helper types ----------------

        private sealed class DeepSeekCoreTestModule : IAgentModule
        {
            public readonly FakeQuotaProvider Provider = new FakeQuotaProvider();
            private readonly DeepSeekQuotaPolicy _policy;
            public DeepSeekCoreTestModule(string ledgerPath)
            {
                _policy = new DeepSeekQuotaPolicy(20m, new DeepSeekLedger(ledgerPath));
            }
            public AgentDescriptor Describe()
            {
                return new AgentDescriptor
                {
                    Id = DeepSeekProtocol.AgentId, DisplayName = "DeepSeek 鲸鱼娘", DefaultSkin = "default",
                    ProcessNames = new List<string> { "DeepSeek Harness.exe" }
                };
            }
            public IQuotaProvider CreateProvider() { return Provider; }
            public IQuotaPolicy CreatePolicy() { return _policy; }
            public ICharacterView CreateView(IAssetSource assets) { return new FakeCharacterView(); }
        }

        private sealed class HangingProvider : IQuotaProvider
        {
            private sealed class Step { public QuotaSnapshot Snap; public int DelayMs; }
            private readonly object _gate = new object();
            private readonly Queue<Step> _queue = new Queue<Step>();
            private Step _fallback = new Step { Snap = FakeQuotaProvider.MakeSnap("alpha", 20, 30), DelayMs = 10 };
            public int TotalCalls;
            public void Enqueue(QuotaSnapshot snap, int delayMs) { lock (_gate) _queue.Enqueue(new Step { Snap = snap, DelayMs = delayMs }); }
            public void SetFallback(QuotaSnapshot snap, int delayMs) { lock (_gate) _fallback = new Step { Snap = snap, DelayMs = delayMs }; }
            public async Task<QuotaSnapshot> ReadAsync(CancellationToken cancellation)
            {
                Step step;
                lock (_gate) step = _queue.Count > 0 ? _queue.Dequeue() : _fallback;
                Interlocked.Increment(ref TotalCalls);
                if (step.DelayMs > 0) await Task.Delay(step.DelayMs).ConfigureAwait(false); // intentionally ignores cancellation
                QuotaSnapshot copy = step.Snap.Clone();
                copy.ObservedAtUtc = DateTime.UtcNow;
                return copy;
            }
            public Task SuspendAsync() { return Task.FromResult(0); }
            public void Dispose() { }
        }

        private sealed class HangingModule : IAgentModule
        {
            private readonly AgentDescriptor _desc;
            private readonly IQuotaProvider _provider;
            public HangingModule(string id, string process, IQuotaProvider provider)
            {
                _provider = provider;
                _desc = new AgentDescriptor { Id = id, DisplayName = id, DefaultSkin = "default", ProcessNames = new List<string> { process } };
                _desc.RequiredMetricKeys.Add("long_used");
            }
            public AgentDescriptor Describe() { return _desc; }
            public IQuotaProvider CreateProvider() { return _provider; }
            public IQuotaPolicy CreatePolicy() { return new DefaultFakePolicy(); }
            public ICharacterView CreateView(IAssetSource assets) { return new FakeCharacterView(); }
        }

        private sealed class TestRequestInfo
        {
            public string Url;
            public Dictionary<string, string> Headers = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        }

        private sealed class DeepSeekTestHttpHandler : HttpMessageHandler
        {
            private readonly Func<HttpRequestMessage, HttpResponseMessage> _responder;
            public readonly List<TestRequestInfo> Requests = new List<TestRequestInfo>();
            public DeepSeekTestHttpHandler(Func<HttpRequestMessage, HttpResponseMessage> responder) { _responder = responder; }
            protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
            {
                var info = new TestRequestInfo { Url = request.RequestUri.AbsoluteUri };
                foreach (KeyValuePair<string, IEnumerable<string>> h in request.Headers) info.Headers[h.Key] = string.Join(",", h.Value);
                lock (Requests) Requests.Add(info);
                return Task.FromResult(_responder(request));
            }
        }

        private static string Header(TestRequestInfo info, string name) { string v; return info.Headers.TryGetValue(name, out v) ? v : null; }

        private static string FakeToken() { return "0123456789abcdef0123456789abcdef0123456789abcdef0123456789abcdef"; }

        private static string CredentialYaml(string token, string issuer, string kind = "grant", int version = 1)
        {
            return "version: 1\n" +
                   "refs:\n  DEEPSEEK_API_KEY: fake-ref\n" +
                   "records:\n" +
                   "  client-connection/browser-session:\n    kind: grant\n    payload:\n      id: other\n" +
                   "  deepseek-account-platform/default:\n" +
                   "    kind: " + kind + "\n" +
                   "    payload:\n" +
                   "      version: " + version.ToString(CultureInfo.InvariantCulture) + "\n" +
                   "      token: \"" + token + "\"\n" +
                   "      issuer: " + issuer + "\n";
        }

        private static string ProfileJson(string id)
        {
            if (id == null) return "{\"code\":0,\"data\":{\"biz_code\":0,\"biz_data\":{\"id\":null}}}";
            return "{\"code\":0,\"data\":{\"biz_code\":0,\"biz_data\":{\"id\":\"" + id + "\"}}}";
        }

        private static string BalanceEnvelope(string bizDataJson)
        {
            return "{\"code\":0,\"data\":{\"biz_code\":0,\"biz_data\":" + bizDataJson + "}}";
        }

        private static HttpResponseMessage JsonResp(int status, string body)
        {
            var resp = new HttpResponseMessage((HttpStatusCode)status);
            resp.Content = new StringContent(body ?? "", Encoding.UTF8, "application/json");
            return resp;
        }

        private static HttpResponseMessage RateLimitedResp(int retryAfterSeconds)
        {
            HttpResponseMessage resp = JsonResp(429, "{}");
            resp.Headers.RetryAfter = new RetryConditionHeaderValue(TimeSpan.FromSeconds(retryAfterSeconds));
            return resp;
        }

        private static QuotaSnapshot MakeSnap(string balanceRaw, DateTime observedUtc, string fingerprint)
        {
            decimal balance = decimal.Parse(balanceRaw, CultureInfo.InvariantCulture);
            var snap = new QuotaSnapshot
            {
                AgentId = DeepSeekProtocol.AgentId,
                ScopeKey = "deepseek-account:" + fingerprint,
                ModeKey = "deepseek-cny",
                ObservedAtUtc = observedUtc,
                Status = SnapshotStatus.Ok
            };
            snap.Metrics.Add(new MetricValue { Key = DeepSeekProtocol.MetricBalance, Label = "余额", Unit = "¥", Value = (double)balance, RawValue = balanceRaw, ValueKind = "balance", Status = MetricStatus.Ok });
            snap.Metrics.Add(new MetricValue { Key = DeepSeekProtocol.MetricTodayRecorded, Label = "今日已记", Unit = "¥", Value = 0d, RawValue = "0", ValueKind = "recorded", Status = MetricStatus.Ok });
            snap.RawMetrics[DeepSeekProtocol.MetricBalance] = balanceRaw;
            snap.RawMetrics[DeepSeekProtocol.MetricTodayRecorded] = "0";
            snap.Info[DeepSeekProtocol.InfoWalletFingerprint] = fingerprint;
            string stamp = observedUtc.ToString("o", CultureInfo.InvariantCulture);
            snap.Info[DeepSeekProtocol.InfoLastSuccessAtUtc] = stamp;
            snap.Info[DeepSeekProtocol.InfoDayStartedAtUtc] = stamp;
            return snap;
        }

        private static CharacterFrame MakeViewFrame(string balanceRaw, string todayRaw, bool mirror, SustainedState state, ShortActionKind action, float progress)
        {
            DateTime now = DateTime.UtcNow;
            QuotaSnapshot snap;
            if (balanceRaw == null)
            {
                snap = new QuotaSnapshot { AgentId = DeepSeekProtocol.AgentId, ScopeKey = DeepSeekProtocol.PreviewScope, ModeKey = DeepSeekProtocol.PreviewScope, ObservedAtUtc = now, Status = SnapshotStatus.Unavailable };
            }
            else
            {
                snap = MakeSnap(balanceRaw, now, "view-fp");
                snap.RawMetrics[DeepSeekProtocol.MetricTodayRecorded] = todayRaw;
                decimal today = decimal.Parse(todayRaw, CultureInfo.InvariantCulture);
                MetricValue tm = snap.GetMetric(DeepSeekProtocol.MetricTodayRecorded);
                tm.RawValue = todayRaw; tm.Value = (double)today; tm.Status = MetricStatus.Ok;
            }
            return new CharacterFrame
            {
                AgentId = DeepSeekProtocol.AgentId, SkinId = "default", Snapshot = snap, State = state, ShortAction = action,
                ActionProgress = progress, Mirror = mirror, CanvasWidth = 1789, CanvasHeight = 1318,
                BodyCenterX = 894.5f, BodyTopY = 0f, BodyBottomY = 1311f, UseBodyHeightScale = false,
                IsTestMode = true, AttentionKeys = new List<string>()
            };
        }

        private static Bitmap RenderView(ICharacterView view, CharacterFrame frame)
        {
            var bmp = new Bitmap(462, 340, PixelFormat.Format32bppArgb);
            using (var ds = new DrawSurface(bmp))
            {
                ds.Clear();
                view.Draw(ds, frame);
            }
            return bmp;
        }

        private static int CountNonTransparent(Bitmap bmp)
        {
            int count = 0;
            BitmapData bd = bmp.LockBits(new Rectangle(0, 0, bmp.Width, bmp.Height), ImageLockMode.ReadOnly, PixelFormat.Format32bppArgb);
            try
            {
                int stride = bd.Stride; int h = bmp.Height; int w = bmp.Width;
                byte[] buf = new byte[stride * h];
                Marshal.Copy(bd.Scan0, buf, 0, buf.Length);
                for (int y = 0; y < h; y++) for (int x = 0; x < w; x++) if (buf[y * stride + x * 4 + 3] > 10) count++;
            }
            finally { bmp.UnlockBits(bd); }
            return count;
        }

        private static int CountDiff(Bitmap a, Bitmap b)
        {
            int count = 0;
            int w = Math.Min(a.Width, b.Width), h = Math.Min(a.Height, b.Height);
            BitmapData ad = a.LockBits(new Rectangle(0, 0, w, h), ImageLockMode.ReadOnly, PixelFormat.Format32bppArgb);
            BitmapData bd = b.LockBits(new Rectangle(0, 0, w, h), ImageLockMode.ReadOnly, PixelFormat.Format32bppArgb);
            try
            {
                byte[] ab = new byte[ad.Stride * h]; byte[] bb = new byte[bd.Stride * h];
                Marshal.Copy(ad.Scan0, ab, 0, ab.Length); Marshal.Copy(bd.Scan0, bb, 0, bb.Length);
                for (int y = 0; y < h; y++) for (int x = 0; x < w; x++)
                {
                    int ai = y * ad.Stride + x * 4; int bi = y * bd.Stride + x * 4;
                    if (ab[ai] != bb[bi] || ab[ai + 1] != bb[bi + 1] || ab[ai + 2] != bb[bi + 2] || ab[ai + 3] != bb[bi + 3]) count++;
                }
            }
            finally { a.UnlockBits(ad); b.UnlockBits(bd); }
            return count;
        }

        private static string Today(QuotaSnapshot snap) { return snap.RawMetrics[DeepSeekProtocol.MetricTodayRecorded]; }
        private static string Balance(QuotaSnapshot snap) { return snap.RawMetrics[DeepSeekProtocol.MetricBalance]; }
        private static string Value(Dictionary<string, string> map, string key) { string v; return map != null && map.TryGetValue(key, out v) ? v : null; }
        private static bool ContainsToken(QuotaSnapshot snap, string token)
        {
            var sb = new StringBuilder();
            foreach (KeyValuePair<string, string> kv in snap.Info) sb.Append(kv.Value).Append('|');
            foreach (KeyValuePair<string, string> kv in snap.RawMetrics) sb.Append(kv.Value).Append('|');
            foreach (MetricValue m in snap.Metrics) sb.Append(m.RawValue).Append('|');
            sb.Append(snap.ErrorCode);
            return sb.ToString().IndexOf(token, StringComparison.Ordinal) >= 0;
        }

        private static WindowFacts MakeWin(string proc, long hwnd)
        {
            return new WindowFacts { Handle = new IntPtr(hwnd), ProcessName = proc, NormalizedProcessName = ProcessNameNormalizer.Normalize(proc) };
        }

        private static bool WaitUntil(Func<bool> predicate, int timeoutMs)
        {
            DateTime end = DateTime.UtcNow.AddMilliseconds(timeoutMs);
            while (DateTime.UtcNow < end)
            {
                try { if (predicate()) return true; } catch { }
                Thread.Sleep(15);
            }
            try { return predicate(); } catch { return false; }
        }

        private static string Sha256File(string path)
        {
            using (SHA256 sha = SHA256.Create())
            using (FileStream fs = File.OpenRead(path))
            {
                return BitConverter.ToString(sha.ComputeHash(fs)).Replace("-", "");
            }
        }

        private static void CopyDir(string source, string dest)
        {
            Directory.CreateDirectory(dest);
            foreach (string file in Directory.GetFiles(source))
                File.Copy(file, Path.Combine(dest, Path.GetFileName(file)), true);
            foreach (string sub in Directory.GetDirectories(source))
                CopyDir(sub, Path.Combine(dest, Path.GetFileName(sub)));
        }
    }
}
