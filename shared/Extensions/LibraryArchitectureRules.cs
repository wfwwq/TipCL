namespace TipCL.Core.Launcher;

// Keep metadata aliases within the same machine architecture. The installer and
// launch classpath both consume Utils.CheckRules, so neither can skip a library
// that the other would need. Non-Linux metadata keeps its existing exact match.
internal static class LibraryArchitectureRules
{
    internal static bool Matches(string os, string architecture, object declared)
    {
        if (Py.Eq(declared, architecture)) return true;
        if (os != "linux" || declared is not string alias) return false;
        return architecture switch
        {
            "x64" => alias is "x86_64" or "amd64",
            "x86" => alias is "i386" or "i686",
            "arm64" => alias is "aarch64",
            _ => false
        };
    }
}
