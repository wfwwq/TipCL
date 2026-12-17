namespace TipCL.Models;

public sealed class GlobalModRow
{
	public string Filename { get; set; } = "";

	public bool Enabled { get; set; }

	public long Bytes { get; set; }
}
