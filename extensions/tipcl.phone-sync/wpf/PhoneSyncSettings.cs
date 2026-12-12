using System;
using System.Collections.Generic;
using System.Threading.Tasks;
using System.Windows.Controls;
using TipCL.Core.Launcher.Sync;
using TipCL.Services;

namespace TipCL.Pages;

public sealed class PhoneSyncSettings : Border
{
	public PhoneSyncSettings()
    {
        TipCL.Core.Plugins.ServiceLifetime.Phone.Connected = () => PhoneLink.Current != null;
        Child = BuildPhoneSyncCard();
    }

	/// <summary>设置页「手机同步」卡片：填手机地址（或 USB）、输入配对码连接，然后打开同步面板。</summary>
	private Border BuildPhoneSyncCard()
	{
		TextBox addr = Ui.Input(I18n.L("手机 IP，如 192.168.1.23"), PhoneLink.LastAddress, 200.0);
		PasswordBox code = Ui.Pw(90.0);
		code.ToolTip = I18n.L("配对码");
		TextBlock status = Ui.Muted("");
		status.TextWrapping = System.Windows.TextWrapping.Wrap;
		Button open = null;
		void Refresh(string msg = null)
		{
			PhoneClient.Info info = PhoneLink.CurrentInfo;
			status.Text = msg ?? (info != null ? I18n.L("已连接") + " " + info.Device + (string.IsNullOrEmpty(info.Android) ? "" : " · Android " + info.Android) : I18n.L("未连接"));
			open.IsEnabled = PhoneLink.Current != null;
		}
		async Task Connect(Func<PhoneClient.Info> f)
		{
			using var activity = TipCL.Core.Plugins.ServiceLifetime.Phone.Enter();
			if (code.Password.Trim().Length == 0)
			{
				Refresh(I18n.L("请输入手机上显示的 6 位配对码"));
				return;
			}
			Refresh(I18n.L("正在连接…"));
			try
			{
				await Task.Run(f);
				Refresh();
			}
			catch (Exception e)
			{
				PhoneLink.Disconnect();
				Refresh(e.Message);
			}
		}
		Button connect = Ui.Btn(I18n.L("连接"), BtnKind.Primary, delegate
		{
			string a = addr.Text;
			string t = code.Password;
			PageBase.Run(() => Connect(() => PhoneLink.Connect(a, t)));
		});
		Button usb = Ui.Btn(I18n.L("USB 自动连接"), BtnKind.Chip, delegate
		{
			string t = code.Password;
			PageBase.Run(() => Connect(() => PhoneLink.ConnectUsb(t)));
		});
		Button disconnect = Ui.Btn(I18n.L("断开"), BtnKind.Chip, delegate
		{
			PhoneLink.Disconnect();
			code.Clear();
			Refresh();
		});
		open = Ui.Btn(I18n.L("打开同步面板"), BtnKind.Normal, delegate
		{
			PageBase.Run(PhoneSyncPanel.ShowAsync, I18n.L("同步失败"));
		});
		Refresh();
		return Ui.Card(Ui.V(4.0, Ui.Field(I18n.L("连接手机"), Ui.H(8.0, addr.VCenter(), code.VCenter(), connect.VCenter(), usb.VCenter()), I18n.L("实验功能：需兼容 TipCL 同步协议的手机端。请仅在可信局域网填写手机 IP 和配对码；USB 需 adb。")), Ui.Field("", Ui.H(8.0, open.VCenter(), disconnect.VCenter(), status.VCenter()))));
	}
}
