using System;
using System.Collections.Generic;
using System.Globalization;
using System.Text;
using AiQuotaPet.Agents.DeepSeek.Data;
using AiQuotaPet.Contracts;

namespace AiQuotaPet.Agents.DeepSeek.View
{
    /// <summary>Text/money helpers shared by the DeepSeek view, tray summary and hover description.</summary>
    public static class DeepSeekUiText
    {
        public static bool TryGetAmount(QuotaSnapshot snapshot, string key, out decimal value)
        {
            value = 0m;
            if (snapshot == null) return false;
            MetricValue m = snapshot.GetMetric(key);
            string raw = null;
            if (m != null) raw = m.RawValue;
            if (string.IsNullOrEmpty(raw) && snapshot.RawMetrics != null) snapshot.RawMetrics.TryGetValue(key, out raw);
            if (string.IsNullOrEmpty(raw) && m != null && m.Value.HasValue)
                raw = m.Value.Value.ToString("R", CultureInfo.InvariantCulture);
            if (string.IsNullOrEmpty(raw)) return false;
            return decimal.TryParse(raw, NumberStyles.Float, CultureInfo.InvariantCulture, out value);
        }

        public static bool TryGetAmount(CharacterFrame frame, string key, out decimal value)
        {
            value = 0m;
            return frame != null && TryGetAmount(frame.Snapshot, key, out value);
        }

        public static string FormatYuan(decimal value)
        {
            return "¥" + value.ToString("N2", CultureInfo.InvariantCulture);
        }

        public static string FormatBoardBalance(decimal value)
        {
            if (value < 1000m) return FormatYuan(value);
            CultureInfo ci = CultureInfo.InvariantCulture;
            if (value < 10000m) return "¥" + (value / 1000m).ToString("0.00", ci) + "K";
            if (value < 100000m) return "¥" + (value / 1000m).ToString("0.0", ci) + "K";
            if (value < 1000000m) return "¥" + (value / 1000m).ToString("0", ci) + "K";
            return "¥" + (value / 1000000m).ToString("0.00", ci) + "M";
        }

        public static string FormatBoardToday(decimal value)
        {
            if (value < 1000m) return FormatYuan(value);
            return FormatBoardBalance(value);
        }

        public static string FormatAmount(QuotaSnapshot snapshot, string key)
        {
            decimal v;
            return TryGetAmount(snapshot, key, out v) ? FormatYuan(v) : "—";
        }

        public static string FormatAmount(CharacterFrame frame, string key)
        {
            return frame == null ? "—" : FormatAmount(frame.Snapshot, key);
        }

        public static string BuildSummary(CharacterFrame frame, decimal lowBalanceCny)
        {
            if (frame == null) return "DeepSeek 鲸鱼娘";
            if (frame.IsTestMode) return "DeepSeek 鲸鱼娘 · 测试预览";
            string balance = FormatAmount(frame, DeepSeekProtocol.MetricBalance);
            string today = FormatAmount(frame, DeepSeekProtocol.MetricTodayRecorded);
            string suffix = frame.IsStale ? "（旧值）" : (!HasAmount(frame.Snapshot) ? "（离线）" : "");
            return "DeepSeek 鲸鱼娘 · 余额 " + balance + " · 今日已记 " + today + suffix;
        }

        public static string BuildHoverText(CharacterFrame frame, decimal lowBalanceCny)
        {
            if (frame == null) return "";
            QuotaSnapshot snap = frame.Snapshot ?? new QuotaSnapshot();
            var lines = new List<string>();
            lines.Add(frame.IsTestMode ? "DeepSeek 鲸鱼娘 · 测试预览" : "DeepSeek 鲸鱼娘");
            if (frame.IsTestMode) lines.Add("测试预览，不影响真实额度。");

            bool hasBalance = HasMetric(snap, DeepSeekProtocol.MetricBalance);
            bool hasToday = HasMetric(snap, DeepSeekProtocol.MetricTodayRecorded);
            if (hasBalance)
                lines.Add("余额：" + FormatAmount(frame, DeepSeekProtocol.MetricBalance) + "（充值钱包 + 赠金钱包）");
            else
                lines.Add("余额：—");
            if (hasToday)
                lines.Add("今日已记：" + FormatAmount(frame, DeepSeekProtocol.MetricTodayRecorded) +
                          "（按同日钱包余额下降估算，含其他应用对该钱包的消耗）");
            else
                lines.Add("今日已记：—（按同日钱包余额下降估算，含其他应用对该钱包的消耗）");

            DateTime started;
            if (TryReadUtc(snap, DeepSeekProtocol.InfoDayStartedAtUtc, out started))
                lines.Add("今日起记：" + started.ToLocalTime().ToString("yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture));
            DateTime lastSuccess;
            if (TryReadUtc(snap, DeepSeekProtocol.InfoLastSuccessAtUtc, out lastSuccess))
                lines.Add("最后成功采样：" + lastSuccess.ToLocalTime().ToString("yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture));

            if (frame.IsStale || snap.Status == SnapshotStatus.Timeout || snap.Status == SnapshotStatus.Unavailable)
            {
                string failure = ReasonText(snap);
                if (frame.IsStale && hasBalance) lines.Add("状态：离线，显示上次有效读数（本次：" + failure + "）");
                else if (!hasBalance) lines.Add("状态：离线（" + failure + "）");
            }
            else if (snap.Status == SnapshotStatus.NotLoggedIn || snap.Status == SnapshotStatus.AuthInvalid ||
                     snap.Status == SnapshotStatus.IdentityUnconfirmed)
            {
                lines.Add("状态：" + ReasonText(snap));
            }
            else if (frame.State == SustainedState.Low || frame.State == SustainedState.Exhausted)
            {
                decimal threshold = lowBalanceCny;
                lines.Add("状态：" + (frame.State == SustainedState.Exhausted ? "已耗尽" : "低余额") +
                          "（低于 ¥" + threshold.ToString("0.00", CultureInfo.InvariantCulture) + "）");
            }

            if (!frame.IsTestMode && !hasBalance && snap.Status != SnapshotStatus.NotLoggedIn &&
                snap.Status != SnapshotStatus.AuthInvalid && snap.Status != SnapshotStatus.IdentityUnconfirmed)
                lines.Add("查询失败不会记作零余额。");
            return string.Join(Environment.NewLine, lines.ToArray());
        }

        private static bool HasMetric(QuotaSnapshot snapshot, string key)
        {
            decimal value;
            return TryGetAmount(snapshot, key, out value);
        }

        private static bool HasAmount(QuotaSnapshot snapshot)
        {
            decimal value;
            return TryGetAmount(snapshot, DeepSeekProtocol.MetricBalance, out value);
        }

        private static bool TryReadUtc(QuotaSnapshot snapshot, string key, out DateTime value)
        {
            value = DateTime.MinValue;
            string text = null;
            if (snapshot != null && snapshot.Info != null) snapshot.Info.TryGetValue(key, out text);
            if (string.IsNullOrEmpty(text)) return false;
            DateTime parsed;
            if (!DateTime.TryParse(text, CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind, out parsed)) return false;
            value = parsed.Kind == DateTimeKind.Utc ? parsed : parsed.ToUniversalTime();
            return true;
        }

        public static string ReasonText(QuotaSnapshot snap)
        {
            if (snap == null) return "暂不可用";
            string code = snap.ErrorCode ?? "";
            if (code == "no_credential") return "未登录 DeepSeek 账号";
            if (code == "auth_invalid") return "登录授权失效，请在 Harness 中重新登录";
            if (code == "credential_invalid") return "无法读取本地登录授权";
            if (code == "untrusted_issuer") return "登录授权来源不是官方平台，已拒绝发送";
            if (code == "identity_missing" || code == "identity_unconfirmed" || code == "identity_timeout" ||
                code == "identity_failed" || code == "identity_request_failed" || code.StartsWith("identity_http_", StringComparison.Ordinal))
                return "无法确认当前登录账号";
            if (code == "host_not_running") return "DeepSeek Harness 未运行";
            if (code == "backoff" || code == "rate_limited") return "查询被平台限流，稍后重试";
            if (code == "balance_timeout") return "余额查询超时";
            if (code == "cny_missing") return "没有可确认的人民币余额";
            if (code == "balance_invalid" || code == "balance_metric_missing") return "余额数据无法确认";
            if (code == "redirect_refused") return "平台返回了跳转，已停止请求";
            if (code.StartsWith("balance_", StringComparison.Ordinal) || code.StartsWith("network_", StringComparison.Ordinal))
                return "余额查询暂时失败";
            if (snap.Status == SnapshotStatus.NotLoggedIn) return "未登录 DeepSeek 账号";
            if (snap.Status == SnapshotStatus.AuthInvalid) return "登录授权失效，请在 Harness 中重新登录";
            if (snap.Status == SnapshotStatus.IdentityUnconfirmed) return "无法确认当前登录账号";
            if (snap.Status == SnapshotStatus.Timeout) return "余额查询超时";
            if (snap.Status == SnapshotStatus.Unavailable) return "暂不可用";
            return "暂不可用";
        }
    }
}
