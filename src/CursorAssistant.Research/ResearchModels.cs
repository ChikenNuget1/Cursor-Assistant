namespace CursorAssistant.Research;

public enum SearchTopic
{
    General,
    News,
}

public enum SearchRecency
{
    Any,
    Day,
    Week,
    Month,
    Year,
}

/// <summary>A web search as the assistant asked for it.</summary>
public sealed record SearchQuery(string Text, SearchTopic Topic = SearchTopic.General, SearchRecency Recency = SearchRecency.Any, int MaxResults = 6);

/// <summary>One search result exactly as the provider returned it. Everything in it is untrusted web content.</summary>
public sealed record SearchHit(string Title, string Url, string Snippet, DateTimeOffset? Published, double Score);

/// <summary>The readable text of a page, as the page reader extracted it. Untrusted web content.</summary>
public sealed record PageText(string Url, string Text, bool Truncated, DateTimeOffset? Published);

/// <summary>Finds pages on the web.</summary>
public interface ISearchProvider
{
    string Name { get; }

    bool IsConfigured { get; }

    Task<IReadOnlyList<SearchHit>> SearchAsync(SearchQuery query, CancellationToken cancellationToken);
}

/// <summary>
/// Turns a web page into readable text. Implementations fetch pages on the provider's servers, never
/// from this PC, so a page address can't reach the user's local network.
/// </summary>
public interface IPageReader
{
    bool IsConfigured { get; }

    /// <param name="focus">Optional: what to look for, so only the most relevant passages come back.</param>
    Task<PageText> ReadAsync(string url, string? focus, CancellationToken cancellationToken);
}

/// <summary>A research failure whose message is safe to show the model and the user (no keys, no page content).</summary>
public sealed class ResearchException : Exception
{
    public ResearchException()
    {
    }

    public ResearchException(string message)
        : base(message)
    {
    }

    public ResearchException(string message, Exception innerException)
        : base(message, innerException)
    {
    }
}
