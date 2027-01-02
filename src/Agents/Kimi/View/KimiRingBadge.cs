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

        protected override void PaintFace(Graphics g, Image art, bool missing)
        {
            using (var rim = new LinearGradientBrush(new Rectangle(-70, -70, 140, 140),
                                                     RGB(0xFCFBFF), RGB(0xA8A4BD), 60f))
                g.FillEllipse(rim, -70, -70, 140, 140);
            Disc(g, RGB(0xE4E3F0), 67);
            Disc(g, RGB(missing ? 0xCFD2DF : 0xFAF9FF), 59);
            if (missing || art == null) return;
            using (var circle = new GraphicsPath())
            {
                circle.AddEllipse(-59, -59, 118, 118);
                var state = g.Save();
                g.SetClip(circle);
                g.DrawImage(art, -65, -65, 130, 130);
                Disc(g, Color.FromArgb(50, 244, 244, 255), 60);
                g.Restore(state);
            }
        }

        protected override GraphicsPath Shadow(double ratio)
        {
            if (!(ratio > 0)) return null;
            var path = new GraphicsPath();
            if (ratio >= 1) path.AddEllipse(-59, -59, 118, 118);
            else
            {
                // Each horizontal chord has exactly 'ratio' of its length in shadow.
                path.AddArc(-59, -59, 118, 118, 90, 180);
                float offset = (float)((2 * ratio - 1) * 59);
                float radius = Math.Abs(offset);
                if (radius < 0.001f) path.AddLine(0, -59, 0, 59);
                else path.AddArc(-radius, -59, radius * 2, 118, -90, Math.Sign(offset) * 180);
            }
            path.CloseFigure();
            return path;
        }
    }
}
