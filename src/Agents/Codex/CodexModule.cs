using System;
using System.Collections.Generic;
using AiQuotaPet.Agents.Codex.Data;
using AiQuotaPet.Agents.Codex.Policy;
using AiQuotaPet.Agents.Codex.View;
using AiQuotaPet.Contracts;

namespace AiQuotaPet.Agents.Codex
{
    public sealed class CodexModule : IAgentModule, ISkinModule
    {
        private readonly double _lowRemainingPercent;
        private readonly bool _persistentSession;

        public CodexModule(double lowRemainingPercent, bool persistentSession)
        {
            _lowRemainingPercent = lowRemainingPercent;
            _persistentSession = persistentSession;
        }

        public AgentDescriptor Describe()
        {
            return new AgentDescriptor
            {
                Id = "codex",
                DisplayName = "Codex 龙娘",
                DefaultSkin = "default",
                ProcessNames = new List<string> { "ChatGPT.exe" },
                DefaultSizePx = 454,
                IconAsset = "",
                RequiredMetricKeys = new List<string> { "long_used", "short_used" },
                Metrics = new List<MetricDefinition>
                {
                    new MetricDefinition { Key = "long_used", Label = "周已用", Unit = "%", PeriodMinutes = 10080, ValueKind = "used", SortOrder = 1, DefaultRect = new LayoutRect(110, 720, 240, 90) },
                    new MetricDefinition { Key = "long_remaining", Label = "周剩余", Unit = "%", PeriodMinutes = 10080, ValueKind = "remaining", SortOrder = 2, DefaultRect = new LayoutRect(380, 720, 240, 90) },
                    new MetricDefinition { Key = "short_used", Label = "5小时已用", Unit = "%", PeriodMinutes = 300, ValueKind = "used", SortOrder = 3, DefaultRect = new LayoutRect(650, 720, 240, 90) }
                }
            };
        }

        public IQuotaProvider CreateProvider() { return new CodexQuotaProvider(_persistentSession, 20000); }
        public IQuotaPolicy CreatePolicy() { return new CodexQuotaPolicy(_lowRemainingPercent); }
        public ICharacterView CreateView(IAssetSource assets) { return new CodexPlaceholderView(assets); }

        public IList<string> GetSupportedRenderers() { return new List<string> { "codex-handheld" }; }

        public string ResolveRenderer(string requestedRenderer)
        {
            if (string.IsNullOrEmpty(requestedRenderer)) return "codex-handheld";
            return string.Equals(requestedRenderer, "codex-handheld", StringComparison.Ordinal) ? "codex-handheld" : null;
        }

        public void ApplySkinDefaults(SkinDescriptor skin, CharacterLayout layout, SkinManifest manifest)
        {
            string display = manifest != null ? manifest.DisplayName : null;
            if (string.IsNullOrEmpty(display))
                display = skin.SkinId == "default" ? "ChatGPT V1" : (skin.SkinId == "v2" ? "ChatGPT V2" : skin.SkinId);
            skin.DisplayName = display;
            skin.CanvasWidth = layout.CanvasWidth;
            skin.CanvasHeight = layout.CanvasHeight;
            skin.BodyCenterX = manifest != null && manifest.BodyCenterX.HasValue ? manifest.BodyCenterX.Value : (skin.SkinId == "default" ? layout.PivotX : 858.5f);
            skin.BodyTopY = manifest != null && manifest.BodyTopY.HasValue ? manifest.BodyTopY.Value : 0f;
            skin.BodyBottomY = manifest != null && manifest.BodyBottomY.HasValue ? manifest.BodyBottomY.Value : (float)layout.CanvasHeight;
            skin.UseBodyHeightScale = manifest != null && manifest.BodyTopY.HasValue && manifest.BodyBottomY.HasValue;
            ActionSpec spec;
            skin.ActionMarginX = layout.Actions != null && layout.Actions.TryGetValue("consume", out spec) && spec != null ? Math.Abs(spec.OffsetX) : 0f;
        }

        public ICharacterView CreateView(IAssetSource assets, SkinDescriptor skin)
        {
            return new CodexPlaceholderView(assets, skin.AssetDir, false);
        }
    }
}
