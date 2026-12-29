using System.Collections.Generic;
using AiQuotaPet.Agents.Codex;
using AiQuotaPet.Agents.Kimi;
using AiQuotaPet.Contracts;

namespace AiQuotaPet.App
{
    public static class AgentCatalog
    {
        public static IList<IAgentModule> CreateModules(double lowRemainingPercent, bool codexPersistentSession)
        {
            return new List<IAgentModule>
            {
                new KimiModule(lowRemainingPercent),
                new CodexModule(lowRemainingPercent, codexPersistentSession)
            };
        }
    }
}
