using System;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.Drawing.Text;
using System.Globalization;

namespace AiQuotaPet.Agents.Kimi.View
{
    public sealed class RingBadgeData
    {
        public double P5h;           // remaining 5h percent, NaN = unknown
        public double P7d;
        public double MinTo5hReset;
        public double P7dResetMin;
        public bool Stale;

        public RingBadgeData(double p5h, double p7d, double min5h, double min7d, bool stale)
        {
            P5h = p5h; P7d = p7d; MinTo5hReset = min5h; P7dResetMin = min7d; Stale = stale;
        }

        public bool Has5h { get { return !double.IsNaN(P5h); } }
        public bool Has7d { get { return !double.IsNaN(P7d); } }
    }

    public sealed class RingBadgeGeom
    {
        public int BitmapW, BitmapH;
        public float RingCx, RingCy, DiaOut, WOut, WIn, RIn, HoleDia, FontPct;
        public string Big, Tag, Big2, Tag2;
        public bool Dim5h, Dim7d;
        public double Frac5h, Frac7d, Frac5hTime;
    }

    public static class KimiRingBadge
    {
        public const int SS = 4;
        public const float DiaOut = 282f, WOut = 20f, WIn = 12f, RIn = 125f, BandW = 28f;
        public const float RimR = 138.5f, RimW = 1.5f, InnerRimR = 111.5f, InnerRimW = 1.2f;
        public const float Cx = 13f, Cy = 138f;
        public const float BoundsL = -133f, BoundsT = -8f, BoundsR = 159f, BoundsB = 284f;
        public const float CenterDiscR = 108f;
        public const float L5hX = Cx, L5hY = Cy;

        public static readonly Color BandFill = Color.FromArgb(255, 24, 31, 52);
        public static readonly Color CenterDiscFill = Color.FromArgb(255, 247, 250, 253);
        public static readonly Color CenterTextCol = Color.FromArgb(255, 24, 32, 52);
        public static readonly Color CenterDimCol = Color.FromArgb(255, 105, 118, 145);
        public static readonly Color TrackCol = Color.FromArgb(80, 168, 192, 226);
        public static readonly Color Col5h = Color.FromArgb(255, 126, 200, 255);
        public static readonly Color TickOutline = Color.FromArgb(210, 13, 18, 30);
        public static readonly Color TickCore = Color.FromArgb(250, 247, 250, 255);
        public static readonly Color RimCol = Color.FromArgb(150, 198, 214, 236);

        private static readonly CultureInfo CI = CultureInfo.InvariantCulture;
        public static RingBadgeGeom LastGeom;

        public static string PctText(double pct)
        {
            if (double.IsNaN(pct)) return "--";
            double v = pct < 0.0 ? 0.0 : (pct > 100.0 ? 100.0 : pct);
            return Math.Round(v).ToString("0", CI) + "%";
        }

        public static string Countdown5h(double minutes)
        {
            if (double.IsNaN(minutes) || minutes < 0.0) return "--";
            long m = (long)Math.Round(minutes);
            if (m > 99L * 60L + 59L) m = 99L * 60L + 59L;
            return (m / 60L).ToString("0", CI) + ":" + (m % 60L).ToString("00", CI);
        }

        private static double Clamp01(double v) { return v < 0.0 ? 0.0 : (v > 1.0 ? 1.0 : v); }

        public static RingBadgeGeom Measure(RingBadgeData d)
        {
            var gm = new RingBadgeGeom { DiaOut = DiaOut, WOut = WOut, WIn = WIn, RIn = RIn, HoleDia = 2f * CenterDiscR };
            gm.Dim5h = d.Stale || !d.Has5h;
            gm.Dim7d = d.Stale || !d.Has7d;
            gm.Frac5h = d.Has5h ? Clamp01((100.0 - d.P5h) / 100.0) : 0.0;
            gm.Frac5hTime = (!double.IsNaN(d.MinTo5hReset) && d.MinTo5hReset >= 0.0) ? Clamp01(1.0 - d.MinTo5hReset / 300.0) : -1.0;
            gm.Big = d.Has5h ? PctText(100.0 - d.P5h) : Countdown5h(d.MinTo5hReset);
            gm.Tag = "";
            gm.FontPct = FitCenterFont(gm.Big, 84f, CenterDiscR * 2f - 24f);
            gm.BitmapW = (int)Math.Ceiling(BoundsR - BoundsL);
            gm.BitmapH = (int)Math.Ceiling(BoundsB - BoundsT);
            gm.RingCx = Cx - BoundsL;
            gm.RingCy = Cy - BoundsT;
            return gm;
        }

        public static Bitmap Render(RingBadgeData d)
        {
            var gm = Measure(d);
            using (var big = new Bitmap(gm.BitmapW * SS, gm.BitmapH * SS, PixelFormat.Format32bppArgb))
            {
                using (var g = Graphics.FromImage(big))
                {
                    g.SmoothingMode = SmoothingMode.HighQuality;
                    g.PixelOffsetMode = PixelOffsetMode.HighQuality;
                    g.InterpolationMode = InterpolationMode.HighQualityBicubic;
                    g.TextRenderingHint = TextRenderingHint.AntiAlias;
                    g.ScaleTransform((float)SS, (float)SS);
                    Paint(g, gm);
                }
                var fin = new Bitmap(gm.BitmapW, gm.BitmapH, PixelFormat.Format32bppArgb);
                using (var g = Graphics.FromImage(fin))
                {
                    g.CompositingMode = CompositingMode.SourceCopy;
                    g.SmoothingMode = SmoothingMode.HighQuality;
                    g.InterpolationMode = InterpolationMode.HighQualityBicubic;
                    g.PixelOffsetMode = PixelOffsetMode.HighQuality;
                    g.DrawImage(big, new Rectangle(0, 0, gm.BitmapW, gm.BitmapH), 0, 0, big.Width, big.Height, GraphicsUnit.Pixel);
                }
                LastGeom = gm;
                return fin;
            }
        }

        private static void Paint(Graphics g, RingBadgeGeom gm)
        {
            float cx = gm.RingCx, cy = gm.RingCy, rIn = gm.RIn;
            var boxIn = new RectangleF(cx - rIn, cy - rIn, rIn * 2f, rIn * 2f);
            using (var band = new Pen(BandFill, BandW)) g.DrawEllipse(band, boxIn);
            using (var cd = new SolidBrush(CenterDiscFill)) g.FillEllipse(cd, cx - CenterDiscR, cy - CenterDiscR, CenterDiscR * 2f, CenterDiscR * 2f);
            using (var p = new Pen(TrackCol, gm.WIn)) g.DrawEllipse(p, boxIn);
            if (!gm.Dim5h) DrawRemArc(g, boxIn, gm.WIn, gm.Frac5h, Col5h);
            if (gm.Frac5hTime >= 0.0) DrawTimeTick(g, cx, cy, rIn, gm.WIn, gm.Frac5hTime);
            using (var pr = new Pen(RimCol, RimW)) g.DrawEllipse(pr, cx - RimR, cy - RimR, RimR * 2f, RimR * 2f);
            using (var pir = new Pen(RimCol, InnerRimW)) g.DrawEllipse(pir, cx - InnerRimR, cy - InnerRimR, InnerRimR * 2f, InnerRimR * 2f);
            using (var fp = new Font("Arial", gm.FontPct, FontStyle.Bold, GraphicsUnit.Pixel))
                CenterText(g, gm.Big, fp, gm.Dim5h ? CenterDimCol : CenterTextCol, L5hX, L5hY);
        }

        private static GraphicsPath TextPath(string txt, Font f)
        {
            var p = new GraphicsPath();
            p.AddString(txt, f.FontFamily, (int)f.Style, f.Size, new PointF(0, 0), StringFormat.GenericTypographic);
            return p;
        }

        public static SizeF MeasureInk(string txt, Font f)
        {
            using (var p = TextPath(txt, f)) return p.GetBounds().Size;
        }

        private static float FitCenterFont(string txt, float baseSize, float maxWidth)
        {
            using (var f = new Font("Arial", baseSize, FontStyle.Bold, GraphicsUnit.Pixel))
            {
                float w = MeasureInk(txt, f).Width;
                return w > maxWidth && w > 1f ? baseSize * (maxWidth / w) : baseSize;
            }
        }

        private static void CenterText(Graphics g, string txt, Font f, Color col, float sx, float sy)
        {
            float cx = sx - BoundsL, cy = sy - BoundsT;
            using (var path = TextPath(txt, f))
            using (var m = new Matrix())
            {
                RectangleF b = path.GetBounds();
                m.Translate(cx - (b.X + b.Width / 2f), cy - (b.Y + b.Height / 2f));
                path.Transform(m);
                using (var fill = new SolidBrush(col)) g.FillPath(fill, path);
            }
        }

        private static void DrawRemArc(Graphics g, RectangleF box, float width, double frac, Color c)
        {
            if (frac <= 0.0) return;
            using (var p = new Pen(c, width))
            {
                p.StartCap = LineCap.Round;
                p.EndCap = LineCap.Round;
                if (frac >= 0.999) g.DrawEllipse(p, box);
                else g.DrawArc(p, box, -90f, (float)(360.0 * frac));
            }
        }

        private static void DrawTimeTick(Graphics g, float cx, float cy, float rIn, float win, double frac)
        {
            double ang = (-90.0 + 360.0 * frac) * Math.PI / 180.0;
            float ux = (float)Math.Cos(ang), uy = (float)Math.Sin(ang);
            float vx = -uy, vy = ux;
            float r0 = rIn - win / 2f - 4.5f, r1 = rIn + win / 2f + 4.5f;
            const float halfCore = 2.4f, halfKey = 3.5f;
            using (var kb = new SolidBrush(TickOutline))
                g.FillPolygon(kb, QuadPoints(cx, cy, ux, uy, vx, vy, r0, r1, halfKey));
            using (var cb = new SolidBrush(TickCore))
                g.FillPolygon(cb, QuadPoints(cx, cy, ux, uy, vx, vy, r0 + 0.3f, r1 - 0.3f, halfCore));
        }

        private static PointF[] QuadPoints(float cx, float cy, float ux, float uy, float vx, float vy, float r0, float r1, float hw)
        {
            return new[]
            {
                new PointF(cx + ux * r0 - vx * hw, cy + uy * r0 - vy * hw),
                new PointF(cx + ux * r1 - vx * hw, cy + uy * r1 - vy * hw),
                new PointF(cx + ux * r1 + vx * hw, cy + uy * r1 + vy * hw),
                new PointF(cx + ux * r0 + vx * hw, cy + uy * r0 + vy * hw)
            };
        }
    }
}
