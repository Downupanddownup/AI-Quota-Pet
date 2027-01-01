using System;
using System.Collections.Generic;
using System.Globalization;
using System.Web.Script.Serialization;

namespace AiQuotaPet.Agents.DeepSeek.Data
{
    public enum DeepSeekParseOutcome
    {
        Ok = 0,
        AuthInvalid = 1,
        Failed = 2,
        NoCny = 3
    }

    public sealed class DeepSeekBalanceParseResult
    {
        public DeepSeekParseOutcome Outcome { get; set; }
        public decimal TotalCny { get; set; }
        public string TotalCnyRaw { get; set; }
    }

    public sealed class DeepSeekProfileParseResult
    {
        public DeepSeekParseOutcome Outcome { get; set; }
        public string AccountId { get; set; }
    }

    /// <summary>Projects only wallet totals / stable account id from the two platform responses; other fields are discarded.</summary>
    public static class DeepSeekBalanceParser
    {
        public static DeepSeekBalanceParseResult ParseBalance(string body)
        {
            var result = new DeepSeekBalanceParseResult { Outcome = DeepSeekParseOutcome.Failed };
            try
            {
                if (string.IsNullOrEmpty(body)) return result;
                Dictionary<string, object> root = new JavaScriptSerializer().Deserialize<Dictionary<string, object>>(body);
                if (root == null) return result;
                long topCode = ToInt64(root, "code", -1);
                if (topCode == 40003)
                {
                    result.Outcome = DeepSeekParseOutcome.AuthInvalid;
                    return result;
                }
                if (topCode != 0) return result;
                object dataObj;
                if (!root.TryGetValue("data", out dataObj)) return result;
                var data = dataObj as Dictionary<string, object>;
                if (data == null) return result;
                if (ToInt64(data, "biz_code", -1) != 0) return result;
                object bizObj;
                if (!data.TryGetValue("biz_data", out bizObj)) return result;
                var biz = bizObj as Dictionary<string, object>;
                if (biz == null) return result;

                decimal total = 0m;
                int cnyCount = 0;
                if (!ReadWalletArray(biz, "normal_wallets", ref total, ref cnyCount)) return result;
                if (!ReadWalletArray(biz, "bonus_wallets", ref total, ref cnyCount)) return result;
                if (cnyCount == 0)
                {
                    result.Outcome = DeepSeekParseOutcome.NoCny;
                    return result;
                }
                result.Outcome = DeepSeekParseOutcome.Ok;
                result.TotalCny = total;
                result.TotalCnyRaw = total.ToString(CultureInfo.InvariantCulture);
                return result;
            }
            catch
            {
                result.Outcome = DeepSeekParseOutcome.Failed;
                return result;
            }
        }

        private static bool ReadWalletArray(Dictionary<string, object> biz, string name, ref decimal total, ref int cnyCount)
        {
            object raw;
            if (!biz.TryGetValue(name, out raw)) return false;
            if (raw == null || raw is string) return false;
            if (raw is System.Collections.IDictionary) return false;
            System.Collections.IEnumerable seq = raw as System.Collections.IEnumerable;
            if (seq == null) return false;
            foreach (object item in seq)
            {
                var wallet = item as Dictionary<string, object>;
                if (wallet == null) return false;
                object currencyObj;
                object balanceObj;
                if (!wallet.TryGetValue("currency", out currencyObj) || !wallet.TryGetValue("balance", out balanceObj)) return false;
                string currency = Convert.ToString(currencyObj, CultureInfo.InvariantCulture);
                string balanceText = Convert.ToString(balanceObj, CultureInfo.InvariantCulture);
                decimal balance;
                if (!decimal.TryParse(balanceText, NumberStyles.Float, CultureInfo.InvariantCulture, out balance)) return false;
                if (string.Equals(currency, "CNY", StringComparison.Ordinal))
                {
                    total += balance;
                    cnyCount++;
                }
            }
            return true;
        }

        public static DeepSeekProfileParseResult ParseProfile(string body)
        {
            var result = new DeepSeekProfileParseResult { Outcome = DeepSeekParseOutcome.Failed };
            try
            {
                if (string.IsNullOrEmpty(body)) return result;
                Dictionary<string, object> root = new JavaScriptSerializer().Deserialize<Dictionary<string, object>>(body);
                if (root == null) return result;
                long topCode = ToInt64(root, "code", -1);
                if (topCode == 40003)
                {
                    result.Outcome = DeepSeekParseOutcome.AuthInvalid;
                    return result;
                }
                if (topCode != 0) return result;
                object dataObj;
                if (!root.TryGetValue("data", out dataObj)) return result;
                var data = dataObj as Dictionary<string, object>;
                if (data == null) return result;
                if (ToInt64(data, "biz_code", -1) != 0) return result;
                object bizObj;
                if (!data.TryGetValue("biz_data", out bizObj)) return result;
                var biz = bizObj as Dictionary<string, object>;
                if (biz == null) return result;
                object idObj;
                if (!biz.TryGetValue("id", out idObj) || idObj == null) return result;
                string id = Convert.ToString(idObj, CultureInfo.InvariantCulture);
                if (string.IsNullOrEmpty(id))
                {
                    result.Outcome = DeepSeekParseOutcome.NoCny;
                    return result;
                }
                result.Outcome = DeepSeekParseOutcome.Ok;
                result.AccountId = id;
                return result;
            }
            catch
            {
                result.Outcome = DeepSeekParseOutcome.Failed;
                return result;
            }
        }

        private static long ToInt64(Dictionary<string, object> dict, string key, long fallback)
        {
            object v;
            if (!dict.TryGetValue(key, out v) || v == null) return fallback;
            try { return Convert.ToInt64(v, CultureInfo.InvariantCulture); }
            catch { return fallback; }
        }
    }
}
