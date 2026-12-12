#nullable enable
using System;
using System.Threading;
using System.Threading.Tasks;
using TipCL.Core.Plugins;

namespace TipCL.Core.Launcher.Ai;

internal interface IPhoneAssistant
{
    bool Paired { get; }
    Task<string> ReadAsync(CancellationToken ct);
}

/// <summary>A dynamic read-only tool. The model never supplies a device, path, token or action.</summary>
internal static class PhoneTools
{
    internal const string Name = "phone_sync";
    private static readonly Lazy<IPhoneAssistant?> Assistant = new(() =>
        AdvancedExtensions.Create<IPhoneAssistant>(ExtensionPacks.PhoneSync, "TipCL.Core.Launcher.Sync.PhoneAssistant"));

    internal static bool Available => ExtensionPacks.IsEnabled(ExtensionPacks.PhoneSync)
        && Assistant.Value?.Paired == true;

    internal static object Schema() => PyDict.Of("type", "function", "function", PyDict.Of(
        "name", Name, "description", "经用户单次确认，仅查看当前已配对手机默认目录的存档数量及总大小。不能连接设备、传输或修改存档。",
        "parameters", PyDict.Of("type", "object", "properties", new PyDict(), "additionalProperties", false)));

    internal static Task<string> ReadAsync(PyDict args, CancellationToken ct) =>
        args.Count == 0 && Available
            ? Assistant.Value!.ReadAsync(ct)
            : Task.FromResult("permission_denied");
}
