using System;
using System.Collections.Generic;
using AiQuotaPet.Agents.Kimi.Data;
using AiQuotaPet.Agents.Kimi.Policy;
using AiQuotaPet.Agents.Kimi.View;
using AiQuotaPet.Contracts;

namespace AiQuotaPet.Agents.Kimi
{
    public sealed class KimiModule : IAgentModule, ISkinModule
    {
        private readonly double _lowRemainingPercent;

        public KimiModule(double lowRemainingPercent)
        {
            _lowRemainingPercent = lowRemainingPercent;
        }

        public AgentDescriptor Describe()
        {
            return new AgentDescriptor
            {
                Id = "kimi",
                DisplayName = "Kimi 娘",
                DefaultSkin = "default",
                ProcessNames = new List<string> { "Kimi Code.exe" },
                DefaultSizePx = 454,
                IconAsset = "kimi/default/pet.ico",
                RequiredMetricKeys = new List<string> { "long_used", "short_used" },
                Metrics = new List<MetricDefinition>
                {
                    new MetricDefinition { Key = "long_used", Label = "月已用", Unit = "%", PeriodMinutes = 43200, ValueKind = "used", SortOrder = 1 },
                    new MetricDefinition { Key = "long_remaining", Label = "月剩余", Unit = "%", PeriodMinutes = 43200, ValueKind = "remaining", SortOrder = 2 },
                    new MetricDefinition { Key = "short_used", Label = "5小时已用", Unit = "%", PeriodMinutes = 300, ValueKind = "used", SortOrder = 3 },
                    new MetricDefinition { Key = "extra_balance", Label = "额外额度", Unit = "¥", PeriodMinutes = null, ValueKind = "balance", SortOrder = 4 }
                }
            };
        }

        public IQuotaProvider CreateProvider() { return new KimiQuotaProvider(); }
        public IQuotaPolicy CreatePolicy() { return new KimiQuotaPolicy(_lowRemainingPercent); }
        public ICharacterView CreateView(IAssetSource assets) { return new KimiCharacterView(assets); }

        public IList<string> GetSupportedRenderers() { return new List<string> { "kimi-default" }; }

        public string ResolveRenderer(string requestedRenderer)
        {
            if (string.IsNullOrEmpty(requestedRenderer)) return "kimi-default";
            return string.Equals(requestedRenderer, "kimi-default", StringComparison.Ordinal) ? "kimi-default" : null;
        }

        public void ApplySkinDefaults(SkinDescriptor skin, CharacterLayout layout, SkinManifest manifest)
        {
            string display = manifest != null ? manifest.DisplayName : null;
            if (string.IsNullOrEmpty(display)) display = skin.SkinId == "default" ? "Kimi 娘" : skin.SkinId;
            skin.DisplayName = display;
            skin.CanvasWidth = layout.CanvasWidth;
            skin.CanvasHeight = layout.CanvasHeight;
            skin.BodyCenterX = manifest != null && manifest.BodyCenterX.HasValue ? manifest.BodyCenterX.Value : 677f;
            skin.BodyTopY = manifest != null && manifest.BodyTopY.HasValue ? manifest.BodyTopY.Value : 60f;
            skin.BodyBottomY = manifest != null && manifest.BodyBottomY.HasValue ? manifest.BodyBottomY.Value : 1020f;
            skin.UseBodyHeightScale = manifest != null && manifest.BodyTopY.HasValue && manifest.BodyBottomY.HasValue;
            ActionSpec spec;
            skin.ActionMarginX = layout.Actions != null && layout.Actions.TryGetValue("consume", out spec) && spec != null ? Math.Abs(spec.OffsetX) : 0f;
        }

        public ICharacterView CreateView(IAssetSource assets, SkinDescriptor skin)
        {
            return new KimiCharacterView(assets, skin.AssetDir);
        }
    }
}
