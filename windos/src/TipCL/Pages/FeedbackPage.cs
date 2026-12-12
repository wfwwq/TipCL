using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using TipCL.Models;
using TipCL.Pages.Layout;
using TipCL.Services;

using TipCL.Core.Launcher.Layout;

namespace TipCL.Pages;

public sealed class FeedbackPage : PageBase
{
	private static readonly string[] Categories = new string[4]
	{
		I18n.L("问题反馈"),
		I18n.L("功能建议"),
		I18n.L("崩溃报告"),
		I18n.L("其它")
	};

	private readonly ComboBox _cat = Ui.Combo(Categories);

	private readonly TextBox _title = Ui.Input(I18n.L("一句话说清问题"));

	private readonly TextBox _body = Ui.Multi(I18n.L("详细描述：怎么触发的、期望是什么"), "", 130.0);

	private readonly TextBox _contact = Ui.Input(I18n.L("联系方式（可空）"));

	private readonly CheckBox _sys = Ui.Check(I18n.L("附带系统信息（显卡 / 内存 / Java）"), value: true);

	private readonly SPanel _history = Ui.V(6.0);

	private readonly SPanel _articles = Ui.V(6.0);

	private readonly SPanel _attachList = Ui.V(4.0);

	private readonly TextBox _search = Ui.Input(I18n.L("搜索帮助文章"));

	private readonly List<string> _attachments = new List<string>();

	public override string Title => I18n.L("反馈与帮助");

	public FeedbackPage()
	{
		Button button = Ui.Btn(I18n.L("提交反馈"), BtnKind.Primary, delegate
		{
			PageBase.Run(SubmitAsync);
		}, "\ue724");
		Button button2 = Ui.Btn(I18n.L("查看系统信息"), BtnKind.Chip, delegate
		{
			PageBase.Run(SysInfoAsync);
		}, "\ue946");
		Button button3 = Ui.Btn(I18n.L("添加附件"), BtnKind.Chip, delegate
		{
			PageBase.Run(AttachAsync, I18n.L("附件没能上传"));
		}, "\ue8b5");
		var actions = new WrapPanel();
		foreach (var action in new[] { button, button3, button2 })
			actions.Children.Add(action.M(0, 0, 8, 4));
		Border border = Ui.Card(Ui.V(10.0, Ui.Section(I18n.L("提交反馈"), I18n.L("会发到开发者的反馈服务，不含账号密码")), Ui.Field(I18n.L("类型"), _cat, null, 74.0), Ui.Field(I18n.L("标题"), _title, null, 74.0), _body, Ui.Field(I18n.L("联系方式"), _contact, null, 74.0), _sys, _attachList, actions));
		Border border2 = Ui.Card(Ui.V(10.0, Ui.Section(I18n.L("我提交过的")), _history));
		_search.TextChanged += delegate
		{
			PageBase.Run(() => LoadArticlesAsync(_search.Text));
		};
		var faqHeader = Ui.Section(I18n.L("常见问题"), I18n.L("启动、Java、模组、账号、联机的快速说明（点击标题展开）"));
		Border el = Ui.Card(Ui.V(10.0, faqHeader, _search, _articles));
		TipCL.Presentation.SimpleLayoutHost.Bind(border, "aux.feedback", _body);
		TipCL.Presentation.SimpleLayoutHost.Bind(border2, "aux.history", _history);
		TipCL.Presentation.SimpleLayoutHost.Bind(el, "aux.help", faqHeader);
		// L4 分栏(设计 §4.E 第 8 处):左栏 = 表单 + 历史,右栏 = 帮助(现状固定 360)。
		// 现状右卡那 14px 左外边距改成 14px 分隔条(卡片外边距去掉),两栏几何与改动前完全等价;
		// 比例存 v2 splits["feedback"]["side"],双击分隔条复位
		PageLayoutHost grid = new PageLayoutHost("feedback", "side", new GridLength(1.0, GridUnitType.Star), new GridLength(346.0));
		grid.SetLeft(Ui.V(14.0, border, border2));
		grid.SetRight(el.VTop());
		// 右侧视口不够容纳表单和 360px 帮助栏时，帮助卡接在表单下方。
		// 仅移动该卡；保留反馈草稿、帮助搜索及用户保存的分栏比例。
		var content = Ui.V(14, grid);
		content.SizeChanged += (_, e) =>
		{
			if (!e.WidthChanged) return;
			if (e.NewSize.Width < 780 && el.Parent == grid)
			{
				grid.SetRight(null);
				grid.SetRightVisible(false);
				content.Children.Add(el);
			}
			else if (e.NewSize.Width >= 780 && el.Parent == content)
			{
				content.Children.Remove(el);
				grid.SetRightVisible(true);
				grid.SetRight(el);
			}
		};
		base.Content = new BlockHost("feedback", new List<BlockSpec>
		{
			new BlockSpec { Id = "header", Title = I18n.L("说明"), Content = Ui.Section(I18n.L("反馈与帮助"), I18n.L("遇到问题先看帮助，解决不了再提反馈")) },
			new BlockSpec { Id = "content", Title = I18n.L("反馈与帮助"), Content = content }
		}).Root;
	}

	protected override async Task LoadAsync()
	{
		await LoadHistoryAsync();
		await LoadArticlesAsync("");
	}

	private async Task LoadHistoryAsync()
	{
		List<FeedbackRow> list = (await PageBase.Api.TryCallAsync("feedback_history", null, new List<FeedbackRow>())) ?? new List<FeedbackRow>();
		_history.Children.Clear();
		if (list.Count == 0)
		{
			_history.Children.Add(Ui.Muted(I18n.L("还没有提交记录")));
			return;
		}
		foreach (FeedbackRow item in list.Take(20))
		{
			Grid grid = Ui.G(null, "*,Auto");
			grid.Add(Ui.V(2.0, Ui.Txt(item.Title, 12.5).Trim(), Ui.Small(item.Category + " · " + item.Time)).VCenter(), 0);
			grid.Add(Ui.Tag(string.IsNullOrWhiteSpace(item.Status) ? I18n.L("已提交") : item.Status).VCenter(), 0, 1);
			_history.Children.Add(grid);
		}
	}

	private async Task LoadArticlesAsync(string query)
	{
		List<HelpArticle> list = (await PageBase.Api.TryCallAsync("help_articles", new
		{
			query = (query ?? "")
		}, new List<HelpArticle>())) ?? new List<HelpArticle>();
		_articles.Children.Clear();
		if (list.Count == 0)
		{
			_articles.Children.Add(Ui.Muted(I18n.L("没有匹配的文章")));
			return;
		}
		foreach (HelpArticle item in list.Take(30))
		{
			HelpArticle article = item;
			TextBlock body = Ui.Muted("").Wrap().M(8.0, 0.0, 8.0, 4.0);
			body.Visibility = Visibility.Collapsed;
			Button button = Ui.Btn(item.Title, BtnKind.Ghost, delegate
			{
				PageBase.Run(() => ToggleArticleAsync(article, body));
			});
			button.HorizontalContentAlignment = HorizontalAlignment.Left;
			button.Padding = new Thickness(8.0, 6.0, 8.0, 7.0);
			_articles.Children.Add(Ui.V(2.0, button.Stretch(), body));
		}
		Motion.Stagger(_articles, 14.0, 180.0, 6.0);
	}

	private async Task ToggleArticleAsync(HelpArticle a, TextBlock body)
	{
		if (body.Visibility == Visibility.Visible)
		{
			body.Visibility = Visibility.Collapsed;
			return;
		}
		if (string.IsNullOrEmpty(a.Body))
		{
			HelpArticle helpArticle = await PageBase.Api.TryCallAsync<HelpArticle>("help_article", new
			{
				article_id = a.Id
			});
			if (helpArticle != null)
			{
				a.Body = helpArticle.Body;
			}
		}
		body.Text = (string.IsNullOrEmpty(a.Body) ? I18n.L("暂无内容") : a.Body);
		body.Visibility = Visibility.Visible;
	}

	private async Task SysInfoAsync()
	{
		using (Dlg.Busy(I18n.L("正在收集系统信息…")))
		{
			object info = await PageBase.Api.TryCallAsync<object>("collect_sysinfo", new
			{
				force = true,
				scan_system_java = true
			});
			string body = (await PageBase.Api.TryCallAsync("sysinfo_text", new { info }, "")) ?? "";
			await Dlg.Alert(I18n.L("系统信息"), body, 640.0);
		}
	}

	private async Task AttachAsync()
	{
		string[] array = Dlg.PickFiles(I18n.L("截图 / 日志 (*.png;*.jpg;*.log;*.txt)|*.png;*.jpg;*.log;*.txt|全部文件|*.*"), I18n.L("添加附件"));
		if (array == null || array.Length == 0)
		{
			return;
		}
		using (Dlg.Busy(I18n.L("正在上传附件…")))
		{
			string[] array2 = array;
			string[] array3 = array2;
			foreach (string f in array3)
			{
				string name = Path.GetFileName(f);
				string text;
				try
				{
					text = await Task.Run(() => Convert.ToBase64String(File.ReadAllBytes(f)));
				}
				catch (Exception ex)
				{
					PageBase.Toast(I18n.L("读不了这个文件"), I18n.L("{0}：{1}", name, ex.Message), ToastKind.Warning);
					continue;
				}
				if (text.Length == 0)
				{
					PageBase.Toast(I18n.L("跳过空文件"), name, ToastKind.Warning);
					continue;
				}
				string text2 = await PageBase.Api.CallAsync<string>("stash_upload", new
				{
					name = name,
					data = text
				});
				if (!string.IsNullOrEmpty(text2))
				{
					_attachments.Add(text2);
				}
			}
		}
		RenderAttachments();
	}

	private void RenderAttachments()
	{
		_attachList.Children.Clear();
		if (_attachments.Count == 0)
		{
			return;
		}
		_attachList.Children.Add(Ui.Small(I18n.L("已附 {0} 个文件", _attachments.Count)));
		foreach (string attachment in _attachments)
		{
			string path = attachment;
			Grid grid = Ui.G(null, "*,Auto");
			grid.Add(Ui.Small(Path.GetFileName(path)).Trim().VCenter(), 0);
			grid.Add(Ui.Btn(I18n.L("移除"), BtnKind.Ghost, delegate
			{
				_attachments.Remove(path);
				RenderAttachments();
			}).VCenter(), 0, 1);
			_attachList.Children.Add(grid);
		}
	}

	private async Task SubmitAsync()
	{
		if (string.IsNullOrWhiteSpace(_title.Text))
		{
			PageBase.Toast(I18n.L("标题不能为空"), "", ToastKind.Warning);
			Motion.Shake(_title);
			return;
		}
		string text = _body.Text ?? "";
		if (_attachments.Count > 0)
		{
			text = text.TrimEnd() + I18n.L("\n\n附件：\n") + string.Join("\n", _attachments);
		}
		using (Dlg.Busy(I18n.L("正在提交…")))
		{
			OpResult opResult = await PageBase.Api.TryCallAsync<OpResult>("submit_feedback", new
			{
				category = _cat.Str(),
				title = _title.Text.Trim(),
				body = text,
				contact = (_contact.Text?.Trim() ?? ""),
				include_sysinfo = (_sys.IsChecked == true)
			});
			PageBase.Toast((opResult != null && opResult.Ok) ? I18n.L("已提交") : I18n.L("提交失败"), opResult?.Message ?? "", (opResult != null && opResult.Ok) ? ToastKind.Success : ToastKind.Error);
			if (opResult != null && opResult.Ok)
			{
				_title.Clear();
				_body.Clear();
				_attachments.Clear();
				RenderAttachments();
				await LoadHistoryAsync();
			}
		}
	}
}
