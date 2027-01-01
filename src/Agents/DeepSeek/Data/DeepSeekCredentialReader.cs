using System;
using System.Collections.Generic;
using System.IO;
using System.Text;

namespace AiQuotaPet.Agents.DeepSeek.Data
{
    public enum DeepSeekCredentialStatus
    {
        Ok = 0,
        Missing = 1,
        Invalid = 2
    }

    public sealed class DeepSeekGrant
    {
        public int Version { get; set; }
        public string Token { get; set; }
        public string Issuer { get; set; }
    }

    public sealed class DeepSeekCredentialReadResult
    {
        public DeepSeekCredentialStatus Status { get; set; }
        public DeepSeekGrant Grant { get; set; }
    }

    /// <summary>Read-only reader for the single account grant kept in DSH's local credential document.</summary>
    public static class DeepSeekCredentialReader
    {
        private const string RecordKey = "deepseek-account-platform/default";

        public static string ResolveDefaultCredentialPath()
        {
            string home = Environment.GetEnvironmentVariable("DSH_HOME");
            if (string.IsNullOrEmpty(home))
            {
                home = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".dsh");
            }
            return Path.Combine(home, ".credentials.yaml");
        }

        public static DeepSeekCredentialReadResult ReadDefault()
        {
            return ReadFile(ResolveDefaultCredentialPath());
        }

        public static DeepSeekCredentialReadResult ReadFile(string path)
        {
            var result = new DeepSeekCredentialReadResult { Status = DeepSeekCredentialStatus.Missing };
            try
            {
                if (string.IsNullOrEmpty(path) || !File.Exists(path)) return result;
                string text = File.ReadAllText(path, Encoding.UTF8);
                bool found;
                DeepSeekGrant grant = Parse(text, out found);
                if (!found) { result.Status = DeepSeekCredentialStatus.Missing; return result; }
                result.Status = DeepSeekCredentialStatus.Invalid;
                if (grant == null) return result;
                result.Grant = grant;
                result.Status = DeepSeekCredentialStatus.Ok;
                return result;
            }
            catch
            {
                result.Grant = null;
                result.Status = DeepSeekCredentialStatus.Invalid;
                return result;
            }
        }

        /// <summary>Minimal block-YAML reader for the one grant record; never logs or returns surrounding credentials.</summary>
        private static DeepSeekGrant Parse(string text, out bool found)
        {
            found = false;
            string[] lines = (text ?? "").Replace("\r\n", "\n").Replace('\r', '\n').Split('\n');
            bool inRecords = false;
            bool inRecord = false;
            bool inPayload = false;
            int recordIndent = -1;
            int payloadIndent = -1;
            string kind = null;
            var fields = new Dictionary<string, string>(StringComparer.Ordinal);

            for (int i = 0; i < lines.Length; i++)
            {
                string raw = lines[i];
                string trimmed = raw.Trim();
                if (trimmed.Length == 0 || trimmed.StartsWith("#")) continue;
                int indent = 0;
                while (indent < raw.Length && raw[indent] == ' ') indent++;

                if (indent == 0)
                {
                    if (trimmed == "records:")
                    {
                        inRecords = true;
                        inRecord = false;
                        inPayload = false;
                        continue;
                    }
                    // Any other top-level key ends the records section.
                    if (trimmed.EndsWith(":") || trimmed.StartsWith("version:"))
                    {
                        inRecords = false;
                        inRecord = false;
                        inPayload = false;
                        continue;
                    }
                    continue;
                }

                if (!inRecords) continue;
                if (!inRecord)
                {
                    if (indent == 2 && trimmed.EndsWith(":"))
                    {
                        string key = trimmed.Substring(0, trimmed.Length - 1).Trim();
                        if (key == RecordKey)
                        {
                            found = true;
                            inRecord = true;
                            recordIndent = indent;
                            inPayload = false;
                            payloadIndent = -1;
                        }
                    }
                    continue;
                }

                if (indent <= recordIndent)
                {
                    // Next record or leaving this record's block.
                    inRecord = false;
                    inPayload = false;
                    if (indent == 2 && trimmed.EndsWith(":"))
                    {
                        string key = trimmed.Substring(0, trimmed.Length - 1).Trim();
                        if (key == RecordKey)
                        {
                            found = true;
                            inRecord = true;
                            recordIndent = indent;
                        }
                    }
                    continue;
                }

                int colon = FindKeyColon(trimmed);
                if (colon <= 0) continue;
                string k = trimmed.Substring(0, colon).Trim();
                string v = trimmed.Substring(colon + 1).Trim();

                if (indent == recordIndent + 2)
                {
                    if (k == "kind")
                    {
                        kind = Scalar(v);
                        inPayload = false;
                    }
                    else if (k == "payload")
                    {
                        if (v.Length == 0)
                        {
                            inPayload = true;
                            payloadIndent = indent;
                        }
                        else
                        {
                            return null;
                        }
                    }
                    else
                    {
                        inPayload = false;
                    }
                    continue;
                }

                if (inPayload && indent > payloadIndent)
                {
                    if (k == "version" || k == "token" || k == "issuer")
                    {
                        fields[k] = Scalar(v);
                    }
                }
            }

            if (kind != "grant") return null;
            string versionText;
            if (!fields.TryGetValue("version", out versionText)) return null;
            int version;
            if (!int.TryParse(versionText, System.Globalization.NumberStyles.Integer,
                System.Globalization.CultureInfo.InvariantCulture, out version)) return null;
            string token;
            string issuer;
            if (!fields.TryGetValue("token", out token) || string.IsNullOrEmpty(token)) return null;
            if (!fields.TryGetValue("issuer", out issuer) || string.IsNullOrEmpty(issuer)) return null;
            return new DeepSeekGrant { Version = version, Token = token, Issuer = issuer };
        }

        private static int FindKeyColon(string text)
        {
            for (int i = 0; i < text.Length; i++)
            {
                if (text[i] == ':') return i;
            }
            return -1;
        }

        private static string Scalar(string value)
        {
            if (value == null) return null;
            string s = value.Trim();
            if (s.Length >= 2 && s[0] == '\'' && s[s.Length - 1] == '\'')
            {
                return s.Substring(1, s.Length - 2).Replace("''", "'");
            }
            if (s.Length >= 2 && s[0] == '"' && s[s.Length - 1] == '"')
            {
                var sb = new StringBuilder(s.Length);
                for (int i = 1; i < s.Length - 1; i++)
                {
                    char c = s[i];
                    if (c == '\\' && i + 1 < s.Length - 1)
                    {
                        char n = s[++i];
                        if (n == 'n') sb.Append('\n');
                        else if (n == 'r') sb.Append('\r');
                        else if (n == 't') sb.Append('\t');
                        else if (n == '"' || n == '\\' || n == '/') sb.Append(n);
                        else { sb.Append('\\'); sb.Append(n); }
                    }
                    else sb.Append(c);
                }
                return sb.ToString();
            }
            // A plain scalar may carry a trailing YAML comment preceded by whitespace.
            int hash = s.IndexOf(" #", StringComparison.Ordinal);
            if (hash >= 0) s = s.Substring(0, hash).TrimEnd();
            return s;
        }
    }
}
