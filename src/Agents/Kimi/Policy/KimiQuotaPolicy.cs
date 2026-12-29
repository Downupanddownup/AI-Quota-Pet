using AiQuotaPet.Contracts;
using AiQuotaPet.Core;

namespace AiQuotaPet.Agents.Kimi.Policy
{
    public sealed class KimiQuotaPolicy : IQuotaPolicy
    {
        private static readonly string[] Required = { "long_used", "short_used" };
        private readonly double _lowRemainingPercent;

        public KimiQuotaPolicy(double lowRemainingPercent)
        {
            _lowRemainingPercent = lowRemainingPercent > 0 ? lowRemainingPercent : 10.0;
        }

        public QuotaDecision Evaluate(QuotaSnapshot previous, QuotaSnapshot current)
        {
            bool walletActive = current != null && current.ModeKey == "extra_cny";
            var decision = QuotaComparer.Evaluate(previous, current, _lowRemainingPercent, Required, walletActive);
            bool walletMode = current != null && current.ModeKey == "extra_cny";
            for (int i = decision.Deltas.Count - 1; i >= 0; i--)
            {
                string key = decision.Deltas[i].Key;
                bool keep = walletMode ? key == "extra_balance" : (key == "long_used" || key == "short_used");
                if (!keep) decision.Deltas.RemoveAt(i);
            }
            if (decision.Deltas.Count == 0) decision.HasConsumption = false;
            return decision;
        }
    }
}
