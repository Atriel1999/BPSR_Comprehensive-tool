using System;
using System.Collections.Generic;
using Panda.ZGame;
using Stellar.Abstractions.Domain;
using Stellar.Abstractions.Domain.GameData;
using Stellar.Abstractions.Services;
using ZUtil;

namespace Stellar.EliteTarget;

/// <summary>
/// My own two imagines (skill slots 7 and 8) and their cooldowns for the buff tracker. While I am transformed (Rimuru, Natsu, ...) the
/// game puts "leave the form" in one slot and empties the other (game log 12-28: 3896/3913 -> 3897/0), so the pair seen before is kept.
/// Cooldown = the game's own cooldown record (ZBattleUtils.TryGetCDData), which still answers while transformed and already includes
/// cooldown speed ups and resets; no record = ready. Its Progress runs over all charges together. Read only, no server calls.
/// </summary>
internal sealed class SelfImagine
{
	internal struct Cd
	{
		public bool Known;

		public ImagineInfo Info;

		public int Ready;

		public int Max;

		// time to the next charge and the length of one charge, ms (0 = nothing running)
		public long Left;

		public long Total;
	}

	// "leave the form" skills: they sit in an imagine slot but are no imagine
	private static readonly HashSet<int> LeaveForm = new HashSet<int> { 3897, 3984, 3985 };

	private readonly IPluginServices _s;

	private readonly int[] _skill = new int[2];

	private readonly Dictionary<int, int> _oneCharge = new Dictionary<int, int>();

	private long _nextSlots;

	private bool _warned;

	public readonly Cd[] Now = new Cd[2];

	public SelfImagine(IPluginServices s)
	{
		_s = s;
	}

	public void Tick(long now)
	{
		try
		{
			if (now >= _nextSlots)
			{
				_nextSlots = now + 500;
				ReadSlots();
				ReadLengths();
			}
			for (int k = 0; k < 2; k++)
			{
				Now[k] = Read(_skill[k]);
			}
		}
		catch (Exception ex)
		{
			if (!_warned)
			{
				_warned = true;
				_s.Log.Warning("[종합툴] 내 이매진 쿨 읽기 실패: " + ex.Message);
			}
		}
	}

	private static int Base(int id)
	{
		return (id > 99999) ? (id / 100) : id;
	}

	/// <summary>
	/// Skill in a slot. ZBattleUtils.GetSkillIdBySlot answers 0 for the imagine slots (Rimuru logs 12-28: all 71 presses raw=0 while the
	/// slot data had 3896 / 3897 / 3969), so the slot data is asked as well.
	/// </summary>
	private static int SkillAt(ZEntity me, int slot)
	{
		int id = ZBattleUtils.GetSkillIdBySlot(me, slot);
		SkillControlDataMgr? mgr = (id > 0) ? null : ZSingleton<SkillControlDataMgr>.Instance;
		if (mgr != null)
		{
			id = (mgr.TryGetSkillDataBySlotId(slot, out var data) && data != null) ? data.SkillId : 0;
			if (id <= 0)
			{
				id = Math.Max(0, mgr.TryGetSkillIdBySlotId(slot));
			}
		}
		return Base(id);
	}

	private void ReadSlots()
	{
		ZEntity? me = ZSingleton<ZEntityMgr>.Instance?.MainEntity;
		if (me == null)
		{
			return;
		}
		int a = SkillAt(me, 7);
		int b = SkillAt(me, 8);
		if (Keep(_skill[0], _skill[1], a, b, (int id) => _s.ResonanceData.GetImagineForSkill(id).HasValue))
		{
			return;
		}
		_skill[0] = a;
		_skill[1] = b;
	}

	/// <summary>True when the slots just read must not replace the remembered pair (transformed, loading, or a slot briefly empty).</summary>
	internal static bool Keep(int oldA, int oldB, int a, int b, Func<int, bool> isImagine)
	{
		if (a <= 0 && b <= 0)
		{
			return true;
		}
		foreach (int id in new int[2] { a, b })
		{
			if (id > 0 && (LeaveForm.Contains(id) || !isImagine(id)))
			{
				return true;
			}
		}
		return (a <= 0 && oldA > 0) || (b <= 0 && oldB > 0);
	}

	/// <summary>Real length of one charge from the server's cooldown list (breakthrough cuts included).</summary>
	private void ReadLengths()
	{
		IReadOnlyList<SkillCooldown> list = _s.CombatSnapshot.LocalCooldowns;
		if (list == null)
		{
			return;
		}
		foreach (SkillCooldown c in list)
		{
			int id = Base(c.SkillId);
			if (c.DurationMs > 1000 && (id == _skill[0] || id == _skill[1]))
			{
				_oneCharge[id] = c.DurationMs;
			}
		}
	}

	private Cd Read(int skill)
	{
		Cd r = default(Cd);
		if (skill <= 0)
		{
			return r;
		}
		ImagineInfo? img = _s.ResonanceData.GetImagineForSkill(skill);
		if (!img.HasValue)
		{
			return r;
		}
		r.Known = true;
		r.Info = img.Value;
		r.Max = Math.Max(1, img.Value.ChargeCount);
		r.Ready = r.Max;
		if (!ZBattleUtils.TryGetCDData(skill + "_skill_cd_key", out CDData d) || d == null)
		{
			return r;
		}
		r.Max = Math.Max(1, d.CdMaxLayer);
		double one = _oneCharge.TryGetValue(skill, out int ms) ? ms : ((r.Max > 1) ? img.Value.RechargeMs : (d.CdOriginLen * 1000.0));
		(r.Ready, r.Left) = Split(d.Progress, d.CdCurLayer, r.Max, one);
		r.Total = (r.Left > 0) ? (long)one : 0L;
		return r;
	}

	/// <summary>Charges ready and ms to the next one, from the progress over all charges (0.75 of 2 = one ready, half of the next).</summary>
	internal static (int ready, long left) Split(double progress, int cur, int max, double oneMs)
	{
		if (max <= 1)
		{
			long one = (long)((1.0 - Math.Clamp(progress, 0.0, 1.0)) * oneMs);
			return (one > 0) ? (0, one) : (1, 0L);
		}
		cur = Math.Clamp(cur, 0, max);
		if (cur >= max)
		{
			return (max, 0L);
		}
		double part = Math.Clamp(progress * max - cur, 0.0, 1.0);
		return (cur, Math.Max(1L, (long)((1.0 - part) * oneMs)));
	}
}
