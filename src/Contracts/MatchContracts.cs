using System;
using System.Collections.Generic;

namespace AiQuotaPet.Contracts
{
    public enum MatchKind
    {
        Hit = 0,
        NoMatch = 1,
        Conflict = 2
    }

    public sealed class WindowFacts
    {
        public IntPtr Handle { get; set; }
        public int ProcessId { get; set; }
        public string ProcessName { get; set; }
        public string NormalizedProcessName { get; set; }
        public DateTime TimestampUtc { get; set; }
        public bool IsOwnWindow { get; set; }

        public WindowFacts()
        {
            ProcessName = "";
            NormalizedProcessName = "";
            TimestampUtc = DateTime.UtcNow;
        }
    }

    public sealed class MatchResult
    {
        public MatchKind Kind { get; set; }
        public string AgentId { get; set; }
        public string Reason { get; set; }

        public MatchResult()
        {
            Kind = MatchKind.NoMatch;
            AgentId = null;
            Reason = "";
        }

        public static MatchResult NoMatch(string reason)
        {
            return new MatchResult { Kind = MatchKind.NoMatch, AgentId = null, Reason = reason };
        }
    }

    public interface IWindowMatcher
    {
        MatchResult Match(WindowFacts window, IList<AgentDescriptor> enabled);
    }
}
