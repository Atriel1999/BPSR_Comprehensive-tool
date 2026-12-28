// Rimuru next-action planner (reference implementation, no game access).
// Input = the state read right now (any moment of a fight). Output = action ranking for the next cast.
// Method: for every legal first action, beam search over the next Horizon seconds, bucketed by time.
// Written in C# 5 syntax so it compiles both in the plugin project and with PowerShell Add-Type.
using System;
using System.Collections.Generic;

namespace RimuruPlan
{
    public enum Act { None = 0, Normal = 1, Dash = 2, Lance = 3, Clone = 4, Megiddo = 5, Veldora = 6, Wait = 7 }

    public class Window { public double From, To, Mult; public Window(double f, double t, double m) { From = f; To = t; Mult = m; } }

    // Everything that does not change while planning. All times are seconds from now.
    public class Setup
    {
        public double Haste = 0.408;          // attr 11930 / 10000
        public double AttackSpeed = 0.5976;   // attr 11720 / 10000, read after the transformation
        public double Mastery = 0.534;        // attr 11940 / 10000, without the Veldora active bonus
        public double MegiddoRefund = 0.5;    // 5 dupes 0.5, 0 dupes 0.25
        public bool HasVeldora = false;       // false when the second imagine is Natsu
        public double VeldoraCd = 80, VeldoraMastery = 0.20, VeldoraTime = 20;
        public double VeldoraCast = 0.5;   // Veldora cast time is a guess
        public double TinaLeft = 0, TinaSpeed = 2.0;   // speed = 1 + attr 11960 / 10000
        public double FightEnd = 1e9;                  // seconds until the boss dies, if known
        public List<Window> Damage = new List<Window>();   // party buffs: damage multiplier per window
        public List<Window> NoHit = new List<Window>();    // gimmicks: boss cannot be hit
        public double Horizon = 30; public int Width = 60;
        public bool AllowWait = true;                  // false when auto battle keeps swinging by itself
        public double Rate = 0;                        // average damage per second, filled by Prepare

        public double[] N = new double[3]; public double Tail, TDash, TLance, TClone, TMegiddo, ChargeTime;
        public void Prepare()
        {
            double s = 1 + AttackSpeed;
            // server cast times 12-26: hit1 -> hit2 0.43, hit2 -> hit3 0.437, hit3 -> hit1 0.939, but hit3 -> skill already at 0.675
            N[0] = 0.430 / s; N[1] = 0.437 / s; N[2] = 0.675 / s; Tail = 0.264 / s;
            TClone = 0.69 / s; TMegiddo = 1.365 / s;
            TDash = 1.156 / s; TLance = 0.71 + 5.78 / s; ChargeTime = 6 / (1 + 1.5 * Haste);
        }
    }

    public struct State
    {
        public double T, Dmg;
        public int Blue;             // charged cores 0..6
        public double Charge;        // dash charges with the fraction of the next one, 0..2
        public int Progress;         // blue cores spent by dashes, 0..8 (buff 2110193)
        public bool LanceReady;      // buff 2110189
        public int Combo;            // next normal hit: 0, 1, 2. Any skill resets it to 0
        public double TailLeft;      // after hit 3: extra wait before the next normal (skills skip it)
        public double ResonanceEnd;  // buff 2110190, absolute plan time
        public double CloneEnd;      // clone disappears at
        public double CloneCd, MegiddoCd, VeldoraCd;   // remaining cooldown work at normal speed
        public double VeldoraEnd;    // buff 2110201
    }

    public class Choice { public Act Action; public double Score, Loss; }

    public static class Planner
    {
        static double Overlap(double a, double b, double c, double d) { return Math.Max(0, Math.Min(b, d) - Math.Max(a, c)); }

        // cooldown work done between two moments (Tina makes it run faster)
        static double Work(Setup u, double a, double b) { return (b - a) + (u.TinaSpeed - 1) * Overlap(a, b, 0, u.TinaLeft); }

        static double Mult(Setup u, double a, double b)
        {
            double len = Math.Max(1e-6, b - a), hit = 1;
            foreach (Window w in u.NoHit) hit -= Overlap(a, b, w.From, w.To) / len;
            hit -= Overlap(a, b, u.FightEnd, 1e9) / len;
            if (hit <= 0) return 0;
            double m = 1;
            foreach (Window w in u.Damage) m *= 1 + (w.Mult - 1) * Overlap(a, b, w.From, w.To) / len;
            return m * hit;
        }

        static bool Away(Setup u, double t) { foreach (Window w in u.NoHit) if (t >= w.From && t < w.To) return true; return false; }

        // Waiting is only legal when something comes back within 0.4 s. Without this limit the planner keeps
        // postponing ("a bit later is better") on every decision and stands still forever.
        static double WaitTime(Setup u, ref State s)
        {
            if (Away(u, s.T)) return 0.2;
            double sp = s.T < u.TinaLeft ? u.TinaSpeed : 1, w = 9;
            if (s.Charge < 2 && s.Blue >= 2) w = Math.Min(w, (1 - (s.Charge - Math.Floor(s.Charge))) / (1 / u.ChargeTime + (sp - 1) / 6));
            if (s.CloneCd > 1e-6) w = Math.Min(w, s.CloneCd / sp);
            if (s.MegiddoCd > 1e-6 && s.Blue == 0) w = Math.Min(w, s.MegiddoCd / sp);
            if (u.HasVeldora && s.VeldoraCd > 1e-6) w = Math.Min(w, s.VeldoraCd / sp);
            foreach (Window x in u.Damage) if (x.From > s.T) w = Math.Min(w, x.From - s.T);
            return w <= 0.4 ? w + 0.001 : 0;
        }

        public static bool Can(Setup u, ref State s, Act a)
        {
            if (a != Act.Wait && Away(u, s.T)) return false;   // boss is gone: hold everything
            switch (a)
            {
                case Act.Normal: return true;
                case Act.Dash: return s.Charge >= 0.9999 && s.Blue >= 2;
                case Act.Lance: return s.LanceReady && s.Blue >= 4;
                case Act.Clone: return s.CloneCd <= 1e-6;
                case Act.Megiddo: return s.MegiddoCd <= 1e-6 && s.Blue < 6;
                case Act.Veldora: return u.HasVeldora && s.VeldoraCd <= 1e-6;
                case Act.Wait: return u.AllowWait && WaitTime(u, ref s) > 0;
            }
            return false;
        }

        public static double Length(Setup u, ref State s, Act a)
        {
            switch (a)
            {
                case Act.Normal: return u.N[s.Combo] + s.TailLeft;
                case Act.Dash: return u.TDash;
                case Act.Lance: return u.TLance;
                case Act.Clone: return u.TClone;
                case Act.Megiddo: return u.TMegiddo;
                case Act.Veldora: return u.VeldoraCast;
            }
            return WaitTime(u, ref s);
        }

        public static void Step(Setup u, ref State s, Act a)
        {
            double d = Length(u, ref s, a), t0 = s.T, t1 = s.T + d;
            double mastery = u.Mastery + (u.HasVeldora ? u.VeldoraMastery * Overlap(t0, t1, 0, s.VeldoraEnd) / d : 0);
            double ele = 1 + 1.85 * mastery, m = (a == Act.Clone || a == Act.Veldora || a == Act.Wait) ? 0 : Mult(u, t0, t1);
            bool clone = t0 < s.CloneEnd;
            s.TailLeft = a == Act.Wait ? Math.Max(0, s.TailLeft - d) : 0;
            switch (a)
            {
                case Act.Normal:
                    double b = s.Combo == 0 ? 1120 : s.Combo == 1 ? 1344 : 2016;
                    if (clone) b += s.Combo == 0 ? 375 : s.Combo == 1 ? 450 : 675;
                    s.Dmg += b * m;
                    if (s.Combo == 2)
                    {
                        int add = 2; if (t0 < s.ResonanceEnd) { add = 4; s.ResonanceEnd = -1; }
                        s.Blue = Math.Min(6, s.Blue + add); s.Combo = 0; s.TailLeft = u.Tail;
                    }
                    else s.Combo++;
                    break;
                case Act.Dash:
                    s.Dmg += 10640 * (clone ? 2 : 1) * ele * m;
                    s.Blue -= 2; s.Charge -= 1; s.Combo = 0;
                    if (t0 < s.ResonanceEnd) { s.Charge = Math.Min(2, s.Charge + 1); s.ResonanceEnd = -1; }
                    s.Progress += 2;       // also counts while Lance is held (game 12-27): the 4th dash then only refreshes it
                    if (s.Progress >= 8) { s.LanceReady = true; s.Progress = 0; }
                    break;
                case Act.Lance:
                    s.Dmg += 3640 * (17 + 11 * Overlap(t0, t1, 0, s.CloneEnd) / d) * ele * m;
                    s.Blue -= 4; s.LanceReady = false; s.Combo = 0;
                    break;
                case Act.Clone: s.CloneEnd = t0 + 16; s.ResonanceEnd = t0 + 12; s.CloneCd = 30; s.Combo = 0; break;
                case Act.Megiddo:
                    s.Dmg += 32 * 2519.9 * 0.814 * m;      // 32 hits measured, 19% below the table value
                    s.MegiddoCd = s.Blue == 0 ? 60 * (1 - u.MegiddoRefund) : 60; s.Blue = 6; s.Combo = 0; break;
                case Act.Veldora: s.VeldoraEnd = t0 + u.VeldoraTime; s.VeldoraCd = u.VeldoraCd; break;
            }
            double w = Work(u, t0, t1);
            s.Charge = Math.Min(2, s.Charge + (t1 - t0) / u.ChargeTime + (w - (t1 - t0)) / 6);   // haste and Tina add up, they do not multiply (game 12-27: 0.388/s)
            s.CloneCd = Math.Max(0, s.CloneCd - w); s.MegiddoCd = Math.Max(0, s.MegiddoCd - w); s.VeldoraCd = Math.Max(0, s.VeldoraCd - w);
            s.T = t1;
        }

        // Value of what is left in hand, in seconds of average damage. Only guides pruning and the end of the horizon.
        static double Left(Setup u, ref State s)
        {
            if (u.FightEnd <= u.Horizon) return 0;
            double v = 0.50 * s.Blue + 0.35 * s.Charge + 0.22 * s.Progress + 0.12 * s.Combo;
            if (s.LanceReady) v += 1.8;
            if (s.T < s.ResonanceEnd) v += 0.8;
            v += 0.35 * Math.Max(0, s.CloneEnd - s.T);
            v -= 0.20 * s.CloneCd + 0.10 * s.MegiddoCd;
            if (u.HasVeldora) v += 0.17 * Math.Max(0, s.VeldoraEnd - s.T) - 0.04 * s.VeldoraCd;
            return v * u.Rate;
        }
        static double Score(Setup u, ref State s) { return s.Dmg - u.Rate * s.T + Left(u, ref s); }

        struct Node { public State S; public double Score; }
        const double Bucket = 0.2;
        static readonly Act[] All = { Act.Normal, Act.Dash, Act.Lance, Act.Clone, Act.Megiddo, Act.Veldora, Act.Wait };

        static long Key(ref State s)
        {
            long k = s.Blue; k = k * 11 + (long)(s.Charge * 5); k = k * 9 + s.Progress; k = k * 2 + (s.LanceReady ? 1 : 0); k = k * 3 + s.Combo;
            k = k * 2 + (s.T < s.ResonanceEnd ? 1 : 0); k = k * 32 + (long)Math.Max(0, s.CloneEnd - s.T); k = k * 32 + (long)(s.MegiddoCd / 2);
            return k * 32 + (long)Math.Max(0, Math.Min(31, s.VeldoraEnd - s.T));
        }

        static double Search(Setup u, State start)
        {
            int n = (int)(u.Horizon / Bucket) + 1;
            Dictionary<long, Node>[] q = new Dictionary<long, Node>[n];
            double best = double.NegativeInfinity;
            Push(u, q, ref start, n, ref best);
            List<Node> list = new List<Node>();
            for (int i = 0; i < n; i++)
            {
                if (q[i] == null) continue;
                list.Clear(); list.AddRange(q[i].Values); q[i] = null;
                list.Sort(delegate(Node x, Node y) { return y.Score.CompareTo(x.Score); });
                int c = Math.Min(u.Width, list.Count);
                for (int j = 0; j < c; j++)
                    foreach (Act a in All)
                    {
                        State s = list[j].S;
                        if (!Can(u, ref s, a)) continue;
                        Step(u, ref s, a);
                        Push(u, q, ref s, n, ref best);
                    }
            }
            return best;
        }
        static void Push(Setup u, Dictionary<long, Node>[] q, ref State s, int n, ref double best)
        {
            Node x; x.S = s; x.Score = Score(u, ref s);
            int i = (int)(s.T / Bucket);
            if (i >= n || s.T >= u.Horizon) { if (x.Score > best) best = x.Score; return; }
            if (q[i] == null) q[i] = new Dictionary<long, Node>();
            long k = Key(ref s); Node old;
            if (!q[i].TryGetValue(k, out old) || old.Score < x.Score) q[i][k] = x;
        }

        // Ranking of every action that can be cast from this state. [0] = use this, [1] = fallback if it does not come out.
        public static List<Choice> Decide(Setup u, State s)
        {
            u.Prepare(); if (u.Rate <= 0) u.Rate = AverageRate(u);
            s.T = 0; s.Dmg = 0;
            List<Choice> r = new List<Choice>();
            foreach (Act a in All)
            {
                if (!Can(u, ref s, a)) continue;
                State x = s; Step(u, ref x, a);
                Choice c = new Choice(); c.Action = a; c.Score = Search(u, x); r.Add(c);
            }
            r.Sort(delegate(Choice x, Choice y) { return y.Score.CompareTo(x.Score); });
            // ties: never stand still when an attack is just as good
            if (r[0].Action == Act.Wait)
                for (int i = 1; i < r.Count; i++)
                    if (r[0].Score - r[i].Score < 0.03 * u.Rate) { Choice c = r[i]; r.RemoveAt(i); r.Insert(0, c); break; }
            foreach (Choice c in r) c.Loss = (r[0].Score - c.Score) / u.Rate;   // in seconds of average damage
            return r;
        }

        // Fixed priority list, used as the baseline and to estimate Rate.
        public static Act Greedy(Setup u, ref State s)
        {
            if (Can(u, ref s, Act.Veldora)) return Act.Veldora;
            if (Can(u, ref s, Act.Clone)) return Act.Clone;
            if (s.Blue == 0 && Can(u, ref s, Act.Megiddo)) return Act.Megiddo;
            if (Can(u, ref s, Act.Lance)) return Act.Lance;
            if (Can(u, ref s, Act.Dash)) return Act.Dash;
            return Act.Normal;
        }
        public static State Fresh() { State s = new State(); s.Blue = 6; s.Charge = 2; s.ResonanceEnd = -1; s.CloneEnd = -1; s.VeldoraEnd = -1; return s; }
        static double AverageRate(Setup u)
        {
            Setup v = new Setup(); v.Haste = u.Haste; v.AttackSpeed = u.AttackSpeed; v.Mastery = u.Mastery; v.MegiddoRefund = u.MegiddoRefund; v.HasVeldora = u.HasVeldora; v.Prepare();
            State s = Fresh(); while (s.T < 300) Step(v, ref s, Greedy(v, ref s));
            return s.Dmg / s.T;
        }
    }
}
