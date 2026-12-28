using System;

namespace PassionTrace;

internal sealed class Burst
{
	public const int First = 133;

	public const int Last = 500;

	public const int Interval = 50;

	public const int LastStep = 7;

	private double lastKey = -10000.0;

	private double prevKey = -10000.0;

	private double blockedUntil = -1.0;

	private int step;

	public int Id { get; private set; }

	public double Start { get; private set; }

	public bool Estimated { get; private set; }

	public bool Pending { get; private set; }

	public void ForgetKeys()
	{
		lastKey = (prevKey = -10000.0);
	}

	public void Reset()
	{
		Pending = false;
		lastKey = (prevKey = -10000.0);
	}

	public void Press(double now)
	{
		prevKey = lastKey;
		lastKey = now;
		Pending = false;
	}

	public bool Arm(int id, double now)
	{
		if (id != 231330 && id != 233230)
		{
			return false;
		}
		if (now < blockedUntil || Pending)
		{
			Pending = false;
			return false;
		}
		blockedUntil = now + 750.0;
		Estimated = now - lastKey > 500.0;
		if (!Estimated && (now - lastKey < 50.0 || now - lastKey > 266.0 || now - prevKey <= 350.0))
		{
			return false;
		}
		Start = (Estimated ? (now - 133.0) : lastKey);
		Id = id;
		step = 0;
		Pending = true;
		return true;
	}

	public bool Due(double now)
	{
		if (!Pending)
		{
			return false;
		}
		double num = now - Start;
		if (num > 500.0)
		{
			Pending = false;
			return false;
		}
		if (num < (double)(133 + 50 * step))
		{
			return false;
		}
		int num2 = Math.Min(7, (int)((num - 133.0) / 50.0));
		step = num2 + 1;
		if (step > 7)
		{
			Pending = false;
		}
		return true;
	}
}
