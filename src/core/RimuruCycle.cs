// Rimuru mode, Igoreus part. No game access: leave the transformation, cast Igoreus, transform again.
// The crit buff of Igoreus survives the transformation and it cannot be cast while transformed (game 12-28).
using System;

namespace PassionTrace;

internal sealed class RimuruCycle
{
	public const int Leave = 3897, Transform = 3896, Igoreus = 3969;

	// ms from the form being gone to the one press of Igoreus. In game: up to 500 never gave the buff (0 of 7),
	// 600 gave it 2 of 3 times, 700 29 of 30, 800 9 of 9.
	public double IgoreusDelay = 800.0;

	public enum Phase { Off, Leaving, Casting, Returning }

	public struct Sense
	{
		public double Now;           // ms
		public bool Form, Buff;      // transformed / Igoreus crit buff is up
		public int Skill;
		public double Charges;       // Igoreus charges with the fraction of the next one
		public double TransformLeft; // s
		public bool Clean;           // no Flame Pierce held or running, progress 0, clone gone
		public bool Soon;            // clean in a moment: start nothing else, leave right after
		public bool NoTarget;        // nothing to hit: hold Igoreus, but do not stay out of the form for long
		public bool Paused;          // moving: press nothing, the clock of the phase stands still
	}

	// Seconds until Igoreus has a charge again. Cooldowns run faster while Tina's buff is on; when she comes next is unknown.
	public static double ChargeIn(double charges, double rechargeSeconds, double fastLeft, double fastSpeed)
	{
		double work = Math.Max(0.0, 0.999 - charges) * rechargeSeconds;
		double fast = Math.Max(0.0, fastLeft) * Math.Max(1.0, fastSpeed);
		return work <= fast ? work / Math.Max(1.0, fastSpeed) : Math.Max(0.0, fastLeft) + work - fast;
	}

	public Action<string>? Log;

	// The same rules as a Lua script that can be changed while the game runs (rimuru_cycle.lua): takes the arguments, gives
	// "press;phase;waiting;cut;log" or null, then the rules below are used.
	public Func<string, string?>? Script;

	private bool scriptReset, scriptPressed;

	private double since, last, blockedUntil, nextPress, runningAt = -1.0;

	// The transformation started, was cut off and its cooldown runs: fight on with auto battle, transform again after it.
	public bool Cut { get; private set; }

	// Presses of the transformation before it started, for the log.
	public int Presses { get; private set; }

	// Igoreus is pressed exactly once per cycle, never again even if it seems not to have come out (user 12-29).
	private bool igoreusPressed;

	// Called when the press really went to the game; while its slot does not show Igoreus yet nothing was pressed.
	public void IgoreusPressed() => igoreusPressed = scriptPressed = true;

	public Phase Now { get; private set; }

	public bool Active => Now != Phase.Off;

	// About to leave; the caller must not press anything this frame.
	public bool Waiting { get; private set; }

	public void Reset()
	{
		Now = Phase.Off;
		runningAt = -1.0;
		Cut = false;
		scriptReset = true;
	}

	private void Go(Phase p, in Sense s, string why)
	{
		Log?.Invoke("CYCLE " + Now + " > " + p + " | " + why + (p == Phase.Casting ? " delay=" + (int)IgoreusDelay : ""));
		Now = p; since = s.Now; nextPress = 0.0;
		runningAt = -1.0; Cut = false; Presses = 0; igoreusPressed = false;
	}

	private string ScriptArgs(in Sense s)
	{
		static string B(bool b) => b ? "true" : "false";
		return string.Format(System.Globalization.CultureInfo.InvariantCulture,
			"now={0:0.######},form={1},buff={2},skill={3},charges={4:0.#########},tleft={5:0.#########},clean={6},soon={7},notarget={8},paused={9},delay={10:0},reset={11},pressed={12}",
			s.Now, B(s.Form), B(s.Buff), s.Skill, s.Charges, s.TransformLeft, B(s.Clean), B(s.Soon), B(s.NoTarget), B(s.Paused), IgoreusDelay, B(scriptReset), B(scriptPressed));
	}

	// Skill id to press this frame, 0 = nothing.
	public int Tick(in Sense s)
	{
		Waiting = false;
		if (Script != null)
		{
			string? r = Script(ScriptArgs(s));
			string[] p = r?.Split(';', 5) ?? Array.Empty<string>();
			if (p.Length == 5 && int.TryParse(p[0], out int press) && Enum.TryParse(p[1], out Phase phase) && Enum.IsDefined(phase))
			{
				scriptReset = scriptPressed = false;
				if (p[4] != "") foreach (string line in p[4].Split('\n')) Log?.Invoke(line);
				Now = phase; Waiting = p[2] == "1"; Cut = p[3] == "1";
				since = last = s.Now;
				return press;
			}
			// The script failed in the middle of a cycle: start clean with the rules below.
			Script = null;
			if (Active) { Reset(); return 0; }
		}
		// The form can come back while a movement key is held; waiting for the key would only be lost time.
		if (Now == Phase.Returning && s.Form) { Go(Phase.Off, s, "transformed after " + (int)(s.Now - since) + "ms"); return 0; }
		if (Cut)
		{
			last = s.Now;
			if (s.TransformLeft > 0.0) return 0;
			// Ready again: the clock for giving up starts here.
			Cut = false; since = s.Now; runningAt = -1.0; nextPress = 0.0; Presses = 0;
			Log?.Invoke("CYCLE transformation ready again");
		}
		if (s.Paused) { since += Active ? s.Now - last : 0.0; last = s.Now; return 0; }
		last = s.Now;
		double t = s.Now - since;
		switch (Now)
		{
		case Phase.Off:
			if (!s.Form || !s.Clean || s.Buff || s.Charges < 0.999 || s.TransformLeft > 0.0 || s.Now < blockedUntil) return 0;
			if (s.Soon) { Waiting = true; return 0; }
			Go(Phase.Leaving, s, "charges=" + s.Charges.ToString("0.00", System.Globalization.CultureInfo.InvariantCulture));
			break;
		case Phase.Leaving:
			if (!s.Form) Go(Phase.Casting, s, "left after " + (int)t + "ms");
			else if (t > 1500.0) { blockedUntil = s.Now + 5000.0; Go(Phase.Off, s, "could not leave"); return 0; }
			break;
		case Phase.Casting:
			if (s.Form) { Go(Phase.Off, s, "transformed by hand"); return 0; }
			// Only the buff leads on. Without it the player decides: transform by hand, or H to stop (user 12-29).
			if (s.Buff) Go(Phase.Returning, s, "buff after " + (int)t + "ms");
			break;
		case Phase.Returning:
			if (s.Skill == Transform)
			{
				if (runningAt < 0.0) Log?.Invoke("CYCLE transformation started, presses=" + Presses);
				runningAt = s.Now;
			}
			// The cast can be cut off and still use up its 20 s cooldown (raid 12-28). When it works, the form shows at most
			// 0.6 s after the skill id is gone.
			else if (runningAt >= 0.0 && s.Now - runningAt > 900.0 && s.TransformLeft > 1.0)
			{
				Cut = true;
				Log?.Invoke("CYCLE transformation cut off, fighting on until it is ready");
				return 0;
			}
			if (t > 25000.0) { blockedUntil = s.Now + 20000.0; Go(Phase.Off, s, "could not transform"); return 0; }
			break;
		}
		// Igoreus often gave no buff on 12-29, whether a longer wait helps is being tested.
		if (Now == Phase.Casting && (igoreusPressed || s.NoTarget || s.Now - since < IgoreusDelay)) return 0;
		// Leave and transform are pressed the way 3.9.0 did.
		if (s.Now < nextPress) return 0;
		nextPress = s.Now + 40.0;
		if (Now == Phase.Returning) Presses++;
		return Now == Phase.Leaving ? Leave : Now == Phase.Casting ? Igoreus : Now == Phase.Returning ? Transform : 0;
	}
}
