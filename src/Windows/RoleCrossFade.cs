using System;
using System.Drawing;

namespace AiQuotaPet.Windows
{
    public static class RoleCrossFade
    {
        public const double TotalMs = 200.0;
        public const double OldFadeOutMs = 110.0;
        public const double NewFadeInStartMs = 75.0;
        public const double NewFadeInDurationMs = 125.0;

        public static void Evaluate(double elapsedMs, out float oldAlpha, out float newAlpha, out bool finished)
        {
            if (elapsedMs < 0) elapsedMs = 0;
            if (elapsedMs >= TotalMs)
            {
                oldAlpha = 0f;
                newAlpha = 1f;
                finished = true;
                return;
            }
            finished = false;
            oldAlpha = (float)(1.0 - Clamp01(elapsedMs / OldFadeOutMs));
            newAlpha = (float)Clamp01((elapsedMs - NewFadeInStartMs) / NewFadeInDurationMs);
        }

        public static Rectangle ComputeUnion(Rectangle a, Rectangle b)
        {
            return Rectangle.Union(a, b);
        }

        public static Rectangle LocalDestination(Rectangle sourceScreenRect, Rectangle unionScreenRect)
        {
            return new Rectangle(sourceScreenRect.X - unionScreenRect.X, sourceScreenRect.Y - unionScreenRect.Y, sourceScreenRect.Width, sourceScreenRect.Height);
        }

        private static double Clamp01(double v)
        {
            if (v < 0) return 0;
            if (v > 1) return 1;
            return v;
        }
    }
}
