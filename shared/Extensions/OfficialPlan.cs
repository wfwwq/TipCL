using System;
using System.IO;
using System.Text;

namespace TipCL.Core.Plugins;

/// <summary>Read a removable, pinned desktop policy. Never parse unverified bytes or reopen the file.</summary>
internal static class OfficialPlan
{
    internal static T Load<T>(string path, string sha256, Func<PyDict, T> parse, T fallback) where T : class
    {
        try
        {
            if ((File.GetAttributes(path) & FileAttributes.ReparsePoint) != 0 ||
                (File.GetAttributes(Path.GetDirectoryName(path)!) & FileAttributes.ReparsePoint) != 0)
                return fallback;
            using var stream = File.OpenRead(path);
            long length = stream.Length;
            if (length <= 0 || length > 65536) return fallback;
            using var reader = new BinaryReader(stream);
            byte[] bytes = reader.ReadBytes((int)length);
            if (bytes.Length != length || stream.Length != length || VerifiedPack.Hash(bytes) != sha256)
                return fallback;
            string json = new UTF8Encoding(false, true).GetString(bytes);
            ProviderManifest.CheckJson(json);
            return PyJson.Loads(json) is PyDict spec ? parse(spec) : fallback;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or
            System.Security.SecurityException or ValueError or ArgumentException)
        {
            return fallback;
        }
    }
}
