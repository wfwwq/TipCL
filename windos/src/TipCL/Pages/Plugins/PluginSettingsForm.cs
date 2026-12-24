using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using TipCL.Core.Plugins;
using TipCL.Services;

namespace TipCL.Pages.Plugins;

/// <summary>
/// PLUGIN-UI-EXT 扩展设置的原生渲染（不是 WebView）：扩展用 ctx.settings.section / page 声明 schema，
/// 宿主在这里画成表单，值经 plugins_settings_set 交给内核校验、持久化、通知扩展。
/// 三处共用：设置页「扩展设置」导航（<see cref="BuildSettingsView"/>）、扩展卡片「⋯ → 扩展设置」窗口（<see cref="ShowWindow"/>）。
/// 保存策略：开关 / 下拉 / 滑块改了就存，文本 / 数字 / 密码失焦或回车时存；内核拒绝时就地提示并回滚到旧值。
/// </summary>
public static class PluginSettingsForm
{
	/// <summary>内核脱敏后 password 字段的占位值（PluginSettingsSchema.RedactedMark）。</summary>
	private const string RedactedMark = "\u0001set";

	private static JsonElement Prop(JsonElement o, string key)
	{
		return (o.ValueKind == JsonValueKind.Object && o.TryGetProperty(key, out JsonElement v)) ? v : default(JsonElement);
	}

	private static string Text(JsonElement v)
	{
		return v.ValueKind switch
		{
			JsonValueKind.String => v.GetString() ?? "",
			JsonValueKind.Number => v.GetRawText(),
			JsonValueKind.True => "true",
			JsonValueKind.False => "false",
			_ => "",
		};
	}

	private static double? Num(JsonElement v)
	{
		if (v.ValueKind == JsonValueKind.Number && v.TryGetDouble(out double d))
		{
			return d;
		}
		if (v.ValueKind == JsonValueKind.String && double.TryParse(v.GetString(), NumberStyles.Float, CultureInfo.InvariantCulture, out double d2))
		{
			return d2;
		}
		return null;
	}

	/// <summary>保存一个值；成功回调新值（已脱敏），失败提示并调用 <paramref name="revert"/>。</summary>
	private static void Save(string plugin, string key, object? value, Action? revert = null)
	{
		PageBase.Run(async delegate
		{
			JsonElement r = await AppServices.Client.CallAsync<JsonElement>("plugins_settings_set", new
			{
				plugin = plugin,
				values = new Dictionary<string, object?> { [key] = value }
			});
			if (!J.Bool(r, "ok"))
			{
				AppServices.Toast(I18n.L("设置没有保存"), J.Str(r, "error"), ToastKind.Warning);
				revert?.Invoke();
			}
		}, I18n.L("设置没有保存"));
	}

	/// <summary>一组字段 → 表单行。<paramref name="section"/> 是 button 点击时带给扩展的分组 id（独立窗口为 "main"）。</summary>
	public static SPanel Fields(string plugin, string section, JsonElement fields, JsonElement values)
	{
		SPanel rows = Ui.V(4.0);
		foreach (JsonElement f in J.Items(fields))
		{
			try
			{
				UIElement? row = Row(plugin, section, f, values);
				if (row != null)
				{
					rows.Children.Add(row);
				}
			}
			catch (Exception ex)
			{
				// 扩展给的 schema 再怪也只坏一行，不拖垮整个设置页
				Smoke.Note("plugins", ex.ToString());
				rows.Children.Add(Ui.Muted(I18n.L("这一项显示不了：{0}", ex.Message)));
			}
		}
		return rows;
	}

	private static UIElement? Row(string plugin, string section, JsonElement f, JsonElement values)
	{
		string type = J.Str(f, "type", "text");
		string key = J.Str(f, "key");
		string label = J.Str(f, "label", key);
		string desc = J.Str(f, "description");
		bool disabled = J.Bool(f, "disabled");
		JsonElement cur = Prop(values, key);
		if (cur.ValueKind == JsonValueKind.Undefined || cur.ValueKind == JsonValueKind.Null)
		{
			cur = Prop(f, "default");
		}
		// Slider coordinates are doubles, so a full-width integer uses the exact text editor.
		if (type == "slider" && J.Bool(f, "integer") &&
			PluginInteger.NeedsTextSlider(Text(Prop(f, "min")), Text(Prop(f, "max")), Text(cur)))
			type = "number";
		FrameworkElement control;
		switch (type)
		{
		case "label":
		{
			TextBlock t = Ui.Muted(desc.Length > 0 ? (label.Length > 0 ? label + "\n" + desc : desc) : label).Wrap();
			return t;
		}
		case "switch":
		{
			bool on = cur.ValueKind == JsonValueKind.True;
			CheckBox sw = null!;
			sw = Ui.Switch(on, delegate
			{
				bool v = sw.IsChecked == true;
				Save(plugin, key, v, delegate
				{
					sw.IsChecked = !v;
				});
			});
			control = sw;
			break;
		}
		case "select":
		{
			List<JsonElement> opts = J.Items(Prop(f, "options")).Select((JsonElement o) => o.Clone()).ToList();
			List<string> labels = opts.Select((JsonElement o) => J.Str(o, "label", Text(Prop(o, "value")))).ToList();
			int idx = opts.FindIndex((JsonElement o) => Text(Prop(o, "value")) == Text(cur));
			ComboBox combo = Ui.Combo(labels, width: 260.0);
			combo.SelectedIndex = idx;
			int last = combo.SelectedIndex;
			bool reverting = false;
			combo.SelectionChanged += delegate
			{
				if (reverting || combo.SelectedIndex < 0 || combo.SelectedIndex >= opts.Count || combo.SelectedIndex == last)
				{
					return;
				}
				int prev = last;
				last = combo.SelectedIndex;
				Save(plugin, key, Prop(opts[combo.SelectedIndex], "value"), delegate
				{
					reverting = true;
					combo.SelectedIndex = prev;
					last = prev;
					reverting = false;
				});
			};
			control = combo;
			break;
		}
		case "slider":
		{
			double min = J.Num(f, "min", 0.0);
			double max = J.Num(f, "max", 100.0);
			bool integer = J.Bool(f, "integer");
			double step = J.Num(f, "step", integer ? 1.0 : (max - min) / 100.0);
			Slider s = new Slider
			{
				Minimum = min,
				Maximum = max,
				SmallChange = step,
				LargeChange = step * 10.0,
				TickFrequency = step,
				IsSnapToTickEnabled = step > 0.0,
				Value = Num(cur) ?? min,
				Width = 220.0,
				VerticalAlignment = VerticalAlignment.Center
			};
			TextBlock val = Ui.Small("");
			string Fmt(double d) => integer ? Math.Round(d).ToString(CultureInfo.InvariantCulture) : d.ToString("0.##", CultureInfo.InvariantCulture);
			val.Text = Fmt(s.Value);
			double saved = s.Value;
			s.ValueChanged += delegate
			{
				val.Text = Fmt(s.Value);
			};
			void Commit()
			{
				if (Math.Abs(s.Value - saved) < 1e-9)
				{
					return;
				}
				double prev = saved;
				saved = s.Value;
				Save(plugin, key, integer ? (object)(long)Math.Round(s.Value) : s.Value, delegate
				{
					saved = prev;
					s.Value = prev;
				});
			}
			s.AddHandler(Thumb.DragCompletedEvent, new DragCompletedEventHandler(delegate
			{
				Commit();
			}));
			s.PreviewMouseLeftButtonUp += delegate
			{
				s.Dispatcher.BeginInvoke((Action)Commit);
			};
			s.KeyUp += delegate
			{
				Commit();
			};
			control = Ui.H(8.0, s, val.VCenter());
			break;
		}
		case "button":
		{
			Button b = Ui.Btn(J.Str(f, "buttonText", label), BtnKind.Chip, delegate
			{
				PageBase.Run(async delegate
				{
					await AppServices.Client.CallAsync("plugins_settings_button", new { plugin = plugin, key = key, section = section });
				}, I18n.L("扩展动作失败"));
			});
			control = b;
			if (J.Str(f, "buttonText").Length == 0)
			{
				// 按钮自己就写着 label，左侧不再重复
				label = "";
			}
			break;
		}
		case "password":
		{
			bool isSet = Text(cur) == RedactedMark;
			PasswordBox pb = new PasswordBox
			{
				Width = 320.0,
				VerticalAlignment = VerticalAlignment.Center
			};
			pb.ToolTip = isSet ? I18n.L("已设置，留空不修改") : J.Str(f, "placeholder");
			Button clear = Ui.Btn(I18n.L("清除"), BtnKind.Ghost, delegate
			{
				pb.Clear();
				Save(plugin, key, "");
			});
			clear.Show(isSet);
			void Commit()
			{
				if (pb.Password.Length == 0)
				{
					return;
				}
				string v = pb.Password;
				pb.Clear();
				pb.ToolTip = I18n.L("已设置，留空不修改");
				clear.Show(shown: true);
				Save(plugin, key, v);
			}
			pb.LostFocus += delegate
			{
				Commit();
			};
			pb.KeyDown += delegate(object _, System.Windows.Input.KeyEventArgs e)
			{
				if (e.Key == System.Windows.Input.Key.Return)
				{
					Commit();
				}
			};
			control = Ui.H(6.0, pb, isSet ? Ui.Small(I18n.L("已设置")).VCenter() : null, clear);
			break;
		}
		default:
		{
			// text / textarea / number
			bool multi = type == "textarea";
			bool number = type == "number";
			TextBox tb = Ui.Input(J.Str(f, "placeholder"), Text(cur), number ? 160.0 : 320.0);
			if (multi)
			{
				tb.AcceptsReturn = true;
				tb.TextWrapping = TextWrapping.Wrap;
				tb.MinHeight = 72.0;
				tb.VerticalContentAlignment = VerticalAlignment.Top;
				tb.VerticalScrollBarVisibility = ScrollBarVisibility.Auto;
			}
			string saved = tb.Text;
			void Commit()
			{
				if (tb.Text == saved)
				{
					return;
				}
				string prev = saved;
				saved = tb.Text;
				object? v = tb.Text;
				if (number)
				{
					bool integer = J.Bool(f, "integer");
					long n = 0L;
					double d = 0.0;
					if (integer ? !PluginInteger.TryParse(tb.Text, out n) : !double.TryParse(tb.Text.Trim(), NumberStyles.Float, CultureInfo.InvariantCulture, out d) || double.IsNaN(d) || double.IsInfinity(d))
					{
						AppServices.Toast(I18n.L("设置没有保存"), I18n.L("{0} 必须是数字", label), ToastKind.Warning);
						saved = prev;
						tb.Text = prev;
						return;
					}
					v = integer ? (object)n : d;
				}
				Save(plugin, key, v, delegate
				{
					saved = prev;
					tb.Text = prev;
				});
			}
			tb.LostFocus += delegate
			{
				Commit();
			};
			tb.KeyDown += delegate(object _, System.Windows.Input.KeyEventArgs e)
			{
				if (e.Key == System.Windows.Input.Key.Return && !multi)
				{
					Commit();
				}
			};
			control = tb;
			break;
		}
		}
		control.IsEnabled = !disabled;
		return Ui.Field(label, control, desc.Length > 0 ? desc : null);
	}

	private static TextBlock GroupTitle(string text)
	{
		TextBlock t = Ui.Txt(text, 14.0, bold: true);
		t.Margin = new Thickness(2.0, 8.0, 0.0, 2.0);
		return t;
	}

	// ───────────────────────────── 设置页「扩展设置」导航 ─────────────────────────────

	/// <summary>设置页导航「扩展设置」要不要出现：有运行中扩展登记了 settingsSection（plugins_ui 只列运行中的扩展）。</summary>
	public static bool HasSections()
	{
		return PluginUi.OfKind("settingsSection").Any();
	}

	/// <summary>设置页「扩展设置」视图：每个扩展分组一块卡片（分组标题 + 来自哪个扩展）。</summary>
	public static FrameworkElement BuildSettingsView()
	{
		SPanel host = Ui.V(10.0);
		host.Margin = new Thickness(18.0, 14.0, 18.0, 22.0);
		host.MaxWidth = 860.0;
		host.HorizontalAlignment = HorizontalAlignment.Left;
		TextBlock title = Ui.Txt(I18n.L("扩展设置"), 21.0, bold: true);
		title.FontWeight = FontWeights.ExtraBold;
		SPanel body = Ui.V(10.0, Ui.Skeleton(18.0, 240.0), Ui.Skeleton(16.0));
		// 壁纸下可读性：标题与说明在卡片外，有壁纸时套玻璃底板
		host.Children.Add(TipCL.Services.WallSafe.Plate(Ui.V(4.0, title, Ui.Small(I18n.L("由已启用的扩展添加；改动会立即保存并通知扩展")).Wrap()), 8.0, 12.0));
		host.Children.Add(body);
		PageBase.Run(async delegate
		{
			JsonElement rows = await AppServices.Client.TryCallAsync<JsonElement>("plugins_settings_sections");
			body.Children.Clear();
			foreach (JsonElement r in J.Items(rows))
			{
				string plugin = J.Str(r, "plugin");
				JsonElement sec = J.Obj(r, "section");
				string head = J.Str(sec, "title", J.Str(sec, "id"));
				SPanel card = Ui.V(6.0);
				string sdesc = J.Str(sec, "description");
				if (sdesc.Length > 0)
				{
					card.Children.Add(Ui.Small(sdesc).Wrap());
				}
				card.Children.Add(Fields(plugin, J.Str(sec, "id"), J.Obj(sec, "fields").ValueKind == JsonValueKind.Array ? J.Obj(sec, "fields") : Prop(sec, "fields"), J.Obj(r, "values")));
				body.Children.Add(Ui.H(8.0, GroupTitle(head), Ui.Tag(J.Str(r, "name", plugin)).VCenter()));
				body.Children.Add(Ui.Card(card, 14.0));
			}
			if (body.Children.Count == 0)
			{
				body.Children.Add(Ui.Empty("\uea86", I18n.L("没有扩展设置"), I18n.L("启用的扩展用 ctx.settings.section() 声明设置后会出现在这里")));
			}
		}, I18n.L("读取扩展设置失败"));
		return Ui.Scroll(host);
	}

	// ───────────────────────────── 扩展独立设置窗口 ─────────────────────────────

	/// <summary>扩展卡片「⋯」菜单要不要出现「扩展设置」：扩展运行中且注册了 settingsPage（ctx.settings.page）。</summary>
	public static bool HasPage(PluginInfo p)
	{
		return p.Enabled && p.State == "running" && PluginUi.All.Any((UiContribution c) => c.Plugin == p.Id && c.Kind == "settingsPage");
	}

	/// <summary>打开扩展独立设置窗口（宿主原生渲染的对话层，不是扩展 WebView）。</summary>
	public static void ShowWindow(string plugin, string displayName)
	{
		PageBase.Run(async delegate
		{
			JsonElement r = await AppServices.Client.CallAsync<JsonElement>("plugins_settings_page", new { plugin = plugin });
			if (r.ValueKind != JsonValueKind.Object)
			{
				AppServices.Toast(I18n.L("扩展设置不可用"), I18n.L("扩展没有在运行，或没有注册独立设置界面"), ToastKind.Warning);
				return;
			}
			JsonElement page = J.Obj(r, "page");
			JsonElement values = J.Obj(r, "values");
			SPanel body = Ui.V(10.0);
			string desc = J.Str(page, "description");
			if (desc.Length > 0)
			{
				body.Children.Add(Ui.Small(desc).Wrap());
			}
			foreach (JsonElement g in J.Items(Prop(page, "sections")))
			{
				string gt = J.Str(g, "title");
				if (gt.Length > 0)
				{
					body.Children.Add(GroupTitle(gt));
				}
				string gd = J.Str(g, "description");
				if (gd.Length > 0)
				{
					body.Children.Add(Ui.Small(gd).Wrap());
				}
				body.Children.Add(Ui.Card(Fields(plugin, "main", Prop(g, "fields"), values), 14.0));
			}
			string title = J.Str(page, "title");
			string name = J.Str(r, "name", displayName);
			double width = Math.Max(420.0, Math.Min(1100.0, J.Num(page, "width", 640.0)));
			Dlg.Panel(title.Length > 0 ? I18n.L("{0} · {1}", name, title) : I18n.L("{0} · 扩展设置", name), Ui.Scroll(body), width);
		}, I18n.L("打开扩展设置失败"));
	}
}
