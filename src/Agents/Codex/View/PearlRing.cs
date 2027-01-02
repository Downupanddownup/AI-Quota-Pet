using System.Drawing;
using System.Drawing.Drawing2D;
using AiQuotaPet.Contracts;
using AiQuotaPet.Presentation;

namespace AiQuotaPet.Agents.Codex.View
{
    internal sealed class PearlRing : QuotaRing
    {
        private readonly bool _warm;
        public PearlRing(IAssetSource assets, bool warm) : base(assets, "rings/horns.png") { _warm = warm; }
        protected override bool Moon { get { return false; } }

        protected override void PaintFace(Graphics g, Image art, bool missing)
        {
            using (var rim = new LinearGradientBrush(new Rectangle(-70, -70, 140, 140),
                                                     RGB(0xFFF8EF), RGB(0x807786), 60f))
                g.FillEllipse(rim, -70, -70, 140, 140);
            Disc(g, RGB(0xDDD5D6), 67);
            if (missing) { Disc(g, RGB(0xECECF0), 61); return; }
            Pearl(g, 61, -18, -28, 0xFFFEFB, 0xB6AABA);
            using (var inner = new LinearGradientBrush(new Rectangle(-60, -60, 120, 120),
                                                       Color.White, RGB(0xE4CED1), 68f))
                g.FillEllipse(inner, -58, -59, 116, 115);
            Pearl(g, 58, -16, -26, 0xFFFFFF, _warm ? 0xE7D4D1 : 0xD7CBD4);
            using (var light = new SolidBrush(Color.FromArgb(85, Color.White)))
                g.FillEllipse(light, -43, -52, 75, 51);
            if (art != null) g.DrawImage(art, new RectangleF(-66.5f, -66.5f, 133, 133));
            using (var top = new Pen(RGB(0xFFF9F3), 1.8f)) g.DrawArc(top, -60, -60, 120, 120, 200, 123);
            using (var bottom = new Pen(RGB(0xFFF6EC), 1.2f)) g.DrawArc(bottom, -57, -57, 114, 114, 52, 82);
        }

        private static void Pearl(Graphics g, int r, int x, int y, int center, int edge)
        {
            using (var path = new GraphicsPath())
            {
                path.AddEllipse(-r, -r, 2 * r, 2 * r);
                using (var brush = new PathGradientBrush(path))
                {
                    brush.CenterPoint = new PointF(x, y);
                    brush.CenterColor = RGB(center);
                    brush.SurroundColors = new[] { RGB(edge) };
                    g.FillPath(brush, path);
                }
            }
        }
    }
}
