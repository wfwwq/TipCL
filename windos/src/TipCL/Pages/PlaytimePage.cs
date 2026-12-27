using System;
using System.Globalization;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using TipCL.Models;
using TipCL.Services;

namespace TipCL.Pages;

public sealed class PlaytimePage : PageBase
{
	private readonly SPanel _list = Ui.V(10.0);

	private readonly TextBlock _total = new TextBlock
	{
		FontSize = 34.0,
		FontWeight = FontWeights.Bold
	};

	private readonly TextBlock _sub = Ui.Muted("");

	private readonly ComboBox _inst = Ui.Combo(width: 190.0);

	private bool _sync;

	private int _request;
	private sealed class AllScope
	{
		public override string ToString() => I18n.L("全部实例");
	}

	public override string Title => I18n.L("游戏时长");

	public PlaytimePage()
	{
		Button button = Ui.Btn(I18n.L("清空统计"), BtnKind.Ghost, delegate
		{
			PageBase.Run(ClearAllAsync);
		}, "\uea99");
		Button button2 = Ui.Btn(I18n.L("刷新"), BtnKind.Chip, delegate
		{
			PageBase.Run(LoadAsync);
		}, "\ue72c");
		_inst.SelectionChanged += delegate
		{
			if (!_sync)
			{
				PageBase.Run(ReloadAsync);
			}
		};
		_total.SetResourceReference(TextBlock.ForegroundProperty, "B.AccentDeep");
		Border border = Ui.Card(Ui.G(null, "*,Auto").Add(Ui.V(4.0, Ui.Muted(I18n.L("累计游玩")), _total, _sub), 0).Add(Ui.Glyph("\ue823", 44.0, "B.AccentSoft2").VCenter(), 0, 1), 20.0);
		// R34（§5.5）：「概览」默认隐藏了，刷新 / 清空统计从页头挪到「时间范围」卡右侧 —— 否则默认界面上就找不到这两个按钮。
		Grid rangeRow = Ui.G(null, "Auto,Auto,*,Auto");
		rangeRow.Add(Ui.Txt(I18n.L("范围"), 12.0, bold: false, "B.InkMuted").M(0.0, 0.0, 10.0).VCenter(), 0);
		rangeRow.Add(_inst.VCenter(), 0, 1);
		rangeRow.Add(Ui.H(8.0, button2, button).M(10.0, 0.0, 0.0, 0.0).VCenter(), 0, 3);
		Border border2 = Ui.Card(rangeRow, 12.0);
		TipCL.Presentation.SimpleLayoutHost.Bind(border, "play.total", _total);
		TipCL.Presentation.SimpleLayoutHost.Bind(border2, "play.range", (FrameworkElement)rangeRow.Children[0], _inst, button2, button);
		Grid head = Ui.Section(I18n.L("游戏时长"), I18n.L("按实例与版本统计，每次退出游戏后自动累加"));
		// 页面布局自定义（WP-U3）：区块 = 概览 / 累计时长 / 时间范围 / 明细（R34 改名，id 不变）。
		// 文档里还没有这一页时默认 = 12 列网格：累计时长 + 时间范围各半 / 明细整行；概览默认隐藏（在「添加」里找回）。
		// 已经存过这一页的用户完全照文档，不受影响。
		base.Content = new BlockHost("playtime", new List<BlockSpec>
		{
			new BlockSpec { Id = "header", Title = I18n.L("概览"), Content = head, DefaultVisible = false },
			new BlockSpec { Id = "total", Title = I18n.L("累计时长"), Content = border },
			new BlockSpec { Id = "range", Title = I18n.L("时间范围"), Content = border2 },
			new BlockSpec { Id = "list", Title = I18n.L("明细"), Content = _list }
		}, null, PageDefaultLayouts.Playtime()).Root;
	}

	protected override async Task LoadAsync()
	{
		int request = ++_request;
		List<InstanceInfo> instances = await PageBase.Api.CallAsync<List<InstanceInfo>>("get_instances");
		if (request != _request) return;
		string? keep = _inst.SelectedItem as string;
		_sync = true;
		try
		{
			_inst.Items.Clear();
			_inst.Items.Add(new AllScope());
			foreach (InstanceInfo instance in instances) _inst.Items.Add(instance.Name);
			_inst.SelectedIndex = keep != null && _inst.Items.Contains(keep) ? _inst.Items.IndexOf(keep) : 0;
		}
		finally { _sync = false; }
		await ReloadAsync();
	}

	public override Task RefreshAsync() => ReloadAsync();

	private async Task ReloadAsync()
	{
		int request = ++_request;
		_list.Children.Clear();
		_total.Text = "—";
		_sub.Text = "";
		try
		{
			if (_inst.SelectedItem is string instance)
				await ReloadOneAsync(instance, request);
			else
				await ReloadAllAsync(request);
		}
		catch (Exception ex)
		{
			if (request != _request) return;
			_sub.Text = I18n.L("加载失败") + ": " + ex.Message;
			throw;
		}
	}

	private async Task ReloadAllAsync(int request)
	{
		var dictionary = await PageBase.Api.CallAsync<Dictionary<string, JsonElement>>("get_all_playtime");
		if (request != _request) return;
		var ordered = dictionary.OrderByDescending(k => Secs(k.Value)).ToList();
		long total = ordered.Sum(k => Secs(k.Value));
		long max = ordered.Count == 0 ? 1L : Math.Max(1L, Secs(ordered[0].Value));
		var durations = await FormatAsync(new[] {total}.Concat(ordered.Select(k => Secs(k.Value)))
			.Concat(ordered.SelectMany(k => Versions(k.Value).OrderByDescending(v => v.Value).Take(6).Select(v => v.Value))));
		if (request != _request) return;
		_total.Text = durations(total);
		_sub.Text = I18n.L("{0} 个实例有记录", dictionary.Count);
		if (ordered.Count == 0)
		{
			_list.Children.Add(Ui.Empty("\ue823", I18n.L("还没有游玩记录"), I18n.L("启动一次游戏后这里就有数据了")));
			return;
		}
		foreach (KeyValuePair<string, JsonElement> item in ordered)
		{
			string name = item.Key;
			long num = Secs(item.Value);
			ProgressBar progressBar = Ui.Prog();
			progressBar.Height = 6.0;
			List<string> list = Versions(item.Value).OrderByDescending(delegate(KeyValuePair<string, long> v)
			{
				KeyValuePair<string, long> keyValuePair = v;
				return keyValuePair.Value;
			}).Take(6).Select(delegate(KeyValuePair<string, long> v)
			{
				KeyValuePair<string, long> keyValuePair = v;
				string key = keyValuePair.Key;
				keyValuePair = v;
				return key + " " + durations(keyValuePair.Value);
			})
				.ToList();
			Grid grid = Ui.G(null, "*,Auto");
			grid.Add(Ui.V(6.0, Ui.Txt(name, 14.0, bold: true), progressBar, Ui.Small((list.Count == 0) ? "—" : string.Join(" · ", list)).Wrap()), 0);
			grid.Add(Ui.V(2.0, Ui.Txt(durations(num), 13.0, bold: true, "B.AccentDeep").Right(), Ui.Btn(I18n.L("查看"), BtnKind.Chip, delegate
			{
				// A removed instance can still have history.
				if (!_inst.Items.Contains(name)) _inst.Items.Add(name);
				_inst.SelectedItem = name;
			}).Right(), Ui.Btn(I18n.L("清除"), BtnKind.Ghost, delegate
			{
				PageBase.Run(() => ClearOneAsync(name));
			}).Right()).M(14.0, 0.0, 0.0, 0.0).VCenter(), 0, 1);
			_list.Children.Add(Ui.Card(grid, 14.0));
			Motion.Progress(progressBar, (double)num * 100.0 / (double)max);
		}
		Motion.Stagger(_list, 30.0);
	}

	private async Task ReloadOneAsync(string instance, int request)
	{
		JsonElement data = await PageBase.Api.CallAsync("get_playtime", new { instance });
		if (request != _request) return;
		long total = Secs(data);
		List<KeyValuePair<string, long>> versions = Versions(data).OrderByDescending(delegate(KeyValuePair<string, long> v)
		{
			KeyValuePair<string, long> keyValuePair = v;
			return keyValuePair.Value;
		}).ToList();
		var sessions = Sessions(data);
		var durations = await FormatAsync(new[] {total}.Concat(versions.Select(v => v.Value))
			.Concat(sessions.Take(10).Select(s => s.Seconds)));
		if (request != _request) return;
		_total.Text = durations(total);
		_sub.Text = I18n.L("实例「{0}」 · {1} 个版本 · {2} 次会话", instance, versions.Count, sessions.Count);
		if (total <= 0 && versions.Count == 0 && sessions.Count == 0)
		{
			_list.Children.Add(Ui.Empty("\ue823", I18n.L("这个实例还没有记录"), I18n.L("启动一次游戏后这里就有数据了")));
			return;
		}
		long num = ((versions.Count == 0) ? 1 : Math.Max(1L, versions.Max((KeyValuePair<string, long> v) => v.Value)));
		foreach (KeyValuePair<string, long> item in versions)
		{
			item.Deconstruct(out var key, out var value);
			string vid = key;
			long num2 = value;
			ProgressBar progressBar = Ui.Prog();
			progressBar.Height = 6.0;
			Grid grid = Ui.G(null, "*,Auto");
			grid.Add(Ui.V(6.0, Ui.Txt(vid, 13.5, bold: true), progressBar), 0);
			grid.Add(Ui.V(2.0, Ui.Txt(durations(num2), 13.0, bold: true, "B.AccentDeep").Right(), Ui.Btn(I18n.L("清除"), BtnKind.Ghost, delegate
			{
				PageBase.Run(() => ClearOneAsync(instance, vid));
			}).Right()).M(14.0, 0.0, 0.0, 0.0).VCenter(), 0, 1);
			_list.Children.Add(Ui.Card(grid, 13.0));
			Motion.Progress(progressBar, (double)num2 * 100.0 / (double)num);
		}
		if (sessions.Count > 0)
		{
			SPanel sPanel = Ui.V(4.0, Ui.Txt(I18n.L("最近会话"), 13.0, bold: true));
			foreach (var row in sessions.Take(10))
			{
				sPanel.Children.Add(Ui.Small(string.Join(" · ", new[] { row.Version, row.Start, durations(row.Seconds) }
					.Where(x => !string.IsNullOrWhiteSpace(x)))).Wrap());
			}
			_list.Children.Add(Ui.Card(sPanel, 13.0));
		}
		Motion.Stagger(_list);
	}

	private async Task ClearAllAsync()
	{
		if (await Dlg.Confirm(I18n.L("清空游戏时长"), I18n.L("所有实例的时长记录都会归零。"), I18n.L("清空"), I18n.L("取消"), danger: true))
		{
			await PageBase.Api.CallAsync("clear_playtime", new
			{
				instance = "",
				version = ""
			});
			await LoadAsync();
		}
	}

	private async Task ClearOneAsync(string instance, string version = "")
	{
		await PageBase.Api.CallAsync("clear_playtime", new { instance, version });
		await ReloadAsync();
	}

	// Duration formatting is replaceable. Keep results for this snapshot only, not across
	// language or extension changes. Limit the number of outstanding formatting requests.
	private static async Task<Func<long, string>> FormatAsync(IEnumerable<long> seconds)
	{
		long[] values = seconds.Distinct().Take(60).ToArray();
		var labels = await Task.WhenAll(values.Select(s =>
			PageBase.Api.TryCallAsync("format_playtime", new { seconds = s }, "")));
		var dict = new Dictionary<long, string>();
		for (int i = 0; i < values.Length; i++)
			if (!string.IsNullOrWhiteSpace(labels[i])) dict[values[i]] = labels[i];
		return s => dict.TryGetValue(s, out var label) ? label : Fmt.Duration(s);
	}

	private static long Secs(JsonElement el)
	{
		if (el.ValueKind != JsonValueKind.Object || !el.TryGetProperty("total", out var value) || !value.TryGetInt64(out var value2))
		{
			return 0L;
		}
		return value2;
	}

	private static List<KeyValuePair<string, long>> Versions(JsonElement el)
	{
		List<KeyValuePair<string, long>> list = new List<KeyValuePair<string, long>>();
		if (el.ValueKind != JsonValueKind.Object || !el.TryGetProperty("versions", out var value) || value.ValueKind != JsonValueKind.Object)
		{
			return list;
		}
		foreach (JsonProperty item in value.EnumerateObject())
		{
			if (item.Value.TryGetInt64(out var value2) && value2 > 0)
			{
				list.Add(new KeyValuePair<string, long>(item.Name, value2));
			}
		}
		return list;
	}

	private static List<(string Version, string Start, long Seconds)> Sessions(JsonElement data)
	{
		var rows = new List<(string, string, long)>();
		if (data.ValueKind != JsonValueKind.Object || !data.TryGetProperty("sessions", out var sessions)
			|| sessions.ValueKind != JsonValueKind.Array) return rows;
		foreach (JsonElement row in sessions.EnumerateArray().Reverse())
		{
			if (row.ValueKind != JsonValueKind.Object) continue;
			string version = row.TryGetProperty("version", out var v) ? v.ToString() : "";
			string start = row.TryGetProperty("start", out var at) ? at.ToString() : "";
			if (at.ValueKind == JsonValueKind.Number && at.TryGetInt64(out long unix)
				&& unix >= -62135596800 && unix <= 253402300799)
				start = DateTimeOffset.FromUnixTimeSeconds(unix).LocalDateTime.ToString("g", CultureInfo.CurrentCulture);
			bool hasDuration = row.TryGetProperty("duration", out var d) || row.TryGetProperty("seconds", out d);
			long seconds = hasDuration && d.ValueKind == JsonValueKind.Number && d.TryGetInt64(out long n) ? n : 0;
			rows.Add((version, start, seconds));
		}
		return rows;
	}
}
