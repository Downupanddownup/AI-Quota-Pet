using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;

namespace AiQuotaPet.Windows
{
    public static class WindowActivation
    {
        public delegate bool EnumWindowsProc(IntPtr hWnd, IntPtr lParam);

        [DllImport("user32.dll")]
        private static extern bool EnumWindows(EnumWindowsProc enumProc, IntPtr lParam);

        [DllImport("user32.dll")]
        private static extern uint GetWindowThreadProcessId(IntPtr hWnd, out int processId);

        [DllImport("user32.dll")]
        private static extern bool IsWindowVisible(IntPtr hWnd);

        [DllImport("user32.dll", CharSet = CharSet.Unicode)]
        private static extern int GetClassName(IntPtr hWnd, StringBuilder lpClassName, int nMaxCount);

        [DllImport("user32.dll")]
        private static extern bool IsIconic(IntPtr hWnd);

        [DllImport("user32.dll")]
        public static extern bool ShowWindow(IntPtr hWnd, int nCmdShow);


        [DllImport("user32.dll")]
        private static extern bool SetForegroundWindow(IntPtr hWnd);

        [DllImport("user32.dll")]
        private static extern bool BringWindowToTop(IntPtr hWnd);

        [DllImport("user32.dll")]
        private static extern IntPtr SetActiveWindow(IntPtr hWnd);

        [DllImport("user32.dll")]
        private static extern bool AttachThreadInput(int idAttach, int idAttachTo, bool fAttach);

        [DllImport("kernel32.dll")]
        private static extern int GetCurrentThreadId();

        [DllImport("user32.dll")]
        private static extern IntPtr GetForegroundWindow();

        [DllImport("user32.dll")]
        private static extern void keybd_event(byte bVk, byte bScan, uint dwFlags, IntPtr dwExtraInfo);

        public const int SW_SHOW = 5;
        public const int SW_HIDE = 0;
        public const int SW_RESTORE = 9;

        public sealed class WindowInfo
        {
            public IntPtr Handle { get; set; }
            public int Pid { get; set; }
            public string Title { get; set; }
            public string ClassName { get; set; }
            public bool Visible { get; set; }
        }

        public static bool Visible(IntPtr hwnd) { return IsWindowVisible(hwnd); }

        public static List<WindowInfo> EnumerateTopLevelWindows(bool visibleOnly)
        {
            var list = new List<WindowInfo>();
            EnumWindows(delegate(IntPtr h, IntPtr l)
            {
                try
                {
                    if (visibleOnly && !IsWindowVisible(h)) return true;
                    int pid;
                    GetWindowThreadProcessId(h, out pid);
                    var t = new StringBuilder(512);
                    Win32Native.GetWindowText(h, t, 512);
                    var c = new StringBuilder(256);
                    GetClassName(h, c, 256);
                    list.Add(new WindowInfo { Handle = h, Pid = pid, Title = t.ToString(), ClassName = c.ToString(), Visible = IsWindowVisible(h) });
                }
                catch { }
                return true;
            }, IntPtr.Zero);
            return list;
        }

        public static IntPtr CurrentForeground() { return GetForegroundWindow(); }

        public static bool ActivateWindow(IntPtr hwnd, int timeoutMs)
        {
            if (hwnd == IntPtr.Zero) return false;
            IntPtr origFg = GetForegroundWindow();
            int curThread = GetCurrentThreadId();
            int origPid;
            int fgThread = (int)GetWindowThreadProcessId(origFg, out origPid);
            int targetPid;
            int targetThread = (int)GetWindowThreadProcessId(hwnd, out targetPid);

            if (IsIconic(hwnd)) ShowWindow(hwnd, SW_RESTORE);

            // Brief ALT tap grants foreground-switch permission; attach input as extra compatibility.
            keybd_event(0x12, 0, 0, IntPtr.Zero);
            keybd_event(0x12, 0, 2, IntPtr.Zero);

            bool attachedFg = fgThread != 0 && fgThread != curThread && AttachThreadInput(curThread, fgThread, true);
            bool attachedTarget = targetThread != 0 && targetThread != curThread && AttachThreadInput(curThread, targetThread, true);
            bool result = false;
            try
            {
                result = SetForegroundWindow(hwnd);
                BringWindowToTop(hwnd);
                SetActiveWindow(hwnd);
            }
            finally
            {
                if (attachedFg) AttachThreadInput(curThread, fgThread, false);
                if (attachedTarget) AttachThreadInput(curThread, targetThread, false);
            }

            DateTime end = DateTime.UtcNow.AddMilliseconds(timeoutMs);
            while (DateTime.UtcNow < end)
            {
                if (GetForegroundWindow() == hwnd) return result;
                Thread.Sleep(25);
            }
            return GetForegroundWindow() == hwnd;
        }

        public static void SendWinS()
        {
            keybd_event(0x5B, 0, 0, IntPtr.Zero);
            keybd_event(0x53, 0, 0, IntPtr.Zero);
            keybd_event(0x53, 0, 2, IntPtr.Zero);
            keybd_event(0x5B, 0, 2, IntPtr.Zero);
        }

        public static void SendEscape()
        {
            keybd_event(0x1B, 0, 0, IntPtr.Zero);
            keybd_event(0x1B, 0, 2, IntPtr.Zero);
        }

        public static void TypeAsciiAndEnter(string text)
        {
            if (text != null)
            {
                foreach (char raw in text)
                {
                    char c = char.ToUpperInvariant(raw);
                    if (c < 32 || c > 126) continue;
                    byte vk = (byte)c;
                    bool shift = char.IsUpper(raw);
                    if (shift) keybd_event(0x10, 0, 0, IntPtr.Zero);
                    keybd_event(vk, 0, 0, IntPtr.Zero);
                    keybd_event(vk, 0, 2, IntPtr.Zero);
                    if (shift) keybd_event(0x10, 0, 2, IntPtr.Zero);
                    Thread.Sleep(25);
                }
            }
            keybd_event(0x0D, 0, 0, IntPtr.Zero);
            keybd_event(0x0D, 0, 2, IntPtr.Zero);
        }
    }
}
