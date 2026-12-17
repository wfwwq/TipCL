using System;
using System.Runtime.InteropServices;

namespace TipCL.Core.Launcher;

public static partial class GlobalMods
{
	[DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
	private static extern bool CreateSymbolicLinkW(string lpSymlinkFileName, string lpTargetFileName, int dwFlags);

	private static bool TryLink(string dest, string source) =>
		Environment.OSVersion.Platform == PlatformID.Win32NT && CreateSymbolicLinkW(dest, source, 2);
}
