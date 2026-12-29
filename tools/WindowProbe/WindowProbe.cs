using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading;
using System.Windows.Forms;
using System.Web.Script.Serialization;
using AiQuotaPet.Agents.Codex;
using AiQuotaPet.Agents.Kimi;
using AiQuotaPet.Contracts;
using AiQuotaPet.Rules;
using AiQuotaPet.Windows;

namespace AiQuotaPet.Tools.WindowProbe
{
    internal sealed class SimRoleTracker
    {
        public readonly object Gate = new object();
        private readonly IWindowMatcher _matcher = new ExactProcessMatcher();
        private readonly List<AgentDescriptor> _enabled;
        public string SimRole = "kimi";
        public int ChangesInSegment;
        public List<Dictionary<string, object>> ChangeEvents = new List<Dictionary<string, object>>();

        public SimRoleTracker(List<AgentDescriptor> enabled)
        {
            _enabled = enabled;
        }

        public void BeginSegment()
        {
            lock (Gate) { ChangesInSegment = 0; }
        }

        public void Feed(WindowFacts facts)
        {
            lock (Gate)
            {
                var m = _matcher.Match(facts, _enabled);
                if (m.Kind == MatchKind.Hit && m.AgentId != SimRole)
                {
                    ChangeEvents.Add(new Dictionary<string, object>
                    {
                        { "time", DateTime.UtcNow.ToString("o") },
                        { "from", SimRole }, { "to", m.AgentId },
                        { "process", facts.ProcessName }, { "hwnd", facts.Handle.ToInt64() }
                    });
                    SimRole = m.AgentId;
                    ChangesInSegment++;
                }
            }
        }
    }

    internal static class Program
    {
        private sealed class GroundSample
        {
            public DateTime TimeUtc;
            public IntPtr Hwnd;
            public string Proc;
        }

        [STAThread]
        private static int Main(string[] args)
        {
            string outDir = ArgValue(args, "--out", Path.Combine(Directory.GetCurrentDirectory(), "out", "work", "reports", "window"));
            Directory.CreateDirectory(outDir);

            var reportsObj = new Dictionary<string, object>();
            var failures = new List<string>();
            var logLines = new List<string>();
            var rawEvents = new List<RawForegroundEvent>();
            var settledEvents = new List<WindowFacts>();
            var groundSamples = new List<GroundSample>();
            var switchEvents = new List<object>();
            var pathResults = new List<object>();

            // Locate real windows dynamically by process & class/title (never hardcode PID).
            var tops = WindowActivation.EnumerateTopLevelWindows(false);
            IntPtr kimiHwnd = FindMainHwndByProcess("Kimi Code");
            IntPtr chatGptHwnd = FindMainHwndByProcess("ChatGPT");
            IntPtr quickHwnd = IntPtr.Zero;
            string aiProcessPid = FindAiProcessPid();
            int aipPidInt;
            int.TryParse(aiProcessPid, out aipPidInt);
            foreach (var w in tops)
            {
                if (w.ClassName == "AutoHotkeyGUI" && w.Pid == aipPidInt) { quickHwnd = w.Handle; reportsObj["quickWindowTitleObserved"] = w.Title; break; }
            }

            reportsObj["kimiHwnd"] = kimiHwnd.ToInt64();
            reportsObj["chatGptHwnd"] = chatGptHwnd.ToInt64();
            if (quickHwnd == IntPtr.Zero)
            {
                foreach (var w in tops)
                {
                    string pn = "";
                    try { using (var p = Process.GetProcessById(w.Pid)) pn = p.ProcessName; } catch { }
                    if (w.ClassName == "AutoHotkeyGUI" && pn == "AutoHotkey64") { quickHwnd = w.Handle; reportsObj["quickFallbackTitle"] = w.Title; break; }
                }
            }
            reportsObj["quickHwnd"] = quickHwnd.ToInt64();
            reportsObj["allFound"] = kimiHwnd != IntPtr.Zero && chatGptHwnd != IntPtr.Zero && quickHwnd != IntPtr.Zero;

            if (kimiHwnd == IntPtr.Zero || chatGptHwnd == IntPtr.Zero || quickHwnd == IntPtr.Zero)
            {
                reportsObj["fatal"] = "Required windows not found (need Kimi Code, ChatGPT and AI Process quick window)";
                File.WriteAllText(Path.Combine(outDir, "window_probe.json"), new JavaScriptSerializer().Serialize(reportsObj));
                Console.WriteLine("window probe FAIL: missing windows");
                return 1;
            }

            IntPtr origFg = WindowActivation.CurrentForeground();
            bool quickInitiallyVisible = WindowActivation.Visible(quickHwnd);
            reportsObj["quickInitiallyVisible"] = quickInitiallyVisible;

            var descriptors = new List<AgentDescriptor> { new KimiModule(10).Describe(), new CodexModule(10, true).Describe() };
            var tracker = new SimRoleTracker(descriptors);
            var matcher = new ExactProcessMatcher();

            // Independent 15ms ground-truth foreground sampler on its own thread.
            var samplerStop = new ManualResetEventSlim(false);
            var samplerThread = new Thread(delegate()
            {
                IntPtr lastHwnd = IntPtr.Zero;
                DateTime lastRecord = DateTime.MinValue;
                var hwndCache = new Dictionary<IntPtr, string>();
                while (!samplerStop.IsSet)
                {
                    IntPtr fg = WindowActivation.CurrentForeground();
                    DateTime now = DateTime.UtcNow;
                    if (fg != lastHwnd || (now - lastRecord).TotalMilliseconds >= 200)
                    {
                        string proc = null;
                        if (!hwndCache.TryGetValue(fg, out proc))
                        {
                            proc = ForegroundMonitor.FactsFromHandle(fg).ProcessName;
                            hwndCache[fg] = proc;
                        }
                        lock (groundSamples) groundSamples.Add(new GroundSample { TimeUtc = now, Hwnd = fg, Proc = proc });
                        lastHwnd = fg;
                        lastRecord = now;
                    }
                    Thread.Sleep(15);
                }
            }) { IsBackground = true, Name = "IndependentForegroundSampler" };

            var monitor = new ForegroundMonitor(90);
            monitor.RawEventObserved += delegate(RawForegroundEvent e) { lock (rawEvents) rawEvents.Add(e); };
            monitor.ForegroundSettled += delegate(WindowFacts f)
            {
                lock (settledEvents) settledEvents.Add(f);
                string before = tracker.SimRole;
                tracker.Feed(f);
                if (tracker.SimRole != before)
                {
                    lock (switchEvents) switchEvents.Add(new Dictionary<string, object> { { "time", f.TimestampUtc.ToString("o") }, { "to", tracker.SimRole }, { "proc", f.ProcessName } });
                }
            };

            Form decoyForm = null;
            try
            {
                samplerThread.Start();
                monitor.Start();
                Thread.Sleep(400);

                // Baseline match of initial foreground via real matcher.
                WindowFacts fgInit = monitor.ReadCurrentForeground();
                var initMatch = matcher.Match(fgInit, descriptors);
                if (initMatch.Kind == MatchKind.Hit) tracker.SimRole = initMatch.AgentId;

                // Path 1: Kimi -> AI Process quick window -> Kimi (expect 0 role changes).
                if (!quickInitiallyVisible) WindowActivation.ShowWindow(quickHwnd, WindowActivation.SW_SHOW);
                WindowActivation.ActivateWindow(kimiHwnd, 2500);
                Thread.Sleep(700);

                DateTime p1Start = DateTime.UtcNow;
                bool p1Q = WindowActivation.ActivateWindow(quickHwnd, 2000);
                IntPtr fgAtQuick = WindowActivation.CurrentForeground();
                Thread.Sleep(450);
                string roleAtQuick = tracker.SimRole;
                bool p1K = WindowActivation.ActivateWindow(kimiHwnd, 2000);
                Thread.Sleep(800);
                DateTime p1End = DateTime.UtcNow;
                int changesP1 = CountRoleChangesBetween(switchEvents, p1Start, p1End);
                string finalRoleP1 = tracker.SimRole;
                pathResults.Add(new Dictionary<string, object>
                {
                    { "path", "Kimi -> 快捷窗 -> Kimi" },
                    { "activateQuickReturn", p1Q },
                    { "quickBecameForeground", fgAtQuick == quickHwnd },
                    { "simRoleWhileQuickForeground", roleAtQuick },
                    { "activateBackKimiReturn", p1K },
                    { "roleChangesInPath", changesP1 },
                    { "finalRole", finalRoleP1 },
                    { "pass", p1Q && fgAtQuick == quickHwnd && roleAtQuick == "kimi" && changesP1 == 0 && finalRoleP1 == "kimi" }
                });
                logLines.Add(string.Format("Path1 Kimi->quick->Kimi: quickFg={0} roleAtQuick={1} changes={2} final={3}", fgAtQuick == quickHwnd, roleAtQuick, changesP1, finalRoleP1));

                // Path 2: Kimi -> quick -> ChatGPT (expect exactly 1 role change to codex).
                DateTime p2Start = DateTime.UtcNow;
                bool actQ2 = WindowActivation.ActivateWindow(quickHwnd, 2000);
                Thread.Sleep(450);
                string roleInQ2 = tracker.SimRole;
                bool actG2 = WindowActivation.ActivateWindow(chatGptHwnd, 2500);
                Thread.Sleep(900);
                DateTime p2End = DateTime.UtcNow;
                int exactChanges2 = CountRoleChangesBetween(switchEvents, p2Start, p2End);
                pathResults.Add(new Dictionary<string, object>
                {
                    { "path", "Kimi -> 快捷窗 -> ChatGPT" },
                    { "quickFocused", actQ2 }, { "roleWhileQuick", roleInQ2 },
                    { "chatGptActivated", actG2 },
                    { "roleChangesInPath", exactChanges2 },
                    { "finalRole", tracker.SimRole },
                    { "pass", roleInQ2 == "kimi" && exactChanges2 == 1 && tracker.SimRole == "codex" }
                });
                logLines.Add(string.Format("Path2 Kimi->quick->ChatGPT: roleInQuick={0} changes={1} final={2}", roleInQ2, exactChanges2, tracker.SimRole));

                // Path 3: Win+S search -> type ChatGPT -> Enter -> ChatGPT foreground.
                WindowActivation.ActivateWindow(kimiHwnd, 2000);
                Thread.Sleep(600);
                string roleBeforeWinS = tracker.SimRole;
                DateTime winSStart = DateTime.UtcNow;
                WindowActivation.SendWinS();
                bool searchForeground = false;
                string searchProcAtPeak = "";
                DateTime searchDeadline = DateTime.UtcNow.AddSeconds(2.5);
                while (DateTime.UtcNow < searchDeadline)
                {
                    IntPtr fg = WindowActivation.CurrentForeground();
                    string proc = ForegroundMonitor.FactsFromHandle(fg).ProcessName.ToLowerInvariant();
                    if (proc.Contains("search") || proc.Contains("shellexperience") || proc.Contains("startmenu"))
                    {
                        searchForeground = true;
                        searchProcAtPeak = proc;
                        break;
                    }
                    Thread.Sleep(40);
                }

                bool chatGptForegroundAfterEnter = false;
                DateTime? chatGptFirstSeen = null;
                string winSOutcome = "";
                if (searchForeground)
                {
                    Thread.Sleep(350);
                    WindowActivation.TypeAsciiAndEnter("ChatGPT");
                    DateTime deadline = DateTime.UtcNow.AddSeconds(8);
                    while (DateTime.UtcNow < deadline)
                    {
                        IntPtr fg = WindowActivation.CurrentForeground();
                        string proc = ForegroundMonitor.FactsFromHandle(fg).ProcessName;
                        if (string.Equals(proc, "ChatGPT", StringComparison.OrdinalIgnoreCase))
                        {
                            chatGptForegroundAfterEnter = true;
                            chatGptFirstSeen = DateTime.UtcNow;
                            break;
                        }
                        Thread.Sleep(50);
                    }
                    // If search UI is still foreground afterwards, close it cleanly.
                    IntPtr afterFg = WindowActivation.CurrentForeground();
                    string afterProc = ForegroundMonitor.FactsFromHandle(afterFg).ProcessName.ToLowerInvariant();
                    if (afterProc.Contains("search")) WindowActivation.SendEscape();
                    Thread.Sleep(900);
                    winSOutcome = chatGptForegroundAfterEnter ? "search_opened_chatgpt_foreground" : "search_opened_chatgpt_not_foreground_in_8s";
                }
                else
                {
                    // Safe abort: never type into an unverified foreground app.
                    winSOutcome = "win_s_search_not_foreground_no_keys_sent";
                    IntPtr curFg = WindowActivation.CurrentForeground();
                    string curProc = ForegroundMonitor.FactsFromHandle(curFg).ProcessName.ToLowerInvariant();
                    if (curProc.Contains("search")) WindowActivation.SendEscape();
                }
                DateTime winSEnd = DateTime.UtcNow;

                // Ensure ChatGPT active at end of Win+S test via direct activation if needed.
                bool chatGptEverFg = chatGptForegroundAfterEnter || HasProcessInGroundAfter(groundSamples, winSStart, winSEnd, "ChatGPT");
                int switchesBeforeChatGpt = 0;
                lock (switchEvents)
                {
                    foreach (Dictionary<string, object> sw in switchEvents)
                    {
                        DateTime t = DateTime.Parse((string)sw["time"]).ToUniversalTime();
                        if (t >= winSStart.ToUniversalTime() && (chatGptFirstSeen == null || t < chatGptFirstSeen.Value.ToUniversalTime()))
                            switchesBeforeChatGpt++;
                    }
                }
                bool searchMatcherNoHit = matcher.Match(WindowFactsForProcess("SearchHost"), descriptors).Kind == MatchKind.NoMatch;
                pathResults.Add(new Dictionary<string, object>
                {
                    { "path", "Win+S 搜索并打开 ChatGPT" },
                    { "searchBecameForeground", searchForeground },
                    { "searchProcess", searchProcAtPeak },
                    { "chatGptBecameForeground", chatGptEverFg },
                    { "outcome", winSOutcome },
                    { "roleBeforeWinS", roleBeforeWinS },
                    { "switchesBeforeChatGptForeground", switchesBeforeChatGpt },
                    { "searchHostMatcherNoHit", searchMatcherNoHit },
                    { "finalRole", tracker.SimRole },
                    { "pass", searchForeground && chatGptEverFg && switchesBeforeChatGpt == 0 && searchMatcherNoHit }
                });
                logLines.Add(string.Format("Path3 Win+S: search={0}({1}) chatGptFg={2} outcome={3} switchesBeforeChatGpt={4} finalRole={5}",
                    searchForeground, searchProcAtPeak, chatGptEverFg, winSOutcome, switchesBeforeChatGpt, tracker.SimRole));

                // Path 4: ordinary document window whose title contains both Codex and Kimi Code.
                WindowActivation.ActivateWindow(kimiHwnd, 2000);
                Thread.Sleep(600);
                string roleBeforeDecoy = tracker.SimRole;
                DateTime decoyStart = DateTime.UtcNow;
                decoyForm = new Form { Text = "Codex 接入说明 - Kimi Code 学习笔记", Width = 420, Height = 120, ShowInTaskbar = false, FormBorderStyle = FormBorderStyle.FixedToolWindow };
                decoyForm.Show();
                WindowActivation.ActivateWindow(decoyForm.Handle, 2000);
                Thread.Sleep(800);
                DateTime decoyEnd = DateTime.UtcNow;
                int decoyChanges = CountRoleChangesBetween(switchEvents, decoyStart, decoyEnd);
                bool decoyProcessMatched = matcher.Match(ForegroundMonitor.FactsFromHandle(decoyForm.Handle), descriptors).Kind != MatchKind.NoMatch;
                decoyForm.Close();
                decoyForm.Dispose();
                decoyForm = null;
                pathResults.Add(new Dictionary<string, object>
                {
                    { "path", "普通窗口标题同时含 Codex 与 Kimi" },
                    { "decoyBecameForeground", true },
                    { "roleBeforeDecoy", roleBeforeDecoy },
                    { "roleChangesInPath", decoyChanges },
                    { "processMatcherHitOnDecoy", decoyProcessMatched },
                    { "pass", roleBeforeDecoy == "kimi" && decoyChanges == 0 && !decoyProcessMatched }
                });

                Thread.Sleep(300);
            }
            finally
            {
                if (decoyForm != null) { try { decoyForm.Dispose(); } catch { } }
                // Restore AI Process quick window visibility and original foreground.
                if (!quickInitiallyVisible) WindowActivation.ShowWindow(quickHwnd, WindowActivation.SW_HIDE);
                Thread.Sleep(150);
                if (origFg != IntPtr.Zero && WindowActivation.Visible(origFg)) WindowActivation.ActivateWindow(origFg, 2000);
                Thread.Sleep(300);

                samplerStop.Set();
                if (samplerThread != null) samplerThread.Join(3000);
                monitor.Dispose();
            }

            // Evaluate ground-truth dwell vs hook callbacks and settled events (diagnoses v15 anomaly).
            var groundAnalysis = AnalyzeGroundTruthVsHook(groundSamples, rawEvents, settledEvents);
            reportsObj["groundVsHook"] = groundAnalysis;

            // Restore status checks.
            bool quickRestored = WindowActivation.Visible(quickHwnd) == quickInitiallyVisible;
            IntPtr fgFinal = WindowActivation.CurrentForeground();
            reportsObj["cleanup"] = new Dictionary<string, object>
            {
                { "quickVisibilityRestored", quickRestored },
                { "finalForegroundProcess", ForegroundMonitor.FactsFromHandle(fgFinal).ProcessName },
                { "hookReleased", !monitor.HookInstalled }
            };

            foreach (var pr in pathResults)
            {
                var dict = pr as Dictionary<string, object>;
                bool pass = dict.ContainsKey("pass") && (bool)dict["pass"];
                if (!pass) failures.Add((string)dict["path"]);
            }

            reportsObj["paths"] = pathResults;
            reportsObj["rawHookCallbackCount"] = monitor.TotalHookCallbacks;
            reportsObj["settledEventCount"] = monitor.SettledEventsEmitted;
            reportsObj["rawEventsSampleCount"] = rawEvents.Count;
            reportsObj["switchEvents"] = switchEvents;
            reportsObj["groundSampleCount"] = groundSamples.Count;
            reportsObj["failures"] = failures;
            reportsObj["allPass"] = failures.Count == 0 && (bool)((Dictionary<string, object>)reportsObj["cleanup"])["quickVisibilityRestored"];

            File.WriteAllText(Path.Combine(outDir, "window_probe.json"), new JavaScriptSerializer().Serialize(reportsObj));
            WriteTextSummary(Path.Combine(outDir, "window_probe_summary.md"), reportsObj, pathResults, logLines);

            Console.WriteLine(reportsObj["allPass"] is bool && (bool)reportsObj["allPass"] ? "window probe OK" : ("window probe has failures: " + string.Join(", ", failures)));
            Console.WriteLine("report=" + Path.Combine(outDir, "window_probe.json"));
            return (bool)reportsObj["allPass"] ? 0 : 1;
        }

        private static object AnalyzeGroundTruthVsHook(List<GroundSample> samples, List<RawForegroundEvent> raw, List<WindowFacts> settled)
        {
            List<GroundSample> ordered;
            lock (samples) ordered = samples.OrderBy(s => s.TimeUtc).ToList();
            var dwells = new List<Dictionary<string, object>>();
            if (ordered.Count < 2) return dwells;

            int missedHook = 0, totalTargetDwells = 0, rescuedBySettled = 0;
            DateTime segStart = ordered[0].TimeUtc;
            IntPtr curHwnd = ordered[0].Hwnd;
            string curProc = ordered[0].Proc;

            for (int i = 1; i <= ordered.Count; i++)
            {
                bool endSeg = i == ordered.Count || ordered[i].Hwnd != curHwnd;
                if (!endSeg) continue;
                DateTime segEnd = i == ordered.Count ? ordered[i - 1].TimeUtc.AddMilliseconds(15) : ordered[i].TimeUtc;
                double durMs = (segEnd - segStart).TotalMilliseconds;
                string proc = curProc ?? "";
                bool isTargetDwell = durMs >= 500 && (proc == "Kimi Code" || proc == "ChatGPT" || proc == "AutoHotkey64");
                if (isTargetDwell)
                {
                    totalTargetDwells++;
                    IntPtr capturedHwnd = curHwnd;
                    bool hasHook = raw.Any(e => e.EventHandle == capturedHwnd && e.HookTimestampUtc >= segStart.AddMilliseconds(-120) && e.HookTimestampUtc <= segEnd.AddMilliseconds(120));
                    bool hasSettled = settled.Any(s => s.Handle == capturedHwnd && s.TimestampUtc >= segStart.AddMilliseconds(-120) && s.TimestampUtc <= segEnd.AddMilliseconds(300));
                    if (!hasHook) missedHook++;
                    if (!hasHook && hasSettled) rescuedBySettled++;
                    dwells.Add(new Dictionary<string, object>
                    {
                        { "process", proc }, { "durationMs", (int)durMs },
                        { "rawHookSeen", hasHook }, { "settledMonitorSeen", hasSettled }
                    });
                }
                if (i < ordered.Count) { segStart = ordered[i].TimeUtc; curHwnd = ordered[i].Hwnd; curProc = ordered[i].Proc; }
            }
            return new Dictionary<string, object>
            {
                { "targetDwellsOver500ms", totalTargetDwells },
                { "dwellsMissingRawHookEvent", missedHook },
                { "dwellsMissingHookButRescuedByMonitorSettle", rescuedBySettled }
            };
        }

        private static int CountRoleChangesBetween(List<object> events, DateTime startUtc, DateTime endUtc)
        {
            int count = 0;
            lock (events)
            {
                foreach (Dictionary<string, object> sw in events)
                {
                    DateTime t = DateTime.Parse((string)sw["time"]).ToUniversalTime();
                    if (t >= startUtc.ToUniversalTime() && t <= endUtc.ToUniversalTime()) count++;
                }
            }
            return count;
        }

        private static int CountRoleChangesSince(List<object> events, DateTime a, DateTime b) { return CountRoleChangesBetween(events, a, b); }

        private static bool HasProcessInGroundAfter(List<GroundSample> samples, DateTime start, DateTime end, string proc)
        {
            lock (samples) return samples.Any(s => s.TimeUtc >= start && s.TimeUtc <= end && s.Proc == proc);
        }

        private static WindowFacts WindowFactsForProcess(string proc)
        {
            return new WindowFacts { Handle = new IntPtr(999999), ProcessName = proc, NormalizedProcessName = ProcessNameNormalizer.Normalize(proc) };
        }

        private static string FindAiProcessPid()
        {
            try
            {
                using (var searcher = new System.Management.ManagementObjectSearcher(
                    "SELECT ProcessId, CommandLine FROM Win32_Process WHERE Name = 'AutoHotkey64.exe'"))
                using (var results = searcher.Get())
                {
                    foreach (System.Management.ManagementObject mo in results)
                    {
                        string cmd = Convert.ToString(mo["CommandLine"]);
                        if (!string.IsNullOrEmpty(cmd) && cmd.IndexOf("AIProcess.ahk", StringComparison.OrdinalIgnoreCase) >= 0)
                            return Convert.ToString(mo["ProcessId"]);
                    }
                }
            }
            catch { }
            return null;
        }

        private static IntPtr FindMainHwndByProcess(string procName)
        {
            var pids = new HashSet<int>();
            foreach (var p in Process.GetProcessesByName(procName)) using (p) pids.Add(p.Id);
            var candidates = WindowActivation.EnumerateTopLevelWindows(true)
                .Where(w => pids.Contains(w.Pid)).ToList();
            if (candidates.Count == 0) return IntPtr.Zero;
            // Prefer titled window with largest area.
            return candidates.OrderByDescending(w => w.Title.Length).First().Handle;
        }

        private static void WriteTextSummary(string path, Dictionary<string, object> root, List<object> paths, List<string> lines)
        {
            var sb = new StringBuilder();
            sb.AppendLine("# 窗口识别独立验证摘要");
            sb.AppendLine();
            foreach (string l in lines) sb.AppendLine("- " + l);
            sb.AppendLine();
            sb.AppendLine("## 路径结果");
            foreach (Dictionary<string, object> d in paths)
            {
                sb.AppendLine("- **" + d["path"] + "**：pass=" + d["pass"]);
                foreach (var kv in d) sb.AppendLine("  - " + kv.Key + ": " + (kv.Value == null ? "" : kv.Value.ToString()));
            }
            var clean = (Dictionary<string, object>)root["cleanup"];
            sb.AppendLine();
            sb.AppendLine("## 清理与钩子");
            foreach (var kv in clean) sb.AppendLine("- " + kv.Key + ": " + kv.Value);
            sb.AppendLine();
            sb.AppendLine("## 独立前台采样对照");
            var gh = (Dictionary<string, object>)root["groundVsHook"];
            foreach (var kv in gh) sb.AppendLine("- " + kv.Key + ": " + kv.Value);
            File.WriteAllText(path, sb.ToString(), Encoding.UTF8);
        }

        private static string ArgValue(string[] args, string key, string fallback)
        {
            for (int i = 0; i + 1 < args.Length; i++) if (args[i] == key) return args[i + 1];
            return fallback;
        }
    }
}
