using TipCL.Core;
using TipCL.Core.Plugins;
using Xunit;

namespace TipCL.Tests.Core;

public sealed class PluginFractionalRangeTests
{
    [Theory]
    [InlineData("number")]
    [InlineData("slider")]
    public void ExplicitRangeIsHonoredEvenWhenTheRangeIsSmall(string type)
    {
        var field = PluginSettingsSchema.NormalizeField(PyDict.Of("key","gain","type",type,"min",0.0,"max",2e-10));
        Assert.Equal(0.0, PluginSettingsSchema.Coerce(field, 0.0));
        Assert.Equal(1e-10, PluginSettingsSchema.Coerce(field, 1e-10));
        Assert.Equal(2e-10, PluginSettingsSchema.Coerce(field, 2e-10));
        Assert.Throws<PluginSchemaException>(() => PluginSettingsSchema.Coerce(field, -2e-10));
        Assert.Throws<PluginSchemaException>(() => PluginSettingsSchema.Coerce(field, 6e-10));
    }
}
