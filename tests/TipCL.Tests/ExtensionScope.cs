using System;
using System.Reflection;
using TipCL.Core.Plugins;

namespace TipCL.Tests;

internal static class ExtensionScope
{
    internal static IDisposable Use(params Assembly[] assemblies)
    {
        return ExtensionPacks.UseForTests(assemblies);
    }
}
