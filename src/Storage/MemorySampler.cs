using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Runtime.InteropServices;

namespace AiQuotaPet.Storage
{
    public sealed class ProcessMemSample
    {
        public int Pid { get; set; }
        public string Name { get; set; }
        public double WorkingSetMiB { get; set; }
        public double? PrivateWorkingSetMiB { get; set; }
        public double PrivateBytesMiB { get; set; }
        public int HandleCount { get; set; }
        public int GdiObjects { get; set; }
        public int UserObjects { get; set; }
        public DateTime TimestampUtc { get; set; }
    }

    public static class MemorySampler
    {
        private static readonly Dictionary<int, PerformanceCounter> PrivateWsCounters = new Dictionary<int, PerformanceCounter>();
        private static readonly object Gate = new object();

        [DllImport("user32.dll")]
        private static extern int GetGuiResources(IntPtr hProcess, uint uiFlags);

        public static ProcessMemSample Sample(int pid)
        {
            var s = new ProcessMemSample { Pid = pid, TimestampUtc = DateTime.UtcNow };
            try
            {
                using (var p = Process.GetProcessById(pid))
                {
                    p.Refresh();
                    s.Name = p.ProcessName;
                    s.WorkingSetMiB = p.WorkingSet64 / 1048576.0;
                    s.PrivateBytesMiB = p.PrivateMemorySize64 / 1048576.0;
                    s.HandleCount = p.HandleCount;
                    s.GdiObjects = GetGuiResources(p.Handle, 1);
                    s.UserObjects = GetGuiResources(p.Handle, 0);
                }
                s.PrivateWorkingSetMiB = GetPrivateWsMiB(pid);
            }
            catch { }
            return s;
        }

        public static double? GetPrivateWsMiB(int pid)
        {
            lock (Gate)
            {
                try
                {
                    PerformanceCounter counter;
                    if (!PrivateWsCounters.TryGetValue(pid, out counter))
                    {
                        string instance = FindInstanceForPid(pid);
                        if (instance == null) return null;
                        counter = new PerformanceCounter("Process", "Working Set - Private", instance, true);
                        counter.NextValue(); // warm
                        PrivateWsCounters[pid] = counter;
                    }
                    return counter.NextValue() / 1048576.0;
                }
                catch { return null; }
            }
        }

        public static void ForgetPid(int pid)
        {
            lock (Gate)
            {
                PerformanceCounter c;
                if (PrivateWsCounters.TryGetValue(pid, out c))
                {
                    try { c.Dispose(); } catch { }
                    PrivateWsCounters.Remove(pid);
                }
            }
        }

        private static PerformanceCounterCategory _processCategory;

        private static string FindInstanceForPid(int pid)
        {
            string procName;
            try { using (var p = Process.GetProcessById(pid)) procName = p.ProcessName; } catch { return null; }
            try
            {
                if (_processCategory == null) _processCategory = new PerformanceCounterCategory("Process");
                foreach (string inst in _processCategory.GetInstanceNames())
                {
                    if (!inst.Equals(procName, StringComparison.OrdinalIgnoreCase) &&
                        !inst.StartsWith(procName + "#", StringComparison.OrdinalIgnoreCase)) continue;
                    using (var pc = new PerformanceCounter("Process", "ID Process", inst, true))
                    {
                        if (Convert.ToInt32(pc.RawValue) == pid) return inst;
                    }
                }
            }
            catch { }
            return null;
        }

        public static int SumPrivateWorkingSetMiB(IEnumerable<int> pids)
        {
            double sum = 0;
            foreach (int pid in pids)
            {
                double? v = GetPrivateWsMiB(pid);
                if (v.HasValue) sum += v.Value;
            }
            return (int)Math.Round(sum);
        }

        public static double SumPrivateWorkingSetExactMiB(IEnumerable<int> pids)
        {
            double sum = 0;
            foreach (int pid in pids)
            {
                double? v = GetPrivateWsMiB(pid);
                if (v.HasValue) sum += v.Value;
            }
            return sum;
        }
    }
}
