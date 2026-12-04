using System;
using System.Globalization;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Shell;
using System.Windows.Threading;
using TipCL.Services;

namespace TipCL;

// 需求 7(2026-12-04,D-26):AI 入口只保留标题栏 AI 钮(右下角玻璃药丸已删),并纳入自定义 UI:
//   · 按住拖动超过 6px 即拾起;松手落在标题栏 → 停靠回标题栏原位;落在别处 → 悬浮在该位置(按窗口比例保存,缩放窗口跟随);
//   · 单击仍打开 AI 页(拖动不触发点击);右键「停靠回标题栏」;Ctrl+K 不变;
//   · 位置持久化到设置 ui_ai_button_dock:"titlebar"(默认)或 "float:fx,fy"(0~1 比例);
//   · 标题栏元素开关(shell.titlebar.ai)仍只控制显隐,停靠/悬浮两种状态都遵守。
public partial class MainWindow
{
	public const string AiDockKey = "ui_ai_button_dock";

	private Canvas? _aiFloat;

	private Panel? _aiDockPanel;

	private int _aiDockIndex;

	private bool _aiPressed;

	private bool _aiDragging;

	private bool _aiSuppressClick;

	private Point _aiPressAt;

	private Point _aiGrab;

	private double _aiFx = double.NaN;

	private double _aiFy = double.NaN;

	/// <summary>AI 钮当前是否悬浮(不在标题栏里)。</summary>
	public bool AiButtonFloating => _aiFloat != null && ReferenceEquals(AiBtn.Parent, _aiFloat);

	private void InitAiDock()
	{
		_aiDockPanel = AiBtn.Parent as Panel;
		_aiDockIndex = (_aiDockPanel != null) ? Math.Max(0, _aiDockPanel.Children.IndexOf(AiBtn)) : 0;
		// 悬浮层铺满整窗(含标题栏行),无背景 → 只有 AI 钮本身接鼠标,不挡页面
		_aiFloat = new Canvas { ClipToBounds = true };
		Grid.SetRow(_aiFloat, 0);
		Grid.SetRowSpan(_aiFloat, 2);
		ContentLayer.Children.Add(_aiFloat);
		Panel.SetZIndex(_aiFloat, 50);
		// 悬浮在标题栏区域时也要能点到(WindowChrome 的标题栏默认吞掉命中)
		WindowChrome.SetIsHitTestVisibleInChrome(AiBtn, true);
		AiBtn.PreviewMouseLeftButtonDown += OnAiPress;
		AiBtn.PreviewMouseMove += OnAiMove;
		AiBtn.PreviewMouseLeftButtonUp += OnAiRelease;
		AiBtn.LostMouseCapture += delegate
		{
			if (_aiDragging && !AiBtn.IsMouseCaptured && Mouse.LeftButton != MouseButtonState.Pressed)
			{
				_aiDragging = false;
				_aiPressed = false;
			}
		};
		ContextMenu cm = new ContextMenu();
		MenuItem dock = new MenuItem { Header = I18n.L("停靠回标题栏") };
		dock.Click += delegate
		{
			DockAiButton(save: true);
		};
		MenuItem open = new MenuItem { Header = I18n.L("打开 AI 助手") };
		open.Click += delegate
		{
			Navigate("ai");
		};
		cm.Items.Add(open);
		cm.Items.Add(dock);
		cm.Opened += delegate
		{
			dock.IsEnabled = AiButtonFloating;
		};
		AiBtn.ContextMenu = cm;
		_aiFloat.SizeChanged += delegate
		{
			if (AiButtonFloating)
			{
				PlaceAiByFraction();
			}
		};
	}

	/// <summary>拖动刚结束时吞掉随之而来的 Click。</summary>
	private bool AiClickSuppressed()
	{
		return _aiSuppressClick;
	}

	private void OnAiPress(object sender, MouseButtonEventArgs e)
	{
		_aiPressed = true;
		_aiDragging = false;
		_aiPressAt = e.GetPosition(this);
		_aiGrab = e.GetPosition(AiBtn);
	}

	private void OnAiMove(object sender, MouseEventArgs e)
	{
		if (!_aiPressed || e.LeftButton != MouseButtonState.Pressed || _aiFloat == null)
		{
			return;
		}
		if (!_aiDragging)
		{
			Vector d = e.GetPosition(this) - _aiPressAt;
			if (Math.Abs(d.X) < 6.0 && Math.Abs(d.Y) < 6.0)
			{
				return;
			}
			_aiDragging = true;
			FloatAiButtonAtCurrent();
			AiBtn.CaptureMouse();
		}
		Point p = e.GetPosition(_aiFloat);
		MoveAiTo(p.X - _aiGrab.X, p.Y - _aiGrab.Y);
		e.Handled = true;
	}

	private void OnAiRelease(object sender, MouseButtonEventArgs e)
	{
		bool wasDrag = _aiDragging;
		_aiPressed = false;
		_aiDragging = false;
		if (!wasDrag)
		{
			return;
		}
		AiBtn.ReleaseMouseCapture();
		e.Handled = true; // 不让 Button 把这次松手当 Click
		_aiSuppressClick = true;
		Dispatcher.BeginInvoke(DispatcherPriority.Background, (Action)delegate
		{
			_aiSuppressClick = false;
		});
		Point onBar = e.GetPosition(TopBar);
		if (onBar.Y >= 0.0 && onBar.Y <= TopBar.ActualHeight)
		{
			DockAiButton(save: true);
			return;
		}
		RememberAiFraction();
		_ = SaveAiDockAsync(string.Format(CultureInfo.InvariantCulture, "float:{0:0.####},{1:0.####}", _aiFx, _aiFy));
	}

	/// <summary>把 AI 钮从标题栏摘下放进悬浮层,屏幕位置保持不变。</summary>
	private void FloatAiButtonAtCurrent()
	{
		if (_aiFloat == null || AiButtonFloating)
		{
			return;
		}
		Point at = new Point(0.0, 0.0);
		try
		{
			at = AiBtn.TranslatePoint(new Point(0.0, 0.0), _aiFloat);
		}
		catch
		{
		}
		(AiBtn.Parent as Panel)?.Children.Remove(AiBtn);
		_aiFloat.Children.Add(AiBtn);
		MoveAiTo(at.X, at.Y);
	}

	private void MoveAiTo(double x, double y)
	{
		if (_aiFloat == null)
		{
			return;
		}
		double w = Math.Max(1.0, AiBtn.ActualWidth);
		double h = Math.Max(1.0, AiBtn.ActualHeight);
		double maxX = Math.Max(0.0, _aiFloat.ActualWidth - w - 4.0);
		double maxY = Math.Max(0.0, _aiFloat.ActualHeight - h - 4.0);
		Canvas.SetLeft(AiBtn, Math.Max(4.0, Math.Min(maxX, x)));
		Canvas.SetTop(AiBtn, Math.Max(4.0, Math.Min(maxY, y)));
	}

	private void RememberAiFraction()
	{
		if (_aiFloat == null)
		{
			return;
		}
		double rw = Math.Max(1.0, _aiFloat.ActualWidth - AiBtn.ActualWidth);
		double rh = Math.Max(1.0, _aiFloat.ActualHeight - AiBtn.ActualHeight);
		_aiFx = Clamp01(Canvas.GetLeft(AiBtn) / rw);
		_aiFy = Clamp01(Canvas.GetTop(AiBtn) / rh);
	}

	private void PlaceAiByFraction()
	{
		if (_aiFloat == null || double.IsNaN(_aiFx) || double.IsNaN(_aiFy))
		{
			return;
		}
		double rw = Math.Max(1.0, _aiFloat.ActualWidth - AiBtn.ActualWidth);
		double rh = Math.Max(1.0, _aiFloat.ActualHeight - AiBtn.ActualHeight);
		MoveAiTo(_aiFx * rw, _aiFy * rh);
	}

	private static double Clamp01(double v)
	{
		return (double.IsNaN(v) || v < 0.0) ? 0.0 : ((v > 1.0) ? 1.0 : v);
	}

	/// <summary>停靠回标题栏原位(主题钮左边)。设置页「自定义 UI → 标题栏」也调用它。</summary>
	public void DockAiButton(bool save)
	{
		if (_aiDockPanel == null)
		{
			return;
		}
		if (!ReferenceEquals(AiBtn.Parent, _aiDockPanel))
		{
			(AiBtn.Parent as Panel)?.Children.Remove(AiBtn);
			AiBtn.ClearValue(Canvas.LeftProperty);
			AiBtn.ClearValue(Canvas.TopProperty);
			_aiDockPanel.Children.Insert(Math.Min(_aiDockIndex, _aiDockPanel.Children.Count), AiBtn);
		}
		_aiFx = _aiFy = double.NaN;
		if (save)
		{
			_ = SaveAiDockAsync("titlebar");
		}
	}

	/// <summary>解析 ui_ai_button_dock;非法值一律当停靠。</summary>
	public static bool TryParseAiFloat(string? v, out double fx, out double fy)
	{
		fx = fy = double.NaN;
		v = (v ?? "").Trim();
		if (!v.StartsWith("float:", StringComparison.OrdinalIgnoreCase))
		{
			return false;
		}
		string[] parts = v.Substring(6).Split(',');
		if (parts.Length != 2 || !double.TryParse(parts[0], NumberStyles.Float, CultureInfo.InvariantCulture, out fx) || !double.TryParse(parts[1], NumberStyles.Float, CultureInfo.InvariantCulture, out fy))
		{
			fx = fy = double.NaN;
			return false;
		}
		fx = Clamp01(fx);
		fy = Clamp01(fy);
		return true;
	}

	private async Task LoadAiDockAsync()
	{
		if (!AppServices.Ready || _aiFloat == null)
		{
			return;
		}
		string v = (await AppServices.Client.TryCallAsync("get_setting", new
		{
			key = AiDockKey,
			@default = "titlebar"
		}, "titlebar")) ?? "titlebar";
		if (!TryParseAiFloat(v, out double fx, out double fy))
		{
			DockAiButton(save: false);
			return;
		}
		FloatAiButtonAtCurrent();
		_aiFx = fx;
		_aiFy = fy;
		// 等悬浮层与按钮量好尺寸再按比例摆
		_ = Dispatcher.BeginInvoke(DispatcherPriority.Loaded, (Action)PlaceAiByFraction);
	}

	private static async Task SaveAiDockAsync(string value)
	{
		try
		{
			if (!AppServices.Ready)
			{
				return;
			}
			await AppServices.Client.MutateAsync("update_settings", new
			{
				settings = new
				{
					ui_ai_button_dock = value
				}
			});
		}
		catch
		{
		}
	}
}
