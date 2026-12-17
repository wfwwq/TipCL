namespace TipCL.Models;

public sealed class LoaderVer
{
	public string Label { get; set; } = "";

	public string Id { get; set; } = "";

	[System.Text.Json.Serialization.JsonRequired]
	public bool Stable { get; set; }

	public bool Recommended { get; set; }

	public override string ToString()
	{
		return Label;
	}
}
