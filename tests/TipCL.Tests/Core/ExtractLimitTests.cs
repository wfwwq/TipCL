// P2「解压无上限」:SafeExtractZip / SafeExtractTargz 以前对解压总量不设防 ——
// 几 MB 的 zip bomb 能解出几百 GB 写满磁盘;tar.gz 更是先把整包读进 List<byte[]> 再落盘。
// 现在两个入口都有总字节上限(默认 8 GiB,可用 maxBytes 收紧),tar 改成边解边写。
//
// 这里钉三件事:
//   1) 超限必须抛 ValueError 且**当场**停(写出去的文件不超过上限,不能先写满再报错);
//   2) 正常 tar.gz 解出来内容/权限位不变(Java 安装靠 bin/java 的可执行位);
//   3) 上限参数对 zip 与 tar 都生效。
using System;
using System.Formats.Tar;
using System.IO;
using System.IO.Compression;
using System.Text;
using TipCL.Core;
using TipCL.Core.Launcher;
using Xunit;

namespace TipCL.Tests.Core;

public class ExtractLimitTests : IDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "tipcl-extract-" + Guid.NewGuid().ToString("N"));

    public ExtractLimitTests()
    {
        Directory.CreateDirectory(_dir);
    }

    public void Dispose()
    {
        try
        {
            Directory.Delete(_dir, recursive: true);
        }
        catch (Exception)
        {
        }
    }

    [Fact]
    public void SafeExtractZip_StopsAtByteLimit()
    {
        string zip = Path.Combine(_dir, "bomb.zip");
        using (FileStream fs = File.Create(zip))
        using (ZipArchive archive = new ZipArchive(fs, ZipArchiveMode.Create))
        {
            ZipArchiveEntry entry = archive.CreateEntry("big.bin", CompressionLevel.SmallestSize);
            using Stream stream = entry.Open();
            stream.Write(new byte[2 * 1024 * 1024]);   // 2 MiB 全零,压缩后只有几 KB
        }

        string dest = Path.Combine(_dir, "zip-out");
        ValueError err = Assert.Throws<ValueError>(() => Utils.SafeExtractZip(zip, dest, maxBytes: 64 * 1024));
        Assert.Contains("上限", err.Message, StringComparison.Ordinal);
        string written = Path.Combine(dest, "big.bin");
        Assert.True(!File.Exists(written) || new FileInfo(written).Length <= 64 * 1024,
            "超限只该在写满之前中止,不能先把压缩炸弹整个写盘");
    }

    [Fact]
    public void SafeExtractTargz_StreamsContentAndKeepsMode()
    {
        byte[] bin = Fill(256 * 1024, 7);
        string tar = MakeTargz(("bin/java", bin, 493), ("release", Encoding.ASCII.GetBytes("JAVA_VERSION=21"), 420)); // 0755 / 0644
        string dest = Path.Combine(_dir, "tar-out");

        Utils.SafeExtractTargz(tar, dest);

        Assert.Equal(bin, File.ReadAllBytes(Path.Combine(dest, "bin", "java")));
        Assert.Equal("JAVA_VERSION=21", File.ReadAllText(Path.Combine(dest, "release")));
        if (!OperatingSystem.IsWindows())
        {
            // 0755 必须落到文件上,否则解出来的 bin/java 不可执行
            UnixFileMode mode = File.GetUnixFileMode(Path.Combine(dest, "bin", "java"));
            Assert.Equal(
                UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute |
                UnixFileMode.GroupRead | UnixFileMode.GroupExecute |
                UnixFileMode.OtherRead | UnixFileMode.OtherExecute,
                mode);
        }
    }

    [Fact]
    public void SafeExtractTargz_StopsAtByteLimit()
    {
        string tar = MakeTargz(("bin/java", Fill(512 * 1024, 3), 493));
        string dest = Path.Combine(_dir, "tar-bomb-out");

        ValueError err = Assert.Throws<ValueError>(() => Utils.SafeExtractTargz(tar, dest, maxBytes: 32 * 1024));
        Assert.Contains("上限", err.Message, StringComparison.Ordinal);
        string written = Path.Combine(dest, "bin", "java");
        Assert.True(!File.Exists(written) || new FileInfo(written).Length <= 32 * 1024,
            "超限只该在写满之前中止");
    }

    private static byte[] Fill(int size, byte value)
    {
        byte[] buffer = new byte[size];
        Array.Fill(buffer, value);
        return buffer;
    }

    private string MakeTargz(params (string Name, byte[] Data, int Mode)[] entries)
    {
        string path = Path.Combine(_dir, "case-" + Guid.NewGuid().ToString("N") + ".tar.gz");
        using FileStream fs = File.Create(path);
        using GZipStream gz = new GZipStream(fs, CompressionLevel.SmallestSize, leaveOpen: true);
        using (TarWriter writer = new TarWriter(gz, TarEntryFormat.Ustar, leaveOpen: true))
        {
            foreach ((string name, byte[] data, int mode) in entries)
            {
                UstarTarEntry entry = new UstarTarEntry(TarEntryType.RegularFile, name)
                {
                    DataStream = new MemoryStream(data),
                };
                entry.Mode = (UnixFileMode)mode;
                writer.WriteEntry(entry);
            }
        }
        return path;
    }
}
