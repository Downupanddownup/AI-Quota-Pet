using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Text;
using AiQuotaPet.Contracts;

namespace AiQuotaPet.Presentation
{
    public sealed class DrawSurface : IDrawSurface, System.IDisposable
    {
        private readonly Bitmap _bitmap;
        private readonly Graphics _graphics;

        public DrawSurface(Bitmap bitmap)
        {
            _bitmap = bitmap;
            _graphics = Graphics.FromImage(bitmap);
            _graphics.SmoothingMode = SmoothingMode.AntiAlias;
            _graphics.InterpolationMode = InterpolationMode.HighQualityBicubic;
            _graphics.PixelOffsetMode = PixelOffsetMode.HighQuality;
            _graphics.TextRenderingHint = TextRenderingHint.AntiAlias;
        }

        public Graphics Graphics { get { return _graphics; } }
        public int Width { get { return _bitmap.Width; } }
        public int Height { get { return _bitmap.Height; } }

        public void Clear()
        {
            _graphics.Clear(Color.FromArgb(0, 0, 0, 0));
        }

        public void DisposeGraphics()
        {
            _graphics.Dispose();
        }

        public void Dispose()
        {
            _graphics.Dispose();
        }
    }

    public static class DrawUtil
    {
        public static void TextCenter(Graphics g, string text, Font font, Color color, RectangleF box)
        {
            if (text == null) text = "";
            using (var sf = (StringFormat)StringFormat.GenericTypographic.Clone())
            {
                sf.FormatFlags |= StringFormatFlags.NoWrap | StringFormatFlags.NoClip;
                sf.Alignment = StringAlignment.Center;
                sf.LineAlignment = StringAlignment.Center;
                using (var shadow = new SolidBrush(Color.FromArgb(85, 0, 0, 0)))
                {
                    var sb = new RectangleF(box.X + 1, box.Y + 1, box.Width, box.Height);
                    g.DrawString(text, font, shadow, sb, sf);
                }
                using (var brush = new SolidBrush(color)) g.DrawString(text, font, brush, box, sf);
            }
        }

        public static float MeasureWidth(Graphics g, string text, Font font)
        {
            using (var sf = (StringFormat)StringFormat.GenericTypographic.Clone())
            {
                sf.FormatFlags |= StringFormatFlags.NoWrap | StringFormatFlags.NoClip;
                return g.MeasureString(text ?? "", font, new SizeF(10000, 10000), sf).Width;
            }
        }

        public static GraphicsPath RoundRect(float x, float y, float w, float h, float radius)
        {
            if (w < radius * 2) radius = w / 2;
            if (h < radius * 2) radius = h / 2;
            if (radius < 0.5f) radius = 0.5f;
            float d = radius * 2;
            var path = new GraphicsPath();
            path.AddArc(x, y, d, d, 180, 90);
            path.AddArc(x + w - d, y, d, d, 270, 90);
            path.AddArc(x + w - d, y + h - d, d, d, 0, 90);
            path.AddArc(x, y + h - d, d, d, 90, 90);
            path.CloseFigure();
            return path;
        }

        public static GraphicsPath PillPath(float x, float y, float w, float h)
        {
            float r = h / 2f;
            if (w < h) w = h;
            var path = new GraphicsPath();
            path.AddArc(x, y, h, h, 90, 180);
            path.AddArc(x + w - h, y, h, h, 270, 180);
            path.CloseFigure();
            return path;
        }

        public static string FormatNumber(double value, bool integer)
        {
            if (integer) return ((int)System.Math.Round(value, System.MidpointRounding.AwayFromZero)).ToString(System.Globalization.CultureInfo.InvariantCulture);
            return value.ToString("0.00", System.Globalization.CultureInfo.InvariantCulture);
        }
    }
}
