// F5：重复离线用户名是「合并到同名账号」，不是「新增」，界面不能再提示「已添加」。
// 这里锁 API 侧的事实来源：第二次添加要报 existed=true，账号列表仍只有一行。
using System;
using System.Collections.Generic;
using System.Threading.Tasks;
using TipCL.App.Common;
using TipCL.Core;
using Xunit;

namespace TipCL.Tests.App;

public class AccountDuplicateMergeTests
{
    private readonly IApi _api = InProcessApi.Instance;

    [Fact]
    public Task AddingTheSameOfflineNameTwice_ReportsMergedInsteadOfAdded() => TestApp.RunAsync(async () =>
    {
        string name = "c3dup-" + Guid.NewGuid().ToString("N").Substring(0, 8);
        try
        {
            var first = await _api.CallAsync<PyDict>("add_offline_account",
                new PyDict { ["username"] = name, ["skin"] = "default" });
            Assert.False(Py.Truthy(first!.Get("existed")));

            var second = await _api.CallAsync<PyDict>("add_offline_account",
                new PyDict { ["username"] = name, ["skin"] = "steve" });
            Assert.Equal(name, Py.S(second!.Get("name")));
            Assert.True(Py.Truthy(second.Get("existed")), "重复用户名必须报告为合并到同名账号");

            var rows = await _api.CallAsync<List<object>>("get_account_rows");
            Assert.Single(rows!, r => Py.S(Py.D(r).Get("name")) == name);
        }
        finally
        {
            await _api.CallAsync<object>("remove_account", new PyDict { ["name"] = name });
        }
    });
}
