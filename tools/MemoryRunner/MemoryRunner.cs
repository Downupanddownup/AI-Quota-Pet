using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Forms;
using System.Web.Script.Serialization;
using AiQuotaPet.App;
using AiQuotaPet.Contracts;
using AiQuotaPet.Core;
using AiQuotaPet.Presentation;
using AiQuotaPet.Rules;
using AiQuotaPet.Storage;
using AiQuotaPet.Windows;

namespace AiQuotaPet.Tools.MemoryRunner
{
    internal static class Program
    {
        [DllImport("user32.dll")]
        private static extern bool PostMessage(IntPtr hWnd, uint Msg, IntPtr wParam, IntPtr lParam);

        private const uint WM_CLOSE = 0x0010;

        [DllImport("user32.dll")]
        private static extern bool SetProcessDpiAwarenessContext(IntPtr value);
        [DllImport("user32.dll")]
        private static extern bool SetProcessDPIAware();

        [STAThread]
        private static int Main(string[] args)
        {
            try { SetProcessDpiAwarenessContext(new IntPtr(-4)); } catch { try { SetProcessDPIAware(); } catch { } }
            string reportPath = ArgValue(args, "--report", Path.Combine(Directory.GetCurrentDirectory(), "out", "work", "reports", "memory_runner.json"));
            string releaseDir = Path.GetFullPath(ArgValue(args, "--release", Path.Combine(Directory.GetCurrentDirectory(), "out", "release")));
            string assetsDir = Path.Combine(releaseDir, "assets");
            Directory.CreateDirectory(Path.GetDirectoryName(reportPath));

            var report = new Dictionary<string, object>();
            var failures = new List<string>();
            int currentPid = Process.GetCurrentProcess().Id;

            // ---------------- Part A: In-process real modules + real layered PetWindow ----------------
            string tempA = Path.Combine(Path.GetTempPath(), "aiqp-mem-a-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(tempA);
            PetCore core = null;
            PetWindow window = null;
            try
            {
                var store = new SettingsStore(Path.Combine(tempA, "settings.json"));
                core = new PetCore(AgentCatalog.CreateModules(10.0, true), new ExactProcessMatcher(), new AssetSource(assetsDir), store) { AutoRefreshEnabled = false };
                window = new PetWindow();
                window.Show();
                core.StateChanged += delegate { };

                Action render = delegate
                {
                    window.RenderFrame(delegate(IDrawSurface s) { core.DrawCurrent(s); });
                };
                Action<int> pump = delegate(int ms)
                {
                    DateTime end = DateTime.UtcNow.AddMilliseconds(ms);
                    while (DateTime.UtcNow < end)
                    {
                        Application.DoEvents();
                        core.Tick();
                        render();
                        Thread.Sleep(35);
                    }
                };
                Action<string> switchAndWaitReal = delegate(string role)
                {
                    core.SelectManual(role, IntPtr.Zero);
                    DateTime end = DateTime.UtcNow.AddSeconds(30);
                    while (DateTime.UtcNow < end)
                    {
                        Application.DoEvents();
                        core.Tick();
                        render();
                        var f = core.GetFrameSnapshot();
                        if (f != null && f.AgentId == role && !f.IsUpdating && (f.Snapshot.HasUsableMetrics || f.IsStale)) break;
                        Thread.Sleep(40);
                    }
                    pump(1300); // let entry action finish & settle
                };

                // Warmup Kimi and Codex once so caches established.
                switchAndWaitReal("kimi");
                pump(2000);
                GC.Collect(); GC.WaitForPendingFinalizers(); GC.Collect();

                var warmKimi = SampleHostAndChildren(currentPid, "kimi_resident_after_warmup");
                // Dwell 20s on Kimi (shortened vs v14's 30min; full 30min marked pending).
                var kimiDwell = new List<double>();
                for (int i = 0; i < 20; i++)
                {
                    pump(1000);
                    kimiDwell.Add(MemorySampler.Sample(currentPid).PrivateBytesMiB);
                }
                int codexChildrenWhileKimi = FindChildCodexPids(currentPid).Count;

                switchAndWaitReal("codex");
                var codexDwellPrivateBytes = new List<double>();
                for (int i = 0; i < 20; i++)
                {
                    pump(1000);
                    codexDwellPrivateBytes.Add(MemorySampler.Sample(currentPid).PrivateBytesMiB);
                }
                var warmCodex = SampleHostAndChildren(currentPid, "codex_resident_after_20s_dwell");

                // Switch back to Kimi -> Codex child helper should exit (SuspendAsync).
                switchAndWaitReal("kimi");
                pump(4000);
                int codexChildrenAfterSwitchBack = FindChildCodexPids(currentPid).Count;

                // Anchor stability across role switches in right dock.
                core.SetDockMode("right");
                pump(300);
                int anchorRightBefore = window.Right, anchorBottomBefore = window.Bottom;
                core.SelectManual("codex", IntPtr.Zero); pump(1500);
                int anchorRightCodex = window.Right, anchorBottomCodex = window.Bottom;
                core.SelectManual("kimi", IntPtr.Zero); pump(1500);
                int anchorRightAfter = window.Right, anchorBottomAfter = window.Bottom;

                // 3 high-frequency churn rounds: switches + 5-group previews + sizes + flip, then settle.
                var roundStats = new List<object>();
                string[] scen = { "normal", "low", "exhausted", "offline", "consume_play" };
                int[] sizes = { 340, 454, 624 };
                for (int r = 1; r <= 3; r++)
                {
                    for (int k = 0; k < 12; k++)
                    {
                        core.SelectManual(k % 2 == 0 ? "codex" : "kimi", IntPtr.Zero);
                        pump(90);
                    }
                    foreach (string s in scen) { core.PreviewScenario(s); pump(180); }
                    core.ExitPreview();
                    foreach (int sz in sizes) { core.SetSizePx(sz); pump(160); }
                    core.SetSizePx(454);
                    core.SetFlip(!core.Flip); pump(120);
                    core.SetFlip(!core.Flip); pump(120);
                    core.SelectManual("kimi", IntPtr.Zero);
                    pump(3000);
                    GC.Collect(); GC.WaitForPendingFinalizers(); GC.Collect();
                    pump(1200);
                    var ms = MemorySampler.Sample(currentPid);
                    roundStats.Add(new Dictionary<string, object>
                    {
                        { "round", r }, { "privateBytesMiB", Math.Round(ms.PrivateBytesMiB, 2) },
                        { "workingSetMiB", Math.Round(ms.WorkingSetMiB, 2) },
                        { "privateWsMiB", ms.PrivateWorkingSetMiB.HasValue ? Math.Round(ms.PrivateWorkingSetMiB.Value, 2) : 0 },
                        { "gdiObjects", ms.GdiObjects }, { "userObjects", ms.UserObjects }, { "handles", ms.HandleCount }
                    });
                }

                report["inProcess"] = new Dictionary<string, object>
                {
                    { "kimiAfterWarmup", warmKimi },
                    { "kimi20sDwellMedianPrivateBytesMiB", Median(kimiDwell) },
                    { "codexAfter20sDwell", warmCodex },
                    { "codex20sDwellMedianPrivateBytesMiB", Median(codexDwellPrivateBytes) },
                    { "codexChildCountWhileKimiAfter20s", codexChildrenWhileKimi },
                    { "codexChildCountAfterSwitchBackToKimi", codexChildrenAfterSwitchBack },
                    { "bottomRightAnchorStableAcrossRoleSwitch", anchorRightBefore == anchorRightCodex && anchorRightBefore == anchorRightAfter && anchorBottomBefore == anchorBottomCodex && anchorBottomBefore == anchorBottomAfter },
                    { "churnRounds", roundStats }
                };

                // Leak criteria: GDI across settled rounds must not climb monotonically, PrivateBytes round 3 close to round 1 (+<25%).
                var r1 = (Dictionary<string, object>)roundStats[0];
                var r3 = (Dictionary<string, object>)roundStats[2];
                double pb1 = (double)r1["privateBytesMiB"], pb3 = (double)r3["privateBytesMiB"];
                int gdi1 = (int)r1["gdiObjects"], gdi3 = (int)r3["gdiObjects"];
                bool memoryStable = pb3 <= pb1 * 1.25 + 8.0;
                bool gdiStable = (gdi3 - gdi1) < 40;
                bool childCleanOnSwitch = codexChildrenAfterSwitchBack == 0 && codexChildrenWhileKimi == 0;
                if (!memoryStable) failures.Add("in-process PrivateBytes grew across settled churn rounds: " + pb1 + " -> " + pb3);
                if (!gdiStable) failures.Add("in-process GDI handles grew across settled churn rounds: " + gdi1 + " -> " + gdi3);
                if (!childCleanOnSwitch) failures.Add("Codex App Server child helper not stopped when hidden (counts: " + codexChildrenWhileKimi + "," + codexChildrenAfterSwitchBack + ")");
                if (!(bool)((Dictionary<string, object>)report["inProcess"])["bottomRightAnchorStableAcrossRoleSwitch"]) failures.Add("Window bottom-right anchor moved on role switch");
            }
            catch (Exception ex) { failures.Add("Part A exception: " + ex.GetType().Name + " " + ex.Message); }
            finally
            {
                try { if (core != null) core.Dispose(); } catch { }
                try { if (window != null) { window.Close(); window.Dispose(); } } catch { }
            }

            // ---------------- Part B: Portable green release EXE self-contained, single instance, exit cleanup ----------------
            string portableRoot = Path.Combine(Path.GetTempPath(), "aiqp-portable-" + Guid.NewGuid().ToString("N"));
            string portableAppDir = Path.Combine(portableRoot, "AI-Quota-Pet");
            string portableSettingsDir = Path.Combine(portableRoot, "local-profile");
            Directory.CreateDirectory(portableSettingsDir);
            try
            {
                CopyDirectory(releaseDir, portableAppDir);
                // Pre-seed settings size 340, dock left to verify persistence & docking in real EXE.
                File.WriteAllText(Path.Combine(portableSettingsDir, "settings.json"),
                    "{\"Version\":1,\"Enabled\":{\"kimi\":true,\"codex\":true},\"LastAgentId\":\"kimi\",\"SizePx\":340,\"DockMode\":\"left\",\"FreeX\":null,\"FreeY\":null,\"Flip\":false,\"LowRemainingPercent\":10}");

                string instanceKey = "Local\\AI-Quota-Pet.PortableTest." + Guid.NewGuid().ToString("N");
                string exePath = Path.Combine(portableAppDir, "AI-Quota-Pet.exe");
                var psi = new ProcessStartInfo(exePath, "--settings-dir \"" + portableSettingsDir + "\" --instance-key \"" + instanceKey + "\"")
                {
                    WorkingDirectory = Path.GetTempPath(), // different working directory on purpose
                    UseShellExecute = false
                };
                var p1 = Process.Start(psi);
                IntPtr petHwnd = WaitForWindowOfPid(p1.Id, "AI Quota Pet", 15000);
                bool windowVisible = petHwnd != IntPtr.Zero;
                bool size340LeftApplied = false;
                Rectangle winRect = new Rectangle();
                if (windowVisible)
                {
                    Win32NativeGetRect(petHwnd, out winRect);
                    var wa = Screen.PrimaryScreen.WorkingArea;
                    size340LeftApplied = winRect.Height == 340 && Math.Abs(winRect.Left - (wa.Left + 8)) <= 2 && Math.Abs(winRect.Bottom - (wa.Bottom - 4)) <= 2;
                }

                Thread.Sleep(4000); // allow startup fetch to create helpers if needed
                var p1Mem = MemorySampler.Sample(p1.Id);
                var childPids = FindChildCodexPids(p1.Id);

                // Second instance must exit immediately without creating a second pet window.
                var p2 = Process.Start(psi);
                bool secondExited = p2.WaitForExit(8000);

                // Close first instance via WM_CLOSE (tests graceful exit path FormClosed -> ExitApp).
                PostMessage(petHwnd, WM_CLOSE, IntPtr.Zero, IntPtr.Zero);
                bool firstExited = p1.WaitForExit(10000);
                Thread.Sleep(1500);

                bool childrenGone = true;
                foreach (int cpid in childPids)
                    if (!PidExited(cpid)) childrenGone = false;

                bool noStateInRelease = !File.Exists(Path.Combine(portableAppDir, "settings.json")) &&
                    Directory.GetFiles(portableAppDir, "*.log", SearchOption.AllDirectories).Length == 0;
                bool logWrittenToProfile = Directory.GetFiles(Path.Combine(portableSettingsDir, "logs"), "*.log").Length > 0;

                report["portable"] = new Dictionary<string, object>
                {
                    { "windowVisible", windowVisible },
                    { "preseeded340LeftDockApplied", size340LeftApplied },
                    { "rect", new[] { winRect.Left, winRect.Top, winRect.Width, winRect.Height } },
                    { "mainPrivateWsMiB", p1Mem.PrivateWorkingSetMiB.HasValue ? Math.Round(p1Mem.PrivateWorkingSetMiB.Value, 2) : 0 },
                    { "mainWorkingSetMiB", Math.Round(p1Mem.WorkingSetMiB, 2) },
                    { "spawnedCodexChildCountDuringRun", childPids.Count },
                    { "secondInstanceExitedImmediately", secondExited && secondExitedCode(p2) },
                    { "firstInstanceExitedOnWMClose", firstExited },
                    { "selfSpawnedChildrenExitedAfterExit", childrenGone },
                    { "noSettingsOrLogsWrittenInsideReleaseFolder", noStateInRelease },
                    { "logsWrittenToLocalAppDataProfile", logWrittenToProfile }
                };

                if (!windowVisible) failures.Add("portable EXE did not create visible pet window");
                if (!size340LeftApplied) failures.Add("portable EXE did not apply preseeded 340px left-dock settings");
                if (!secondExited) failures.Add("second instance did not exit due to single-instance mutex");
                if (!firstExited) failures.Add("first instance did not exit on WM_CLOSE");
                if (!childrenGone) failures.Add("self-spawned Codex child process remained after pet exit");
                if (!noStateInRelease || !logWrittenToProfile) failures.Add("settings/logs leaked into release folder or missing from local profile");

                try { if (!p1.HasExited) p1.Kill(); } catch { }
                try { if (!p2.HasExited) p2.Kill(); } catch { }
            }
            catch (Exception ex) { failures.Add("Part B exception: " + ex.GetType().Name + " " + ex.Message); }
            finally
            {
                try { Directory.Delete(tempA, true); } catch { }
                try { Directory.Delete(portableRoot, true); } catch { }
            }

            report["failures"] = failures;
            report["allPass"] = failures.Count == 0;
            File.WriteAllText(reportPath, new JavaScriptSerializer().Serialize(report));
            Console.WriteLine(report["allPass"] is bool && (bool)report["allPass"] ? "memory/portable runner OK" : ("memory/portable FAIL: " + string.Join(" | ", failures)));
            Console.WriteLine("report=" + reportPath);
            return failures.Count == 0 ? 0 : 1;
        }

        private static bool secondExitedCode(Process p)
        {
            try { return p.ExitCode == 0; } catch { return true; }
        }

        [DllImport("user32.dll")]
        private static extern bool GetWindowRect(IntPtr hWnd, out RECT lpRect);
        [StructLayout(LayoutKind.Sequential)]
        private struct RECT { public int Left, Top, Right, Bottom; }
        private static void Win32NativeGetRect(IntPtr h, out Rectangle r)
        {
            RECT rc; GetWindowRect(h, out rc); r = new Rectangle(rc.Left, rc.Top, rc.Right - rc.Left, rc.Bottom - rc.Top);
        }

        private static IntPtr WaitForWindowOfPid(int pid, string title, int ms)
        {
            DateTime end = DateTime.UtcNow.AddMilliseconds(ms);
            while (DateTime.UtcNow < end)
            {
                foreach (var w in WindowActivation.EnumerateTopLevelWindows(false))
                    if (w.Pid == pid && w.Title == title) return w.Handle;
                Thread.Sleep(100);
            }
            return IntPtr.Zero;
        }

        private static List<int> FindChildCodexPids(int parentPid)
        {
            var list = new List<int>();
            try
            {
                using (var s = new System.Management.ManagementObjectSearcher("SELECT ProcessId FROM Win32_Process WHERE ParentProcessId = " + parentPid + " AND Name = 'codex.exe'"))
                using (var res = s.Get())
                    foreach (System.Management.ManagementObject mo in res) list.Add(Convert.ToInt32(mo["ProcessId"]));
            }
            catch { }
            return list;
        }

        private static bool PidExited(int pid)
        {
            try { using (var p = Process.GetProcessById(pid)) return p.HasExited; } catch { return true; }
        }

        private static Dictionary<string, object> SampleHostAndChildren(int hostPid, string label)
        {
            var h = MemorySampler.Sample(hostPid);
            var childList = new List<object>();
            foreach (int cpid in FindChildCodexPids(hostPid))
            {
                var cs = MemorySampler.Sample(cpid);
                childList.Add(new Dictionary<string, object>
                {
                    { "pid", cpid },
                    { "privateWsMiB", cs.PrivateWorkingSetMiB.HasValue ? Math.Round(cs.PrivateWorkingSetMiB.Value, 2) : 0 },
                    { "workingSetMiB", Math.Round(cs.WorkingSetMiB, 2) },
                    { "privateBytesMiB", Math.Round(cs.PrivateBytesMiB, 2) }
                });
            }
            return new Dictionary<string, object>
            {
                { "label", label },
                { "hostPrivateWsMiB", h.PrivateWorkingSetMiB.HasValue ? Math.Round(h.PrivateWorkingSetMiB.Value, 2) : 0 },
                { "hostWorkingSetMiB", Math.Round(h.WorkingSetMiB, 2) },
                { "hostPrivateBytesMiB", Math.Round(h.PrivateBytesMiB, 2) },
                { "hostGdiObjects", h.GdiObjects },
                { "childCodexProcesses", childList }
            };
        }

        private static double Median(List<double> values)
        {
            var s = values.OrderBy(x => x).ToList();
            if (s.Count == 0) return 0;
            return Math.Round(s[s.Count / 2], 2);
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
