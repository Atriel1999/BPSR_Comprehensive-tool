namespace Stellar.EliteTarget;

internal readonly struct Mob
{
	public readonly long Uuid;

	public readonly int ConfigId;

	public readonly string Name;

	public readonly string Rank;

	public readonly long Hp;

	public readonly long MaxHp;

	public readonly float Distance;

	public readonly float X;

	public readonly float Y;

	public readonly float Z;

	public bool IsBoss => Rank == "보스";

	public bool IsElite => Rank == "엘리트";

	public Mob(long uuid, int configId, string name, string rank, long hp, long maxHp, float distance, float x, float y, float z)
	{
		Uuid = uuid;
		ConfigId = configId;
		Name = name;
		Rank = rank;
		Hp = hp;
		MaxHp = maxHp;
		Distance = distance;
		X = x;
		Y = y;
		Z = z;
	}
}
