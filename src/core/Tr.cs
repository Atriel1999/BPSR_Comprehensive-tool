using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text.RegularExpressions;

namespace PassionTrace;

// Translates the auto helper texts at the moment they are drawn, so the input engine keeps its Korean state strings.
// Plain texts are keys of Lang.*.json. Texts with values in them are matched against Templates (also keys there).
internal static class Tr
{
	public static Func<string, string> Lookup = (string ko) => ko;   // Plugin.L
	public static Func<string> Language = () => "ko";

	private sealed record Template(string Key, Regex Re, bool Raw);

	private static Template Make(string key, bool raw = false)
	{
		string p = Regex.Escape(key).Replace("\\{", "{");
		string pattern = Regex.Replace(p, "~(\\d)~", "(?<a$1>\\d+)");
		pattern = Regex.Replace(pattern, "\\{(\\d)}", "(?<a$1>.+?)");
		pattern = Regex.Replace(pattern, "%(\\d)%", "(?<a$1>[^·]+)");
		return new Template(Regex.Replace(key, "[~%](\\d)[~%]", "{$1}"), new Regex("^" + pattern + "$", RegexOptions.CultureInvariant | RegexOptions.Singleline), raw);
	}

	// First match wins. ~n~ = digits only, %n% = no "·", {n} = anything. Raw = the value is a preset name typed by the user, never translated.
	private static readonly Template[] Templates = new Template[]
	{
		Make("{0} · 만들었어요", raw: true), Make("{0} · 삭제했어요", raw: true), Make("{0} · 추가했어요", raw: true), Make("한 번 더 누르면 {0} 삭제", raw: true),
		Make("작동 상태   {0}"), Make("최근 입력   {0}"),
		Make("프리셋은 ~0~개까지예요"), Make("공유 코드 복사됨 · ~0~자라 디스코드에는 파일로 보내세요"),
		Make("리무루 모드 오류 · {0}"), Make("반복 오류 · {0}"), Make("자동 종료 중지 · {0}"), Make("다음: {0}"),
		Make("~0~번 규칙 ~1~ → {2}"), Make("~0~번 → {1}"), Make("~0~번 요청"),
		Make("~0~번 키 · 규칙 ~1~ 활성화"), Make("~0~번 키 · 조건부 입력 활성화"), Make("~0~번"),
		Make("조건 목록   ~0~ / 32"), Make("0~~0~ 사이 정수를 입력하세요."), Make("슬롯 ~0~"),
		Make("현재 ~0~중첩 · {1}"), Make("{0} · 현재 ID ~1~"),
		Make("~0~. {1}"), Make("{0} 외 ~1~개 · {2}"), Make("{0} · 기존 {1} ~2~"),
		Make("버프 미보유  ~0~ · ~1~중첩 미만"), Make("버프 보유  ~0~  ·  ~1~중첩 이상"), Make("슬롯 스킬 ID 일치  ~0~"),
		Make("{0} 쿨타임 중"), Make("%0% 누르는 중"), Make("{0}개")
	};

	private static readonly Regex Compare = new Regex("^(.+?) ([≥≤><] -?\\d+)$", RegexOptions.CultureInvariant);
	private static readonly Dictionary<string, string> cache = new Dictionary<string, string>();
	private static readonly Dictionary<string[], string[]> lists = new Dictionary<string[], string[]>();
	private static string cacheLang = "";

	private static bool Korean()
	{
		string lang;
		try { lang = Language() ?? ""; } catch { lang = ""; }
		if (lang != cacheLang) { cache.Clear(); lists.Clear(); cacheLang = lang; }
		return lang == "ko" || lang.Length == 0;
	}

	public static string T(string ko)
	{
		if (string.IsNullOrEmpty(ko) || Korean()) return ko;
		if (cache.TryGetValue(ko, out string? hit)) return hit;
		string text;
		try { text = Translate(ko, 0); } catch { text = ko; }
		if (cache.Count > 600) cache.Clear();   // values change all the time (gauges, ids)
		return cache[ko] = text;
	}

	// The same array comes back while the language stays the same, so dropdowns do not see new options every frame.
	public static string[] List(string[] ko)
	{
		if (Korean()) return ko;
		if (lists.TryGetValue(ko, out string[]? hit)) return hit;
		if (lists.Count > 60) lists.Clear();
		return lists[ko] = ko.Select(T).ToArray();
	}

	private static bool HasHangul(string s) => s.Any((char c) => c >= '가' && c <= '힣');

	private static string Translate(string ko, int depth)
	{
		if (depth > 6 || !HasHangul(ko)) return ko;
		string text = Lookup(ko);
		if (text != ko && !string.IsNullOrEmpty(text)) return text;
		foreach (Template t in Templates)
		{
			Match m = t.Re.Match(ko);
			if (!m.Success) continue;
			string format = Lookup(t.Key);
			if (format == t.Key && HasHangul(format)) continue;
			object[] args = new object[3];
			for (int i = 0; i < 3; i++)
			{
				string v = m.Groups["a" + i].Value;
				args[i] = t.Raw ? v : Translate(v, depth + 1);
			}
			return string.Format(CultureInfo.InvariantCulture, format, args);
		}
		Match c = Compare.Match(ko);
		if (c.Success) return Translate(c.Groups[1].Value, depth + 1) + " " + c.Groups[2].Value;
		foreach (string sep in new string[] { " · ", ", " })
			if (ko.Contains(sep)) return string.Join(sep, ko.Split(sep).Select((string x) => Translate(x, depth + 1)));
		return ko;
	}
}
