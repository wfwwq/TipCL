using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace TipCL.Tests;

/// <summary>
/// WPF can update from its own verified executable. Older Avalonia clients on different
/// platforms share one feed, so they must not all be offered a Linux AppImage.
/// </summary>
internal readonly record struct ReleaseManifestPair(string Windows, string Linux)
{
    internal const string WindowsAsset140 = "ee055d09baca528d5dededba6bea5b4ae8483b27f3df1c06a348637fef617e43";
    private const string LinuxFile130 = "35bb59ff36a89a97918088f1b1dd0d7110eb4d5b377e8f5e82e6e3e46c6c2c2d";
    internal const string WindowsAsset130 = "04b18e9ea6c5c7cdf0afceb2995399bde0b73b634c5b8961c24d887bd60852f1";
    internal const string LinuxAsset130 = "474402a0e99734fb4bb05d2faa23294999945fa8356d579f37465d59a88a1271";

    internal static ReleaseManifestPair Read(string root)
    {
        // Preserve any BOM; normalize only CRLF from Git checkouts, not spaces or final newlines.
        string Load(string file) => new UTF8Encoding(false, true).GetString(File.ReadAllBytes(Path.Combine(root, file)));
        return new(Load("update.json"), Load("update-linux.json"));
    }

    private static string Fingerprint(string text) =>
        Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(text.Replace("\r\n", "\n")))).ToLowerInvariant();

    internal bool Matches(string runtime)
    {
        if (string.IsNullOrWhiteSpace(runtime)) return false;
        bool published140 = runtime == "1.4.0";
        string? win = ArtifactHash(Windows, runtime, "TipCL.exe");
        string? linux = ArtifactHash(Linux, published140 ? "1.3.0" : runtime, "TipCL-linux-x64.AppImage");
        if (win == null || linux == null || win == linux) return false;

        // Check the actual WPF asset, not just a plausible digest. Keep the shared
        // legacy feed byte-for-byte pinned, allowing only Git checkout line endings.
        return !published140 || (win == WindowsAsset140 && linux == LinuxAsset130
            && Fingerprint(Linux) == LinuxFile130);
    }

    private static string? ArtifactHash(string text, string version, string name)
    {
        try
        {
            using var doc = JsonDocument.Parse(text);
            var root = doc.RootElement;
            if (root.ValueKind != JsonValueKind.Object ||
                root.EnumerateObject().Select(p => p.Name).Distinct().Count() != root.EnumerateObject().Count())
                return null;
            string? Field(string key) => root.TryGetProperty(key, out var value) && value.ValueKind == JsonValueKind.String
                ? value.GetString() : null;
            string? digest = Field("sha256");
            return Field("version") == version && !string.IsNullOrWhiteSpace(Field("notes")) &&
                Field("url") == $"https://github.com/wfwwq/TipCL/releases/download/v{version}/{name}" &&
                digest != null && Regex.IsMatch(digest, @"\A[0-9a-f]{64}\z") && digest.Any(c => c != digest[0])
                ? digest : null;
        }
        catch (JsonException)
        {
            return null;
        }
    }
}
