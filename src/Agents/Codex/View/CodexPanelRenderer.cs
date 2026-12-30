using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.Globalization;
using AiQuotaPet.Contracts;
using AiQuotaPet.Presentation;

namespace AiQuotaPet.Agents.Codex.View
{
    public sealed class CodexPanelContent
    {
        public string LeftLabel = "";
        public string RightLabel = "";
        public string LeftValue = "--";
        public string RightValue = "--";
        public bool LeftMissing;
        public bool RightMissing;
        public bool LeftAttention;
        public bool RightAttention;
        public string Footer = "";
        public bool FooterAlert;
        public double LongUsedRatio = double.NaN;
        public string RingLabel = "5h 已用";
        public string RingValue = "--";
        public double ShortUsedRatio = double.NaN;
        public bool RingMissing;
        public bool RingAlert;
    }

    public sealed class CodexPanelRenderer : IDisposable
    {
        public const int PanelBitmapWidth = 520;
        public const int PanelBitmapHeight = 315;

        private static readonly Color Gold = Color.FromArgb(255, 199, 121);
        private static readonly Color Ink = Color.FromArgb(243, 247, 255);
        private static readonly Color Alert = Color.FromArgb(255, 126, 106);
        private static readonly Color MissingGray = Color.FromArgb(150, 166, 188);
        private static readonly Color RingDisc = Color.FromArgb(242, 28, 43, 64);
        private static readonly Color RingTrack = Color.FromArgb(140, 92, 112, 138);
        private static readonly Color RingSky = Color.FromArgb(255, 135, 206, 250);
        private static readonly Color NeutralSlate = Color.FromArgb(255, 112, 128, 152);
        private static readonly Color BarFill = Color.FromArgb(255, 232, 158, 72);
        private static readonly Color BarTrack = Color.FromArgb(255, 92, 106, 126);

        private Bitmap _panelCache;
        private string _panelKey = "";

        public void Draw(Graphics g, CharacterLayout layout, CharacterFrame frame, PointF[] screenQuad, float scaleX, float scaleY, float ox, float oy)
        {
            var content = BuildContent(frame);
            DrawPanel(g, layout, frame.Mirror, screenQuad, content);
            DrawRing(g, layout, frame.Mirror, scaleX, scaleY, ox, oy, content);
        }

        public static CodexPanelContent BuildContent(CharacterFrame frame)
        {
            var snap = frame.Snapshot ?? new QuotaSnapshot();
            var longUsed = snap.GetMetric("long_used");
            var longRem = snap.GetMetric("long_remaining");
            var shortUsed = snap.GetMetric("short_used");

            var c = new CodexPanelContent();
            c.LeftLabel = TitleWithPercent(longUsed, "周已用");
            c.RightLabel = TitleWithPercent(longRem, "周剩余");
            c.LeftMissing = !IsUsable(longUsed);
            c.RightMissing = !IsUsable(longRem);
            c.RingMissing = !IsUsable(shortUsed);
            c.RingLabel = ShortPeriodLabel(shortUsed);

            bool attentionAllowed = frame.State != SustainedState.Offline;
            bool longAttention = attentionAllowed && (HasKey(frame, "long_used") || HasKey(frame, "long_remaining")) && !c.LeftMissing;
            bool shortAttention = attentionAllowed && HasKey(frame, "short_used") && !c.RingMissing;
            c.LeftAttention = longAttention;
            c.RightAttention = longAttention;
            c.RingAlert = shortAttention;

            c.LeftValue = FormatPanelNumber(longUsed);
            c.RightValue = FormatPanelNumber(longRem);
            c.RingValue = c.RingMissing ? "--" : FormatPanelNumber(shortUsed) + "%";
            c.LongUsedRatio = c.LeftMissing ? double.NaN : Clamp01(longUsed.Value.Value / 100.0);
            c.ShortUsedRatio = c.RingMissing ? double.NaN : Clamp01(shortUsed.Value.Value / 100.0);

            bool notLoggedIn = snap.Status == SnapshotStatus.NotLoggedIn;
            bool offline = frame.State == SustainedState.Offline
                || snap.Status == SnapshotStatus.Unavailable
                || snap.Status == SnapshotStatus.Timeout;
            var parts = new List<string>();
            if (notLoggedIn)
            {
                parts.Add("未登录");
                c.FooterAlert = true;
            }
            else if (offline)
            {
                parts.Add(snap.HasUsableMetrics ? "离线·上次值" : "离线");
                c.FooterAlert = true;
            }
            else
            {
                string longNoun = LongPeriodToken(longUsed != null ? longUsed : longRem);
                string shortNoun = ShortPeriodToken(shortUsed);
                bool stale = frame.IsStale
                    || (longUsed != null && longUsed.Status == MetricStatus.Stale)
                    || (longRem != null && longRem.Status == MetricStatus.Stale)
                    || (shortUsed != null && shortUsed.Status == MetricStatus.Stale);
                bool exhausted = frame.State == SustainedState.Exhausted || frame.IsExhaustedExplicit;
                if (exhausted)
                {
                    bool exLong = HasKey(frame, "long_used") || HasKey(frame, "long_remaining");
                    bool exShort = HasKey(frame, "short_used");
                    if (!exLong && !exShort) exLong = true;
                    string bothText = longNoun + "/" + shortNoun + "已耗尽";
                    parts.Add(exLong && exShort ? bothText : (exShort ? shortNoun + "已耗尽" : longNoun + "已耗尽"));
                    c.FooterAlert = true;
                }
                else
                {
                    if (c.LeftMissing || c.RightMissing) parts.Add(longNoun + "缺数据");
                    if (c.RingMissing) parts.Add(shortNoun + "缺数据");
                    if (longAttention && shortAttention) { parts.Add("双周期告警"); c.FooterAlert = true; }
                    else if (shortAttention) { parts.Add(shortNoun + "偏紧"); c.FooterAlert = true; }
                    else if (longAttention) { parts.Add(longNoun + "偏紧"); c.FooterAlert = true; }
                    if (stale) { parts.Add("上次有效值"); c.FooterAlert = true; }
                }
            }
            if (frame.ShortAction == ShortActionKind.Consume && !notLoggedIn && !offline)
            {
                string delta = string.IsNullOrEmpty(frame.ActionDeltaText) ? "消耗" : "消耗 " + frame.ActionDeltaText;
                if (parts.Count == 0 || parts.Count < 2) parts.Add(delta);
            }
            c.Footer = string.Join(" · ", parts.ToArray());
            return c;
        }

        private static bool IsUsable(MetricValue m) { return m != null && m.IsUsable; }

        private static bool HasKey(CharacterFrame frame, string key)
        {
            return frame.AttentionKeys != null && frame.AttentionKeys.Contains(key);
        }

        public static string FormatPanelNumber(MetricValue m)
        {
            if (!IsUsable(m)) return "--";
            double v = m.Value.Value;
            if (v < 0 && Math.Abs(v) < 1e-9) v = 0;
            bool integer = Math.Abs(v - Math.Round(v)) < 0.0001;
            string s = integer
                ? ((int)Math.Round(v)).ToString(CultureInfo.InvariantCulture)
                : Math.Round(v, 2).ToString("0.##", CultureInfo.InvariantCulture);
            double rounded;
            if (double.TryParse(s, NumberStyles.Float, CultureInfo.InvariantCulture, out rounded))
            {
                if (v > 0 && rounded <= 0) return "0.01";
                if (v < 100 && rounded >= 100) return "99.99";
            }
            return s;
        }

        private static string TitleWithPercent(MetricValue m, string fallback)
        {
            string label = m != null && !string.IsNullOrEmpty(m.Label) ? m.Label : fallback;
            if (label.EndsWith("%", StringComparison.Ordinal)) return label;
            return label + "%";
        }

        private static string ShortPeriodLabel(MetricValue m)
        {
            return ShortPeriodToken(m) + " 已用";
        }

        private static string ShortPeriodToken(MetricValue m)
        {
            if (m != null && m.PeriodMinutes.HasValue && m.PeriodMinutes.Value > 0)
            {
                int p = m.PeriodMinutes.Value;
                if (p < 60 || p % 60 != 0) return p.ToString(CultureInfo.InvariantCulture) + "m";
                return (p / 60).ToString(CultureInfo.InvariantCulture) + "h";
            }
            if (m != null && !string.IsNullOrEmpty(m.Label))
            {
                string s = StripPeriodSuffix(m.Label);
                if (s.Length > 0 && s.Length <= 6) return s;
            }
            return "5h";
        }

        private static string LongPeriodToken(MetricValue m)
        {
            if (m != null && !string.IsNullOrEmpty(m.Label))
            {
                string s = StripPeriodSuffix(m.Label);
                if (s.Length > 0) return s;
            }
            if (m != null && m.PeriodMinutes.HasValue)
            {
                if (m.PeriodMinutes.Value == 1440) return "日";
                if (m.PeriodMinutes.Value == 43200) return "月";
                if (m.PeriodMinutes.Value == 10080) return "周";
            }
            return "周";
        }

        private static string StripPeriodSuffix(string label)
        {
            string s = label.Trim();
            if (s.EndsWith("已用", StringComparison.Ordinal)) s = s.Substring(0, s.Length - 2);
            else if (s.EndsWith("剩余", StringComparison.Ordinal)) s = s.Substring(0, s.Length - 2);
            if (s.EndsWith("%", StringComparison.Ordinal)) s = s.Substring(0, s.Length - 1);
            return s.Trim();
        }

        private static double Clamp01(double v) { return v < 0 ? 0 : (v > 1 ? 1 : v); }

        private void DrawPanel(Graphics g, CharacterLayout layout, bool mirror, PointF[] sq, CodexPanelContent c)
        {
            List<Vec2> quad = layout.Quads["panel"];
            float lw = (float)Math.Sqrt(Math.Pow(quad[1].X - quad[0].X, 2) + Math.Pow(quad[1].Y - quad[0].Y, 2));
            float lh = (float)Math.Sqrt(Math.Pow(quad[3].X - quad[0].X, 2) + Math.Pow(quad[3].Y - quad[0].Y, 2));
            int ph = (int)Math.Round(PanelBitmapWidth * (lh / Math.Max(1.0, lw)));
            if (ph < 24) ph = PanelBitmapHeight;

            string pKey = string.Join("|", new[]
            {
                c.LeftLabel, c.RightLabel, c.LeftValue, c.RightValue,
                c.LeftAttention.ToString(), c.LeftMissing.ToString(), c.RightMissing.ToString(),
                c.Footer, c.FooterAlert.ToString(), c.LongUsedRatio.ToString("0.###", CultureInfo.InvariantCulture),
                ph.ToString(CultureInfo.InvariantCulture)
            });
            if (_panelCache == null || _panelKey != pKey || _panelCache.Height != ph)
            {
                if (_panelCache != null) { _panelCache.Dispose(); _panelCache = null; }
                _panelCache = RenderPanelBitmap(c, ph);
                _panelKey = pKey;
            }

            PointF d0 = mirror ? sq[1] : sq[0];
            PointF d1 = mirror ? sq[0] : sq[1];
            PointF d2 = mirror ? sq[2] : sq[3];
            var state = g.Save();
            g.InterpolationMode = InterpolationMode.HighQualityBicubic;
            g.DrawImage(_panelCache, new[] { d0, d1, d2 });
            g.Restore(state);
        }

        private static Bitmap RenderPanelBitmap(CodexPanelContent c, int ph)
        {
            var bmp = new Bitmap(PanelBitmapWidth, ph, PixelFormat.Format32bppArgb);
            using (var a = Graphics.FromImage(bmp))
            {
                a.Clear(Color.Transparent);
                a.TextRenderingHint = System.Drawing.Text.TextRenderingHint.AntiAlias;
                a.SmoothingMode = SmoothingMode.AntiAlias;
                float yScale = ph / (float)PanelBitmapHeight;
                DrawCenteredFit(a, c.LeftLabel, 130, 67 * yScale, 57, "Microsoft YaHei UI", c.LeftAttention ? Alert : Gold, 225, 36);
                DrawCenteredFit(a, c.RightLabel, 390, 67 * yScale, 57, "Microsoft YaHei UI", c.RightAttention ? Alert : Ink, 225, 36);

                float leftSize = FitFontSize(a, c.LeftValue, 92, "Arial", 220, 50);
                float rightSize = FitFontSize(a, c.RightValue, 92, "Arial", 220, 50);
                float numSize = Math.Min(leftSize, rightSize);
                Color lc = c.LeftMissing ? MissingGray : (c.LeftAttention ? Alert : Gold);
                Color rc = c.RightMissing ? MissingGray : (c.RightAttention ? Alert : Ink);
                DrawCenteredFit(a, c.LeftValue, 130, 163 * yScale, numSize, "Arial", lc, 220, 50);
                DrawCenteredFit(a, c.RightValue, 390, 163 * yScale, numSize, "Arial", rc, 220, 50);

                if (!string.IsNullOrEmpty(c.Footer))
                {
                    DrawCenteredFit(a, c.Footer, 260, 259 * yScale, 53, "Microsoft YaHei UI", c.FooterAlert ? Alert : Ink, 470, 30);
                }
                else
                {
                    float barY = 248 * yScale, barH = Math.Max(3f, 14f * yScale);
                    using (var tb = new SolidBrush(BarTrack))
                        a.FillRectangle(tb, 30, barY, 460, barH);
                    if (!double.IsNaN(c.LongUsedRatio) && c.LongUsedRatio > 0)
                    {
                        float fw = (float)(460 * c.LongUsedRatio);
                        using (var fb = new SolidBrush(BarFill))
                            a.FillRectangle(fb, 30, barY, fw, barH);
                    }
                }
            }
            return bmp;
        }

        private void DrawRing(Graphics g, CharacterLayout layout, bool mirror, float scaleX, float scaleY, float ox, float oy, CodexPanelContent c)
        {
            if (layout.Ring == null) return;
            var rspec = layout.Ring;
            float logicalCx = mirror ? layout.CanvasWidth - rspec.Cx : rspec.Cx;
            float cx = logicalCx * scaleX + ox;
            float cy = rspec.Cy * scaleY + oy;
            float r = rspec.Radius * scaleY;
            float stroke = Math.Max(2f, rspec.StrokeWidth * scaleY);
            float scale = scaleY;

            using (var db = new SolidBrush(RingDisc))
                g.FillEllipse(db, cx - r, cy - r, r * 2f, r * 2f);

            float arcR = r - stroke;
            var box = new RectangleF(cx - arcR, cy - arcR, arcR * 2f, arcR * 2f);
            if (c.RingMissing)
            {
                using (var tp = new Pen(NeutralSlate, stroke))
                    g.DrawEllipse(tp, box);
            }
            else
            {
                using (var tp = new Pen(RingTrack, stroke))
                    g.DrawEllipse(tp, box);
                float sweep = (float)(c.ShortUsedRatio * 360.0);
                if (sweep > 0.5f)
                {
                    using (var ap = new Pen(c.RingAlert ? Alert : RingSky, stroke))
                    {
                        ap.StartCap = LineCap.Round;
                        ap.EndCap = LineCap.Round;
                        if (sweep >= 359.5f) g.DrawEllipse(ap, box);
                        else g.DrawArc(ap, box, -90f, sweep);
                    }
                }
            }

            DrawCenteredFit(g, c.RingLabel, cx, cy - 56 * scale, 46 * scale, "Microsoft YaHei UI", Ink, 210 * scale, 26 * scale);
            Color vc = c.RingMissing ? MissingGray : (c.RingAlert ? Alert : Ink);
            DrawCenteredFit(g, c.RingValue, cx, cy + 27 * scale, 76 * scale, "Arial", vc, 205 * scale, 40 * scale);
        }

        private static float FitFontSize(Graphics g, string text, float baseSize, string family, float maxWidth, float minSize)
        {
            float size = baseSize;
            for (int i = 0; i < 3; i++)
            {
                using (var f = new Font(family, size, FontStyle.Bold, GraphicsUnit.Pixel))
                {
                    float w = MeasureInkWidth(text, f).Width;
                    if (w <= maxWidth || w <= 1f) break;
                    size = Math.Max(minSize, size * (maxWidth / w));
                }
            }
            return size;
        }

        private static void DrawCenteredFit(Graphics g, string text, float cx, float cy, float baseSize, string family, Color color, float maxWidth, float minSize)
        {
            if (string.IsNullOrEmpty(text)) return;
            float size = FitFontSize(g, text, baseSize, family, maxWidth, minSize);
            using (var f = new Font(family, size, FontStyle.Bold, GraphicsUnit.Pixel))
            using (var path = BuildTextPath(text ?? "", f))
            {
                RectangleF b = path.GetBounds();
                using (var m = new Matrix())
                {
                    m.Translate(cx - (b.X + b.Width / 2f), cy - (b.Y + b.Height / 2f));
                    path.Transform(m);
                }
                using (var brush = new SolidBrush(color)) g.FillPath(brush, path);
            }
        }

        private static GraphicsPath BuildTextPath(string text, Font font)
        {
            var p = new GraphicsPath();
            using (var fmt = (StringFormat)StringFormat.GenericTypographic.Clone())
            {
                p.AddString(text, font.FontFamily, (int)font.Style, font.Size, new PointF(0, 0), fmt);
            }
            return p;
        }

        private static SizeF MeasureInkWidth(string text, Font font)
        {
            using (var p = BuildTextPath(text ?? "", font)) return p.GetBounds().Size;
        }

        public void ReleaseHeavyResources()
        {
            if (_panelCache != null) { _panelCache.Dispose(); _panelCache = null; }
            _panelKey = "";
        }

        public void Dispose() { ReleaseHeavyResources(); }
    }
}
