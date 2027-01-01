using System;
using System.Collections.Generic;
using System.Drawing;

namespace AiQuotaPet.Contracts
{
    public enum MetricStatus
    {
        Ok = 0,
        Missing = 1,
        Stale = 2
    }

    public enum SnapshotStatus
    {
        Ok = 0,
        Partial = 1,
        NotLoggedIn = 2,
        Timeout = 3,
        Unavailable = 4,
        AuthInvalid = 5,
        IdentityUnconfirmed = 6
    }

    public enum SustainedState
    {
        Normal = 0,
        Low = 1,
        Exhausted = 2,
        Offline = 3
    }

    public enum ShortActionKind
    {
        None = 0,
        Enter = 1,
        Consume = 2
    }

    public sealed class LayoutRect
    {
        public float X { get; set; }
        public float Y { get; set; }
        public float W { get; set; }
        public float H { get; set; }

        public LayoutRect() { }
        public LayoutRect(float x, float y, float w, float h) { X = x; Y = y; W = w; H = h; }
        public RectangleF ToRectangle() { return new RectangleF(X, Y, W, H); }
    }

    public sealed class MetricDefinition
    {
        public string Key { get; set; }
        public string Label { get; set; }
        public string Unit { get; set; }
        public int? PeriodMinutes { get; set; }
        public string ValueKind { get; set; }
        public int SortOrder { get; set; }
        public LayoutRect DefaultRect { get; set; }

        public MetricDefinition()
        {
            Unit = "%";
            ValueKind = "used";
            DefaultRect = new LayoutRect(0, 0, 100, 40);
        }
    }

    public sealed class MetricValue
    {
        public string Key { get; set; }
        public string Label { get; set; }
        public string Unit { get; set; }
        public double? Value { get; set; }
        public string ValueKind { get; set; }
        public int? PeriodMinutes { get; set; }
        public DateTime? ResetsAtUtc { get; set; }
        public MetricStatus Status { get; set; }
        /// <summary>Exact source decimal string for a currency metric (never parsed as a double for accounting).</summary>
        public string RawValue { get; set; }

        public MetricValue()
        {
            Unit = "%";
            ValueKind = "used";
            Status = MetricStatus.Ok;
        }

        public bool IsUsable
        {
            get { return Status != MetricStatus.Missing && Value.HasValue && !double.IsNaN(Value.Value) && !double.IsInfinity(Value.Value); }
        }

        public MetricValue Clone()
        {
            return new MetricValue
            {
                Key = Key, Label = Label, Unit = Unit, Value = Value,
                ValueKind = ValueKind, PeriodMinutes = PeriodMinutes,
                ResetsAtUtc = ResetsAtUtc, Status = Status, RawValue = RawValue
            };
        }
    }

    public sealed class QuotaSnapshot
    {
        public string AgentId { get; set; }
        public string ScopeKey { get; set; }
        public string ModeKey { get; set; }
        public DateTime ObservedAtUtc { get; set; }
        public SnapshotStatus Status { get; set; }
        public string ErrorCode { get; set; }
        public List<MetricValue> Metrics { get; set; }
        /// <summary>Optional hint for the scheduler; 0 keeps the normal refresh period.</summary>
        public int RetryAfterSeconds { get; set; }
        /// <summary>Exact decimal strings keyed by metric key for modules that need sub-cent precision.</summary>
        public Dictionary<string, string> RawMetrics { get; set; }
        /// <summary>Optional module-owned display/context strings keyed by name.</summary>
        public Dictionary<string, string> Info { get; set; }

        public QuotaSnapshot()
        {
            ScopeKey = "";
            ModeKey = "default";
            Metrics = new List<MetricValue>();
            RawMetrics = new Dictionary<string, string>();
            Info = new Dictionary<string, string>();
        }

        public MetricValue GetMetric(string key)
        {
            if (key == null) return null;
            for (int i = 0; i < Metrics.Count; i++)
                if (string.Equals(Metrics[i].Key, key, StringComparison.Ordinal)) return Metrics[i];
            return null;
        }

        public bool HasUsableMetrics
        {
            get
            {
                for (int i = 0; i < Metrics.Count; i++) if (Metrics[i].IsUsable) return true;
                return false;
            }
        }

        public QuotaSnapshot Clone()
        {
            var copy = new QuotaSnapshot
            {
                AgentId = AgentId, ScopeKey = ScopeKey, ModeKey = ModeKey,
                ObservedAtUtc = ObservedAtUtc, Status = Status, ErrorCode = ErrorCode,
                RetryAfterSeconds = RetryAfterSeconds
            };
            foreach (var m in Metrics) copy.Metrics.Add(m.Clone());
            if (RawMetrics != null) foreach (var kv in RawMetrics) copy.RawMetrics[kv.Key] = kv.Value;
            if (Info != null) foreach (var kv in Info) copy.Info[kv.Key] = kv.Value;
            return copy;
        }

        public static QuotaSnapshot Failed(string agentId, SnapshotStatus status, string errorCode)
        {
            return new QuotaSnapshot
            {
                AgentId = agentId,
                ObservedAtUtc = DateTime.UtcNow,
                Status = status,
                ErrorCode = errorCode ?? ""
            };
        }
    }

    public sealed class MetricDelta
    {
        public string Key { get; set; }
        public string Label { get; set; }
        public double Delta { get; set; }
        public string Unit { get; set; }
        public double? NewValue { get; set; }
    }

    public sealed class QuotaDecision
    {
        public SustainedState State { get; set; }
        public bool HasConsumption { get; set; }
        public bool IsBaselineOnly { get; set; }
        public List<MetricDelta> Deltas { get; set; }
        public List<string> AttentionKeys { get; set; }
        public List<string> ExhaustedKeys { get; set; }

        public QuotaDecision()
        {
            Deltas = new List<MetricDelta>();
            AttentionKeys = new List<string>();
            ExhaustedKeys = new List<string>();
        }
    }
}
