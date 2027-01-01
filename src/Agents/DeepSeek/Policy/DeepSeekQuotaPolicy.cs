using System;
using System.Globalization;
using AiQuotaPet.Agents.DeepSeek.Data;
using AiQuotaPet.Contracts;

namespace AiQuotaPet.Agents.DeepSeek.Policy
{
    /// <summary>
    /// Decimal wallet policy. Accounting happens here only, after PetCore has accepted a result for the current display cycle.
    /// "Catch-up" (same-day difference after entry/restart/failure) and "play blink" are deliberately separate decisions.
    /// </summary>
    public sealed class DeepSeekQuotaPolicy : IQuotaPolicy, IAgentRuntimeAware
    {
        private readonly DeepSeekLedger _ledger;
        private readonly decimal _lowBalanceCny;
        private bool _suppressAnimation = true;

        public DeepSeekQuotaPolicy(decimal lowBalanceCny, DeepSeekLedger ledger)
        {
            if (lowBalanceCny <= 0m) lowBalanceCny = 20m;
            _lowBalanceCny = lowBalanceCny;
            if (ledger == null) throw new ArgumentNullException("ledger");
            _ledger = ledger;
        }

        public void OnAgentActivated() { _suppressAnimation = true; }
        public void OnAgentDeactivated() { _suppressAnimation = true; }
        public void OnWindowHidden() { _suppressAnimation = true; }

        public QuotaDecision Evaluate(QuotaSnapshot previous, QuotaSnapshot current)
        {
            var decision = new QuotaDecision();
            if (current == null)
            {
                _suppressAnimation = true;
                decision.State = SustainedState.Offline;
                decision.IsBaselineOnly = true;
                return decision;
            }

            bool preview = string.Equals(current.ScopeKey, DeepSeekProtocol.PreviewScope, StringComparison.Ordinal) ||
                           string.Equals(current.ModeKey, DeepSeekProtocol.PreviewScope, StringComparison.Ordinal);
            if (preview)
            {
                decimal previewBalance;
                bool hasPreviewBalance = TryReadMoney(current, DeepSeekProtocol.MetricBalance, out previewBalance);
                decision.State = hasPreviewBalance ? StateFor(previewBalance) : SustainedState.Offline;
                decision.IsBaselineOnly = true;
                if (hasPreviewBalance && decision.State != SustainedState.Normal) decision.AttentionKeys.Add(DeepSeekProtocol.MetricBalance);
                return decision;
            }

            if (current.Status != SnapshotStatus.Ok && current.Status != SnapshotStatus.Partial)
            {
                _suppressAnimation = true;
                decision.State = SustainedState.Offline;
                decision.IsBaselineOnly = true;
                return decision;
            }

            decimal total;
            if (!TryReadMoney(current, DeepSeekProtocol.MetricBalance, out total))
            {
                FailCurrent(current, SnapshotStatus.Unavailable, "balance_metric_missing");
                _suppressAnimation = true;
                decision.State = SustainedState.Offline;
                decision.IsBaselineOnly = true;
                return decision;
            }

            string fingerprint = "";
            if (current.Info != null) current.Info.TryGetValue(DeepSeekProtocol.InfoWalletFingerprint, out fingerprint);
            if (string.IsNullOrEmpty(fingerprint))
            {
                FailCurrent(current, SnapshotStatus.IdentityUnconfirmed, "identity_missing");
                _suppressAnimation = true;
                decision.State = SustainedState.Offline;
                decision.IsBaselineOnly = true;
                return decision;
            }

            DateTime observed = current.ObservedAtUtc;
            if (observed.Kind != DateTimeKind.Utc) observed = observed.ToUniversalTime();
            string localDate = observed.ToLocalTime().ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
            DeepSeekLedgerUpdate update = _ledger.Apply(fingerprint, total, observed, localDate, !_suppressAnimation);

            decimal displayBalance, recorded;
            if (!decimal.TryParse(update.DisplayBalanceRaw, NumberStyles.Float, CultureInfo.InvariantCulture, out displayBalance)) displayBalance = total;
            if (!decimal.TryParse(update.TodayRecordedRaw, NumberStyles.Float, CultureInfo.InvariantCulture, out recorded)) recorded = 0m;

            SetMetric(current, DeepSeekProtocol.MetricBalance, "余额", displayBalance, update.DisplayBalanceRaw, "balance");
            SetMetric(current, DeepSeekProtocol.MetricTodayRecorded, "今日已记", recorded, update.TodayRecordedRaw, "recorded");
            if (current.RawMetrics == null) current.RawMetrics = new System.Collections.Generic.Dictionary<string, string>();
            current.RawMetrics[DeepSeekProtocol.MetricBalance] = update.DisplayBalanceRaw;
            current.RawMetrics[DeepSeekProtocol.MetricTodayRecorded] = update.TodayRecordedRaw;
            if (current.Info == null) current.Info = new System.Collections.Generic.Dictionary<string, string>();
            current.Info[DeepSeekProtocol.InfoLastSuccessAtUtc] = update.LastSuccessAtUtc;
            current.Info[DeepSeekProtocol.InfoDayStartedAtUtc] = update.DayStartedAtUtc;
            current.Info[DeepSeekProtocol.InfoLocalDate] = update.LocalDate;

            decision.State = StateFor(displayBalance);
            decision.IsBaselineOnly = update.IsBaselineOnly;
            decision.HasConsumption = update.HasConsumption;
            if (decision.State != SustainedState.Normal) decision.AttentionKeys.Add(DeepSeekProtocol.MetricBalance);
            if (update.HasConsumption)
            {
                decision.Deltas.Add(new MetricDelta
                {
                    Key = DeepSeekProtocol.MetricBalance,
                    Label = "余额",
                    Delta = (double)update.Spend,
                    Unit = "¥",
                    NewValue = (double)displayBalance
                });
            }
            if (!update.StaleInput) _suppressAnimation = false;
            return decision;
        }

        private SustainedState StateFor(decimal displayBalance)
        {
            if (displayBalance <= 0m) return SustainedState.Exhausted;
            if (displayBalance < _lowBalanceCny) return SustainedState.Low;
            return SustainedState.Normal;
        }

        private static bool TryReadMoney(QuotaSnapshot snapshot, string key, out decimal value)
        {
            value = 0m;
            MetricValue m = snapshot.GetMetric(key);
            if (m == null) return false;
            string raw = m.RawValue;
            if (string.IsNullOrEmpty(raw) && snapshot.RawMetrics != null) snapshot.RawMetrics.TryGetValue(key, out raw);
            if (string.IsNullOrEmpty(raw) && m.Value.HasValue)
                raw = m.Value.Value.ToString("R", CultureInfo.InvariantCulture);
            if (string.IsNullOrEmpty(raw)) return false;
            return decimal.TryParse(raw, NumberStyles.Float, CultureInfo.InvariantCulture, out value);
        }

        private static void SetMetric(QuotaSnapshot snapshot, string key, string label, decimal value, string raw, string kind)
        {
            MetricValue m = snapshot.GetMetric(key);
            if (m == null)
            {
                m = new MetricValue { Key = key, Label = label, Unit = "¥", ValueKind = kind, PeriodMinutes = null };
                snapshot.Metrics.Add(m);
            }
            m.Label = label;
            m.Unit = "¥";
            m.ValueKind = kind;
            m.Value = (double)value;
            m.RawValue = raw;
            m.Status = MetricStatus.Ok;
        }

        private static void FailCurrent(QuotaSnapshot current, SnapshotStatus status, string errorCode)
        {
            current.Status = status;
            current.ErrorCode = errorCode;
            for (int i = 0; i < current.Metrics.Count; i++)
            {
                MetricValue m = current.Metrics[i];
                m.Value = null;
                m.RawValue = null;
                m.Status = MetricStatus.Missing;
            }
            if (current.RawMetrics != null) current.RawMetrics.Clear();
        }
    }
}
