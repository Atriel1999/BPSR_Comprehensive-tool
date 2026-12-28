using System;
using System.Collections.Generic;

namespace PassionTrace;

// Ready-made preset for the Rimuru transformation. Every number was read in the game on 2026-12-27.
internal static class RimuruPreset
{
	public const string Name = "리무루";

	private const int Transformed = 2110188;

	private const int LanceReady = 2110189;

	// Grows by 2 per dash and turns into LanceReady at 8. A dash at 6 while LanceReady is still held loses all of it.
	private const int LanceProgress = 2110193;

	private const int Cores = 28011;

	private const int KindCores = 10;

	private const int AtLeast = 0;

	private const int AtMost = 1;

	private const int Dash = 1;

	private const int Clone = 2;

	private const int Lance = 3;

	private const int Megiddo = 6;

	private static Condition Has(int buff)
	{
		return new Condition { Kind = 0, Id = buff, Min = 1 };
	}

	private static Condition Below(int buff, int stacks)
	{
		return new Condition { Kind = 1, Id = buff, Below = stacks };
	}

	private static Condition Core(int op, int n)
	{
		return new Condition { Kind = KindCores, Resource = Cores, Op = op, Id = n };
	}

	private static Rule Use(int target, params Condition[] more)
	{
		Rule r = new Rule { On = true, All = true, Target = target };
		r.Items.Add(Has(Transformed));
		r.Items.AddRange(more);
		return r;
	}

	// All rules sit under key 1 on purpose: only rules of one key are checked in order,
	// rules of different keys would each send their own skill at the same time.
	public static PresetData Create()
	{
		PresetData d = PresetData.From(new Settings());
		d.Rules[1] = Use(Clone);
		d.Extra[1] = new List<Rule>
		{
			Use(Megiddo, Core(AtMost, 0)),
			Use(Lance, Has(LanceReady), Core(AtLeast, 4)),
			Use(Dash, Below(LanceReady, 1), Core(AtLeast, 2)),
			Use(Dash, Below(LanceProgress, 6), Core(AtLeast, 2))
		};
		return d;
	}
}
