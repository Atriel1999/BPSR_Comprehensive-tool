using System.Collections.Generic;
using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;

namespace Stellar.EliteTarget;

internal static class MiniJson
{
	public static Dictionary<string, string> FlatObject(string json)
	{
		Dictionary<string, string> dictionary = new Dictionary<string, string>();
		foreach (Match item in Regex.Matches(json, "\"((?:[^\"\\\\]|\\\\.)*)\"\\s*:\\s*\"((?:[^\"\\\\]|\\\\.)*)\""))
		{
			dictionary[Unescape(item.Groups[1].Value)] = Unescape(item.Groups[2].Value);
		}
		return dictionary;
	}

	public static string? Str(string json, string name)
	{
		Match match = Regex.Match(json, "\"" + Regex.Escape(name) + "\"\\s*:\\s*\"((?:[^\"\\\\]|\\\\.)*)\"");
		if (!match.Success)
		{
			return null;
		}
		return Unescape(match.Groups[1].Value);
	}

	public static List<string> All(string json, string name)
	{
		List<string> list = new List<string>();
		foreach (Match item in Regex.Matches(json, "\"" + Regex.Escape(name) + "\"\\s*:\\s*\"((?:[^\"\\\\]|\\\\.)*)\""))
		{
			list.Add(Unescape(item.Groups[1].Value));
		}
		return list;
	}

	public static string Unescape(string s)
	{
		if (s.IndexOf('\\') < 0)
		{
			return s;
		}
		StringBuilder stringBuilder = new StringBuilder(s.Length);
		for (int i = 0; i < s.Length; i++)
		{
			char c = s[i];
			if (c != '\\' || i + 1 >= s.Length)
			{
				stringBuilder.Append(c);
				continue;
			}
			char c2 = s[++i];
			switch (c2)
			{
			case 'n':
				stringBuilder.Append('\n');
				break;
			case 'r':
				stringBuilder.Append('\r');
				break;
			case 't':
				stringBuilder.Append('\t');
				break;
			case 'b':
				stringBuilder.Append('\b');
				break;
			case 'f':
				stringBuilder.Append('\f');
				break;
			case 'u':
			{
				if (i + 4 < s.Length && int.TryParse(s.Substring(i + 1, 4), NumberStyles.HexNumber, null, out var result))
				{
					stringBuilder.Append((char)result);
					i += 4;
				}
				break;
			}
			default:
				stringBuilder.Append(c2);
				break;
			}
		}
		return stringBuilder.ToString();
	}
}
