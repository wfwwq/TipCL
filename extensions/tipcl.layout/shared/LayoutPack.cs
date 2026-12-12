using TipCL.Core.Launcher.Ai;

namespace TipCL.Extensions;

/// <summary>Keep store and CLI access independent of UI type loading. All document editing runs in this pack.</summary>
internal sealed partial class LayoutPack : ILayoutAutomation
{
    private const int MaxBlocksPerPage = 512;
}
