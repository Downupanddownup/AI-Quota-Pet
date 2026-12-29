using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.Drawing.Imaging;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Threading;
using System.Web.Script.Serialization;
using System.Windows.Forms;
using AiQuotaPet.Storage;
using AiQuotaPet.Windows;

namespace AiQuotaPet.Tools.DesktopProof
{
    internal static class Program
    {
        [DllImport("user32.dll")]
        private static extern bool SetProcessDpiAwarenessContext(IntPtr value);
        [DllImport("user32.dll")]
        private static extern bool SetProcessDPIAware();
        [DllImport("user32.dll")]
        private static extern bool GetWindowRect(IntPtr h, out RECT r);
        [DllImport("user32.dll")]
        private static extern bool PostMessage(IntPtr hWnd, uint Msg, IntPtr w, IntPtr l);

        [StructLayout(LayoutKind.Sequential)]
        private struct RECT { public int Left, Top, Right, Bottom; }
        private const uint WM_CLOSE = 0x0010;

        private static int Main(string[] args)
        {
            SetProcessDpiAwarenessContext(new IntPtr(-4));
            SetProcessDPIAware();
            // Console Main: ensure STA via Thread not needed for CopyFromScreen/Bitmap.

            string root = Path.GetFullPath(Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "..", "..", ".."));
            string outDir = ArgValue(args, "--out", Path.Combine(root, "docs", "art-handoff", "screenshots"));
            string reportPath = ArgValue(args, "--report", Path.Combine(root, "out", "work", "reports", "live_desktop_acceptance.json"));
            string releaseDir = Path.Combine(root, "out", "release");
            string exePath = Path.Combine(releaseDir, "AI-Quota-Pet.exe");
            Directory.CreateDirectory(outDir);
            Directory.CreateDirectory(Path.GetDirectoryName(reportPath));

            var result = new Dictionary<string, object>();
            // 1. Ensure no old duplicate Kimi pets remain and restart fresh integrated pet.
            var closedOldPids = new List<int>();
            foreach (var kv in FindOldKimiPetPids())
            {
                closedOldPids.Add(kv.Key);
                foreach (var h in WindowsWithTitle(kv.Key, "Kimi Quota Pet")) PostMessage(h, WM_CLOSE, IntPtr.Zero, IntPtr.Zero);
            }
            Thread.Sleep(2000);
            foreach (int pid in closedOldPids)
            {
                try
                {
                    using (var p = Process.GetProcessById(pid))
                    {
                        if (!p.HasExited) { try { p.Kill(); p.WaitForExit(3000); } catch { } }
                    }
                }
                catch (ArgumentException) { }
            }

            foreach (var proc in Process.GetProcessesByName("AI-Quota-Pet"))
            {
                using (proc)
                {
                    foreach (var h in WindowsWithTitle(proc.Id, "AI Quota Pet")) PostMessage(h, WM_CLOSE, IntPtr.Zero, IntPtr.Zero);
                }
            }
            Thread.Sleep(2000);
            foreach (var proc in Process.GetProcessesByName("AI-Quota-Pet")) { using (proc) { try { if (!proc.HasExited) proc.Kill(); } catch { } } }

            string localDir = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "AI-Quota-Pet");
            Directory.CreateDirectory(localDir);

            var started = Process.Start(new ProcessStartInfo(exePath) { WorkingDirectory = releaseDir, UseShellExecute = false });
            IntPtr petHwnd = IntPtr.Zero;
            DateTime wEnd = DateTime.UtcNow.AddSeconds(15);
            while (DateTime.UtcNow < wEnd)
            {
                var hs = WindowsWithTitle(started.Id, "AI Quota Pet");
                if (hs.Count > 0) { petHwnd = hs[0]; break; }
                Thread.Sleep(150);
            }
            Thread.Sleep(3000);

            var oldNow = FindOldKimiPetPids();
            string roleCodex = "", roleKimi = "";
            bool codexChildWhileCodex = false, codexChildAfterKimi = true;
            string shotCodex = Path.Combine(outDir, "desktop_live_codex_real.png");
            string shotKimi = Path.Combine(outDir, "desktop_live_kimi_real.png");

            if (petHwnd != IntPtr.Zero)
            {
                // Switch to ChatGPT.
                var chat = WindowActivation.EnumerateTopLevelWindows(true).FirstOrDefault(w => w.Title == "ChatGPT");
                if (chat != null) WindowActivation.ActivateWindow(chat.Handle, 2500);
                Thread.Sleep(6500);
                roleCodex = LatestSwitchRole(localDir);
                codexChildWhileCodex = FindChildCodexProcesses(started.Id).Count > 0;
                CaptureDesktopAround(petHwnd, shotCodex);

                // Switch to Kimi Code.
                var kimi = WindowActivation.EnumerateTopLevelWindows(true).FirstOrDefault(w => w.Title == "Kimi Code");
                if (kimi != null) WindowActivation.ActivateWindow(kimi.Handle, 2500);
                Thread.Sleep(4500);
                codexChildAfterKimi = FindChildCodexProcesses(started.Id).Count == 0;
                Thread.Sleep(1500);
                roleKimi = LatestSwitchRole(localDir);
                CaptureDesktopAround(petHwnd, shotKimi);
            }

            var pm = ProcessMemSafe(started.Id);
            started.Refresh();
            bool petAlive = !started.HasExited;
            result["oldKimiPetPidsClosed"] = closedOldPids;
            result["oldKimiPetRemainingCount"] = oldNow.Count;
            result["petPid"] = started.Id;
            result["petWindowFound"] = petHwnd != IntPtr.Zero;
            result["petStillRunning"] = petAlive;
            result["petMainPrivateWsMiB"] = pm.PrivateWsMiB;
            result["petMainPrivateBytesMiB"] = pm.PrivateBytesMiB;
            result["roleAfterActivatingChatGPT"] = roleCodex;
            result["roleAfterActivatingKimi"] = roleKimi;
            result["codexChildProcessRunningWhileCodexShown"] = codexChildWhileCodex;
            result["codexChildProcessClosedAfterSwitchToKimi"] = codexChildAfterKimi;
            result["shotCodex"] = shotCodex;
            result["shotKimi"] = shotKimi;
            bool pass = oldNow.Count == 0 && petHwnd != IntPtr.Zero && petAlive && roleCodex == "codex" && roleKimi == "kimi" && codexChildWhileCodex && codexChildAfterKimi;
            result["pass"] = pass;
            File.WriteAllText(reportPath, new JavaScriptSerializer().Serialize(result));
            Console.WriteLine("desktop proof " + (pass ? "OK" : "FAIL") + ": " + new JavaScriptSerializer().Serialize(result));
            return pass ? 0 : 1;
        }

        private sealed class MemInfo { public double PrivateWsMiB; public double PrivateBytesMiB; }

        private static MemInfo ProcessMemSafe(int pid)
        {
            var m = MemorySampler.Sample(pid);
            return new MemInfo { PrivateWsMiB = m.PrivateWorkingSetMiB.HasValue ? Math.Round(m.PrivateWorkingSetMiB.Value, 2) : 0, PrivateBytesMiB = Math.Round(m.PrivateBytesMiB, 2) };
        }

        private static List<KeyValuePair<int, string>> FindOldKimiPetPids()
        {
            var list = new List<KeyValuePair<int, string>>();
            try
            {
                using (var s = new System.Management.ManagementObjectSearcher("SELECT ProcessId, CommandLine FROM Win32_Process WHERE Name = 'powershell.exe'"))
                using (var res = s.Get())
                {
                    foreach (System.Management.ManagementObject mo in res)
                    {
                        string cmd = Convert.ToString(mo["CommandLine"]);
                        if (!string.IsNullOrEmpty(cmd) && System.Text.RegularExpressions.Regex.IsMatch(cmd, @"Kimi-Quota-Pet[\\/]kimi_pet\.ps1", System.Text.RegularExpressions.RegexOptions.IgnoreCase))
                            list.Add(new KeyValuePair<int, string>(Convert.ToInt32(mo["ProcessId"]), cmd));
                    }
                }
            }
            catch { }
            return list;
        }

        private static List<IntPtr> WindowsWithTitle(int pid, string title)
        {
            return WindowActivation.EnumerateTopLevelWindows(false).Where(w => w.Pid == pid && w.Title == title).Select(w => w.Handle).ToList();
        }

        private static List<int> FindChildCodexProcesses(int parentPid)
        {
            var list = new List<int>();
            try
            {
                using (var s = new System.Management.ManagementObjectSearcher("SELECT ProcessId FROM Win32_Process WHERE ParentProcessId = " + parentPid + " AND Name = 'codex.exe'"))
                using (var res = s.Get()) foreach (System.Management.ManagementObject mo in res) list.Add(Convert.ToInt32(mo["ProcessId"]));
            }
            catch { }
            return list;
        }

        private static string LatestSwitchRole(string localDir)
        {
            string logDir = Path.Combine(localDir, "logs");
            var files = new DirectoryInfo(logDir).GetFiles("pet-*.log").OrderByDescending(f => f.LastWriteTime).ToList();
            if (files.Count == 0) return "";
            string[] lines = File.ReadAllLines(files[0].FullName);
            for (int i = lines.Length - 1; i >= 0; i--)
            {
                var m = System.Text.RegularExpressions.Regex.Match(lines[i], @"switch role=([a-z]+)");
                if (m.Success) return m.Groups[1].Value;
            }
            return "";
        }

        private static void CaptureDesktopAround(IntPtr hwnd, string path)
        {
            RECT r; GetWindowRect(hwnd, out r);
            int w = r.Right - r.Left, h = r.Bottom - r.Top;
            int screenW = ScreenBoundsWidth(), screenH = ScreenBoundsHeight();
            int pad = 150;
            int x = Math.Max(0, r.Left - pad), y = Math.Max(0, r.Top - pad);
            int right = Math.Min(screenW, r.Right + pad), bottom = Math.Min(screenH, r.Bottom + pad);
            int cw = Math.Max(50, right - x), ch = Math.Max(50, bottom - y);
            using (var bmp = new Bitmap(cw, ch, PixelFormat.Format32bppArgb))
            {
                using (var g = Graphics.FromImage(bmp)) g.CopyFromScreen(x, y, 0, 0, new Size(cw, ch));
                bmp.Save(path, ImageFormat.Png);
            }
        }

        private static int ScreenBoundsWidth() { return Screen.PrimaryScreen.Bounds.Width; }
        private static int ScreenBoundsHeight() { return Screen.PrimaryScreen.Bounds.Height; }

        private static string ArgValue(string[] args, string key, string fallback)
        {
            for (int i = 0; i + 1 < args.Length; i++) if (args[i] == key) return args[i + 1];
            return fallback;
        }
    }
}
