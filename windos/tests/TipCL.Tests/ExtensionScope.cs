using System;
using System.Reflection;
using TipCL.Core.Plugins;

namespace TipCL.Tests;

internal static class ExtensionScope
{
    internal static IDisposable Use(params Assembly[] assemblies)
    {
        // The net48 host defines framework shims (ModuleInitializerAttribute,
        // etc.). Making all host internals visible to a net8 test runner would
        // conflict with the BCL. Keep this one test seam internal.
        var method = typeof(ExtensionPacks).GetMethod("UseForTests", BindingFlags.NonPublic | BindingFlags.Static);
        return (IDisposable)method!.Invoke(null, new object[] { assemblies })!;
    }
}
