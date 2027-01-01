using System.Collections.Generic;
using System.Linq;
using System.Text.Json.Serialization;

namespace PassionTrace;

internal sealed class Settings
{
	public string? PresetId { get; set; }

	public bool Auto { get; set; }

	public bool Repeat { get; set; }

	public bool BattleRules { get; set; }

	// Rimuru mode; a switch, not part of a preset
	public bool Rimuru { get; set; }

	// Rimuru mode leaves the transformation to cast Igoreus and transforms again
	public bool RimuruIgoreus { get; set; } = true;

	// Class modes from files (auto_modes): ids of those that are on, switches as "id.key", and the one shown in the panel
	public List<string> Modes { get; set; } = new List<string>();
	public Dictionary<string, bool> ModeSwitches { get; set; } = new Dictionary<string, bool>();
	public string? ShownMode { get; set; }

	// Skyward mode before it was a file (3.9.1.2 to 3.9.1.5); only read
	[JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] public bool? Nanmu { get; set; }
	[JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] public bool? NanmuNoFollowUp { get; set; }
	[JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] public bool? NanmuAir { get; set; }
	[JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] public bool? NanmuAirEdge { get; set; }

	public void MoveOldModes()
	{
		Modes ??= new List<string>();
		ModeSwitches ??= new Dictionary<string, bool>();
		if (Nanmu == true && !Modes.Contains("nanmu")) { Modes.Add("nanmu"); ShownMode ??= "nanmu"; }
		if (NanmuNoFollowUp is bool a) ModeSwitches.TryAdd("nanmu.follow", a);
		if (NanmuAir is bool b) ModeSwitches.TryAdd("nanmu.air", b);
		if (NanmuAirEdge is bool c) ModeSwitches.TryAdd("nanmu.airedge", c);
		Nanmu = NanmuNoFollowUp = NanmuAir = NanmuAirEdge = null;
	}

	public int Ms { get; set; } = 40;


	public int Mask { get; set; } = 62;


	public int[] Slots { get; set; } = new int[6] { 1, 2, 3, 4, 5, 9 };


	public Rule[] Rules { get; set; } = (from k in Enumerable.Range(0, 6)
		select new Rule
		{
			Target = k
		}).ToArray();


	public List<Rule>[] Extra { get; set; } = (from _ in Enumerable.Range(0, 6)
		select new List<Rule>()).ToArray();


	public bool[] GroupOn { get; set; } = Enumerable.Repeat(element: true, 6).ToArray();


	public bool Valid()
	{
		int ms = Ms;
		if (ms >= 25 && ms <= 100 && Ms % 5 == 0 && Mask >= 0 && Mask < 64 && (Mask & 1) == 0 && Slots.Length == 6 && Slots.All((int x) => x >= 0 && x <= 20) && Slots.Distinct().Count() == 6 && GroupOn.Length == 6 && Extra.Length == 6 && Extra.All((List<Rule> list) => list.Count <= 9) && Rules.Length == 6)
		{
			return Rules.Concat(Extra.SelectMany((List<Rule> x) => x)).All(delegate(Rule r)
			{
				int target = r.Target;
				return target >= 0 && target <= 6 && r.Items.Count <= 32 && r.Items.All(delegate(Condition c)
				{
					if (c.Kind == 4)
					{
						goto IL_00f9;
					}
					int kind = c.Kind;
					if ((kind == 8 || kind == 9) && !c.BuffSource && c.Resource == ((c.Kind == 8) ? 14011 : 14001))
					{
						kind = c.Id;
						if (kind >= 0 && kind <= 21474836)
						{
							kind = c.Op;
							if (kind >= 0 && kind <= 3)
							{
								goto IL_00f9;
							}
						}
					}
					kind = c.Kind;
					if (((kind >= 5 && kind <= 7) || kind == 10) && c.Resource > 0)
					{
						kind = c.Id;
						if (kind >= 0 && kind <= 300)
						{
							kind = c.Op;
							if (kind >= 0 && kind <= 3)
							{
								goto IL_00f9;
							}
						}
					}
					bool num;
					if (c.Kind != 3)
					{
						kind = c.Kind;
						if (kind >= 0 && kind <= 2)
						{
							num = c.Id > 0;
							goto IL_00f7;
						}
					}
					else
					{
						kind = c.Id;
						if (kind >= 0 && kind <= 300)
						{
							kind = c.Op;
							if (kind >= 0 && kind <= 3)
							{
								num = c.Resource >= -1;
								goto IL_00f7;
							}
						}
					}
					goto IL_0133;
					IL_0133:
					return false;
					IL_00f9:
					if (c.Kind == 1)
					{
						kind = c.Below;
						if (kind < 1 || kind > 999)
						{
							goto IL_0133;
						}
					}
					if (c.Min >= 1)
					{
						kind = c.Slot;
						if (kind >= 0)
						{
							return kind <= 6;
						}
						return false;
					}
					goto IL_0133;
					IL_00f7:
					if (num)
					{
						goto IL_00f9;
					}
					goto IL_0133;
				});
			});
		}
		return false;
	}
}
