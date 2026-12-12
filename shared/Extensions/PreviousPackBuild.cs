using System;
using System.Collections.Generic;

namespace TipCL.Core.Plugins;

// Display-only provenance for the previous public build. These digests can identify
// stale installs for migration, never satisfy VerifiedPack.Check or grant activation.
// Source: wfwwq/TipCL v1.4.0 SHA256SUMS, independently checked against all 12 archives.
internal static class PreviousPackBuild
{
    private static readonly Dictionary<string, string> ByFile = new Dictionary<string, string>(StringComparer.Ordinal)
    {
        ["tipcl.devtools-1.0.0-avalonia.tipclx"] = "80bf0808783f3b53ab8c95a06ec98c0c35a26eb5436a815e8c1873d7ac9fe835",
        ["tipcl.devtools-1.0.0-wpf.tipclx"] = "a9cc32a5ed74dfe9468cc41784f259b32f350f9f25bf53f94be4c7de1ed039f3",
        ["tipcl.layout-1.0.0-avalonia.tipclx"] = "41634bef879a58d592a605c4b09fea5a31212d1d0203ba5a32d5201a568f05f3",
        ["tipcl.layout-1.0.0-wpf.tipclx"] = "eed6116ab218197c8c564bd37833720c702d13f424c3254c6f25ff108e2566b1",
        ["tipcl.mcp-1.0.0-avalonia.tipclx"] = "1f29c528d37b14ff6dd5eb6ab3efb30f9335687c3232542e2dad4d442ba2e930",
        ["tipcl.mcp-1.0.0-wpf.tipclx"] = "b418abf9b0f429e1be35be2a752fa6f740318f92cf1e9593d1f13e770c955519",
        ["tipcl.phone-sync-1.0.0-avalonia.tipclx"] = "24addba7b49a727d66ecaad4a0ebcf15d67bc79eecac12d1744a6ade8d57da1a",
        ["tipcl.phone-sync-1.0.0-wpf.tipclx"] = "81a7313ec6ca975940d38a61b368240cec74c7b9938190a5ab9687655342750e",
        ["tipcl.timemachine-1.0.0-avalonia.tipclx"] = "84fb801c373c37088b3a7380feed7a1226726d308c86fabad6fad666c605b53d",
        ["tipcl.timemachine-1.0.0-wpf.tipclx"] = "3b8cc9bf8569d77b9b133813921fe7f038045130532686889a147e5bd216a003",
        ["tipcl.wallpaper-1.0.0-avalonia.tipclx"] = "ca505a8dcbf98eb56157d3bd9ae88792310448c5cd840169b6ec9751fc6454b9",
        ["tipcl.wallpaper-1.0.0-wpf.tipclx"] = "fdc340f5268d7116c653c038e027a8a86ca7974ad51df436b9ea7f8a199ca2ae",
    };

    internal static string Version(string id, string hash)
        => ByFile.TryGetValue(id + "-1.0.0-" + ExtensionPack.Target + ".tipclx", out string expected)
            && hash == expected ? "1.0.0" : "";
}
