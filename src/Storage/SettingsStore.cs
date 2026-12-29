using System;
using System.Collections.Generic;
using System.IO;
using System.Web.Script.Serialization;
using AiQuotaPet.Contracts;

namespace AiQuotaPet.Storage
{
    public sealed class PetSettings
    {
        public int Version { get; set; }
        public Dictionary<string, bool> Enabled { get; set; }
        public string LastAgentId { get; set; }
        public int SizePx { get; set; }
        public string DockMode { get; set; }
        public int? FreeX { get; set; }
        public int? FreeY { get; set; }
        public bool Flip { get; set; }
        public double LowRemainingPercent { get; set; }

        public PetSettings()
        {
            Version = 1;
            Enabled = new Dictionary<string, bool>();
            LastAgentId = null;
            SizePx = 454;
            DockMode = "right";
            FreeX = null;
            FreeY = null;
            Flip = false;
            LowRemainingPercent = 10.0;
        }

        public bool IsEnabled(string agentId, bool defaultValue)
        {
            bool v;
            if (Enabled != null && agentId != null && Enabled.TryGetValue(agentId, out v)) return v;
            return defaultValue;
        }
    }

    public sealed class SettingsStore
    {
        private readonly string _path;
        private readonly JavaScriptSerializer _json;

        public SettingsStore(string path)
        {
            if (string.IsNullOrEmpty(path)) throw new ArgumentNullException("path");
            _path = path;
            _json = new JavaScriptSerializer();
        }

        public static string DefaultSettingsPath()
        {
            string root = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "AI-Quota-Pet");
            return Path.Combine(root, "settings.json");
        }

        public static string DefaultLogDirectory()
        {
            string root = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "AI-Quota-Pet");
            return Path.Combine(root, "logs");
        }

        public PetSettings Load()
        {
            try
            {
                if (!File.Exists(_path)) return new PetSettings();
                string text = File.ReadAllText(_path);
                var s = _json.Deserialize<PetSettings>(text);
                if (s == null) return new PetSettings();
                return Normalize(s);
            }
            catch
            {
                return new PetSettings();
            }
        }

        private static PetSettings Normalize(PetSettings s)
        {
            if (s.Version < 1) s.Version = 1;
            if (s.Enabled == null) s.Enabled = new Dictionary<string, bool>();
            if (s.SizePx < 240 || s.SizePx > 1400) s.SizePx = 454;
            if (s.DockMode != "left" && s.DockMode != "right" && s.DockMode != "none") s.DockMode = "right";
            if (s.LowRemainingPercent <= 0 || s.LowRemainingPercent > 50) s.LowRemainingPercent = 10.0;
            return s;
        }

        public bool Save(PetSettings settings)
        {
            try
            {
                settings = Normalize(settings);
                string dir = Path.GetDirectoryName(_path);
                if (!Directory.Exists(dir)) Directory.CreateDirectory(dir);
                string tmp = _path + "." + Guid.NewGuid().ToString("N") + ".tmp";
                string content = _json.Serialize(settings);
                File.WriteAllText(tmp, content);
                if (File.Exists(_path))
                {
                    string bak = _path + ".bak";
                    File.Replace(tmp, _path, bak);
                    try { if (File.Exists(bak)) File.Delete(bak); } catch { }
                }
                else
                {
                    File.Move(tmp, _path);
                }
                return true;
            }
            catch
            {
                return false;
            }
        }
    }

    public sealed class SafeLog
    {
        private readonly string _dir;
        private readonly object _gate = new object();

        public SafeLog(string dir)
        {
            _dir = dir;
        }

        public void Write(string message)
        {
            if (string.IsNullOrEmpty(message) || string.IsNullOrEmpty(_dir)) return;
            try
            {
                string clean = Sanitize(message);
                lock (_gate)
                {
                    if (!Directory.Exists(_dir)) Directory.CreateDirectory(_dir);
                    string file = Path.Combine(_dir, "pet-" + DateTime.Now.ToString("yyyyMMdd") + ".log");
                    File.AppendAllText(file, DateTime.Now.ToString("HH:mm:ss.fff ") + clean + Environment.NewLine);
                }
            }
            catch { }
        }

        public static string Sanitize(string text)
        {
            if (string.IsNullOrEmpty(text)) return "";
            string s = text.Replace("\r", " ").Replace("\n", " ");
            string[] keys = { "access_token", "refresh_token", "\"token\"", "Authorization", "Bearer " };
            foreach (string k in keys)
            {
                int idx = s.IndexOf(k, StringComparison.OrdinalIgnoreCase);
                if (idx >= 0) return s.Substring(0, Math.Max(0, idx)) + "[redacted]";
            }
            if (s.Length > 400) s = s.Substring(0, 400);
            return s;
        }
    }
}
