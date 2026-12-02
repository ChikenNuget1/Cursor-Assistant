using System.Text;
using System.Text.RegularExpressions;

namespace CursorAssistant.Research;

/// <summary>
/// Makes extracted page text compact for the model: drops images, keeps link text without the
/// address, removes control characters, and squeezes blank lines.
/// </summary>
internal static partial class PageTextCleaner
{
    public static string Clean(string markdown)
    {
        if (string.IsNullOrWhiteSpace(markdown))
        {
            return string.Empty;
        }

        string text = markdown.Replace("\r\n", "\n", StringComparison.Ordinal).Replace('\r', '\n');
        text = RemoveControlCharacters(text);
        text = Image().Replace(text, string.Empty);
        text = Link().Replace(text, "$1");
        text = TrailingSpaces().Replace(text, "\n");
        text = BlankLines().Replace(text, "\n\n");
        return text.Trim();
    }

    /// <summary>Cuts at a line break near the limit so a sentence or table row isn't split mid-way.</summary>
    public static (string Text, bool Truncated) Truncate(string text, int max)
    {
        if (text.Length <= max)
        {
            return (text, false);
        }

        int cut = text.LastIndexOf('\n', max - 1);
        if (cut < max * 3 / 4)
        {
            cut = max;
        }

        return (text[..cut].TrimEnd(), true);
    }

    public static string RemoveControlCharacters(string text)
    {
        var builder = new StringBuilder(text.Length);
        foreach (char c in text)
        {
            if (c is '\n' or '\t' || !char.IsControl(c) && c is not ('​' or '‎' or '‏' or '‪' or '‫' or '‬' or '‭' or '‮' or '⁦' or '⁧' or '⁨' or '⁩' or '﻿'))
            {
                builder.Append(c);
            }
        }

        return builder.ToString();
    }

    public static string CollapseWhitespace(string text) => Whitespace().Replace(text, " ").Trim();

    [GeneratedRegex(@"!\[[^\]\n]*\]\([^)\n]*\)")]
    private static partial Regex Image();

    [GeneratedRegex(@"\[([^\]\n]+)\]\((?:[^()\n]|\([^()\n]*\))*\)")]
    private static partial Regex Link();

    [GeneratedRegex(@"[ \t]+\n")]
    private static partial Regex TrailingSpaces();

    [GeneratedRegex(@"\n{3,}")]
    private static partial Regex BlankLines();

    [GeneratedRegex(@"\s+")]
    private static partial Regex Whitespace();
}
