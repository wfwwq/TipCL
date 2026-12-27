using System.IO;
using System.Text;

namespace TipCL.Core.Launcher;

internal static class WorldLevelFormat
{
    // A Java mod can have its own db/ directory. Recognize the standard gzip
    // or big-endian Java NBT header before routing such a save to Bedrock.
    internal static bool HasJavaHeader(Stream level, long length)
    {
        using var reader = new BinaryReader(level, Encoding.UTF8, leaveOpen: true);
        byte[] header = reader.ReadBytes(9);
        if (header.Length < 4) return false;
        if (header[0] == 0x1f && header[1] == 0x8b && header[2] == 8) return true;
        if (header[0] != 10) return false;
        // Bedrock storage version 10 also starts 0A 00 00 00, followed by a
        // little-endian payload length and the root tag, not a Java root name.
        if (header.Length == 9 && header[1] == 0 && header[2] == 0 && header[3] == 0 && header[8] == 10)
        {
            long count = header[4] | ((long)header[5] << 8) | ((long)header[6] << 16) | ((long)header[7] << 24);
            if (count == length - 8) return false;
        }
        return ((header[1] << 8) | header[2]) <= length - 4;
    }
}
