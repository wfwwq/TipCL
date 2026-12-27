using System;
using TipCL.Services;

namespace TipCL.Models;

public sealed class BackupRow
{
	public string Name { get; set; } = "";

	public string Path { get; set; } = "";

	public long Bytes { get; set; }

	public string Size => Fmt.Size(Bytes);

	public long Mtime { get; set; }

	public string Date => DateTimeOffset.FromUnixTimeSeconds(Mtime).LocalDateTime.ToString("g");
}
