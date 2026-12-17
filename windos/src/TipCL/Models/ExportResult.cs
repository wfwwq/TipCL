using System.Collections.Generic;

namespace TipCL.Models;

public sealed class ExportResult
{
	public List<string> Exported { get; set; } = new();
	public List<Failure> Failed { get; set; } = new();
	public string Dir { get; set; } = "";

	public sealed class Failure
	{
		public string Name { get; set; } = "";
		public string Error { get; set; } = "";
	}
}
