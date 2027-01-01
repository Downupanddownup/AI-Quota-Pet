using System;
using System.IO;

namespace AiQuotaPet.Agents.DeepSeek.Data
{
    public static class DeepSeekPaths
    {
        public static string ResolveDataDir(string dataDir)
        {
            if (!string.IsNullOrEmpty(dataDir)) return dataDir;
            return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "AI-Quota-Pet");
        }

        public static string LedgerFile(string dataDir)
        {
            return Path.Combine(ResolveDataDir(dataDir), "deepseek-ledger.json");
        }
    }
}
