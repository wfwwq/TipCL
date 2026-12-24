using TipCL.Core;
using TipCL.Core.Plugins;
using Xunit;

namespace TipCL.Tests.Core;

public sealed class PluginNumericDefaultsTests
{
    [Theory]
    [InlineData("integer", null, "-1", -1L)]
    [InlineData("integer", "1.2", "5", 2L)]
    [InlineData("integer", null, "-1.2", -2L)]
    [InlineData("integer", "9007199254740992.1", null, 9007199254740993L)]
    [InlineData("integer", "-2", "10", -2L)]
    [InlineData("integer", null, null, 0L)]
    public void ImplicitIntegerDefaultIsAcceptedBySameField(string type, string? min, string? max, long expected)
    {
        var f = PluginSettingsSchema.NormalizeField(PyDict.Of("type", type, "key", "n", "min", min!, "max", max!));
        Assert.Equal(expected, f.Get("default"));
        Assert.Equal(expected, PluginSettingsSchema.Coerce(f, f.Get("default")));
    }

    [Fact]
    public void NegativeUpperLimitAlsoBoundsAnImplicitFractionalDefault()
    {
        var f = PluginSettingsSchema.NormalizeField(PyDict.Of("type", "number", "key", "n", "max", -3.5));
        Assert.Equal(-3.5, f.Get("default"));
        Assert.Equal(-3.5, PluginSettingsSchema.Coerce(f, f.Get("default")));
    }

    [Fact]
    public void IntervalContainingNoIntegerIsRejectedRatherThanDisplayingAnInvalidDefault()
    {
        Assert.Throws<PluginSchemaException>(() =>
            PluginSettingsSchema.NormalizeField(PyDict.Of("type", "integer", "key", "n", "min", 1.2, "max", 1.8)));
    }
}
