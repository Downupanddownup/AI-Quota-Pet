using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using Microsoft.Win32;

namespace AiQuotaPet.Agents.Codex.Data
{
    public static class CodexLocator
    {
        [DllImport("kernel32.dll", SetLastError = true)]
        private static extern IntPtr OpenProcess(uint access, bool inheritHandle, int processId);

        [DllImport("kernel32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
        private static extern bool QueryFullProcessImageName(IntPtr hProcess, int flags, StringBuilder lpExeName, ref int size);

        [DllImport("kernel32.dll", SetLastError = true)]
        private static extern bool CloseHandle(IntPtr hObject);

        private const uint ProcessQueryLimitedInformation = 0x1000;

        public static string ResolveCodexExe()
        {
            string source;
            string path = ResolveWithSource(out source);
            return path;
        }

        public static string ResolveWithSource(out string source)
        {
            string envPath = Environment.GetEnvironmentVariable("AIQUOTA_CODEX_EXE");
            if (!string.IsNullOrEmpty(envPath) && File.Exists(envPath))
            {
                source = "env:AIQUOTA_CODEX_EXE";
                return Path.GetFullPath(envPath);
            }

            string fromProc = FromRunningChatGpt();
            if (!string.IsNullOrEmpty(fromProc))
            {
                source = "running_ChatGPT.exe";
                return fromProc;
            }

            string fromReg = FromUserPackageRegistry();
            if (!string.IsNullOrEmpty(fromReg))
            {
                source = "user_package_registry";
                return fromReg;
            }

            source = "not_found";
            return null;
        }

        private static string FromRunningChatGpt()
        {
            var dirs = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var p in Process.GetProcessesByName("ChatGPT"))
            {
                using (p)
                {
                    string exe = ImagePathOfProcess(p.Id);
                    if (!string.IsNullOrEmpty(exe))
                    {
                        string dir = Path.GetDirectoryName(exe);
                        if (!string.IsNullOrEmpty(dir)) dirs.Add(dir);
                    }
                }
            }

            foreach (string dir in dirs)
            {
                string candidate = Path.Combine(dir, "resources", "codex.exe");
                if (File.Exists(candidate)) return candidate;
                candidate = Path.Combine(Directory.GetParent(dir).FullName, "resources", "codex.exe");
                if (File.Exists(candidate)) return candidate;
            }
            return null;
        }

        private static string ImagePathOfProcess(int pid)
        {
            IntPtr h = OpenProcess(ProcessQueryLimitedInformation, false, pid);
            if (h == IntPtr.Zero) return null;
            try
            {
                var sb = new StringBuilder(1024);
                int size = sb.Capacity;
                if (QueryFullProcessImageName(h, 0, sb, ref size) && size > 0) return sb.ToString();
                return null;
            }
            finally { CloseHandle(h); }
        }

        private static string FromUserPackageRegistry()
        {
            const string keyPath = @"Software\Classes\Local Settings\Software\Microsoft\Windows\CurrentVersion\AppModel\Repository\Packages";
            try
            {
                using (var root = Registry.CurrentUser.OpenSubKey(keyPath, false))
                {
                    if (root == null) return null;
                    var candidates = new List<string>();
                    foreach (string name in root.GetSubKeyNames())
                    {
                        if (!name.StartsWith("OpenAI.Codex_", StringComparison.OrdinalIgnoreCase)) continue;
                        using (var sub = root.OpenSubKey(name, false))
                        {
                            if (sub == null) continue;
                            string folder = sub.GetValue("PackageRootFolder") as string;
                            if (!string.IsNullOrEmpty(folder)) candidates.Add(folder);
                        }
                    }
                    candidates.Sort(StringComparer.OrdinalIgnoreCase);
                    candidates.Reverse();
                    foreach (string folder in candidates)
                    {
                        string exe = Path.Combine(folder, "app", "resources", "codex.exe");
                        if (File.Exists(exe)) return exe;
                    }
                }
            }
            catch { }
            return null;
        }

        public static string FormatDiagnostic()
        {
            string source;
            string path = ResolveWithSource(out source);
            return string.IsNullOrEmpty(path) ? "codex.exe not found (" + source + ")" : "codex.exe via " + source;
        }
    }
}
