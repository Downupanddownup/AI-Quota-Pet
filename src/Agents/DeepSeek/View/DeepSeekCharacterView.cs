using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using AiQuotaPet.Agents.DeepSeek.Data;
using AiQuotaPet.Contracts;
using AiQuotaPet.Presentation;
using AiQuotaPet.Storage;

namespace AiQuotaPet.Agents.DeepSeek.View
{
    /// <summary>Draws the five supplied whale-girl images and overlays the two-line tablet text (never mirrored glyphs).</summary>
    public sealed class DeepSeekCharacterView : ICharacterView, IResourceReleasable, IMirrorPolicy, IActionTiming, ICanvasLayoutInfo, ISkinViewValidation, IBodyBottomAnchorPolicy
    {
        private const float LabelFontSize = 33f;
        private const float AmountFontSize = 58f;
        private const float MinLabelAmountGap = 36f;
        private const float LabelStartX = -157f;
        private const float AmountRightX = 168f;
        private static readonly Color BarColor = Color.FromArgb(86, 218, 255);
        private static readonly Color LabelColor = Color.FromArgb(110, 230, 255);
        private static readonly Color AmountColor = Color.White;
        private static readonly Color LabelShadowColor = Color.FromArgb(150, 0, 8, 20);
        private static readonly Color AmountShadowColor = Color.FromArgb(150, 0, 0, 0);

        private readonly IAssetSource _assets;
        private readonly string _assetDir;
        private readonly string _renderer;
        private readonly CharacterLayout _layout;
        private readonly Dictionary<string, Bitmap> _rawCache = new Dictionary<string, Bitmap>();
        private readonly Dictionary<string, Bitmap> _scaledCache = new Dictionary<string, Bitmap>();
        private Bitmap _auroraCache;
        private string _auroraCacheKey = "";
        private string _lastDockSide = "right";
        private bool _lastSpriteDrawn;

        public DeepSeekCharacterView(IAssetSource assets) : this(assets, "deepseek/default") { }

        public DeepSeekCharacterView(IAssetSource assets, string assetDir) : this(assets, assetDir, null) { }

        public DeepSeekCharacterView(IAssetSource assets, string assetDir, string renderer)
        {
            _assets = assets;
            _assetDir = string.IsNullOrEmpty(assetDir) ? "deepseek/default" : assetDir.Replace('\\', '/').TrimEnd('/');
            _layout = LayoutLoader.LoadFromFile(assets.ResolvePath(_assetDir + "/layout.json"));
            _renderer = string.IsNullOrEmpty(renderer) ? "deepseek-balance" : renderer;
        }

        public CharacterLayout Layout { get { return _layout; } }
        public int LayoutCanvasWidth { get { return _layout.CanvasWidth; } }
        public int LayoutCanvasHeight { get { return _layout.CanvasHeight; } }
        public bool HasUsableSkinFrame { get { return _lastSpriteDrawn; } }

        public bool ResolveMirror(string dockMode, bool flipExtra)
        {
            if (dockMode == "left" || dockMode == "right") _lastDockSide = dockMode;
            return (_lastDockSide == "left") ^ flipExtra;
        }

        public float GetVisibleBottomAnchorY()
        {
            return _layout.VisibleBodyBottomY.HasValue ? _layout.VisibleBodyBottomY.Value : DeepSeekModule.DefaultVisibleBodyBottomY;
        }

        public int GetActionDurationMs(ShortActionKind kind)
        {
            ActionSpec spec;
            string key = kind == ShortActionKind.Enter ? "enter" : "consume";
            if (kind != ShortActionKind.None && _layout.Actions != null && _layout.Actions.TryGetValue(key, out spec) && spec.DurationMs > 0)
                return spec.DurationMs;
            return kind == ShortActionKind.Enter ? 680 : 860;
        }

        public void Draw(IDrawSurface surface, CharacterFrame frame)
        {
            Graphics g = surface.Graphics;
            g.SmoothingMode = SmoothingMode.HighQuality;
            g.InterpolationMode = InterpolationMode.HighQualityBicubic;
            g.PixelOffsetMode = PixelOffsetMode.HighQuality;
            g.TextRenderingHint = System.Drawing.Text.TextRenderingHint.AntiAlias;

            float sx = surface.Width / (float)Math.Max(1, _layout.CanvasWidth);
            float sy = surface.Height / (float)Math.Max(1, _layout.CanvasHeight);
            float ox = 0f, oy = 0f;
            if (frame.ShortAction == ShortActionKind.Enter)
            {
                float p = Clamp01(frame.ActionProgress);
                float ease = 1f - (float)Math.Pow(1.0 - p, 3);
                oy = (float)(22.0 * (1.0 - ease)) * sy;
            }
            else if (frame.ShortAction == ShortActionKind.Consume)
            {
                float p = Clamp01(frame.ActionProgress);
                ox = (float)(Math.Sin(p * Math.PI * 5.0) * (1.0 - p) * 8.0) * sx;
                oy = (float)(Math.Sin(p * Math.PI) * 3.0) * sy;
            }

            string rel = _layout.ImageForGroup(frame.State, frame.ShortAction);
            Bitmap sprite = GetScaledSprite(rel, surface.Width, surface.Height);
            _lastSpriteDrawn = sprite != null;
            if (sprite == null) return;

            GraphicsState state = g.Save();
            if (frame.Mirror)
            {
                g.TranslateTransform(surface.Width + ox, oy);
                g.ScaleTransform(-1f, 1f);
                g.DrawImage(sprite, new RectangleF(0, 0, surface.Width, surface.Height));
            }
            else
            {
                g.DrawImage(sprite, new RectangleF(ox, oy, surface.Width, surface.Height));
            }
            g.Restore(state);

            DrawTabletText(g, frame, sx, sy, ox, oy);
            if (frame.IsTestMode) DrawTestBadge(g, surface);
        }

        private void DrawTabletText(Graphics g, CharacterFrame frame, float sx, float sy, float ox, float oy)
        {
            List<Vec2> quad;
            if (_layout.Quads == null || !_layout.Quads.TryGetValue("panel", out quad) || quad == null || quad.Count != 4) return;

            decimal balance, today;
            bool hasBalance = DeepSeekUiText.TryGetAmount(frame, DeepSeekProtocol.MetricBalance, out balance);
            bool hasToday = DeepSeekUiText.TryGetAmount(frame, DeepSeekProtocol.MetricTodayRecorded, out today);
            string balanceText = hasBalance ? DeepSeekUiText.FormatBoardBalance(balance) : "—";
            string todayText = hasToday ? DeepSeekUiText.FormatBoardToday(today) : "—";

            if (string.Equals(_renderer, "deepseek-aurora", StringComparison.Ordinal))
            {
                DrawAuroraTabletPanel(g, frame, quad, balanceText, todayText, sx, sy, ox, oy);
                return;
            }

            float cx = 0f, cy = 0f;
            for (int i = 0; i < 4; i++) { cx += quad[i].X; cy += quad[i].Y; }
            cx *= 0.25f; cy *= 0.25f;
            float angle = (float)(Math.Atan2(quad[1].Y - quad[0].Y, quad[1].X - quad[0].X) * 180.0 / Math.PI);

            GraphicsState panelState = g.Save();
            float logicalCenterX = frame.Mirror ? _layout.CanvasWidth - cx : cx;
            g.TranslateTransform(logicalCenterX * sx + ox, cy * sy + oy);
            g.RotateTransform(frame.Mirror ? -angle : angle);
            g.ScaleTransform(sx, sy);

            using (var bar1 = DrawUtil.RoundRect(-180f, -62f, 9f, 38f, 4.5f))
            using (var bar2 = DrawUtil.RoundRect(-180f, 24f, 9f, 38f, 4.5f))
            using (var barBrush = new SolidBrush(BarColor))
            {
                g.FillPath(barBrush, bar1);
                g.FillPath(barBrush, bar2);
            }

            using (var fl = new Font("Microsoft YaHei UI", LabelFontSize, FontStyle.Bold, GraphicsUnit.Pixel))
            {
                DrawLeftLabel(g, "余额", fl, -43f);
                DrawLeftLabel(g, "今日已记", fl, 43f);
                DrawProtectedAmount(g, "余额", balanceText, fl, -43f);
                DrawProtectedAmount(g, "今日已记", todayText, fl, 43f);
            }

            g.Restore(panelState);
        }

        private void DrawAuroraTabletPanel(Graphics g, CharacterFrame frame, List<Vec2> quad, string balanceText, string todayText,
            float sx, float sy, float ox, float oy)
        {
            float lw = (float)Math.Sqrt(Math.Pow(quad[1].X - quad[0].X, 2) + Math.Pow(quad[1].Y - quad[0].Y, 2));
            float lh = (float)Math.Sqrt(Math.Pow(quad[3].X - quad[0].X, 2) + Math.Pow(quad[3].Y - quad[0].Y, 2));
            if (lw < 20f || lh < 20f) return;

            bool lowAccent = frame.State == SustainedState.Low || frame.State == SustainedState.Exhausted || frame.IsExhaustedExplicit;
            string key = balanceText + "|" + todayText + "|" + lowAccent.ToString();
            if (_auroraCache == null || !string.Equals(_auroraCacheKey, key, StringComparison.Ordinal))
            {
                var next = DeepSeekAuroraPanelRenderer.BuildPanel(lw, lh, balanceText, todayText, lowAccent, _layout.PanelStyle);
                if (_auroraCache != null) _auroraCache.Dispose();
                _auroraCache = next;
                _auroraCacheKey = next != null ? key : "";
            }
            if (_auroraCache == null) return;

            var sq = new PointF[4];
            for (int i = 0; i < 4; i++)
            {
                float px = frame.Mirror ? (_layout.CanvasWidth - quad[i].X) * sx + ox : quad[i].X * sx + ox;
                sq[i] = new PointF(px, oy + quad[i].Y * sy);
            }
            PointF d0 = frame.Mirror ? sq[1] : sq[0];
            PointF d1 = frame.Mirror ? sq[0] : sq[1];
            PointF d2 = frame.Mirror ? sq[2] : sq[3];
            var state = g.Save();
            g.InterpolationMode = InterpolationMode.HighQualityBicubic;
            g.SmoothingMode = SmoothingMode.HighQuality;
            g.DrawImage(_auroraCache, new[] { d0, d1, d2 });
            g.Restore(state);
        }

        private static void DrawLeftLabel(Graphics g, string label, Font font, float centerY)
        {
            using (var fmt = (StringFormat)StringFormat.GenericTypographic.Clone())
            using (var lb = new SolidBrush(LabelColor))
            using (var sb = new SolidBrush(LabelShadowColor))
            {
                fmt.Alignment = StringAlignment.Near;
                fmt.LineAlignment = StringAlignment.Center;
                fmt.FormatFlags |= StringFormatFlags.NoWrap;
                string s = label ?? "";
                var r = new RectangleF(LabelStartX, centerY - 50f, 2000f, 100f);
                var rs = new RectangleF(r.X + 2.2f, r.Y + 2.2f, r.Width, r.Height);
                g.DrawString(s, font, sb, rs, fmt);
                g.DrawString(s, font, lb, r, fmt);
            }
        }

        private static void DrawProtectedAmount(Graphics g, string label, string amount, Font labelFont, float centerY)
        {
            string s = amount ?? "";
            float labelW = g.MeasureString(label ?? "", labelFont, new SizeF(10000f, 1000f), StringFormat.GenericTypographic).Width;
            using (var fa = new Font("Segoe UI", AmountFontSize, FontStyle.Bold, GraphicsUnit.Pixel))
            {
                SizeF aw = g.MeasureString(s, fa, new SizeF(10000f, 1000f), StringFormat.GenericTypographic);
                float availW = AmountRightX - (LabelStartX + labelW + MinLabelAmountGap);
                float size = AmountFontSize;
                if (aw.Width > availW && aw.Width > 0.01f && availW > 8f)
                    size = Math.Max(8f, AmountFontSize * (availW / aw.Width));
                using (var fitFont = new Font("Segoe UI", size, FontStyle.Bold, GraphicsUnit.Pixel))
                using (var fmt = (StringFormat)StringFormat.GenericTypographic.Clone())
                using (var ab = new SolidBrush(AmountColor))
                using (var sb = new SolidBrush(AmountShadowColor))
                {
                    fmt.Alignment = StringAlignment.Far;
                    fmt.LineAlignment = StringAlignment.Center;
                    fmt.FormatFlags |= StringFormatFlags.NoWrap;
                    var r = new RectangleF(AmountRightX - 2000f, centerY - 50f, 2000f, 100f);
                    var rs = new RectangleF(r.X + 2.5f, r.Y + 2.5f, r.Width, r.Height);
                    g.DrawString(s, fitFont, sb, rs, fmt);
                    g.DrawString(s, fitFont, ab, r, fmt);
                }
            }
        }

        private Bitmap GetRaw(string relPath)
        {
            if (string.IsNullOrEmpty(relPath)) return null;
            Bitmap bmp;
            if (_rawCache.TryGetValue(relPath, out bmp)) return bmp;
            try { bmp = (Bitmap)_assets.LoadImage(_assetDir + "/" + relPath); }
            catch { bmp = null; }
            if (bmp != null) _rawCache[relPath] = bmp;
            return bmp;
        }

        private Bitmap GetScaledSprite(string relPath, int width, int height)
        {
            if (string.IsNullOrEmpty(relPath)) return null;
            string key = relPath + "|" + width + "x" + height;
            Bitmap cached;
            if (_scaledCache.TryGetValue(key, out cached)) return cached;
            Bitmap raw = GetRaw(relPath);
            if (raw == null) return null;
            var scaled = new Bitmap(Math.Max(1, width), Math.Max(1, height), PixelFormat.Format32bppArgb);
            using (var g = Graphics.FromImage(scaled))
            {
                g.SmoothingMode = SmoothingMode.HighQuality;
                g.InterpolationMode = InterpolationMode.HighQualityBicubic;
                g.PixelOffsetMode = PixelOffsetMode.HighQuality;
                g.CompositingMode = CompositingMode.SourceCopy;
                g.DrawImage(raw, new Rectangle(0, 0, scaled.Width, scaled.Height), 0, 0, raw.Width, raw.Height, GraphicsUnit.Pixel);
            }
            if (_scaledCache.Count >= 10)
            {
                foreach (var kv in _scaledCache) kv.Value.Dispose();
                _scaledCache.Clear();
            }
            _scaledCache[key] = scaled;
            return scaled;
        }

        private static void DrawTestBadge(Graphics g, IDrawSurface surface)
        {
            float scale = surface.Height / 1024f;
            float w = 76 * scale, h = 30 * scale, x = surface.Width - w - 18 * scale, y = 12 * scale;
            using (GraphicsPath path = DrawUtil.RoundRect(x, y, w, h, h / 2f))
            using (var b = new SolidBrush(Color.FromArgb(235, 255, 193, 7)))
                g.FillPath(b, path);
            using (var f = new Font("Microsoft YaHei UI", 15 * scale, FontStyle.Bold, GraphicsUnit.Pixel))
                DrawUtil.TextCenter(g, "测试", f, Color.FromArgb(255, 30, 32, 40), new RectangleF(x, y, w, h));
        }

        private static float Clamp01(float v) { return v < 0 ? 0 : (v > 1 ? 1 : v); }

        public void ReleaseHeavyResources()
        {
            foreach (var kv in _scaledCache) kv.Value.Dispose();
            _scaledCache.Clear();
            if (_auroraCache != null) { _auroraCache.Dispose(); _auroraCache = null; _auroraCacheKey = ""; }
        }

        public void Dispose()
        {
            ReleaseHeavyResources();
            foreach (var kv in _rawCache) kv.Value.Dispose();
            _rawCache.Clear();
        }
    }
}
