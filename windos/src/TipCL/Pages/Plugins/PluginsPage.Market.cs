using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using TipCL.Services;

namespace TipCL.Pages.Plugins;

// 扩展市场（契约 §9）：搜索、标签、审核标记、安装 / 更新（进度跟着任务事件走）、详情（介绍、截图、权限、更新日志）。
public sealed partial class PluginsPage
{
	private readonly SPanel _marketHost;

	private UIElement _marketView = null!;

	private TextBox _search = null!;

	private WrapPanel _tagBar = null!;

	private TextBlock _marketInfo = null!;

	private bool _marketLoaded;

	private List<MarketItem> _market = new List<MarketItem>();

	private string _tag = "";

	private bool _allowUnverified;

	private List<string> _indexes = new List<string>();

	private void BuildMarketChrome()
	{
		_search = Ui.Input(I18n.L("搜索扩展、作者、标签或 ID"));
		_search.TextChanged += delegate
		{
			RenderMarket();
		};
		Button sources = Ui.Btn(I18n.L("市场地址"), BtnKind.Chip, delegate
		{
			PageBase.Run(EditIndexesAsync);
		}, "\ue71b");
		_marketInfo = Ui.Small("");
		_tagBar = new WrapPanel();
		var top = MarketToolbar(sources);
		// 市场原来是 ScrollBody(没有区块宿主,右键进不了编辑);
		// 现在拆成三块:搜索栏 / 标签 / 扩展列表。市场区域右键编市场,页签栏右键编外层。
		_marketView = new BlockHost("plugins:market", new List<BlockSpec>
		{
			new BlockSpec
			{
				Id = "search",
				Title = I18n.L("搜索栏"),
				Content = top
			},
			new BlockSpec
			{
				Id = "tags",
				Title = I18n.L("标签"),
				Content = _tagBar
			},
			new BlockSpec
			{
				Id = "list",
				Title = I18n.L("扩展列表"),
				Content = _marketHost
			}
		});
	}

	private async Task LoadSettingsAsync(int? request = null)
	{
		Dictionary<string, JsonElement> s = (await PageBase.Api.TryCallAsync<Dictionary<string, JsonElement>>("get_settings")) ?? new Dictionary<string, JsonElement>();
		if (request.HasValue && !IsCurrentMarketRequest(request.Value)) return;
		_allowUnverified = s.TryGetValue("plugin_allow_unverified", out JsonElement a) && a.ValueKind == JsonValueKind.True;
		_indexes = PluginSettingsCard.ParseIndexes(s.TryGetValue("plugin_market_indexes", out JsonElement ix) ? ix : default(JsonElement));
	}

	private async Task LoadMarketAsync(bool refresh)
	{
		int request = BeginMarketRequest();
		RenderMarket();
		if (!AppServices.Ready)
		{
			return;
		}
		await LoadSettingsAsync(request);
		if (!IsCurrentMarketRequest(request)) return;
		JsonElement r;
		try
		{
			r = await PageBase.Api.CallAsync("plugins_market", new { refresh });
		}
		catch (Exception)
		{
			if (!IsCurrentMarketRequest(request)) return;
			_marketLoaded = true;
			_market.Clear();
			RenderMarket();
			_marketInfo.Text = I18n.L("扩展市场打不开");
			_marketInfo.ToolTip = null;
			return;
		}
		if (!IsCurrentMarketRequest(request)) return;
		_marketLoaded = true;
		_market = J.Items(r).Select(MarketItem.From).Where((MarketItem m) => m.Id.Length > 0 && !IsOfficialId(m.Id)).ToList();
		var indexes = J.StrList(r, "indexes");
		List<string> errors = new List<string>();
		if (r.ValueKind == JsonValueKind.Object && J.TryGet(r, "errors", out JsonElement errs) && errs.ValueKind == JsonValueKind.Array)
		{
			foreach (JsonElement e in errs.EnumerateArray())
			{
				errors.Add(FailedSource(J.Str(e, "market", J.Str(e, "url")), indexes));
			}
		}
		_marketInfo.Text = FailedSources(errors);
		RenderMarket();
	}

	private Button InstallButton(MarketItem m, bool fromCard = false)
	{
		if (m.Installed && !m.Updatable)
		{
			Button done = Ui.Btn(I18n.L(m.PendingVersion.Length > 0 ? "需重启" : "已安装"), BtnKind.Ghost, null, "\ue73e");
			done.IsEnabled = false;
			return done;
		}
		Button b = Ui.Btn(m.Updatable ? I18n.L("更新") : I18n.L("安装"), m.Updatable ? BtnKind.Soft : BtnKind.Primary, null, fromCard ? null : "\ue896");
		b.IsEnabled = !_taskPlugin.ContainsValue(m.Id);
		b.Click += delegate
		{
			if (!b.IsEnabled || _taskPlugin.ContainsValue(m.Id)) return;
			b.IsEnabled = false;
			PageBase.Run(async () =>
			{
				try
				{
					if (fromCard && (m.Verified || _allowUnverified) && !await ConfirmCardDownloadAsync(m)) return;
					await InstallFromMarketAsync(m, b);
				}
				finally { b.IsEnabled = !_taskPlugin.ContainsValue(m.Id); }
			}, m.Updatable ? I18n.L("更新失败") : I18n.L("安装失败"));
		};
		if (m.Updatable && m.InstalledVersion.Length > 0)
		{
			b.ToolTip = I18n.L("{0} → {1}", m.InstalledVersion, m.Version);
		}
		return b;
	}

	private async Task InstallFromMarketAsync(MarketItem m, FrameworkElement source)
	{
		if (!m.Verified && !_allowUnverified)
		{
			if (!(await Dlg.Confirm(I18n.L("未审核的扩展"), I18n.L("「{0}」没有经过市场审核。安装未审核扩展需要先打开「允许安装未审核扩展」（设置 → 扩展）。\n\n现在打开并继续安装？", m.DisplayName), I18n.L("打开并继续"), null, danger: true)))
			{
				return;
			}
			await PageBase.Api.CallAsync<object>("save_settings", new
			{
				data = new Dictionary<string, object> { ["plugin_allow_unverified"] = true }
			});
			_allowUnverified = true;
		}
		// 权限确认由内核在校验完下载包后通过 plugins.confirm 事件弹出
		await StartPluginTaskAsync("plugins_install", new { id = m.Id }, m.Id, source);
	}

	private async Task EditIndexesAsync()
	{
		await LoadSettingsAsync();
		List<string>? next = await PluginSettingsCard.EditIndexesDialogAsync(_indexes);
		if (next != null)
		{
			_indexes = next;
			await LoadMarketAsync(refresh: true);
		}
	}
}
