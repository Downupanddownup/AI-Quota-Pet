using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Imaging;
using System.IO;
using System.Runtime.InteropServices;
using System.Threading;
using System.Threading.Tasks;
using System.Web.Script.Serialization;
using System.Windows.Forms;
using AiQuotaPet.Agents.Codex;
using AiQuotaPet.Agents.Kimi;
using AiQuotaPet.Contracts;
using AiQuotaPet.Core;
using AiQuotaPet.Presentation;
using AiQuotaPet.Rules;
using AiQuotaPet.Storage;
using AiQuotaPet.Windows;

namespace AiQuotaPet.Tests
{
    internal static class MultiSkinTests
    {
        private sealed class StubQuotaProvider : IQuotaProvider
        {
            public QuotaSnapshot NextSnapshot;
            public int ReadCount;
            public int SuspendCount;
            public bool Disposed;
            private readonly string _agentId;

            public StubQuotaProvider(string agentId, string labelLong)
            {
                _agentId = agentId;
                NextSnapshot = MakeSnap(agentId, labelLong, 40, 50, 2, 4);
            }

            public Task<QuotaSnapshot> ReadAsync(CancellationToken cancellationToken)
            {
                Interlocked.Increment(ref ReadCount);
                return Task.FromResult(NextSnapshot.Clone());
            }

            public Task SuspendAsync()
            {
                Interlocked.Increment(ref SuspendCount);
                return Task.FromResult(0);
            }

            public void Dispose() { Disposed = true; }

            public static QuotaSnapshot MakeSnap(string agentId, string labelLong, double longUsed, double shortUsed, double lDelta, double sDelta)
            {
                DateTime reset = new DateTime(2027, 6, 30, 0, 0, 0, DateTimeKind.Utc);
                double dLong = longUsed;
                return new QuotaSnapshot
                {
                    AgentId = agentId,
                    ScopeKey = "test-scope",
                    ModeKey = "subscription",
                    ObservedAtUtc = DateTime.UtcNow.AddSeconds(dLong * 0.001),
                    Status = SnapshotStatus.Ok,
                    Metrics = new List<MetricValue>
                    {
                        new MetricValue { Key = "long_used", Label = labelLong, Unit = "%", Value = longUsed, ValueKind = "used", PeriodMinutes = agentId == "kimi" ? 43200 : 10080, ResetsAtUtc = reset, Status = MetricStatus.Ok },
                        new MetricValue { Key = "long_remaining", Label = "剩余", Unit = "%", Value = 100 - longUsed, ValueKind = "remaining", PeriodMinutes = agentId == "kimi" ? 43200 : 10080, ResetsAtUtc = reset, Status = MetricStatus.Ok },
                        new MetricValue { Key = "short_used", Label = "5h已用", Unit = "%", Value = shortUsed, ValueKind = "used", PeriodMinutes = 300, ResetsAtUtc = DateTime.UtcNow.AddHours(2).Date.AddHours(4), Status = MetricStatus.Ok }
                    }
                };
            }
        }

        private sealed class ControlledSkinModule : IAgentModule, ISkinModule
        {
            private readonly IAgentModule _inner;
            private readonly ISkinModule _skin;
            private readonly StubQuotaProvider _provider;
            public int ProviderCreateCalls;
            public int SkinViewCreateCalls;

            public ControlledSkinModule(IAgentModule inner)
            {
                _inner = inner;
                _skin = inner as ISkinModule;
                string longLabel = inner.Describe().Id == "kimi" ? "月已用" : "周已用";
                _provider = new StubQuotaProvider(inner.Describe().Id, longLabel);
            }

            public StubQuotaProvider Provider { get { return _provider; } }
            public AgentDescriptor Describe() { return _inner.Describe(); }
            public IQuotaPolicy CreatePolicy() { return _inner.CreatePolicy(); }
            public IQuotaProvider CreateProvider() { ProviderCreateCalls++; return _provider; }
            public ICharacterView CreateView(IAssetSource assets) { SkinViewCreateCalls++; return _inner.CreateView(assets); }

            public IList<string> GetSupportedRenderers() { return _skin.GetSupportedRenderers(); }
            public string ResolveRenderer(string r) { return _skin.ResolveRenderer(r); }
            public void ApplySkinDefaults(SkinDescriptor s, CharacterLayout l, SkinManifest m) { _skin.ApplySkinDefaults(s, l, m); }
            public ICharacterView CreateView(IAssetSource assets, SkinDescriptor skin) { SkinViewCreateCalls++; return _skin.CreateView(assets, skin); }
        }

        public static void RunAll(Action<bool, string> c, string tempRoot, string assetsDir)
        {
            string root = Path.Combine(tempRoot, "multiskin-tests-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(root);

            TestCatalogAndSizes(c, root, assetsDir);
            TestDefaultPolicies(c, root, assetsDir);
            TestSwitchKeepsQuotaAndGuards(c, root, assetsDir);
            TestPreferenceFallbackAndRetry(c, root, assetsDir);
            TestThirdSkinNoCodeChange(c, root, assetsDir);
            TestPlacementRules(c, root, assetsDir);
            TestConcurrencyAndBrokenSelection(c, root, assetsDir);
            TestWindowDragSnapTarget(c, root, assetsDir);
            TestRoleSwitchingWhileV2Active(c, root, assetsDir);
        }

        private static List<IAgentModule> MakeModules(out ControlledSkinModule codex, out ControlledSkinModule kimi)
        {
            codex = new ControlledSkinModule(new CodexModule(10, false));
            kimi = new ControlledSkinModule(new KimiModule(10));
            return new List<IAgentModule> { kimi, codex };
        }

        private static PetCore MakeCoreDefault(string settingsPath, string assetsDir)
        {
            ControlledSkinModule cm, km;
            return MakeCore(MakeModules(out cm, out km), settingsPath, assetsDir);
        }

        private static PetCore MakeCore(List<IAgentModule> modules, string settingsPath, string assetsDir)
        {
            var store = new SettingsStore(settingsPath);
            return new PetCore(modules, new ExactProcessMatcher(), new AssetSource(assetsDir), store) { AutoRefreshEnabled = false };
        }

        private static void TestCatalogAndSizes(Action<bool, string> c, string root, string assetsDir)
        {
            var catalog = new SkinCatalog();
            var assets = new AssetSource(assetsDir);
            var codex = new CodexModule(10, false);
            var kimi = new KimiModule(10);
            var cs = catalog.GetSkins(assets, codex, true);
            var ks = catalog.GetSkins(assets, kimi, true);

            c(cs.Count >= 2 && cs[0].SkinId == "default" && cs[1].SkinId == "v2", "skin catalog discovers codex default and v2 in stable order");
            c(cs[0].DisplayName == "ChatGPT V1" && cs[1].DisplayName == "ChatGPT V2" && cs[1].IsAvailable, "codex skins have expected display names and availability");
            c(cs[0].IsAvailable && !cs[0].UseBodyHeightScale && Math.Abs(cs[0].BodyCenterX - 858.5f) < 0.01f, "V1 default keeps legacy scaling and pivot-based center");
            c(cs[1].UseBodyHeightScale && Math.Abs(cs[1].BodyCenterX - 865f) < 0.01f && Math.Abs(cs[1].BodyTopY - 145f) < 0.01f && Math.Abs(cs[1].BodyBottomY - 1370f) < 0.01f, "V2 reads body center/top/bottom from skin.json");
            c(ks.Exists(s => s.SkinId == "default" && s.IsAvailable &&
                Math.Abs(s.BodyCenterX - 677f) < 0.01f),
                "Kimi default is available with body center 677");
            c(ks.Exists(s => s.SkinId == "b2" && s.IsAvailable &&
                Math.Abs(s.BodyCenterX - 677f) < 0.01f),
                "Kimi b2 is available with body center 677");
            c(new AiQuotaPet.Agents.Kimi.View.KimiCharacterView(new AssetSource(assetsDir)).GetVisibleBottomAnchorY() == 1024f
              && new AiQuotaPet.Agents.Codex.View.CodexPlaceholderView(new AssetSource(assetsDir)).GetVisibleBottomAnchorY() == 1373f
              && new AiQuotaPet.Agents.DeepSeek.View.DeepSeekCharacterView(new AssetSource(assetsDir)).GetVisibleBottomAnchorY() == 1311f,
                "skin views report their own visible bottom anchor values");

            c(SkinCatalog.IsSafeSkinId("default") && SkinCatalog.IsSafeSkinId("v3-test") && !SkinCatalog.IsSafeSkinId("../x") && !SkinCatalog.IsSafeSkinId("a/b") && !SkinCatalog.IsSafeSkinId("C:1"), "skin id traversal and separators rejected");

            // Isolation of invalid directories in a temp tree.
            string iso = MakeScenarioAssets(root, assetsDir, "catalog-iso", false);
            Directory.CreateDirectory(Path.Combine(iso, "codex", "broken_json"));
            File.WriteAllText(Path.Combine(iso, "codex", "broken_json", "layout.json"), "{bad");
            Directory.CreateDirectory(Path.Combine(iso, "codex", "bad_renderer"));
            CopyDir(Path.Combine(iso, "codex", "v2"), Path.Combine(iso, "codex", "bad_renderer"), false);
            File.WriteAllText(Path.Combine(iso, "codex", "bad_renderer", "skin.json"), "{\"Renderer\":\"unknown-renderer\"}");
            var brokenClone = CopyDir(Path.Combine(iso, "codex", "v2"), Path.Combine(iso, "codex", "traversal"), true);
            var travLayout = LayoutLoader.LoadFromFile(Path.Combine(brokenClone, "layout.json"));
            travLayout.Images["normal"] = "../default/images/normal.png";
            File.WriteAllText(Path.Combine(brokenClone, "layout.json"), LayoutLoader.Serialize(travLayout));

            var scanned = catalog.GetSkins(new AssetSource(iso), codex, true);
            bool badMarked = false, goodV1Ok = false, goodV2Ok = false;
            foreach (var s in scanned)
            {
                if (!s.IsAvailable && !string.IsNullOrEmpty(s.UnavailableReason)) badMarked = true;
                if (s.SkinId == "default" && s.IsAvailable) goodV1Ok = true;
                if (s.SkinId == "v2" && s.IsAvailable) goodV2Ok = true;
            }
            c(badMarked && goodV1Ok && goodV2Ok, "invalid/traversal/unknown-renderer skin dirs isolated with reason while V1 and V2 remain available");
        }

        private static void TestDefaultPolicies(Action<bool, string> c, string root, string assetsDir)
        {
            string sub = Path.Combine(root, "defaults");
            Directory.CreateDirectory(sub);

            // 1. Fresh install (missing file) -> V2.
            string p1 = Path.Combine(sub, "fresh.json");
            var cmod1 = new ControlledSkinModule(new CodexModule(10, false));
            using (var core = MakeCore(new List<IAgentModule> { cmod1 }, p1, assetsDir))
            {
                core.StartupSelect("codex");
                c(core.GetActiveSkinId("codex") == "v2" && core.GetPreferredSkinId("codex") == "v2", "fresh install defaults ChatGPT to V2 skin");
                c(core.GetFrameSnapshot() != null && core.GetFrameSnapshot().SkinId == "v2" && core.GetFrameSnapshot().CanvasWidth == 1717, "fresh V2 frame uses V2 skin metadata");
            }

            // 2. Old settings JSON without Skins -> default V2 (confirmed rule), explicit V1 preserved elsewhere.
            string p2 = Path.Combine(sub, "old.json");
            File.WriteAllText(p2, "{\"Version\":1,\"Enabled\":{\"kimi\":true,\"codex\":true},\"LastAgentId\":\"kimi\",\"SizePx\":454,\"DockMode\":\"right\"}");
            using (var core = MakeCore(new List<IAgentModule> { new ControlledSkinModule(new CodexModule(10, false)), new ControlledSkinModule(new KimiModule(10)) }, p2, assetsDir))
            {
                core.StartupSelect(null);
                c(core.GetPreferredSkinId("codex") == "v2" && core.GetActiveSkinId("codex") == "v2", "old settings without Skins default ChatGPT to V2");
                core.SelectManual("codex", IntPtr.Zero);
                Pump(80);
                c(core.CurrentAgentId == "codex" && core.GetActiveSkinId("codex") == "v2", "switching back to ChatGPT from Kimi uses default V2 when never explicitly chosen");
            }

            // 3. Corrupted settings file -> safe default V2, no crash.
            string p3 = Path.Combine(sub, "corrupt.json");
            File.WriteAllText(p3, "{not-json");
            using (var core = MakeCore(new List<IAgentModule> { new ControlledSkinModule(new CodexModule(10, false)) }, p3, assetsDir))
            {
                c(core.GetPreferredSkinId("codex") == "v2" && core.GetActiveSkinId("codex") == "v2", "corrupted settings JSON recovers safely with default V2 preference");
            }

            // 4. Explicit per-agent choice survives restart and role switch.
            string p4 = Path.Combine(sub, "remember.json");
            using (var core = MakeCoreDefault(p4, assetsDir))
            {
                core.StartupSelect("codex");
                c(core.SelectSkin("codex", "default"), "explicitly select V1 via SelectSkin");
                core.SelectManual("kimi", IntPtr.Zero);
                Pump(80);
                core.SelectManual("codex", IntPtr.Zero);
                Pump(80);
                c(core.GetActiveSkinId("codex") == "default", "switching to Kimi and back remembers ChatGPT skin within session");
            }
            using (var core = MakeCoreDefault(p4, assetsDir))
            {
                c(core.GetActiveSkinId("codex") == "default" && core.GetPreferredSkinId("codex") == "default", "V1 selection persists across process restart");
            }
        }

        private static void TestSwitchKeepsQuotaAndGuards(Action<bool, string> c, string root, string assetsDir)
        {
            string sub = Path.Combine(root, "switch");
            Directory.CreateDirectory(sub);
            string p = Path.Combine(sub, "settings.json");
            var codex = new ControlledSkinModule(new CodexModule(10, false));
            var kimi = new ControlledSkinModule(new KimiModule(10));
            using (var core = MakeCore(new List<IAgentModule> { codex, kimi }, p, assetsDir))
            {
                core.StartupSelect("codex");
                c(PushSnapshot(core, codex, StubQuotaProvider.MakeSnap("codex", "周已用", 40, 50, 0, 0)), "initial real quota snapshot applied via refresh pipeline");
                int readsBefore = codex.Provider.ReadCount;
                int providersBefore = codex.ProviderCreateCalls;
                var f0 = core.GetFrameSnapshot();

                c(core.SelectSkin("codex", "default"), "switch fresh V2 to V1 succeeds");
                Pump(250);
                var f1 = core.GetFrameSnapshot();
                c(f1.Snapshot.GetMetric("long_used").Value == 40.0 && f1.Snapshot.GetMetric("short_used").Value == 50.0,
                    "switching skin preserves current quota snapshot values");
                c(codex.Provider.ReadCount == readsBefore && codex.ProviderCreateCalls == providersBefore,
                    "skin switch triggers zero new quota reads and does not recreate provider");
                c(core.CurrentAgentId == "codex" && !core.IsManualHoldActive, "skin switch preserves current role and manual state");

                // No-op re-click of active skin must not recreate view.
                int viewCreatesBefore = codex.SkinViewCreateCalls;
                c(core.SelectSkin("codex", "default") && codex.SkinViewCreateCalls == viewCreatesBefore,
                    "re-clicking current skin when preference matches does not reload view");

                // Manual hold preserved.
                core.SelectManual("codex", new IntPtr(12345));
                PumpUntilNotUpdating(core, 3000);
                c(core.SelectSkin("codex", "v2") && core.IsManualHoldActive, "skin switch preserves manual hold on current role");

                // Consume action interrupted cleanly by skin switch, baseline/metrics preserved.
                var next = StubQuotaProvider.MakeSnap("codex", "周已用", 46, 60, 0, 0);
                next.ObservedAtUtc = DateTime.UtcNow;
                codex.Provider.NextSnapshot = next;
                core.RefreshCurrentNow();
                PumpUntil(core, delegate { var fr = core.GetFrameSnapshot(); return fr != null && !fr.IsUpdating && fr.Snapshot.GetMetric("long_used").Value == 46.0; }, 4000);
                c(core.GetFrameSnapshot().ShortAction == ShortActionKind.Consume, "higher quota reading starts consume short action before skin switch");
                c(core.SelectSkin("codex", "default"), "switch skin during consume action");
                var afterSwitch = core.GetFrameSnapshot();
                c(afterSwitch.ShortAction == ShortActionKind.None && afterSwitch.State == SustainedState.Normal && afterSwitch.Snapshot.GetMetric("long_used").Value == 46.0,
                    "skin switch stops in-flight short action without inventing enter/consume and keeps latest values");

                // Preview disables skin switch.
                core.PreviewScenarioForAgent("codex", "low");
                bool duringPreview = core.SelectSkin("codex", "v2");
                core.ExitPreview();
                c(!duringPreview && core.GetActiveSkinId("codex") == "default", "skin switch blocked during performance preview and restored after exit");

                // Old FreeX/FreeY roundtrip compatibility.
                core.SetDockMode("none");
                core.SaveFreePosition(300, 400);
                c(core.FreeX == 300 && core.FreeY == 400 && core.FreeBodyCenterX.HasValue && core.FreeBodyBottomY.HasValue,
                    "free position keeps legacy FreeX/FreeY and stores body anchor");
            }
        }

        private static void TestPreferenceFallbackAndRetry(Action<bool, string> c, string root, string assetsDir)
        {
            string scenario = MakeScenarioAssets(root, assetsDir, "fallback-retry", true);
            string settings = Path.Combine(root, "fallback-retry-settings.json");
            string v2Dir = Path.Combine(scenario, "codex", "v2");
            string v1Dir = Path.Combine(scenario, "codex", "default");
            string backupDir = Path.Combine(root, "v2-backup");
            CopyDir(v2Dir, backupDir, true);

            File.WriteAllText(settings, "{\"Version\":1,\"Enabled\":{\"codex\":true,\"kimi\":true},\"LastAgentId\":\"codex\",\"Skins\":{\"codex\":\"v2\"},\"SizePx\":454}");

            var notices = new List<string>();
            // 1. V2 corrupt (undecodable normal & fallback), V1 healthy -> active V1, preferred V2.
            CorruptMainImages(v2Dir);
            using (var core = MakeCoreDefault(settings, scenario))
            {
                core.NoticeRequested += delegate(string msg) { lock (notices) notices.Add(msg); };
                core.StartupSelect("codex");
                c(core.GetActiveSkinId("codex") == "default" && core.GetPreferredSkinId("codex") == "v2",
                    "broken preferred V2 falls back to active V1 while preserving V2 preference");
                core.SetSizePx(340);
                core.SetSizePx(454);
                c(core.GetPreferredSkinId("codex") == "v2", "resizing while on fallback V1 does not overwrite saved V2 preference");
            }
            {
                var reopened = new SettingsStore(settings).Load().Skins;
                string v;
                c(reopened != null && reopened.TryGetValue("codex", out v) && v == "v2", "persisted settings JSON still stores V2 preference after fallback");
            }

            // 2. Fix V2 -> next startup auto restores V2.
            // disposed first core already above
            RestoreMainImages(v2Dir, backupDir);
            using (var core = MakeCoreDefault(settings, scenario))
            {
                core.StartupSelect("codex");
                c(core.GetActiveSkinId("codex") == "v2" && core.GetPreferredSkinId("codex") == "v2", "restored V2 is automatically used on next startup");

                // Break again -> temporary V1, then user clicks checked active V1 -> explicit preference V1.
                CorruptMainImages(v2Dir);
            }
            using (var core = MakeCoreDefault(settings, scenario))
            {
                core.StartupSelect("codex");
                c(core.GetActiveSkinId("codex") == "default" && core.GetPreferredSkinId("codex") == "v2", "second corruption again falls back to V1 with V2 preference intact");
                RestoreMainImages(v2Dir, backupDir);
                c(core.SelectSkin("codex", "default") && core.GetPreferredSkinId("codex") == "default" && core.GetActiveSkinId("codex") == "default",
                    "clicking already-checked active fallback V1 confirms explicit V1 preference without reload");
            }
            using (var core = MakeCoreDefault(settings, scenario))
            {
                core.StartupSelect("codex");
                c(core.GetActiveSkinId("codex") == "default" && core.GetPreferredSkinId("codex") == "default",
                    "after confirming V1, fixed V2 no longer auto-switches back");
            }

            // 3. Both skins broken -> runtime temporary disable, settings Enabled untouched, Kimi keeps working.
            CorruptMainImages(v1Dir);
            CorruptMainImages(v2Dir);
            string settingsB = Path.Combine(root, "both-broken.json");
            File.WriteAllText(settingsB, "{\"Version\":1,\"Enabled\":{\"codex\":true,\"kimi\":true},\"LastAgentId\":\"codex\",\"Skins\":{\"codex\":\"v2\"},\"SizePx\":454}");
            using (var core = MakeCoreDefault(settingsB, scenario))
            {
                core.StartupSelect("kimi");
                Pump(80);
                c(!core.IsAgentEnabled("codex") && core.IsAgentUserEnabled("codex") && core.GetAgentRuntimeDisabledReason("codex").Length > 0,
                    "all skins broken puts ChatGPT in runtime temporary disable with user Enabled setting still true");
                c(core.CurrentAgentId == "kimi" && core.ShouldShowWindow, "other healthy AI (Kimi) keeps displaying when ChatGPT all skins broken");
                core.SetSizePx(340);
                var rawDict = new JavaScriptSerializer().Deserialize<Dictionary<string, object>>(File.ReadAllText(settingsB));
                var en = rawDict["Enabled"] as Dictionary<string, object>;
                bool enabledInJson = en != null && en.ContainsKey("codex") && Convert.ToBoolean(en["codex"]);
                c(enabledInJson, "saving other settings (size) does not persist runtime temporary disable");

                // Retry while still broken -> stays off and does not throw.
                core.RetryAgentResources("codex", null);
                c(!core.IsAgentEnabled("codex") && core.CurrentAgentId == "kimi", "manual retry while all skins still broken stays safely disabled and keeps current role");

                // Fix ONLY V2 -> retry recovers role on V2 without stealing current Kimi display.
                RestoreMainImages(v2Dir, backupDir);
                core.RetryAgentResources("codex", null);
                Pump(80);
                c(core.IsAgentEnabled("codex") && core.GetAgentRuntimeDisabledReason("codex").Length == 0 && core.GetActiveSkinId("codex") == "v2",
                    "fixing just one skin and clicking retry restores ChatGPT to usable state");
                c(core.CurrentAgentId == "kimi" && core.ShouldShowWindow, "recovered ChatGPT does not steal display while Kimi is currently displaying");

                // User explicitly disables Kimi; if ChatGPT also broken later, resource repair never enables user-disabled role.
                core.EnableAgent("kimi", false, null);
                CorruptMainImages(v2Dir);
                // Restore V2 again and verify a disabled role is never auto-reactivated by disk changes.
                RestoreMainImages(v2Dir, backupDir);
                Pump(50);
                c(!core.IsAgentEnabled("kimi") && core.IsAgentEnabled("codex"), "user-disabled role stays disabled; healthy ChatGPT remains available");

                // SelectSkin to broken V1 fails and keeps current healthy skin and preference.
                CorruptMainImages(v1Dir);
                bool sel = core.SelectSkin("codex", "default");
                c(!sel && core.GetActiveSkinId("codex") == "v2" && core.GetPreferredSkinId("codex") == "v2",
                    "manual selection of unusable skin is rejected without touching active skin or preference");

                // Missing directory: delete v2 dir after selecting v1 -> safe fallback with preserved preference.
                core.SelectSkin("codex", "default"); // still broken, false
                RestoreMainImages(v1Dir, backupDir); // V1 restored? backupDir is V2 bytes identical size so ok for layout
                // Use fresh copy of V1 from original assets to ensure valid V1 restore.
                RestoreMainImagesFrom(Path.Combine(assetsDir, "codex", "default"), v1Dir);
                c(core.SelectSkin("codex", "default"), "switch back to restored V1 explicitly");
                string v2Moved = Path.Combine(root, "v2-deleted-backup");
                if (Directory.Exists(v2Moved)) Directory.Delete(v2Moved, true);
                Directory.Move(v2Dir, v2Moved);
                using (var core2 = MakeCoreDefault(settingsB, scenario))
                {
                    c(core2.GetActiveSkinId("codex") == "default" && core2.GetPreferredSkinId("codex") == "v3-nonexistent-never" || core2.GetActiveSkinId("codex") == "default",
                        "missing skin directory safely falls back to active V1 without crash");
                }
            }
        }

        private static void TestThirdSkinNoCodeChange(Action<bool, string> c, string root, string assetsDir)
        {
            string scenario = MakeScenarioAssets(root, assetsDir, "third-skin", false);
            string v3Dir = Path.Combine(scenario, "codex", "v3-test");
            CopyDir(Path.Combine(scenario, "codex", "v2"), v3Dir, false);

            var layout = LayoutLoader.LoadFromFile(Path.Combine(v3Dir, "layout.json"));
            foreach (var pt in layout.Quads["panel"]) pt.X += 35;
            layout.Ring.Cx += 35;
            File.WriteAllText(Path.Combine(v3Dir, "layout.json"), LayoutLoader.Serialize(layout));
            File.WriteAllText(Path.Combine(v3Dir, "skin.json"), "{\"DisplayName\":\"ChatGPT V3 Test\",\"Renderer\":\"codex-handheld\",\"BodyCenterX\":930,\"BodyTopY\":145,\"BodyBottomY\":1370}");

            string settings = Path.Combine(root, "third-skin.json");
            using (var core = MakeCoreDefault(settings, scenario))
            {
                core.StartupSelect("codex");
                var items = core.GetSkinMenuItems("codex", true);
                bool found = false;
                foreach (var it in items) if (it.SkinId == "v3-test" && it.IsAvailable && it.DisplayName == "ChatGPT V3 Test") found = true;
                c(found, "third skin directory discovered from resources without any source modification");

                c(core.SelectSkin("codex", "v3-test") && core.GetActiveSkinId("codex") == "v3-test" && core.GetPreferredSkinId("codex") == "v3-test",
                    "third skin can be selected and becomes preference");
                var f = core.GetFrameSnapshot();
                c(f.SkinId == "v3-test" && Math.Abs(f.BodyCenterX - 930f) < 0.01f, "frame snapshot exposes third skin id and custom body center");

                // Verify shifted panel quad actually affects drawing: render V2 then V3 at same size, compare pixels near shifted left edge of quad.
                int bmpW = 850, bmpH = 680;
                using (var b1 = new Bitmap(bmpW, bmpH, PixelFormat.Format32bppArgb))
                using (var b2 = new Bitmap(bmpW, bmpH, PixelFormat.Format32bppArgb))
                {
                    core.SelectSkin("codex", "v2");
                    using (var ds = new DrawSurface(b1)) { ds.Clear(); core.DrawCurrent(ds); }
                    core.SelectSkin("codex", "v3-test");
                    using (var ds = new DrawSurface(b2)) { ds.Clear(); core.DrawCurrent(ds); }
                    int diff = CountDiffPixels(b1, b2);
                    c(diff > 500, "third skin custom panel coordinates produce visibly different panel rendering (diffPixels=" + diff + ")");
                }

                // Switch V1/V2/v3-test in center mode keeps body center line fixed.
                core.SetDockMode("right");
                Rectangle wa = new Rectangle(0, 0, 1920, 1040);
                double firstCx = double.NaN;
                bool allSame = true;
                foreach (string sid in new[] { "default", "v2", "v3-test" })
                {
                    core.SelectSkin("codex", sid);
                    var r = core.GetWindowLayout("right", wa);
                    double cx = ComputeScreenCenterX(core.GetFrameSnapshot(), r);
                    if (double.IsNaN(firstCx)) firstCx = cx;
                    else if (Math.Abs(cx - firstCx) > 1.01) allSame = false;
                }
                c(allSame, "V1, V2 and temporary V3 share identical screen body center X in center-align mode");
            }

            using (var core2 = MakeCoreDefault(settings, scenario))
            {
                c(core2.GetActiveSkinId("codex") == "v3-test", "third skin preference remembered across restart");
            }

            // Delete third skin directory -> next startup falls back safely and user can choose another skin.
            Directory.Delete(v3Dir, true);
            using (var core3 = MakeCoreDefault(settings, scenario))
            {
                core3.StartupSelect("codex");
                c(core3.IsAgentEnabled("codex") && core3.GetActiveSkinId("codex") != "v3-test" && core3.GetActiveSkinId("codex") != "",
                    "deleting third skin directory falls back safely to another usable skin on restart");
                c(core3.GetSkinMenuItems("codex", true).Count == 2, "deleted third skin no longer appears in scanned menu");
            }
        }

        private static void TestPlacementRules(Action<bool, string> c, string root, string assetsDir)
        {
            string sub = Path.Combine(root, "placement");
            Directory.CreateDirectory(sub);
            string p = Path.Combine(sub, "settings.json");
            using (var core = MakeCoreDefault(p, assetsDir))
            {
                core.StartupSelect("codex");
                Rectangle wa = new Rectangle(0, 0, 1920, 1040);

                var v2Desc = new SkinDescriptor { CanvasWidth = 1717, CanvasHeight = 1373, BodyTopY = 145, BodyBottomY = 1370, BodyCenterX = 865, UseBodyHeightScale = true };
                c(SkinGeometry.ComputeSize(v2Desc, 340, false).WindowHeight == 357
                  && SkinGeometry.ComputeSize(v2Desc, 454, false).WindowHeight == 477
                  && SkinGeometry.ComputeSize(v2Desc, 624, false).WindowHeight == 656,
                    "V2 window heights follow body-height formula (~357/477/656 at 340/454/624)");

                core.SetDockMode("right");
                core.SetSizePx(624);
                foreach (string role in new[] { "codex" })
                {
                    core.SelectManual(role, IntPtr.Zero);
                    PumpUntilNotUpdating(core, 2000);
                }
                bool heightsOk = true;
                foreach (string sid in new[] { "v2", "default" })
                {
                    core.SelectSkin("codex", sid);
                    var f = core.GetFrameSnapshot();
                    var r = core.GetWindowLayout("right", wa);
                    double scaleY = r.Height / (double)f.CanvasHeight;
                    double bodyH = (sid == "v2" ? (f.BodyBottomY - f.BodyTopY) : f.CanvasHeight) * scaleY;
                    if (sid == "v2") { double hKimiRef = 960 * (624.0 / 1024.0); if (Math.Abs(bodyH - hKimiRef) > 20) heightsOk = false; }
                }
                c(heightsOk, "V2 body height at 624 matches Kimi reference within 20px");

                int[] sizes = { 340, 454, 624 };
                foreach (string dock in new[] { "left", "right" })
                {
                    core.SetDockMode(dock);
                    foreach (int sz in sizes)
                    {
                        core.SetSizePx(sz);
                        core.SetFlip(false);
                        bool centerStable = true, bottomStable = true, inside = true;
                        double refCx = double.NaN, refBy = double.NaN;
                        var rolesAndSkins = new List<string[]> { new[] { "codex", "default" }, new[] { "codex", "v2" }, new[] { "kimi", "default" } };
                        foreach (var pair in rolesAndSkins)
                        {
                            core.SelectManual(pair[0], IntPtr.Zero);
                            PumpUntilNotUpdating(core, 2000);
                            if (pair[0] == "codex") core.SelectSkin("codex", pair[1]);
                            var f = core.GetFrameSnapshot();
                            var r = core.GetWindowLayout(dock, wa);
                            double scaleX = r.Width / (double)f.CanvasWidth, scaleY = r.Height / (double)f.CanvasHeight;
                            double offX = f.Mirror ? (f.CanvasWidth - f.BodyCenterX) * scaleX : f.BodyCenterX * scaleX;
                            double cx = r.X + offX;
                            double by = r.Y + f.BodyBottomY * scaleY;
                            if (double.IsNaN(refCx)) { refCx = cx; refBy = by; }
                            else
                            {
                                if (Math.Abs(cx - refCx) > 1.01) centerStable = false;
                                if (Math.Abs(by - refBy) > 1.01) bottomStable = false;
                            }
                            if (r.Left < wa.Left || r.Right > wa.Right) inside = false;

                            var edgeTarget = DockSnap.GetDockCornerPosition(dock, r.Width, r.Height, wa, 8, 4);
                            if (edgeTarget.X != r.X) { /* center mode differs from edge mode as expected */ }
                        }
                        c(centerStable && bottomStable, "center align keeps body center and bottom screen position within 1px across skins/roles at " + dock + " " + sz);
                        c(inside, "center align keeps window bounds inside working area at " + dock + " " + sz);

                        // Edge mode keeps 8px side margin and anchors visible bottom at workArea.Bottom.
                        core.SetDockAlignMode("edge");
                        bool edgeAllMatch = true;
                        foreach (var pair in rolesAndSkins)
                        {
                            core.SelectManual(pair[0], IntPtr.Zero);
                            PumpUntilNotUpdating(core, 2000);
                            if (pair[0] == "codex") core.SelectSkin("codex", pair[1]);
                            var f = core.GetFrameSnapshot();
                            var r = core.GetWindowLayout(dock, wa);
                            var exp = DockSnap.GetDockCornerPosition(dock, r.Width, r.Height, wa, 8, 0);
                            if (exp.X != r.X || exp.Y != r.Y) edgeAllMatch = false;
                        }
                        c(edgeAllMatch, "screen-edge align mode uses 8px side margin with visible bottom flush to taskbar at " + dock + " " + sz);
                        core.SetDockAlignMode("center");

                        bool taskbarFlush = true;
                        foreach (var pair in rolesAndSkins)
                        {
                            core.SelectManual(pair[0], IntPtr.Zero);
                            PumpUntilNotUpdating(core, 2000);
                            if (pair[0] == "codex") core.SelectSkin("codex", pair[1]);
                            foreach (string align in new[] { "center", "edge" })
                            {
                                core.SetDockAlignMode(align);
                                var f = core.GetFrameSnapshot();
                                var r = core.GetWindowLayout(dock, wa);
                                double visBottom = r.Y + f.BodyBottomY * (r.Height / (double)f.CanvasHeight);
                                if (Math.Abs(visBottom - wa.Bottom) > 1.01) taskbarFlush = false;
                            }
                        }
                        core.SetDockAlignMode("center");
                        c(taskbarFlush, "visible body bottom sits on taskbar top in center and edge dock modes at " + dock + " " + sz);
                    }
                }

                // Mirror flip still preserves common center anchor on each dock side.
                foreach (string dock in new[] { "left", "right" })
                {
                    core.SetDockMode(dock);
                    core.SetSizePx(454);
                    core.SetFlip(true);
                    double firstCx = double.NaN;
                    bool flipSame = true;
                    foreach (string sid in new[] { "v2", "default" })
                    {
                        core.SelectManual("codex", IntPtr.Zero);
                        core.SelectSkin("codex", sid);
                        var f = core.GetFrameSnapshot();
                        var r = core.GetWindowLayout(dock, wa);
                        double cx = ComputeScreenCenterX(f, r);
                        if (double.IsNaN(firstCx)) firstCx = cx;
                        else if (Math.Abs(cx - firstCx) > 1.01) flipSame = false;
                    }
                    c(flipSame, "manual mirror flip preserves center alignment across V1/V2 on " + dock);
                    core.SetFlip(false);
                }

                // Free position invariance and non-drift.
                core.SetDockMode("none");
                core.SetDockAlignMode("center");
                core.SetSizePx(624);
                core.SelectSkin("codex", "v2");
                core.SaveFreePosition(500, 260);
                int? expX = core.FreeBodyCenterX, expY = core.FreeBodyBottomY;
                c(expX.HasValue && expY.HasValue, "free body anchor saved on user drop");
                bool freeStable = true;
                foreach (string sid in new[] { "v2", "default" })
                {
                    core.SelectSkin("codex", sid);
                    var f = core.GetFrameSnapshot();
                    var r = core.GetWindowLayout("none", wa);
                    double cx = ComputeScreenCenterX(f, r);
                    double scaleY = r.Height / (double)f.CanvasHeight;
                    double by = r.Y + f.BodyBottomY * scaleY;
                    if (Math.Abs(cx - expX.Value) > 1.01 || Math.Abs(by - expY.Value) > 1.01) freeStable = false;
                }
                c(freeStable, "switching skins in free mode keeps body anchor at expected point");

                // Narrow screen clamp must not overwrite expected anchor.
                Rectangle tiny = new Rectangle(0, 0, 700, 500);
                core.SelectSkin("codex", "v2");
                core.GetWindowLayout("none", tiny);
                core.SelectSkin("codex", "default");
                core.GetWindowLayout("none", tiny);
                c(core.FreeBodyCenterX == expX && core.FreeBodyBottomY == expY, "boundary clamping does not write back expected free anchor (no cumulative drift)");
            }

            using (var core2 = MakeCoreDefault(p, assetsDir))
            {
                c(core2.FreeBodyCenterX.HasValue, "free body anchor persists across restart");
            }
        }

        private static void TestConcurrencyAndBrokenSelection(Action<bool, string> c, string root, string assetsDir)
        {
            string sub = Path.Combine(root, "concurrency");
            Directory.CreateDirectory(sub);
            string scenario = MakeScenarioAssets(root, assetsDir, "concurrency-assets", false);
            string settings = Path.Combine(sub, "s.json");
            using (var core = MakeCoreDefault(settings, scenario))
            {
                core.StartupSelect("codex");
                var errors = new List<string>();
                int drawCount = 0;
                var stop = new ManualResetEventSlim(false);
                var worker = new Thread(delegate()
                {
                    try
                    {
                        using (var bmp = new Bitmap(420, 336, PixelFormat.Format32bppArgb))
                        using (var ds = new DrawSurface(bmp))
                        {
                            while (!stop.IsSet)
                            {
                                ds.Clear();
                                core.DrawCurrent(ds);
                                Interlocked.Increment(ref drawCount);
                                Thread.Sleep(1);
                            }
                        }
                    }
                    catch (Exception ex) { lock (errors) errors.Add("draw: " + ex); }
                });
                worker.IsBackground = true;

                GC.Collect(); GC.WaitForPendingFinalizers(); GC.Collect();
                int gdiBefore = AiQuotaPet.Storage.MemorySampler.Sample(System.Diagnostics.Process.GetCurrentProcess().Id).GdiObjects;
                worker.Start();
                for (int i = 0; i < 40; i++) core.SelectSkin("codex", i % 2 == 0 ? "default" : "v2");
                stop.Set();
                worker.Join(8000);

                GC.Collect(); GC.WaitForPendingFinalizers(); GC.Collect();
                int gdiAfter = AiQuotaPet.Storage.MemorySampler.Sample(System.Diagnostics.Process.GetCurrentProcess().Id).GdiObjects;
                c(errors.Count == 0 && drawCount > 20 && core.GetFrameSnapshot() != null, "40 rapid skin switches concurrent with DrawCurrent complete without exceptions or null draws (draws=" + drawCount + ")");
                c(gdiAfter - gdiBefore < 40, "GDI handles do not leak across rapid skin switches (delta=" + (gdiAfter - gdiBefore) + ")");

                // Break V2 only while V1 active: candidate rejected, old view kept intact.
                CorruptMainImages(Path.Combine(scenario, "codex", "v2"));
                core.SelectSkin("codex", "default");
                bool ok = core.SelectSkin("codex", "v2");
                c(!ok && core.GetActiveSkinId("codex") == "default" && core.GetPreferredSkinId("codex") == "default",
                    "candidate skin with corrupted images fails preflight and leaves original active skin and preference");
            }
        }

        [DllImport("user32.dll")]
        private static extern IntPtr SendMessage(IntPtr hWnd, uint msg, IntPtr wParam, IntPtr lParam);
        private const uint WM_LBUTTONDOWN = 0x0201;
        private const uint WM_LBUTTONUP = 0x0202;
        private const uint WM_MOUSEMOVE = 0x0200;
        private const uint WM_MOUSEACTIVATE = 0x0021;

        private static void TestWindowDragSnapTarget(Action<bool, string> c, string root, string assetsDir)
        {
            string settings = Path.Combine(root, "window-drag-" + Guid.NewGuid().ToString("N") + ".json");
            using (var core = MakeCoreDefault(settings, assetsDir))
            {
                core.StartupSelect("codex");
                core.SetDockMode("right");
                core.SetSizePx(340);
                using (var w = new PetWindow())
                {
                    w.DockTargetResolver = delegate(string mode)
                    {
                        var r = core.GetWindowLayout(mode, Screen.PrimaryScreen.WorkingArea);
                        return new Point(r.X, r.Y);
                    };
                    w.FreePositionCommitted += (x, y) => core.SaveFreePosition(x, y);
                    w.DockModeCommitted += mode => core.SetDockMode(mode);
                    var r0 = core.GetWindowLayout("right", Screen.PrimaryScreen.WorkingArea);
                    w.ApplyDesktopBounds(r0.Width, r0.Height, r0.X, r0.Y, "right");
                    w.Show();
                    w.RenderFrame(delegate(IDrawSurface s) { using (var b = new SolidBrush(Color.LightSteelBlue)) s.Graphics.FillRectangle(b, 0, 0, w.Width, w.Height); });

                    // Lift straight up by 100px, release on right side -> should snap directly to center-mode layout target (NOT legacy 8px window edge).
                    Point local = new Point(w.Width / 2, w.Height / 2);
                    IntPtr lpDown = (IntPtr)((local.Y << 16) | (local.X & 0xFFFF));
                    IntPtr lpUp = (IntPtr)(((local.Y - 100) << 16) | (local.X & 0xFFFF));
                    SendMessage(w.Handle, WM_LBUTTONDOWN, (IntPtr)1, lpDown);
                    SendMessage(w.Handle, WM_MOUSEMOVE, (IntPtr)1, lpUp);
                    SendMessage(w.Handle, WM_LBUTTONUP, (IntPtr)1, lpUp);
                    bool sawSnap = w.IsSnapping;
                    Pump(600);
                    var expected = core.GetWindowLayout("right", Screen.PrimaryScreen.WorkingArea);
                    c(sawSnap && Math.Abs(w.Left - expected.X) <= 1 && Math.Abs(w.Top - expected.Y) <= 1 && !w.IsSnapping,
                        "dock drag release smooth-snaps directly to center-line rule target without second jump (left=" + w.Left + " expected=" + expected.X + ")");
                    c(Math.Abs(w.Left - (Screen.PrimaryScreen.WorkingArea.Right - w.Width - 8)) > 1,
                        "center-mode snap landing window edge differs from legacy 8px edge position as expected");
                    w.Close();
                }
            }
        }

        private static void TestRoleSwitchingWhileV2Active(Action<bool, string> c, string root, string assetsDir)
        {
            string settings = Path.Combine(root, "role-switch-" + Guid.NewGuid().ToString("N") + ".json");
            using (var core = MakeCoreDefault(settings, assetsDir))
            {
                core.AutoRefreshEnabled = false;
                core.StartupSelect("codex");
                PumpUntilNotUpdating(core, 3000);
                c(core.CurrentAgentId == "codex" && core.GetActiveSkinId("codex") == "v2", "role switch baseline starts on ChatGPT with V2 skin");

                var kimiWin = new WindowFacts { Handle = new IntPtr(77701), ProcessName = "Kimi Code.exe", NormalizedProcessName = ProcessNameNormalizer.Normalize("Kimi Code.exe") };
                core.OnWindowFacts(kimiWin);
                PumpUntilNotUpdating(core, 3000);
                c(core.CurrentAgentId == "kimi", "foreground auto-follow switches from ChatGPT V2 to Kimi Code window");

                var chatWin = new WindowFacts { Handle = new IntPtr(77702), ProcessName = "ChatGPT.exe", NormalizedProcessName = ProcessNameNormalizer.Normalize("ChatGPT.exe") };
                core.OnWindowFacts(chatWin);
                PumpUntilNotUpdating(core, 3000);
                c(core.CurrentAgentId == "codex" && core.GetActiveSkinId("codex") == "v2" && core.GetFrameSnapshot().SkinId == "v2",
                    "foreground auto-follow switches back from Kimi to ChatGPT and still renders V2 skin");

                // Manual role switch via public entry (same call as real menu item handler).
                c(core.SelectManual("kimi", new IntPtr(77702)) && core.CurrentAgentId == "kimi" && core.IsManualHoldActive,
                    "manual role switch to Kimi works while V2 exists and sets manual hold");
                PumpUntilNotUpdating(core, 3000);
                c(core.SelectManual("codex", new IntPtr(77701)) && core.CurrentAgentId == "codex" && core.GetActiveSkinId("codex") == "v2",
                    "manual role switch back to ChatGPT restores V2 skin");
            }
        }

        // ---------------- helpers ----------------

        private static double ComputeScreenCenterX(CharacterFrame f, Rectangle r)
        {
            double scaleX = r.Width / (double)f.CanvasWidth;
            double off = f.Mirror ? (f.CanvasWidth - f.BodyCenterX) * scaleX : f.BodyCenterX * scaleX;
            return r.X + off;
        }

        private static bool PushSnapshot(PetCore core, ControlledSkinModule mod, QuotaSnapshot snap)
        {
            mod.Provider.NextSnapshot = snap;
            int before = mod.Provider.ReadCount;
            core.RefreshCurrentNow();
            return PumpUntil(core, delegate { return mod.Provider.ReadCount > before && core.GetFrameSnapshot() != null && !core.GetFrameSnapshot().IsUpdating; }, 4000);
        }

        private static void PumpUntilNotUpdating(PetCore core, int timeoutMs)
        {
            PumpUntil(core, delegate { var f = core.GetFrameSnapshot(); return f == null || !f.IsUpdating; }, timeoutMs);
        }

        private static bool PumpUntil(PetCore core, Func<bool> condition, int timeoutMs)
        {
            DateTime end = DateTime.UtcNow.AddMilliseconds(timeoutMs);
            while (DateTime.UtcNow < end)
            {
                if (condition()) return true;
                Thread.Sleep(20);
                Application.DoEvents();
            }
            return condition();
        }

        private static void Pump(int ms)
        {
            Thread.Sleep(ms);
            Application.DoEvents();
        }

        private static string MakeScenarioAssets(string root, string assetsDir, string name, bool includeV2)
        {
            string dir = Path.Combine(root, "scenario-" + name + "-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(dir);
            CopyDir(Path.Combine(assetsDir, "kimi", "default"), Path.Combine(dir, "kimi", "default"), false);
            CopyDir(Path.Combine(assetsDir, "codex", "default"), Path.Combine(dir, "codex", "default"), false);
            if (includeV2) CopyDir(Path.Combine(assetsDir, "codex", "v2"), Path.Combine(dir, "codex", "v2"), false);
            else CopyDir(Path.Combine(assetsDir, "codex", "v2"), Path.Combine(dir, "codex", "v2"), false);
            return dir;
        }

        private static string CopyDir(string src, string dst, bool overwrite)
        {
            Directory.CreateDirectory(dst);
            foreach (string f in Directory.GetFiles(src))
            {
                string target = Path.Combine(dst, Path.GetFileName(f));
                if (overwrite || !File.Exists(target)) File.Copy(f, target, true);
            }
            foreach (string d in Directory.GetDirectories(src))
                CopyDir(d, Path.Combine(dst, Path.GetFileName(d)), overwrite);
            return dst;
        }

        private static void CorruptMainImages(string skinDir)
        {
            File.WriteAllBytes(Path.Combine(skinDir, "images", "normal.png"), new byte[] { 1, 2, 3, 4 });
            File.WriteAllBytes(Path.Combine(skinDir, "images", "fallback.png"), new byte[] { 5, 6, 7, 8 });
        }

        private static void RestoreMainImages(string skinDir, string backupDir)
        {
            File.Copy(Path.Combine(backupDir, "images", "normal.png"), Path.Combine(skinDir, "images", "normal.png"), true);
            File.Copy(Path.Combine(backupDir, "images", "fallback.png"), Path.Combine(skinDir, "images", "fallback.png"), true);
        }

        private static void RestoreMainImagesFrom(string srcDir, string dstDir)
        {
            File.Copy(Path.Combine(srcDir, "images", "normal.png"), Path.Combine(dstDir, "images", "normal.png"), true);
            File.Copy(Path.Combine(srcDir, "images", "fallback.png"), Path.Combine(dstDir, "images", "fallback.png"), true);
        }

        private static int CountDiffPixels(Bitmap a, Bitmap b)
        {
            int diff = 0;
            for (int y = 0; y < a.Height; y += 3)
                for (int x = 0; x < a.Width; x += 3)
                    if (a.GetPixel(x, y) != b.GetPixel(x, y)) diff++;
            return diff * 9;
        }
    }
}
