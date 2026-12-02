using CursorAssistant.Core.Actions;
using CursorAssistant.Research;
using CursorAssistant.Security.Gateway;
using CursorAssistant.Security.Tools;

namespace CursorAssistant.App.Executors;

/// <summary>Shows research in the panel and says where it went.</summary>
internal interface IResearchPresenter
{
    /// <returns>Where the panel is, for example "your second monitor".</returns>
    Task<string> ShowAsync(ResearchView view, CancellationToken cancellationToken);
}

/// <summary>
/// Searches the web through the user's search provider and numbers the results in the conversation's
/// <see cref="ResearchSession"/>. The query is the only thing the model controls; it goes to the
/// provider and nowhere else.
/// </summary>
internal sealed class WebSearchExecutor(ResearchSession session, ISearchProvider search) : IToolExecutor
{
    public string ToolName => ToolCatalog.WebSearch.Name;

    public async Task<ActionResult> ExecuteAsync(ValidatedAction action, CancellationToken cancellationToken)
    {
        if (!search.IsConfigured)
        {
            return new ActionResult(action.RequestId, ActionStatus.Unavailable, TavilyClient.NotConfiguredMessage);
        }

        string text = action.Argument("query").Trim();
        if (text.Length == 0)
        {
            return ActionResult.Failure(action.RequestId, "The search query is empty.");
        }

        var query = new SearchQuery(
            text,
            action.Arguments.TryGetValue("topic", out string? topic) && topic == "news" ? SearchTopic.News : SearchTopic.General,
            action.Arguments.TryGetValue("recency", out string? recency) ? ParseRecency(recency) : SearchRecency.Any);

        IReadOnlyList<SearchHit> hits;
        try
        {
            hits = await search.SearchAsync(query, cancellationToken);
        }
        catch (ResearchException ex)
        {
            return ActionResult.Failure(action.RequestId, ex.Message);
        }

        IReadOnlyList<ResearchSource> sources = session.AddResults(query, hits);
        return sources.Count == 0
            ? ActionResult.Success(action.RequestId, "The search found nothing usable. Try other words, or fewer of them.")
            : ActionResult.Success(action.RequestId, $"Found {sources.Count} sources with {search.Name}.", ResearchFormatter.Results(sources));
    }

    private static SearchRecency ParseRecency(string value) => value switch
    {
        "day" => SearchRecency.Day,
        "week" => SearchRecency.Week,
        "month" => SearchRecency.Month,
        "year" => SearchRecency.Year,
        _ => SearchRecency.Any,
    };
}

/// <summary>
/// Reads a numbered source through the page reader (the provider fetches it, never this PC) and keeps
/// the text in memory for follow-up questions.
/// </summary>
internal sealed class ReadPageExecutor(ResearchSession session, IPageReader reader) : IToolExecutor
{
    public string ToolName => ToolCatalog.ReadPage.Name;

    public async Task<ActionResult> ExecuteAsync(ValidatedAction action, CancellationToken cancellationToken)
    {
        (ResearchSource? source, string? problem) = session.Resolve(action.Argument("source"));
        if (source is null)
        {
            return ActionResult.Failure(action.RequestId, problem!);
        }

        string? focus = action.Arguments.TryGetValue("focus", out string? f) && !string.IsNullOrWhiteSpace(f) ? f.Trim() : null;
        if (!session.TryGetPage(source.Number, focus, out PageText page))
        {
            if (!reader.IsConfigured)
            {
                return new ActionResult(action.RequestId, ActionStatus.Unavailable, TavilyClient.NotConfiguredMessage);
            }

            try
            {
                page = await reader.ReadAsync(source.Url, focus, cancellationToken);
            }
            catch (ResearchException ex)
            {
                return ActionResult.Failure(action.RequestId, ex.Message);
            }

            session.CachePage(source.Number, focus, page);
        }

        return ActionResult.Success(
            action.RequestId,
            $"Read source {source.Number} ({source.Site}).",
            ResearchFormatter.Page(source, page, focus is not null));
    }
}

/// <summary>Shows the research panel: a summary and sources picked by number, never by address.</summary>
internal sealed class ShowResearchExecutor(ResearchSession session, IResearchPresenter presenter) : IToolExecutor
{
    public string ToolName => ToolCatalog.ShowResearch.Name;

    public async Task<ActionResult> ExecuteAsync(ValidatedAction action, CancellationToken cancellationToken)
    {
        (ResearchView? view, string? problem) = session.Compose(action.Argument("topic"), action.Argument("summary"), action.Argument("sources"));
        if (view is null)
        {
            return ActionResult.Failure(action.RequestId, problem!);
        }

        string where = await presenter.ShowAsync(view, cancellationToken);
        return ActionResult.Success(
            action.RequestId,
            $"The research panel is showing {view.Sources.Count} sources on {where}. It didn't take focus from the user's window. " +
            "Now answer briefly; the user can read the details there.");
    }
}
