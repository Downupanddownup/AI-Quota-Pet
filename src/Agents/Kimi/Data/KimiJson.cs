using System;
using System.Globalization;
using System.IO;
using System.Text;

namespace AiQuotaPet.Agents.Kimi.Data
{
    internal static class KimiJson
    {
        public static readonly DateTime UnixEpoch = new DateTime(1970, 1, 1, 0, 0, 0, DateTimeKind.Utc);

        public static double NowUnix()
        {
            return (DateTime.UtcNow - UnixEpoch).TotalSeconds;
        }

        public static DateTime? UnixToUtc(double seconds)
        {
            if (double.IsNaN(seconds) || double.IsInfinity(seconds) || seconds <= 0) return null;
            try { return UnixEpoch.AddSeconds(seconds); }
            catch { return null; }
        }

        public static double ToUnix(DateTime utc)
        {
            return (utc.ToUniversalTime() - UnixEpoch).TotalSeconds;
        }

        public static byte[] ReadShared(string path)
        {
            using (var fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete))
            using (var ms = new MemoryStream())
            {
                fs.CopyTo(ms);
                return ms.ToArray();
            }
        }

        public static string ReadTextShared(string path)
        {
            try { return Encoding.UTF8.GetString(ReadShared(path)); }
            catch { return null; }
        }

        public static double JsonNumberAfter(string json, string key, int from)
        {
            if (from < 0 || json == null) return double.NaN;
            int i = json.IndexOf(key, from);
            if (i < 0) return double.NaN;
            int c = json.IndexOf(':', i);
            if (c < 0) return double.NaN;
            int e = c + 1;
            while (e < json.Length && (json[e] == ' ' || json[e] == '"')) e++;
            int st = e;
            while (e < json.Length && (char.IsDigit(json[e]) || json[e] == '.' || json[e] == '-' ||
                                       json[e] == '+' || json[e] == 'e' || json[e] == 'E')) e++;
            double v;
            return double.TryParse(json.Substring(st, e - st), NumberStyles.Float, CultureInfo.InvariantCulture, out v) ? v : double.NaN;
        }

        public static string JsonStringAfter(string json, string key, int from)
        {
            if (from < 0 || json == null) return null;
            int i = json.IndexOf(key, from);
            if (i < 0) return null;
            int c = json.IndexOf(':', i);
            if (c < 0) return null;
            int q1 = json.IndexOf('"', c + 1);
            if (q1 < 0) return null;
            int q2 = json.IndexOf('"', q1 + 1);
            if (q2 < 0) return null;
            return json.Substring(q1 + 1, q2 - q1 - 1);
        }

        public static string JsonEsc(string s)
        {
            if (s == null) return "";
            return s.Replace("\\", "\\\\").Replace("\"", "\\\"");
        }

        public static double ParseIsoToUnix(string s)
        {
            if (string.IsNullOrEmpty(s)) return double.NaN;
            DateTime dt;
            if (!DateTime.TryParse(s, CultureInfo.InvariantCulture,
                    DateTimeStyles.AssumeUniversal | DateTimeStyles.AdjustToUniversal, out dt))
                return double.NaN;
            return ToUnix(dt.ToUniversalTime());
        }

        public static string JsonObjectAt(string json, int from)
        {
            if (json == null || from < 0) return null;
            int s = json.IndexOf('{', from);
            if (s < 0) return null;
            int depth = 0; bool inStr = false;
            for (int i = s; i < json.Length; i++)
            {
                char c = json[i];
                if (inStr) { if (c == '\\') i++; else if (c == '"') inStr = false; continue; }
                if (c == '"') inStr = true;
                else if (c == '{') depth++;
                else if (c == '}') { depth--; if (depth == 0) return json.Substring(s, i - s + 1); }
            }
            return null;
        }

        public static string JsonObjectValue(string json, int keyIdx)
        {
            if (json == null || keyIdx < 0) return null;
            int c = json.IndexOf(':', keyIdx);
            if (c < 0) return null;
            int i = c + 1;
            while (i < json.Length && (json[i] == ' ' || json[i] == '\r' || json[i] == '\n' || json[i] == '\t')) i++;
            if (i >= json.Length || json[i] != '{') return null;
            return JsonObjectAt(json, i);
        }

        public static long JwtExp(string token)
        {
            try
            {
                string[] parts = token.Split('.');
                if (parts.Length < 2) return 0;
                string p = parts[1].Replace('-', '+').Replace('_', '/');
                while (p.Length % 4 != 0) p += "=";
                string json = Encoding.UTF8.GetString(Convert.FromBase64String(p));
                return (long)JsonNumberAfter(json, "\"exp\"", 0);
            }
            catch { return 0; }
        }

        public static string JwtTyp(string token)
        {
            try
            {
                string[] parts = token.Split('.');
                if (parts.Length < 2) return null;
                string p = parts[1].Replace('-', '+').Replace('_', '/');
                while (p.Length % 4 != 0) p += "=";
                string json = Encoding.UTF8.GetString(Convert.FromBase64String(p));
                return JsonStringAfter(json, "\"typ\"", 0);
            }
            catch { return null; }
        }

        public static double CentsFromMicro(double micro)
        {
            if (double.IsNaN(micro)) return double.NaN;
            double c = micro / 1e6;
            if (c > 0 && c < 1) return 1;
            return Math.Round(c, MidpointRounding.AwayFromZero);
        }
    }
}
