using System.Collections.Generic;
using AiQuotaPet.Agents.Codex;
using AiQuotaPet.Agents.DeepSeek;
using AiQuotaPet.Agents.Kimi;
using AiQuotaPet.Contracts;

namespace AiQuotaPet.App
{
    public static class AgentCatalog
    {
        public static IList<IAgentModule> CreateModules(double lowRemainingPercent, bool codexPersistentSession,
            double deepSeekLowBalanceCny = 20.0, string dataDir = null)
        {
            return new List<IAgentModule>
            {
                new KimiModule(lowRemainingPercent),
                new CodexModule(lowRemainingPercent, codexPersistentSession),
                new DeepSeekModule(deepSeekLowBalanceCny, dataDir)
            };
        }
    }
}
