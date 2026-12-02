using System.Globalization;
using CursorAssistant.Security.Tools;
using CursorAssistant.Security.Urls;

namespace CursorAssistant.Research;

/// <summary>A search result the assistant may refer to by its number.</summary>
public sealed record ResearchSource(
    int Number,
    string Title,
    string Url,
    string Site,
    string Snippet,
    DateTimeOffset? Published,
    SourceAssessment Assessment);

/// <summary>What the research panel shows: the assistant's summary and the sources it chose.</summary>
public sealed record ResearchView(string Topic, string Summary, IReadOnlyList<ResearchSource> Sources, DateTimeOffset At);

/// <summary>
/// The research done in the current conversation. Every search result gets a number that stays valid
/// for the whole conversation, and the assistant can only read or show sources by those numbers: it
/// never hands the app an address, so it can't send anything to a site of its choosing. Pages read are
/// cached in memory for follow-up questions; nothing is written to disk. A new conversation clears it.
/// </summary>
public sealed class ResearchSession
{
    public const int MaxSources = 300;
    public const int MaxShownSources = ToolCatalog.MaxShownSources;
    internal const int MaxCachedPages = 24;

    private readonly object _gate = new();
    private readonly UrlGuard _urls;
    private readonly TimeProvider _time;
    private readonly Dictionary<int, ResearchSource> _sources = [];
    private readonly Dictionary<string, int> _numbersByUrl = new(StringComparer.Ordinal);
    private readonly LinkedList<(string Key, PageText Page)> _pages = new();
    private int _next = 1;
    private ResearchView? _lastView;

    public ResearchSession(UrlGuard urls, TimeProvider? time = null)
    {
        _urls = urls;
        _time = time ?? TimeProvider.System;
    }

    public ResearchView? LastView
    {
        get
        {
            lock (_gate)
            {
                return _lastView;
            }
        }
    }

    public int SourceCount
    {
        get
        {
            lock (_gate)
            {
                return _sources.Count;
            }
        }
    }

    /// <summary>
    /// Numbers new results and returns them in the provider's order. Results with addresses the URL
    /// policy refuses (other schemes, local or private hosts) are dropped; one seen before keeps its number.
    /// </summary>
    public IReadOnlyList<ResearchSource> AddResults(SearchQuery query, IEnumerable<SearchHit> hits)
    {
        DateTimeOffset now = _time.GetUtcNow();
        var added = new List<ResearchSource>();
        lock (_gate)
        {
            foreach (SearchHit hit in hits)
            {
                UrlCheck check = _urls.Check(hit.Url);
                if (!check.IsAllowed || check.NormalizedUrl is not { } url)
                {
                    continue;
                }

                if (_numbersByUrl.TryGetValue(url, out int existing) && _sources.TryGetValue(existing, out ResearchSource? known))
                {
                    if (!added.Contains(known))
                    {
                        added.Add(known);
                    }

                    continue;
                }

                string title = hit.Title.Length > 0 ? hit.Title : SiteName(url);
                var source = new ResearchSource(
                    _next++,
                    title,
                    url,
                    SiteName(url),
                    hit.Snippet,
                    hit.Published,
                    SourceGrader.Assess(url, title, hit.Published, now, query.Topic));
                _sources[source.Number] = source;
                _numbersByUrl[url] = source.Number;
                added.Add(source);
            }

            while (_sources.Count > MaxSources)
            {
                int oldest = _sources.Keys.Min();
                _numbersByUrl.Remove(_sources[oldest].Url);
                _sources.Remove(oldest);
            }
        }

        return added;
    }

    /// <summary>Finds a source by the number the assistant gave ("3", "#3", "[3]", or "source 3").</summary>
    public (ResearchSource? Source, string? Problem) Resolve(string text)
    {
        string trimmed = text.Trim().TrimStart('#', '[').TrimEnd(']');
        if (trimmed.StartsWith("source", StringComparison.OrdinalIgnoreCase))
        {
            trimmed = trimmed[6..].Trim().TrimStart('#');
        }

        if (!int.TryParse(trimmed, NumberStyles.None, CultureInfo.InvariantCulture, out int number))
        {
            return (null, "Give a source by its number from web.search, for example '3'.");
        }

        lock (_gate)
        {
            if (_sources.TryGetValue(number, out ResearchSource? source))
            {
                return (source, null);
            }

            return (null, _sources.Count == 0
                ? "There are no sources yet in this conversation. Use web.search first."
                : $"There's no source {number} in this conversation. Use a number from web.search.");
        }
    }

    public bool TryGetPage(int number, string? focus, out PageText page)
    {
        string key = PageKey(number, focus);
        lock (_gate)
        {
            for (LinkedListNode<(string Key, PageText Page)>? node = _pages.First; node is not null; node = node.Next)
            {
                if (node.Value.Key == key)
                {
                    _pages.Remove(node);
                    _pages.AddFirst(node);
                    page = node.Value.Page;
                    return true;
                }
            }
        }

        page = null!;
        return false;
    }

    public void CachePage(int number, string? focus, PageText page)
    {
        string key = PageKey(number, focus);
        lock (_gate)
        {
            if (!_sources.ContainsKey(number))
            {
                return;
            }

            for (LinkedListNode<(string Key, PageText Page)>? node = _pages.First; node is not null; node = node.Next)
            {
                if (node.Value.Key == key)
                {
                    _pages.Remove(node);
                    break;
                }
            }

            _pages.AddFirst((key, page));
            while (_pages.Count > MaxCachedPages)
            {
                _pages.RemoveLast();
            }
        }
    }

    /// <summary>
    /// Builds what the panel will show from the assistant's topic, summary, and a list of source
    /// numbers such as "2, 5, 1". Order is kept; repeats are ignored.
    /// </summary>
    public (ResearchView? View, string? Problem) Compose(string topic, string summary, string sourceList)
    {
        var sources = new List<ResearchSource>();
        foreach (string part in sourceList.Split([',', ' ', ';'], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            (ResearchSource? source, string? problem) = Resolve(part);
            if (source is null)
            {
                return (null, problem);
            }

            if (!sources.Contains(source))
            {
                sources.Add(source);
            }
        }

        if (sources.Count == 0)
        {
            return (null, "List at least one source number from web.search, for example '2, 5'.");
        }

        if (sources.Count > MaxShownSources)
        {
            return (null, $"Show at most {MaxShownSources} sources; pick the most useful ones.");
        }

        var view = new ResearchView(topic.Trim(), summary.Trim(), sources, _time.GetUtcNow());
        lock (_gate)
        {
            _lastView = view;
        }

        return (view, null);
    }

    /// <summary>Forgets every source, page, and the last view (a new conversation).</summary>
    public void Reset()
    {
        lock (_gate)
        {
            _sources.Clear();
            _numbersByUrl.Clear();
            _pages.Clear();
            _next = 1;
            _lastView = null;
        }
    }

    /// <summary>The host without "www.", for display.</summary>
    public static string SiteName(string url) =>
        Uri.TryCreate(url, UriKind.Absolute, out Uri? uri)
            ? (uri.Host.StartsWith("www.", StringComparison.OrdinalIgnoreCase) ? uri.Host[4..] : uri.Host).ToLowerInvariant()
            : url;

    private static string PageKey(int number, string? focus) =>
        number.ToString(CultureInfo.InvariantCulture) + "|" + (focus?.Trim().ToLowerInvariant() ?? string.Empty);
}
