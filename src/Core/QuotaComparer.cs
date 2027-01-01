using System;
using System.Collections.Generic;
using AiQuotaPet.Contracts;

namespace AiQuotaPet.Core
{
    public static class QuotaComparer
    {
        public static QuotaDecision Evaluate(QuotaSnapshot previous, QuotaSnapshot current, double lowRemainingPercent, IList<string> requiredKeys, bool walletBalanceActive)
        {
            var decision = new QuotaDecision();
            if (current == null)
            {
                decision.State = SustainedState.Offline;
                decision.IsBaselineOnly = true;
                return decision;
            }

            if (!current.HasUsableMetrics)
            {
                decision.State = SustainedState.Offline;
                decision.IsBaselineOnly = true;
                foreach (string k in requiredKeys ?? new List<string>()) decision.AttentionKeys.Add(k);
                return decision;
            }

            var attention = new HashSet<string>();
            var exhausted = new HashSet<string>();
            foreach (var m in current.Metrics)
            {
                if (!m.IsUsable) continue;
                double? remainingRatio = RemainingRatioOf(m);
                if (remainingRatio.HasValue)
                {
                    if (remainingRatio.Value <= 0.0001) exhausted.Add(m.Key);
                    else if (remainingRatio.Value * 100.0 <= lowRemainingPercent + 1e-9) attention.Add(m.Key);
                }
                if (walletBalanceActive && m.ValueKind == "balance" && m.Value.Value <= 0.0001) exhausted.Add(m.Key);
                if (walletBalanceActive && m.ValueKind == "balance" && m.Value.Value > 0.0001 && m.Value.Value <= 5.0) attention.Add(m.Key);
            }

            foreach (string key in requiredKeys ?? new List<string>())
            {
                var m = current.GetMetric(key);
                if (m == null || !m.IsUsable) attention.Add(key);
            }

            if (exhausted.Count > 0)
            {
                decision.State = SustainedState.Exhausted;
                decision.AttentionKeys.AddRange(exhausted);
            }
            else if (attention.Count > 0)
            {
                decision.State = SustainedState.Low;
                decision.AttentionKeys.AddRange(attention);
            }
            else
            {
                decision.State = SustainedState.Normal;
            }

            if (previous == null || !previous.HasUsableMetrics || !IsComparable(previous, current))
            {
                decision.IsBaselineOnly = true;
                return decision;
            }

            // Compare only consumption-emitting metrics (used increase or wallet decrease).
            foreach (var cur in current.Metrics)
            {
                if (!cur.IsUsable) continue;
                if (cur.Key == "long_remaining") continue;
                var prev = previous.GetMetric(cur.Key);
                if (prev == null || !prev.IsUsable) continue;
                if (!string.Equals(prev.ValueKind, cur.ValueKind, StringComparison.Ordinal)) continue;

                double delta = 0;
                if (cur.ValueKind == "balance") delta = prev.Value.Value - cur.Value.Value;
                else if (cur.ValueKind == "used") delta = cur.Value.Value - prev.Value.Value;
                else continue;

                double tolerance = cur.Unit == "%" ? 0.004 : 0.004;
                if (delta <= tolerance) continue;

                decision.HasConsumption = true;
                decision.Deltas.Add(new MetricDelta
                {
                    Key = cur.Key,
                    Label = cur.Label.Replace("已用", ""),
                    Delta = Math.Round(delta, 4),
                    Unit = cur.Unit,
                    NewValue = cur.Value
                });
            }
            return decision;
        }

        public static QuotaSnapshot MergeBaseline(QuotaSnapshot previousGood, QuotaSnapshot current)
        {
            var result = (previousGood != null ? previousGood.Clone() : new QuotaSnapshot
            {
                AgentId = current.AgentId,
                ScopeKey = current.ScopeKey,
                ModeKey = current.ModeKey
            });
            result.AgentId = current.AgentId;
            result.ScopeKey = current.ScopeKey;
            result.ModeKey = current.ModeKey;
            result.ObservedAtUtc = current.ObservedAtUtc;
            result.Status = current.Status;
            result.ErrorCode = current.ErrorCode;
            result.RetryAfterSeconds = current.RetryAfterSeconds;
            if (current.RawMetrics != null)
            {
                foreach (var kv in current.RawMetrics) result.RawMetrics[kv.Key] = kv.Value;
            }
            if (current.Info != null)
            {
                foreach (var kv in current.Info) result.Info[kv.Key] = kv.Value;
            }
            foreach (var cm in current.Metrics)
            {
                if (!cm.IsUsable) continue;
                var existing = result.GetMetric(cm.Key);
                if (existing != null) result.Metrics.Remove(existing);
                result.Metrics.Add(cm.Clone());
            }
            return result;
        }

        public static bool IsComparable(QuotaSnapshot previous, QuotaSnapshot current)
        {
            if (!string.Equals(previous.AgentId, current.AgentId, StringComparison.Ordinal)) return false;
            if (!string.Equals(previous.ScopeKey, current.ScopeKey, StringComparison.Ordinal)) return false;
            if (!string.Equals(previous.ModeKey, current.ModeKey, StringComparison.Ordinal)) return false;

            foreach (var cm in current.Metrics)
            {
                if (cm.Key == "long_remaining" || !cm.IsUsable) continue;
                var pm = previous.GetMetric(cm.Key);
                if (pm == null || !pm.IsUsable) continue;
                if (pm.PeriodMinutes != cm.PeriodMinutes) return false;
                if (pm.ResetsAtUtc.HasValue && cm.ResetsAtUtc.HasValue)
                {
                    double diffSec = Math.Abs((cm.ResetsAtUtc.Value - pm.ResetsAtUtc.Value).TotalSeconds);
                    // Allow small clock/serialization jitter (observed ~1s), reject real window rollover.
                    if (diffSec > 120) return false;
                }
                if (pm.ResetsAtUtc.HasValue && pm.ResetsAtUtc.Value <= current.ObservedAtUtc.AddSeconds(-5) &&
                    (!cm.ResetsAtUtc.HasValue || Math.Abs((cm.ResetsAtUtc.Value - pm.ResetsAtUtc.Value).TotalSeconds) > 120))
                    return false;
            }
            return true;
        }

        private static double? RemainingRatioOf(MetricValue m)
        {
            if (m.ValueKind == "remaining" && m.Unit == "%") return Math.Max(0, m.Value.Value) / 100.0;
            if (m.ValueKind == "used" && m.Unit == "%") return Math.Max(0, 100.0 - m.Value.Value) / 100.0;
            return null;
        }
    }
}
