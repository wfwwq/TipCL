using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace TipCL.Tests;

/// <summary>
/// Both update feeds are published together. A 1.4.0 build may temporarily retain the exact
/// 1.3.0 release until real binaries are available. These file pins are independent of asset hashes.
/// </summary>
internal readonly record struct ReleaseManifestPair(string Windows, string Linux)
{
    private const string WindowsFile130 = "479751a52f7e38f0824029a9dd6b736771f5b3f9c743248906a8ff8db91a2568";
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
        bool staging = runtime == "1.4.0" &&
            Fingerprint(Windows) == WindowsFile130 && Fingerprint(Linux) == LinuxFile130;
        string version = staging ? "1.3.0" : runtime;
        string? win = ArtifactHash(Windows, version, "TipCL.exe");
        string? linux = ArtifactHash(Linux, version, "TipCL-linux-x64.AppImage");
        if (win == null || linux == null || win == linux) return false;

        // Changing only the version and URL is not a backfill of actual 1.4.0 binaries.
        return version != "1.4.0" ||
            (win is not (WindowsAsset130 or LinuxAsset130) && linux is not (WindowsAsset130 or LinuxAsset130));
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
