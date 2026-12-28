using System.Collections.Generic;

namespace PassionTrace;

internal sealed class Rule
{
	public bool On { get; set; }

	public bool All { get; set; }

	public bool Also { get; set; }

	public bool KeepOnCooldown { get; set; }

	public bool Once { get; set; }

	public int Target { get; set; }

	public List<Condition> Items { get; set; } = new List<Condition>();

}
