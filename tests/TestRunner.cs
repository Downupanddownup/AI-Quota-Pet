using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Imaging;
using System.IO;
using System.Threading;
using System.Web.Script.Serialization;
using AiQuotaPet.Agents.Codex;
using AiQuotaPet.Agents.Codex.Data;
using AiQuotaPet.Agents.Codex.Policy;
using AiQuotaPet.Agents.Codex.View;
using AiQuotaPet.Agents.Kimi;
using AiQuotaPet.Agents.Kimi.Data;
using AiQuotaPet.Agents.Kimi.Policy;
using AiQuotaPet.Agents.Kimi.View;
using AiQuotaPet.Contracts;
using AiQuotaPet.Core;
using AiQuotaPet.Presentation;
using AiQuotaPet.Rules;
using AiQuotaPet.Storage;
using AiQuotaPet.Tests.QwenSim;

namespace AiQuotaPet.Tests
{
    internal static class TestRunner
    {
        private static int _pass;
        private static readonly List<string> Failures = new List<string>();

        [STAThread]
        private static int Main(string[] args)
        {
            string assetsDir = ArgValue(args, "--assets", Path.GetFullPath(Path.Combine(
                AppDomain.CurrentDomain.BaseDirectory, "..", "..", "..", "out", "release", "assets")));
            string tempRoot = ArgValue(args, "--temp-root", Path.GetFullPath(Path.Combine(
                AppDomain.CurrentDomain.BaseDirectory, "..", "..", "..", "out", "work", "test-temp", "aiqp-tests-" + Guid.NewGuid().ToString("N"))));
            Directory.CreateDirectory(tempRoot);

            string onlyGroup = ArgValue(args, "--only", null);
            try
            {
                if (onlyGroup != null) { RunFilteredGroup(onlyGroup, tempRoot, assetsDir); }
                else
                {
                RunGroup("Rules", delegate { TestRules(); });
                RunGroup("ParsersAndPolicies", delegate { TestParsersAndPolicies(); });
                RunGroup("KimiDrawingMath", delegate { TestKimiDrawingMath(assetsDir); });
                RunGroup("LayoutsAndSecurity", delegate { TestLayoutsAndSecurity(assetsDir); });
                RunGroup("SettingsAndOAuthAtomic", delegate { TestSettingsAndAuth(tempRoot); });
                RunGroup("CoreRaceAndLifecycle", delegate { TestCoreLifecycleAndRace(tempRoot); });
                RunGroup("PreviewAndExtension", delegate { TestPreviewAndExtension(tempRoot); });
                RunGroup("RenderAndHandles", delegate { TestRenderAndHandles(assetsDir); });
                RunGroup("Fix01Regression", delegate { Fix01Tests.RunAll(Assert, tempRoot, assetsDir); });
                RunGroup("CodexHandheldBoard", delegate { CodexHandheldTests.RunAll(Assert, tempRoot, assetsDir); });
                RunGroup("MultiSkin", delegate { MultiSkinTests.RunAll(Assert, tempRoot, assetsDir); });
                RunGroup("SizeAndTransition", delegate { SizeAndTransitionTests.RunAll(Assert, tempRoot, assetsDir); });
                RunGroup("DeepSeek", delegate { DeepSeekTests.RunAll(Assert, tempRoot, assetsDir); });
                RunGroup("DeepSeekV2Skin", delegate { DeepSeekV2SkinTests.RunAll(Assert, tempRoot, assetsDir); });
                RunGroup("AnimationHandoff", delegate { AnimationHandoffTests.RunAll(Assert, tempRoot, assetsDir); });
                }
            }
            catch (Exception ex)
            {
                Failures.Add("UNHANDLED: " + ex.GetType().Name + " " + ex.Message);
            }
            finally
            {
                try { Directory.Delete(tempRoot, true); } catch { }
            }

            int total = _pass + Failures.Count;
            if (Failures.Count == 0)
            {
                Console.WriteLine("verdict: OK - " + total + " assertions passed");
                return 0;
            }
            Console.WriteLine("verdict: FAIL - " + Failures.Count + " failed of " + total);
            foreach (string f in Failures) Console.WriteLine("  FAIL: " + f);
            return 1; // Non-zero exit on FAIL (unlike original scripts).
        }

        private static void RunFilteredGroup(string onlyGroup, string tempRoot, string assetsDir)
        {
            if (onlyGroup == "SizeAndTransition") RunGroup("SizeAndTransition", delegate { SizeAndTransitionTests.RunAll(Assert, tempRoot, assetsDir); });
            else if (onlyGroup == "MultiSkin") RunGroup("MultiSkin", delegate { MultiSkinTests.RunAll(Assert, tempRoot, assetsDir); });
            else if (onlyGroup == "DeepSeek") RunGroup("DeepSeek", delegate { DeepSeekTests.RunAll(Assert, tempRoot, assetsDir); });
            else if (onlyGroup == "AnimationHandoff") RunGroup("AnimationHandoff", delegate { AnimationHandoffTests.RunAll(Assert, tempRoot, assetsDir); });
            else throw new ArgumentException("Unknown --only group: " + onlyGroup);
        }

        private static void RunGroup(string name, Action body)
        {
            try { body(); Console.WriteLine("[group] " + name + " done"); }
            catch (Exception ex) { Failures.Add(name + " threw " + ex.GetType().Name + ": " + ex.Message); }
        }

        private static void Assert(bool condition, string name)
        {
            if (condition) { _pass++; }
            else { Failures.Add(name); Console.WriteLine("  ASSERT FAIL: " + name); }
        }

        private static void TestRules()
        {
            var matcher = new ExactProcessMatcher();
            var kimi = new AgentDescriptor { Id = "kimi", ProcessNames = new List<string> { "Kimi Code.exe" } };
            var codex = new AgentDescriptor { Id = "codex", ProcessNames = new List<string> { "ChatGPT.exe" } };
            var enabled = new List<AgentDescriptor> { kimi, codex };

            Assert(matcher.Match(MakeWin("ChatGPT", 101), enabled).AgentId == "codex", "chatgpt.exe -> codex");
            Assert(matcher.Match(MakeWin("CHATGPT.EXE", 101), enabled).AgentId == "codex", "case-insensitive full process match");
            Assert(matcher.Match(MakeWin(@"C:\Apps\Kimi Code.exe", 101), enabled).AgentId == "kimi", "path normalized to process name");
            Assert(matcher.Match(MakeWin("codex", 101), enabled).Kind == MatchKind.NoMatch, "background codex.exe is NOT a foreground target");
            Assert(matcher.Match(MakeWin("AutoHotkey64", 101), enabled).Kind == MatchKind.NoMatch, "AI Process AutoHotkey process ignored");
            Assert(matcher.Match(MakeWin("notepad", 101), enabled).Kind == MatchKind.NoMatch, "ordinary document ignored");
            Assert(matcher.Match(MakeWin("SearchHost", 101), enabled).Kind == MatchKind.NoMatch, "Win+S SearchHost ignored");

            var own = MakeWin("Kimi Code", 101); own.IsOwnWindow = true;
            Assert(matcher.Match(own, enabled).Kind == MatchKind.NoMatch, "own window flag excluded");

            Assert(matcher.Match(MakeWin("Kimi Code", 101), new List<AgentDescriptor> { codex }).Kind == MatchKind.NoMatch, "disabled agent not in enabled list -> no switch");

            var dup = new List<AgentDescriptor> { kimi, new AgentDescriptor { Id = "other", ProcessNames = new List<string> { "KIMI CODE" } } };
            Assert(matcher.Match(MakeWin("Kimi Code.exe", 101), dup).Kind == MatchKind.Conflict, "duplicate rule conflict reported, not guessed");
        }

        private static void TestParsersAndPolicies()
        {
            // Original RunRingTest cases mirrored.
            string g1 = "{\"usages\":{\"limit_5h\":{\"used_ratio\":0.07},\"limit_month_total\":{\"used_ratio\":0.42,\"reset_time\":\"2026-12-29T00:00:00Z\"},\"limit_month_code\":{\"used_ratio\":0.90}},\"booster_wallet\":{\"balance\":{\"type\":\"BOOSTER\",\"amountLeft\":\"250000000\"}}}";
            double p5, p7, at5, at7, ur, ex, atm;
            Assert(KimiUsagesParser.ParseUsages(g1, out p5, out p7, out at5, out at7) && Math.Abs(p5 - 93.0) < 0.05, "limit_5h used_ratio -> remaining p5 93");
            Assert(KimiUsagesParser.ParseUsagesPlan(g1, out ur, out ex, out atm) && Math.Abs(ur - 0.42) < 1e-9, "limit_month_total chosen over limit_month_code");
            Assert(Math.Abs(ex - 2.50) < 1e-9, "amountLeft 250000000 -> 2.50 CNY");
            double sr;
            var s1 = KimiUsagesParser.BuildUsagesSnapshot(g1, "test", out sr);
            Assert(s1.GetMetric("long_used").Value.Value == 42.0 && s1.GetMetric("long_remaining").Value.Value == 58.0, "month used+remaining sum 100");
            Assert(s1.GetMetric("short_used").Value.HasValue && Math.Abs(s1.GetMetric("short_used").Value.Value - 7.0) < 0.05, "short_used converted from remaining 93 -> used 7 once");

            string g2 = "{\"usages\":{\"limit_month_total\":{\"used_ratio\":0.2}},\"booster_wallet\":null}";
            var s2 = KimiUsagesParser.BuildUsagesSnapshot(g2, "test", out sr);
            Assert(Math.Abs(s2.GetMetric("extra_balance").Value.Value - 0.0) < 1e-9 && s2.GetMetric("long_remaining").Value.Value == 80.0, "booster_wallet:null yields extraCny=0");

            string g3 = "{\"usages\":{\"limit_5h\":{\"used_ratio\":0.2}}}";
            Assert(!KimiUsagesParser.ParseUsagesPlan(g3, out ur, out ex, out atm), "missing limit_month_total rejected by ParseUsagesPlan");
            var s3 = KimiUsagesParser.BuildUsagesSnapshot(g3, "test", out sr);
            Assert(s3.ErrorCode == "month_total_missing" && s3.GetMetric("long_used") == null, "month missing never reported as 0");

            Assert(!KimiUsagesParser.ParseUsages("<html>502 Bad Gateway</html>", out p5, out p7, out at5, out at7), "HTML error page rejected");
            Assert(!KimiUsagesParser.ParseUsages("{\"limits\":[{\"duration\":1440,\"timeUnit\":\"TIME_UNIT_MINUTE\",\"detail\":{\"limit\":100,\"remaining\":50}}]}", out p5, out p7, out at5, out at7), "decoy 1440-min limit not treated as 5h");
            Assert(KimiUsagesParser.ParseUsages("{\"limits\":[{\"duration\":5,\"timeUnit\":\"TIME_UNIT_HOUR\",\"detail\":{\"limit\":100,\"remaining\":80}}]}", out p5, out p7, out at5, out at7) && Math.Abs(p5 - 80) < 0.01, "5 HOUR duration accepted as 5h");

            // Codex parser: order independence, dedupe of rateLimits + rateLimitsByLimitId, model pool not mixed.
            string codexJson = "{\"rateLimits\":{\"limitId\":\"codex\",\"planType\":\"plus\",\"primary\":{\"windowDurationMins\":10080,\"usedPercent\":18,\"resetsAt\":1799114060},\"secondary\":{\"windowDurationMins\":300,\"usedPercent\":28,\"resetsAt\":1798565573}},\"rateLimitsByLimitId\":{\"codex\":{\"limitId\":\"codex\",\"planType\":\"plus\",\"primary\":{\"windowDurationMins\":10080,\"usedPercent\":18,\"resetsAt\":1799114060},\"secondary\":{\"windowDurationMins\":300,\"usedPercent\":28,\"resetsAt\":1798565573}},\"model-mini\":{\"limitId\":\"model-mini\",\"planType\":\"plus\",\"primary\":{\"windowDurationMins\":300,\"usedPercent\":99,\"resetsAt\":1798565573}}}}";
            var cs = CodexRateLimitsParser.Parse(new JavaScriptSerializer().Deserialize<Dictionary<string, object>>(codexJson));
            int longCount = 0; foreach (var m in cs.Metrics) if (m.Key == "long_used") longCount++;
            Assert(longCount == 1 && cs.Metrics.Count == 3, "rateLimits and rateLimitsByLimitId deduped into 3 metrics");
            Assert(cs.GetMetric("long_used").Value.Value == 18 && cs.GetMetric("long_remaining").Value.Value == 82 && cs.GetMetric("short_used").Value.Value == 28, "reversed primary/secondary order classified by duration, model pool ignored");
            Assert(cs.Status == SnapshotStatus.Ok && cs.ScopeKey.Contains("plus") && cs.ScopeKey.Contains("codex"), "codex plus scope recorded");

            var jsSer = new JavaScriptSerializer();
            Func<int, double, string> LongLabelJson = delegate(int mins, double used)
            {
                return "{\"rateLimits\":{\"limitId\":\"codex\",\"planType\":\"plus\",\"primary\":{\"windowDurationMins\":" + mins.ToString(System.Globalization.CultureInfo.InvariantCulture) + ",\"usedPercent\":" + used.ToString(System.Globalization.CultureInfo.InvariantCulture) + "},\"secondary\":{\"windowDurationMins\":300,\"usedPercent\":20}}}";
            };
            Assert(CodexRateLimitsParser.Parse(jsSer.Deserialize<Dictionary<string, object>>(LongLabelJson(2160, 95))).GetMetric("long_used").Label == "36小时已用", "2160min long period label converts to 36小时已用 instead of 2160小时已用");
            var l2160 = CodexRateLimitsParser.Parse(jsSer.Deserialize<Dictionary<string, object>>(LongLabelJson(2160, 95)));
            Assert(l2160.GetMetric("long_remaining").Label == "36小时剩余" && l2160.GetMetric("long_used").PeriodMinutes == 2160, "2160min remaining label and PeriodMinutes match long period");
            Assert(CodexRateLimitsParser.Parse(jsSer.Deserialize<Dictionary<string, object>>(LongLabelJson(10080, 10))).GetMetric("long_used").Label == "周已用"
                && CodexRateLimitsParser.Parse(jsSer.Deserialize<Dictionary<string, object>>(LongLabelJson(1440, 10))).GetMetric("long_used").Label == "1天已用"
                && CodexRateLimitsParser.Parse(jsSer.Deserialize<Dictionary<string, object>>(LongLabelJson(4320, 10))).GetMetric("long_used").Label == "3天已用"
                && CodexRateLimitsParser.Parse(jsSer.Deserialize<Dictionary<string, object>>(LongLabelJson(1500, 10))).GetMetric("long_used").Label == "25小时已用"
                && CodexRateLimitsParser.Parse(jsSer.Deserialize<Dictionary<string, object>>(LongLabelJson(1501, 10))).GetMetric("long_used").Label == "25小时1分已用", "long period label rules keep 周/整天 unchanged and format non-hour multiples accurately");

            // Missing one period -> Partial, missing metric null not 0.
            string partialJson = "{\"rateLimits\":{\"limitId\":\"codex\",\"planType\":\"plus\",\"primary\":{\"windowDurationMins\":300,\"usedPercent\":31,\"resetsAt\":1798565573}}}";
            var csp = CodexRateLimitsParser.Parse(new JavaScriptSerializer().Deserialize<Dictionary<string, object>>(partialJson));
            Assert(csp.Status == SnapshotStatus.Partial && csp.GetMetric("long_used").Value == null && csp.GetMetric("short_used").Value.Value == 31, "partial Codex cycle missing = null/-- while keeping 5h");

            // Policy: baseline, consumption once, 1s reset jitter tolerance, reset rollover, mode change.
            var pol = new CodexQuotaPolicy(10);
            var baseSnap = MakeCodexSnap(28, 18, new DateTime(2026, 12, 30, 1, 32, 52, DateTimeKind.Utc));
            Assert(pol.Evaluate(null, baseSnap).IsBaselineOnly && !pol.Evaluate(null, baseSnap).HasConsumption, "first read establishes baseline without consumption");
            var next1 = MakeCodexSnap(31, 18, new DateTime(2026, 12, 30, 1, 32, 53, DateTimeKind.Utc)); // +1s reset jitter
            var d1 = pol.Evaluate(baseSnap, next1);
            Assert(d1.HasConsumption && d1.Deltas.Count == 1 && Math.Abs(d1.Deltas[0].Delta - 3) < 0.01, "1s reset jitter tolerated, short +3% detected once (long_remaining not double-counted)");
            var both = MakeCodexSnap(34, 20, new DateTime(2026, 12, 30, 1, 32, 53, DateTimeKind.Utc));
            var db = pol.Evaluate(next1, both);
            Assert(db.HasConsumption && db.Deltas.Count == 2, "two cycles rising produce one decision carrying two deltas");
            var rolled = MakeCodexSnap(5, 18, new DateTime(2026, 12, 30, 6, 32, 53, DateTimeKind.Utc));
            Assert(!pol.Evaluate(both, rolled).HasConsumption && pol.Evaluate(both, rolled).IsBaselineOnly, "cycle rollover not counted as consumption");
            var switchedMode = MakeCodexSnap(40, 19, new DateTime(2026, 12, 30, 1, 32, 53, DateTimeKind.Utc)); switchedMode.ModeKey = "other-mode";
            Assert(!pol.Evaluate(both, switchedMode).HasConsumption, "mode/scope change not misreported as consumption");

            // Kimi policy: wallet zero in plan_percent is normal, in extra_cny mode is exhausted.
            var kp = new KimiQuotaPolicy(10);
            var planSnap = KimiUsagesParser.BuildUsagesSnapshot("{\"usages\":{\"limit_month_total\":{\"used_ratio\":0.1491},\"limit_5h\":{\"used_ratio\":0.062}},\"booster_wallet\":{\"balance\":{\"type\":\"BOOSTER\",\"amountLeft\":\"0\"}}}", "test", out sr);
            var kd = kp.Evaluate(null, planSnap);
            Assert(planSnap.GetMetric("extra_balance").Value.Value == 0 && kd.State == SustainedState.Normal, "wallet=0 in plan_percent mode does not trigger Exhausted");
            var walletLow = planSnap.Clone(); walletLow.ModeKey = "extra_cny"; walletLow.GetMetric("extra_balance").Value = 3.2;
            Assert(kp.Evaluate(null, walletLow).State == SustainedState.Low, "wallet <=5 CNY in extra_cny mode triggers Low");
        }

        // Exercise the production loading path without changing the installed assets.
        private sealed class NoRingArt : IAssetSource
        {
            private readonly AssetSource _source;
            public int Attempts;
            public NoRingArt(string root) { _source = new AssetSource(root); }
            public string ResolvePath(string path) { return _source.ResolvePath(path); }
            public string ReadText(string path) { return _source.ReadText(path); }
            public Image LoadImage(string path)
            {
                if (!path.StartsWith("rings/", StringComparison.Ordinal)) return _source.LoadImage(path);
                Attempts++;
                throw new FileNotFoundException(path);
            }
        }

        private static void TestMissingRingArt(string assetsDir)
        {
            var assets = new NoRingArt(assetsDir);
            var frame = new CharacterFrame();
            var m = new MetricValue { Key = "short_used", Value = 0, PeriodMinutes = 300 };
            frame.Snapshot.Metrics.Add(m);
            using (var kimi = new KimiCharacterView(assets))
            using (var codex = new CodexPlaceholderView(assets, "codex/v2", true))
            using (var bmp = new Bitmap(652, 512))
            using (var surface = new DrawSurface(bmp))
            {
                foreach (var view in new ICharacterView[] { kimi, codex })
                {
                    frame.Mirror = view == kimi;
                    int cx = frame.Mirror ? 575 : 566;
                    int cy = frame.Mirror ? 69 : 81;
                    int before = assets.Attempts;
                    foreach (int used in new[] { 0, 50, 100 })
                    {
                        m.Value = used;
                        surface.Clear();
                        view.Draw(surface, frame);
                        int dark = 0, light = 0;
                        for (int y = cy; y < cy + 19; y++)
                            for (int x = cx - 26; x <= cx + 26; x++)
                            {
                                Color px = bmp.GetPixel(x, y);
                                if (px.A < 220) continue;
                                if (px.GetBrightness() < 0.35f) dark++;
                                if (px.GetBrightness() > 0.7f) light++;
                            }
                        Assert(dark > 25 && light > 25, "fallback retains contrasting digits " + view.GetType().Name + " " + used);
                    }
                    Assert(assets.Attempts == before + 1, "missing art is not reloaded every frame");
                }
            }
        }

        private static void TestKimiDrawingMath(string assetsDir)
        {
            TestMissingRingArt(assetsDir);
            var ringFrame = new CharacterFrame { Mirror = true };
            var ringMetric = new MetricValue { Key = "short_used", Value = 7, PeriodMinutes = 300 };
            ringFrame.Snapshot.Metrics.Add(ringMetric);
            var now = new DateTime(2027, 1, 2, 18, 0, 0, DateTimeKind.Local);
            var utc = now.ToUniversalTime();
            ringMetric.ResetsAtUtc = now.AddMinutes(40).ToUniversalTime();
            Func<RingContent> measure = () => RingContent.Create(ringFrame, "5h 已用", true, utc);
            var initial = measure();
            Assert(initial.Value == "7%" && initial.Reset == "" && Math.Abs(initial.Ratio - 0.07) < 1e-9,
                "Kimi ring uses short_used and hides reset in regular layout");
            ringMetric.Value = 79.9;
            Assert(measure().Value == "79.9%" && measure().Reset == "", "Kimi does not round across 80%");
            ringMetric.Value = 80;
            Assert(measure().Reset == "18:40 重置", "Kimi at 80% shows local reset");
            ringMetric.Value = 99.9;
            Assert(measure().Value == "99.9%", "Kimi does not report premature exhaustion");
            ringMetric.Value = null;
            Assert(measure().Value == "--" && measure().Missing && measure().Reset == "",
                "missing percentage never displays a countdown");
            using (var view = new KimiCharacterView(new AssetSource(assetsDir)))
            using (var bitmap = new Bitmap(652, 512))
            using (var surface = new DrawSurface(bitmap))
            {
                // Mirrored center is (575.5, 69). Probe clear lunar areas between text and rim.
                foreach (int used in new[] { 0, 4, 49, 50, 51, 79, 80, 100 })
                {
                    ringMetric.Value = used;
                    surface.Clear();
                    view.Draw(surface, ringFrame);
                    var left = bitmap.GetPixel(524, 69);
                    var right = bitmap.GetPixel(627, 69);
                    Assert(left.A > 240 && right.A > 240 &&
                        (used == 0 || used == 4 || left.GetBrightness() < 0.45f) &&
                        (used == 100 ? right.GetBrightness() < 0.45f : right.GetBrightness() > 0.55f),
                        "Kimi visible moon on mirrored side, shadow left to right at " + used);
                }
            }

            string layoutPath = Path.Combine(assetsDir, "kimi", "default", "layout.json");
            var layout = LayoutLoader.LoadFromFile(layoutPath);
            var q = layout.Quads["panel"];
            double angle = Math.Atan2(q[1].Y - q[0].Y, q[1].X - q[0].X) * 180.0 / Math.PI;
            Assert(Math.Abs(angle - (-6.4)) < 0.15, "hardcoded PanelQuad slope preserved (-6.4 deg, not stale panel_quad.txt)");

            float lw = (float)Math.Sqrt(Math.Pow(q[1].X - q[0].X, 2) + Math.Pow(q[1].Y - q[0].Y, 2));
            float lh = (float)Math.Sqrt(Math.Pow(q[3].X - q[0].X, 2) + Math.Pow(q[3].Y - q[0].Y, 2));
            int pw = 520, ph = (int)Math.Round(pw * (lh / lw));
            using (Bitmap probe = new Bitmap(8, 8))
            using (Graphics g = Graphics.FromImage(probe))
            {
                double[] rems = { 0.0, 1.0, 12.34, 44.88, 72.4, 100.0 };
                bool allFit = true;
                foreach (double rem in rems)
                {
                    var pm = KimiPanelRenderer.MeasurePlanPair(g, pw, ph, rem);
                    SizeF w1, w2, lw1, lw2;
                    using (var fb = new Font("Arial", pm.NumSize, FontStyle.Bold, GraphicsUnit.Pixel))
                    using (var fl = new Font("Microsoft YaHei UI", pm.LabelSize, FontStyle.Regular, GraphicsUnit.Pixel))
                    {
                        var sf = StringFormat.GenericTypographic;
                        w1 = g.MeasureString(pm.UsedText, fb, new SizeF(10000, 10000), sf);
                        w2 = g.MeasureString(pm.RemText, fb, new SizeF(10000, 10000), sf);
                        lw1 = g.MeasureString("已用 %", fl, new SizeF(10000, 10000), sf);
                        lw2 = g.MeasureString("剩余 %", fl, new SizeF(10000, 10000), sf);
                    }
                    float leftNum = pm.NumX1 - w1.Width / 2f, rightNum = pm.NumX2 + w2.Width / 2f;
                    float gap = (pm.NumX2 - w2.Width / 2f) - (pm.NumX1 + w1.Width / 2f);
                    float labelGap = (pm.NumX2 - lw2.Width / 2f) - (pm.NumX1 + lw1.Width / 2f);
                    float outerLeft = Math.Min(leftNum, pm.NumX1 - lw1.Width / 2f);
                    float outerRight = Math.Max(rightNum, pm.NumX2 + lw2.Width / 2f);
                    if (!(outerLeft >= pw * 0.025f && outerRight <= pw * 0.975f && gap >= pw * 0.05f && labelGap >= pw * 0.06f && pm.LabelTop >= ph * 0.16f && pm.TickBottom <= ph * 0.85f))
                        allFit = false;
                    Assert(Math.Abs(double.Parse(pm.UsedText, System.Globalization.CultureInfo.InvariantCulture) + double.Parse(pm.RemText, System.Globalization.CultureInfo.InvariantCulture) - 100.0) < 1e-6, "pair numbers sum 100 at rem=" + rem);
                }
                Assert(allFit, "all 6 pair layouts fit inside tablet bounds (PanelCheck equivalent)");

                float l1 = KimiPanelRenderer.LabelSizeFor(g, pw, ph, "登录 Kimi 账号");
                float l2 = KimiPanelRenderer.LabelSizeFor(g, pw, ph, "额外额度");
                using (var f1 = new Font("Microsoft YaHei UI", l1, FontStyle.Bold, GraphicsUnit.Pixel))
                using (var f2 = new Font("Microsoft YaHei UI", l2, FontStyle.Bold, GraphicsUnit.Pixel))
                    Assert(g.MeasureString("登录 Kimi 账号", f1, new SizeF(10000, 10000), StringFormat.GenericTypographic).Width <= pw * 0.84f + 0.5f &&
                           g.MeasureString("额外额度", f2, new SizeF(10000, 10000), StringFormat.GenericTypographic).Width <= pw * 0.84f + 0.5f, "single panel labels fit <=0.84W");

                string[] tests = { "0.00", "99.99", "100.00", "99999.99", "--" };
                using (var fc = new Font("Microsoft YaHei UI", ph * 0.27f, FontStyle.Bold, GraphicsUnit.Pixel))
                {
                    float signW = g.MeasureString("¥", fc).Width;
                    bool digitsFit = true;
                    foreach (string t in tests)
                    {
                        float sz = KimiPanelRenderer.DigitSizeFor(g, pw, ph, t, signW, 0);
                        using (var df = new Font("Arial", sz, FontStyle.Bold, GraphicsUnit.Pixel))
                            if (g.MeasureString(t, df).Width + signW > pw * (1 - 0.06) + 0.6) digitsFit = false;
                    }
                    Assert(digitsFit, "single currency digits auto-fit inside panel");
                }
            }
            Assert(KimiPanelRenderer.MonthRemainFracAt(null, DateTime.UtcNow) < 0, "missing month reset time -> tick omitted (-1)");
        }

        private static void TestLayoutsAndSecurity(string assetsDir)
        {
            string[] agents = { "kimi", "codex", "deepseek" };
            foreach (string a in agents)
            {
                string dir = Path.Combine(assetsDir, a, "default");
                var layout = LayoutLoader.LoadFromFile(Path.Combine(dir, "layout.json"));
                var errors = LayoutLoader.Validate(layout, a, delegate(string rel)
                {
                    string full = Path.Combine(dir, rel.Replace('/', Path.DirectorySeparatorChar));
                    if (!File.Exists(full)) return false;
                    try { using (var img = Image.FromFile(full)) return img.Width > 0 && img.Height > 0; } catch { return false; }
                });
                Assert(errors.Count == 0, "layout valid for " + a + ": " + string.Join(",", errors));
            }

            var cl = LayoutLoader.LoadFromFile(Path.Combine(assetsDir, "codex", "default", "layout.json"));
            if (cl.Quads != null && cl.Quads.ContainsKey("panel"))
            {
                Assert(cl.Regions.Count == 0 && cl.Ring != null, "Codex handheld layout uses panel+ring and empty Regions");
            }
            else
            {
                var r1 = cl.Regions["long_used"].ToRectangle();
                var r2 = cl.Regions["long_remaining"].ToRectangle();
                var r3 = cl.Regions["short_used"].ToRectangle();
                Assert(!r1.IntersectsWith(r2) && !r1.IntersectsWith(r3) && !r2.IntersectsWith(r3), "Codex three metric regions do not overlap each other");
            }
            var legacyCheck = AiQuotaPet.Agents.Codex.View.CodexPlaceholderView.CreateLegacyPlaceholderLayout();
            var lr1 = legacyCheck.Regions["long_used"].ToRectangle();
            var lr2 = legacyCheck.Regions["long_remaining"].ToRectangle();
            var lr3 = legacyCheck.Regions["short_used"].ToRectangle();
            Assert(!lr1.IntersectsWith(lr2) && !lr1.IntersectsWith(lr3) && !lr2.IntersectsWith(lr3) && LayoutLoader.Validate(legacyCheck, "codex", null).Count == 0, "Codex legacy fallback layout regions valid and non-overlapping");

            var catalog = AiQuotaPet.App.AgentCatalog.CreateModules(10, true);
            var ids = new HashSet<string>();
            foreach (var m in catalog) ids.Add(m.Describe().Id);
            Assert(catalog.Count == 3 && ids.Count == 3 && ids.Contains("kimi") && ids.Contains("codex") && ids.Contains("deepseek"),
                "AgentCatalog registers Kimi, Codex and DeepSeek with unique IDs");

            var src = new AssetSource(assetsDir);
            bool blocked = false;
            try { src.ResolvePath("../secret.json"); } catch (UnauthorizedAccessException) { blocked = true; }
            Assert(blocked, "AssetSource blocks ../ path traversal outside assets root");
        }

        private static void TestSettingsAndAuth(string tempRoot)
        {
            string sp = Path.Combine(tempRoot, "cfg", "settings.json");
            var store = new SettingsStore(sp);
            var s = new PetSettings { SizePx = 624, DockMode = "none", FreeX = 123, FreeY = 456, Flip = true, LastAgentId = "codex" };
            s.Enabled["kimi"] = false;
            Assert(store.Save(s), "settings saved");
            var loaded = store.Load();
            Assert(loaded.SizePx == 624 && loaded.DockMode == "none" && loaded.FreeX == 123 && loaded.FreeY == 456 && loaded.Flip && !loaded.IsEnabled("kimi", true), "settings round-trip preserves size/dock/free/flip/enabled");

            File.WriteAllText(sp, "{broken json");
            Assert(store.Load() != null && store.Load().SizePx == 454, "corrupt settings file falls back to defaults without throwing");

            // Fake OAuth JSON files ONLY (never touch real ~/.kimi-code credentials).
            string fakePath = Path.Combine(tempRoot, "fake-kimi-code.json");
            string fakeOld = "{\"access_token\":\"fake-old-access\",\"refresh_token\":\"fake-rt-A\",\"expires_at\":1700000000,\"scope\":\"kimi-code\",\"token_type\":\"Bearer\",\"extra_key\":\"preserve-me\"}";
            File.WriteAllText(fakePath, fakeOld);
            bool w1 = KimiAuthManager.PersistKimiCodeCreds(fakePath, "fake-rt-A", "fake-new-access", "fake-rt-A-new", 1893456789, 900);
            string after = File.ReadAllText(fakePath);
            byte[] rawBytes = File.ReadAllBytes(fakePath);
            Assert(w1 && after.Contains("\"expires_at\":1893456789") && !after.Contains("E+"), "atomic persist writes plain integer expires_at (no scientific notation)");
            Assert(rawBytes.Length > 3 && !(rawBytes[0] == 0xEF && rawBytes[1] == 0xBB), "atomic persist writes UTF-8 without BOM");

            // Concurrent modification between read and replace simulation: wrong rtUsed refuses overwrite.
            File.WriteAllText(fakePath, fakeOld.Replace("fake-rt-A", "fake-rt-CLI-newer"));
            string beforeRefuse = File.ReadAllText(fakePath);
            bool w2 = KimiAuthManager.PersistKimiCodeCreds(fakePath, "fake-rt-A", "fake-attacker", "fake-attacker-rt", 1893456789, 900);
            Assert(!w2 && File.ReadAllText(fakePath) == beforeRefuse, "concurrent CLI refresh_token change causes atomic write to refuse overwriting");

            // Fast path unexpired file token must not perform any network call.
            string freshFakePath = Path.Combine(tempRoot, "fresh-fake.json");
            double futureExp = (DateTime.UtcNow.AddHours(2) - new DateTime(1970, 1, 1, 0, 0, 0, DateTimeKind.Utc)).TotalSeconds;
            File.WriteAllText(freshFakePath, "{\"access_token\":\"fake-fresh-unexpired-token-1234567890\",\"refresh_token\":\"fake-rt-unexp\",\"expires_at\":" + ((long)futureExp) + "}");
            Environment.SetEnvironmentVariable("DSHPET_KIMI_CODE_CREDS", freshFakePath);
            try
            {
                var auth = new KimiAuthManager();
                string got = auth.ReadKimiCodeOAuthTokenAsync(false, CancellationToken.None).GetAwaiter().GetResult();
                Assert(got == "fake-fresh-unexpired-token-1234567890", "OAuth fast path uses unexpired file token offline without network");
            }
            finally { Environment.SetEnvironmentVariable("DSHPET_KIMI_CODE_CREDS", null); }

            Assert(!SafeLog.Sanitize("failed access_token=eyJsupersecrettoken123").Contains("eyJsupersecrettoken123"), "SafeLog redacts token material");
        }

        private static void TestCoreLifecycleAndRace(string tempRoot)
        {
            var mA = new FakeAgentModule("alpha", "甲", "Alpha.exe", true);
            var mB = new FakeAgentModule("beta", "乙", "Beta.exe", true);
            var store = new SettingsStore(Path.Combine(tempRoot, "core-settings.json"));

            using (var core = new PetCore(new List<IAgentModule> { mA, mB }, new ExactProcessMatcher(), new FakeAssetSource(), store))
            {
                core.AutoRefreshEnabled = false;
                mA.Provider.SetFallback(FakeQuotaProvider.MakeSnap("alpha", 20, 30), 15);
                mB.Provider.SetFallback(FakeQuotaProvider.MakeSnap("beta", 40, 20), 15);
                core.StartupSelect("alpha");
                Assert(WaitUntil(delegate { return !core.GetFrameSnapshot().IsUpdating; }, 3000), "initial alpha load completes");
                Assert(core.GetFrameSnapshot().Snapshot.GetMetric("long_used").Value.Value == 20, "initial baseline snapshot shown");

                // Rapid switch Kimi-like: alpha slow 600ms (value 50), beta 20ms, alpha fast 30ms (value 12).
                mA.Provider.Enqueue(FakeQuotaProvider.MakeSnap("alpha", 50, 30), 600);
                mA.Provider.Enqueue(FakeQuotaProvider.MakeSnap("alpha", 12, 30), 30);
                core.RefreshCurrentNow(); // starts slow alpha request
                Thread.Sleep(50);
                core.OnWindowFacts(MakeWin("Beta.exe", 0x2200)); // -> beta (cancels alpha slow)
                Thread.Sleep(25);
                core.OnWindowFacts(MakeWin("Alpha.exe", 0x1100)); // -> alpha again (fast 12)
                Thread.Sleep(950);
                Pump(core, 200);
                var f = core.GetFrameSnapshot();
                Assert(core.CurrentAgentId == "alpha" && f.Snapshot.AgentId == "alpha" && Math.Abs(f.Snapshot.GetMetric("long_used").Value.Value - 12) < 1e-9,
                    "alpha->beta->alpha late old response (50) discarded, fast current response (12) retained");
                Assert(mA.Provider.SuspendCount >= 1 && mB.Provider.SuspendCount >= 1, "each hidden role provider SuspendAsync invoked on switch away");

                // Repeat hit current role does not replay entry action.
                Pump(core, 250);
                core.OnWindowFacts(MakeWin("Alpha.exe", 0x1100));
                Assert(core.GetFrameSnapshot().ShortAction == ShortActionKind.None, "repeated foreground hit on current role does not replay entry");

                // Consumption both metrics -> single short action and convergence.
                mA.Provider.Enqueue(FakeQuotaProvider.MakeSnap("alpha", 22, 35), 10);
                core.RefreshCurrentNow();
                Assert(WaitUntil(delegate { return !core.GetFrameSnapshot().IsUpdating; }, 2000), "consumption refresh completed");
                var cf = core.GetFrameSnapshot();
                Assert(cf.ShortAction == ShortActionKind.Consume && !string.IsNullOrEmpty(cf.ActionDeltaText), "confirmed consumption triggers one short action with delta text");
                Assert(cf.ActionDeltaText.IndexOf("¥") < 0, "Core delta text for % contains no hardcoded currency");
                Pump(core, 300);
                Assert(core.GetFrameSnapshot().ShortAction == ShortActionKind.None, "short action converges back to latest sustained state");

                // Manual selection & menu focus restore guard.
                Thread.Sleep(100);
                Assert(core.SelectManual("beta", new IntPtr(0x1000)), "manual select beta accepted");
                Thread.Sleep(520);
                core.OnWindowFacts(MakeWin("Alpha.exe", 0x1000)); // menu close focus restore to baseline window
                Assert(core.CurrentAgentId == "beta", "menu-close focus restore to baseline window does not undo manual selection");
                core.OnWindowFacts(MakeWin("Notepad.exe", 0x2000)); // move focus to another window
                core.OnWindowFacts(MakeWin("Alpha.exe", 0x3000)); // now explicitly enter another Agent window
                Assert(core.CurrentAgentId == "alpha", "after leaving to another window, entering enabled Agent resumes auto-follow");

                // Enable/disable lifecycle.
                core.EnableAgent("beta", false, null);
                Assert(!core.SelectManual("beta", IntPtr.Zero), "disabled agent cannot be manually selected before enabling");
                core.EnableAgent("alpha", false, null);
                Assert(!core.ShouldShowWindow && core.CurrentAgentId == null, "all agents disabled hides window with recoverable state");
                core.EnableAgent("alpha", true, null);
                Assert(core.ShouldShowWindow && core.CurrentAgentId == "alpha", "re-enabling agent restores window and role");
            }
        }

        private static void TestPreviewAndExtension(string tempRoot)
        {
            var mA = new FakeAgentModule("alpha", "甲", "Alpha.exe", true);
            var mB = new FakeAgentModule("beta", "乙", "Beta.exe", true);
            mA.Provider.SetFallback(FakeQuotaProvider.MakeSnap("alpha", 25, 40), 10);
            mB.Provider.SetFallback(FakeQuotaProvider.MakeSnap("beta", 30, 35), 10);
            var store = new SettingsStore(Path.Combine(tempRoot, "preview-settings.json"));
            using (var core = new PetCore(new List<IAgentModule> { mA, mB }, new ExactProcessMatcher(), new FakeAssetSource(), store))
            {
                core.AutoRefreshEnabled = false;
                core.StartupSelect("alpha");
                Assert(WaitUntil(delegate { return !core.GetFrameSnapshot().IsUpdating; }, 2000), "preview base alpha ready");

                core.PreviewScenario("stress_57_98");
                var pf = core.GetFrameSnapshot();
                Assert(core.IsPreviewActive && pf.IsTestMode && Math.Abs(pf.Snapshot.GetMetric("long_remaining").Value.Value - 57) < 1e-9 &&
                       Math.Abs(pf.Snapshot.GetMetric("short_used").Value.Value - 98) < 1e-9 && pf.State == SustainedState.Low,
                       "57% remaining / 98% short used scenario renders Low with TestMode marker");

                core.OnWindowFacts(MakeWin("Notepad.exe", 0x5000));
                Assert(core.IsPreviewActive, "ordinary window does not cancel user preview");

                core.OnWindowFacts(MakeWin("Beta.exe", 0x6000)); // switch to another REAL agent
                Assert(!core.IsPreviewActive && core.CurrentAgentId == "beta", "switching to another real agent clears preview and restores real state");
                Pump(core, 200);
                Assert(!core.GetFrameSnapshot().IsTestMode, "after preview cleared frame is not marked test");

                core.PreviewScenario("normal");
                core.RefreshCurrentNow(); // manual immediate refresh exits preview per v6
                Assert(!core.IsPreviewActive, "manual immediate refresh exits preview");

                // Offline recovery scenario converges to Normal without fake consumption.
                core.PreviewScenario("offline_recover");
                Pump(core, 600);
                Assert(core.GetFrameSnapshot().State == SustainedState.Offline && core.GetFrameSnapshot().IsTestMode, "offline_recover enters simulated offline");
                Pump(core, 2000);
                Assert(core.GetFrameSnapshot().State == SustainedState.Normal, "offline_recover recovers to Normal sustained state");
                core.ExitPreview();

                // QwenSim horizontal extension: metric unit "次", custom policy, zero Core changes.
                var qwen = new QwenSimModule();
                qwen.Enqueue(100, "day1");
                qwen.Enqueue(97, "day1");
                qwen.Enqueue(100, "day2");
                var qList = new List<IAgentModule> { qwen };
                using (var qCore = new PetCore(qList, new ExactProcessMatcher(), new FakeAssetSource(), new SettingsStore(Path.Combine(tempRoot, "qwen-settings.json"))))
                {
                    qCore.AutoRefreshEnabled = false;
                    qCore.StartupSelect("qwen-sim");
                    Assert(WaitUntil(delegate { return !qCore.GetFrameSnapshot().IsUpdating; }, 2000), "Qwen first read completes");
                    Assert(qCore.OnWindowFactsIsExtensionReady("qwen-sim"), "Qwen process registered via descriptor");
                    qCore.RefreshCurrentNow();
                    Assert(WaitUntil(delegate { return !qCore.GetFrameSnapshot().IsUpdating; }, 2000), "Qwen second read completes");
                    var qf = qCore.GetFrameSnapshot();
                    Assert(qf.ShortAction == ShortActionKind.Consume && qf.ActionDeltaText.IndexOf("次") >= 0 && qf.ActionDeltaText.IndexOf("¥") < 0,
                        "count-based consumption (100->97 times) triggers one short action in unit 次, not ¥");
                    Pump(qCore, 250);
                    qCore.RefreshCurrentNow(); // day rollover 97 -> 100 in day2
                    Assert(WaitUntil(delegate { return !qCore.GetFrameSnapshot().IsUpdating; }, 2000), "Qwen day rollover read completes");
                    Assert(qCore.GetFrameSnapshot().ShortAction != ShortActionKind.Consume, "daily reset to 100 not reported as consumption");
                }
            }
        }

        private static void TestRenderAndHandles(string assetsDir)
        {
            var assets = new AssetSource(assetsDir);
            var kMod = new KimiModule(10);
            var cMod = new CodexModule(10, true);
            string[] scenarios = { "normal", "low", "exhausted", "offline", "enter_freeze", "consume_freeze", "partial_missing" };

            using (var kView = kMod.CreateView(assets))
            using (var cView = cMod.CreateView(assets))
            {
                // Warmup.
                for (int i = 0; i < 5; i++) DrawPairOnce(kView, cView, assetsDir);
                GC.Collect(); GC.WaitForPendingFinalizers(); GC.Collect();
                var m0 = MemorySampler.Sample(System.Diagnostics.Process.GetCurrentProcess().Id);

                int nonEmpty = 0;
                for (int round = 0; round < 6; round++)
                {
                    foreach (string sc in scenarios)
                    {
                        using (var bmp = new Bitmap(340, 340, PixelFormat.Format32bppArgb))
                        using (var ds = new DrawSurface(bmp))
                        {
                            var frame = MakeRenderFrame("kimi", sc);
                            kView.Draw(ds, frame);
                            int nonZero = CountNonTransparentPixels(bmp);
                            if (nonZero > 1000) nonEmpty++;
                        }
                        using (var bmp = new Bitmap(340, 340, PixelFormat.Format32bppArgb))
                        using (var ds = new DrawSurface(bmp))
                        {
                            var frame = MakeRenderFrame("codex", sc);
                            cView.Draw(ds, frame);
                            if (CountNonTransparentPixels(bmp) > 1000) nonEmpty++;
                        }
                    }
                    GC.Collect(); GC.WaitForPendingFinalizers();
                }

                GC.Collect(); GC.WaitForPendingFinalizers(); GC.Collect();
                var m1 = MemorySampler.Sample(System.Diagnostics.Process.GetCurrentProcess().Id);
                Assert(nonEmpty == scenarios.Length * 2 * 6, "all 7 scenarios x 2 real views x 6 rounds render non-empty pixels");
                Assert(m1.GdiObjects - m0.GdiObjects < 40, "GDI object count stable across 84 real renders (delta=" + (m1.GdiObjects - m0.GdiObjects) + ")");
                Assert(m1.UserObjects - m0.UserObjects < 40, "USER object count stable across renders (delta=" + (m1.UserObjects - m0.UserObjects) + ")");

                // Drawn real Kimi view handles mirror + free/dock calls via IMirrorPolicy without corrupting text.
                var kv = kView as KimiCharacterView;
                Assert(kv != null && kv.ResolveMirror("right", false) == true && kv.ResolveMirror("left", false) == false, "Kimi mirror policy puts ring on outer corner side");
            }
        }

        private static void DrawPairOnce(ICharacterView kv, ICharacterView cv, string assetsDir)
        {
            using (var bmp = new Bitmap(300, 300, PixelFormat.Format32bppArgb))
            using (var ds = new DrawSurface(bmp))
            {
                kv.Draw(ds, MakeRenderFrame("kimi", "normal"));
                cv.Draw(ds, MakeRenderFrame("codex", "low"));
            }
        }

        private static CharacterFrame MakeRenderFrame(string agentId, string group)
        {
            double longUsed = group == "low" ? 43 : (group == "exhausted" ? 100 : 30);
            double shortUsed = group == "low" ? 98 : (group == "exhausted" ? 100 : 20);
            bool missing = group == "offline";
            var snap = new QuotaSnapshot { AgentId = agentId, Status = missing ? SnapshotStatus.Unavailable : SnapshotStatus.Ok, ModeKey = "m" };
            snap.Metrics.Add(new MetricValue { Key = "long_used", Value = missing ? (double?)null : longUsed, Unit = "%", Status = missing ? MetricStatus.Missing : MetricStatus.Ok, ResetsAtUtc = DateTime.UtcNow.AddDays(5) });
            snap.Metrics.Add(new MetricValue { Key = "long_remaining", Value = missing ? (double?)null : (100 - longUsed), Unit = "%", Status = missing ? MetricStatus.Missing : MetricStatus.Ok, ResetsAtUtc = DateTime.UtcNow.AddDays(5) });
            snap.Metrics.Add(new MetricValue { Key = "short_used", Value = missing ? (double?)null : shortUsed, Unit = "%", Status = missing ? MetricStatus.Missing : MetricStatus.Ok, ResetsAtUtc = DateTime.UtcNow.AddHours(2) });
            if (agentId == "kimi") snap.Metrics.Add(new MetricValue { Key = "extra_balance", Value = 5.0, Unit = "¥", Status = MetricStatus.Ok });

            return new CharacterFrame
            {
                AgentId = agentId, Snapshot = snap,
                State = group == "low" ? SustainedState.Low : (group == "exhausted" ? SustainedState.Exhausted : (missing ? SustainedState.Offline : SustainedState.Normal)),
                ShortAction = group == "enter_freeze" ? ShortActionKind.Enter : (group == "consume_freeze" ? ShortActionKind.Consume : ShortActionKind.None),
                ActionProgress = 0.4f, IsTestMode = true, AttentionKeys = group == "low" ? new List<string> { "short_used" } : new List<string>(),
                CanvasWidth = agentId == "kimi" ? 1304 : 1200, CanvasHeight = agentId == "kimi" ? 1024 : 1100
            };
        }

        private static int CountNonTransparentPixels(Bitmap bmp)
        {
            BitmapData bd = bmp.LockBits(new Rectangle(0, 0, bmp.Width, bmp.Height), ImageLockMode.ReadOnly, PixelFormat.Format32bppArgb);
            try
            {
                int count = 0;
                byte[] row = new byte[bmp.Width * 4];
                for (int y = 0; y < bmp.Height; y += 2)
                {
                    System.Runtime.InteropServices.Marshal.Copy(IntPtr.Add(bd.Scan0, y * bd.Stride), row, 0, row.Length);
                    for (int i = 3; i < row.Length; i += 8) if (row[i] > 20) count++;
                }
                return count;
            }
            finally { bmp.UnlockBits(bd); }
        }

        // ---------------- helpers ----------------

        private static WindowFacts MakeWin(string proc, long hwnd)
        {
            return new WindowFacts { Handle = new IntPtr(hwnd), ProcessName = proc, NormalizedProcessName = ProcessNameNormalizer.Normalize(proc) };
        }

        private static QuotaSnapshot MakeCodexSnap(double shortUsed, double longUsed, DateTime resetUtc)
        {
            return new QuotaSnapshot
            {
                AgentId = "codex", ScopeKey = "plan:plus|pool:codex", ModeKey = "subscription:codex", Status = SnapshotStatus.Ok, ObservedAtUtc = DateTime.UtcNow,
                Metrics = new List<MetricValue>
                {
                    new MetricValue { Key = "long_used", Label = "周已用", Unit = "%", Value = longUsed, ValueKind = "used", PeriodMinutes = 10080, ResetsAtUtc = resetUtc.AddDays(5), Status = MetricStatus.Ok },
                    new MetricValue { Key = "long_remaining", Label = "周剩余", Unit = "%", Value = 100 - longUsed, ValueKind = "remaining", PeriodMinutes = 10080, ResetsAtUtc = resetUtc.AddDays(5), Status = MetricStatus.Ok },
                    new MetricValue { Key = "short_used", Label = "5小时已用", Unit = "%", Value = shortUsed, ValueKind = "used", PeriodMinutes = 300, ResetsAtUtc = resetUtc, Status = MetricStatus.Ok }
                }
            };
        }

        private static void Pump(PetCore core, int ms)
        {
            DateTime end = DateTime.UtcNow.AddMilliseconds(ms);
            while (DateTime.UtcNow < end) { core.Tick(); Thread.Sleep(15); }
        }

        private static bool WaitUntil(Func<bool> cond, int timeoutMs)
        {
            DateTime end = DateTime.UtcNow.AddMilliseconds(timeoutMs);
            while (DateTime.UtcNow < end) { if (cond()) return true; Thread.Sleep(20); }
            return cond();
        }

        private static string ArgValue(string[] args, string key, string fallback)
        {
            for (int i = 0; i + 1 < args.Length; i++) if (args[i] == key) return args[i + 1];
            return fallback;
        }

        private sealed class FakeAssetSource : IAssetSource
        {
            public string ResolvePath(string relativePath) { return relativePath; }
            public Image LoadImage(string relativePath) { return new Bitmap(10, 10); }
            public string ReadText(string relativePath) { return "{}"; }
        }
    }

    internal static class TestCoreExtensions
    {
        public static bool OnWindowFactsIsExtensionReady(this PetCore core, string expectedId)
        {
            var m = new ExactProcessMatcher().Match(MakeWinPublic("QwenSim.exe"), core.GetEnabledDescriptors());
            return m.Kind == MatchKind.Hit && m.AgentId == expectedId;
        }

        private static WindowFacts MakeWinPublic(string proc)
        {
            return new WindowFacts { Handle = new IntPtr(777), ProcessName = proc, NormalizedProcessName = ProcessNameNormalizer.Normalize(proc) };
        }
    }
}
