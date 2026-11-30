// M4-H P5+（AI 服务层）：AI 自己的文件小工具（照 Windows 版 Launcher/Ai/AiFs.cs 搬运）。
// i18n:ignore-file —— 本文件的中文只出现在回给模型的工具结果 / 报错里(工具结果是数据,不是界面文案,
// 同 AiFsTools.cs 与 ToolRunner 既有口径)。
//
// 只做三件事：递归列目录（排序稳定）、按平台规矩读写文本、取 mtime。
// 检查点（Checkpoint）与产物（Artifacts）都靠它，所以单独成件而不是散在调用点里。
//
// AI-mem-safety：AI 改的是玩家的游戏目录，一次操作就可能碰到几百 MB 的日志。
// 所以这里立三条规矩：写整文件走「同目录临时文件 + 原子替换」；追加走流式追加流；读大文件只读尾部上限。
using System;
using System.Collections.Generic;
using System.IO;
using System.Text;
using TipCL.Core;

namespace TipCL.Core.Launcher.Ai;

/// <summary>AI 子系统内部的路径/文本工具。</summary>
internal static class AiFs
{
    /// <summary>整文件读取的上限（32 MB）。超过就报错让调用方改走 <see cref="ReadTextTail"/>：内存占用不该由文件大小决定。</summary>
    public const long MaxReadBytes = 32L * 1024 * 1024;

    /// <summary>单次追加的上限（16 MB）。超了直接报错：调用方本该分几次写，而不是让进程再拼一个更大的串。</summary>
    public const long MaxAppendBytes = 16L * 1024 * 1024;

    /// <summary>解码兜底用的代码页（GB18030 / GBK），与 Crash.ReadText 同一口径。</summary>
    private static readonly int[] CodePages = { 54936, 936 };

    /// <summary>递归列出目录下的全部条目（含目录本身），路径排序保证可复现。符号链接目录不跟进（防环）。</summary>
    public static List<string> RglobSorted(string dir)
    {
        var outp = new List<string>();
        if (LocalFs.IsDir(dir))
        {
            Walk(dir);
        }
        outp.Sort(ComparePaths);
        return outp;

        void Walk(string d)
        {
            foreach (string item in LocalFs.Children(d))
            {
                outp.Add(item);
                if (LocalFs.IsDir(item) && !SingleRoot.IsSymlink(item))
                {
                    Walk(item);
                }
            }
        }
    }

    /// <summary>按路径分段比较（Windows 下不区分大小写，与参考版一致）。</summary>
    public static int ComparePaths(string a, string b)
    {
        List<string> parts = new PPath(a).Parts;
        List<string> parts2 = new PPath(b).Parts;
        int n = Math.Min(parts.Count, parts2.Count);
        for (int i = 0; i < n; i++)
        {
            int cmp = Utils.IS_WINDOWS
                ? string.CompareOrdinal(parts[i].ToLowerInvariant(), parts2[i].ToLowerInvariant())
                : string.CompareOrdinal(parts[i], parts2[i]);
            if (cmp != 0)
            {
                return cmp;
            }
        }
        return parts.Count.CompareTo(parts2.Count);
    }

    /// <summary>
    /// 写文本（Windows 上把 \n 规整成 \r\n，与参考版一致；Linux 保持 \n）。
    /// 走临时文件 + 原子替换：直接写目标写到一半失败/断电，会在玩家配置上留下半个文件。
    /// </summary>
    public static void WriteText(string path, string text)
    {
        if (Utils.IS_WINDOWS)
        {
            text = (text ?? "").Replace("\n", "\r\n");
        }
        WriteBytesAtomic(path, new UTF8Encoding(false).GetBytes(text ?? ""));
    }

    /// <summary>整文件写入：同目录临时文件落盘后原子替换目标。</summary>
    public static void WriteBytesAtomic(string path, byte[] bytes)
    {
        string abs = PPath.Abs(path);
        string tmp = WriteTempBytes(abs, bytes);
        try
        {
            ReplaceAtomic(tmp, abs);
        }
        finally
        {
            TryDelete(tmp);
        }
    }

    /// <summary>把字节写到目标同目录的临时文件（此时目标还没动），返回临时文件路径。同目录才能保证 rename 是同盘原子操作。</summary>
    public static string WriteTempBytes(string target, byte[] bytes)
    {
        string tmp = TempPathFor(target, ".tmp");
        try
        {
            using (var fs = new FileStream(tmp, FileMode.Create, FileAccess.Write, FileShare.None))
            {
                fs.Write(bytes, 0, bytes.Length);
                // 先落盘再改名：否则断电后 rename 可能已经生效、内容却还只在页缓存里。
                fs.Flush(flushToDisk: true);
            }
            return tmp;
        }
        catch (Exception)
        {
            TryDelete(tmp);
            throw;
        }
    }

    /// <summary>在目标同目录占一个临时文件名（文件已建好、内容为空），供调用方写入后交给 <see cref="ReplaceAtomic"/>。</summary>
    public static string TempPathFor(string target, string suffix)
    {
        string abs = PPath.Abs(target);
        string dir = Path.GetDirectoryName(abs)!;
        Directory.CreateDirectory(dir);
        // 临时名里带原文件名便于排查；截短到 64 字，免得长文件名再加 guid 撞上 255 字节的 NAME_MAX。
        string name = Path.GetFileName(abs);
        if (name.Length > 64)
        {
            name = name.Substring(0, 64);
        }
        return Utils.MkStemp("." + name + ".", suffix, dir);
    }

    /// <summary>
    /// 原子替换：临时文件一步变成目标，中间没有「目标不存在」或「目标只写了一半」的窗口。
    /// 不走 Utils.OsReplace 的 Linux 分支——它是「先删目标再改名」，中间目标真的会消失；
    /// File.Move(overwrite) 在 Unix 上就是 rename(2)，Windows 上仍走 MoveFileEx(REPLACE_EXISTING)。
    /// </summary>
    public static void ReplaceAtomic(string tmp, string target)
    {
        string abs = PPath.Abs(target);
        if (Utils.IS_WINDOWS)
        {
            Utils.OsReplace(PPath.Abs(tmp), abs);
        }
        else
        {
            File.Move(PPath.Abs(tmp), abs, overwrite: true);
        }
    }

    /// <summary>删临时文件；删不掉不算错（结果已经拿到了，残留的临时文件由下次覆盖）。</summary>
    public static void TryDelete(string path)
    {
        try
        {
            if (File.Exists(path))
            {
                File.Delete(path);
            }
        }
        catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException)
        {
        }
    }

    /// <summary>
    /// 追加文本：直接开追加流写，不把原文件读进内存。
    /// 旧写法是「读全文 + 拼接 + 整体写回」，对一个 1 GB 的日志追加一行就要吃两三 GB 内存；
    /// 而且整体写回不是原子替换，中途失败会把原文件写坏。
    /// </summary>
    public static void AppendText(string path, string text)
    {
        string add = text ?? "";
        if (Utils.IS_WINDOWS)
        {
            add = add.Replace("\n", "\r\n");
        }
        long size = Encoding.UTF8.GetByteCount(add);
        if (size > MaxAppendBytes)
        {
            throw new ValueError(I18nCore.Tr("单次追加 {size} MB,超过上限 {max} MB,请分多次写",
                    dflt: "a single append of {size} MB exceeds the {max} MB limit; split it into several calls")
                .Replace("{size}", (size / 1024 / 1024).ToString())
                .Replace("{max}", (MaxAppendBytes / 1024 / 1024).ToString()));
        }
        byte[] bytes = new UTF8Encoding(false).GetBytes(add);
        string abs = PPath.Abs(path);
        Directory.CreateDirectory(Path.GetDirectoryName(abs)!);
        using (var fs = new FileStream(abs, FileMode.Append, FileAccess.Write, FileShare.Read))
        {
            fs.Write(bytes, 0, bytes.Length);
            fs.Flush(flushToDisk: true);
        }
    }

    /// <summary>
    /// 读文本（默认严格 UTF-8，坏字节直接抛；<paramref name="replace"/> 时用替换符兜底）。
    /// 只给小文件（配置、清单）用：超过 <see cref="MaxReadBytes"/> 直接报错，不拿整个文件换一次 OOM。
    /// </summary>
    public static string ReadText(string path, bool replace = false)
    {
        string abs = PPath.Abs(path);
        long size = new FileInfo(abs).Length;
        if (size > MaxReadBytes)
        {
            throw new IOException(I18nCore.Tr("文件太大({size} MB,整读上限 {max} MB),请改读尾部: {path}",
                    dflt: "file too large ({size} MB, whole-file read limit {max} MB); read its tail instead: {path}")
                .Replace("{size}", (size / 1024 / 1024).ToString())
                .Replace("{max}", (MaxReadBytes / 1024 / 1024).ToString())
                .Replace("{path}", abs));
        }
        byte[] raw = File.ReadAllBytes(abs);
        string text = replace ? Encoding.UTF8.GetString(raw) : Utils.DecodeUtf8Strict(raw);
        return text.Replace("\r\n", "\n").Replace("\r", "\n");
    }

    /// <summary>
    /// 只读文件尾部：最多读最后 <paramref name="maxBytes"/> 字节，大日志不会因为「看一眼」就把进程顶爆。
    /// 返回 (文本, 是否截断)；截断时调用方必须明确告诉模型「文件太大，只读了尾部」。
    /// </summary>
    public static (string text, bool truncated) ReadTextTail(string path, long maxBytes)
    {
        if (maxBytes <= 0)
        {
            throw new ValueError(I18nCore.Tr("读尾部必须给字节上限", dflt: "read_tail requires a byte limit"));
        }
        maxBytes = Math.Min(maxBytes, int.MaxValue);
        string abs = PPath.Abs(path);
        byte[] raw;
        int offset = 0;
        bool truncated;
        using (var fs = new FileStream(abs, FileMode.Open, FileAccess.Read, FileShare.ReadWrite))
        {
            long length = fs.Length;
            truncated = length > maxBytes;
            long start = truncated ? length - maxBytes : 0;
            raw = new byte[(int)(length - start)];
            fs.Seek(start, SeekOrigin.Begin);
            int read = 0;
            while (read < raw.Length)
            {
                int n = fs.Read(raw, read, raw.Length - read);
                if (n <= 0)
                {
                    break;
                }
                read += n;
            }
            if (read < raw.Length)
            {
                Array.Resize(ref raw, read);
            }
            if (truncated)
            {
                // 从字节中间切开会把第一行切成半行：跳过续字节，再跳到第一个换行之后，让模型看到的第一行是完整的。
                while (offset < raw.Length && offset < 3 && (raw[offset] & 0xC0) == 0x80)
                {
                    offset++;
                }
                int nl = Array.IndexOf(raw, (byte)'\n', offset);
                if (nl >= 0)
                {
                    offset = nl + 1;
                }
            }
        }
        string text = DecodeText(raw, offset);
        return (text.Replace("\r\n", "\n").Replace("\r", "\n"), truncated);
    }

    /// <summary>解码口径与 Crash.ReadText 一致：严格 UTF-8 → GB18030/GBK → 替换符兜底（中文 Windows 上的日志常是 GBK）。</summary>
    private static string DecodeText(byte[] raw, int offset)
    {
        try
        {
            return Utils.DecodeUtf8Strict(raw, offset);
        }
        catch (Exception)
        {
        }
        foreach (int cp in CodePages)
        {
            try
            {
                return Encoding.GetEncoding(cp, EncoderFallback.ExceptionFallback, DecoderFallback.ExceptionFallback)
                    .GetString(raw, offset, raw.Length - offset);
            }
            catch (Exception)
            {
            }
        }
        return Encoding.UTF8.GetString(raw, offset, raw.Length - offset);
    }

    /// <summary>修改时间（Unix 秒，浮点）。</summary>
    public static double MTime(string path)
    {
        string abs = PPath.Abs(path);
        DateTime t = Directory.Exists(abs) ? Directory.GetLastWriteTimeUtc(abs) : File.GetLastWriteTimeUtc(abs);
        return (t - new DateTime(1970, 1, 1, 0, 0, 0, DateTimeKind.Utc)).Ticks / 10000000.0;
    }
}
