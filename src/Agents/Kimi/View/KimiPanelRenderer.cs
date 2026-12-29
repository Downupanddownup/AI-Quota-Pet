using System;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.Drawing.Text;
using System.Globalization;

namespace AiQuotaPet.Agents.Kimi.View
{
    public sealed class PlanPairMetrics
    {
        public string UsedText, RemText;
        public float UsedFrac, LabelSize, NumSize;
        public float NumX1, NumX2, LabelRectCy, NumRectCy, BarCy, BarH, LabelTop, TickBottom;
    }

    public static class KimiPanelRenderer
    {
        private const float PanelMargin = 0.03f;
        private static readonly CultureInfo CI = CultureInfo.InvariantCulture;
        public static readonly Color PlanBarFill = Color.FromArgb(255, 255, 184, 107);
        public static readonly Color PlanBarTrack = Color.FromArgb(62, 175, 192, 224);
        public static readonly Color PlanBarTick = Color.FromArgb(250, 247, 249, 253);
        public static readonly Color PlanBarTickKeyline = Color.FromArgb(190, 15, 20, 30);

        public static float LabelSizeFor(Graphics g, float W, float H, string text)
        {
            float maxW = W * 0.84f;
            float size = H * 0.19f;
            using (var gtf = (StringFormat)StringFormat.GenericTypographic.Clone())
            {
                gtf.FormatFlags |= StringFormatFlags.NoWrap;
                while (size > 22f)
                {
                    using (var f = new Font("Microsoft YaHei UI", size, FontStyle.Bold, GraphicsUnit.Pixel))
                    {
                        SizeF s = g.MeasureString(text ?? "", f, new SizeF(10000, 10000), gtf);
                        if (s.Width <= maxW) return size;
                    }
                    size -= 1f;
                }
            }
            return 22f;
        }

        public static float DigitSizeFor(Graphics g, float W, float H, string txt, float signWidth, float suffixWidth)
        {
            float size = H * 0.48f, floorSize = H * 0.15f;
            float room = W * (1 - 2 * PanelMargin) - signWidth - suffixWidth;
            if (room < 8f) room = 8f;
            SizeF sd;
            using (var f = new Font("Arial", size, FontStyle.Bold, GraphicsUnit.Pixel)) sd = g.MeasureString(txt, f);
            for (int i = 0; i < 5 && sd.Width > room && size > floorSize; i++)
            {
                float next = size * (room / sd.Width);
                if (next < floorSize) next = floorSize;
                if (next >= size) break;
                size = next;
                using (var f = new Font("Arial", size, FontStyle.Bold, GraphicsUnit.Pixel)) sd = g.MeasureString(txt, f);
            }
            return size;
        }

        public static PlanPairMetrics MeasurePlanPair(Graphics g, float W, float H, double remainingPct)
        {
            var pm = new PlanPairMetrics();
            double rem = Math.Round(Math.Max(0.0, Math.Min(100.0, remainingPct)), 2);
            double used = Math.Round(100.0 - rem, 2);
            pm.RemText = rem.ToString("0.00", CI);
            pm.UsedText = used.ToString("0.00", CI);
            pm.UsedFrac = (float)(used / 100.0);
            pm.LabelSize = H * 0.195f;
            float baseNum = H * 0.25f;
            pm.NumX1 = W * 0.26f;
            pm.NumX2 = W * 0.74f;
            float D = pm.NumX2 - pm.NumX1;
            float minGap = W * (34f / 520f), margin = W * (24f / 520f);
            float w1, w2;
            using (var fb = new Font("Arial", baseNum, FontStyle.Bold, GraphicsUnit.Pixel))
            {
                w1 = g.MeasureString(pm.UsedText, fb, new SizeF(10000, 10000), StringFormat.GenericTypographic).Width;
                w2 = g.MeasureString(pm.RemText, fb, new SizeF(10000, 10000), StringFormat.GenericTypographic).Width;
            }
            float scale = 1f;
            if (w1 + w2 > 1f) scale = Math.Min(scale, 2f * (D - minGap) / (w1 + w2));
            if (w1 > 1f) scale = Math.Min(scale, 2f * (pm.NumX1 - margin) / w1);
            if (w2 > 1f) scale = Math.Min(scale, 2f * ((W - margin) - pm.NumX2) / w2);
            if (scale > 1f) scale = 1f;
            if (scale < 0.65f) scale = 0.65f;
            pm.NumSize = baseNum * scale;

            float hl = pm.LabelSize * 0.92f, hn = pm.NumSize * 0.74f;
            pm.BarH = H * 0.028f;
            float th = pm.BarH * 2.35f;
            float gap1 = H * 0.040f, gap2 = H * 0.065f;
            float totalH = hl + gap1 + hn + gap2 + th;
            float top = (H - totalH) / 2f - H * 0.035f;
            float labelInkY = top + hl / 2f;
            float numInkY = top + hl + gap1 + hn / 2f;
            float tickTop = top + hl + gap1 + hn + gap2;
            pm.LabelRectCy = labelInkY - pm.LabelSize * 0.045f;
            pm.NumRectCy = numInkY + pm.NumSize * 0.025f;
            pm.BarCy = tickTop + th / 2f;
            pm.LabelTop = top;
            pm.TickBottom = tickTop + th;
            return pm;
        }

        private static void DrawPairText(Graphics g, string txt, Font f, Color col, float cx, float rectCy, float boxW)
        {
            using (var sf = (StringFormat)StringFormat.GenericTypographic.Clone())
            using (var main = new SolidBrush(col))
            using (var shadow = new SolidBrush(Color.FromArgb(85, 0, 0, 0)))
            {
                sf.FormatFlags = StringFormatFlags.NoWrap | StringFormatFlags.NoClip;
                sf.Alignment = StringAlignment.Center;
                sf.LineAlignment = StringAlignment.Center;
                float boxH = f.Size * 1.8f;
                var r = new RectangleF(cx - boxW / 2f, rectCy - boxH / 2f, boxW, boxH);
                g.DrawString(txt, f, shadow, new RectangleF(r.X + 1f, r.Y + 1f, r.Width, r.Height), sf);
                g.DrawString(txt, f, main, r, sf);
            }
        }

        public static Bitmap BuildPlanPairPanel(int pw, int ph, double remainingPct, double elapsedFrac)
        {
            var panel = new Bitmap(pw, ph, PixelFormat.Format32bppArgb);
            using (var g = Graphics.FromImage(panel))
            {
                g.SmoothingMode = SmoothingMode.HighQuality;
                g.PixelOffsetMode = PixelOffsetMode.HighQuality;
                g.TextRenderingHint = TextRenderingHint.AntiAlias;
                float W = pw, H = ph;
                var pm = MeasurePlanPair(g, W, H, remainingPct);
                using (var fl = new Font("Microsoft YaHei UI", pm.LabelSize, FontStyle.Regular, GraphicsUnit.Pixel))
                using (var fb = new Font("Arial", pm.NumSize, FontStyle.Bold, GraphicsUnit.Pixel))
                {
                    DrawPairText(g, "已用 %", fl, Color.FromArgb(240, 255, 184, 107), pm.NumX1, pm.LabelRectCy, W * 0.46f);
                    DrawPairText(g, "剩余 %", fl, Color.FromArgb(255, 184, 196, 220), pm.NumX2, pm.LabelRectCy, W * 0.46f);
                    DrawPairText(g, pm.UsedText, fb, PlanBarFill, pm.NumX1, pm.NumRectCy, W * 0.44f);
                    DrawPairText(g, pm.RemText, fb, Color.FromArgb(255, 238, 243, 252), pm.NumX2, pm.NumRectCy, W * 0.44f);
                }
                DrawPlanBar(g, W, H, pm.BarCy, pm.UsedFrac, elapsedFrac);
            }
            return panel;
        }

        public static Bitmap BuildSinglePanel(int pw, int ph, string label, string sym, string suffix, string txt)
        {
            var panel = new Bitmap(pw, ph, PixelFormat.Format32bppArgb);
            using (var g = Graphics.FromImage(panel))
            {
                g.SmoothingMode = SmoothingMode.HighQuality;
                g.TextRenderingHint = TextRenderingHint.AntiAlias;
                float W = pw, H = ph;
                float fLabel = LabelSizeFor(g, W, H, label);
                using (var f = new Font("Microsoft YaHei UI", fLabel, FontStyle.Bold, GraphicsUnit.Pixel))
                using (var shadow = new SolidBrush(Color.FromArgb(150, 0, 0, 0)))
                using (var b = new SolidBrush(Color.FromArgb(235, 158, 182, 224)))
                using (var lsf = new StringFormat(StringFormatFlags.NoWrap | StringFormatFlags.NoClip))
                {
                    lsf.Alignment = StringAlignment.Center;
                    lsf.LineAlignment = StringAlignment.Center;
                    var lr = new RectangleF(0, -H * 0.01f, W, H * 0.22f);
                    g.DrawString(label, f, shadow, new RectangleF(lr.X + 1.2f, lr.Y + 1.2f, lr.Width, lr.Height), lsf);
                    g.DrawString(label, f, b, lr, lsf);
                }

                float fCur = H * 0.27f;
                using (var fc = new Font("Microsoft YaHei UI", fCur, FontStyle.Bold, GraphicsUnit.Pixel))
                using (var sh = new SolidBrush(Color.FromArgb(160, 0, 0, 0)))
                using (var bb = new SolidBrush(Color.FromArgb(255, 240, 246, 255)))
                using (var bc = new SolidBrush(Color.FromArgb(235, 158, 184, 230)))
                {
                    SizeF sc = g.MeasureString(sym ?? "", fc);
                    SizeF ssuf = g.MeasureString(suffix ?? "", fc);
                    float fBal = DigitSizeFor(g, W, H, txt, sc.Width, ssuf.Width);
                    SizeF sb, sbFull;
                    using (var f0 = new Font("Arial", H * 0.48f, FontStyle.Bold, GraphicsUnit.Pixel)) sbFull = g.MeasureString(txt, f0);
                    using (var fb = new Font("Arial", fBal, FontStyle.Bold, GraphicsUnit.Pixel))
                    {
                        sb = g.MeasureString(txt, fb);
                        float total = sb.Width + sc.Width + ssuf.Width;
                        float left = (W - total) / 2f;
                        float top = H * 0.40f + (sbFull.Height - sb.Height) * 0.5f;
                        g.DrawString(sym ?? "", fc, sh, left + 1.5f, top + sb.Height * 0.24f + 1.5f);
                        g.DrawString(txt, fb, sh, left + sc.Width + 1.5f, top + 1.5f);
                        g.DrawString(suffix ?? "", fc, sh, left + sc.Width + sb.Width + 1.5f, top + sb.Height * 0.24f + 1.5f);
                        g.DrawString(sym ?? "", fc, bc, left, top + sb.Height * 0.24f);
                        g.DrawString(txt, fb, bb, left + sc.Width, top);
                        g.DrawString(suffix ?? "", fc, bc, left + sc.Width + sb.Width, top + sb.Height * 0.24f);
                    }
                }
            }
            return panel;
        }

        public static double MonthRemainFracAt(DateTime? endUtc, DateTime nowUtc)
        {
            if (!endUtc.HasValue) return -1.0;
            try
            {
                DateTime end = endUtc.Value.ToUniversalTime();
                DateTime start = end.AddMonths(-1);
                double span = (end - start).TotalSeconds;
                if (span <= 0.0) return -1.0;
                double f = (end - nowUtc.ToUniversalTime()).TotalSeconds / span;
                return f < 0.0 ? 0.0 : (f > 1.0 ? 1.0 : f);
            }
            catch { return -1.0; }
        }

        private static GraphicsPath PillPath(float x, float y, float w, float h)
        {
            var p = new GraphicsPath();
            if (w < h) w = h;
            p.AddArc(x, y, h, h, 90f, 180f);
            p.AddArc(x + w - h, y, h, h, 270f, 180f);
            p.CloseFigure();
            return p;
        }

        private static void DrawPlanBar(Graphics g, float W, float H, float cy, double usedFrac, double elapsedFrac)
        {
            float bx0 = W * 0.105f, bx1 = W * 0.895f, bw = bx1 - bx0;
            float bh = H * 0.028f, by = cy - bh / 2f;
            using (var track = PillPath(bx0, by, bw, bh))
            using (var tb = new SolidBrush(PlanBarTrack)) g.FillPath(tb, track);

            if (usedFrac < 0.0) usedFrac = 0.0;
            if (usedFrac > 1.0) usedFrac = 1.0;
            float fw = (float)(bw * usedFrac);
            if (fw > 0.5f)
            {
                using (var fill = PillPath(bx0, by, fw, bh))
                using (var fb = new SolidBrush(PlanBarFill)) g.FillPath(fb, fill);
            }
            if (elapsedFrac >= 0.0)
            {
                if (elapsedFrac > 1.0) elapsedFrac = 1.0;
                float tx = bx0 + bw * (float)elapsedFrac;
                float tw = W * 0.0090f, th = bh * 2.35f;
                using (var kb = new SolidBrush(PlanBarTickKeyline))
                    g.FillRectangle(kb, tx - tw / 2f - 1.2f, cy - th / 2f - 1.0f, tw + 2.4f, th + 2.0f);
                using (var ib = new SolidBrush(PlanBarTick))
                    g.FillRectangle(ib, tx - tw / 2f, cy - th / 2f, tw, th);
            }
        }
    }
}
