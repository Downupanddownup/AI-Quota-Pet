using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Imaging;
using System.IO;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Threading;
using System.Windows.Forms;
using AiQuotaPet.Agents.Codex.View;
using AiQuotaPet.App;
using AiQuotaPet.Contracts;
using AiQuotaPet.Core;
using AiQuotaPet.Presentation;
using AiQuotaPet.Rules;
using AiQuotaPet.Storage;
using AiQuotaPet.Windows;

namespace AiQuotaPet.Tests
{
    internal static class Fix01Tests
    {
        private delegate void CheckDel(bool cond, string name);

        [DllImport("user32.dll")]
        private static extern IntPtr SendMessage(IntPtr hWnd, uint Msg, IntPtr wParam, IntPtr lParam);

        private const uint WM_MOUSEACTIVATE = 0x0021;
        private const uint WM_LBUTTONDOWN = 0x0201;
        private const uint WM_LBUTTONUP = 0x0202;
        private const uint WM_MOUSEMOVE = 0x0200;

        public static void RunAll(Action<bool, string> check, string tempRoot, string assetsDir)
        {
            var c = new CheckDel(check);
            TestSnapLogic(c);
            TestTopmostGuardLogic(c);
            TestPreviewRoleIsolation(c, tempRoot, assetsDir);
            TestCodexBitmapCacheRelease(c, tempRoot, assetsDir);
            TestPetWindowMouseDragIntegration(c);
        }

        private static void TestSnapLogic(CheckDel c)
        {
            var wa = new Rectangle(0, 0, 1920, 1040);
            var rightCorner = DockSnap.GetDockCornerPosition("right", 495, 454, wa);
            var leftCorner = DockSnap.GetDockCornerPosition("left", 495, 454, wa);
            c(rightCorner.X == 1920 - 495 - 8 && rightCorner.Y == 1040 - 454 - 4, "right dock corner formula stable");
            c(leftCorner.X == 8 && leftCorner.Y == rightCorner.Y, "left dock corner formula stable");

            // Same-side slight lift from bottom-right: target is still right corner bottom, NOT lifted Y.
            string target = DockSnap.ResolveDropTarget("right", rightCorner.X, rightCorner.Y - 180, 495, 454, wa);
            c(target == "right", "same-side upward drag still resolves right dock target");

            // Cross screen midline to left half resolves left dock.
            string crossTarget = DockSnap.ResolveDropTarget("right", wa.Left + 100, wa.Top + 100, 495, 454, wa);
            c(crossTarget == "left", "cross-midline drag resolves left dock target");

            // Free mode never snaps.
            c(DockSnap.ResolveDropTarget("none", rightCorner.X, rightCorner.Y - 180, 495, 454, wa) == "none", "none mode drop target stays none");
            var freeKeep = DockSnap.ResolveFreeDropPosition(500, 300, 495, 454, wa);
            c(freeKeep.X == 500 && freeKeep.Y == 300, "none mode free position preserved when in work area");
            var freeClamp = DockSnap.ResolveFreeDropPosition(-50, 5000, 495, 454, wa);
            c(freeClamp.X == 0 && freeClamp.Y == wa.Bottom - 454, "none mode out-of-screen position clamped");

            // Cubic ease-out curve matches original Kimi 1-(1-t)^3.
            Point from = new Point(0, 0), to = new Point(200, 100);
            c(DockSnap.InterpolateCubicEaseOut(from, to, 0) == from && DockSnap.InterpolateCubicEaseOut(from, to, 1) == to, "ease curve endpoints exact");
            Point mid = DockSnap.InterpolateCubicEaseOut(from, to, 0.5);
            c(Math.Abs(mid.X - 175) <= 1 && Math.Abs(mid.Y - 87.5) <= 1, "ease curve midpoint matches 0.875 cubic ease-out");
            int prevX = -1;
            bool monotonic = true;
            for (int i = 0; i <= 10; i++)
            {
                int x = DockSnap.InterpolateCubicEaseOut(from, to, i / 10.0).X;
                if (x < prevX) monotonic = false;
                prevX = x;
            }
            c(monotonic, "ease curve is monotonically non-decreasing");
        }

        private static void TestTopmostGuardLogic(CheckDel c)
        {
            IntPtr pet = new IntPtr(100);
            var petBounds = new Rectangle(1000, 800, 300, 300);

            var s1 = new List<TopWindowSnapshot>
            {
                new TopWindowSnapshot { Handle = new IntPtr(201), IsVisible = true, IsTopmost = false, Bounds = new Rectangle(1100, 900, 500, 500) },
                new TopWindowSnapshot { Handle = pet, IsVisible = true, IsTopmost = true, Bounds = petBounds }
            };
            c(TopmostGuard.ShouldReassertTopmost(s1, pet, petBounds), "non-topmost overlapping window above pet triggers reassert");

            var s2 = new List<TopWindowSnapshot>(s1);
            s2[0] = new TopWindowSnapshot { Handle = new IntPtr(201), IsVisible = true, IsTopmost = false, Bounds = new Rectangle(0, 0, 400, 300) };
            c(!TopmostGuard.ShouldReassertTopmost(s2, pet, petBounds), "non-topmost non-overlapping window above pet does NOT trigger reassert");

            var s3 = new List<TopWindowSnapshot>(s1);
            s3[0] = new TopWindowSnapshot { Handle = new IntPtr(201), IsVisible = true, IsTopmost = true, Bounds = new Rectangle(1100, 900, 500, 500) };
            c(!TopmostGuard.ShouldReassertTopmost(s3, pet, petBounds), "another TOPMOST window above pet does NOT cause topmost fight");

            var s4 = new List<TopWindowSnapshot>(s1);
            s4[0].IsVisible = false;
            c(!TopmostGuard.ShouldReassertTopmost(s4, pet, petBounds), "invisible window above pet ignored");

            var s5 = new List<TopWindowSnapshot> { s1[0] };
            c(!TopmostGuard.ShouldReassertTopmost(s5, pet, petBounds), "pet missing from chain returns false safely");
        }

        private static void TestPreviewRoleIsolation(CheckDel c, string tempRoot, string assetsDir)
        {
            string subDir = Path.Combine(tempRoot, "preview-role-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(subDir);
            var store = new SettingsStore(Path.Combine(subDir, "settings.json"));
            using (var core = new PetCore(AgentCatalog.CreateModules(10.0, true), new ExactProcessMatcher(), new AssetSource(assetsDir), store) { AutoRefreshEnabled = false })
            {
                core.PreviewScenarioForAgent("codex", "normal");
                var f1 = core.GetFrameSnapshot();
                c(f1.AgentId == "codex" && f1.IsTestMode && f1.Snapshot.GetMetric("long_used").Label == "周已用" && core.CurrentAgentId == null,
                    "explicit offline preview targets codex without touching real current agent");

                core.PreviewScenarioForAgent("kimi", "normal");
                var f2 = core.GetFrameSnapshot();
                c(f2.AgentId == "kimi" && f2.IsTestMode && f2.Snapshot.GetMetric("long_used").Label == "月已用", "explicit offline preview targets kimi labels");

                // Both iteration orders keep each role's label isolated.
                foreach (string[] order in new[] { new[] { "kimi", "codex" }, new[] { "codex", "kimi" } })
                {
                    foreach (string r in order)
                    {
                        core.PreviewScenarioForAgent(r, "stress_57_98");
                        var f = core.GetFrameSnapshot();
                        string wantLabel = r == "kimi" ? "月已用" : "周已用";
                        c(f.AgentId == r && f.Snapshot.GetMetric("long_used").Label == wantLabel, "order-independent role label for " + r);
                    }
                }

                bool threw = false;
                try { core.PreviewScenarioForAgent("unknown-agent", "normal"); }
                catch (ArgumentException) { threw = true; }
                c(threw, "unknown preview agent rejected loudly instead of silent wrong role");
            }

            // Fake module proves preview never creates provider or issues reads.
            var ma = new FakeAgentModule("alpha", "甲", "Alpha.exe", true);
            var mb = new FakeAgentModule("beta", "乙", "Beta.exe", true);
            string sub2 = Path.Combine(tempRoot, "preview-fake-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(sub2);
            using (var fakeCore = new PetCore(new List<IAgentModule> { ma, mb }, new ExactProcessMatcher(), new FakeAssetSourceForFix01(), new SettingsStore(Path.Combine(sub2, "s.json"))))
            {
                fakeCore.PreviewScenarioForAgent("beta", "normal");
                c(ma.CreateProviderCount == 0 && mb.CreateProviderCount == 0 && mb.Provider.TotalCalls == 0,
                    "pure offline preview creates zero providers and zero reads");
            }
        }

        private static void TestCodexBitmapCacheRelease(CheckDel c, string tempRoot, string assetsDir)
        {
            string assetRoot = Path.Combine(tempRoot, "codex-asset-root-" + Guid.NewGuid().ToString("N"));
            string codexDir = Path.Combine(assetRoot, "codex", "default");
            string imgDir = Path.Combine(codexDir, "images");
            Directory.CreateDirectory(imgDir);

            var layout = LayoutLoader.LoadFromFile(Path.Combine(assetsDir, "codex", "default", "layout.json"));
            layout.Images = new Dictionary<string, string>
            {
                { "normal", "images/c0.png" }, { "low", "images/c1.png" }, { "offline", "images/c2.png" },
                { "enter", "images/c3.png" }, { "consume", "images/c4.png" }
            };
            layout.FallbackImage = "images/c0.png";
            File.WriteAllText(Path.Combine(codexDir, "layout.json"), LayoutLoader.Serialize(layout));

            Color[] colors = { Color.LightCoral, Color.LightSeaGreen, Color.Plum, Color.Gold, Color.SkyBlue };
            for (int i = 0; i < 5; i++)
                using (var b = new Bitmap(200, 200)) using (var g = Graphics.FromImage(b))
                {
                    g.Clear(colors[i]);
                    b.Save(Path.Combine(imgDir, "c" + i + ".png"), ImageFormat.Png);
                }

            using (var view = new CodexPlaceholderView(new AssetSource(assetRoot)))
            {
                MethodInfo mi = typeof(CodexPlaceholderView).GetMethod("GetScaledSprite", BindingFlags.NonPublic | BindingFlags.Instance);
                c(mi != null, "GetScaledSprite method exists for deterministic cache inspection");
                if (mi == null) return;

                using (var bmpA = new Bitmap(495, 454)) using (var dsA = new DrawSurface(bmpA))
                using (var bmpB = new Bitmap(380, 350)) using (var dsB = new DrawSurface(bmpB))
                {
                    Bitmap b0 = (Bitmap)mi.Invoke(view, new object[] { "images/c0.png", dsA });
                    Bitmap b0Hit = (Bitmap)mi.Invoke(view, new object[] { "images/c0.png", dsA });
                    c(b0 != null && object.ReferenceEquals(b0, b0Hit), "cache hit returns same bitmap without replacement");

                    Bitmap b1 = (Bitmap)mi.Invoke(view, new object[] { "images/c1.png", dsA });
                    c(b1 != null && !object.ReferenceEquals(b0, b1) && IsDisposedBitmap(b0), "old scaled bitmap explicitly disposed on replacement (no GC needed)");

                    Bitmap b2 = (Bitmap)mi.Invoke(view, new object[] { "images/c1.png", dsB });
                    c(b2 != null && IsDisposedBitmap(b1), "size change replacement also disposes old scaled bitmap");

                    // Corrupt fallback too -> safe null without throwing, current valid cache untouched.
                    string corruptPath = Path.Combine(imgDir, "corrupt.png");
                    File.WriteAllText(corruptPath, "not a png");
                    view.Layout.FallbackImage = "";
                    Bitmap nullResult = (Bitmap)mi.Invoke(view, new object[] { "images/corrupt.png", dsB });
                    c(nullResult == null && !IsDisposedBitmap(b2), "unreadable image returns null safely without disposing current valid cache");
                    view.Layout.FallbackImage = "images/c0.png";

                    // ReleaseHeavyResources disposes current cached bitmap explicitly.
                    view.ReleaseHeavyResources();
                    c(IsDisposedBitmap(b2), "ReleaseHeavyResources explicitly disposes cached scaled bitmap");
                }

                // Public Draw loop across 5 different images x 3 sizes for 3 rounds, GDI + memory trend WITHOUT forcing GC mid-test.
                using (var warmBmp = new Bitmap(454, 420)) using (var wds = new DrawSurface(warmBmp))
                    view.Draw(wds, MakeCodexDrawFrame("normal", 0.3f));

                GC.Collect(); GC.WaitForPendingFinalizers(); GC.Collect();
                int currentPid = System.Diagnostics.Process.GetCurrentProcess().Id;
                var m0 = MemorySampler.Sample(currentPid);
                int nonEmptyFrames = 0;
                string[] groups = { "normal", "low", "offline", "enter_freeze", "consume_freeze" };
                int[] sizes = { 340, 454, 624 };
                var roundBytes = new List<double>();
                var roundGdi = new List<int>();

                for (int r = 0; r < 3; r++)
                {
                    foreach (string g in groups)
                    {
                        foreach (int size in sizes)
                        {
                            using (var bmp = new Bitmap(size, size, PixelFormat.Format32bppArgb))
                            using (var ds = new DrawSurface(bmp))
                            {
                                string groupKey = g == "enter_freeze" ? "enter" : (g == "consume_freeze" ? "consume" : g);
                                CharacterFrame f = MakeCodexDrawFrame(groupKey, 0.4f);
                                f.Snapshot.AgentId = "codex";
                                f.ShortAction = groupKey == "enter" ? ShortActionKind.Enter : (groupKey == "consume" ? ShortActionKind.Consume : ShortActionKind.None);
                                f.State = groupKey == "low" ? SustainedState.Low : (groupKey == "offline" ? SustainedState.Offline : SustainedState.Normal);
                                view.Draw(ds, f);
                                if (HasNonZeroPixels(bmp)) nonEmptyFrames++;
                            }
                        }
                    }
                    Thread.Sleep(150);
                    var mr = MemorySampler.Sample(currentPid);
                    roundBytes.Add(mr.PrivateBytesMiB);
                    roundGdi.Add(mr.GdiObjects);
                }
                var mEnd = MemorySampler.Sample(currentPid);
                c(nonEmptyFrames == groups.Length * sizes.Length * 3, "45 multi-image/multi-size Draw calls all render non-empty frames");
                c(mEnd.GdiObjects - m0.GdiObjects < 40, "GDI handles do not accumulate across multi-image rotations (delta=" + (mEnd.GdiObjects - m0.GdiObjects) + ")");
                c(roundBytes[2] - roundBytes[0] < 25.0, "PrivateBytes stable across 3 multi-image rounds (r1=" + roundBytes[0].ToString("0.0") + "MB r3=" + roundBytes[2].ToString("0.0") + "MB)");
            }
        }

        private static void TestPetWindowMouseDragIntegration(CheckDel c)
        {
            IntPtr fgBefore = TopmostGuard.GetForegroundWindowHwnd();
            using (var w = new PetWindow())
            {
                int committedLeftRightCount = 0;
                string lastCommitted = "";
                int snapFinishedCount = 0;
                int freeCommits = 0;
                Point lastFreePos = new Point(-1, -1);

                w.DockModeCommitted += delegate(string mode) { committedLeftRightCount++; lastCommitted = mode; };
                w.SnapFinished += delegate { snapFinishedCount++; };
                w.FreePositionCommitted += delegate(int x, int y) { freeCommits++; lastFreePos = new Point(x, y); };

                w.ApplyDesktopLayout(340, 1200, 1100, "right", null, null);
                w.Show();
                w.RenderFrame(delegate(IDrawSurface s)
                {
                    using (var b = new SolidBrush(Color.LightSteelBlue)) s.Graphics.FillRectangle(b, 0, 0, w.Width, w.Height);
                });

                Rectangle wa = Screen.PrimaryScreen.WorkingArea;
                var rightCorner = DockSnap.GetDockCornerPosition("right", w.Width, w.Height, wa);

                // Check MA_NOACTIVATE handling directly.
                IntPtr maRes = SendMessage(w.Handle, WM_MOUSEACTIVATE, w.Handle, (IntPtr)1);
                c(maRes.ToInt64() == 3, "WM_MOUSEACTIVATE returns MA_NOACTIVATE (3, focus never stolen)");

                // Drag 1: lift straight up by 120px on right half, release -> must snap smoothly back to right bottom.
                Point localDown = new Point(w.Width / 2, w.Height / 2);
                SendMouse(w.Handle, WM_LBUTTONDOWN, localDown.X, localDown.Y);
                SendMouse(w.Handle, WM_MOUSEMOVE, localDown.X, localDown.Y - 120);
                SendMouse(w.Handle, WM_LBUTTONUP, localDown.X, localDown.Y - 120);
                c(w.IsSnapping, "same-side upward release enters snap animation instead of staying in place");
                PumpMessages(500);
                c(Math.Abs(w.Left - rightCorner.X) <= 2 && Math.Abs(w.Top - rightCorner.Y) <= 2,
                    "same-side upward release snaps back to right bottom corner (within 2px)");
                c(lastCommitted == "right" && !w.IsSnapping && snapFinishedCount >= 1, "snap completion state and callbacks clean");

                // Drag 2: cross to left half -> snaps to left bottom.
                Point local2 = new Point(w.Width / 2, w.Height / 2);
                int moveDeltaX = (wa.Left + 40) - w.Left;
                SendMouse(w.Handle, WM_LBUTTONDOWN, local2.X, local2.Y);
                SendMouse(w.Handle, WM_MOUSEMOVE, local2.X + moveDeltaX, local2.Y + 60);
                SendMouse(w.Handle, WM_LBUTTONUP, local2.X + moveDeltaX, local2.Y + 60);
                PumpMessages(500);
                var leftCorner = DockSnap.GetDockCornerPosition("left", w.Width, w.Height, wa);
                c(Math.Abs(w.Left - leftCorner.X) <= 2 && Math.Abs(w.Top - leftCorner.Y) <= 2 && lastCommitted == "left",
                    "cross-midline drag snaps to left bottom corner within 2px");

                // Drag 3: none mode stays at released position.
                int freeStartX = wa.Left + 500, freeStartY = wa.Top + 300;
                w.ApplyDesktopLayout(340, 1200, 1100, "none", freeStartX, freeStartY);
                Point freeStartActual = new Point(w.Left, w.Top);
                Point local3 = new Point(w.Width / 2, w.Height / 2);
                SendMouse(w.Handle, WM_LBUTTONDOWN, local3.X, local3.Y);
                SendMouse(w.Handle, WM_MOUSEMOVE, local3.X + 70, local3.Y - 40);
                SendMouse(w.Handle, WM_LBUTTONUP, local3.X + 70, local3.Y - 40);
                PumpMessages(250);
                c(Math.Abs(w.Left - (freeStartActual.X + 70)) <= 2 && Math.Abs(w.Top - (freeStartActual.Y - 40)) <= 2,
                    "none mode release stays at user dropped position without snapping back");
                c(lastFreePos == new Point(w.Left, w.Top) && freeCommits == 1, "none mode persists free coordinates callback");

                // Native reassert on visible test window returns true and never changes foreground window.
                IntPtr fgNow = TopmostGuard.GetForegroundWindowHwnd();
                bool reassertOk = TopmostGuard.ReassertTopmostNoActivate(w.Handle);
                c(reassertOk && TopmostGuard.IsTopmostStyleSet(w.Handle), "ReassertTopmostNoActivate succeeds and sets topmost style");
                c(TopmostGuard.GetForegroundWindowHwnd() == fgNow, "ReassertTopmostNoActivate does not change foreground window");

                w.Close();
            }
        }

        private static void SendMouse(IntPtr hwnd, uint msg, int localX, int localY)
        {
            int lp = (localY << 16) | (localX & 0xFFFF);
            SendMessage(hwnd, msg, msg == WM_MOUSEMOVE ? (IntPtr)1 : (IntPtr)1, (IntPtr)lp);
        }

        private static void PumpMessages(int ms)
        {
            DateTime end = DateTime.UtcNow.AddMilliseconds(ms);
            while (DateTime.UtcNow < end) { Application.DoEvents(); Thread.Sleep(8); }
        }

        private static bool IsDisposedBitmap(Bitmap b)
        {
            if (b == null) return true;
            try { int w = b.Width; return w < 0; }
            catch (ArgumentException) { return true; }
            catch (System.Runtime.InteropServices.ExternalException) { return true; }
        }

        private static CharacterFrame MakeCodexDrawFrame(string groupKey, float progress)
        {
            var snap = new QuotaSnapshot { AgentId = "codex", Status = SnapshotStatus.Ok, ModeKey = "m" };
            bool missing = groupKey == "offline";
            snap.Metrics.Add(new MetricValue { Key = "long_used", Label = "周已用", Value = missing ? (double?)null : 43, Unit = "%", Status = missing ? MetricStatus.Missing : MetricStatus.Ok });
            snap.Metrics.Add(new MetricValue { Key = "long_remaining", Label = "周剩余", Value = missing ? (double?)null : 57, Unit = "%", Status = missing ? MetricStatus.Missing : MetricStatus.Ok });
            snap.Metrics.Add(new MetricValue { Key = "short_used", Label = "5小时已用", Value = missing ? (double?)null : 31, Unit = "%", Status = missing ? MetricStatus.Missing : MetricStatus.Ok });
            return new CharacterFrame
            {
                AgentId = "codex", Snapshot = snap,
                State = groupKey == "low" ? SustainedState.Low : (missing ? SustainedState.Offline : SustainedState.Normal),
                ShortAction = groupKey == "enter" ? ShortActionKind.Enter : (groupKey == "consume" ? ShortActionKind.Consume : ShortActionKind.None),
                ActionProgress = progress, AttentionKeys = new List<string> { "short_used" }, IsTestMode = true, CanvasWidth = 1200, CanvasHeight = 1100
            };
        }

        private static bool HasNonZeroPixels(Bitmap bmp)
        {
            BitmapData bd = bmp.LockBits(new Rectangle(0, 0, bmp.Width, bmp.Height), ImageLockMode.ReadOnly, PixelFormat.Format32bppArgb);
            try
            {
                byte[] buf = new byte[bmp.Width * 4];
                for (int y = 0; y < bmp.Height; y += 4)
                {
                    Marshal.Copy(IntPtr.Add(bd.Scan0, y * bd.Stride), buf, 0, buf.Length);
                    for (int i = 3; i < buf.Length; i += 16) if (buf[i] > 20) return true;
                }
                return false;
            }
            finally { bmp.UnlockBits(bd); }
        }

        private sealed class FakeAssetSourceForFix01 : IAssetSource
        {
            public string ResolvePath(string relativePath) { return relativePath; }
            public Image LoadImage(string relativePath) { return new Bitmap(10, 10); }
            public string ReadText(string relativePath) { return "{}"; }
        }
    }
}
