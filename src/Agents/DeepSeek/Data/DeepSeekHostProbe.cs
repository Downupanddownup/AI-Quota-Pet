using System;
using System.Diagnostics;
using System.Management;

namespace AiQuotaPet.Agents.DeepSeek.Data
{
    /// <summary>Distinguishes the user-facing DeepSeek Harness main process from its Electron helper processes.</summary>
    public static class DeepSeekHostProbe
    {
        private const string ProcessName = "DeepSeek Harness";
        private const string ProcessFileName = "DeepSeek Harness.exe";

        public static bool IsRunning()
        {
            try
            {
                var searcher = new ManagementObjectSearcher(
                    "SELECT ProcessId, CommandLine FROM Win32_Process WHERE Name = '" + ProcessFileName + "'");
                using (searcher)
                {
                    ManagementObjectCollection collection = searcher.Get();
                    foreach (ManagementObject item in collection)
                    {
                        using (item)
                        {
                            string cmd = null;
                            try { cmd = Convert.ToString(item["CommandLine"]); } catch { }
                            if (!string.IsNullOrEmpty(cmd))
                            {
                                if (IsMainCommandLine(cmd)) return true;
                            }
                            else
                            {
                                // Without a command line, a real visible top-level window is the safest signal.
                                try
                                {
                                    int pid = Convert.ToInt32(item["ProcessId"], System.Globalization.CultureInfo.InvariantCulture);
                                    using (Process p = Process.GetProcessById(pid))
                                    {
                                        if (p.MainWindowHandle != IntPtr.Zero) return true;
                                    }
                                }
                                catch { }
                            }
                        }
                    }
                }
                return false;
            }
            catch
            {
                try
                {
                    Process[] processes = Process.GetProcessesByName(ProcessName);
                    foreach (Process p in processes)
                    {
                        try { if (p.MainWindowHandle != IntPtr.Zero) return true; }
                        finally { p.Dispose(); }
                    }
                }
                catch { }
                return false;
            }
        }

        /// <summary>True for the Electron main application; false for --type helpers, the DSH host helper and app.asar children.</summary>
        public static bool IsMainCommandLine(string commandLine)
        {
            if (string.IsNullOrEmpty(commandLine)) return false;
            string s = commandLine.ToLowerInvariant();
            if (s.Contains("--type=")) return false;
            if (s.Contains("--utility-sub-type=")) return false;
            if (s.Contains("--expose-internals")) return false;
            if (s.Contains("app.asar")) return false;
            return true;
        }
    }
}
