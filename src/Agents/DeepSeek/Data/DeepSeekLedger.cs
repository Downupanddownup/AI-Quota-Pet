using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Web.Script.Serialization;

namespace AiQuotaPet.Agents.DeepSeek.Data
{
    public sealed class DeepSeekWalletState
    {
        public string LastValidBalance { get; set; }
        public string TodayRecorded { get; set; }
        public string LocalDate { get; set; }
        public string DayStartedAtUtc { get; set; }
        public string LastSuccessAtUtc { get; set; }
    }

    public sealed class DeepSeekLedgerDocument
    {
        public int Version { get; set; }
        public Dictionary<string, DeepSeekWalletState> Wallets { get; set; }
        public DeepSeekLedgerDocument()
        {
            Version = 1;
            Wallets = new Dictionary<string, DeepSeekWalletState>(StringComparer.Ordinal);
        }
    }

    public sealed class DeepSeekLedgerUpdate
    {
        public string WalletFingerprint { get; set; }
        public string DisplayBalanceRaw { get; set; }
        public string TodayRecordedRaw { get; set; }
        public string LastSuccessAtUtc { get; set; }
        public string DayStartedAtUtc { get; set; }
        public string LocalDate { get; set; }
        public bool HasConsumption { get; set; }
        public decimal Spend { get; set; }
        public bool IsBaselineOnly { get; set; }
        public bool StaleInput { get; set; }
        public bool DayReset { get; set; }
        public bool Recharge { get; set; }
    }

    /// <summary>
    /// Wallet-scoped decimal ledger. Only called by the policy after the core accepted a current-cycle result.
    /// All amounts are exact decimal strings; no double comparison is used for money.
    /// </summary>
    public sealed class DeepSeekLedger
    {
        private readonly object _gate = new object();
        private readonly string _path;
        private readonly JavaScriptSerializer _json = new JavaScriptSerializer();
        private readonly DeepSeekLedgerDocument _doc;

        public DeepSeekLedger(string path)
        {
            _path = path;
            _doc = Load(path, _json);
        }

        public string FilePath { get { return _path; } }

        public DeepSeekLedgerUpdate Apply(string walletFingerprint, decimal total, DateTime observedUtc, string localDate, bool allowAnimation)
        {
            lock (_gate)
            {
                string nowRaw = total.ToString(CultureInfo.InvariantCulture);
                if (observedUtc.Kind != DateTimeKind.Utc) observedUtc = observedUtc.ToUniversalTime();
                var update = new DeepSeekLedgerUpdate
                {
                    WalletFingerprint = walletFingerprint,
                    LocalDate = localDate
                };

                DeepSeekWalletState state;
                if (string.IsNullOrEmpty(walletFingerprint))
                {
                    update.DisplayBalanceRaw = nowRaw;
                    update.TodayRecordedRaw = "0";
                    update.LastSuccessAtUtc = observedUtc.ToString("o", CultureInfo.InvariantCulture);
                    update.DayStartedAtUtc = update.LastSuccessAtUtc;
                    update.IsBaselineOnly = true;
                    return update;
                }

                if (!_doc.Wallets.TryGetValue(walletFingerprint, out state) || state == null)
                {
                    state = NewState(nowRaw, observedUtc, localDate);
                    _doc.Wallets[walletFingerprint] = state;
                    Save();
                    FillUpdate(update, state, true, false, false, false);
                    return update;
                }

                decimal previous = 0m, recorded = 0m;
                DateTime lastSuccess = DateTime.MinValue, dayStarted = DateTime.MinValue;
                bool valid = decimal.TryParse(state.LastValidBalance, NumberStyles.Float, CultureInfo.InvariantCulture, out previous) &&
                             decimal.TryParse(state.TodayRecorded, NumberStyles.Float, CultureInfo.InvariantCulture, out recorded) &&
                             recorded >= 0m &&
                             DateTime.TryParse(state.LastSuccessAtUtc, CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind, out lastSuccess) &&
                             DateTime.TryParse(state.DayStartedAtUtc, CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind, out dayStarted) &&
                             !string.IsNullOrEmpty(state.LocalDate);
                if (!valid)
                {
                    state = NewState(nowRaw, observedUtc, localDate);
                    _doc.Wallets[walletFingerprint] = state;
                    Save();
                    FillUpdate(update, state, true, false, false, false);
                    return update;
                }

                lastSuccess = lastSuccess.ToUniversalTime();
                if (!string.Equals(state.LocalDate, localDate, StringComparison.Ordinal))
                {
                    // A new local day starts with a fresh baseline; the midnight-crossing gap is never split.
                    state.TodayRecorded = "0";
                    state.LocalDate = localDate;
                    state.DayStartedAtUtc = observedUtc.ToString("o", CultureInfo.InvariantCulture);
                    state.LastValidBalance = nowRaw;
                    state.LastSuccessAtUtc = observedUtc.ToString("o", CultureInfo.InvariantCulture);
                    Save();
                    FillUpdate(update, state, true, false, true, false);
                    return update;
                }

                if (observedUtc <= lastSuccess)
                {
                    // A duplicate or out-of-order response must not overwrite a newer value or be counted twice.
                    FillUpdate(update, state, true, false, false, false);
                    update.StaleInput = true;
                    return update;
                }

                decimal drop = previous > total ? previous - total : 0m;
                if (drop > 0m)
                {
                    recorded += drop;
                    state.TodayRecorded = recorded.ToString(CultureInfo.InvariantCulture);
                }
                bool recharge = total > previous;
                state.LastValidBalance = nowRaw;
                state.LastSuccessAtUtc = observedUtc.ToString("o", CultureInfo.InvariantCulture);
                Save();
                FillUpdate(update, state, false, drop > 0m && allowAnimation, false, recharge);
                update.Spend = drop;
                return update;
            }
        }

        private static DeepSeekWalletState NewState(string balanceRaw, DateTime observedUtc, string localDate)
        {
            string now = observedUtc.ToString("o", CultureInfo.InvariantCulture);
            return new DeepSeekWalletState
            {
                LastValidBalance = balanceRaw,
                TodayRecorded = "0",
                LocalDate = localDate,
                DayStartedAtUtc = now,
                LastSuccessAtUtc = now
            };
        }

        private static void FillUpdate(DeepSeekLedgerUpdate update, DeepSeekWalletState state, bool baselineOnly,
            bool hasConsumption, bool dayReset, bool recharge)
        {
            update.DisplayBalanceRaw = state.LastValidBalance;
            update.TodayRecordedRaw = state.TodayRecorded;
            update.LastSuccessAtUtc = state.LastSuccessAtUtc;
            update.DayStartedAtUtc = state.DayStartedAtUtc;
            update.LocalDate = state.LocalDate;
            update.IsBaselineOnly = baselineOnly;
            update.HasConsumption = hasConsumption;
            update.DayReset = dayReset;
            update.Recharge = recharge;
        }

        private static DeepSeekLedgerDocument Load(string path, JavaScriptSerializer json)
        {
            try
            {
                if (!string.IsNullOrEmpty(path) && File.Exists(path))
                {
                    DeepSeekLedgerDocument d = json.Deserialize<DeepSeekLedgerDocument>(File.ReadAllText(path));
                    if (d != null && d.Version == 1)
                    {
                        if (d.Wallets == null) d.Wallets = new Dictionary<string, DeepSeekWalletState>(StringComparer.Ordinal);
                        return d;
                    }
                }
            }
            catch { }
            return new DeepSeekLedgerDocument();
        }

        private void Save()
        {
            try
            {
                if (string.IsNullOrEmpty(_path)) return;
                string dir = Path.GetDirectoryName(_path);
                if (!string.IsNullOrEmpty(dir) && !Directory.Exists(dir)) Directory.CreateDirectory(dir);
                string tmp = _path + "." + Guid.NewGuid().ToString("N") + ".tmp";
                File.WriteAllText(tmp, _json.Serialize(_doc));
                if (File.Exists(_path))
                {
                    string bak = _path + ".bak";
                    File.Replace(tmp, _path, bak);
                    try { if (File.Exists(bak)) File.Delete(bak); } catch { }
                }
                else File.Move(tmp, _path);
            }
            catch { }
        }
    }
}
