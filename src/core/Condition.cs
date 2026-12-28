using System.Text.Json.Serialization;

namespace PassionTrace;

internal sealed class Condition
{
	public bool On { get; set; } = true;


	public bool BuffSource { get; set; }

	public int Resource { get; set; } = -1;


	public int Op { get; set; }

	public int Kind { get; set; }

	public int Id { get; set; }

	public int Min { get; set; } = 1;


	public int Below { get; set; } = 1;


	public int Slot { get; set; }

	[JsonPropertyName("To")]
	[JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
	public int LegacyTarget { get; set; }
}
