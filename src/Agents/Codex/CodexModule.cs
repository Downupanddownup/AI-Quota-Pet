using System.Collections.Generic;
using AiQuotaPet.Agents.Codex.Data;
using AiQuotaPet.Agents.Codex.Policy;
using AiQuotaPet.Agents.Codex.View;
using AiQuotaPet.Contracts;

namespace AiQuotaPet.Agents.Codex
{
    public sealed class CodexModule : IAgentModule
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
    }
}
