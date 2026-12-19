using System.Text.Json.Serialization;

namespace TipCL.Models;

public sealed class ServerRow
{
	public string Name { get; set; } = "";

	public string Ip { get; set; } = "";

	public int Port { get; set; } = 25565;

	public string Description { get; set; } = "";

	[JsonPropertyName("bookmark_guard")]
	public bool BookmarkGuard { get; set; }
	internal object Expected => new { name = Name, ip = Ip, port = Port, description = Description };
}
