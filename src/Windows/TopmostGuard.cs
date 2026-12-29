using System;
using System.Collections.Generic;
using System.Drawing;
using System.Runtime.InteropServices;

namespace AiQuotaPet.Windows
{
    public sealed class TopWindowSnapshot
    {
        public IntPtr Handle { get; set; }
        public bool IsVisible { get; set; }
        public bool IsTopmost { get; set; }
        public Rectangle Bounds { get; set; }
    }

    public static class TopmostGuard
    {
        private const uint GW_HWNDNEXT = 2;
        private const int GWL_EXSTYLE = -20;
        private const int WS_EX_TOPMOST = 0x00000008;
        private static readonly IntPtr HwndTopmost = new IntPtr(-1);

        private const uint SwpNoSize = 0x0001;
        private const uint SwpNoMove = 0x0002;
        private const uint SwpNoActivate = 0x0010;
        private const uint SwpNoOwnerZOrder = 0x0200;

        [DllImport("user32.dll")]
        private static extern IntPtr GetTopWindow(IntPtr hWnd);

        [DllImport("user32.dll")]
        private static extern IntPtr GetWindow(IntPtr hWnd, uint uCmd);

        [DllImport("user32.dll", SetLastError = true)]
        private static extern bool SetWindowPos(IntPtr hWnd, IntPtr hWndInsertAfter, int x, int y, int cx, int cy, uint uFlags);

        [DllImport("user32.dll")]
        private static extern int GetWindowLong(IntPtr hWnd, int nIndex);

        [DllImport("user32.dll")]
        private static extern bool IsWindowVisible(IntPtr hWnd);

        [DllImport("user32.dll")]
        private static extern bool GetWindowRect(IntPtr hWnd, out Win32Native.RECT lpRect);

        [DllImport("user32.dll")]
        private static extern IntPtr WindowFromPoint(Win32Native.POINT point);

        [DllImport("user32.dll")]
        private static extern IntPtr GetForegroundWindow();

        public static bool ShouldReassertTopmost(IList<TopWindowSnapshot> windowsTopFirst, IntPtr petHwnd, Rectangle petBounds)
        {
            if (windowsTopFirst == null || petHwnd == IntPtr.Zero) return false;
            int petIndex = -1;
            for (int i = 0; i < windowsTopFirst.Count; i++)
            {
                if (windowsTopFirst[i] != null && windowsTopFirst[i].Handle == petHwnd)
                {
                    petIndex = i;
                    break;
                }
            }
            if (petIndex <= 0) return false; // Already highest or not enumerated in top chain.

            for (int i = 0; i < petIndex; i++)
            {
                var w = windowsTopFirst[i];
                if (w == null || w.Handle == petHwnd || !w.IsVisible || w.IsTopmost) continue;
                if (w.Bounds.Width <= 0 || w.Bounds.Height <= 0) continue;
                if (w.Bounds.IntersectsWith(petBounds)) return true;
            }
            return false;
        }

        public static bool ReassertTopmostNoActivate(IntPtr hwnd)
        {
            if (hwnd == IntPtr.Zero || !IsWindowVisible(hwnd)) return false;
            return SetWindowPos(hwnd, HwndTopmost, 0, 0, 0, 0, SwpNoMove | SwpNoSize | SwpNoActivate | SwpNoOwnerZOrder);
        }

        public static bool MaintainIfCoveredByNonTopmost(IntPtr hwnd)
        {
            if (hwnd == IntPtr.Zero || !IsWindowVisible(hwnd)) return false;
            Win32Native.RECT rc;
            if (!GetWindowRect(hwnd, out rc)) return false;
            var bounds = Rectangle.FromLTRB(rc.left, rc.top, rc.right, rc.bottom);

            var chain = CollectWindowChain(hwnd);
            if (!ShouldReassertTopmost(chain, hwnd, bounds)) return false;
            return ReassertTopmostNoActivate(hwnd);
        }

        private static List<TopWindowSnapshot> CollectWindowChain(IntPtr stopAtHwnd)
        {
            var list = new List<TopWindowSnapshot>();
            IntPtr cur = GetTopWindow(IntPtr.Zero);
            int guard = 0;
            while (cur != IntPtr.Zero && guard++ < 1000)
            {
                try
                {
                    Win32Native.RECT r;
                    GetWindowRect(cur, out r);
                    list.Add(new TopWindowSnapshot
                    {
                        Handle = cur,
                        IsVisible = IsWindowVisible(cur),
                        IsTopmost = (GetWindowLong(cur, GWL_EXSTYLE) & WS_EX_TOPMOST) != 0,
                        Bounds = Rectangle.FromLTRB(r.left, r.top, r.right, r.bottom)
                    });
                }
                catch { }

                if (cur == stopAtHwnd)
                {
                    cur = IntPtr.Zero; // Enough: we only need entries above pet; pet entry appended below if needed.
                    // Pet is last in collected list if it was reached; break directly:
                    break;
                }
                cur = GetWindow(cur, GW_HWNDNEXT);
            }
            // If we never reached stopAtHwnd in chain, petIndex won't be found and ShouldReassert returns false.
            return list;
        }

        public static bool IsTopmostStyleSet(IntPtr hwnd)
        {
            return hwnd != IntPtr.Zero && (GetWindowLong(hwnd, GWL_EXSTYLE) & WS_EX_TOPMOST) != 0;
        }

        public static IntPtr HitTestWindowAtPoint(Point screenPoint)
        {
            return WindowFromPoint(new Win32Native.POINT(screenPoint.X, screenPoint.Y));
        }

        public static IntPtr GetForegroundWindowHwnd()
        {
            return GetForegroundWindow();
        }
    }
}
