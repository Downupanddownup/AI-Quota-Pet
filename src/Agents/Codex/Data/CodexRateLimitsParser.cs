using System;
using System.Collections.Generic;
using System.Globalization;
using AiQuotaPet.Contracts;

namespace AiQuotaPet.Agents.Codex.Data
{
    public static class CodexRateLimitsParser
    {
        private static readonly DateTime UnixEpoch = new DateTime(1970, 1, 1, 0, 0, 0, DateTimeKind.Utc);

        public static QuotaSnapshot Parse(Dictionary<string, object> result)
        {
            if (result == null) return QuotaSnapshot.Failed("codex", SnapshotStatus.Unavailable, "empty_result");

            var candidates = new List<Dictionary<string, object>>();
            var seenPools = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            var primary = GetDict(result, "rateLimits");
            if (primary != null)
            {
                candidates.Add(primary);
                seenPools.Add(GetString(primary, "limitId") ?? "");
            }

            var map = GetDict(result, "rateLimitsByLimitId");
            if (map != null)
            {
                foreach (var kv in map)
                {
                    var d = kv.Value as Dictionary<string, object>;
                    if (d == null) continue;
                    string pool = GetString(d, "limitId") ?? kv.Key;
                    if (seenPools.Contains(pool)) continue;
                    seenPools.Add(pool);
                    candidates.Add(d);
                }
            }

            var chosen = ChooseAccountPool(candidates);
            if (chosen == null) return QuotaSnapshot.Failed("codex", SnapshotStatus.Unavailable, "account_pool_missing");

            string poolId = GetString(chosen, "limitId") ?? "codex";
            string planType = GetString(chosen, "planType") ?? "unknown";
            var windows = ExtractWindows(chosen);

            MetricValue longUsed = null;
            MetricValue shortUsed = null;
            foreach (var w in windows)
            {
                int duration = (int)Math.Round(GetDouble(w, "windowDurationMins", -1));
                double? used = GetNullableDouble(w, "usedPercent");
                DateTime? resetUtc = GetResetUtc(w);
                if (duration <= 0) continue;

                if (duration < 1440)
                {
                    if (shortUsed != null) continue;
                    string label = duration == 300 ? "5小时已用" : duration.ToString(CultureInfo.InvariantCulture) + "分钟已用";
                    shortUsed = MakeMetric("short_used", label, used, "used", duration, resetUtc);
                }
                else
                {
                    if (longUsed != null) continue;
                    string prefix = FormatLongPeriodPrefix(duration);
                    longUsed = MakeMetric("long_used", prefix + "已用", used, "used", duration, resetUtc);
                }
            }

            var snap = new QuotaSnapshot
            {
                AgentId = "codex",
                ScopeKey = "plan:" + planType + "|pool:" + poolId,
                ModeKey = "subscription:" + poolId,
                ObservedAtUtc = DateTime.UtcNow
            };

            if (longUsed != null)
            {
                snap.Metrics.Add(longUsed);
                double? rem = longUsed.IsUsable ? (double?)Math.Max(0.0, 100.0 - longUsed.Value.Value) : (double?)null;
                snap.Metrics.Add(new MetricValue
                {
                    Key = "long_remaining",
                    Label = longUsed.Label.Replace("已用", "剩余"),
                    Unit = "%",
                    Value = rem,
                    ValueKind = "remaining",
                    PeriodMinutes = longUsed.PeriodMinutes,
                    ResetsAtUtc = longUsed.ResetsAtUtc,
                    Status = longUsed.Status
                });
            }
            else
            {
                snap.Metrics.Add(MissingMetric("long_used", "周已用", "used", 10080));
                snap.Metrics.Add(MissingMetric("long_remaining", "周剩余", "remaining", 10080));
            }

            if (shortUsed != null) snap.Metrics.Add(shortUsed);
            else snap.Metrics.Add(MissingMetric("short_used", "5小时已用", "used", 300));

            bool hasLong = longUsed != null && longUsed.IsUsable;
            bool hasShort = shortUsed != null && shortUsed.IsUsable;
            snap.Status = (hasLong && hasShort) ? SnapshotStatus.Ok : (hasLong || hasShort ? SnapshotStatus.Partial : SnapshotStatus.Unavailable);
            if (snap.Status == SnapshotStatus.Unavailable) snap.ErrorCode = "windows_missing";
            return snap;
        }

        private static Dictionary<string, object> ChooseAccountPool(List<Dictionary<string, object>> candidates)
        {
            Dictionary<string, object> codexFallback = null;
            foreach (var c in candidates)
            {
                string pool = GetString(c, "limitId");
                bool isCodex = string.Equals(pool, "codex", StringComparison.OrdinalIgnoreCase);
                if (!isCodex) continue;
                var ws = ExtractWindows(c);
                if (HasSubscriptionWindows(ws)) return c;
                if (codexFallback == null) codexFallback = c;
            }
            if (codexFallback != null) return codexFallback;
            return null;
        }

        private static bool HasSubscriptionWindows(List<Dictionary<string, object>> windows)
        {
            bool longW = false, shortW = false;
            foreach (var w in windows)
            {
                int m = (int)Math.Round(GetDouble(w, "windowDurationMins", -1));
                if (m >= 10080) longW = true;
                if (m == 300) shortW = true;
            }
            return longW || shortW;
        }

        private static List<Dictionary<string, object>> ExtractWindows(Dictionary<string, object> pool)
        {
            var list = new List<Dictionary<string, object>>();
            string[] names = { "primary", "secondary" };
            foreach (string n in names)
            {
                var d = GetDict(pool, n);
                if (d != null) list.Add(d);
            }
            return list;
        }

        private static string FormatLongPeriodPrefix(int durationMinutes)
        {
            if (durationMinutes == 10080) return "周";
            if (durationMinutes % 1440 == 0) return (durationMinutes / 1440).ToString(CultureInfo.InvariantCulture) + "天";
            if (durationMinutes % 60 == 0) return (durationMinutes / 60).ToString(CultureInfo.InvariantCulture) + "小时";
            return (durationMinutes / 60).ToString(CultureInfo.InvariantCulture) + "小时"
                + (durationMinutes % 60).ToString(CultureInfo.InvariantCulture) + "分";
        }

        private static MetricValue MakeMetric(string key, string label, double? used, string kind, int period, DateTime? reset)
        {
            return new MetricValue
            {
                Key = key, Label = label, Unit = "%", Value = used, ValueKind = kind,
                PeriodMinutes = period, ResetsAtUtc = reset,
                Status = used.HasValue ? MetricStatus.Ok : MetricStatus.Missing
            };
        }

        private static MetricValue MissingMetric(string key, string label, string kind, int period)
        {
            return new MetricValue { Key = key, Label = label, Unit = "%", Value = null, ValueKind = kind, PeriodMinutes = period, Status = MetricStatus.Missing };
        }

        private static Dictionary<string, object> GetDict(Dictionary<string, object> d, string key)
        {
            object v;
            return d != null && d.TryGetValue(key, out v) ? v as Dictionary<string, object> : null;
        }

        private static string GetString(Dictionary<string, object> d, string key)
        {
            object v = d.ContainsKey(key) ? d[key] : null;
            return v == null ? null : Convert.ToString(v, CultureInfo.InvariantCulture);
        }

        private static double GetDouble(Dictionary<string, object> d, string key, double def)
        {
            double? v = GetNullableDouble(d, key);
            return v.HasValue ? v.Value : def;
        }

        private static double? GetNullableDouble(Dictionary<string, object> d, string key)
        {
            if (!d.ContainsKey(key) || d[key] == null) return null;
            if (d[key] is string) return null;
            try { return Convert.ToDouble(d[key], CultureInfo.InvariantCulture); }
            catch { return null; }
        }

        private static DateTime? GetResetUtc(Dictionary<string, object> d)
        {
            double? sec = GetNullableDouble(d, "resetsAt");
            if (!sec.HasValue || sec.Value <= 0) return null;
            try { return UnixEpoch.AddSeconds(sec.Value); }
            catch { return null; }
        }
    }
}
