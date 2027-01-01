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
        private const float TabletCenterX = 846f;
        private const float TabletCenterY = 985f;
        private const float TabletRotation = -5.65f;
        private const float TabletLeft = -168f;
        private const float TabletRight = 170f;
        private const float BalanceRowY = -47f;
        private const float TodayRowY = 40f;
        private const float BalanceMaxWidth = 246f;
        private const float TodayMaxWidth = 199f;

        private readonly IAssetSource _assets;
        private readonly string _assetDir;
        private readonly CharacterLayout _layout;
        private readonly Dictionary<string, Bitmap> _rawCache = new Dictionary<string, Bitmap>();
        private readonly Dictionary<string, Bitmap> _scaledCache = new Dictionary<string, Bitmap>();
        private readonly Font _labelFont;
        private string _lastDockSide = "right";
        private bool _lastSpriteDrawn;

        public DeepSeekCharacterView(IAssetSource assets) : this(assets, "deepseek/default") { }

        public DeepSeekCharacterView(IAssetSource assets, string assetDir)
        {
            _assets = assets;
            _assetDir = string.IsNullOrEmpty(assetDir) ? "deepseek/default" : assetDir.Replace('\\', '/').TrimEnd('/');
            _layout = LayoutLoader.LoadFromFile(assets.ResolvePath(_assetDir + "/layout.json"));
            _labelFont = new Font("Microsoft YaHei UI", 32f, FontStyle.Regular, GraphicsUnit.Pixel);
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

        public float GetVisibleBottomAnchorY() { return DeepSeekModule.DefaultVisibleBodyBottomY; }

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

            DrawTabletText(g, frame, surface, sx, sy, ox, oy);
            if (frame.IsTestMode) DrawTestBadge(g, surface);
        }

        private void DrawTabletText(Graphics g, CharacterFrame frame, IDrawSurface surface, float sx, float sy, float ox, float oy)
        {
            decimal balance, today;
            bool hasBalance = DeepSeekUiText.TryGetAmount(frame, DeepSeekProtocol.MetricBalance, out balance);
            bool hasToday = DeepSeekUiText.TryGetAmount(frame, DeepSeekProtocol.MetricTodayRecorded, out today);
            string balanceText = hasBalance ? DeepSeekUiText.FormatYuan(balance) : "—";
            string todayText = hasToday ? DeepSeekUiText.FormatYuan(today) : "—";
            // The compact label is only for the smallest preset; hover/tooltip always keeps the full wording.
            bool compact = surface.Height < 380f;
            string todayLabel = compact ? "今日" : "今日已记";

            GraphicsState state = g.Save();
            float logicalCenterX = frame.Mirror ? _layout.CanvasWidth - TabletCenterX : TabletCenterX;
            g.TranslateTransform(logicalCenterX * sx + ox, TabletCenterY * sy + oy);
            g.RotateTransform(frame.Mirror ? -TabletRotation : TabletRotation);
            g.ScaleTransform(sx, sy);

            DrawRow(g, "余额", balanceText, BalanceRowY, BalanceMaxWidth, 56f, Brushes.White);
            DrawRow(g, todayLabel, todayText, TodayRowY, TodayMaxWidth, 43f, Brushes.LightSkyBlue);
            g.Restore(state);
        }

        private void DrawRow(Graphics g, string label, string value, float centerY, float maxWidth, float startSize, Brush brush)
        {
            g.DrawString(label, _labelFont, brush, TabletLeft, centerY - 23f);
            float size = startSize;
            Font font;
            SizeF measured;
            while (true)
            {
                font = new Font("Segoe UI", size, FontStyle.Bold, GraphicsUnit.Pixel);
                measured = g.MeasureString(value, font);
                if (measured.Width <= maxWidth || size <= 10f) break;
                font.Dispose();
                size -= 1f;
            }
            try
            {
                g.DrawString(value, font, brush, TabletRight - measured.Width, centerY - measured.Height / 2f);
            }
            finally { font.Dispose(); }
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
        }

        public void Dispose()
        {
            ReleaseHeavyResources();
            foreach (var kv in _rawCache) kv.Value.Dispose();
            _rawCache.Clear();
            try { _labelFont.Dispose(); } catch { }
        }
    }
}
