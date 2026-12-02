using System.Globalization;
using System.Text;

namespace CursorAssistant.Research;

/// <summary>The text the model sees for search results and pages.</summary>
public static class ResearchFormatter
{
    public static string Results(IReadOnlyList<ResearchSource> sources)
    {
        var text = new StringBuilder();
        foreach (ResearchSource source in sources)
        {
            text.Append('[').Append(source.Number).Append("] ").AppendLine(source.Title);
            text.Append("    ").Append(source.Site).Append(" | ").Append(source.Assessment.Describe());
            if (source.Published is { } published && !source.Assessment.PossiblyOutdated)
            {
                text.Append(" | published ").Append(published.ToString("d MMM yyyy", CultureInfo.InvariantCulture));
            }

            text.AppendLine();
            if (source.Snippet.Length > 0)
            {
                text.Append("    ").AppendLine(source.Snippet);
            }
        }

        return text.ToString().TrimEnd();
    }

    public static string Page(ResearchSource source, PageText page, bool focused)
    {
        var text = new StringBuilder();
        text.Append('[').Append(source.Number).Append("] ").Append(source.Title).Append(" (").Append(source.Site).AppendLine(")");
        text.Append("Grade: ").AppendLine(source.Assessment.Describe());
        if (focused)
        {
            text.AppendLine("Only the passages most relevant to the focus are shown, separated by [...].");
        }

        text.AppendLine();
        text.AppendLine(page.Text);
        if (page.Truncated)
        {
            text.AppendLine();
            text.Append("(The page continues; only the first part is shown. Read it again with a focus to find something specific.)");
        }

        return text.ToString().TrimEnd();
    }
}
