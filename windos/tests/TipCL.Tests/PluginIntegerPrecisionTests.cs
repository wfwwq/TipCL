using System;
using TipCL.Core;
using TipCL.Core.Plugins;
using Xunit;

namespace TipCL.Tests;

public sealed class PluginIntegerPrecisionTests
{
    private static PluginManifest Manifest(PyDict field) =>
        PluginManifest.FromDict(PyDict.Of("id", "integer-fixture", "version", "1.0.0", "runtime", "node", "main", "unused.js", "config", PyDict.Of("number", field)));

    [Fact]
    public void ManifestChecksAdjacentLongBoundsExactly()
    {
        var min = Manifest(PyDict.Of("type", "integer", "min", 9007199254740993L));
        Assert.Throws<ValueError>(() => min.CoerceConfig("number", 9007199254740992L));
        Assert.Equal(9007199254740993L, min.CoerceConfig("number", 9007199254740993L));
        var max = Manifest(PyDict.Of("type", "integer", "max", 9007199254740992L));
        Assert.Throws<ValueError>(() => max.CoerceConfig("number", 9007199254740993L));
        Assert.Equal(9007199254740992L, max.CoerceConfig("number", 9007199254740992L));
    }

    [Theory]
    [InlineData("9223372036854775807", long.MaxValue)]
    [InlineData("-9223372036854775808", long.MinValue)]
    [InlineData("9007199254740993", 9007199254740993L)]
    [InlineData("1e3", 1000L)]
    [InlineData("10.0", 10L)]
    public void ValidIntegerTextPreservesExactLongInBothSettingsContracts(string raw, long expected)
    {
        var m = Manifest(PyDict.Of("type", "integer"));
        Assert.Equal(expected, m.CoerceConfig("number", raw));
        var field = PluginSettingsSchema.NormalizeField(PyDict.Of("key", "number", "type", "integer", "default", raw));
        Assert.Equal(expected, field.Get("default"));
        Assert.Equal(expected, PluginSettingsSchema.Coerce(field, raw));
    }

    [Theory]
    [InlineData("9223372036854775808")]
    [InlineData("-9223372036854775809")]
    [InlineData("1.5")]
    [InlineData("1e-1000")]
    [InlineData("NaN")]
    [InlineData("Infinity")]
    public void InvalidIntegerTextCannotRoundOrWrapIntoAnInteger(string raw)
    {
        var m = Manifest(PyDict.Of("type", "integer"));
        Assert.Throws<ValueError>(() => m.CoerceConfig("number", raw));
        var field = PluginSettingsSchema.NormalizeField(PyDict.Of("key", "number", "type", "integer"));
        Assert.Throws<PluginSchemaException>(() => PluginSettingsSchema.Coerce(field, raw));
    }

    [Fact]
    public void DynamicIntegerSettingPreservesRawLongDefaultAndBounds()
    {
        var f = PluginSettingsSchema.NormalizeField(PyDict.Of("key", "number", "type", "integer", "min", 9007199254740993L, "max", 9007199254740994L));
        Assert.Equal(9007199254740993L, f.Get("default"));
        Assert.Equal(9007199254740994L, PluginSettingsSchema.Coerce(f, 9007199254740994L));
        Assert.Throws<PluginSchemaException>(() => PluginSettingsSchema.Coerce(f, 9007199254740992L));
        Assert.Throws<PluginSchemaException>(() => PluginSettingsSchema.NormalizeField(PyDict.Of("key", "n", "type", "integer", "min", 9007199254740993L, "max", 9007199254740992L)));
    }

    [Fact]
    public void ManifestRejectsFractionalNumericValuesInsteadOfTruncating()
    {
        var m = Manifest(PyDict.Of("type", "integer"));
        Assert.Throws<ValueError>(() => m.CoerceConfig("number", 1.5));
        Assert.Equal(2L, m.CoerceConfig("number", 2.0));
    }

    [Fact]
    public void OrdinaryNumberFieldsStillSupportFractions()
    {
        var m = Manifest(PyDict.Of("type", "number", "min", 1.25, "max", 2.75));
        Assert.Equal(1.5, m.CoerceConfig("number", 1.5));
        var f = PluginSettingsSchema.NormalizeField(PyDict.Of("key", "n", "type", "number", "min", 1.25, "max", 2.75));
        Assert.Equal(1.5, PluginSettingsSchema.Coerce(f, "1.5"));
    }
    [Fact]
    public void WideIntegerSliderDoesNotLoseItsBoundsOrDefault()
    {
        var f = PluginSettingsSchema.NormalizeField(PyDict.Of("key", "n", "type", "slider", "integer", true,
            "min", 9007199254740993L, "max", 9007199254740995L, "default", 9007199254740993L));
        Assert.Equal(9007199254740993L, f.Get("min"));
        Assert.Equal(9007199254740995L, f.Get("max"));
        Assert.Equal(9007199254740993L, f.Get("default"));
        Assert.Equal(9007199254740994L, PluginSettingsSchema.Coerce(f, "9007199254740994"));
        var selector = typeof(PluginSettingsSchema).Assembly.GetType("TipCL.Core.Plugins.PluginInteger")!
            .GetMethod("NeedsTextSlider", System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.Static)!;
        Assert.True((bool)selector.Invoke(null, new object[] { f.Get("min"), f.Get("max"), f.Get("default") })!);
        var small = PluginSettingsSchema.NormalizeField(PyDict.Of("key", "n", "type", "slider", "integer", true, "min", 1L, "max", 10L));
        Assert.False((bool)selector.Invoke(null, new object[] { small.Get("min"), small.Get("max"), small.Get("default") })!);
        Assert.Equal(6L, PluginSettingsSchema.Coerce(small, "6"));
    }

}
