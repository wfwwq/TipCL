namespace TipCL.Models;

/// <summary>R36-F5:应用数据概览(app_data_info)。Count/Bytes = 可清理的缓存+日志+临时文件。</summary>
public sealed class AppDataInfo
{
	public string Root { get; set; } = "";

	public string InstancesDir { get; set; } = "";

	public string CacheDir { get; set; } = "";

	public int Count { get; set; }

	public long Bytes { get; set; }
}
