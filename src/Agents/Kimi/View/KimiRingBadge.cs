using System;
using System.Drawing;
using System.Drawing.Drawing2D;
using AiQuotaPet.Contracts;
using AiQuotaPet.Presentation;

namespace AiQuotaPet.Agents.Kimi.View
{
    internal sealed class KimiRingBadge : QuotaRing
    {
        public KimiRingBadge(IAssetSource assets) : base(assets, "rings/moon.png") { }
        protected override bool Moon { get { return true; } }

        private const float FaceRadius = 68.2f;

        protected override void PaintFace(Graphics g, Image art, bool missing)
        {
            if (missing) { Disc(g, RGB(0xCFD2DF), FaceRadius); return; }
            Disc(g, RGB(0xFAF9FF), 66f);
            if (art == null) return;
            using (var circle = new GraphicsPath())
            {
                circle.AddEllipse(-FaceRadius, -FaceRadius, FaceRadius * 2, FaceRadius * 2);
                var state = g.Save();
                g.SetClip(circle);
                const float artHalf = 74.5f;
                g.DrawImage(art, -artHalf, -artHalf, artHalf * 2, artHalf * 2);
                Disc(g, Color.FromArgb(50, 244, 244, 255), 66f);
                g.Restore(state);
            }
        }

        protected override GraphicsPath Shadow(double ratio)
        {
            if (!(ratio > 0)) return null;
            float faceR = FaceRadius;
            var path = new GraphicsPath();
            if (ratio >= 1) path.AddEllipse(-faceR, -faceR, faceR * 2, faceR * 2);
            else
            {
                // Each horizontal chord has exactly 'ratio' of its length in shadow.
                path.AddArc(-faceR, -faceR, faceR * 2, faceR * 2, 90, 180);
                float offset = (float)((2 * ratio - 1) * faceR);
                float radius = Math.Abs(offset);
                if (radius < 0.001f) path.AddLine(0, -faceR, 0, faceR);
                else path.AddArc(-radius, -faceR, radius * 2, faceR * 2, -90, Math.Sign(offset) * 180);
            }
            path.CloseFigure();
            return path;
        }
    }
}
