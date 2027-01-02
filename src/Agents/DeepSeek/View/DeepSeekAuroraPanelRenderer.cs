using System;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Text;
using AiQuotaPet.Contracts;
using AiQuotaPet.Presentation;

namespace AiQuotaPet.Agents.DeepSeek.View
{
    /// <summary>Offscreen deep-sea aurora panel for the deepseek-aurora renderer; caller maps it onto the panel quad.</summary>
    public static class DeepSeekAuroraPanelRenderer
    {
        public static Bitmap BuildPanel(float logicalW, float logicalH, string balanceText, string todayText, bool lowAccent, PanelStyleSpec style)
        {
            if (logicalW < 40f || logicalH < 24f) return null;
            int pw = Math.Max(64, (int)Math.Round(logicalW * 2f));
            int ph = Math.Max(32, (int)Math.Round(logicalH * 2f));
            var bmp = new Bitmap(pw, ph, System.Drawing.Imaging.PixelFormat.Format32bppArgb);
            using (Graphics g = Graphics.FromImage(bmp))
            {
                g.Clear(Color.Transparent);
                g.SmoothingMode = SmoothingMode.AntiAlias;
                g.InterpolationMode = InterpolationMode.HighQualityBicubic;
                g.PixelOffsetMode = PixelOffsetMode.HighQuality;
                g.TextRenderingHint = TextRenderingHint.AntiAlias;
                float k = pw / logicalW;
                g.ScaleTransform(k, k);

                float marginX = style != null && style.MarginX.HasValue ? style.MarginX.Value : 30f;
                if (marginX < 12f || marginX > logicalW * 0.2f) marginX = 30f;
                float row1Y = (style != null && style.Row1YFrac.HasValue ? style.Row1YFrac.Value : 0.30f) * logicalH;
                float row2Y = (style != null && style.Row2YFrac.HasValue ? style.Row2YFrac.Value : 0.70f) * logicalH;
                float labelSize = style != null && style.LabelFontSize.HasValue ? style.LabelFontSize.Value : 29f;
                float valueSize = style != null && style.ValueFontSize.HasValue ? style.ValueFontSize.Value : 58f;
                Color labelColor = ParseHex(style != null ? style.LabelColorHex : null, Color.FromArgb(255, 226, 246, 255));
                Color valueTop = ParseHex(style != null ? style.ValueTopHex : null, Color.FromArgb(255, 247, 253, 255));
                Color valueBottom = ParseHex(style != null ? style.ValueBottomHex : null, Color.FromArgb(255, 143, 230, 255));
                Color accent = ParseHex(style != null ? style.AccentColorHex : null, Color.FromArgb(255, 124, 235, 255));

                DrawGlassBackground(g, logicalW, logicalH);

                using (var labelFont = new Font("Microsoft YaHei UI", labelSize, FontStyle.Bold, GraphicsUnit.Pixel))
                {
                    DrawAuroraRow(g, labelFont, "余额", string.IsNullOrEmpty(balanceText) ? "—" : balanceText, row1Y,
                        logicalW, marginX, valueSize, labelColor, valueTop, valueBottom, lowAccent ? Color.FromArgb(255, 255, 196, 118) : accent);
                    DrawAuroraRow(g, labelFont, "今日已记", string.IsNullOrEmpty(todayText) ? "—" : todayText, row2Y,
                        logicalW, marginX, valueSize, labelColor, valueTop, valueBottom, accent);
                }
            }
            return bmp;
        }

        private static void DrawGlassBackground(Graphics g, float w, float h)
        {
            float inset = 7f;
            using (var outer = DrawUtil.RoundRect(inset - 2f, inset - 2f, w - (inset - 2f) * 2f, h - (inset - 2f) * 2f, 18f))
            using (var glowPen = new Pen(Color.FromArgb(36, 90, 210, 255), 5f))
            {
                g.DrawPath(glowPen, outer);
            }
            using (var body = DrawUtil.RoundRect(inset, inset, w - inset * 2f, h - inset * 2f, 15f))
            using (var fill = new LinearGradientBrush(new PointF(0, inset), new PointF(0, h - inset),
                Color.FromArgb(96, 14, 38, 76), Color.FromArgb(128, 5, 16, 38)))
            using (var rim = new Pen(Color.FromArgb(110, 104, 226, 255), 1.6f))
            {
                g.FillPath(fill, body);
                g.DrawPath(rim, body);
            }
            using (var inner = DrawUtil.RoundRect(inset + 5f, inset + 5f, w - (inset + 5f) * 2f, h - (inset + 5f) * 2f, 11f))
            using (var innerPen = new Pen(Color.FromArgb(36, 150, 232, 255), 1f))
            {
                g.DrawPath(innerPen, inner);
            }
        }

        private static void DrawAuroraRow(Graphics g, Font labelFont, string label, string amount, float centerY,
            float w, float marginX, float valueSize, Color labelColor, Color valueTop, Color valueBottom, Color accent)
        {
            SizeF labelSz = g.MeasureString(label, labelFont, new SizeF(10000f, 1000f), StringFormat.GenericTypographic);
            float dotR = 5.5f;
            float pillX = marginX;
            float pillH = labelFont.Size + 20f;
            float pillW = 14f + dotR * 2f + 11f + labelSz.Width + 18f;
            float pillY = centerY - pillH * 0.5f;

            using (var pill = DrawUtil.RoundRect(pillX, pillY, pillW, pillH, pillH * 0.5f))
            using (var pillFill = new LinearGradientBrush(new PointF(pillX, pillY), new PointF(pillX + pillW, pillY),
                Color.FromArgb(150, 20, 68, 114), Color.FromArgb(120, 10, 34, 70)))
            using (var pillBorder = new Pen(Color.FromArgb(145, 100, 218, 255), 1.4f))
            {
                g.FillPath(pillFill, pill);
                g.DrawPath(pillBorder, pill);
            }

            float dotCx = pillX + 14f + dotR;
            using (var halo = new SolidBrush(Color.FromArgb(40, accent.R, accent.G, accent.B)))
            using (var dotBrush = new SolidBrush(accent))
            {
                g.FillEllipse(halo, dotCx - dotR - 4.5f, centerY - dotR - 4.5f, (dotR + 4.5f) * 2f, (dotR + 4.5f) * 2f);
                g.FillEllipse(dotBrush, dotCx - dotR, centerY - dotR, dotR * 2f, dotR * 2f);
            }

            float textX = dotCx + dotR + 11f;
            using (var fmt = (StringFormat)StringFormat.GenericTypographic.Clone())
            using (var shadow = new SolidBrush(Color.FromArgb(170, 0, 8, 22)))
            using (var fg = new SolidBrush(labelColor))
            {
                fmt.Alignment = StringAlignment.Near;
                fmt.LineAlignment = StringAlignment.Center;
                fmt.FormatFlags |= StringFormatFlags.NoWrap;
                var r = new RectangleF(textX, centerY - 50f, 1000f, 100f);
                var rs = new RectangleF(textX + 1.5f, centerY - 50f + 2f, 1000f, 100f);
                g.DrawString(label, labelFont, shadow, rs, fmt);
                g.DrawString(label, labelFont, fg, r, fmt);
            }

            float valueRight = w - marginX;
            float leftLimit = pillX + pillW + 16f;
            float availW = Math.Max(40f, valueRight - leftLimit);
            float size = valueSize;
            using (var baseFont = new Font("Segoe UI", valueSize, FontStyle.Bold, GraphicsUnit.Pixel))
            {
                SizeF raw = g.MeasureString(amount, baseFont, new SizeF(10000f, 1000f), StringFormat.GenericTypographic);
                if (raw.Width > availW && raw.Width > 0.01f)
                    size = Math.Max(20f, valueSize * (availW / raw.Width));
            }

            using (var vf = new Font("Segoe UI", size, FontStyle.Bold, GraphicsUnit.Pixel))
            using (var fmt = (StringFormat)StringFormat.GenericTypographic.Clone())
            {
                fmt.Alignment = StringAlignment.Far;
                fmt.LineAlignment = StringAlignment.Center;
                fmt.FormatFlags |= StringFormatFlags.NoWrap;
                SizeF measured = g.MeasureString(amount, vf, new SizeF(10000f, 1000f), StringFormat.GenericTypographic);
                var r = new RectangleF(valueRight - 1000f, centerY - 60f, 1000f, 120f);
                if (amount == "—")
                {
                    using (var dim = new SolidBrush(Color.FromArgb(225, 185, 220, 236)))
                        g.DrawString(amount, vf, dim, r, fmt);
                    return;
                }

                using (var glow = new SolidBrush(Color.FromArgb(28, 90, 225, 255)))
                {
                    float gx = 2.4f, gy = 2.4f;
                    var r1 = new RectangleF(r.X - gx, r.Y, r.Width, r.Height);
                    var r2 = new RectangleF(r.X + gx, r.Y, r.Width, r.Height);
                    var r3 = new RectangleF(r.X, r.Y - gy, r.Width, r.Height);
                    var r4 = new RectangleF(r.X, r.Y + gy, r.Width, r.Height);
                    g.DrawString(amount, vf, glow, r1, fmt);
                    g.DrawString(amount, vf, glow, r2, fmt);
                    g.DrawString(amount, vf, glow, r3, fmt);
                    g.DrawString(amount, vf, glow, r4, fmt);
                }
                using (var shadow = new SolidBrush(Color.FromArgb(215, 0, 8, 22)))
                {
                    var rs = new RectangleF(r.X + 2f, r.Y + 3.2f, r.Width, r.Height);
                    g.DrawString(amount, vf, shadow, rs, fmt);
                }
                using (var gb = new LinearGradientBrush(new PointF(0, centerY - size * 0.58f), new PointF(0, centerY + size * 0.58f), valueTop, valueBottom))
                {
                    g.DrawString(amount, vf, gb, r, fmt);
                }
            }
        }

        private static Color ParseHex(string hex, Color fallback)
        {
            if (string.IsNullOrEmpty(hex)) return fallback;
            try { return ColorTranslator.FromHtml(hex.StartsWith("#", StringComparison.Ordinal) ? hex : "#" + hex); }
            catch { return fallback; }
        }
    }
}
