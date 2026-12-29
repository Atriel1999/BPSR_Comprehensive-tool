// Rimuru mode, decision part. No game access: it gets what was read this frame and says which skill to press.
// Auto battle swings the normals; this class only decides when a skill goes between them.
using System;
using System.Collections.Generic;
using System.Globalization;
using RimuruPlan;

namespace PassionTrace;

internal sealed class RimuruBrain
{
	// Everything read from the game in one frame. Now is in milliseconds, the rest in seconds.
	public struct Sense
	{
		public double Now;
		public int Skill;            // skill the server says I am using, 0 = none
		public int Blue;
		public double Charge;        // dash charges with the fraction of the next one
		public int Progress;
		public bool Lance, Resonance;
		public bool Moving;          // I am holding a movement key: press nothing until it is let go

		// Igoreus is back within seconds: the transformation will be left and entered again, which refills the cores.
		public bool LeaveSoon;
		public double LeaveIn;       // s until Igoreus and the transformation are both ready; only read with LeaveSoon
		public double CloneLeft, MegiddoLeft, TinaLeft;
	}

	private const double PressEvery = 40.0, GiveUpAfter = 600.0, BlockFor = 1500.0, IdleAfter = 500.0;

	// Cooldowns go on through a new transformation and only the cores are refilled (game 12-28), so a clone, Megiddo or dash
	// started right before leaving is wasted. Held for at most this long: up to 1 s costs nothing in simulated fights, 2 s can.
	private const double HoldFor = 1.0, HoldMax = 1500.0;

	// A skill counts as finished this early, so the press is already waiting when the game accepts it.
	private const double Lead = 80.0;

	// Between two swings, finish the combo unless leaving it is worth more than this (seconds of average damage).
	internal static double ComboWorth = 0.6;

	internal static double CloneWorth = 99.0;

	public readonly Setup Stats = new Setup { AllowWait = false, Width = 30 };

	public Action<string>? Log;

	private int current;

	private double castAt = -1e9;

	private int blueAtCast, lastBlue = -1;

	// nudge: auto battle has stopped swinging, so one normal is pressed to fly back in; the plan goes on from there.
	private bool gained, moving, nudge, held;

	private bool decided;

	private double decidedAt, pressSince = -1.0, nextPress;

	private Act choice = Act.None;

	// Opening after a transformation (user 12-28): clone, dash x3, Megiddo at 0 cores, dash, Flame Pierce, no normals in
	// between unless a charge is missing. The planner takes over once Flame Pierce went out.
	private bool fresh = true, opening, lanceSpent;

	private int lastProgress;

	private double openedAt;

	public bool Opening => opening;

	private double cloneAt = -1e9, resonanceAt = -1.0, holdSince = -1.0;

	// The server can refuse a skill: it shows for about 0.1 s and no cooldown starts. Pressed on and on that only gave the
	// cut scene ten times and stopped the normals too (12-28, after a revive). Two in a row and the skill rests.
	private int refusedSkill, refusals;

	private readonly Dictionary<Act, double> blocked = new Dictionary<Act, double>();

	public Act Choice => decided ? choice : Act.None;

	public void Reset()
	{
		current = 0; castAt = cloneAt = -1e9; lastBlue = -1; resonanceAt = pressSince = holdSince = -1.0;
		fresh = true; opening = lanceSpent = false; lastProgress = 0;
		refusedSkill = refusals = 0;
		decided = gained = moving = nudge = held = false; choice = Act.None; nextPress = 0.0; blocked.Clear();
	}

	public static bool IsNormal(int id) => id >= 2701 && id <= 2703;

	public static int SkillOf(Act a) => a switch { Act.Normal => 2701, Act.Dash => 2704, Act.Clone => 2705, Act.Megiddo => 2706, Act.Lance => 2707, _ => 0 };

	private void CountRefusal(in Sense s)
	{
		if (current < 2704 || current > 2707) return;
		bool refused = s.Now - castAt < 300.0 && current switch
		{
			2705 => s.CloneLeft <= 0.0,
			2706 => s.MegiddoLeft <= 0.0,
			_ => s.Blue >= blueAtCast,
		};
		if (!refused) { if (refusedSkill == current) refusals = 0; return; }
		if (refusedSkill != current) { refusedSkill = current; refusals = 0; }
		if (++refusals < 2) return;
		refusals = 0;
		Act a = current switch { 2704 => Act.Dash, 2705 => Act.Clone, 2706 => Act.Megiddo, _ => Act.Lance };
		blocked[a] = s.Now + BlockFor;
		if (a == Act.Clone) cloneAt = -1e9; // it never came out
		Log?.Invoke("REFUSED twice, resting " + a);
	}

	private void Cast(in Sense s, int id)
	{
		CountRefusal(s);
		bool pressing = decided && !nudge && pressSince >= 0.0;
		Log?.Invoke($"CAST {id} after {Math.Min(99999, s.Now - castAt):0}ms blue={s.Blue}" + (pressing ? " pressed=" + choice : ""));
		current = id; castAt = s.Now; blueAtCast = s.Blue; gained = false;
		if (id == 2705) cloneAt = s.Now;
		if (id == 2707) lanceSpent = true;
		if (id == 2707 && opening) { opening = false; Log?.Invoke("OPENING done"); }
		// Auto battle can start its next swing just before our press gets through. Keep pressing: that swing has just begun.
		if (pressing && IsNormal(id) && s.Now - pressSince < 300.0) return;
		decided = false; pressSince = -1.0;
	}

	private bool Finished(in Sense s)
	{
		double t = s.Now - castAt;
		switch (current)
		{
		case 0: return true;
		case 2701: return t >= Stats.N[0] * 850.0;
		case 2702: return t >= Stats.N[1] * 850.0;
		// The third hit must have filled its cores first. At 6 cores there is nothing to see, so it goes by time.
		case 2703: return gained || (blueAtCast >= 6 && t >= Stats.N[2] * 900.0) || t >= Stats.N[2] * 1500.0;
		case 2704: return t >= Stats.TDash * 1000.0 - Lead;
		case 2705: return t >= Stats.TClone * 1000.0 - Lead;
		case 2706: return t >= Stats.TMegiddo * 1000.0 - Lead;
		case 2707: return t >= Stats.TLance * 1000.0 - Lead;
		default: return t >= 1500.0;
		}
	}

	private State Now(in Sense s, bool idle)
	{
		State p = Planner.Fresh();
		p.Blue = s.Blue; p.Charge = s.Charge; p.Progress = s.Progress; p.LanceReady = s.Lance;
		p.CloneCd = s.CloneLeft; p.MegiddoCd = s.MegiddoLeft;
		p.Combo = idle ? 0 : current == 2701 ? 1 : current == 2702 ? 2 : 0;
		if (!idle && current == 2703) p.TailLeft = Math.Max(0.0, Stats.N[2] + Stats.Tail - (s.Now - castAt) / 1000.0);
		// The clone lives 16 s. Its cast is only known if this mode saw it; otherwise the 30 s cooldown tells.
		double clone = 16.0 - (s.Now - cloneAt) / 1000.0;
		p.CloneEnd = clone > 0.0 ? clone : cloneAt < 0.0 && s.CloneLeft > 14.0 ? s.CloneLeft - 14.0 : -1.0;
		p.ResonanceEnd = s.Resonance ? Math.Max(0.1, 12.0 - (s.Now - resonanceAt) / 1000.0) : -1.0;
		return p;
	}

	private Act OpeningPick(in Sense s)
	{
		if (s.CloneLeft <= 0.0 && !Blocked(Act.Clone, s.Now)) return Act.Clone;
		if (s.Blue == 0 && s.MegiddoLeft <= 0.0 && !Blocked(Act.Megiddo, s.Now)) return Act.Megiddo;
		if (s.Lance && s.Blue >= 4 && !Blocked(Act.Lance, s.Now)) return Act.Lance;
		if (s.Charge >= 0.9999 && s.Blue >= 2 && !Blocked(Act.Dash, s.Now)) return Act.Dash;
		return Act.Normal;
	}

	// Clone and Flame Pierce are over: nothing is lost by leaving the transformation now.
	// The Flame Pierce buff stays about 0.8 s after its last hit (game 12-28), so right after that skill it does not count.
	// soon: Flame Pierce is in its last moment. The next skill must not be pressed already, or it starts a new progress.
	public bool Clean(in Sense s, out bool soon)
	{
		soon = false;
		if (opening || (s.Lance && !lanceSpent) || s.Progress != 0 || Now(s, idle: false).CloneEnd > 0.0) return false;
		double t = s.Now - castAt;
		if (current == 2707 && t >= Stats.TLance * 1000.0 - Lead - 50.0 && t < Stats.TLance * 1000.0) return soon = true;
		return current == 0 || IsNormal(current) || (current == 2707 && t >= Stats.TLance * 1000.0) || (current == 2706 && t >= Stats.TMegiddo * 1000.0);
	}

	// Leaving is possible within a second. Gives up after a while (I keep moving), or no skill would ever go out.
	private bool Hold(in Sense s)
	{
		bool near = s.LeaveSoon && s.LeaveIn <= HoldFor && !opening && s.Progress == 0 && !(s.Lance && !lanceSpent) && Now(s, idle: false).CloneEnd <= HoldFor;
		if (!near) { holdSince = -1.0; return false; }
		// The clock starts when the running skill is over: Flame Pierce alone takes 5 s and used it all up (game 12-28 22:00).
		if (current != 0 && !IsNormal(current) && !Finished(s)) { holdSince = -1.0; return true; }
		if (holdSince < 0.0) { holdSince = s.Now; Log?.Invoke("HOLD skills, leaving soon"); }
		return s.Now - holdSince < HoldMax;
	}

	private bool Blocked(Act a, double now) => blocked.TryGetValue(a, out double until) && now < until;

	private void Decide(in Sense s, bool idle, bool hold)
	{
		State p = Now(s, idle);
		Stats.TinaLeft = s.TinaLeft;
		Stats.Rate = 0.0;
		List<Choice> list = Planner.Decide(Stats, p);
		choice = Act.Normal;
		foreach (Choice c in list)
		{
			if (Blocked(c.Action, s.Now)) continue;
			// Auto battle is not swinging (after a dodge, out of reach). The first normal closes the gap by itself, so no
			// charge or core is spent on that (user 12-27).
			if (idle && c.Action != Act.Normal) continue;
			choice = c.Action;
			break;
		}
		// The clone goes out as soon as it is back. Waiting for Megiddo gained nothing in simulated fights, and the planner
		// kept putting it off swing by swing (12-27).
		if (!idle && !Blocked(Act.Clone, s.Now) && list.Exists((Choice c) => c.Action == Act.Clone && c.Loss <= CloneWorth)) choice = Act.Clone;
		if (!idle && p.Combo > 0 && choice != Act.Normal)
		{
			double stay = 1e9, leave = 0.0;
			foreach (Choice c in list) { if (c.Action == Act.Normal) stay = c.Loss; else if (c.Action == choice) leave = c.Loss; }
			if (stay - leave < ComboWorth) choice = Act.Normal;
		}
		// Cores left over are lost by leaving, so a held Flame Pierce goes out at 4 instead of filling up to 6 (user 12-28).
		// Nothing else changes: until Igoreus is really back the fight goes on as always.
		if (!idle && s.LeaveSoon && s.Lance && !lanceSpent && s.Blue >= 4 && !Blocked(Act.Lance, s.Now)) choice = Act.Lance;
		if (opening && !idle) choice = OpeningPick(s);
		if (hold) choice = Act.Normal;
		nudge = idle;
		decided = true; decidedAt = s.Now; pressSince = -1.0; nextPress = 0.0;
		if (Log != null)
		{
			string rank = "";
			foreach (Choice c in list) rank += " " + c.Action + "-" + c.Loss.ToString("0.00", CultureInfo.InvariantCulture);
			Log(string.Format(CultureInfo.InvariantCulture, (opening ? "OPENING" : s.LeaveSoon ? "PLAN SOON" : "PLAN") + " {0}{1} | blue={2} charge={3:0.00} prog={4} lance={5} combo={6} clone={7:0.0}/{8:0.0} meg={9:0.0} |{10}",
				choice, idle ? " idle" : "", p.Blue, p.Charge, p.Progress, p.LanceReady ? 1 : 0, p.Combo, Math.Max(0.0, p.CloneEnd), p.CloneCd, p.MegiddoCd, rank));
		}
	}

	// Skill to press this frame, or None.
	public Act Tick(in Sense s)
	{
		if (s.Resonance && resonanceAt < 0.0) resonanceAt = s.Now;
		if (!s.Resonance) resonanceAt = -1.0;
		if (s.Skill != current) Cast(s, s.Skill);
		// Two dashes in a row leave the skill id unchanged; the spent cores show the second one.
		else if (current == 2704 && lastBlue - s.Blue == 2 && s.Now - castAt > 300.0) Cast(s, 2704);
		if (current == 2703 && s.Blue > blueAtCast) gained = true;
		// Progress falling back means the dashes earned a new one.
		if (!s.Lance || s.Progress < lastProgress) lanceSpent = false;
		lastProgress = s.Progress;
		lastBlue = s.Blue;
		if (fresh)
		{
			fresh = false;
			opening = s.CloneLeft <= 0.0 && s.Blue == 6 && s.Progress == 0 && !s.Lance;
			openedAt = s.Now;
		}
		if (opening && s.Now - openedAt > 15000.0) { opening = false; Log?.Invoke("OPENING timeout"); }

		// Without Megiddo the fixed order cannot go on; the planner knows better how to refill the cores.
		if (opening && s.Blue == 0 && s.MegiddoLeft > 0.0 && current != 2706) { opening = false; Log?.Invoke("OPENING ends, no Megiddo"); }

		if (s.Moving)
		{
			if (!moving) Log?.Invoke("MOVE" + (decided && choice != Act.Normal ? " dropped " + choice : ""));
			moving = true;
			decided = false; pressSince = -1.0;
			return Act.None;
		}
		if (moving) Log?.Invoke("MOVE END");
		moving = false;
		if (decided && (choice != Act.Normal || nudge) && pressSince >= 0.0 && s.Now - pressSince > (opening ? 2500.0 : GiveUpAfter))
		{
			Log?.Invoke("GAVE UP " + choice);
			if (!nudge) blocked[choice] = s.Now + BlockFor;
			decided = false;
		}
		// A running normal is dropped for the opening, except a third hit that still has cores to give.
		bool cut = opening && IsNormal(current) && !(current == 2703 && !gained && s.Blue < 6) && OpeningPick(s) != Act.Normal;
		if (cut && decided && choice == Act.Normal && !nudge) decided = false;
		bool hold = Hold(s);
		// Decided before the hold began, or a normal chosen only because of a hold that is over.
		if (decided && !nudge && (hold ? choice != Act.Normal : held)) { decided = false; pressSince = -1.0; }
		held = hold;
		if (!decided)
		{
			if (!cut && !Finished(s)) return Act.None;
			Decide(s, idle: false, hold);
		}
		else if (choice == Act.Normal && !nudge && s.Now - decidedAt > IdleAfter) Decide(s, idle: true, hold);

		if ((choice == Act.Normal && !nudge) || s.Now < nextPress) return Act.None;
		State p = Now(s, idle: false);
		if (!Planner.Can(Stats, ref p, choice)) { decided = false; return Act.None; }
		if (pressSince < 0.0) pressSince = s.Now;
		nextPress = s.Now + PressEvery;
		return choice;
	}
}
