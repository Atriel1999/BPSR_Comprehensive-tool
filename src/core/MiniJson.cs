using System.Collections.Generic;
using System.Text;
using System.Text.RegularExpressions;

namespace Stellar.EliteTarget
{
    /// <summary>System.Text.Json 없이 쓰는 아주 작은 JSON 읽기 (번역 파일, GitHub 릴리스 응답용).</summary>
    internal static class MiniJson
    {
        /// <summary>{"키": "값", …} 한 단계짜리 객체를 읽는다.</summary>
        public static Dictionary<string, string> FlatObject(string json)
        {
            var d = new Dictionary<string, string>();
            foreach (Match m in Regex.Matches(json, "\"((?:[^\"\\\\]|\\\\.)*)\"\\s*:\\s*\"((?:[^\"\\\\]|\\\\.)*)\""))
                d[Unescape(m.Groups[1].Value)] = Unescape(m.Groups[2].Value);
            return d;
        }

        /// <summary>"name": "…" 형태의 첫 문자열 값.</summary>
        public static string? Str(string json, string name)
        {
            var m = Regex.Match(json, "\"" + Regex.Escape(name) + "\"\\s*:\\s*\"((?:[^\"\\\\]|\\\\.)*)\"");
            return m.Success ? Unescape(m.Groups[1].Value) : null;
        }

        /// <summary>"name": "…" 형태의 모든 문자열 값.</summary>
        public static List<string> All(string json, string name)
        {
            var l = new List<string>();
            foreach (Match m in Regex.Matches(json, "\"" + Regex.Escape(name) + "\"\\s*:\\s*\"((?:[^\"\\\\]|\\\\.)*)\""))
                l.Add(Unescape(m.Groups[1].Value));
            return l;
        }

        public static string Unescape(string s)
        {
            if (s.IndexOf('\\') < 0) return s;
            var b = new StringBuilder(s.Length);
            for (int i = 0; i < s.Length; i++)
            {
                char c = s[i];
                if (c != '\\' || i + 1 >= s.Length) { b.Append(c); continue; }
                char n = s[++i];
                switch (n)
                {
                    case 'n': b.Append('\n'); break;
                    case 'r': b.Append('\r'); break;
                    case 't': b.Append('\t'); break;
                    case 'b': b.Append('\b'); break;
                    case 'f': b.Append('\f'); break;
                    case 'u':
                        if (i + 4 < s.Length && int.TryParse(s.Substring(i + 1, 4), System.Globalization.NumberStyles.HexNumber, null, out int cp)) { b.Append((char)cp); i += 4; }
                        break;
                    default: b.Append(n); break;
                }
            }
            return b.ToString();
        }
    }
}
