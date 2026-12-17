// 来源: Windows 版参考仓库 src/TipCL/Core/Launcher/（M3-C0 搬运，仅改跨平台适配；Windows 专属 API 用 Utils.IS_WINDOWS 运行时守卫）
using System;
using System.IO;
using System.Runtime.InteropServices;

namespace TipCL.Core.Launcher;

public static partial class GlobalMods
{
	[DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
	private static extern bool CreateSymbolicLinkW(string lpSymlinkFileName, string lpTargetFileName, int dwFlags);

	private static bool TryLink(string dest, string source)
	{
		if (Utils.IS_WINDOWS) return CreateSymbolicLinkW(dest, source, 2);
		try
		{
			File.CreateSymbolicLink(dest, source);
			return true;
		}
		catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or PlatformNotSupportedException)
		{
			return false;
		}
	}
}
