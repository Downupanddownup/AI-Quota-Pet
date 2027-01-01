using System;
using System.Drawing;
using AiQuotaPet.Contracts;

namespace AiQuotaPet.Windows
{
    public sealed class SkinSizeInfo
    {
        public int CanvasWidth { get; set; }
        public int CanvasHeight { get; set; }
        public int WindowWidth { get; set; }
        public int WindowHeight { get; set; }
        public float BodyCenterX { get; set; }
        public float BodyBottomY { get; set; }
        public float ActionMarginX { get; set; }
        public float ScaleX { get; set; }
        public float ScaleY { get; set; }
        public bool Mirror { get; set; }

        public float CenterOffsetInWindowPx { get { return Mirror ? (CanvasWidth - BodyCenterX) * ScaleX : BodyCenterX * ScaleX; } }
        public float BodyBottomOffsetInWindowPx { get { return BodyBottomY * ScaleY; } }
        public float LeftOuterExtentPx(int marginX) { return CenterOffsetInWindowPx + ActionMarginX * ScaleX + marginX; }
        public float RightOuterExtentPx(int marginX) { return (WindowWidth - CenterOffsetInWindowPx) + ActionMarginX * ScaleX + marginX; }

        public Point BodyAnchorOnScreen(Point windowPos)
        {
            return new Point((int)Math.Round(windowPos.X + CenterOffsetInWindowPx), (int)Math.Round(windowPos.Y + BodyBottomOffsetInWindowPx));
        }
    }

    public static class SkinGeometry
    {
        public static SkinSizeInfo ComputeSize(SkinDescriptor skin, int sizePx, bool mirror)
        {
            int cw = skin.CanvasWidth > 0 ? skin.CanvasWidth : 1717;
            int ch = skin.CanvasHeight > 0 ? skin.CanvasHeight : 1373;
            int wh, ww;
            if (skin.UseBodyHeightScale && skin.BodyBottomY > skin.BodyTopY)
            {
                double targetBody = sizePx * 960.0 / 1024.0;
                double scale = targetBody / (skin.BodyBottomY - skin.BodyTopY);
                wh = Math.Max(1, (int)Math.Round(ch * scale));
                ww = Math.Max(1, (int)Math.Round(cw * scale));
            }
            else
            {
                wh = sizePx;
                ww = Math.Max(1, (int)Math.Round(wh * (double)cw / ch));
            }
            return new SkinSizeInfo
            {
                CanvasWidth = cw,
                CanvasHeight = ch,
                WindowWidth = ww,
                WindowHeight = wh,
                BodyCenterX = skin.BodyCenterX,
                BodyBottomY = skin.BodyBottomY,
                ActionMarginX = Math.Max(0, skin.ActionMarginX),
                ScaleX = (float)(ww / (double)cw),
                ScaleY = (float)(wh / (double)ch),
                Mirror = mirror
            };
        }

        public static SkinSizeInfo ComputeSizeFromFrame(CharacterFrame f, int sizePx)
        {
            var d = new SkinDescriptor
            {
                CanvasWidth = f.CanvasWidth,
                CanvasHeight = f.CanvasHeight,
                BodyCenterX = f.BodyCenterX,
                BodyTopY = f.BodyTopY,
                BodyBottomY = f.BodyBottomY,
                UseBodyHeightScale = f.UseBodyHeightScale,
                ActionMarginX = f.ActionMarginX
            };
            return ComputeSize(d, sizePx, f.Mirror);
        }

        public static bool ResolveMirrorForRenderer(string renderer, string dockMode, bool flip)
        {
            if (string.Equals(renderer, "kimi-default", StringComparison.Ordinal))
                return (dockMode == "right") ^ flip;
            return (dockMode == "left") ^ flip;
        }

        public static Point ComputeCenterDockPosition(SkinSizeInfo current, double maxLeftExtentPx, double maxRightExtentPx,
            string dockMode, Rectangle workArea, int marginX, int bottomMargin)
        {
            double minCenterX = workArea.Left + maxLeftExtentPx;
            double maxCenterX = workArea.Right - maxRightExtentPx;
            double anchorX;
            if (minCenterX <= maxCenterX)
            {
                anchorX = dockMode == "left" ? minCenterX : maxCenterX;
            }
            else
            {
                double curMinX = workArea.Left + current.LeftOuterExtentPx(marginX);
                double curMaxX = workArea.Right - current.RightOuterExtentPx(marginX);
                if (curMinX <= curMaxX)
                    anchorX = dockMode == "left" ? curMinX : curMaxX;
                else
                    anchorX = workArea.Left + workArea.Width / 2.0;
            }
            int x = (int)Math.Round(anchorX - current.CenterOffsetInWindowPx);
            int y = (int)Math.Round((workArea.Bottom - bottomMargin) - current.BodyBottomOffsetInWindowPx);
            return new Point(x, y);
        }

        public static Point ComputeFreeWindowPosition(SkinSizeInfo current, Rectangle workArea, int? expectedAnchorX, int? expectedAnchorY)
        {
            int x, y;
            if (expectedAnchorX.HasValue && expectedAnchorY.HasValue)
            {
                x = (int)Math.Round(expectedAnchorX.Value - current.CenterOffsetInWindowPx);
                y = (int)Math.Round(expectedAnchorY.Value - current.BodyBottomOffsetInWindowPx);
            }
            else
            {
                x = workArea.Right - current.WindowWidth - 8;
                y = workArea.Bottom - current.WindowHeight - 4;
            }
            return DockSnap.ResolveFreeDropPosition(x, y, current.WindowWidth, current.WindowHeight, workArea);
        }

        public static Rectangle WindowBoundsForSkin(SkinSizeInfo current, string dockMode, string alignMode,
            double maxLeftExtentPx, double maxRightExtentPx, Rectangle workArea, int? expectedAnchorX, int? expectedAnchorY)
        {
            if (dockMode == "none")
            {
                var p = ComputeFreeWindowPosition(current, workArea, expectedAnchorX, expectedAnchorY);
                return new Rectangle(p.X, p.Y, current.WindowWidth, current.WindowHeight);
            }
            Point pos = ComputeCenterDockPosition(current, maxLeftExtentPx, maxRightExtentPx, dockMode, workArea, 8, 0);
            if (alignMode == "edge")
            {
                int edgeX = DockSnap.GetDockCornerPosition(dockMode, current.WindowWidth, current.WindowHeight, workArea, 8, 0).X;
                return new Rectangle(edgeX, pos.Y, current.WindowWidth, current.WindowHeight);
            }
            return new Rectangle(pos.X, pos.Y, current.WindowWidth, current.WindowHeight);
        }
    }
}
