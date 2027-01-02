using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Imaging;
using System.IO;
using System.Web.Script.Serialization;
using AiQuotaPet.Agents.Codex.Data;
using AiQuotaPet.Agents.Codex.Policy;
using AiQuotaPet.Agents.Codex.View;
using AiQuotaPet.App;
using AiQuotaPet.Contracts;
using AiQuotaPet.Core;
using AiQuotaPet.Presentation;
using AiQuotaPet.Rules;
using AiQuotaPet.Storage;

namespace AiQuotaPet.Tests
{
    internal static class CodexHandheldTests
    {
        public static void RunAll(Action<bool, string> c, string tempRoot, string assetsDir)
        {
            string codexDir = Path.Combine(assetsDir, "codex", "default");
            string root = Path.Combine(tempRoot, "codex-handheld-tests");
            Directory.CreateDirectory(root);

            var layout = LayoutLoader.LoadFromFile(Path.Combine(codexDir, "layout.json"));
            c(layout.CanvasWidth == 1717 && layout.CanvasHeight == 1373 && layout.Regions.Count == 0, "handheld layout canvas 1717x1373 and empty Regions");
            c(layout.Quads.ContainsKey("panel") && layout.Quads["panel"].Count == 4 && layout.Ring != null, "handheld layout has 4-point panel quad and Ring");
            c(layout.Images["normal"] == layout.Images["enter"] && layout.Images["normal"] != layout.Images["low"]
              && layout.Images["normal"] != layout.Images["offline"] && layout.Images["consume"] != layout.Images["low"], "five-group image mapping distinct where required and enter==normal");
            c(LayoutLoader.Validate(layout, "codex", delegate(string rel)
            {
                return File.Exists(Path.Combine(codexDir, rel.Replace('/', Path.DirectorySeparatorChar)));
            }).Count == 0, "handheld layout passes Validate against real asset files");
            string[] names = { "normal", "consume", "low", "offline", "fallback" };
            bool sizesOk = true;
            foreach (string n in names)
            {
                using (var bmp = new Bitmap(Path.Combine(codexDir, "images", n + ".png")))
                    if (bmp.Width != 1717 || bmp.Height != 1373) sizesOk = false;
            }
            c(sizesOk, "all five transparent PNGs decode at 1717x1373");
            c(File.ReadAllBytes(Path.Combine(codexDir, "images", "normal.png")).Length > 0
              && Sha256File(Path.Combine(codexDir, "images", "normal.png")) == Sha256File(Path.Combine(codexDir, "images", "fallback.png")),
              "fallback.png is exact copy of normal.png");

            string settingsPath = Path.Combine(root, "preview-settings.json");
            using (var core = new PetCore(AgentCatalog.CreateModules(10.0, false), new ExactProcessMatcher(), new AssetSource(assetsDir), new SettingsStore(settingsPath)) { AutoRefreshEnabled = false })
            {
                TestContentRules(c, core);
                TestViewAndFallback(c, core, root, assetsDir, layout);
            }

            c(Directory.GetFiles(Path.Combine(codexDir, "images"), "*.png").Length >= 5, "assets folder intact after read-only view tests");
        }

        private static void TestContentRules(Action<bool, string> c, PetCore core)
        {
            var low = Preview(core, "low");
            var lc = CodexPanelRenderer.BuildContent(low);
            c(lc.LeftValue == "43" && lc.RightValue == "57" && lc.RingValue == "98%", "low 43/57/98 values formatted without percent on columns");
            c(!lc.LeftAttention && !lc.RightAttention && lc.RingAlert && lc.Footer.Contains("5h偏紧") && !lc.Footer.Contains("周偏紧"), "43/57 + 5h 98% clearly attributes alert to short period");
            c(low.State == SustainedState.Low && low.ShortAction == ShortActionKind.None, "low preview state comes from policy");

            var frame = new CharacterFrame();
            var shortWindow = new MetricValue { Key = "short_used", PeriodMinutes = 300, Value = 79.999 };
            frame.Snapshot.Metrics.Add(shortWindow);
            DateTime local = new DateTime(2027, 1, 2, 23, 45, 0, DateTimeKind.Local);
            DateTime utc = local.ToUniversalTime();
            shortWindow.ResetsAtUtc = local.AddMinutes(85).ToUniversalTime();
            Func<RingContent> read = () => RingContent.Create(frame, "5h 已用", false, utc);
            c(read().Value == "79.99%" && read().Reset == "", "raw short usage governs layout before 80%");
            shortWindow.Value = 80;
            c(read().Reset == "明日 01:10", "midnight rollover uses explicit tomorrow label");
            utc = utc.AddMinutes(20);
            c(read().Reset == "01:10 重置", "local midnight changes visible reset without a new snapshot");
            shortWindow.Value = 100;
            c(read().Ratio == 1 && read().Reset.Length > 0, "exhaustion retains valid reset");
            frame.IsStale = true;
            c(read().Reset == "" && read().Stale, "stale suppresses reset");
            frame.IsStale = false;
            frame.State = SustainedState.Offline;
            c(read().Reset == "" && read().Stale, "offline suppresses reset");
            frame.State = SustainedState.Normal;
            shortWindow.ResetsAtUtc = utc;
            c(read().Reset == "" && read().Value == "100%", "reset time alone never grants quota");
            shortWindow.ResetsAtUtc = null;
            c(read().Reset == "", "missing reset restores two-line layout");
            shortWindow.Value = 0;
            c(read().Value == "0%" && read().Reset == "", "reset recovery");
            shortWindow.Value = double.NaN;
            c(read().Missing && read().Value == "--", "invalid value is neutral");

            var prec = CodexPanelRenderer.BuildContent(Preview(core, "precision"));
            c(prec.LeftValue == "99.99" && prec.RightValue == "0.01", "99.99 and 0.01 precision preserved");
            c(CodexPanelRenderer.FormatPanelNumber(MakeMetric("long_used", 0.004)) == "0.01"
              && CodexPanelRenderer.FormatPanelNumber(MakeMetric("long_used", 99.998)) == "99.99"
              && CodexPanelRenderer.FormatPanelNumber(MakeMetric("long_used", 100)) == "100"
              && CodexPanelRenderer.FormatPanelNumber(MakeMetric("long_used", 0)) == "0", "boundary values never round into 0 or 100 prematurely");

            var exBoth = CodexPanelRenderer.BuildContent(Preview(core, "exhausted"));
            c(exBoth.LeftValue == "100" && exBoth.RightValue == "0" && exBoth.Footer.Contains("周/5h已耗尽"), "dual exhaustion text names both periods");
            var exShort = CodexPanelRenderer.BuildContent(Preview(core, "short_exhausted"));
            c(exShort.Footer == "5h已耗尽" && exShort.RingAlert && !exShort.LeftAttention, "short-only exhaustion names 5h and leaves long column normal");
            var exLong = CodexPanelRenderer.BuildContent(Preview(core, "long_exhausted"));
            c(exLong.Footer == "周已耗尽" && !exLong.RingAlert, "long-only exhaustion names week and leaves ring normal");

            var dual = CodexPanelRenderer.BuildContent(Preview(core, "dual_alert"));
            c(dual.Footer == "双周期告警" && dual.LeftAttention && dual.RingAlert, "dual low-period alert names both and highlights both");

            var partMiss = CodexPanelRenderer.BuildContent(Preview(core, "partial_missing"));
            c(partMiss.LeftValue == "--" && partMiss.RightValue == "--" && partMiss.RingValue == "31%" && partMiss.Footer.Contains("周缺数据") && !partMiss.LeftAttention, "missing long period shows -- and week-missing text without hiding valid short ring");
            var shortMiss = CodexPanelRenderer.BuildContent(Preview(core, "short_missing"));
            c(shortMiss.LeftValue == "43" && shortMiss.RightValue == "57" && shortMiss.RingValue == "--" && shortMiss.RingMissing && !shortMiss.RingAlert && shortMiss.Footer.Contains("5h缺数据"), "missing short period neutral ring and 5h-missing text while keeping long values");

            var notLogin = CodexPanelRenderer.BuildContent(Preview(core, "not_logged_in"));
            c(notLogin.Footer == "未登录" && notLogin.LeftValue == "--" && notLogin.RingValue == "--" && !notLogin.RingAlert, "not-logged-in shows 未登录 and neutral missing ring, no false alert");
            var offline = CodexPanelRenderer.BuildContent(Preview(core, "offline"));
            c(offline.Footer == "离线" && offline.RingMissing && !offline.RingAlert, "offline without usable metrics shows 离线 and neutral ring");

            var offlineLast = Preview(core, "normal");
            offlineLast.State = SustainedState.Offline;
            offlineLast.Snapshot.Status = SnapshotStatus.Unavailable;
            var olc = CodexPanelRenderer.BuildContent(offlineLast);
            c(olc.Footer == "离线·上次值" && olc.LeftValue == "43" && !olc.RingAlert, "offline with last good values labels 离线·上次值 and suppresses red alert styling");

            var stale = Preview(core, "stale_last");
            var sc = CodexPanelRenderer.BuildContent(stale);
            c(stale.IsStale && sc.Footer.Contains("上次有效值") && sc.LeftValue == "43", "stale last values marked by text and keep numbers");

            var consume = CodexPanelRenderer.BuildContent(Preview(core, "consume_freeze"));
            c(consume.Footer.Contains("消耗") && consume.Footer.Contains("5h +3%"), "consume action shows delta text in footer");

            PumpUntilIdle(core, "switch_interrupt", 5000);
            var afterInterrupt = core.GetFrameSnapshot();
            c(afterInterrupt.ShortAction == ShortActionKind.None && afterInterrupt.State == SustainedState.Low
              && afterInterrupt.Snapshot.GetMetric("short_used").Value == 98.0
              && CodexPanelRenderer.BuildContent(afterInterrupt).RingValue == "98%", "switch_interrupt converges to latest Low state and clears action after animation ends");

            PumpUntilIdle(core, "consume_to_exhausted", 6000);
            var afterConsume = core.GetFrameSnapshot();
            var ec = CodexPanelRenderer.BuildContent(afterConsume);
            c(afterConsume.ShortAction == ShortActionKind.None && afterConsume.State == SustainedState.Exhausted
              && afterConsume.Snapshot.GetMetric("short_used").Value == 100.0 && ec.Footer.Contains("已耗尽"),
              "consume_to_exhausted ends action and lands on Exhausted state with 5h exhausted footer");

            var periodChange = Preview(core, "normal");
            periodChange.Snapshot.GetMetric("long_used").Label = "日已用";
            periodChange.Snapshot.GetMetric("long_used").Unit = "%";
            periodChange.Snapshot.GetMetric("short_used").PeriodMinutes = 120;
            var pcc = CodexPanelRenderer.BuildContent(periodChange);
            c(pcc.LeftLabel == "日已用%" && pcc.RingLabel == "2h 已用", "period label updates from metric period and unit is not duplicated");

            var s120 = Preview(core, "low");
            s120.Snapshot.GetMetric("short_used").PeriodMinutes = 120;
            var s120c = CodexPanelRenderer.BuildContent(s120);
            c(s120c.RingLabel == "2h 已用" && s120c.Footer == "2h偏紧" && !s120c.Footer.Contains("5h"), "120min short alert ring and footer both use 2h instead of hardcoded 5h");

            var s90 = Preview(core, "short_missing");
            s90.Snapshot.GetMetric("short_used").PeriodMinutes = 90;
            var s90c = CodexPanelRenderer.BuildContent(s90);
            c(s90c.RingLabel == "90m 已用" && s90c.Footer.Contains("90m缺数据") && !s90c.Footer.Contains("5h"), "90min non-integer-hour short missing uses 90m in ring and footer");

            var s90ex = Preview(core, "short_exhausted");
            s90ex.Snapshot.GetMetric("short_used").PeriodMinutes = 90;
            var s90exc = CodexPanelRenderer.BuildContent(s90ex);
            c(s90exc.Footer == "90m已耗尽", "90min short exhaustion footer uses 90m已耗尽");

            var longDay = Preview(core, "normal");
            longDay.State = SustainedState.Low;
            longDay.AttentionKeys = new List<string> { "long_used" };
            longDay.Snapshot.GetMetric("long_used").PeriodMinutes = 1440;
            longDay.Snapshot.GetMetric("long_used").Label = "日已用";
            longDay.Snapshot.GetMetric("long_remaining").PeriodMinutes = 1440;
            longDay.Snapshot.GetMetric("long_remaining").Label = "日剩余";
            var ldc = CodexPanelRenderer.BuildContent(longDay);
            longDay.State = SustainedState.Exhausted;
            var ldcEx = CodexPanelRenderer.BuildContent(longDay);
            longDay.State = SustainedState.Low;
            longDay.AttentionKeys.Clear();
            longDay.Snapshot.GetMetric("long_used").Value = null;
            longDay.Snapshot.GetMetric("long_used").Status = MetricStatus.Missing;
            var ldcMiss = CodexPanelRenderer.BuildContent(longDay);
            c(ldc.LeftLabel == "日已用%" && ldc.RightLabel == "日剩余%" && ldc.Footer == "日偏紧" && ldcEx.Footer == "日已耗尽" && ldcMiss.Footer.Contains("日缺数据"), "daily long period titles and footer alert/exhaust/missing use 日 instead of 周");

            // End-to-end: raw JSON -> CodexRateLimitsParser -> CodexQuotaPolicy -> panel & footer content.
            var serializer = new JavaScriptSerializer();
            var raw2160 = serializer.Deserialize<Dictionary<string, object>>("{\"rateLimits\":{\"limitId\":\"codex\",\"planType\":\"plus\",\"primary\":{\"windowDurationMins\":2160,\"usedPercent\":95,\"resetsAt\":1799114060},\"secondary\":{\"windowDurationMins\":300,\"usedPercent\":42,\"resetsAt\":1798565573}}}");
            var snap2160 = CodexRateLimitsParser.Parse(raw2160);
            var policy2160 = new CodexQuotaPolicy(10.0);
            var dec2160 = policy2160.Evaluate(null, snap2160);
            var frame2160 = new CharacterFrame { Snapshot = snap2160, State = dec2160.State, AttentionKeys = new List<string>(dec2160.AttentionKeys), ShortAction = ShortActionKind.None };
            var fc2160 = CodexPanelRenderer.BuildContent(frame2160);
            c(fc2160.LeftLabel == "36小时已用%" && fc2160.RightLabel == "36小时剩余%" && fc2160.LeftValue == "95" && fc2160.RightValue == "5" && fc2160.Footer == "36小时偏紧" && fc2160.LeftAttention,
                "raw 2160min JSON through parser+policy renders 36小时 titles and 36小时偏紧 footer");
            var raw2160ex = serializer.Deserialize<Dictionary<string, object>>("{\"rateLimits\":{\"limitId\":\"codex\",\"planType\":\"plus\",\"primary\":{\"windowDurationMins\":2160,\"usedPercent\":100,\"resetsAt\":1799114060},\"secondary\":{\"windowDurationMins\":300,\"usedPercent\":42,\"resetsAt\":1798565573}}}");
            var snap2160ex = CodexRateLimitsParser.Parse(raw2160ex);
            var dec2160ex = policy2160.Evaluate(null, snap2160ex);
            var fc2160ex = CodexPanelRenderer.BuildContent(new CharacterFrame { Snapshot = snap2160ex, State = dec2160ex.State, AttentionKeys = new List<string>(dec2160ex.AttentionKeys), ShortAction = ShortActionKind.None });
            c(dec2160ex.State == SustainedState.Exhausted && fc2160ex.Footer == "36小时已耗尽" && fc2160ex.RightValue == "0", "raw 2160min exhaustion JSON renders 36小时已耗尽 footer");
        }

        private static void TestViewAndFallback(Action<bool, string> c, PetCore core, string root, string assetsDir, CharacterLayout layout)
        {
            var assets = new AssetSource(assetsDir);
            using (var view = new CodexPlaceholderView(assets))
            {
                c(view.UseHandheldBoard && view.LayoutCanvasWidth == 1717 && view.LayoutCanvasHeight == 1373 && view.LayoutFallbackReason == "", "view selects handheld path on handheld layout");
                c(!view.ResolveMirror("right", false) && view.ResolveMirror("left", false) && !view.ResolveMirror("left", true) && view.ResolveMirror("right", true), "handheld mirror puts ring on outer side for left/right docks and manual flip toggles");

                string[] scenarios = { "normal", "low", "exhausted", "offline", "consume_freeze", "enter_freeze", "short_missing", "partial_missing" };
                int[] heights = { 340, 454, 624 };
                bool allNonEmpty = true, transformClean = true;
                foreach (int h in heights)
                {
                    int w = (int)Math.Round(h * (double)view.LayoutCanvasWidth / view.LayoutCanvasHeight);
                    foreach (bool mirror in new[] { false, true })
                    {
                        foreach (string sc in scenarios)
                        {
                            using (var bmp = new Bitmap(w, h, PixelFormat.Format32bppArgb))
                            using (var ds = new DrawSurface(bmp))
                            {
                                ds.Clear();
                                core.PreviewScenarioForAgent("codex", sc);
                                var f = core.GetFrameSnapshot();
                                f.Mirror = mirror;
                                view.Draw(ds, f);
                                ds.DisposeGraphics();
                                if (CountNonZero(bmp) < w * h / 20) allNonEmpty = false;
                            }
                        }
                    }
                }
                // Explicit transform restoration check on a fresh Graphics.
                using (var bmp = new Bitmap(425, 340)) using (var g = Graphics.FromImage(bmp)) using (var ds = new DrawSurface(bmp))
                {
                    ds.Clear();
                    core.PreviewScenarioForAgent("codex", "consume_freeze");
                    var f = core.GetFrameSnapshot();
                    f.Mirror = true;
                    var before = g.Transform.Elements;
                    view.Draw(ds, f);
                    var after = g.Transform.Elements;
                    for (int i = 0; i < before.Length; i++) if (Math.Abs(before[i] - after[i]) > 0.0001f) transformClean = false;
                }
                c(allNonEmpty, "handheld view renders non-empty across 3 sizes x 2 mirrors x 8 scenarios");
                c(transformClean, "handheld draw restores Graphics transform after mirrored consume animation");

                GC.Collect(); GC.WaitForPendingFinalizers(); GC.Collect();
                var m0 = MemorySampler.Sample(System.Diagnostics.Process.GetCurrentProcess().Id);
                for (int r = 0; r < 5; r++)
                {
                    foreach (string sc in scenarios)
                    {
                        core.PreviewScenarioForAgent("codex", sc);
                        using (var bmp = new Bitmap(425, 340)) using (var ds = new DrawSurface(bmp))
                        {
                            ds.Clear();
                            view.Draw(ds, core.GetFrameSnapshot());
                            ds.DisposeGraphics();
                        }
                    }
                    view.ReleaseHeavyResources();
                }
                GC.Collect(); GC.WaitForPendingFinalizers(); GC.Collect();
                var m1 = MemorySampler.Sample(System.Diagnostics.Process.GetCurrentProcess().Id);
                c(m1.GdiObjects - m0.GdiObjects < 30, "GDI objects stable across repeated draw + ReleaseHeavyResources cycles (delta=" + (m1.GdiObjects - m0.GdiObjects) + ")");
                using (var bmp = new Bitmap(425, 340)) using (var ds = new DrawSurface(bmp))
                {
                    ds.Clear();
                    core.PreviewScenarioForAgent("codex", "normal");
                    view.Draw(ds, core.GetFrameSnapshot());
                    ds.DisposeGraphics();
                    c(CountNonZero(bmp) > 1000, "view renders normally again after ReleaseHeavyResources");
                }
            }

            // Fallback A: single missing image -> fallback.png used, handheld stays active.
            string caseA = CopyHandheldAssets(Path.Combine(root, "caseA"), assetsDir);
            File.Delete(Path.Combine(caseA, "codex", "default", "images", "low.png"));
            using (var view = new CodexPlaceholderView(new AssetSource(caseA)))
            using (var bmp = new Bitmap(425, 340)) using (var ds = new DrawSurface(bmp))
            {
                core.PreviewScenarioForAgent("codex", "low");
                var f = core.GetFrameSnapshot();
                view.Draw(ds, f);
                ds.DisposeGraphics();
                c(view.UseHandheldBoard && view.LayoutFallbackReason == "" && CountNonZero(bmp) > 10000, "missing single low.png falls back to fallback image and keeps handheld board");
            }

            // Fallback A2: delete image files AFTER construction -> GetScaledSprite fallback works at runtime too.
            string caseA2 = CopyHandheldAssets(Path.Combine(root, "caseA2"), assetsDir);
            using (var view = new CodexPlaceholderView(new AssetSource(caseA2)))
            {
                File.Delete(Path.Combine(caseA2, "codex", "default", "images", "low.png"));
                using (var bmp = new Bitmap(425, 340)) using (var ds = new DrawSurface(bmp))
                {
                    core.PreviewScenarioForAgent("codex", "low");
                    view.Draw(ds, core.GetFrameSnapshot());
                    ds.DisposeGraphics();
                    c(view.UseHandheldBoard && CountNonZero(bmp) > 10000, "runtime missing low.png after startup uses fallback.png without leaving blank frame");
                }
                // Fallback B at runtime: delete every candidate image so handheld sprite and fallback both fail.
                foreach (var fpath in Directory.GetFiles(Path.Combine(caseA2, "codex", "default", "images"), "*.png")) File.Delete(fpath);
                using (var bmp = new Bitmap(495, 454)) using (var ds = new DrawSurface(bmp))
                {
                    view.Draw(ds, core.GetFrameSnapshot());
                    ds.DisposeGraphics();
                    c(!view.UseHandheldBoard && view.Layout.Regions.Count == 3 && view.Layout.CanvasWidth == 1200, "runtime loss of all handheld images switches to full legacy placeholder layout");
                }
            }

            // Fallback B: corrupt JSON -> full legacy layout.
            string caseB = CopyHandheldAssets(Path.Combine(root, "caseB"), assetsDir);
            File.WriteAllText(Path.Combine(caseB, "codex", "default", "layout.json"), "{not valid json");
            using (var view = new CodexPlaceholderView(new AssetSource(caseB)))
            using (var bmp = new Bitmap(495, 454)) using (var ds = new DrawSurface(bmp))
            {
                core.PreviewScenarioForAgent("codex", "normal");
                view.Draw(ds, core.GetFrameSnapshot());
                ds.DisposeGraphics();
                c(!view.UseHandheldBoard && view.Layout.Regions.Count == 3 && view.LayoutCanvasWidth == 1200 && view.LayoutFallbackReason.Length > 0 && view.ResolveMirror("right", true), "corrupt layout.json restores legacy 1200x1100 layout with banner/cards and legacy mirror policy");
            }

            // Fallback B2: structurally invalid layout (quad out of canvas) -> legacy layout.
            string caseB2 = CopyHandheldAssets(Path.Combine(root, "caseB2"), assetsDir);
            var bad = LayoutLoader.LoadFromFile(Path.Combine(caseB2, "codex", "default", "layout.json"));
            bad.Quads["panel"][0].X = 99999;
            File.WriteAllText(Path.Combine(caseB2, "codex", "default", "layout.json"), LayoutLoader.Serialize(bad));
            using (var view = new CodexPlaceholderView(new AssetSource(caseB2)))
                c(!view.UseHandheldBoard && view.Layout.Regions.Count == 3 && view.LayoutFallbackReason.Contains("layout_invalid"), "out-of-bounds panel quad rejected by Validate and falls back to legacy layout");

            // Fallback B3: valid structure but zero decodable images -> legacy layout immediately.
            string caseB3 = CopyHandheldAssets(Path.Combine(root, "caseB3"), assetsDir);
            foreach (var fpath in Directory.GetFiles(Path.Combine(caseB3, "codex", "default", "images"), "*.png")) File.Delete(fpath);
            using (var view = new CodexPlaceholderView(new AssetSource(caseB3)))
                c(!view.UseHandheldBoard && view.Layout.Regions.Count == 3 && view.LayoutFallbackReason == "handheld_no_usable_image", "no usable image at startup restores legacy placeholder layout");

            // Partial handheld layouts (empty Regions, missing Ring or missing panel or partial legacy Regions) -> full legacy cards.
            string[] partialKinds = { "no_ring", "no_panel_key", "partial_regions" };
            foreach (string pk in partialKinds)
            {
                string caseP = CopyHandheldAssets(Path.Combine(root, "casePartial_" + pk), assetsDir);
                var pl = LayoutLoader.LoadFromFile(Path.Combine(caseP, "codex", "default", "layout.json"));
                if (pk == "no_ring") pl.Ring = null;
                else if (pk == "no_panel_key") pl.Quads.Remove("panel");
                else { pl.Quads = new Dictionary<string, List<Vec2>>(); pl.Ring = null; pl.Regions = new Dictionary<string, LayoutRect> { { "long_used", new LayoutRect(70, 840, 320, 190) } }; }
                File.WriteAllText(Path.Combine(caseP, "codex", "default", "layout.json"), LayoutLoader.Serialize(pl));
                using (var view = new CodexPlaceholderView(new AssetSource(caseP)))
                using (var bmp = new Bitmap(600, 550, PixelFormat.Format32bppArgb)) using (var ds = new DrawSurface(bmp))
                {
                    core.PreviewScenarioForAgent("codex", "normal");
                    view.Draw(ds, core.GetFrameSnapshot());
                    ds.DisposeGraphics();
                    bool cardsVisible = HasCardFill(bmp, 35, 420, 160, 95) && HasCardFill(bmp, 220, 420, 160, 95) && HasCardFill(bmp, 405, 420, 160, 95);
                    c(!view.UseHandheldBoard && view.Layout.Regions.Count == 3 && view.LayoutCanvasWidth == 1200 && view.LayoutFallbackReason.Length > 0,
                        "incomplete layout (" + pk + ") restores full 1200x1100 layout with reason=" + view.LayoutFallbackReason);
                    c(cardsVisible, "incomplete layout (" + pk + ") draws all three metric cards visibly");
                }
            }

            // Legacy explicit layout continues to draw cards + banner without panel path.
            string caseLegacy = Path.Combine(root, "caseLegacy");
            string legacyImgDir = Path.Combine(caseLegacy, "codex", "default", "images");
            Directory.CreateDirectory(legacyImgDir);
            File.Copy(Path.Combine(codexDirOf(assetsDir), "images", "placeholder.png"), Path.Combine(legacyImgDir, "placeholder.png"), true);
            var legacy = CodexPlaceholderView.CreateLegacyPlaceholderLayout();
            File.WriteAllText(Path.Combine(caseLegacy, "codex", "default", "layout.json"), LayoutLoader.Serialize(legacy));
            using (var view = new CodexPlaceholderView(new AssetSource(caseLegacy)))
            using (var bmp = new Bitmap(340, 311)) using (var ds = new DrawSurface(bmp))
            {
                core.PreviewScenarioForAgent("codex", "low");
                view.Draw(ds, core.GetFrameSnapshot());
                ds.DisposeGraphics();
                c(!view.UseHandheldBoard && view.Layout.Regions.Count == 3 && view.LayoutFallbackReason == "" && view.Layout.Regions["long_used"].X == 70 && CountNonZero(bmp) > 10000, "legacy layout renders banner and 3 cards path independently without fallback reason");
            }
        }

        private static bool HasCardFill(Bitmap bmp, int x0, int y0, int w, int h)
        {
            int n = 0;
            for (int y = y0; y < y0 + h; y += 2)
                for (int x = x0; x < x0 + w; x += 2)
                {
                    var c = bmp.GetPixel(x, y);
                    if (c.A > 150 && Math.Abs(c.R - 22) < 30 && Math.Abs(c.G - 31) < 30 && Math.Abs(c.B - 52) < 30) n++;
                }
            return n > 200;
        }

        private static string codexDirOf(string assetsDir) { return Path.Combine(assetsDir, "codex", "default"); }

        private static void PumpUntilIdle(PetCore core, string scenario, int timeoutMs)
        {
            core.PreviewScenarioForAgent("codex", scenario);
            var sw = System.Diagnostics.Stopwatch.StartNew();
            while (sw.ElapsedMilliseconds < timeoutMs)
            {
                System.Threading.Thread.Sleep(25);
                core.Tick();
                var f = core.GetFrameSnapshot();
                if (sw.ElapsedMilliseconds > 300 && f.ShortAction == ShortActionKind.None && sw.ElapsedMilliseconds > (scenario == "switch_interrupt" ? 1200 : 2600))
                    return;
            }
            throw new Exception("preview scenario did not settle within timeout: " + scenario);
        }

        private static CharacterFrame Preview(PetCore core, string scenario)
        {
            core.PreviewScenarioForAgent("codex", scenario);
            return core.GetFrameSnapshot();
        }

        private static MetricValue MakeMetric(string key, double? val)
        {
            return new MetricValue { Key = key, Label = key, Unit = "%", Value = val, ValueKind = "used", Status = val.HasValue ? MetricStatus.Ok : MetricStatus.Missing };
        }

        private static string CopyHandheldAssets(string targetRoot, string assetsDir)
        {
            CopyDir(codexDirOf(assetsDir), Path.Combine(targetRoot, "codex", "default"));
            return targetRoot;
        }

        private static void CopyDir(string src, string dst)
        {
            Directory.CreateDirectory(dst);
            foreach (string f in Directory.GetFiles(src)) File.Copy(f, Path.Combine(dst, Path.GetFileName(f)), true);
            foreach (string d in Directory.GetDirectories(src)) CopyDir(d, Path.Combine(dst, Path.GetFileName(d)));
        }

        private static string Sha256File(string path)
        {
            using (var sha = System.Security.Cryptography.SHA256.Create())
                return Convert.ToBase64String(sha.ComputeHash(File.ReadAllBytes(path)));
        }

        private static int CountNonZero(Bitmap bmp)
        {
            var bd = bmp.LockBits(new Rectangle(0, 0, bmp.Width, bmp.Height), ImageLockMode.ReadOnly, PixelFormat.Format32bppArgb);
            try
            {
                int n = 0;
                int stride = bd.Stride;
                byte[] row = new byte[stride];
                for (int y = 0; y < bmp.Height; y++)
                {
                    System.Runtime.InteropServices.Marshal.Copy(bd.Scan0 + y * stride, row, 0, stride);
                    for (int x = 3; x < stride; x += 4) if (row[x] > 0) n++;
                }
                return n;
            }
            finally { bmp.UnlockBits(bd); }
        }
    }
}
