using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Web.Script.Serialization;

namespace AiQuotaPet.Agents.DeepSeek.Data
{
    public sealed class DeepSeekRuntimeState
    {
        public int Version { get; set; }
        public string RetryNotBeforeUtc { get; set; }
        public DeepSeekRuntimeState() { Version = 1; RetryNotBeforeUtc = ""; }
    }

    /// <summary>Small non-accounting runtime state (rate-limit cooldown) separate from the wallet ledger.</summary>
    public sealed class DeepSeekRuntimeStore
    {
        private readonly object _gate = new object();
        private readonly string _path;
        private readonly JavaScriptSerializer _json = new JavaScriptSerializer();
        private DeepSeekRuntimeState _state;

        public DeepSeekRuntimeStore(string path)
        {
            _path = path;
            _state = Load(path, _json);
        }

        public DateTime GetRetryNotBeforeUtc()
        {
            lock (_gate)
            {
                DateTime parsed;
                if (DateTime.TryParse(_state.RetryNotBeforeUtc, CultureInfo.InvariantCulture,
                    DateTimeStyles.RoundtripKind, out parsed))
                {
                    return parsed.ToUniversalTime();
                }
                return DateTime.MinValue;
            }
        }

        public void SetRetryNotBeforeUtc(DateTime utc)
        {
            lock (_gate)
            {
                _state.RetryNotBeforeUtc = utc.ToUniversalTime().ToString("o", CultureInfo.InvariantCulture);
                Save();
            }
        }

        private static DeepSeekRuntimeState Load(string path, JavaScriptSerializer json)
        {
            try
            {
                if (!string.IsNullOrEmpty(path) && File.Exists(path))
                {
                    DeepSeekRuntimeState s = json.Deserialize<DeepSeekRuntimeState>(File.ReadAllText(path));
                    if (s != null && s.Version == 1) return s;
                }
            }
            catch { }
            return new DeepSeekRuntimeState();
        }

        private void Save()
        {
            try
            {
                if (string.IsNullOrEmpty(_path)) return;
                string dir = Path.GetDirectoryName(_path);
                if (!string.IsNullOrEmpty(dir) && !Directory.Exists(dir)) Directory.CreateDirectory(dir);
                string tmp = _path + "." + Guid.NewGuid().ToString("N") + ".tmp";
                File.WriteAllText(tmp, _json.Serialize(_state));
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
