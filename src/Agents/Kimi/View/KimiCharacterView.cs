using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.IO;
using AiQuotaPet.Contracts;
using AiQuotaPet.Presentation;
using AiQuotaPet.Storage;

namespace AiQuotaPet.Agents.Kimi.View
{
    public sealed class KimiCharacterView : ICharacterView, IResourceReleasable, IMirrorPolicy, IActionTiming, ICanvasLayoutInfo, ISkinViewValidation, IBodyBottomAnchorPolicy
    {
        private readonly IAssetSource _assets;
        private readonly string _assetDir;
        private readonly CharacterLayout _layout;
        private readonly Dictionary<string, Bitmap> _scaledCache = new Dictionary<string, Bitmap>();
        private readonly Dictionary<string, Bitmap> _rawCache = new Dictionary<string, Bitmap>();
        private Bitmap _ringCache;
        private string _ringKey = "";
        private Bitmap _panelCache;
        private string _panelKey = "";
        private string _lastSide = "right";

        public KimiCharacterView(IAssetSource assets) : this(assets, "kimi/default")
        {
        }

        public KimiCharacterView(IAssetSource assets, string assetDir)
        {
            _assets = assets;
            _assetDir = string.IsNullOrEmpty(assetDir) ? "kimi/default" : assetDir.Replace('\\', '/').TrimEnd('/');
            _layout = LayoutLoader.LoadFromFile(assets.ResolvePath(_assetDir + "/layout.json"));
        }

        private bool _lastSpriteDrawn;
        public bool HasUsableSkinFrame { get { return _lastSpriteDrawn; } }
        public CharacterLayout Layout { get { return _layout; } }
        public int LayoutCanvasWidth { get { return _layout.CanvasWidth; } }
        public int LayoutCanvasHeight { get { return _layout.CanvasHeight; } }

        public bool ResolveMirror(string dockMode, bool flipExtra)
        {
            if (dockMode == "left" || dockMode == "right") _lastSide = dockMode;
            return (_lastSide == "right") ^ flipExtra;
        }

        public float GetVisibleBottomAnchorY() { return 1024f; }

        public int GetActionDurationMs(ShortActionKind kind)
        {
            ActionSpec spec;
            if (_layout.Actions != null && kind != ShortActionKind.None)
            {
                string key = kind == ShortActionKind.Enter ? "enter" : "consume";
                if (_layout.Actions.TryGetValue(key, out spec) && spec.DurationMs > 0) return spec.DurationMs;
            }
            return kind == ShortActionKind.Enter ? 650 : 850;
        }

        public void Draw(IDrawSurface surface, CharacterFrame frame)
        {
            var g = surface.Graphics;
            g.SmoothingMode = SmoothingMode.HighQuality;
            g.InterpolationMode = InterpolationMode.HighQualityBicubic;
            g.PixelOffsetMode = PixelOffsetMode.HighQuality;
            g.TextRenderingHint = System.Drawing.Text.TextRenderingHint.AntiAlias;

            float scale = surface.Height / (float)_layout.CanvasHeight;
            bool mirror = frame.Mirror;

            float ox = 0, oy = 0;
            if (frame.ShortAction == ShortActionKind.Enter)
            {
                float p = Clamp01(frame.ActionProgress);
                float ease = 1f - (float)Math.Pow(1.0 - p, 3);
                oy = (float)(22.0 * (1.0 - ease)) * scale;
            }
            else if (frame.ShortAction == ShortActionKind.Consume)
            {
                float p = Clamp01(frame.ActionProgress);
                ox = (float)(Math.Sin(p * Math.PI * 5.0) * (1.0 - p) * 8.0) * scale;
                oy = (float)(Math.Sin(p * Math.PI) * 3.0) * scale;
            }

            string imageKey = ResolveImageKey(frame);
            string relPath = _layout.Images.ContainsKey(imageKey) ? _layout.Images[imageKey] : _layout.FallbackImage;
            Bitmap sprite = GetScaledImage(_assetDir + "/" + relPath, surface, scale, mirror);
            _lastSpriteDrawn = sprite != null;
            if (sprite != null)
            {
                // Logical body rect is x=140..1164, y=0..1024 in the 1304x1024 canvas.
                float bx = 140f * scale + ox;
                float by = oy;
                float bw = 1024f * scale, bh = 1024f * scale;
                g.DrawImage(sprite, new RectangleF(bx, by, bw, bh));
            }

            // Tablet panel mapped by the exact authored quad.
            List<Vec2> quad = _layout.Quads.ContainsKey("panel") ? _layout.Quads["panel"] : null;
            if (quad != null && quad.Count == 4)
            {
                PointF[] screenQuad = new PointF[4];
                for (int i = 0; i < 4; i++)
                {
                    float lx = mirror ? _layout.CanvasWidth - quad[i].X : quad[i].X;
                    screenQuad[i] = new PointF(lx * scale + ox, quad[i].Y * scale + oy);
                }
                DrawPanel(g, frame, screenQuad, mirror);
                bool showAlert = frame.IsStale || frame.Snapshot.Status == SnapshotStatus.Timeout ||
                    frame.Snapshot.Status == SnapshotStatus.Unavailable || frame.Snapshot.Status == SnapshotStatus.NotLoggedIn;
                if (showAlert) DrawAlertDot(g, screenQuad, surface.Height);
                if (frame.ShortAction != ShortActionKind.Enter &&
                    (frame.State == SustainedState.Exhausted || frame.IsExhaustedExplicit))
                    DrawExhaustedBadge(g, frame, screenQuad, scale, ox, oy);
            }

            DrawRing(g, frame, scale, ox, oy);

            if (frame.IsTestMode) DrawTestBadge(g, surface);
        }

        private string ResolveImageKey(CharacterFrame frame)
        {
            if (frame.ShortAction == ShortActionKind.Consume && _layout.Images.ContainsKey("consume")) return "consume";
            if (frame.ShortAction == ShortActionKind.Enter && _layout.Images.ContainsKey("enter")) return "enter";
            string group = "normal";
            if (frame.State == SustainedState.Low || frame.State == SustainedState.Exhausted) group = "low";
            else if (frame.State == SustainedState.Offline) group = "offline";
            return _layout.Images.ContainsKey(group) ? group : "normal";
        }

        private Bitmap GetRaw(string relPath)
        {
            Bitmap bmp;
            if (_rawCache.TryGetValue(relPath, out bmp)) return bmp;
            try { bmp = (Bitmap)_assets.LoadImage(relPath); }
            catch { bmp = null; }
            if (bmp != null) _rawCache[relPath] = bmp;
            return bmp;
        }

        private Bitmap GetScaledImage(string relPath, IDrawSurface surface, float scale, bool mirror)
        {
            string key = relPath + "|" + surface.Width + "x" + surface.Height + "|" + mirror;
            Bitmap cached;
            if (_scaledCache.TryGetValue(key, out cached)) return cached;
            Bitmap raw = GetRaw(relPath);
            if (raw == null) return null;

            var scaled = new Bitmap((int)Math.Round(1024f * scale), (int)Math.Round(1024f * scale), PixelFormat.Format32bppArgb);
            using (var g = Graphics.FromImage(scaled))
            {
                g.SmoothingMode = SmoothingMode.HighQuality;
                g.InterpolationMode = InterpolationMode.HighQualityBicubic;
                g.PixelOffsetMode = PixelOffsetMode.HighQuality;
                g.CompositingMode = CompositingMode.SourceCopy;
                if (mirror)
                {
                    g.TranslateTransform(scaled.Width, 0);
                    g.ScaleTransform(-1f, 1f);
                }
                g.DrawImage(raw, new Rectangle(0, 0, scaled.Width, scaled.Height), 0, 0, raw.Width, raw.Height, GraphicsUnit.Pixel);
            }
            if (_scaledCache.Count >= 8)
            {
                foreach (var kv in _scaledCache) kv.Value.Dispose();
                _scaledCache.Clear();
            }
            _scaledCache[key] = scaled;
            return scaled;
        }

        private void DrawPanel(Graphics g, CharacterFrame frame, PointF[] sq, bool mirror)
        {
            var snap = frame.Snapshot;
            var longUsed = snap.GetMetric("long_used");
            var longRem = snap.GetMetric("long_remaining");
            var shortUsed = snap.GetMetric("short_used");
            var extra = snap.GetMetric("extra_balance");

            double remaining = longRem != null && longRem.Value.HasValue ? longRem.Value.Value : double.NaN;
            double monthResetUnix = longRem != null && longRem.ResetsAtUtc.HasValue
                ? (longRem.ResetsAtUtc.Value.ToUniversalTime() - new DateTime(1970, 1, 1, 0, 0, 0, DateTimeKind.Utc)).TotalSeconds
                : double.NaN;
            double nowUnix = (DateTime.UtcNow - new DateTime(1970, 1, 1, 0, 0, 0, DateTimeKind.Utc)).TotalSeconds;
            double elapsed = MonthElapsedFrac(monthResetUnix, nowUnix);

            bool isStale = frame.IsStale || (longUsed != null && longUsed.Status == MetricStatus.Stale);
            string mode = "plan";
            string label = "月额度", sym = "", suffix = "", text = "--";
            if (snap.ModeKey == "extra_cny")
            {
                mode = "wallet";
                label = "额外额度"; sym = "¥";
                text = (extra != null && extra.Value.HasValue) ? extra.Value.Value.ToString("0.00", System.Globalization.CultureInfo.InvariantCulture) : "--";
            }
            else if (remaining > 0.5 && !double.IsNaN(remaining))
            {
                mode = "pair";
            }
            else if (snap.Status == SnapshotStatus.NotLoggedIn || !snap.HasUsableMetrics)
            {
                mode = "offline";
                label = snap.Status == SnapshotStatus.NotLoggedIn ? "登录 Kimi 账号" : "额度暂不可用";
            }
            else if (double.IsNaN(remaining))
            {
                mode = "offline";
                label = "月额度缺失";
            }
            else
            {
                mode = "pair";
            }

            long minuteBucket = (long)(nowUnix / 60);
            string pKey = string.Join("|", new[]
            {
                mode, label, remaining.ToString("0.00", System.Globalization.CultureInfo.InvariantCulture),
                minuteBucket.ToString(), text, isStale.ToString()
            });
            int pw = 520;
            PointF p0 = new PointF(sq[0].X, sq[0].Y), p1 = new PointF(sq[1].X, sq[1].Y), p3 = new PointF(sq[3].X, sq[3].Y);
            // Logical unmirrored lengths for stable logical panel height.
            List<Vec2> quad = _layout.Quads["panel"];
            float lw = (float)Math.Sqrt(Math.Pow(quad[1].X - quad[0].X, 2) + Math.Pow(quad[1].Y - quad[0].Y, 2));
            float lh = (float)Math.Sqrt(Math.Pow(quad[3].X - quad[0].X, 2) + Math.Pow(quad[3].Y - quad[0].Y, 2));
            int ph = (int)Math.Round(pw * (lh / lw));
            if (ph < 24) { ph = 24; pw = (int)Math.Round(ph * (lw / lh)); }

            if (_panelCache == null || _panelKey != pKey)
            {
                if (_panelCache != null) _panelCache.Dispose();
                _panelCache = mode == "pair"
                    ? KimiPanelRenderer.BuildPlanPairPanel(pw, ph, remaining, elapsed)
                    : KimiPanelRenderer.BuildSinglePanel(pw, ph, label, sym, suffix, text);
                _panelKey = pKey;
            }

            // Destination order by screen role so digits never mirror.
            PointF d0 = mirror ? sq[1] : sq[0];
            PointF d1 = mirror ? sq[0] : sq[1];
            PointF d2 = mirror ? sq[2] : sq[3];
            var state = g.Save();
            g.InterpolationMode = InterpolationMode.HighQualityBicubic;
            g.DrawImage(_panelCache, new[] { d0, d1, d2 });
            g.Restore(state);
        }

        private static void DrawExhaustedBadge(Graphics g, CharacterFrame frame, PointF[] sq, float scale, float ox, float oy)
        {
            string text = "额度已用尽";
            if (frame.AttentionKeys != null && frame.AttentionKeys.Count == 1 && frame.AttentionKeys[0] == "short_used")
                text = "5小时已用尽";
            float cx = (sq[0].X + sq[1].X) * 0.5f;
            float w = 150 * scale, h = 38 * scale;
            float x = cx - w / 2f, y = Math.Min(sq[0].Y, sq[1].Y) - h - 12 * scale;
            using (var path = DrawUtil.RoundRect(x, y, w, h, h / 2f))
            using (var fill = new SolidBrush(Color.FromArgb(235, 196, 46, 52)))
                g.FillPath(fill, path);
            using (var pen = new Pen(Color.FromArgb(245, 255, 236, 236), 1.6f * scale))
            using (var path = DrawUtil.RoundRect(x, y, w, h, h / 2f))
                g.DrawPath(pen, path);
            using (var f = new Font("Microsoft YaHei UI", 19 * scale, FontStyle.Bold, GraphicsUnit.Pixel))
                DrawUtil.TextCenter(g, text, f, Color.White, new RectangleF(x, y, w, h));
        }

        private static void DrawAlertDot(Graphics g, PointF[] sq, int canvasHeight)
        {
            float cx = (sq[0].X + sq[1].X) * 0.5f;
            float cy = Math.Min(sq[0].Y, sq[1].Y) - canvasHeight * 0.035f;
            float r = Math.Max(3f, canvasHeight * 0.009f);
            using (var outline = new SolidBrush(Color.FromArgb(220, 255, 255, 255)))
                g.FillEllipse(outline, cx - r - 1.5f, cy - r - 1.5f, (r + 1.5f) * 2f, (r + 1.5f) * 2f);
            using (var dot = new SolidBrush(Color.FromArgb(235, 228, 62, 52)))
                g.FillEllipse(dot, cx - r, cy - r, r * 2f, r * 2f);
        }

        private void DrawRing(Graphics g, CharacterFrame frame, float scale, float ox, float oy)
        {
            var shortM = frame.Snapshot.GetMetric("short_used");
            double p5Rem = shortM != null && shortM.Value.HasValue ? Math.Max(0, Math.Min(100.0, 100.0 - shortM.Value.Value)) : double.NaN;
            double minToReset = double.NaN;
            if (shortM != null && shortM.ResetsAtUtc.HasValue)
                minToReset = Math.Max(0, (shortM.ResetsAtUtc.Value.ToUniversalTime() - DateTime.UtcNow).TotalMinutes);
            bool stale = frame.IsStale || (shortM != null && shortM.Status == MetricStatus.Stale);

            string key = p5Rem.ToString("0.#") + "|" + (double.IsNaN(minToReset) ? "-" : ((long)Math.Round(minToReset)).ToString()) + "|" + stale;
            if (_ringCache == null || _ringKey != key)
            {
                if (_ringCache != null) _ringCache.Dispose();
                _ringCache = KimiRingBadge.Render(new RingBadgeData(p5Rem, double.NaN, minToReset, double.NaN, stale));
                _ringKey = key;
            }

            float ringCxLogical = _layout.Ring != null ? _layout.Ring.Cx : 153f;
            float ringCyLogical = _layout.Ring != null ? _layout.Ring.Cy : 138f;
            float cx = (frame.Mirror ? _layout.CanvasWidth - ringCxLogical : ringCxLogical) * scale + ox;
            float cy = ringCyLogical * scale + oy;
            float topLeftX = cx - (KimiRingBadge.Cx - KimiRingBadge.BoundsL) * scale;
            float topLeftY = cy - (KimiRingBadge.Cy - KimiRingBadge.BoundsT) * scale;
            g.DrawImage(_ringCache, new RectangleF(topLeftX, topLeftY, _ringCache.Width * scale, _ringCache.Height * scale));
        }

        private static void DrawTestBadge(Graphics g, IDrawSurface s)
        {
            float scale = s.Height / 1024f;
            float w = 76 * scale, h = 30 * scale, x = s.Width - w - 18 * scale, y = 12 * scale;
            using (var path = DrawUtil.RoundRect(x, y, w, h, h / 2)) using (var b = new SolidBrush(Color.FromArgb(235, 255, 193, 7)))
                g.FillPath(b, path);
            using (var f = new Font("Microsoft YaHei UI", 15 * scale, FontStyle.Bold, GraphicsUnit.Pixel))
                DrawUtil.TextCenter(g, "测试", f, Color.FromArgb(255, 30, 32, 40), new RectangleF(x, y, w, h));
        }

        private static double MonthElapsedFrac(double endUnix, double nowUnix)
        {
            if (double.IsNaN(endUnix) || double.IsNaN(nowUnix)) return -1.0;
            var end = new DateTime(1970, 1, 1, 0, 0, 0, DateTimeKind.Utc).AddSeconds(endUnix);
            var start = end.AddMonths(-1);
            double span = (end - start).TotalSeconds;
            if (span <= 0) return -1.0;
            double r = (endUnix - nowUnix) / span;
            r = r < 0 ? 0 : (r > 1 ? 1 : r);
            return 1.0 - r;
        }

        private static float Clamp01(float v) { return v < 0 ? 0 : (v > 1 ? 1 : v); }

        public void ReleaseHeavyResources()
        {
            foreach (var kv in _scaledCache) kv.Value.Dispose();
            _scaledCache.Clear();
        }

        public void Dispose()
        {
            ReleaseHeavyResources();
            foreach (var kv in _rawCache) kv.Value.Dispose();
            _rawCache.Clear();
            if (_ringCache != null) _ringCache.Dispose();
            if (_panelCache != null) _panelCache.Dispose();
        }
    }
}
