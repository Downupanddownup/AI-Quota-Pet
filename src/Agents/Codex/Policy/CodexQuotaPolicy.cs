using System.Collections.Generic;
using AiQuotaPet.Contracts;
using AiQuotaPet.Core;

namespace AiQuotaPet.Agents.Codex.Policy
{
    public sealed class CodexQuotaPolicy : IQuotaPolicy
    {
        private static readonly string[] Required = { "long_used", "short_used" };
        private readonly double _lowRemainingPercent;

        public CodexQuotaPolicy(double lowRemainingPercent)
        {
            _lowRemainingPercent = lowRemainingPercent > 0 ? lowRemainingPercent : 10.0;
        }

        public QuotaDecision Evaluate(QuotaSnapshot previous, QuotaSnapshot current)
        {
            return QuotaComparer.Evaluate(previous, current, _lowRemainingPercent, Required, false);
        }
    }
}
