using System;
using System.Drawing;

namespace AiQuotaPet.Windows
{
    public static class DockSnap
    {
        public static string ResolveDropTarget(string currentDockMode, int left, int top, int width, int height, Rectangle workArea)
        {
            if (currentDockMode == "none") return "none";
            int centerX = left + width / 2;
            return centerX < workArea.Left + workArea.Width / 2 ? "left" : "right";
        }

        public static Point GetDockCornerPosition(string dockMode, int width, int height, Rectangle workArea, int marginX = 8, int bottomMargin = 4)
        {
            int x = dockMode == "left" ? workArea.Left + marginX : workArea.Right - width - marginX;
            int y = workArea.Bottom - height - bottomMargin;
            return new Point(x, y);
        }

        public static Point ResolveFreeDropPosition(int left, int top, int width, int height, Rectangle workArea)
        {
            int x = Clamp(left, workArea.Left, workArea.Right - width);
            int y = Clamp(top, workArea.Top, workArea.Bottom - height);
            return new Point(x, y);
        }

        public static Point InterpolateCubicEaseOut(Point from, Point to, double progress)
        {
            double t = progress < 0.0 ? 0.0 : (progress > 1.0 ? 1.0 : progress);
            double e = 1.0 - Math.Pow(1.0 - t, 3.0);
            int x = (int)Math.Round(from.X + (to.X - from.X) * e);
            int y = (int)Math.Round(from.Y + (to.Y - from.Y) * e);
            return new Point(x, y);
        }

        private static int Clamp(int value, int min, int max)
        {
            if (max < min) return min;
            return value < min ? min : (value > max ? max : value);
        }
    }
}
