using System.Collections.Generic;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace TipCL;

public sealed class UiPrefs
{
	public double SideWidth { get; set; } = 196.0;

	public bool Dark { get; set; }

	[JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
	[JsonConverter(typeof(OptionalPreference<bool?>))]
	public bool? SimpleLayout { get; set; }

	public bool Anim { get; set; } = true;

	public double AnimScale { get; set; } = 1.0;

	public Dictionary<string, bool> Expanded { get; set; } = new Dictionary<string, bool>();

	public string Notes { get; set; } = "";

	public string LastUser { get; set; } = "";

	public bool SideFrost { get; set; } = true;

	public int SideFrostRadius { get; set; } = 30;

	public string CatalogInstance { get; set; } = "";

	public Dictionary<string, List<string>> VmFavorites { get; set; } = new Dictionary<string, List<string>>();

	/// <summary>布局编辑:「自动靠拢」(网格压紧上浮 / 左右互换 / 画布磁性吸附)。缺省开 = 与旧版行为一致。</summary>
	public bool LayoutAutoPack { get; set; } = true;

	/// <summary>启动页 v3 组件区(LaunchZone.ToJson);空 = 还没在编辑器里提交过,从旧版启动页区块读时推导。</summary>
	public string LaunchZone { get; set; } = "";

	// A malformed card list must not invalidate theme, favorites or the editor profile.
	[JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
	[JsonConverter(typeof(OptionalPreference<List<string>>))]
	public List<string>? HomeCards { get; set; }

	// null inherits any explicit prior card choices; [] resets only compact mode.
	[JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
	[JsonConverter(typeof(OptionalPreference<List<string>>))]
	public List<string>? CompactHomeCards { get; set; }

	public IEnumerable<string> GetHomeCards() => GetHomeCards(false);

	public IEnumerable<string> GetHomeCards(bool compact) =>
		(compact ? CompactHomeCards : null) ?? HomeCards ?? (IEnumerable<string>)System.Array.Empty<string>();

	public void SetHomeCards(List<string> ids) => SetHomeCards(ids, false);

	public void SetHomeCards(List<string> ids, bool compact)
	{
		if (compact) CompactHomeCards = new List<string>(ids);
		else HomeCards = ids.Count == 0 ? null : new List<string>(ids);
	}
}

// Keep plain CLR types on the wire, even when a net8 utility reads this net48
// client. Consume a malformed optional value in isolation, not the whole file.
internal sealed class OptionalPreference<T> : JsonConverter<T>
{
	public override T? Read(ref Utf8JsonReader reader, System.Type type, JsonSerializerOptions options)
	{
		using var data = JsonDocument.ParseValue(ref reader);
		try { return data.RootElement.Deserialize<T>(options); }
		catch (JsonException) { return default; }
	}

	public override void Write(Utf8JsonWriter writer, T value, JsonSerializerOptions options)
		=> JsonSerializer.Serialize(writer, value, options);
}
