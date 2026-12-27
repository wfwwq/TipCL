using System.Collections.Generic;

namespace TipCL.Models;

public sealed class ExportResult
{
	public List<string> Exported { get; set; } = new List<string>();

	public List<ExportFailure> Failed { get; set; } = new List<ExportFailure>();

	public string Dir { get; set; } = "";
}

public sealed class ExportFailure
{
	public string Name { get; set; } = "";
	public string Error { get; set; } = "";
}
