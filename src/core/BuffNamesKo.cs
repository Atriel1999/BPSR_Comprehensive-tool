using System.Collections.Generic;
using System.Text.RegularExpressions;

namespace Stellar.EliteTarget;

/// <summary>
/// Korean names for buffs that have only a Chinese developer name (NameDesign) in the game table: the G-grade factor buffs
/// (3050010–3060590, 173 rows in the 12-08 run.lua dump bt_psyicon_out.txt), e.g. 冰魔稳态G2-子BUFF → 프메안정 G2 (보조 버프).
/// Class short names are the user's (12-08); factor words follow the S4 glossary (bpsr_s4_glossary).
/// </summary>
internal static class BuffNamesKo
{
	private static readonly Dictionary<string, string> Prefix = new Dictionary<string, string>
	{
		["雷影"] = "스블",
		["青岚"] = "윈나",
		["冰魔"] = "프메",
		["神射"] = "아처",
		["神盾"] = "실나",
		["巨刃"] = "헤가",
		["森语"] = "실반",
		["灵魂"] = "기타",
		["赤焰"] = "트윈",
		["极性"] = "극성"
	};

	private static readonly Dictionary<string, string> Suffix = new Dictionary<string, string>
	{
		["子BUFF"] = "보조 버프",
		["计时器"] = "타이머",
		["叠层"] = "중첩",
		["盾"] = "보호막",
		["护盾"] = "보호막",
		["减伤"] = "피해 감소"
	};

	// (class or kind)(稳态)G(n)(-suffix)
	private static readonly Regex Grade = new Regex("^(雷影|青岚|冰魔|神射|神盾|巨刃|森语|灵魂|赤焰|通用|极性)?(稳态)?G(\\d+)\\s*-?\\s*(.*)$", RegexOptions.CultureInvariant);

	/// <summary>Korean name for a developer name, or null when there is none.</summary>
	public static string? Of(string design)
	{
		if (string.IsNullOrEmpty(design))
		{
			return null;
		}
		Match m = Grade.Match(design.Trim());
		if (!m.Success || (m.Groups[1].Length == 0 && m.Groups[2].Length == 0))
		{
			return null;
		}
		// short names the user asked for (12-08): class + 안정 written together ("프메안정 G2"); 稳态 alone and 通用稳态 are plain "안정"
		// 通用 (common) is left out: the user wants plain "안정" for it (12-08)
		string head = (m.Groups[1].Length > 0 && Prefix.TryGetValue(m.Groups[1].Value, out string? pre)) ? pre : "";
		if (m.Groups[2].Length > 0)
		{
			head += "안정";
		}
		string name = head + " G" + m.Groups[3].Value;
		string tail = m.Groups[4].Value.Trim();
		if (tail.Length > 0)
		{
			string key = tail.ToUpperInvariant();
			name += " (" + (Suffix.TryGetValue(key, out string? ko) ? ko : tail) + ")";
		}
		return name;
	}
}
