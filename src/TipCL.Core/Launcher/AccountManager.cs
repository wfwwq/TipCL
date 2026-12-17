// 来源: Windows 版参考仓库 src/TipCL/Core/Launcher/AccountManager.cs（M1-A4 搬运，仅改跨平台适配；Win32/DPAPI 分支由 Utils.IS_WINDOWS 运行时守卫）
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using TipCL.Core.Platform;
using Modules = TipCL.Core.Plugins.BusinessServices;

namespace TipCL.Core.Launcher;

public class AccountManager
{
	public List<object> accounts = new List<object>();

	public object active;

	public readonly object _sync = new object();

	// P1:accounts.json 解析失败时不能当成「空表」继续跑 —— 下一次 Save 会把原文件覆盖成空表，
	// refresh token 就静默丢了。这里记住加载失败状态，Save 见到它直接拒绝写盘。
	private bool _load_failed;

	/// <summary>本次加载是否因文件损坏/读不了而失败（此时 <see cref="Save"/> 会拒绝写盘）。</summary>
	public bool LoadFailed => _load_failed;

	public static Func<PyDict, PyDict> MicrosoftRefreshHook = DefaultMicrosoftRefresh;

	public static Func<PyDict, PyDict> AuthlibRefreshHook = Authlib.Refresh;

	public static Func<PyDict, PyDict> Nide8RefreshHook = Nide8.Refresh;

	public AccountManager()
	{
		Load();
	}

	internal List<object> StatusRows()
	{
		var projection = Modules.Identity;
		var rows = new List<object>();
		foreach (object item in accounts)
		{
			var account = Py.D(item);
			rows.Add(projection.Row(account.Get("name"), account.Get("type"), account.Get("uuid"),
				account.Get("api"), Skin.AvatarUrl(account), Skin.BodyUrl(account), account.Get("skin_file"),
				Skin.SkinModel(account), Py.Eq(account.Get("name"), active)));
		}
		return rows;
	}

	public void Load()
	{
		// P1:区分「文件不存在」（首次运行，正常）和「文件在但解析不出来」（损坏，必须保护原文件）。
		// File.Exists 对无权限的文件也会返回 false，所以这里用「能不能打开」来判断是否真的存在。
		bool exists = AccountsFileExists();
		object obj = Utils.ReadJson(Auth.ACCOUNTS_FILE);
		PyDict pyDict = obj as PyDict;
		if (pyDict == null || (pyDict.ContainsKey("accounts") && !(pyDict["accounts"] is List<object>)))
		{
			_load_failed = exists;
			if (exists)
			{
				// 保留磁盘上的损坏文件不动：清空内存里的账号表，但 Save 会拒绝覆盖它。
				Utils.log.Warning("accounts.json 解析失败，已保留原文件；本次不会写回，避免覆盖掉账号与 refresh token。"); // i18n:ignore(启动器诊断日志，不进界面文案；用户看到的是 Save 抛出的 AuthError)
				accounts = new List<object>();
				active = null;
				return;
			}
			pyDict = new PyDict();
		}
		_load_failed = false;
		List<object> source = (pyDict.Get("accounts", new List<object>()) as List<object>) ?? new List<object>();
		accounts = source.Where((object a) => a is PyDict).Select<object, object>((Func<object, object>)((object a) => Auth.OpenAccount((PyDict)a))).ToList();
		active = pyDict["active"];
	}

	private static bool AccountsFileExists()
	{
		try
		{
			using (File.OpenRead(Auth.ACCOUNTS_FILE))
			{
			}
			return true;
		}
		catch (FileNotFoundException)
		{
			return false;
		}
		catch (DirectoryNotFoundException)
		{
			return false;
		}
		catch (Exception)
		{
			// 文件存在但读不了（无权限/是目录）：按「存在」处理，宁可拒绝保存也不覆盖。
			return true;
		}
	}

	public void Save()
	{
		// P1:加载时发现文件损坏就拒绝写回。否则空表会把损坏文件（里面还有 refresh token）整个覆盖掉。
		if (_load_failed)
		{
			// 用户可见文案：套 I18nCore.Tr，切到英文界面时能取到词表里的译文（词表没有时回落到原文，行为不变）。
			throw new AuthError(I18nCore.Tr("accounts.json 解析失败，为保护已有账号与 refresh token 已拒绝写回；请先备份并修复该文件。"));
		}
		List<object> list = ((IEnumerable<object>)accounts).Select((Func<object, object>)((object a) => Auth.SealAccount((PyDict)a))).ToList();
		// 覆盖前留一份上一版（.bak）：即使这次保存因为程序 bug 写坏了，也还能从备份里找回 refresh token。
		string path = Auth.ACCOUNTS_FILE;
		try
		{
			if (File.Exists(path))
			{
				File.Copy(path, path + ".bak", overwrite: true);
				// 备份里同样只有令牌引用，但仍然是账号文件，Unix 上按 600 收紧。
				UnixPerms.OwnerOnly(path + ".bak");
			}
		}
		catch (Exception e)
		{
			Utils.log.Warning("备份 accounts.json 失败（继续保存）: %s", Py.ExcStr(e)); // i18n:ignore(启动器诊断日志，不进界面文案)
		}
		Utils.WriteJson(path, PyDict.Of("active", active, "accounts", list));
		Auth._restrict_accounts_file();
	}

	public PyDict AddAccount(PyDict account)
	{
		_remove_stored_secrets(account["name"]);
		accounts = accounts.Where((object a) => !Py.Eq(((PyDict)a)["name"], account["name"])).ToList();
		accounts.Add(account);
		active = account.Req("name");
		Save();
		return account;
	}

	public void RemoveAccount(object name)
	{
		_remove_stored_secrets(name);
		PyDict account = GetAccount(name);
		if (account != null && Py.Truthy(account["skin_file"]))
		{
			Skin.RemoveSkin(account);
		}
		accounts = accounts.Where((object a) => !Py.Eq(((PyDict)a)["name"], name)).ToList();
		if (Py.Eq(active, name))
		{
			active = ((accounts.Count > 0) ? ((PyDict)accounts[0]).Req("name") : null);
		}
		Save();
	}

	private void _remove_stored_secrets(object name)
	{
		if (!Py.Truthy(name))
		{
			return;
		}
		object obj = Utils.ReadJson(Auth.ACCOUNTS_FILE, new PyDict());
		if (!Py.Truthy(obj))
		{
			obj = new PyDict();
		}
		if (!(obj is PyDict pyDict) || !(pyDict.Get("accounts", new List<object>()) is List<object> list))
		{
			return;
		}
		foreach (object item in list)
		{
			if (item is PyDict pyDict2 && Py.Eq(pyDict2["name"], name))
			{
				string[] tOKEN_KEYS = Auth._TOKEN_KEYS;
				foreach (string key in tOKEN_KEYS)
				{
					Auth._delete_keyring_reference(Py.Or(pyDict2[key], ""));
				}
			}
		}
	}

	public PyDict GetAccount(object name)
	{
		foreach (PyDict account in accounts)
		{
			if (Py.Eq(account["name"], name))
			{
				return account;
			}
		}
		return null;
	}

	public PyDict GetActive()
	{
		if (Py.Truthy(active))
		{
			PyDict account = GetAccount(active);
			if (account != null)
			{
				return account;
			}
		}
		return null;
	}

	public object SetActive(object name)
	{
		if (Py.Truthy(name) && GetAccount(name) != null)
		{
			active = name;
			Save();
		}
		return active;
	}

	public PyDict OfflineAccount(object username0, object skin0 = null)
	{
		string text = Py.Strip(Py.AsStr(username0, "strip"));
		if (text.Length == 0)
		{
			text = "Player";
		}
		string text2 = Py.Lower(Py.AsStr(Py.Or(skin0, "default"), "lower"));
		string text3 = ((text2 == "steve") ? "8667ba71-b85a-4004-af54-457a9734eed7" : ((!(text2 == "alex")) ? Utils.OfflineUuid(text) : "ec561538-f3fd-461d-a7c9-7aa354f5bba9"));
		return PyDict.Of("type", "offline", "name", text, "uuid", text3, "skin", text2);
	}

	private static PyDict DefaultMicrosoftRefresh(PyDict acc)
	{
		return new MicrosoftAuthenticator(Config.MsClientId()).Refresh(acc);
	}

	private static bool Expired(PyDict account)
	{
		return Py.Time() > Py.Float(Py.Or(account.Get("expires_at"), 0L));
	}

	public PyDict EnsureValid(PyDict account)
	{
		if (!Py.Truthy(account))
		{
			return account;
		}
		object a = account.Get("type");
		if (Py.Eq(a, "nide8"))
		{
			if (!Expired(account) && Py.Truthy(account.Get("access_token")))
			{
				return account;
			}
			Func<PyDict, PyDict> func = Nide8RefreshHook ?? new Func<PyDict, PyDict>(Nide8.Refresh);
			return AddAccount(func(account));
		}
		if (Py.Eq(a, "authlib"))
		{
			if (!Expired(account) && Py.Truthy(account.Get("access_token")))
			{
				return account;
			}
			Func<PyDict, PyDict> func2 = AuthlibRefreshHook ?? new Func<PyDict, PyDict>(Authlib.Refresh);
			return AddAccount(func2(account));
		}
		if (!Py.Eq(a, "microsoft"))
		{
			return account;
		}
		if (!Expired(account) && Py.Truthy(account.Get("access_token")))
		{
			return account;
		}
		if (!Py.Truthy(account.Get("refresh_token")))
		{
			throw new AuthError("正版令牌已过期且无法刷新，请重新登录。");
		}
		Func<PyDict, PyDict> obj = MicrosoftRefreshHook ?? new Func<PyDict, PyDict>(DefaultMicrosoftRefresh);
		object originalName = account.Get("name");
		PyDict pyDict = obj(new PyDict(account));
		if (!Py.Eq(pyDict.Req("name"), originalName))
		{
			if (GetAccount(pyDict["name"]) != null)
			{
				throw new AuthError("刷新后的角色名与已有账号冲突，请先处理同名账号。");
			}
			_remove_stored_secrets(originalName);
			accounts = accounts.Where((object obj2) => !Py.Eq(((PyDict)obj2).Get("name"), originalName)).ToList();
		}
		account.Update(pyDict);
		return AddAccount(account);
	}

	public PyDict LaunchProps(PyDict account)
	{
		object a = account.Get("type");
		if (Py.Eq(a, "microsoft"))
		{
			return PyDict.Of("name", account.Req("name"), "uuid", Utils.DashedUuid(Py.Str(Py.Or(account.Get("uuid"), ""))), "token", Py.Or(account.Get("access_token"), "0"), "user_type", "msa", "xuid", Py.Or(account.Get("xuid"), ""));
		}
		if (Py.Eq(a, "authlib"))
		{
			return PyDict.Of("name", account.Get("name", "Player"), "uuid", Utils.DashedUuid(Py.Str(Py.Or(account.Get("uuid"), ""))), "token", Py.Or(account.Get("access_token"), "0"), "user_type", "mojang", "xuid", "", "authlib_api", Py.Or(account.Get("api"), ""));
		}
		if (Py.Eq(a, "nide8"))
		{
			return PyDict.Of("name", account.Get("name", "Player"), "uuid", Utils.DashedUuid(Py.Str(Py.Or(account.Get("uuid"), ""))), "token", Py.Or(account.Get("access_token"), "0"), "user_type", "mojang", "xuid", "", "nide8_id", Py.Or(account.Get("server_id"), ""));
		}
		return OfflineProps(account);
	}

	internal static PyDict OfflineProps(PyDict account)
	{
		object obj = account.Get("name", "Player");
		return PyDict.Of("name", obj, "uuid", Py.Or(Utils.DashedUuid(Py.Str(Py.Or(account.Get("uuid"), ""))), Utils.OfflineUuid(Py.Str(obj))), "token", "0", "user_type", "legacy", "xuid", "", "skin_file", Py.Or(account.Get("skin_file"), ""), "skin_model", Py.Or(account.Get("skin_model"), ""));
	}
}
