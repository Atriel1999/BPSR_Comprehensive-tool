// Rimuru mode, Igoreus part. No game access: leave the transformation, cast Igoreus, transform again.
// The crit buff of Igoreus survives the transformation and it cannot be cast while transformed (game 12-28).
using System;

namespace PassionTrace;

internal sealed class RimuruCycle
{
	public const int Leave = 3897, Transform = 3896, Igoreus = 3969;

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

	private double since, last, blockedUntil, castAt, nextPress;

	public Phase Now { get; private set; }

	public bool Active => Now != Phase.Off;

	// About to leave; the caller must not press anything this frame.
	public bool Waiting { get; private set; }

	public void Reset()
	{
		Now = Phase.Off;
		castAt = -1.0;
	}

	private void Go(Phase p, in Sense s, string why)
	{
		Log?.Invoke("CYCLE " + Now + " > " + p + " | " + why);
		Now = p; since = s.Now; nextPress = 0.0;
		if (p == Phase.Leaving) castAt = -1.0;
	}

	// Skill id to press this frame, 0 = nothing.
	public int Tick(in Sense s)
	{
		Waiting = false;
		// The form can come back while a movement key is held; waiting for the key would only be lost time.
		if (Now == Phase.Returning && s.Form) { Go(Phase.Off, s, "transformed after " + (int)(s.Now - since) + "ms"); return 0; }
		if (s.Paused) { since += Active ? s.Now - last : 0.0; if (castAt >= 0.0) castAt += s.Now - last; last = s.Now; return 0; }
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
			if (castAt < 0.0 && s.Skill == Igoreus) castAt = s.Now;
			if (s.Buff) Go(Phase.Returning, s, "buff after " + (int)t + "ms");
			else if (castAt < 0.0 && s.NoTarget)
			{
				if (t > 3000.0) Go(Phase.Returning, s, "no target");
				else return 0;
			}
			else if (castAt >= 0.0 ? s.Now - castAt > 1500.0 : t > 2000.0 || s.Charges < 0.999)
			{
				// Never stay out of the form because of Igoreus.
				blockedUntil = s.Now + 20000.0;
				Go(Phase.Returning, s, castAt >= 0.0 ? "no buff seen" : "Igoreus did not come out");
			}
			break;
		case Phase.Returning:
			// The cast can be cut off and still use up its 20 s cooldown (raid 12-28), so keep trying until that is over.
			if (t > 25000.0) { blockedUntil = s.Now + 20000.0; Go(Phase.Off, s, "could not transform"); return 0; }
			break;
		}
		if (s.Now < nextPress) return 0;
		nextPress = s.Now + 40.0;
		return Now == Phase.Leaving ? Leave : Now == Phase.Casting ? (castAt >= 0.0 || s.NoTarget ? 0 : Igoreus) : Now == Phase.Returning ? Transform : 0;
	}
}
