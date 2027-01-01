using System;

namespace AiQuotaPet.Agents.DeepSeek.Data
{
    /// <summary>Constants for the one trusted platform origin and the payloads this module projects.</summary>
    public static class DeepSeekProtocol
    {
        public const string OfficialOrigin = "https://platform.deepseek.com";
        public const string BalancePath = "/api/v0/users/get_user_summary";
        public const string ProfilePath = "/auth-api/v0/users/current";
        public const string ClientVersion = "0.4.0-rc.2";
        public const string ClientLocale = "zh_CN";
        public const string UserAgent = "node";

        public const string AgentId = "deepseek";
        public const string MetricBalance = "balance_cny";
        public const string MetricTodayRecorded = "today_recorded";
        public const string PreviewScope = "preview";

        public const string InfoWalletFingerprint = "wallet_fingerprint";
        public const string InfoLastSuccessAtUtc = "last_success_at_utc";
        public const string InfoDayStartedAtUtc = "day_started_at_utc";
        public const string InfoLocalDate = "local_date";
        public const string InfoTestPreview = "test_preview";

        public const int BalanceTimeoutMs = 30000;
        public const int ProfileTimeoutMs = 30000;
        public const int MaxResponseBytes = 65536;
        public const int HostDownRetrySeconds = 2;
        public const int DefaultRateLimitBackoffSeconds = 60;

        public static string OriginUrl(string path)
        {
            return OfficialOrigin + path;
        }
    }
}
