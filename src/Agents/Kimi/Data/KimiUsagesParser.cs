using System;
using AiQuotaPet.Contracts;

namespace AiQuotaPet.Agents.Kimi.Data
{
    public sealed class KimiDesktopParse
    {
        public bool Ok;
        public string ErrorCode = "";
        public double UsedRatio = double.NaN;
        public double ExtraCny = double.NaN;
        public double AtMonth = double.NaN;
        public double At5Reset = double.NaN;
        public double At7Reset = double.NaN;
    }

    public static class KimiUsagesParser
    {
        // Returns REMAINING percentages (p5, p7), matching the original parser semantics.
        public static bool ParseUsages(string body, out double p5, out double p7,
                                       out double at5, out double at7)
        {
            p5 = double.NaN; p7 = double.NaN; at5 = double.NaN; at7 = double.NaN;
            if (string.IsNullOrEmpty(body)) return false;
            int b0 = 0;
            if (body.IndexOf("\"usage\"") < 0 && body.IndexOf("\"limits\"") < 0 &&
                body.IndexOf("\"usages\"") < 0)
            {
                int d = body.IndexOf("\"data\"");
                if (d < 0) return false;
                b0 = d;
            }

            string u = KimiJson.JsonObjectAt(body, body.IndexOf("\"usage\"", b0));
            if (u != null)
            {
                double lim = KimiJson.JsonNumberAfter(u, "\"limit\"", 0);
                double rem = KimiJson.JsonNumberAfter(u, "\"remaining\"", 0);
                if (double.IsNaN(rem) && !double.IsNaN(lim))
                {
                    double used = KimiJson.JsonNumberAfter(u, "\"used\"", 0);
                    if (!double.IsNaN(used)) rem = lim - used;
                }
                if (!double.IsNaN(lim) && lim > 0)
                {
                    if (rem < 0) rem = 0;
                    if (rem > lim) rem = lim;
                    p7 = Math.Round(Math.Min(100.0, rem / lim * 100.0), 1);
                }
                at7 = KimiJson.ParseIsoToUnix(KimiJson.JsonStringAfter(u, "\"resetTime\"", 0));
            }

            int li = body.IndexOf("\"limits\"", b0);
            if (li >= 0)
            {
                int arr = body.IndexOf('[', li);
                int depth = 0; bool inStr = false; int end = -1;
                for (int i = arr >= 0 ? arr : -1; i >= 0 && i < body.Length; i++)
                {
                    char c = body[i];
                    if (inStr) { if (c == '\\') i++; else if (c == '"') inStr = false; continue; }
                    if (c == '"') inStr = true;
                    else if (c == '[' || c == '{') depth++;
                    else if (c == ']' || c == '}') { depth--; if (depth == 0) { end = i; break; } }
                }
                if (arr >= 0 && end > arr)
                {
                    string seg = body.Substring(arr, end - arr + 1);
                    int pos = 0;
                    while (true)
                    {
                        int ob = seg.IndexOf('{', pos);
                        if (ob < 0) break;
                        string o = KimiJson.JsonObjectAt(seg, ob);
                        if (o == null) break;
                        pos = ob + o.Length;
                        double dur = KimiJson.JsonNumberAfter(o, "\"duration\"", 0);
                        string unit = KimiJson.JsonStringAfter(o, "\"timeUnit\"", 0);
                        bool is5h = (dur == 300 && (unit == null || unit == "TIME_UNIT_MINUTE")) ||
                                    (dur == 5 && unit == "TIME_UNIT_HOUR");
                        if (!is5h) continue;
                        string det = KimiJson.JsonObjectAt(o, o.IndexOf("\"detail\"")) ?? o;
                        double lim = KimiJson.JsonNumberAfter(det, "\"limit\"", 0);
                        double rem = KimiJson.JsonNumberAfter(det, "\"remaining\"", 0);
                        if (double.IsNaN(rem) && !double.IsNaN(lim))
                        {
                            double used = KimiJson.JsonNumberAfter(det, "\"used\"", 0);
                            if (!double.IsNaN(used)) rem = lim - used;
                        }
                        if (!double.IsNaN(lim) && lim > 0)
                        {
                            if (rem < 0) rem = 0;
                            if (rem > lim) rem = lim;
                            p5 = Math.Round(Math.Min(100.0, rem / lim * 100.0), 1);
                            at5 = KimiJson.ParseIsoToUnix(KimiJson.JsonStringAfter(det, "\"resetTime\"", 0));
                        }
                    }
                }
            }

            string usObj = KimiJson.JsonObjectValue(body, body.IndexOf("\"usages\"", b0));
            if (usObj != null)
            {
                string l5 = KimiJson.JsonObjectValue(usObj, usObj.IndexOf("\"limit_5h\""));
                if (l5 != null)
                {
                    double ur = KimiJson.JsonNumberAfter(l5, "\"used_ratio\"", 0);
                    if (!double.IsNaN(ur))
                    {
                        double remPct = Math.Round((1.0 - ur) * 100.0, 1);
                        if (remPct < 0) remPct = 0;
                        if (remPct > 100) remPct = 100;
                        p5 = remPct;
                        double r5 = KimiJson.ParseIsoToUnix(KimiJson.JsonStringAfter(l5, "\"reset_time\"", 0));
                        if (!double.IsNaN(r5)) at5 = r5;
                    }
                }
            }
            return !double.IsNaN(p5) || !double.IsNaN(p7);
        }

        public static bool ParseUsagesPlan(string body, out double usedRatio, out double extraCny, out double atMonth)
        {
            usedRatio = double.NaN; extraCny = double.NaN; atMonth = double.NaN;
            if (string.IsNullOrEmpty(body)) return false;
            int ub = body.IndexOf("\"usages\"");
            if (ub < 0) return false;
            string us = KimiJson.JsonObjectValue(body, ub);
            if (us == null) return false;
            string mt = KimiJson.JsonObjectValue(us, us.IndexOf("\"limit_month_total\""));
            if (mt == null) return false;
            usedRatio = KimiJson.JsonNumberAfter(mt, "\"used_ratio\"", 0);
            if (double.IsNaN(usedRatio)) return false;
            atMonth = KimiJson.ParseIsoToUnix(KimiJson.JsonStringAfter(mt, "\"reset_time\"", 0));
            extraCny = 0.0;
            string bw = KimiJson.JsonObjectValue(body, body.IndexOf("\"booster_wallet\""));
            if (bw != null)
            {
                string bal = KimiJson.JsonObjectValue(bw, bw.IndexOf("\"balance\""));
                if (bal != null)
                {
                    string btype = KimiJson.JsonStringAfter(bal, "\"type\"", 0);
                    if (btype == null || btype == "BOOSTER")
                    {
                        double amtLeft = KimiJson.JsonNumberAfter(bal, "\"amountLeft\"", 0);
                        if (!double.IsNaN(amtLeft)) extraCny = KimiJson.CentsFromMicro(amtLeft) / 100.0;
                        else
                        {
                            string cml = KimiJson.JsonObjectValue(bw, bw.IndexOf("\"combinedMoneyLeft\""));
                            if (cml != null)
                            {
                                double pc = KimiJson.JsonNumberAfter(cml, "\"priceInCents\"", 0);
                                if (!double.IsNaN(pc)) extraCny = pc / 100.0;
                            }
                        }
                    }
                }
            }
            if (extraCny < 0) extraCny = 0;
            return true;
        }

        public static KimiDesktopParse ParseDesktopStats(string body)
        {
            var r = new KimiDesktopParse();
            if (string.IsNullOrEmpty(body) ||
                (body.IndexOf("subscriptionBalance") < 0 && body.IndexOf("boosterWallets") < 0))
            {
                r.ErrorCode = "unexpected_payload";
                return r;
            }
            r.UsedRatio = KimiJson.JsonNumberAfter(body, "\"amountUsedRatio\"", 0);
            int ml = body.IndexOf("\"moneyLeft\"");
            double leftCents = KimiJson.JsonNumberAfter(body, "\"priceInCents\"", ml);
            r.At5Reset = KimiJson.ParseIsoToUnix(KimiJson.JsonStringAfter(body, "\"resetTime\"", body.IndexOf("\"ratelimitCode5h\"")));
            r.At7Reset = KimiJson.ParseIsoToUnix(KimiJson.JsonStringAfter(body, "\"resetTime\"", body.IndexOf("\"ratelimitCode7d\"")));
            r.AtMonth = KimiJson.ParseIsoToUnix(KimiJson.JsonStringAfter(body, "\"expireTime\"", 0));
            r.ExtraCny = double.IsNaN(leftCents) ? double.NaN : leftCents / 100.0;
            if (double.IsNaN(r.UsedRatio)) { r.ErrorCode = "month_ratio_missing"; return r; }
            r.Ok = true;
            return r;
        }

        public static QuotaSnapshot BuildUsagesSnapshot(string body, string scopeKey, out double shortRemainingPct)
        {
            shortRemainingPct = double.NaN;
            double usedRatio, extraCny, atMonth, p5, p7, at5, at7;
            if (!ParseUsagesPlan(body, out usedRatio, out extraCny, out atMonth))
                return QuotaSnapshot.Failed("kimi", SnapshotStatus.Unavailable, "month_total_missing");

            bool hasRing = ParseUsages(body, out p5, out p7, out at5, out at7);
            if (hasRing) shortRemainingPct = p5;
            return BuildSnapshot(usedRatio, extraCny, atMonth, p5, at5, scopeKey);
        }

        public static QuotaSnapshot BuildDesktopSnapshot(KimiDesktopParse dp, string scopeKey,
            double cachedShortRemainingPct, double cachedShortResetUnix, bool cachedShortFresh)
        {
            double p5 = cachedShortFresh ? cachedShortRemainingPct : double.NaN;
            double at5 = !double.IsNaN(dp.At5Reset) ? dp.At5Reset : (cachedShortFresh ? cachedShortResetUnix : double.NaN);
            return BuildSnapshot(dp.UsedRatio, dp.ExtraCny, dp.AtMonth, p5, at5, scopeKey);
        }

        private static QuotaSnapshot BuildSnapshot(double usedRatio, double extraCny, double atMonth,
            double p5Remaining, double at5, string scopeKey)
        {
            double planRemain = double.IsNaN(usedRatio) ? double.NaN : Math.Max(0, (1.0 - usedRatio) * 100.0);
            if (!double.IsNaN(planRemain)) planRemain = Math.Round(planRemain, 2);
            double usedDisplay = double.IsNaN(planRemain) ? double.NaN : Math.Round(100.0 - planRemain, 2);
            bool walletMode = !double.IsNaN(planRemain) && planRemain <= 0.5 && !double.IsNaN(extraCny);

            var snap = new QuotaSnapshot
            {
                AgentId = "kimi",
                ScopeKey = scopeKey,
                ModeKey = walletMode ? "extra_cny" : "plan_percent",
                ObservedAtUtc = DateTime.UtcNow,
                Status = SnapshotStatus.Ok
            };

            DateTime? resetMonth = KimiJson.UnixToUtc(atMonth);
            DateTime? reset5 = KimiJson.UnixToUtc(at5);

            snap.Metrics.Add(new MetricValue
            {
                Key = "long_used", Label = "月已用", Unit = "%", Value = usedDisplay, ValueKind = "used",
                PeriodMinutes = 43200, ResetsAtUtc = resetMonth, Status = double.IsNaN(usedDisplay) ? MetricStatus.Missing : MetricStatus.Ok
            });
            snap.Metrics.Add(new MetricValue
            {
                Key = "long_remaining", Label = "月剩余", Unit = "%", Value = planRemain, ValueKind = "remaining",
                PeriodMinutes = 43200, ResetsAtUtc = resetMonth, Status = double.IsNaN(planRemain) ? MetricStatus.Missing : MetricStatus.Ok
            });
            double shortUsed = double.IsNaN(p5Remaining) ? double.NaN : Math.Round(100.0 - p5Remaining, 1);
            snap.Metrics.Add(new MetricValue
            {
                Key = "short_used", Label = "5小时已用", Unit = "%", Value = shortUsed, ValueKind = "used",
                PeriodMinutes = 300, ResetsAtUtc = reset5, Status = double.IsNaN(shortUsed) ? MetricStatus.Missing : MetricStatus.Ok
            });
            snap.Metrics.Add(new MetricValue
            {
                Key = "extra_balance", Label = "额外额度", Unit = "¥", Value = extraCny, ValueKind = "balance",
                PeriodMinutes = null, ResetsAtUtc = null, Status = double.IsNaN(extraCny) ? MetricStatus.Missing : MetricStatus.Ok
            });

            if (double.IsNaN(usedDisplay)) snap.Status = SnapshotStatus.Partial;
            return snap;
        }
    }
}
