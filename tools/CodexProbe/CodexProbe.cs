using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using System.Web.Script.Serialization;
using AiQuotaPet.Agents.Codex.Data;
using AiQuotaPet.Contracts;
using AiQuotaPet.Storage;

namespace AiQuotaPet.Tools.CodexProbe
{
    internal static class Program
    {
        private static int Main(string[] args)
        {
            string outPath = ArgValue(args, "--report", Path.Combine(Directory.GetCurrentDirectory(), "out", "work", "reports", "codex_probe.json"));
            Directory.CreateDirectory(Path.GetDirectoryName(outPath));
            var report = new Dictionary<string, object>();
            var checks = new List<string>();
            int failures = 0;

            try
            {
                string source;
                string exe = CodexLocator.ResolveWithSource(out source);
                report["codexExePath"] = exe;
                report["locatorSource"] = source;
                Check(exe != null && File.Exists(exe), "locator_finds_real_codex_exe", checks, ref failures);

                // Capture pre-existing codex PIDs so we never touch user/ChatGPT-owned processes.
                var baselinePids = new HashSet<int>();
                foreach (var p in Process.GetProcessesByName("codex")) using (p) baselinePids.Add(p.Id);
                report["preExistingCodexPids"] = new List<int>(baselinePids);

                // 1. On-demand cold-start comparison (3 runs).
                var onDemand = new List<object>();
                for (int i = 0; i < 3; i++)
                {
                    using (var prov = new CodexQuotaProvider(false, 20000))
                    {
                        long t0 = Stopwatch.GetTimestamp();
                        var snap = prov.ReadAsync(CancellationToken.None).GetAwaiter().GetResult();
                        double totalMs = (Stopwatch.GetTimestamp() - t0) * 1000.0 / Stopwatch.Frequency;
                        int pid = prov.CurrentSessionPid;
                        var rec = (Dictionary<string, object>)MakeReadRecord(i, snap, totalMs, prov.SpawnCount, prov.ReuseCount, 0, pid);
                        rec["readOnlyMs"] = prov.LastReadElapsedMs;
                        onDemand.Add(rec);
                        Thread.Sleep(250);
                    }
                }
                report["onDemandRuns"] = onDemand;
                report["onDemandNote"] = "totalRoundtripMs includes process shutdown on close; read elapsed recorded separately in provider";

                // 2. Persistent session reuse + child process memory + clean suspend.
                var persistent = new CodexQuotaProvider(true, 20000);
                var persistentRuns = new List<object>();
                int sessionPid = 0;
                for (int i = 0; i < 3; i++)
                {
                    var snap = persistent.ReadAsync(CancellationToken.None).GetAwaiter().GetResult();
                    int pidNow = persistent.CurrentSessionPid;
                    if (i == 0) sessionPid = pidNow;
                    var mem = pidNow > 0 ? MemorySampler.Sample(pidNow) : null;
                    Thread.Sleep(i == 0 ? 2000 : 400); // settle sampling
                    var memAfter = pidNow > 0 ? MemorySampler.Sample(pidNow) : null;
                    persistentRuns.Add(new Dictionary<string, object>
                    {
                        { "run", i }, { "status", snap.Status.ToString() }, { "elapsedMs", provLastMs(persistent) },
                        { "sessionPid", pidNow }, { "samePidAsFirst", pidNow == sessionPid },
                        { "spawnCount", persistent.SpawnCount }, { "reuseCount", persistent.ReuseCount },
                        { "childWorkingSetMiB", memAfter != null ? memAfter.WorkingSetMiB : 0 },
                        { "childPrivateWsMiB", memAfter != null ? memAfter.PrivateWorkingSetMiB : null },
                        { "childPrivateBytesMiB", memAfter != null ? memAfter.PrivateBytesMiB : 0 },
                        { "metrics", SerializeMetrics(snap) }
                    });
                    if (i < 2) Check(snap.Status == SnapshotStatus.Ok || snap.Status == SnapshotStatus.Partial, "persistent_read_ok_" + i, checks, ref failures);
                }
                report["persistentRuns"] = persistentRuns;
                Check(sessionPid > 0 && persistent.SpawnCount == 1 && persistent.ReuseCount >= 2, "persistent_session_reused_without_respawn", checks, ref failures);

                persistent.SuspendAsync().GetAwaiter().GetResult();
                bool exitedAfterSuspend = WaitPidExited(sessionPid, 3000);
                Check(exitedAfterSuspend && !persistent.HasLiveSession, "child_exited_after_suspend", checks, ref failures);

                // 3. Rapid switch race: suspend requested, then newer read resumes; late suspend must NOT close new session.
                bool raceSurvivedAll = true;
                for (int round = 0; round < 5; round++)
                {
                    var snapA = persistent.ReadAsync(CancellationToken.None).GetAwaiter().GetResult();
                    Task suspendTask = persistent.SuspendAsync();
                    Task<Contracts.QuotaSnapshot> readB = persistent.ReadAsync(CancellationToken.None);
                    Task.WaitAll(new Task[] { suspendTask, readB }, 15000);
                    bool okB = readB.Status == TaskStatus.RanToCompletion && (readB.Result.Status == SnapshotStatus.Ok || readB.Result.Status == SnapshotStatus.Partial);
                    Thread.Sleep(350); // give any wrongly late suspend time to tear down connection
                    bool aliveAfter = persistent.HasLiveSession;
                    if (!okB || !aliveAfter) raceSurvivedAll = false;
                }
                Check(raceSurvivedAll, "late_suspend_does_not_kill_newer_session", checks, ref failures);

                // 4. Cancellation mid-read is not turned into offline snapshot.
                var provCancel = new CodexQuotaProvider(false, 20000);
                var cts = new CancellationTokenSource();
                Task<Contracts.QuotaSnapshot> tCancel = provCancel.ReadAsync(cts.Token);
                Thread.Sleep(120);
                cts.Cancel();
                bool canceledCleanly = false;
                try { var r = tCancel.GetAwaiter().GetResult(); canceledCleanly = false; }
                catch (OperationCanceledException) { canceledCleanly = true; }
                catch (AggregateException ae) { canceledCleanly = ContainsCanceled(ae); }
                provCancel.Dispose();
                Check(canceledCleanly, "cancel_not_reported_as_offline", checks, ref failures);

                persistent.Dispose();
                bool disposedExited = WaitPidExited(persistent.CurrentSessionPid, 500);
                Check(!persistent.HasLiveSession, "persistent_dispose_no_live_session", checks, ref failures);

                // Check pre-existing baseline processes were not killed by us.
                int baselineStillAlive = 0;
                foreach (int pid in baselinePids)
                {
                    try { using (var p = Process.GetProcessById(pid)) if (!p.HasExited) baselinePidsCheck(ref baselineStillAlive); } catch { }
                }
                report["preExistingStillAliveCount"] = baselineStillAlive;
                report["preExistingCount"] = baselinePids.Count;

                report["checks"] = checks;
                report["failures"] = failures;
                File.WriteAllText(outPath, new JavaScriptSerializer().Serialize(report));
                Console.WriteLine(failures == 0 ? "codex probe OK" : ("codex probe FAIL count=" + failures));
                Console.WriteLine("report=" + outPath);
                return failures == 0 ? 0 : 1;
            }
            catch (Exception ex)
            {
                Console.WriteLine("codex probe EXCEPTION: " + ex.GetType().Name + " " + ex.Message);
                try { File.WriteAllText(outPath, new JavaScriptSerializer().Serialize(report)); } catch { }
                return 2;
            }
        }

        private static long provLastMs(CodexQuotaProvider p) { return p.LastReadElapsedMs; }
        private static void baselinePidsCheck(ref int c) { c++; }

        private static bool ContainsCanceled(Exception ex)
        {
            var ae = ex as AggregateException;
            if (ae != null) { foreach (var inner in ae.Flatten().InnerExceptions) if (ContainsCanceled(inner)) return true; return false; }
            return ex is OperationCanceledException;
        }

        private static bool WaitPidExited(int pid, int ms)
        {
            if (pid <= 0) return true;
            DateTime end = DateTime.UtcNow.AddMilliseconds(ms);
            while (DateTime.UtcNow < end)
            {
                try { using (var p = Process.GetProcessById(pid)) { if (p.HasExited) return true; } }
                catch (ArgumentException) { return true; }
                Thread.Sleep(50);
            }
            try { using (var p = Process.GetProcessById(pid)) return p.HasExited; } catch { return true; }
        }

        private static object MakeReadRecord(int idx, Contracts.QuotaSnapshot snap, double totalMs, int spawn, int reuse, int notif, int lastPid)
        {
            return new Dictionary<string, object>
            {
                { "run", idx }, { "status", snap.Status.ToString() }, { "totalRoundtripMs", Math.Round(totalMs, 1) },
                { "spawnCount", spawn }, { "reuseCount", reuse },
                { "lastKnownSessionPidBeforeClose", lastPid },
                { "metrics", SerializeMetrics(snap) }
            };
        }

        private static List<object> SerializeMetrics(Contracts.QuotaSnapshot snap)
        {
            var list = new List<object>();
            foreach (var m in snap.Metrics)
                list.Add(new Dictionary<string, object> { { "key", m.Key }, { "value", m.Value }, { "status", m.Status.ToString() } });
            return list;
        }

        private static void Check(bool cond, string name, List<string> checks, ref int failures)
        {
            checks.Add(name + "=" + (cond ? "OK" : "FAIL"));
            if (!cond) failures++;
        }

        private static string ArgValue(string[] args, string key, string fallback)
        {
            for (int i = 0; i + 1 < args.Length; i++) if (args[i] == key) return args[i + 1];
            return fallback;
        }
    }
}
