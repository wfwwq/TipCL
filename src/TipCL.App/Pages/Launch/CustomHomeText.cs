using System;
using System.Net;
using System.Text.RegularExpressions;

#if NETFRAMEWORK
namespace TipCL.Pages;
#else
namespace TipCL.App.Pages.Launch;
#endif

/// <summary>
/// 自定义主页在本构建里只按纯文本展示（没有内嵌网页渲染器）：把本地 HTML 的
/// 标题与正文取出来，丢掉标签 / 样式 / 脚本，避免把源码原样贴进新闻条。
/// </summary>
internal static class CustomHomeText
{
    private const int Cap = 4000;

    private static readonly Regex Comments = new(@"<!--.*?-->", RegexOptions.Singleline | RegexOptions.Compiled);
    private static readonly Regex TitleTag = new(@"<title\b[^>]*>(.*?)</title\s*>", RegexOptions.Singleline | RegexOptions.IgnoreCase | RegexOptions.Compiled);
    private static readonly Regex HiddenBlocks = new(@"<(script|style)\b[^>]*>.*?</\1\s*>", RegexOptions.Singleline | RegexOptions.IgnoreCase | RegexOptions.Compiled);
    private static readonly Regex HeadBlock = new(@"<head\b[^>]*>.*?</head\s*>", RegexOptions.Singleline | RegexOptions.IgnoreCase | RegexOptions.Compiled);
    private static readonly Regex Tags = new(@"<[^>]*>", RegexOptions.Singleline | RegexOptions.Compiled);
    private static readonly Regex TagLike = new(@"<\s*[a-zA-Z!/][^>]*>", RegexOptions.Compiled);
    private static readonly Regex Spaces = new(@"\s+", RegexOptions.Compiled);

    /// <summary>把一段本地主页内容归一成可读纯文本；本来就是纯文本的只压空白。</summary>
    public static string Extract(string source)
    {
        if (string.IsNullOrEmpty(source))
            return "";
        if (!TagLike.IsMatch(source))
            return Clip(Spaces.Replace(source, " ").Trim(), Cap);

        string text = Comments.Replace(source, " ");
        string title = "";
        Match m = TitleTag.Match(text);
        if (m.Success)
        {
            title = Clean(m.Groups[1].Value);
            text = text.Remove(m.Index, m.Length);
        }
        text = HiddenBlocks.Replace(text, " ");
        text = HeadBlock.Replace(text, " ");
        text = Clean(text);
        if (title.Length == 0)
            return text;
        if (text.Length == 0)
            return title;
        return text.StartsWith(title, StringComparison.Ordinal) ? text : title + " — " + text;
    }

    /// <summary>按字符数截断，超出补省略号；用于新闻条这类一行摘要。</summary>
    public static string Clip(string text, int max)
    {
        if (max <= 0 || text.Length <= max)
            return text;
        return text.Substring(0, max).TrimEnd() + "…";
    }

    private static string Clean(string html)
    {
        string text = Tags.Replace(html, " ");
        text = WebUtility.HtmlDecode(text);
        text = Spaces.Replace(text, " ").Trim();
        return text.Length > Cap ? text.Substring(0, Cap) + "…" : text;
    }
}
