using TipCL.App.Common;
using TipCL.Core;
using TipCL.Core.Launcher;
using TipCL.Tests.Core;
using Xunit;

namespace TipCL.Tests.App;

[Collection(GlobalStateCollection.Name)]
public sealed class JavaPreferenceScopeTests
{
    [Theory]
    [InlineData("set_instance_java")]
    [InlineData("get_instance_java")]
    [InlineData("java_combo_options")]
    [InlineData("java_combo_label_for")]
    [InlineData("instance_java_label")]
    public async Task RemovedJavaTargetNeverReadsOrRewritesRoot(string method)
    {
        using var fixture = new ImportFixture();
        var api = InProcessApi.Instance;
        const string removed = "Removed", rootJava = "/root-choice/bin/java", changed = "/different/bin/java";
        string name = Instances.RootName(), metadata = Path.Combine(fixture.Game, ".instance.json");
        await api.CallAsync<object>("set_instance_java", new { name, java = rootJava });
        await api.CallAsync<object>("create_instance", new { name = removed });
        await api.CallAsync<object>("set_instance_java", new { name = removed, java = changed });
        Assert.Equal(changed, await api.CallAsync<string>("get_instance_java", new { name = removed }));
        await api.CallAsync<object>("delete_instance", new { name = removed });
        byte[] before = File.ReadAllBytes(metadata);
        var error = await Record.ExceptionAsync(() => api.CallAsync<object>(method, new
        {
            name = removed, instance = removed, java = changed, options = new[] { new { label = "root choice", value = rootJava } },
        }));
        Assert.Equal(before, File.ReadAllBytes(metadata));
        Assert.Equal(rootJava, await api.CallAsync<string>("get_instance_java", new { name }));
        Assert.False(Directory.Exists(Path.Combine(fixture.Game, removed)));
        Assert.IsType<InstanceError>(error);
    }
}
