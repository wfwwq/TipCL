// P1 回归:accounts.json 解析失败时不能被当成空表、更不能在下一次保存时把原文件覆盖成空表。
// 这里用独立临时数据根(不碰 TestIsolation 给整个程序集的那份共享根),所以挂 GlobalStateCollection 串行。
using System;
using System.IO;
using System.Text;
using TipCL.Core.Launcher;
using Xunit;

namespace TipCL.Tests.Core;

[Collection(TipCL.Tests.GlobalStateCollection.Name)]
public class AccountManagerLoadTests : IDisposable
{
    private readonly string _root;
    private readonly string _prevRoot;

    public AccountManagerLoadTests()
    {
        _prevRoot = Utils.ROOT;
        _root = Path.Combine(Path.GetTempPath(), "tipcl-acct-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(_root);
        Utils.SetRoot(_root);
    }

    public void Dispose()
    {
        Utils.SetRoot(_prevRoot);
        try { Directory.Delete(_root, recursive: true); }
        catch (Exception) { }
    }

    [Fact]
    public void CorruptAccountsFile_IsKeptAndSaveIsRefused()
    {
        string path = Path.Combine(_root, "accounts.json");
        const string corrupt = "{ \"accounts\": [ {\"name\": \"Steve\", \"type\": \"offline\"} ";
        File.WriteAllText(path, corrupt, new UTF8Encoding(encoderShouldEmitUTF8Identifier: false));

        AccountManager manager = new AccountManager();

        Assert.True(manager.LoadFailed);
        Assert.Empty(manager.accounts);
        // 保存必须被拒绝:否则空表会把损坏文件(里面可能还有 refresh token)覆盖掉。
        Assert.Throws<AuthError>(() => manager.Save());
        Assert.Equal(corrupt, File.ReadAllText(path));
        Assert.False(File.Exists(path + ".bak"));
    }

    [Fact]
    public void HealthyAccountsFile_LoadsAndKeepsABackupOnSave()
    {
        string path = Path.Combine(_root, "accounts.json");
        const string original = "{\"accounts\": [{\"type\": \"offline\", \"name\": \"Steve\"}], \"active\": \"Steve\"}";
        File.WriteAllText(path, original, new UTF8Encoding(encoderShouldEmitUTF8Identifier: false));

        AccountManager manager = new AccountManager();

        Assert.False(manager.LoadFailed);
        Assert.Single(manager.accounts);
        Assert.Equal("Steve", manager.active as string);

        manager.Save();

        // 保存前先留一份上一版,坏文件不会成为唯一副本。
        Assert.True(File.Exists(path + ".bak"));
        Assert.Equal(original, File.ReadAllText(path + ".bak"));
        Assert.False(manager.LoadFailed);
    }
}
