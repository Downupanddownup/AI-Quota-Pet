using System;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.Globalization;
using System.IO;
using AiQuotaPet.Contracts;

namespace AiQuotaPet.Presentation
{
    // A value snapshot of what is visible. No clock, window position or animation phase in the cache.
    public sealed class RingContent
    {
        public string Label { get; private set; }
        public string Value { get; private set; }
        public string Reset { get; private set; }
        public double Ratio { get; private set; }
        public bool Missing { get { return double.IsNaN(Ratio); } }
        public bool Stale { get; private set; }
        public bool Alert { get; private set; }

        public static RingContent Create(CharacterFrame frame, string label, bool wholePercent, DateTime utcNow)
        {
            var snap = frame.Snapshot ?? new QuotaSnapshot();
            var m = snap.GetMetric("short_used");
            var result = new RingContent { Label = label, Value = "--", Ratio = double.NaN, Reset = "" };
            if (m == null || !m.IsUsable) return result;

            double used = Math.Max(0, Math.Min(100, m.Value.Value));
            result.Ratio = used / 100;
            result.Stale = frame.IsStale || frame.State == SustainedState.Offline ||
                m.Status == MetricStatus.Stale || (snap.Status != SnapshotStatus.Ok && snap.Status != SnapshotStatus.Partial);
            result.Alert = !result.Stale && frame.AttentionKeys != null && frame.AttentionKeys.Contains("short_used");

            // Keep an abbreviated value on the same side of 0, 80 and 100 as the source.
            double shown = Math.Round(used, wholePercent ? 0 : 2);
            if ((used > 0 && shown == 0) || (used < 80 && shown >= 80) || (used < 100 && shown >= 100))
            {
                shown = Math.Max(0.01, Math.Min(99.99, Math.Round(used, 2)));
                if (used < 80 && shown >= 80) shown = 79.99;
            }
            result.Value = shown.ToString("0.##", CultureInfo.InvariantCulture) + "%";
            if (!result.Stale && used >= 80 && m.ResetsAtUtc.HasValue)
            {
                var reset = m.ResetsAtUtc.Value.ToUniversalTime();
                if (reset > utcNow)
                {
                    var local = reset.ToLocalTime();
                    var today = utcNow.ToLocalTime().Date;
                    if (local.Date == today)
                        result.Reset = local.ToString("HH:mm", CultureInfo.InvariantCulture) + " 重置";
                    else if (local.Date == today.AddDays(1))
                        result.Reset = "明日 " + local.ToString("HH:mm", CultureInfo.InvariantCulture);
                }
            }
            return result;
        }

        internal bool SameAs(RingContent other)
        {
            return other != null && Ratio.Equals(other.Ratio) && Label == other.Label && Value == other.Value
                && Reset == other.Reset && Alert == other.Alert && Stale == other.Stale;
        }
    }

    // Owned by one skin view. Artwork and the last rendered badge have bounded lifetimes.
    internal abstract class QuotaRing : IDisposable
    {
        private readonly IAssetSource _assets;
        private readonly string _artPath;
        private Bitmap _art, _bitmap;
        private bool _loaded;
        private RingContent _last;
        protected abstract bool Moon { get; }
        protected abstract void PaintFace(Graphics g, Image art, bool missing);

        protected QuotaRing(IAssetSource assets, string artPath)
        {
            _assets = assets;
            _artPath = artPath;
        }

        private void LoadArt()
        {
            if (_loaded || _assets == null) return;
            _loaded = true;
            try
            {
                using (var raw = _assets.LoadImage(_artPath))
                {
                    if (raw == null) return;
                    _art = Resize(raw, 512);
                }
            }
            catch (IOException) { }
            catch (UnauthorizedAccessException) { }
            catch (ArgumentException) { }
            // GDI+ also reports invalid image data as OutOfMemoryException.
            catch (OutOfMemoryException) { }
        }

        private static Bitmap Resize(Image source, int size)
        {
            var b = new Bitmap(size, size, PixelFormat.Format32bppPArgb);
            try
            {
                using (var g = Graphics.FromImage(b))
                {
                    g.InterpolationMode = InterpolationMode.HighQualityBicubic;
                    g.PixelOffsetMode = PixelOffsetMode.HighQuality;
                    g.DrawImage(source, 0, 0, size, size);
                }
                return b;
            }
            catch { b.Dispose(); throw; }
        }

        public void Draw(Graphics g, RingSpec ring, bool mirror, int canvasWidth, float sx, float sy,
                         float ox, float oy, RingContent content)
        {
            if (ring == null || ring.Radius <= 0) return;
            int size = Math.Max(1, (int)Math.Round(ring.Radius * 2 * sy));
            if (_bitmap == null || _bitmap.Width != size || !content.SameAs(_last))
            {
                LoadArt();
                using (var big = new Bitmap(size * 3, size * 3, PixelFormat.Format32bppPArgb))
                {
                    using (var a = Graphics.FromImage(big))
                    {
                        a.SmoothingMode = SmoothingMode.AntiAlias;
                        a.InterpolationMode = InterpolationMode.HighQualityBicubic;
                        a.TranslateTransform(big.Width / 2f, big.Height / 2f);
                        a.ScaleTransform(big.Width / 140f, big.Height / 140f);
                        PaintFace(a, _art, content.Missing);
                        PaintDetails(a, content, size < 90);
                    }
                    var next = Resize(big, size);
                    if (_bitmap != null) _bitmap.Dispose();
                    _bitmap = next;
                    _last = content;
                }
            }
            float cx = (mirror ? canvasWidth - ring.Cx : ring.Cx) * sx + ox;
            float cy = ring.Cy * sy + oy;
            // The original Kimi ring extends one logical pixel past the canvas top.
            int top = Math.Max(0, (int)Math.Round(cy - size / 2f));
            g.DrawImageUnscaled(_bitmap, (int)Math.Round(cx - size / 2f), top);
        }

        protected static Color RGB(int rgb) { return Color.FromArgb(unchecked((int)0xff000000) | rgb); }

        protected static void Disc(Graphics g, Color color, float radius)
        {
            using (var b = new SolidBrush(color)) g.FillEllipse(b, -radius, -radius, radius * 2, radius * 2);
        }

        protected virtual GraphicsPath Shadow(double ratio) { return null; }

        private void PaintDetails(Graphics g, RingContent c, bool compact)
        {
            if (!Moon)
            {
                using (var p = new Pen(RGB(0xEDE6E4), 3f))
                {
                    g.DrawEllipse(p, -64, -64, 128, 128);
                    if (!c.Stale && c.Ratio > 0)
                    {
                        p.Color = RGB(0xB3AFBC);
                        p.StartCap = p.EndCap = LineCap.Round;
                        if (c.Ratio >= 1) g.DrawEllipse(p, -64, -64, 128, 128);
                        else g.DrawArc(p, -64, -64, 128, 128, -90, (float)(360 * c.Ratio));
                    }
                }
            }
            bool timed = c.Reset.Length > 0;
            using (var shadow = Shadow(c.Ratio))
            {
                if (shadow != null)
                    using (var brush = new SolidBrush(Color.FromArgb(227, 26, 32, 65))) g.FillPath(brush, shadow);
                var ink = RGB(c.Stale || c.Missing ? 0x616172 : 0x22233A);
                Text(g, shadow, c.Label, "Microsoft YaHei UI", compact ? 19 : (timed ? 15 : 18), 0, timed ? -34 : -26,
                     timed ? 75 : 88, ink, c.Stale);
                Text(g, shadow, c.Value, "Arial", timed ? 36 : 44, 0, timed ? -5 : 9,
                     timed ? 100 : 104, c.Alert ? RGB(0x833E49) : ink, c.Stale);
                if (timed)
                    Text(g, shadow, c.Reset, "Microsoft YaHei UI", compact ? 18 : (Moon ? 14 : 15),
                         Moon && !compact ? -5 : 0, Moon ? 23 : 21, compact ? 94 : (Moon ? 82 : 90), ink, false);
            }
        }

        private static void Text(Graphics g, GraphicsPath shadow, string text, string family, float size,
                                 float x, float y, float limit, Color ink, bool stale)
        {
            using (var path = new GraphicsPath())
            using (var font = new FontFamily(family))
            using (var format = StringFormat.GenericTypographic)
            using (var transform = new Matrix())
            using (var fill = new SolidBrush(ink))
            {
                path.AddString(text, font, (int)FontStyle.Bold, size, PointF.Empty, format);
                RectangleF bounds = path.GetBounds();
                float scale = Math.Min(1f, limit / Math.Max(1f, bounds.Width));
                transform.Translate(x, y);
                transform.Scale(scale, scale);
                transform.Translate(-bounds.X - bounds.Width / 2, -bounds.Y - bounds.Height / 2);
                path.Transform(transform);
                g.FillPath(fill, path);
                if (shadow == null) return;
                var state = g.Save();
                g.SetClip(shadow, CombineMode.Intersect);
                fill.Color = stale ? Color.LightGray : Color.White;
                g.FillPath(fill, path);
                g.Restore(state);
            }
        }

        public void Dispose()
        {
            if (_bitmap != null) _bitmap.Dispose();
            if (_art != null) _art.Dispose();
            _bitmap = _art = null;
            _loaded = false;
            _last = null;
        }
    }
}
