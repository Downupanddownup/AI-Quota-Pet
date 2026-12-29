using System;
using System.Collections.Generic;
using AiQuotaPet.Contracts;

namespace AiQuotaPet.Rules
{
    public static class ProcessNameNormalizer
    {
        public static string Normalize(string processName)
        {
            if (string.IsNullOrEmpty(processName)) return "";
            string s = processName.Trim();
            int slash = s.LastIndexOfAny(new[] { '\\', '/' });
            if (slash >= 0) s = s.Substring(slash + 1);
            if (s.EndsWith(".exe", StringComparison.OrdinalIgnoreCase)) s = s.Substring(0, s.Length - 4);
            return s.ToLowerInvariant() + ".exe";
        }
    }

    public sealed class ExactProcessMatcher : IWindowMatcher
    {
        public MatchResult Match(WindowFacts window, IList<AgentDescriptor> enabled)
        {
            if (window == null || window.Handle == IntPtr.Zero) return MatchResult.NoMatch("empty_window");
            if (window.IsOwnWindow) return MatchResult.NoMatch("own_pet_window");

            string norm = ProcessNameNormalizer.Normalize(
                !string.IsNullOrEmpty(window.NormalizedProcessName) ? window.NormalizedProcessName : window.ProcessName);
            if (string.IsNullOrEmpty(norm) || norm == ".exe") return MatchResult.NoMatch("no_process");

            if (enabled == null || enabled.Count == 0) return MatchResult.NoMatch("no_enabled_agents");

            var hits = new List<string>();
            for (int i = 0; i < enabled.Count; i++)
            {
                var d = enabled[i];
                if (d == null || d.ProcessNames == null) continue;
                for (int j = 0; j < d.ProcessNames.Count; j++)
                {
                    if (string.Equals(ProcessNameNormalizer.Normalize(d.ProcessNames[j]), norm, StringComparison.OrdinalIgnoreCase))
                    {
                        if (!hits.Contains(d.Id)) hits.Add(d.Id);
                        break;
                    }
                }
            }

            if (hits.Count == 1) return new MatchResult { Kind = MatchKind.Hit, AgentId = hits[0], Reason = "exact_process:" + norm };
            if (hits.Count > 1) return new MatchResult { Kind = MatchKind.Conflict, AgentId = null, Reason = "duplicate_rule:" + norm };
            return MatchResult.NoMatch("not_target:" + norm);
        }
    }
}
