// F5(W)：重复离线用户名是「合并到同名账号」，不是「新增」，界面不能再提示「已添加」。
// 这里锁 W 后端的事实来源：第二次添加要报 existed=true，账号列表仍只有一行。
using System;
using System.Collections.Generic;
using System.Linq;
using TipCL.Core;
using Xunit;

namespace TipCL.Tests;

public sealed class AccountDuplicateMergeTests : IDisposable
{
	private readonly TestHome _home = new TestHome();

	public void Dispose()
	{
		_home.Dispose();
	}

	[Fact]
	public void AddingTheSameOfflineNameTwice_ReportsMergedInsteadOfAdded()
	{
		BackendApi api = new BackendApi(new EventBus());
		string name = "w5dup-" + Guid.NewGuid().ToString("N").Substring(0, 8);
		try
		{
			PyDict first = (PyDict)api.add_offline_account(name, "default");
			Assert.False(Py.Truthy(first.Get("existed")));

			PyDict second = (PyDict)api.add_offline_account(name, "steve");
			Assert.Equal(name, Py.S(second.Get("name")));
			Assert.True(Py.Truthy(second.Get("existed")), "重复用户名必须报告为合并到同名账号");

			List<object> rows = ((IEnumerable<object>)api.get_account_rows()).ToList();
			Assert.Single(rows, r => Py.S(Py.D(r).Get("name")) == name);
		}
		finally
		{
			api.remove_account(name);
		}
	}
}
