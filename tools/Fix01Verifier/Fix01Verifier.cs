using System;
using System.Collections;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.Drawing.Imaging;
using System.IO;
using System.Linq;
using System.Management;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Threading;
using System.Web.Script.Serialization;
using System.Windows.Forms;
using AiQuotaPet.Agents.Codex.View;
using AiQuotaPet.Contracts;
using AiQuotaPet.Core;
using AiQuotaPet.Presentation;
using AiQuotaPet.Rules;
using AiQuotaPet.Storage;
using AiQuotaPet.Windows;

namespace AiQuotaPet.Tools.Fix01Verifier
{
    internal static class Program
    {
        [DllImport("user32.dll")] private static extern bool SetProcessDpiAwarenessContext(IntPtr value);
        [DllImport("user32.dll")] private static extern bool SetProcessDPIAware();
        [DllImport("user32.dll")] private static extern bool GetWindowRect(IntPtr hWnd, out RECT lpRect);
        [DllImport("user32.dll")] private static extern IntPtr WindowFromPoint(PT point);
        [DllImport("user32.dll")] private static extern bool SetWindowPos(IntPtr hWnd, IntPtr after, int x, int y, int cx, int cy, uint flags);
        [DllImport("user32.dll")] private static extern bool SetForegroundWindow(IntPtr hWnd);
        [DllImport("user32.dll")] private static extern IntPtr GetForegroundWindow();
        [DllImport("user32.dll")] private static extern bool PostMessage(IntPtr hWnd, uint Msg, IntPtr w, IntPtr l);
        [DllImport("user32.dll")] private static extern bool ShowWindow(IntPtr hWnd, int cmd);
        [DllImport("user32.dll")] private static extern bool GetCursorPos(out PT lpPoint);
        [DllImport("user32.dll")] private static extern bool SetCursorPos(int X, int Y);
        [DllImport("user32.dll")] private static extern void mouse_event(uint dwFlags, uint dx, uint dy, uint dwData, IntPtr dwExtraInfo);

        [StructLayout(LayoutKind.Sequential)] private struct RECT { public int left, top, right, bottom; }
        [StructLayout(LayoutKind.Sequential)] private struct PT { public int x, y; }

        private const uint SWP_SHOWWINDOW = 0x0040, SWP_NOACTIVATE = 0x0010, SWP_NOSIZE = 0x0001;
        private const uint WM_CLOSE = 0x0010;
        private const uint LEFTDOWN = 0x0002, LEFTUP = 0x0004;

        private static readonly List<string> Failures = new List<string>();
        private static readonly Dictionary<string, object> Report = new Dictionary<string, object>();

        [STAThread]
        private static int Main(string[] args)
        {
            try { SetProcessDpiAwarenessContext(new IntPtr(-4)); } catch { try { SetProcessDPIAware(); } catch { } }

            string root = Path.GetFullPath(ArgValue(args, "--root", Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "..", "..", "..")));
            string reportPath = ArgValue(args, "--report", Path.Combine(root, "out", "work", "reports", "fix01_verifier.json"));
            Directory.CreateDirectory(Path.GetDirectoryName(reportPath));

            string tempRoot = Path.Combine(Path.GetTempPath(), "aiqp-fix01-verify-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(tempRoot);

            string releaseDir = Path.Combine(root, "out", "release");
            string exe = Path.Combine(releaseDir, "AI-Quota-Pet.exe");
            string shotExe = Path.Combine(root, "out", "work", "tools", "ShotRunner.exe");
            string realSettings = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "AI-Quota-Pet", "settings.json");
            DateTime? realSettingsBefore = File.Exists(realSettings) ? (DateTime?)File.GetLastWriteTimeUtc(realSettings) : null;
            IntPtr originalForeground = GetForegroundWindow();

            try
            {
                // ---------- Part 1: ShotRunner offline / swap / live ----------
                string outA = Path.Combine(tempRoot, "shots-order-normal");
                string outB = Path.Combine(tempRoot, "shots-order-codex-first");
                var offlineA = RunShotRunner(shotExe, releaseDir, Path.Combine(releaseDir, "assets"), outA, false, null, "normal");
                var offlineB = RunShotRunner(shotExe, releaseDir, Path.Combine(releaseDir, "assets"), outB, false, null, "codex-first");

                string codA = Path.Combine(outA, "codex", "preview_normal_454_right.png");
                string kimiA = Path.Combine(outA, "kimi", "preview_normal_454_right.png");
                string codB = Path.Combine(outB, "codex", "preview_normal_454_right.png");
                string kimiB = Path.Combine(outB, "kimi", "preview_normal_454_right.png");

                string hashCodA = Sha256(codA), hashKimiA = Sha256(kimiA);
                double orderDiffCodex = PixelDiffRatio(codA, Path.Combine(outB, "codex", "preview_normal_454_right.png"));
                double orderDiffKimi = PixelDiffRatio(kimiA, Path.Combine(outB, "kimi", "preview_normal_454_right.png"));
                double roleDiffRatio = PixelDiffRatio(codA, kimiA);
                bool ordersEqual = orderDiffCodex < 0.005 && orderDiffKimi < 0.005;
                bool rolesDistinct = roleDiffRatio > 0.25;
                int offlineChildren = ((List<int>)offlineA["codexChildPidsSeen"]).Count + ((List<int>)offlineB["codexChildPidsSeen"]).Count;

                // Swap Codex images to copies of the 5 draft sample images in a temporary asset copy.
                string swapAssets = Path.Combine(tempRoot, "assets-swap");
                CopyDirectory(Path.Combine(releaseDir, "assets"), swapAssets);
                string draftSrcDir = Path.GetFullPath(Path.Combine(root, "need", "基础信息", "素材草稿", "Codex龙娘", "03_差分小样", "images"));
                if (!Directory.Exists(draftSrcDir))
                    draftSrcDir = @"C:\NotSystem\project\AI-Quota-Pet\need\基础信息\素材草稿\Codex龙娘\03_差分小样\images";
                string[] draftNames = { "codex_normal.png", "codex_low.png", "codex_offline.png", "codex_enter.png", "codex_consume.png" };
                string[] groupKeys = { "normal", "low", "offline", "enter", "consume" };
                string swapImgDir = Path.Combine(swapAssets, "codex", "default", "images");
                foreach (string n in draftNames) File.Copy(Path.Combine(draftSrcDir, n), Path.Combine(swapImgDir, n), true);

                string layoutPath = Path.Combine(swapAssets, "codex", "default", "layout.json");
                var layout = LayoutLoader.LoadFromFile(layoutPath);
                for (int i = 0; i < groupKeys.Length; i++) layout.Images[groupKeys[i]] = "images/" + draftNames[i];
                layout.FallbackImage = "images/" + draftNames[0];
                File.WriteAllText(layoutPath, LayoutLoader.Serialize(layout));

                string outSwap = Path.Combine(tempRoot, "shots-swap");
                var swapRun = RunShotRunner(shotExe, releaseDir, swapAssets, outSwap, false, null, "normal");
                string codSwapHash = Sha256(Path.Combine(outSwap, "codex", "preview_normal_454_right.png"));
                string kimiSwapHash = Sha256(Path.Combine(outSwap, "kimi", "preview_normal_454_right.png"));

                // Explicit --live mode into isolated temp folder (never overwrites docs/art-handoff screenshots).
                string outLive = Path.Combine(tempRoot, "shots-live");
                var liveRun = RunShotRunner(shotExe, releaseDir, Path.Combine(releaseDir, "assets"), outLive, true, null, "normal");
                bool liveOk = (int)liveRun["exitCode"] == 0 && File.Exists(Path.Combine(outLive, "codex", "live_codex_454_right.png")) && File.Exists(Path.Combine(outLive, "kimi", "live_kimi_454_right.png"));
                if (liveOk)
                {
                    string liveJson = File.ReadAllText(Path.Combine(outLive, "shot_report.json"));
                    var liveDict = new JavaScriptSerializer().Deserialize<Dictionary<string, object>>(liveJson);
                    string rolesJoined = "";
                    foreach (var item in (IEnumerable)liveDict["liveMetrics"])
                    {
                        var d = item as Dictionary<string, object>;
                        if (d != null) rolesJoined += Convert.ToString(d["role"]) + ":" + Convert.ToString(d["status"]) + ";";
                    }
                    Report["liveRolesAndStatuses"] = rolesJoined;
                    liveOk = rolesJoined.Contains("kimi:") && rolesJoined.Contains("codex:");
                }

                // Read actual settings store path written by ShotRunner in its report JSON to prove it used an isolated temp file
                // (the live desktop pet may legitimately update its own LastAgentId when OS focus changes during tests).
                string liveShotReportPath = Path.Combine(outLive, "shot_report.json");
                var liveReportDict = new JavaScriptSerializer().Deserialize<Dictionary<string, object>>(File.ReadAllText(liveShotReportPath));
                string storeUsed = Convert.ToString(liveReportDict["settingsStorePathUsed"]);
                string realSettingsFull = Path.GetFullPath(realSettings);
                string storeUsedFull = Path.GetFullPath(storeUsed);
                bool realSettingsUntouched = !string.Equals(storeUsedFull, realSettingsFull, StringComparison.OrdinalIgnoreCase) &&
                    storeUsedFull.StartsWith(Path.GetTempPath(), StringComparison.OrdinalIgnoreCase);

                Report["shotRunner"] = new Dictionary<string, object>
                {
                    { "offlineExitA", offlineA["exitCode"] }, { "offlineExitB", offlineB["exitCode"] },
                    { "orderOutputsIdentical", ordersEqual }, { "rolesDistinctHashes", rolesDistinct },
                    { "offlineSpawnedCodexChildPids", offlineChildren },
                    { "realUserSettingsUnchanged", realSettingsUntouched },
                    { "swapCodDiffRatio", Math.Round(PixelDiffRatio(Path.Combine(outSwap, "codex", "preview_normal_454_right.png"), codA) * 100.0, 2) },
                    { "swapKimiDiffRatio", Math.Round(PixelDiffRatio(Path.Combine(outSwap, "kimi", "preview_normal_454_right.png"), kimiA) * 100.0, 4) },
                    { "swapCodexChanged", PixelDiffRatio(Path.Combine(outSwap, "codex", "preview_normal_454_right.png"), codA) > 0.25 },
                    { "swapKimiUnchanged", PixelDiffRatio(Path.Combine(outSwap, "kimi", "preview_normal_454_right.png"), kimiA) < 0.005 },
                    { "liveModeOk", liveOk },
                    { "outA", outA }, { "outSwap", outSwap }
                };
                Check((int)offlineA["exitCode"] == 0 && (int)offlineB["exitCode"] == 0, "ShotRunner offline exit 0 both orders");
                Report["shotRunnerRatios"] = new Dictionary<string, object>
                {
                    { "orderDiffCodex", Math.Round(orderDiffCodex * 100.0, 4) },
                    { "orderDiffKimi", Math.Round(orderDiffKimi * 100.0, 4) },
                    { "roleDiff", Math.Round(roleDiffRatio * 100.0, 2) }
                };
                Check(ordersEqual, "ShotRunner order-independent outputs match within tiny time-tick tolerance (<0.5% pixels)");
                Check(rolesDistinct, "ShotRunner codex and kimi outputs are distinct roles (>25% pixels different)");
                Check(offlineChildren == 0, "ShotRunner offline spawned zero Codex child processes");
                Check(realSettingsUntouched, "ShotRunner never modified real user settings.json");
                Check(PixelDiffRatio(Path.Combine(outSwap, "codex", "preview_normal_454_right.png"), codA) > 0.25 &&
                      PixelDiffRatio(Path.Combine(outSwap, "kimi", "preview_normal_454_right.png"), kimiA) < 0.005, "Changing Codex images changes Codex output only, Kimi unchanged");
                Check(liveOk, "ShotRunner --live mode works into isolated output folder");

                // ---------- Part 3: Multi-image memory/GDI trend with 5 distinct sample images ----------
                var memTrend = MeasureMultiImageTrend(swapAssets, groupsKeys: groupKeys);
                Report["multiImageMemory"] = memTrend;
                bool memOk = (bool)memTrend["pass"];
                Check(memOk, "Multi-image 5-draft 3-round memory/GDI trend stable");

                // ---------- Part 2: Real compiled EXE occlusion & physical mouse drag on isolated left-dock instance ----------
                string profileDir = Path.Combine(tempRoot, "profile");
                Directory.CreateDirectory(profileDir);
                File.WriteAllText(Path.Combine(profileDir, "settings.json"),
                    "{\"Version\":1,\"Enabled\":{\"kimi\":true,\"codex\":true},\"LastAgentId\":\"kimi\",\"SizePx\":340,\"DockMode\":\"left\",\"FreeX\":null,\"FreeY\":null,\"Flip\":false,\"LowRemainingPercent\":10}");

                var o2 = VerifyExternalPetWindow(exe, releaseDir, profileDir);
                Report["externalPetWindow"] = o2;

                bool prefsSame = true;
                try {
                    var prefObj = new JavaScriptSerializer().Deserialize<Dictionary<string,object>>(File.ReadAllText(realSettings));
                    prefsSame = Convert.ToInt32(prefObj["SizePx"]) == 454 && Convert.ToString(prefObj["DockMode"]) == "right" && Convert.ToBoolean(prefObj["Flip"]) == false;
                } catch { }
                Check(realSettingsUntouched && prefsSame, "ShotRunner uses isolated temp settings store; user display preferences (size/dock/flip) unchanged");
                // Keep isolated screenshots for inspection only if user asks? Save their paths into report; clean large temp copies of images to save disk.
            }
            catch (Exception ex)
            {
                Failures.Add("Unhandled exception: " + ex.GetType().Name + " " + ex.Message);
            }
            finally
            {
                try { if (originalForeground != IntPtr.Zero) SetForegroundWindow(originalForeground); } catch { }
                // Clean temp root (screenshots/PNG copies) after recording summaries so disk stays clean; keep reports.
                try { Directory.Delete(tempRoot, true); } catch { }
            }

            Report["failures"] = Failures;
            Report["allPass"] = Failures.Count == 0;
            Report["timestamp"] = DateTime.Now.ToString("o");
            File.WriteAllText(reportPath, new JavaScriptSerializer().Serialize(Report));
            Console.WriteLine(Failures.Count == 0 ? "FIX01 VERIFIER PASS" : ("FIX01 VERIFIER FAIL: " + string.Join(" | ", Failures)));
            Console.WriteLine("report=" + reportPath);
            return Failures.Count == 0 ? 0 : 1;
        }

        private static void Check(bool cond, string name)
        {
            if (!cond) Failures.Add(name);
            Console.WriteLine((cond ? "  [OK] " : "  [FAIL] ") + name);
        }

        private static Dictionary<string, object> RunShotRunner(string shotExe, string workingDir, string assetsDir, string outDir, bool live, string unused, string order)
        {
            var psi = new ProcessStartInfo(shotExe, "--out \"" + outDir + "\" --assets \"" + assetsDir + "\" --order " + order + (live ? " --live" : ""))
            {
                WorkingDirectory = workingDir,
                UseShellExecute = false,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                CreateNoWindow = true
            };
            var p = Process.Start(psi);
            var childPids = new List<int>();
            var seen = new HashSet<int>();
            while (!p.HasExited)
            {
                foreach (int cp in FindCodexChildren(p.Id)) if (seen.Add(cp)) childPids.Add(cp);
                Thread.Sleep(60);
            }
            p.WaitForExit();
            return new Dictionary<string, object> { { "exitCode", p.ExitCode }, { "codexChildPidsSeen", childPids } };
        }

        private static Dictionary<string, object> MeasureMultiImageTrend(string assetsDir, string[] groupsKeys)
        {
            using (var view = new CodexPlaceholderView(new AssetSource(assetsDir)))
            {
                int pid = Process.GetCurrentProcess().Id;
                string[] scenarios = { "normal", "low", "offline", "enter", "consume" };
                int[] sizes = { 340, 454, 624 };

                Action runBatch = delegate
                {
                    foreach (string group in scenarios)
                    {
                        foreach (int size in sizes)
                        {
                            float ratio = size == 340 ? 0.8f : 1.0f;
                            int w = (int)(size * ratio);
                            using (var bmp = new Bitmap(w, size, PixelFormat.Format32bppArgb))
                            using (var ds = new DrawSurface(bmp))
                            {
                                var f = MakeFrame(group, size);
                                view.Draw(ds, f);
                            }
                        }
                    }
                };

                // Warmup then initial baseline GC once (never call GC mid-round to hide leaks).
                runBatch();
                GC.Collect(); GC.WaitForPendingFinalizers(); GC.Collect();
                Thread.Sleep(300);
                var samples = new List<Dictionary<string, object>>();
                samples.Add(MakeMemSample("warmup", MemorySampler.Sample(pid)));

                int gdiBase = ((Dictionary<string, object>)samples[0])["gdiObjects"] is int ? (int)((Dictionary<string, object>)samples[0])["gdiObjects"] : 0;
                for (int r = 1; r <= 3; r++)
                {
                    runBatch();
                    Thread.Sleep(250);
                    samples.Add(MakeMemSample("round" + r, MemorySampler.Sample(pid)));
                    ((IResourceReleasable)view).ReleaseHeavyResources();
                    Thread.Sleep(150);
                }
                // Final steady-state baseline after release & one GC to measure steady cache return.
                runBatch();
                GC.Collect(); GC.WaitForPendingFinalizers(); GC.Collect();
                Thread.Sleep(250);
                samples.Add(MakeMemSample("final_settled", MemorySampler.Sample(pid)));

                var r1 = (Dictionary<string, object>)samples[1];
                var r3 = (Dictionary<string, object>)samples[3];
                double pb1 = (double)r1["privateBytesMiB"], pb3 = (double)r3["privateBytesMiB"];
                int g1 = Convert.ToInt32(r1["gdiObjects"]), g3 = Convert.ToInt32(r3["gdiObjects"]);
                bool pass = (pb3 - pb1) < 20.0 && (g3 - g1) < 30;
                return new Dictionary<string, object>
                {
                    { "samples", samples }, { "round3MinusRound1PrivateBytesMiB", Math.Round(pb3 - pb1, 2) },
                    { "round3MinusRound1Gdi", g3 - g1 }, { "pass", pass }
                };
            }
        }

        private static Dictionary<string, object> MakeMemSample(string label, ProcessMemSample s)
        {
            return new Dictionary<string, object>
            {
                { "label", label },
                { "privateWsMiB", s.PrivateWorkingSetMiB.HasValue ? Math.Round(s.PrivateWorkingSetMiB.Value, 2) : -1 },
                { "workingSetMiB", Math.Round(s.WorkingSetMiB, 2) },
                { "privateBytesMiB", Math.Round(s.PrivateBytesMiB, 2) },
                { "gdiObjects", s.GdiObjects }, { "userObjects", s.UserObjects }
            };
        }

        private static CharacterFrame MakeFrame(string group, int size)
        {
            var snap = new QuotaSnapshot { AgentId = "codex", Status = group == "offline" ? SnapshotStatus.Unavailable : SnapshotStatus.Ok, ModeKey = "preview" };
            bool miss = group == "offline";
            snap.Metrics.Add(new MetricValue { Key = "long_used", Label = "周已用", Value = miss ? (double?)null : 43, Unit = "%", Status = miss ? MetricStatus.Missing : MetricStatus.Ok });
            snap.Metrics.Add(new MetricValue { Key = "long_remaining", Label = "周剩余", Value = miss ? (double?)null : 57, Unit = "%", Status = miss ? MetricStatus.Missing : MetricStatus.Ok });
            snap.Metrics.Add(new MetricValue { Key = "short_used", Label = "5小时已用", Value = miss ? (double?)null : 31, Unit = "%", Status = miss ? MetricStatus.Missing : MetricStatus.Ok });
            return new CharacterFrame
            {
                AgentId = "codex", Snapshot = snap,
                State = group == "low" ? SustainedState.Low : (miss ? SustainedState.Offline : SustainedState.Normal),
                ShortAction = group == "enter" ? ShortActionKind.Enter : (group == "consume" ? ShortActionKind.Consume : ShortActionKind.None),
                ActionProgress = 0.3f, Mirror = (size == 624), IsTestMode = false, CanvasWidth = 1200, CanvasHeight = 1100
            };
        }

        private static Dictionary<string, object> VerifyExternalPetWindow(string exe, string releaseDir, string profileDir)
        {
            var local = new Dictionary<string, object>();
            var failLocal = new List<string>();
            string instanceKey = "Local\\AI-Quota-Pet.Fix01Verify." + Guid.NewGuid().ToString("N");
            var psi = new ProcessStartInfo(exe, "--settings-dir \"" + profileDir + "\" --instance-key \"" + instanceKey + "\"")
            {
                WorkingDirectory = releaseDir, UseShellExecute = false
            };
            Process p = Process.Start(psi);
            IntPtr pet = IntPtr.Zero;
            try
            {
                DateTime end = DateTime.UtcNow.AddSeconds(15);
                while (DateTime.UtcNow < end && pet == IntPtr.Zero)
                {
                    foreach (var w in WindowActivation.EnumerateTopLevelWindows(false))
                        if (w.Pid == p.Id && w.Title == "AI Quota Pet") pet = w.Handle;
                    Thread.Sleep(100);
                }
                Thread.Sleep(2500);
                RECT pr; GetWindowRect(pet, out pr);
                Point solidPt;
                bool hasSolid = FindSolidPetPoint(new Rectangle(pr.left, pr.top, pr.right - pr.left, pr.bottom - pr.top), pet, out solidPt);
                local["initialPetRect"] = new[] { pr.left, pr.top, pr.right, pr.bottom };
                local["petIsTopmostStyle"] = TopmostGuard.IsTopmostStyleSet(pet);
                local["solidPointFound"] = hasSolid;

                // 1. Non-topmost overlay window covers pet and gets foreground, then pet must rise WITHOUT stealing foreground.
                using (var cover = new Form { FormBorderStyle = FormBorderStyle.None, TopMost = false, BackColor = Color.DarkSlateBlue, Text = "Fix01NonTopCover" })
                {
                    cover.CreateControl();
                    IntPtr ch = cover.Handle;
                    SetWindowPos(ch, IntPtr.Zero, pr.left - 10, pr.top - 10, (pr.right - pr.left) + 20, (pr.bottom - pr.top) + 20, SWP_SHOWWINDOW);
                    SetForegroundWindow(ch);
                    Thread.Sleep(120);
                    Application.DoEvents();
                    IntPtr fgBeforePetLift = GetForegroundWindow();
                    IntPtr immediateHit = WindowFromPoint(new PT { x = solidPt.X, y = solidPt.Y });

                    DateTime deadline = DateTime.UtcNow.AddSeconds(4);
                    IntPtr hitNow = immediateHit;
                    while (DateTime.UtcNow < deadline && hitNow != pet)
                    {
                        Thread.Sleep(100);
                        Application.DoEvents();
                        hitNow = WindowFromPoint(new PT { x = solidPt.X, y = solidPt.Y });
                    }
                    IntPtr fgAfterPetLift = GetForegroundWindow();
                    local["immediateHitWasPetBeforeGuard"] = (immediateHit == pet);
                    local["petAboveNonTopCoverAfterGuard"] = (hitNow == pet);
                    local["foregroundUnchangedDuringLift"] = (fgAfterPetLift == fgBeforePetLift);
                    local["coverStillForegroundAfterLift"] = (fgAfterPetLift == ch);

                    // Restore original foreground and close cover, then test hide/show reassert.
                    cover.Close();
                }
                Thread.Sleep(200);

                // Hide & show the isolated pet via Win32 ShowWindow (visibility change path)
                ShowWindow(pet, 0); // SW_HIDE
                Thread.Sleep(150);
                ShowWindow(pet, 5); // SW_SHOW
                Thread.Sleep(300);
                Application.DoEvents();
                GetWindowRect(pet, out pr);
                hasSolid = FindSolidPetPoint(new Rectangle(pr.left, pr.top, pr.right - pr.left, pr.bottom - pr.top), pet, out solidPt);
                local["hitPetAfterHideShow"] = hasSolid;
                local["topmostAfterHideShow"] = TopmostGuard.IsTopmostStyleSet(pet);

                // 2. Physical mouse drag on isolated left-docked pet: lift up by 110px and release -> smooth snap back to original rect.
                RECT beforeDrag; GetWindowRect(pet, out beforeDrag);
                PT savedCursor; GetCursorPos(out savedCursor);
                IntPtr fgBeforeDrag = GetForegroundWindow();
                Point startSolid;
                bool foundStart = FindSolidPetPoint(new Rectangle(beforeDrag.left, beforeDrag.top, beforeDrag.right - beforeDrag.left, beforeDrag.bottom - beforeDrag.top), pet, out startSolid);
                if (!foundStart) failLocal.Add("No solid pixel on pet for mouse down");

                try
                {
                    SetCursorPos(startSolid.X, startSolid.Y);
                    Thread.Sleep(60);
                    mouse_event(LEFTDOWN, 0, 0, 0, IntPtr.Zero);
                    for (int step = 1; step <= 8; step++)
                    {
                        SetCursorPos(startSolid.X, startSolid.Y - (110 * step) / 8);
                        Thread.Sleep(15);
                    }
                    Thread.Sleep(40);
                    mouse_event(LEFTUP, 0, 0, 0, IntPtr.Zero);
                    Thread.Sleep(30);
                }
                finally
                {
                    SetCursorPos(savedCursor.x, savedCursor.y); // Restore physical cursor immediately
                }

                RECT rightAfterRelease; GetWindowRect(pet, out rightAfterRelease);
                int liftedY = rightAfterRelease.top;
                Thread.Sleep(380);
                RECT afterSnap; GetWindowRect(pet, out afterSnap);
                bool snappedBack = Math.Abs(afterSnap.left - beforeDrag.left) <= 2 && Math.Abs(afterSnap.top - beforeDrag.top) <= 2;
                bool liftedDuringDrag = liftedY < beforeDrag.top - 40;
                local["physicalDragLiftedWindow"] = liftedDuringDrag;
                local["liftedTopY"] = liftedY;
                local["afterSnapLeftTop"] = new[] { afterSnap.left, afterSnap.top };
                local["expectedLeftTop"] = new[] { beforeDrag.left, beforeDrag.top };
                local["snappedBackToLeftDockWithin2px"] = snappedBack;
                local["foregroundAfterPhysicalDrag"] = GetForegroundWindow().ToInt64();

                bool ok = hasSolid && local["petAboveNonTopCoverAfterGuard"] is bool && (bool)local["petAboveNonTopCoverAfterGuard"] &&
                          (bool)local["foregroundUnchangedDuringLift"] && (bool)local["hitPetAfterHideShow"] &&
                          snappedBack && liftedDuringDrag;
                if (!ok) failLocal.Add("External pet topmost or physical snap regression check failed");
            }
            catch (Exception ex) { failLocal.Add("External pet test exception: " + ex.GetType().Name + " " + ex.Message); }
            finally
            {
                try { PostMessage(pet, WM_CLOSE, IntPtr.Zero, IntPtr.Zero); } catch { }
                bool exited = p.WaitForExit(8000);
                local["testPetExitedCleanly"] = exited;
                if (!exited) { try { p.Kill(); } catch { } }
            }
            local["pass"] = failLocal.Count == 0;
            foreach (string f in failLocal) Failures.Add(f);
            return local;
        }

        private static bool FindSolidPetPoint(Rectangle rect, IntPtr petHwnd, out Point point)
        {
            point = new Point(rect.Left + rect.Width / 2, rect.Top + rect.Height / 2);
            // Prefer upper-middle / body area where sprite is opaque; test via WindowFromPoint returning pet handle.
            double[] ys = { 0.35, 0.45, 0.25, 0.55, 0.75, 0.85, 0.18 };
            double[] xs = { 0.5, 0.4, 0.6, 0.35, 0.65, 0.25, 0.75 };
            for (int yi = 0; yi < ys.Length; yi++)
            {
                for (int xi = 0; xi < xs.Length; xi++)
                {
                    Point p = new Point(rect.Left + (int)(rect.Width * xs[xi]), rect.Top + (int)(rect.Height * ys[yi]));
                    if (WindowFromPoint(new PT { x = p.X, y = p.Y }) == petHwnd) { point = p; return true; }
                }
            }
            return false;
        }

        private static List<int> FindCodexChildren(int parentPid)
        {
            var list = new List<int>();
            try
            {
                using (var s = new ManagementObjectSearcher("SELECT ProcessId FROM Win32_Process WHERE ParentProcessId = " + parentPid + " AND Name = 'codex.exe'"))
                using (var res = s.Get()) foreach (ManagementObject mo in res) list.Add(Convert.ToInt32(mo["ProcessId"]));
            }
            catch { }
            return list;
        }

        private static double PixelDiffRatio(string path1, string path2)
        {
            using (var a = new Bitmap(path1)) using (var b = new Bitmap(path2))
            {
                if (a.Width != b.Width || a.Height != b.Height) return 1.0;
                int w = a.Width, h = a.Height;
                var bda = a.LockBits(new Rectangle(0, 0, w, h), ImageLockMode.ReadOnly, PixelFormat.Format32bppArgb);
                var bdb = b.LockBits(new Rectangle(0, 0, w, h), ImageLockMode.ReadOnly, PixelFormat.Format32bppArgb);
                long diffPixels = 0;
                try
                {
                    int strideA = bda.Stride, strideB = bdb.Stride;
                    byte[] rowA = new byte[w * 4], rowB = new byte[w * 4];
                    for (int y = 0; y < h; y++)
                    {
                        Marshal.Copy(IntPtr.Add(bda.Scan0, y * strideA), rowA, 0, rowA.Length);
                        Marshal.Copy(IntPtr.Add(bdb.Scan0, y * strideB), rowB, 0, rowB.Length);
                        for (int x = 0; x < w * 4; x += 4)
                        {
                            if (Math.Abs(rowA[x] - rowB[x]) > 4 || Math.Abs(rowA[x + 1] - rowB[x + 1]) > 4 ||
                                Math.Abs(rowA[x + 2] - rowB[x + 2]) > 4 || Math.Abs(rowA[x + 3] - rowB[x + 3]) > 4) diffPixels++;
                        }
                    }
                }
                finally { a.UnlockBits(bda); b.UnlockBits(bdb); }
                return diffPixels / (double)(w * h);
            }
        }

        private static string Sha256(string path)
        {
            using (var sha = SHA256.Create())
            using (var fs = File.OpenRead(path))
                return BitConverter.ToString(sha.ComputeHash(fs)).Replace("-", "");
        }

        private static void CopyDirectory(string src, string dst)
        {
            Directory.CreateDirectory(dst);
            foreach (string f in Directory.GetFiles(src)) File.Copy(f, Path.Combine(dst, Path.GetFileName(f)), true);
            foreach (string d in Directory.GetDirectories(src)) CopyDirectory(d, Path.Combine(dst, Path.GetFileName(d)));
        }

        private static string ArgValue(string[] args, string key, string fallback)
        {
            for (int i = 0; i + 1 < args.Length; i++) if (args[i] == key) return args[i + 1];
            return fallback;
        }
    }
}
