using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.Drawing.Imaging;
using System.IO;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Forms;
using AiQuotaPet.Agents.Codex;
using AiQuotaPet.Agents.DeepSeek;
using AiQuotaPet.Agents.DeepSeek.Data;
using AiQuotaPet.Agents.DeepSeek.View;
using AiQuotaPet.Agents.Kimi;
using AiQuotaPet.App;
using AiQuotaPet.Contracts;
using AiQuotaPet.Core;
using AiQuotaPet.Presentation;
using AiQuotaPet.Storage;
using AiQuotaPet.Windows;

namespace AiQuotaPet.Tests
{
    /// <summary>
    /// Regression coverage for the presentation handoff:
    /// one authoritative window rectangle, and no short action may run before the
    /// static first frame is committed. Uses the real PetWindow/PetApplicationContext plus
    /// deterministic stub providers around the real Kimi/Codex/DeepSeek views.
    /// </summary>
    internal static class AnimationHandoffTests
    {
        public static void RunAll(Action<bool, string> c, string tempRoot, string assetsDir)
        {
            string root = Path.Combine(tempRoot, "animation-handoff-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(root);
            TestLayeredWindowBoundsAreOneTruth(c, root);
            TestDeepSeekVisibleBottomAnchor(c, root, assetsDir);
            TestCoreHandoffGate(c, root, assetsDir);
            TestRoleHandoffWithConsumption(c, root, assetsDir);
            TestRapidRetargetDropsOldHeldAction(c, root, assetsDir);
            TestDelayedRefresh(c, root, assetsDir);
        }

        // ---------------- window geometry unit ----------------

        private static void Noop(IDrawSurface surface) { }

        private static void TestLayeredWindowBoundsAreOneTruth(Action<bool, string> c, string root)
        {
            var codex = new Rectangle(2992, 1429, 820, 656);
            var kimi = new Rectangle(3022, 1462, 795, 624);
            var deepseek = new Rectangle(2981, 1463, 847, 624);
            using (var w = new PetWindow())
            {
                w.Show();
                Application.DoEvents();
                w.ApplyDesktopBounds(codex.Width, codex.Height, codex.X, codex.Y, "right");
                Application.DoEvents();
                c(w.ActualScreenBounds == codex && w.Bounds == codex, "window geometry: managed and native rectangles start equal");

                w.RenderFrameAt(kimi, "right", Noop);
                Application.DoEvents();
                c(w.ActualScreenBounds == kimi && w.Bounds == kimi,
                    "window geometry: RenderFrameAt commits Kimi rect to both native HWND and WinForms bounds (native=" + w.ActualScreenBounds + " managed=" + w.Bounds + ")");
                w.RenderFrame(Noop);
                Application.DoEvents();
                c(w.ActualScreenBounds == kimi && w.Bounds == kimi,
                    "window geometry: a normal RenderFrame after a transition keeps the current role size instead of using cached Codex size");

                w.RenderFrameAt(deepseek, "right", Noop);
                Application.DoEvents();
                w.RenderFrame(Noop);
                Application.DoEvents();
                c(w.ActualScreenBounds == deepseek && w.Bounds == deepseek,
                    "window geometry: RenderFrameAt(DeepSeek) followed by normal redraw keeps DeepSeek rect without old-role width");
                w.Close();
            }
        }

        // ---------------- DeepSeek body anchor ----------------

        private static void TestDeepSeekVisibleBottomAnchor(Action<bool, string> c, string root, string assetsDir)
        {
            string dataDir = Path.Combine(root, "ds-anchor-data");
            var module = new DeepSeekModule(20.0, dataDir);
            var assets = new AssetSource(assetsDir);
            var skins = new SkinCatalog().GetSkins(assets, module, true);
            c(skins.Count > 0 && Math.Abs(skins[0].BodyBottomY - 1311f) < 0.01f && !skins[0].UseBodyHeightScale,
                "DeepSeek skin declares the measured visible body bottom 1311 while keeping current window scaling");
            if (skins.Count == 0) return;

            Rectangle workArea = new Rectangle(0, 0, 3840, 2088);
            var gaps = new List<string>();
            bool alphaMatchesAnchor = true, gapsNearFour = true;
            using (var view = new DeepSeekCharacterView(assets))
            {
                foreach (int size in new[] { 340, 454, 624 })
                {
                    var sz = SkinGeometry.ComputeSize(skins[0], size, false);
                    var pos = SkinGeometry.ComputeCenterDockPosition(sz, sz.LeftOuterExtentPx(8), sz.RightOuterExtentPx(8),
                        "right", workArea, 8, 4);
                    var snap = new QuotaSnapshot
                    {
                        AgentId = DeepSeekProtocol.AgentId, ScopeKey = "anchor-probe", ModeKey = "anchor-probe",
                        Status = SnapshotStatus.Ok, ObservedAtUtc = DateTime.UtcNow
                    };
                    snap.Metrics.Add(new MetricValue { Key = DeepSeekProtocol.MetricBalance, Label = "余额", Unit = "¥", Value = 80, RawValue = "80.00", ValueKind = "balance", Status = MetricStatus.Ok });
                    snap.Metrics.Add(new MetricValue { Key = DeepSeekProtocol.MetricTodayRecorded, Label = "今日已记", Unit = "¥", Value = 1, RawValue = "1.00", ValueKind = "recorded", Status = MetricStatus.Ok });
                    var frame = new CharacterFrame
                    {
                        AgentId = DeepSeekProtocol.AgentId, SkinId = "default", Snapshot = snap, State = SustainedState.Normal,
                        ShortAction = ShortActionKind.None, CanvasWidth = skins[0].CanvasWidth, CanvasHeight = skins[0].CanvasHeight,
                        BodyCenterX = skins[0].BodyCenterX, BodyTopY = skins[0].BodyTopY, BodyBottomY = skins[0].BodyBottomY,
                        UseBodyHeightScale = skins[0].UseBodyHeightScale, AttentionKeys = new List<string>()
                    };
                    using (var bmp = new Bitmap(sz.WindowWidth, sz.WindowHeight, PixelFormat.Format32bppArgb))
                    {
                        using (var ds = new DrawSurface(bmp))
                        {
                            ds.Clear();
                            view.Draw(ds, frame);
                        }
                        int lastRow = LastVisibleRow(bmp);
                        double alphaBottom = pos.Y + lastRow + 1;
                        double anchorBottom = pos.Y + skins[0].BodyBottomY * sz.ScaleY;
                        double gap = workArea.Bottom - alphaBottom;
                        gaps.Add(size + ":" + gap.ToString("0.00"));
                        if (Math.Abs(alphaBottom - anchorBottom) > 1.5) alphaMatchesAnchor = false;
                        if (Math.Abs(gap - 4.0) > 1.1) gapsNearFour = false;
                    }
                }
            }
            c(alphaMatchesAnchor, "DeepSeek rendered alpha bottom matches its declared body anchor at 340/454/624");
            c(gapsNearFour, "DeepSeek visible bottom sits near the common 4px inset at 340/454/624 (gaps " + string.Join(",", gaps.ToArray()) + ")");
        }

        private static int LastVisibleRow(Bitmap bmp)
        {
            int last = -1;
            BitmapData bd = bmp.LockBits(new Rectangle(0, 0, bmp.Width, bmp.Height), ImageLockMode.ReadOnly, PixelFormat.Format32bppArgb);
            try
            {
                int stride = bd.Stride;
                byte[] buf = new byte[stride * bmp.Height];
                Marshal.Copy(bd.Scan0, buf, 0, buf.Length);
                for (int y = 0; y < bmp.Height; y++)
                {
                    for (int x = 0; x < bmp.Width; x++)
                    {
                        if (buf[y * stride + x * 4 + 3] > 0) { last = y; break; }
                    }
                }
            }
            finally { bmp.UnlockBits(bd); }
            return last;
        }

        // ---------------- core playback gate ----------------

        private static void TestCoreHandoffGate(Action<bool, string> c, string root, string assetsDir)
        {
            var h = CreateHarness(root, assetsDir, 624, "right", "gate");
            try
            {
                var core = h.Core;
                h.Codex.Provider.SetUsage(50);
                core.RefreshCurrentNow();
                c(WaitUntil(h, delegate { return core.GetFrameSnapshot() != null && core.GetFrameSnapshot().ShortAction == ShortActionKind.Consume; }, 2000),
                    "gate: stable-state consumption still starts normally");

                core.HoldShortActionsForHandoff();
                c(core.IsShortActionHeld && core.GetFrameSnapshot().ShortAction == ShortActionKind.None,
                    "gate: holding captures an already-started action and stops its clock");
                Pump(h, 280);
                c(core.GetFrameSnapshot().ShortAction == ShortActionKind.None && !core.HasActiveAnimation,
                    "gate: held action neither advances nor expires while playback is withheld");

                core.ReleaseShortActionsForHandoff();
                Application.DoEvents();
                var released = core.GetFrameSnapshot();
                c(!core.IsShortActionHeld && released.ShortAction == ShortActionKind.Consume && released.ActionProgress < 0.25f,
                    "gate: release restarts the held action from its beginning (progress=" + released.ActionProgress.ToString("0.000") + ")");
                string delta = released.ActionDeltaText;

                Pump(h, 200);
                core.HoldShortActionsForHandoff();
                core.CancelShortActionsForHandoff();
                Pump(h, 950);
                c(!core.IsShortActionHeld && core.GetFrameSnapshot().ShortAction == ShortActionKind.None && !string.IsNullOrEmpty(delta),
                    "gate: cancelling a held transition action drops it and it never replays later");
            }
            finally { CloseContext(h); }
        }

        // ---------------- real-window transition + post-handoff action ----------------

        private static void TestRoleHandoffWithConsumption(Action<bool, string> c, string root, string assetsDir)
        {
            string[][] cases =
            {
                new[] { "kimi", "340", "right" },
                new[] { "kimi", "454", "right" },
                new[] { "kimi", "624", "right" },
                new[] { "deepseek", "624", "right" },
                new[] { "deepseek", "454", "left" },
                new[] { "kimi", "454", "left" }
            };
            foreach (string[] testCase in cases)
            {
                RunHandoffCase(c, root, assetsDir, testCase[0], int.Parse(testCase[1]), testCase[2]);
            }
        }

        // Docking aligns the visible body. DeepSeek's last seven canvas rows are
        // transparent (verified by TestDeepSeekVisibleBottomAnchor above).
        private static bool BodyAtWorkAreaBottom(CharacterFrame frame, Rectangle bounds, Rectangle workArea)
        {
            double anchor = bounds.Top + bounds.Height * (double)frame.BodyBottomY / frame.CanvasHeight;
            return Math.Abs(anchor - workArea.Bottom) <= 0.5;
        }

        private static void RunHandoffCase(Action<bool, string> c, string root, string assetsDir, string targetRole, int sizePx, string dockMode)
        {
            string tag = targetRole + "/" + sizePx + "/" + dockMode;
            var h = CreateHarness(root, assetsDir, sizePx, dockMode, "hand-" + targetRole + "-" + sizePx + "-" + dockMode);
            try
            {
                var core = h.Core;
                var win = h.Window;
                var ctx = h.Context;
                ClaimedModule target = targetRole == "kimi" ? h.Kimi : h.DeepSeek;
                Rectangle workArea = Screen.PrimaryScreen.WorkingArea;

                // Establish a comparable baseline for the target role before leaving it.
                target.Provider.SetUsage(40);
                core.SelectManual(targetRole, new IntPtr(0x3101));
                bool baselineOk = WaitUntil(h, delegate
                {
                    var f = core.GetFrameSnapshot();
                    return core.CurrentAgentId == targetRole && f != null && !f.IsUpdating &&
                           f.Snapshot.GetMetric("long_used").Value.Value == 40 &&
                           !ctx.IsRoleTransitionActive && ctx.DisplayedRoleForTransition == targetRole;
                }, 3000);
                c(baselineOk, tag + ": target baseline is established in stable state");
                if (!baselineOk) return;

                core.SelectManual("codex", new IntPtr(0x3102));
                bool backOk = WaitUntil(h, delegate
                {
                    var f = core.GetFrameSnapshot();
                    return core.CurrentAgentId == "codex" && f != null && !f.IsUpdating &&
                           !ctx.IsRoleTransitionActive && ctx.DisplayedRoleForTransition == "codex";
                }, 3000);
                c(backOk, tag + ": back to Codex V2 before the measured switch");
                if (!backOk) return;

                target.Provider.SetUsage(50);
                int renderCountBefore = win.RenderCount;
                core.SelectManual(targetRole, new IntPtr(0x3103));

                // Let the provider finish without pumping UI timers. This tests the
                // exact interval between presenting the static role and releasing feedback.
                bool accepted = SpinWait.SpinUntil(delegate
                {
                    var f = core.GetFrameSnapshot();
                    return !f.IsUpdating && f.Snapshot.GetMetric("long_used").Value.Value == 50;
                }, 2000);
                var first = core.GetFrameSnapshot();
                var firstRect = core.GetWindowLayout(core.DockMode, workArea);
                c(accepted && ctx.IsRoleTransitionActive && core.IsShortActionHeld &&
                    first.ShortAction == ShortActionKind.None && !core.HasActiveAnimation,
                    tag + ": consume accepted without advancing while the static role is visible");
                c(win.RenderCount == renderCountBefore && ctx.LastTransitionFrameCount == 1 &&
                    win.ActualScreenBounds == firstRect && win.Bounds == firstRect && BodyAtWorkAreaBottom(first, firstRect, workArea),
                    tag + ": one static frame at final bounds without a union frame or normal render");

                bool settled = WaitUntil(h, delegate
                {
                    return !ctx.IsRoleTransitionActive && ctx.DisplayedRoleForTransition == targetRole && !core.GetFrameSnapshot().IsUpdating;
                }, 2000);
                var atHandoff = core.GetFrameSnapshot();
                c(settled && !core.IsShortActionHeld, tag + ": handoff releases playback");
                c(atHandoff.ShortAction == ShortActionKind.Consume && atHandoff.ActionProgress < 0.25f && atHandoff.ActionDeltaText.IndexOf("+10") >= 0,
                    tag + ": queued consume starts at 0ms after handoff (progress=" + atHandoff.ActionProgress.ToString("0.000") + ")");

                Rectangle targetRect = core.GetWindowLayout(core.DockMode, workArea);
                Rectangle actual = win.ActualScreenBounds;
                c(actual == targetRect && win.Bounds == targetRect,
                    tag + ": handoff commits the target role rectangle to native HWND and WinForms (target=" + targetRect + " native=" + actual + " managed=" + win.Bounds + ")");
                bool rectsStable = true, noOverlap = true, sawMid = false, sawAction = false;
                string firstBadRect = "";
                Stopwatch actionWatch = Stopwatch.StartNew();
                while (actionWatch.ElapsedMilliseconds < 2200)
                {
                    Application.DoEvents();
                    var f = core.GetFrameSnapshot();
                    targetRect = core.GetWindowLayout(core.DockMode, workArea);
                    actual = win.ActualScreenBounds;
                    if (actual != targetRect || win.Bounds != targetRect)
                    {
                        rectsStable = false;
                        if (firstBadRect.Length == 0) firstBadRect = "native=" + actual + " managed=" + win.Bounds + " target=" + targetRect;
                    }
                    if (!BodyAtWorkAreaBottom(f, actual, workArea)) noOverlap = false;
                    if (f.ShortAction == ShortActionKind.Consume)
                    {
                        sawAction = true;
                        if (f.ActionProgress > 0.35f && f.ActionProgress < 0.95f) sawMid = true;
                    }
                    else if (sawAction && actionWatch.ElapsedMilliseconds > 80) break;
                    Thread.Sleep(5);
                }
                c(sawAction && sawMid && rectsStable && noOverlap,
                    tag + ": during and after the post-handoff consume animation every frame keeps the visible body anchor at the work area bottom" + (firstBadRect.Length > 0 ? " (" + firstBadRect + ")" : ""));
                c(actionWatch.ElapsedMilliseconds >= 500 && actionWatch.ElapsedMilliseconds <= 1800,
                    tag + ": post-handoff action runs its full duration rather than a truncated/early-started tail (" + actionWatch.ElapsedMilliseconds + "ms)");
                c(core.GetFrameSnapshot().ShortAction == ShortActionKind.None, tag + ": consume action converges back to stable");
            }
            finally { CloseContext(h); }
        }

        // ---------------- rapid role retarget ----------------

        private static void TestRapidRetargetDropsOldHeldAction(Action<bool, string> c, string root, string assetsDir)
        {
            var h = CreateHarness(root, assetsDir, 624, "right", "retarget");
            try
            {
                var core = h.Core;
                var ctx = h.Context;
                var win = h.Window;
                h.Kimi.Provider.SetUsage(40);
                core.SelectManual("kimi", new IntPtr(0x3201));
                c(WaitUntil(h, delegate { return !ctx.IsRoleTransitionActive && ctx.DisplayedRoleForTransition == "kimi" && !core.GetFrameSnapshot().IsUpdating; }, 3000),
                    "retarget: Kimi baseline is stable");
                core.SelectManual("codex", new IntPtr(0x3202));
                c(WaitUntil(h, delegate { return !ctx.IsRoleTransitionActive && ctx.DisplayedRoleForTransition == "codex" && !core.GetFrameSnapshot().IsUpdating; }, 3000),
                    "retarget: ready at Codex V2");

                h.Kimi.Provider.SetUsage(50);
                core.SelectManual("kimi", new IntPtr(0x3203));
                bool kimiHeld = SpinWait.SpinUntil(delegate
                {
                    var f = core.GetFrameSnapshot();
                    return ctx.IsRoleTransitionActive && f.Snapshot.GetMetric("long_used").Value.Value == 50;
                }, 1000);
                if (!kimiHeld)
                {
                    Pump(h, 400);
                    c(false, "retarget: setup failed to queue Kimi consumption during its handoff");
                    return;
                }
                core.SelectManual("codex", new IntPtr(0x3204));
                Pump(h, 350);
                bool codexStable = WaitUntil(h, delegate
                {
                    return !ctx.IsRoleTransitionActive && ctx.DisplayedRoleForTransition == "codex" && !core.GetFrameSnapshot().IsUpdating;
                }, 2000);
                Pump(h, 1000);
                var finalFrame = core.GetFrameSnapshot();
                var target = core.GetWindowLayout(core.DockMode, Screen.PrimaryScreen.WorkingArea);
                c(codexStable && finalFrame.ShortAction == ShortActionKind.None && !core.IsShortActionHeld && win.ActualScreenBounds == target && win.Bounds == target,
                    "retarget: switching again during handoff drops old queued consumption, leaves no late animation, and keeps Codex rect/size");
            }
            finally { CloseContext(h); }
        }

        private static void TestDelayedRefresh(Action<bool, string> c, string root, string assetsDir)
        {
            var h = CreateHarness(root, assetsDir, 454, "right", "delayed");
            var pending = new TaskCompletionSource<QuotaSnapshot>();
            try
            {
                h.Core.SelectManual("kimi", new IntPtr(1));
                c(WaitUntil(h, delegate { return !h.Context.IsRoleTransitionActive && !h.Core.GetFrameSnapshot().IsUpdating; }, 2000),
                    "delayed refresh: establish Kimi baseline");
                h.Core.SelectManual("deepseek", new IntPtr(2));
                Pump(h, 150);
                h.Kimi.Provider.Pending = pending;
                int before = h.Window.RenderCount;
                h.Core.SelectManual("kimi", new IntPtr(3));
                Rectangle first = h.Window.ActualScreenBounds;
                Pump(h, 180);
                var f = h.Core.GetFrameSnapshot();
                c(!h.Context.IsRoleTransitionActive && h.Context.DisplayedRoleForTransition == "kimi" &&
                    f.IsUpdating && f.ShortAction == ShortActionKind.None && f.Snapshot.GetMetric("long_used").Value == 40 &&
                    h.Window.RenderCount == before && h.Window.ActualScreenBounds == first &&
                    first == h.Core.GetWindowLayout("right", Screen.PrimaryScreen.WorkingArea),
                    "delayed refresh: one stable Kimi frame with its own cached data before provider completion");
                pending.SetResult(ClaimedProvider.MakeSnapshot("kimi", 50));
                c(WaitUntil(h, delegate { return h.Core.GetFrameSnapshot().ShortAction == ShortActionKind.Consume; }, 2000)
                    && h.Window.ActualScreenBounds == first, "delayed refresh: late consume starts at unchanged bounds");
                Pump(h, 1100);
                c(!h.Core.HasActiveAnimation && !h.Core.IsShortActionHeld, "delayed refresh: no replay");
            }
            finally { pending.TrySetCanceled(); CloseContext(h); }
        }

        // ---------------- helpers ----------------

        private sealed class ClaimedProvider : IQuotaProvider
        {
            private readonly object _gate = new object();
            private readonly string _agentId;
            private QuotaSnapshot _snapshot;
            public TaskCompletionSource<QuotaSnapshot> Pending;
            public ClaimedProvider(string agentId)
            {
                _agentId = agentId;
                _snapshot = MakeSnapshot(agentId, 40);
            }
            public void SetUsage(double used)
            {
                lock (_gate) _snapshot = MakeSnapshot(_agentId, used);
            }
            public Task<QuotaSnapshot> ReadAsync(CancellationToken cancellation)
            {
                if (Pending != null) return Pending.Task;
                QuotaSnapshot copy;
                lock (_gate) { copy = _snapshot.Clone(); copy.ObservedAtUtc = DateTime.UtcNow; }
                return Task.FromResult(copy);
            }
            public Task SuspendAsync() { return Task.FromResult(0); }
            public void Dispose() { }
            public static QuotaSnapshot MakeSnapshot(string agentId, double used)
            {
                return new QuotaSnapshot
                {
                    AgentId = agentId,
                    ScopeKey = "handoff-scope",
                    ModeKey = "handoff-mode",
                    Status = SnapshotStatus.Ok,
                    ObservedAtUtc = DateTime.UtcNow,
                    Metrics = new List<MetricValue>
                    {
                        new MetricValue { Key = "long_used", Label = "长周期已用", Unit = "%", Value = used, ValueKind = "used", PeriodMinutes = 10080, ResetsAtUtc = DateTime.UtcNow.AddDays(4), Status = MetricStatus.Ok },
                        new MetricValue { Key = "long_remaining", Label = "长周期剩余", Unit = "%", Value = 100 - used, ValueKind = "remaining", PeriodMinutes = 10080, ResetsAtUtc = DateTime.UtcNow.AddDays(4), Status = MetricStatus.Ok },
                        new MetricValue { Key = "short_used", Label = "5小时已用", Unit = "%", Value = 20, ValueKind = "used", PeriodMinutes = 300, ResetsAtUtc = DateTime.UtcNow.AddHours(2), Status = MetricStatus.Ok }
                    }
                };
            }
        }

        private sealed class ClaimedPolicy : IQuotaPolicy
        {
            public QuotaDecision Evaluate(QuotaSnapshot previous, QuotaSnapshot current)
            {
                return QuotaComparer.Evaluate(previous, current, 10.0, new[] { "long_used" }, false);
            }
        }

        private sealed class ClaimedModule : IAgentModule, ISkinModule
        {
            private readonly IAgentModule _inner;
            private readonly ISkinModule _skin;
            public readonly ClaimedProvider Provider;
            public ClaimedModule(IAgentModule inner)
            {
                _inner = inner;
                _skin = (ISkinModule)inner;
                Provider = new ClaimedProvider(inner.Describe().Id);
            }
            public AgentDescriptor Describe() { return _inner.Describe(); }
            public IQuotaPolicy CreatePolicy() { return new ClaimedPolicy(); }
            public IQuotaProvider CreateProvider() { return Provider; }
            public ICharacterView CreateView(IAssetSource assets) { return _inner.CreateView(assets); }
            public IList<string> GetSupportedRenderers() { return _skin.GetSupportedRenderers(); }
            public string ResolveRenderer(string request) { return _skin.ResolveRenderer(request); }
            public void ApplySkinDefaults(SkinDescriptor skin, CharacterLayout layout, SkinManifest manifest) { _skin.ApplySkinDefaults(skin, layout, manifest); }
            public ICharacterView CreateView(IAssetSource assets, SkinDescriptor skin) { return _skin.CreateView(assets, skin); }
        }

        private sealed class Harness
        {
            public PetApplicationContext Context;
            public PetCore Core;
            public PetWindow Window;
            public ClaimedModule Kimi;
            public ClaimedModule Codex;
            public ClaimedModule DeepSeek;
        }

        private static Harness CreateHarness(string root, string assetsDir, int sizePx, string dockMode, string tag)
        {
            string dir = Path.Combine(root, tag + "-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(dir);
            string json = "{\"Version\":1,\"Enabled\":{},\"LastAgentId\":\"codex\",\"SizePx\":" + sizePx +
                ",\"DockMode\":\"" + dockMode + "\",\"DockAlignMode\":\"center\",\"Skins\":{\"codex\":\"v2\",\"kimi\":\"default\",\"deepseek\":\"default\"}}";
            File.WriteAllText(Path.Combine(dir, "settings.json"), json, new UTF8Encoding(false));
            var kimi = new ClaimedModule(new KimiModule(10));
            var codex = new ClaimedModule(new CodexModule(10, false));
            var deepseek = new ClaimedModule(new DeepSeekModule(20, Path.Combine(dir, "deepseek-data")));
            var ctx = new PetApplicationContext(dir, false, assetsDir, new List<IAgentModule> { kimi, codex, deepseek }, false);
            var core = (PetCore)typeof(PetApplicationContext).GetField("_core", BindingFlags.NonPublic | BindingFlags.Instance).GetValue(ctx);
            var window = (PetWindow)typeof(PetApplicationContext).GetField("_window", BindingFlags.NonPublic | BindingFlags.Instance).GetValue(ctx);
            core.AutoRefreshEnabled = false;
            var h = new Harness { Context = ctx, Core = core, Window = window, Kimi = kimi, Codex = codex, DeepSeek = deepseek };
            WaitUntil(h, delegate
            {
                var f = core.GetFrameSnapshot();
                return core.CurrentAgentId == "codex" && f != null && !f.IsUpdating &&
                       !ctx.IsRoleTransitionActive && ctx.DisplayedRoleForTransition == "codex";
            }, 3000);
            return h;
        }

        private static void Pump(Harness h, int ms)
        {
            Stopwatch sw = Stopwatch.StartNew();
            while (sw.ElapsedMilliseconds < ms)
            {
                Application.DoEvents();
                Thread.Sleep(5);
            }
        }

        private static bool WaitUntil(Harness h, Func<bool> predicate, int timeoutMs)
        {
            Stopwatch sw = Stopwatch.StartNew();
            while (sw.ElapsedMilliseconds < timeoutMs)
            {
                Application.DoEvents();
                if (predicate()) return true;
                Thread.Sleep(5);
            }
            Application.DoEvents();
            return predicate();
        }

        private static void CloseContext(Harness h)
        {
            try
            {
                MethodInfo mi = typeof(PetApplicationContext).GetMethod("ExitApp", BindingFlags.NonPublic | BindingFlags.Instance);
                if (mi != null) mi.Invoke(h.Context, null);
            }
            catch { }
        }
    }
}
