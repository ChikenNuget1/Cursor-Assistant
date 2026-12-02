using System.Text;
using System.Text.RegularExpressions;

namespace CursorAssistant.Voice;

/// <summary>Splits a streamed reply into speakable sentences as soon as each one is complete.</summary>
public sealed class SentenceChunker
{
    private const int SoftLimit = 220;
    private readonly StringBuilder _buffer = new();

    /// <summary>Adds streamed text and returns any sentences that are now complete.</summary>
    public IReadOnlyList<string> Add(string text)
    {
        _buffer.Append(text);
        var sentences = new List<string>();
        while (TryTakeSentence(out string? sentence))
        {
            sentences.Add(sentence);
        }

        return sentences;
    }

    /// <summary>Returns whatever is left at the end of the reply.</summary>
    public string? Flush()
    {
        string rest = _buffer.ToString().Trim();
        _buffer.Clear();
        return rest.Length > 0 ? rest : null;
    }

    public void Reset() => _buffer.Clear();

    private bool TryTakeSentence([System.Diagnostics.CodeAnalysis.NotNullWhen(true)] out string? sentence)
    {
        string text = _buffer.ToString();
        int cut = -1;
        for (int i = 0; i < text.Length - 1; i++)
        {
            char c = text[i];
            if (c == '\n' || (c is '.' or '!' or '?' && char.IsWhiteSpace(text[i + 1]) && !IsAbbreviationOrNumber(text, i)))
            {
                cut = i + 1;
                break;
            }
        }

        // Very long runs without punctuation are split at a comma or space so speech isn't delayed.
        if (cut < 0 && text.Length > SoftLimit)
        {
            int comma = text.LastIndexOf(", ", SoftLimit, StringComparison.Ordinal);
            int space = text.LastIndexOf(' ', SoftLimit);
            cut = comma > 40 ? comma + 1 : space > 40 ? space : -1;
        }

        if (cut < 0)
        {
            sentence = null;
            return false;
        }

        sentence = text[..cut].Trim();
        _buffer.Remove(0, cut);
        return sentence.Length > 0 || TryTakeSentence(out sentence);
    }

    private static bool IsAbbreviationOrNumber(string text, int dot)
    {
        if (text[dot] != '.')
        {
            return false;
        }

        int start = dot;
        while (start > 0 && (char.IsLetter(text[start - 1]) || text[start - 1] == '.'))
        {
            start--;
        }

        string word = text[start..dot];
        return word is "e.g" or "i.e" or "vs" or "etc" or "Mr" or "Mrs" or "Ms" or "Dr" or "St" or "No"
            || (word.Length == 1 && char.IsUpper(word[0]));
    }
}

public static partial class SpeechText
{
    /// <summary>Strips markdown and links so the voice doesn't read symbols aloud.</summary>
    public static string ForSpeech(string text)
    {
        string result = MarkdownLink().Replace(text, "$1");
        result = Url().Replace(result, "a link");
        result = result.Replace("**", string.Empty, StringComparison.Ordinal)
            .Replace("__", string.Empty, StringComparison.Ordinal)
            .Replace("`", string.Empty, StringComparison.Ordinal)
            .Replace("#", string.Empty, StringComparison.Ordinal);
        result = Bullet().Replace(result, string.Empty);
        return result.Trim();
    }

    [GeneratedRegex(@"\[([^\]]+)\]\([^)]+\)")]
    private static partial Regex MarkdownLink();

    [GeneratedRegex(@"https?://\S+")]
    private static partial Regex Url();

    [GeneratedRegex(@"^\s*[-*]\s+", RegexOptions.Multiline)]
    private static partial Regex Bullet();
}

/// <summary>Short commands handled locally, without asking the AI, so interruption is instant.</summary>
public static partial class VoiceCommands
{
    private static readonly HashSet<string> StopPhrases = new(StringComparer.Ordinal)
    {
        "stop", "stop it", "stop that", "stop talking", "stop now", "please stop", "stop please",
        "stop what you're doing", "stop what you are doing", "cancel", "cancel that", "never mind",
        "nevermind", "be quiet", "quiet", "shut up", "that's enough", "enough", "hold on", "wait",
    };

    public static bool IsStop(string transcript)
    {
        string normalized = Normalize(transcript);
        return StopPhrases.Contains(normalized);
    }

    private static string Normalize(string text) =>
        string.Join(' ', NonWord().Replace(text.ToLowerInvariant().Replace('’', '\''), " ")
            .Split(' ', StringSplitOptions.RemoveEmptyEntries));

    [GeneratedRegex(@"[^a-z' ]")]
    private static partial Regex NonWord();
}
