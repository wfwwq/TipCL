namespace TipCL.Models;

public sealed class BackupRow
{
	public string Name { get; set; } = "";

	public string Path { get; set; } = "";

	public string Size { get; set; } = "";

	public string Date { get; set; } = "";

	[System.Text.Json.Serialization.JsonPropertyName("kind_label")]
	public string KindLabel { get; set; } = "";
}
