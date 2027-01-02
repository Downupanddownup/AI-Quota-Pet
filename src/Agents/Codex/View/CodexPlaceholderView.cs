using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.IO;
using AiQuotaPet.Contracts;
using AiQuotaPet.Presentation;
using AiQuotaPet.Storage;

namespace AiQuotaPet.Agents.Codex.View
{
    public sealed class CodexPlaceholderView : ICharacterView, IResourceReleasable, IMirrorPolicy, IActionTiming, ICanvasLayoutInfo, ISkinViewValidation, IBodyBottomAnchorPolicy
    {
        private readonly IAssetSource _assets;
        private readonly string _assetDir;
        private readonly bool _strictHandheldOnly;
        private CharacterLayout _layout;
        private bool _useHandheldBoard;
        private string _layoutFallbackReason = "";
        private string _lastDockSide = "right";
        private readonly Dictionary<string, Bitmap> _scaledCache = new Dictionary<string, Bitmap>();
        private readonly CodexPanelRenderer _panelRenderer;

        public CodexPlaceholderView(IAssetSource assets) : this(assets, "codex/default", false)
        {
        }

        public CodexPlaceholderView(IAssetSource assets, string assetDir, bool strictHandheldOnly)
        {
            _assets = assets;
            _assetDir = string.IsNullOrEmpty(assetDir) ? "codex/default" : assetDir.Replace('\\', '/').TrimEnd('/');
            _strictHandheldOnly = strictHandheldOnly;
            _panelRenderer = new CodexPanelRenderer(assets, _assetDir == "codex/default");
            _layout = LoadLayout(assets, _assetDir, strictHandheldOnly, out _useHandheldBoard, out _layoutFallbackReason);
        }

        public bool LastFrameHasSprite { get; private set; }
        public bool HasUsableSkinFrame { get { return _useHandheldBoard && LastFrameHasSprite && LayoutFallbackReason == ""; } }

        public CharacterLayout Layout { get { return _layout; } }
        public bool UseHandheldBoard { get { return _useHandheldBoard; } }
        public string LayoutFallbackReason { get { return _layoutFallbackReason; } }
        public int LayoutCanvasWidth { get { return _layout.CanvasWidth; } }
        public int LayoutCanvasHeight { get { return _layout.CanvasHeight; } }

        public bool ResolveMirror(string dockMode, bool flipExtra)
        {
            if (!_useHandheldBoard) return flipExtra;
            if (dockMode == "left" || dockMode == "right") _lastDockSide = dockMode;
            return (_lastDockSide == "left") ^ flipExtra;
        }

        public float GetVisibleBottomAnchorY() { return _layout.CanvasHeight; }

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
            var g = surface.Graphics;
            g.SmoothingMode = SmoothingMode.AntiAlias;
            g.InterpolationMode = InterpolationMode.HighQualityBicubic;
            g.PixelOffsetMode = PixelOffsetMode.HighQuality;
            g.TextRenderingHint = System.Drawing.Text.TextRenderingHint.AntiAlias;

            if (_useHandheldBoard)
            {
                float hsx = surface.Width / (float)_layout.CanvasWidth;
                float hsy = surface.Height / (float)_layout.CanvasHeight;
                float hox, hoy;
                ResolveHandheldOffset(frame, hsx, hsy, out hox, out hoy);
                string hRel = _layout.ImageForGroup(frame.State, frame.ShortAction);
                Bitmap hSprite = GetScaledSprite(hRel, surface);
                if (hSprite != null)
                {
                    var hState = g.Save();
                    if (frame.Mirror)
                    {
                        g.TranslateTransform(hox + surface.Width, hoy);
                        g.ScaleTransform(-1f, 1f);
                        g.DrawImage(hSprite, 0, 0, surface.Width, surface.Height);
                    }
                    else
                    {
                        g.DrawImage(hSprite, new RectangleF(hox, hoy, surface.Width, surface.Height));
                    }
                    g.Restore(hState);

                    LastFrameHasSprite = true;
                    List<Vec2> quad = _layout.Quads["panel"];
                    PointF[] screenQuad = new PointF[4];
                    for (int i = 0; i < 4; i++)
                    {
                        float lx = frame.Mirror ? _layout.CanvasWidth - quad[i].X : quad[i].X;
                        screenQuad[i] = new PointF(lx * hsx + hox, quad[i].Y * hsy + hoy);
                    }
                    _panelRenderer.Draw(g, _layout, frame, screenQuad, hsx, hsy, hox, hoy);
                    if (frame.IsTestMode) DrawHandheldTestBadge(g, surface, hsx, hsy);
                    return;
                }

                LastFrameHasSprite = false;
                if (_strictHandheldOnly) return;
                _useHandheldBoard = false;
                _layoutFallbackReason = "handheld_image_unavailable_restore_placeholder_layout";
                _layout = CreateLegacyPlaceholderLayout();
                ReleaseScaledCache();
            }

            LastFrameHasSprite = false;
            float sx = surface.Width / (float)_layout.CanvasWidth;
            float sy = surface.Height / (float)_layout.CanvasHeight;

            float ox = 0, oy = 0;
            if (frame.ShortAction == ShortActionKind.Enter)
            {
                float p = Clamp01(frame.ActionProgress);
                float ease = 1f - (float)Math.Pow(1.0 - p, 3);
                oy = (float)(36.0 * (1.0 - ease)) * sy;
            }
            else if (frame.ShortAction == ShortActionKind.Consume)
            {
                float p = Clamp01(frame.ActionProgress);
                ox = (float)(Math.Sin(p * Math.PI * 4.0) * (1.0 - p) * 14.0) * sx;
            }

            string relImage = _layout.ImageForGroup(frame.State, frame.ShortAction);
            Bitmap sprite = GetScaledSprite(relImage, surface);
            if (sprite != null)
            {
                var state = g.Save();
                if (frame.Mirror)
                {
                    g.TranslateTransform(surface.Width, 0);
                    g.ScaleTransform(-1f, 1f);
                    g.DrawImage(sprite, new RectangleF(ox, oy, surface.Width, surface.Height));
                }
                else
                {
                    g.DrawImage(sprite, new RectangleF(ox, oy, surface.Width, surface.Height));
                }
                g.Restore(state);
            }

            DrawStateBanner(g, frame, sx, sy, ox, oy);
            DrawMetricCards(g, frame, sx, sy);

            if (frame.IsTestMode) DrawTestBadge(g, surface, sx, sy);
        }

        private void ResolveHandheldOffset(CharacterFrame frame, float sx, float sy, out float ox, out float oy)
        {
            ox = 0; oy = 0;
            ActionSpec spec = null;
            if (frame.ShortAction == ShortActionKind.Enter)
            {
                if (_layout.Actions != null) _layout.Actions.TryGetValue("enter", out spec);
                float offY = spec != null ? spec.OffsetY : -36f;
                float offX = spec != null ? spec.OffsetX : 0f;
                float p = Clamp01(frame.ActionProgress);
                float ease = 1f - (float)Math.Pow(1.0 - p, 3);
                float remain = 1f - ease;
                ox = offX * remain * sx;
                oy = offY * remain * sy;
            }
            else if (frame.ShortAction == ShortActionKind.Consume)
            {
                if (_layout.Actions != null) _layout.Actions.TryGetValue("consume", out spec);
                float offX = spec != null ? spec.OffsetX : 14f;
                float p = Clamp01(frame.ActionProgress);
                float wave = (float)Math.Sin(p * Math.PI * 4.0) * (1f - p);
                ox = wave * offX * sx;
            }
        }

        private static CharacterLayout LoadLayout(IAssetSource assets, string assetDir, bool strictOnly, out bool useHandheld, out string reason)
        {
            useHandheld = false;
            reason = "";
            CharacterLayout loaded;
            try
            {
                loaded = LayoutLoader.LoadFromFile(assets.ResolvePath(assetDir + "/layout.json"));
            }
            catch (Exception ex)
            {
                reason = "layout_load_failed:" + ex.GetType().Name;
                if (strictOnly) throw new System.IO.InvalidDataException(reason, ex);
                return CreateLegacyPlaceholderLayout();
            }

            var errors = LayoutLoader.Validate(loaded, "codex", null);
            if (errors.Count > 0)
            {
                reason = "layout_invalid:" + string.Join(",", new List<string>(errors).ToArray());
                if (strictOnly) throw new System.IO.InvalidDataException(reason);
                return CreateLegacyPlaceholderLayout();
            }

            List<Vec2> quad;
            bool hasPanel = loaded.Quads != null && loaded.Quads.TryGetValue("panel", out quad)
                && quad != null && quad.Count == 4 && loaded.Ring != null;
            if (!hasPanel)
            {
                reason = "layout_incomplete_use_placeholder";
                if (strictOnly) throw new System.IO.InvalidDataException(reason);
                if (HasCompleteLegacyRegions(loaded)) { reason = ""; return loaded; }
                return CreateLegacyPlaceholderLayout();
            }

            if (!CanDecode(assets, assetDir, loaded.FallbackImage) && !CanDecode(assets, assetDir, loaded.Images["normal"]))
            {
                reason = "handheld_no_usable_image";
                if (strictOnly) throw new System.IO.InvalidDataException(reason);
                return CreateLegacyPlaceholderLayout();
            }

            useHandheld = true;
            return loaded;
        }

        private static bool HasCompleteLegacyRegions(CharacterLayout layout)
        {
            return layout.Regions != null
                && layout.Regions.ContainsKey("long_used") && layout.Regions["long_used"] != null
                && layout.Regions.ContainsKey("long_remaining") && layout.Regions["long_remaining"] != null
                && layout.Regions.ContainsKey("short_used") && layout.Regions["short_used"] != null;
        }

        private static bool CanDecode(IAssetSource assets, string assetDir, string relImage)
        {
            if (string.IsNullOrEmpty(relImage)) return false;
            try
            {
                using (Image img = assets.LoadImage(assetDir + "/" + relImage)) return img != null && img.Width > 0;
            }
            catch { return false; }
        }

        public static CharacterLayout CreateLegacyPlaceholderLayout()
        {
            return new CharacterLayout
            {
                FormatVersion = 1,
                AgentId = "codex",
                CanvasWidth = 1200,
                CanvasHeight = 1100,
                PivotX = 600,
                PivotY = 1080,
                MirrorCharacters = false,
                FallbackImage = "images/placeholder.png",
                Images = new Dictionary<string, string>
                {
                    { "normal", "images/placeholder.png" },
                    { "low", "images/placeholder.png" },
                    { "offline", "images/placeholder.png" },
                    { "enter", "images/placeholder.png" },
                    { "consume", "images/placeholder.png" }
                },
                Regions = new Dictionary<string, LayoutRect>
                {
                    { "long_used", new LayoutRect(70, 840, 320, 190) },
                    { "long_remaining", new LayoutRect(440, 840, 320, 190) },
                    { "short_used", new LayoutRect(810, 840, 320, 190) }
                },
                Quads = new Dictionary<string, List<Vec2>>(),
                Ring = null,
                Actions = new Dictionary<string, ActionSpec>
                {
                    { "enter", new ActionSpec { DurationMs = 680, OffsetX = 0, OffsetY = -36, ScaleDelta = 0 } },
                    { "consume", new ActionSpec { DurationMs = 860, OffsetX = 14, OffsetY = 0, ScaleDelta = 0 } }
                }
            };
        }

        private Bitmap GetScaledSprite(string relImage, IDrawSurface surface)
        {
            string fullRel = _assetDir + "/" + relImage;
            string key = fullRel + "|" + surface.Width + "x" + surface.Height;
            Bitmap cached;
            if (_scaledCache.TryGetValue(key, out cached)) return cached;

            Bitmap scaled = TryCreateScaled(fullRel, surface);
            if (scaled == null && !string.IsNullOrEmpty(_layout.FallbackImage) && relImage != _layout.FallbackImage)
                scaled = TryCreateScaled(_assetDir + "/" + _layout.FallbackImage, surface);
            string normalRel;
            if (scaled == null && _strictHandheldOnly && _layout.Images != null && _layout.Images.TryGetValue("normal", out normalRel)
                && !string.IsNullOrEmpty(normalRel) && normalRel != relImage && normalRel != _layout.FallbackImage)
                scaled = TryCreateScaled(_assetDir + "/" + normalRel, surface);
            if (scaled == null) return null;

            ReleaseScaledCache();
            _scaledCache[key] = scaled;
            return scaled;
        }

        private Bitmap TryCreateScaled(string assetsRelPath, IDrawSurface surface)
        {
            Bitmap scaled = null;
            try
            {
                using (Image raw = _assets.LoadImage(assetsRelPath))
                {
                    scaled = new Bitmap(surface.Width, surface.Height, PixelFormat.Format32bppArgb);
                    using (var g = Graphics.FromImage(scaled))
                    {
                        g.CompositingMode = CompositingMode.SourceCopy;
                        g.InterpolationMode = InterpolationMode.HighQualityBicubic;
                        g.DrawImage(raw, new Rectangle(0, 0, surface.Width, surface.Height), 0, 0, raw.Width, raw.Height, GraphicsUnit.Pixel);
                    }
                }
                return scaled;
            }
            catch
            {
                if (scaled != null) { try { scaled.Dispose(); } catch { } }
                return null;
            }
        }

        private void DrawStateBanner(Graphics g, CharacterFrame frame, float sx, float sy, float ox, float oy)
        {
            float x = 70 * sx + ox, y = 748 * sy + oy, w = 1060 * sx, h = 62 * sy;
            using (var p = DrawUtil.RoundRect(x, y, w, h, 22 * sx))
            using (var b = new SolidBrush(Color.FromArgb(215, 20, 28, 46))) g.FillPath(b, p);

            string text;
            Color color = Color.FromArgb(235, 235, 245, 255);
            if (frame.ShortAction == ShortActionKind.Consume)
            {
                text = "消耗提醒" + (string.IsNullOrEmpty(frame.ActionDeltaText) ? "" : "  " + frame.ActionDeltaText);
                color = Color.FromArgb(255, 255, 196, 130);
            }
            else if (frame.ShortAction == ShortActionKind.Enter)
            {
                text = "Codex 龙娘入场";
                color = Color.FromArgb(255, 165, 218, 255);
            }
            else if (frame.State == SustainedState.Offline)
            {
                text = "离线 · 额度暂不可用" + (frame.Snapshot.HasUsableMetrics ? "（显示上次有效值）" : "");
                color = Color.FromArgb(255, 180, 198, 224);
            }
            else if (frame.State == SustainedState.Exhausted || frame.IsExhaustedExplicit)
            {
                text = "已耗尽提醒 · 请查看标红指标";
                color = Color.FromArgb(255, 255, 128, 118);
            }
            else if (frame.State == SustainedState.Low)
            {
                text = "见底提醒 · 短周期/长周期偏紧";
                color = Color.FromArgb(255, 255, 196, 118);
            }
            else
            {
                text = frame.IsUpdating ? "正在更新额度..." : (frame.IsStale ? "显示上次读数 · 更新失败" : "Codex 龙娘 · 常态陪伴");
            }

            using (var f = new Font("Microsoft YaHei UI", 26 * sy, FontStyle.Bold, GraphicsUnit.Pixel))
                DrawUtil.TextCenter(g, text, f, color, new RectangleF(x + 12 * sx, y, w - 24 * sx, h));
        }

        private void DrawMetricCards(Graphics g, CharacterFrame frame, float sx, float sy)
        {
            string[] keys = { "long_used", "long_remaining", "short_used" };
            foreach (string key in keys)
            {
                LayoutRect lr;
                if (!_layout.Regions.TryGetValue(key, out lr)) continue;
                RectangleF r = new RectangleF(lr.X * sx, lr.Y * sy, lr.W * sx, lr.H * sy);
                var m = frame.Snapshot.GetMetric(key);

                bool attention = frame.AttentionKeys != null && frame.AttentionKeys.Contains(key) && frame.State != SustainedState.Offline;
                bool exhausted = frame.State == SustainedState.Exhausted && attention;
                Color border = exhausted ? Color.FromArgb(255, 245, 92, 88) : (attention ? Color.FromArgb(255, 255, 176, 92) : Color.FromArgb(150, 110, 170, 230));
                float borderW = attention ? 4f * sx : 2f * sx;

                using (var path = DrawUtil.RoundRect(r.X, r.Y, r.Width, r.Height, 22 * sx))
                using (var fill = new SolidBrush(Color.FromArgb(232, 22, 31, 52)))
                    g.FillPath(fill, path);
                using (var pen = new Pen(border, borderW)) using (var path = DrawUtil.RoundRect(r.X, r.Y, r.Width, r.Height, 22 * sx))
                    g.DrawPath(pen, path);

                string label = m != null && !string.IsNullOrEmpty(m.Label) ? m.Label : DefaultLabel(key);
                string valueText = "--";
                bool missing = m == null || !m.Value.HasValue || m.Status == MetricStatus.Missing;
                if (!missing)
                {
                    bool integer = Math.Abs(m.Value.Value - Math.Round(m.Value.Value)) < 0.0001;
                    valueText = (integer ? DrawUtil.FormatNumber(m.Value.Value, true) : Math.Round(m.Value.Value, 2).ToString("0.##", System.Globalization.CultureInfo.InvariantCulture)) + (m.Unit == "%" ? "%" : "");
                }

                Color valColor = missing ? Color.FromArgb(255, 140, 152, 176) : (exhausted ? Color.FromArgb(255, 255, 128, 118) : Color.FromArgb(255, 244, 248, 255));
                using (var lf = new Font("Microsoft YaHei UI", 23 * sy, FontStyle.Regular, GraphicsUnit.Pixel))
                using (var lb = new SolidBrush(Color.FromArgb(255, 178, 194, 222)))
                using (var sf = new StringFormat { Alignment = StringAlignment.Center, LineAlignment = StringAlignment.Center })
                    g.DrawString(label, lf, lb, new RectangleF(r.X, r.Y + 10 * sy, r.Width, r.Height * 0.34f), sf);

                using (var vf = new Font("Arial", (valueText.Length >= 6 ? 40 : 48) * sy, FontStyle.Bold, GraphicsUnit.Pixel))
                    DrawUtil.TextCenter(g, valueText, vf, valColor, new RectangleF(r.X + 6 * sx, r.Y + r.Height * 0.36f, r.Width - 12 * sx, r.Height * 0.52f));
            }
        }

        private static string DefaultLabel(string key)
        {
            if (key == "long_used") return "周已用";
            if (key == "long_remaining") return "周剩余";
            return "5小时已用";
        }

        private static void DrawHandheldTestBadge(Graphics g, IDrawSurface s, float sx, float sy)
        {
            float w = 136 * sx, h = 62 * sy, x = s.Width - w - 24 * sx, y = 20 * sy;
            using (var p = DrawUtil.RoundRect(x, y, w, h, h / 2)) using (var b = new SolidBrush(Color.FromArgb(240, 255, 193, 7)))
                g.FillPath(b, p);
            using (var f = new Font("Microsoft YaHei UI", 32 * sy, FontStyle.Bold, GraphicsUnit.Pixel))
                DrawUtil.TextCenter(g, "测试", f, Color.FromArgb(255, 30, 32, 40), new RectangleF(x, y, w, h));
        }

        private static void DrawTestBadge(Graphics g, IDrawSurface s, float sx, float sy)
        {
            float w = 110 * sx, h = 46 * sy, x = s.Width - w - 28 * sx, y = 22 * sy;
            using (var p = DrawUtil.RoundRect(x, y, w, h, h / 2)) using (var b = new SolidBrush(Color.FromArgb(240, 255, 193, 7)))
                g.FillPath(b, p);
            using (var f = new Font("Microsoft YaHei UI", 24 * sy, FontStyle.Bold, GraphicsUnit.Pixel))
                DrawUtil.TextCenter(g, "测试模式", f, Color.FromArgb(255, 30, 32, 40), new RectangleF(x, y, w, h));
        }

        private static float Clamp01(float v) { return v < 0 ? 0 : (v > 1 ? 1 : v); }

        private void ReleaseScaledCache()
        {
            foreach (var kv in _scaledCache) kv.Value.Dispose();
            _scaledCache.Clear();
        }

        public void ReleaseHeavyResources()
        {
            ReleaseScaledCache();
            _panelRenderer.ReleaseHeavyResources();
        }

        public void Dispose()
        {
            ReleaseHeavyResources();
            _panelRenderer.Dispose();
        }
    }
}
