using System.Collections.Generic;
using AiQuotaPet.Agents.Kimi.Data;
using AiQuotaPet.Agents.Kimi.Policy;
using AiQuotaPet.Agents.Kimi.View;
using AiQuotaPet.Contracts;

namespace AiQuotaPet.Agents.Kimi
{
    public sealed class KimiModule : IAgentModule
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
    }
}
