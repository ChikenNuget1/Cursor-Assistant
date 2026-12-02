using System.Globalization;
using System.Net;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace CursorAssistant.Research;

/// <summary>
/// Web search and page reading through Tavily (https://docs.tavily.com). Pages are fetched by Tavily,
/// never by this PC. The API key is read from the secret store for each request and is only ever put
/// in the Authorization header: it is never logged, returned, or included in an error message.
/// </summary>
public sealed class TavilyClient : ISearchProvider, IPageReader
{
    public const string NotConfiguredMessage =
        "Web search isn't set up yet. The user can add a free Tavily API key in Settings, under Web research.";

    public static readonly Uri DefaultEndpoint = new("https://api.tavily.com/");

    /// <summary>The most page text handed to the model; the agent caps tool output a little above this.</summary>
    internal const int MaxPageChars = 15_000;

    /// <summary>A page shorter than this after a basic read is read again with Tavily's advanced extraction.</summary>
    internal const int ShortPageChars = 400;

    private const int MaxResponseBytes = 8 * 1024 * 1024;
    private const int MaxTitleChars = 200;
    private const int MaxSnippetChars = 600;

    private readonly HttpClient _http;
    private readonly Func<string?> _apiKey;
    private readonly Uri _endpoint;

    /// <param name="http">A client the caller owns. Requests set their own timeout through the token.</param>
    /// <param name="apiKey">Returns the current key, or null when none is saved.</param>
    public TavilyClient(HttpClient http, Func<string?> apiKey, Uri? endpoint = null)
    {
        _http = http;
        _apiKey = apiKey;
        _endpoint = endpoint ?? DefaultEndpoint;
    }

    public string Name => "Tavily";

    public bool IsConfigured => !string.IsNullOrWhiteSpace(_apiKey());

    public async Task<IReadOnlyList<SearchHit>> SearchAsync(SearchQuery query, CancellationToken cancellationToken)
    {
        var body = new JsonObject
        {
            ["query"] = query.Text,
            ["search_depth"] = "basic",
            ["max_results"] = Math.Clamp(query.MaxResults, 1, 10),
            ["topic"] = query.Topic == SearchTopic.News ? "news" : "general",
            ["include_answer"] = false,
            ["include_raw_content"] = false,
            ["include_images"] = false,
            ["include_published_date"] = true,
        };

        if (query.Recency != SearchRecency.Any)
        {
            body["time_range"] = query.Recency.ToString().ToLowerInvariant();
        }

        using JsonDocument response = await PostAsync("search", body, cancellationToken).ConfigureAwait(false);
        var hits = new List<SearchHit>();
        if (response.RootElement.TryGetProperty("results", out JsonElement results) && results.ValueKind == JsonValueKind.Array)
        {
            foreach (JsonElement result in results.EnumerateArray())
            {
                string url = GetString(result, "url");
                if (url.Length == 0)
                {
                    continue;
                }

                hits.Add(new SearchHit(
                    Clip(OneLine(GetString(result, "title")), MaxTitleChars),
                    url,
                    Clip(OneLine(GetString(result, "content")), MaxSnippetChars),
                    ParseDate(GetString(result, "published_date")),
                    result.TryGetProperty("score", out JsonElement score) && score.ValueKind == JsonValueKind.Number ? score.GetDouble() : 0));
            }
        }

        return hits;
    }

    public async Task<PageText> ReadAsync(string url, string? focus, CancellationToken cancellationToken)
    {
        PageText? page = await ExtractAsync(url, focus, advanced: false, cancellationToken).ConfigureAwait(false);
        if (page is null || page.Text.Length < ShortPageChars)
        {
            // Pages built by scripts or behind light protection often need the advanced extractor.
            PageText? retry = await ExtractAsync(url, focus, advanced: true, cancellationToken).ConfigureAwait(false);
            if (retry is not null && retry.Text.Length > (page?.Text.Length ?? 0))
            {
                page = retry;
            }
        }

        return page is { Text.Length: > 0 }
            ? page
            : throw new ResearchException("That page couldn't be read; it may block automated reading or need a sign-in. Try another source.");
    }

    private async Task<PageText?> ExtractAsync(string url, string? focus, bool advanced, CancellationToken cancellationToken)
    {
        var body = new JsonObject
        {
            ["urls"] = new JsonArray(url),
            ["extract_depth"] = advanced ? "advanced" : "basic",
            ["format"] = "markdown",
            ["include_images"] = false,
            ["include_published_date"] = true,
        };

        if (!string.IsNullOrWhiteSpace(focus))
        {
            body["query"] = focus;
            body["chunks_per_source"] = 5;
        }

        using JsonDocument response = await PostAsync("extract", body, cancellationToken).ConfigureAwait(false);
        if (!response.RootElement.TryGetProperty("results", out JsonElement results) || results.ValueKind != JsonValueKind.Array)
        {
            return null;
        }

        foreach (JsonElement result in results.EnumerateArray())
        {
            string text = PageTextCleaner.Clean(GetString(result, "raw_content"));
            if (text.Length == 0)
            {
                continue;
            }

            (string clipped, bool truncated) = PageTextCleaner.Truncate(text, MaxPageChars);
            return new PageText(url, clipped, truncated, ParseDate(GetString(result, "published_date")));
        }

        return null;
    }

    private async Task<JsonDocument> PostAsync(string path, JsonObject body, CancellationToken cancellationToken)
    {
        string? key = _apiKey();
        if (string.IsNullOrWhiteSpace(key))
        {
            throw new ResearchException(NotConfiguredMessage);
        }

        using var request = new HttpRequestMessage(HttpMethod.Post, new Uri(_endpoint, path))
        {
            Content = new StringContent(body.ToJsonString(), Encoding.UTF8, "application/json"),
        };
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", key.Trim());

        HttpResponseMessage response;
        try
        {
            response = await _http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, cancellationToken).ConfigureAwait(false);
        }
        catch (HttpRequestException ex)
        {
            throw new ResearchException("I couldn't reach Tavily. Check the internet connection and try again.", ex);
        }
        catch (TaskCanceledException ex) when (!cancellationToken.IsCancellationRequested)
        {
            throw new ResearchException("Tavily took too long to answer. Try again in a moment.", ex);
        }

        using (response)
        {
            byte[] content = await ReadLimitedAsync(response.Content, cancellationToken).ConfigureAwait(false);
            if (!response.IsSuccessStatusCode)
            {
                throw new ResearchException(DescribeFailure(response.StatusCode, content));
            }

            try
            {
                return JsonDocument.Parse(content);
            }
            catch (JsonException ex)
            {
                throw new ResearchException("Tavily sent a reply I couldn't understand. Try again.", ex);
            }
        }
    }

    internal static string DescribeFailure(HttpStatusCode status, byte[] content) => (int)status switch
    {
        401 or 403 => "Tavily rejected the API key. The user can check it in Settings, under Web research.",
        429 => "Tavily is limiting how fast searches can be made. Wait a minute and try again.",
        432 => "The Tavily plan's monthly credits are used up. The user can check their usage at app.tavily.com.",
        433 => "The Tavily pay-as-you-go spending limit has been reached. The user can raise it at app.tavily.com.",
        434 => "Tavily is at capacity right now. Try again in a little while.",
        400 or 422 => "Tavily refused the request" + Detail(content) + ".",
        >= 500 => "Tavily had a problem on its side. Try again in a little while.",
        _ => $"Tavily answered with an unexpected error ({(int)status}).",
    };

    /// <summary>Tavily's own short explanation of a bad request, if it sent one.</summary>
    private static string Detail(byte[] content)
    {
        try
        {
            using JsonDocument doc = JsonDocument.Parse(content);
            JsonElement detail = doc.RootElement.TryGetProperty("detail", out JsonElement d) ? d : default;
            string message = detail.ValueKind switch
            {
                JsonValueKind.String => detail.GetString() ?? string.Empty,
                JsonValueKind.Object when detail.TryGetProperty("error", out JsonElement e) && e.ValueKind == JsonValueKind.String => e.GetString() ?? string.Empty,
                _ => string.Empty,
            };
            message = Clip(OneLine(message), 160);
            return message.Length > 0 ? ": " + message.TrimEnd('.') : string.Empty;
        }
        catch (JsonException)
        {
            return string.Empty;
        }
    }

    private static async Task<byte[]> ReadLimitedAsync(HttpContent content, CancellationToken cancellationToken)
    {
        using Stream stream = await content.ReadAsStreamAsync(cancellationToken).ConfigureAwait(false);
        using var buffer = new MemoryStream();
        byte[] chunk = new byte[81920];
        int read;
        while ((read = await stream.ReadAsync(chunk, cancellationToken).ConfigureAwait(false)) > 0)
        {
            if (buffer.Length + read > MaxResponseBytes)
            {
                throw new ResearchException("Tavily's reply was too large to use.");
            }

            buffer.Write(chunk, 0, read);
        }

        return buffer.ToArray();
    }

    private static string GetString(JsonElement element, string name) =>
        element.TryGetProperty(name, out JsonElement value) && value.ValueKind == JsonValueKind.String ? value.GetString() ?? string.Empty : string.Empty;

    internal static DateTimeOffset? ParseDate(string text) =>
        text.Length > 0 && DateTimeOffset.TryParse(text, CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal, out DateTimeOffset date)
            ? date
            : null;

    private static string OneLine(string text) => PageTextCleaner.CollapseWhitespace(PageTextCleaner.RemoveControlCharacters(text));

    private static string Clip(string text, int max) => text.Length <= max ? text : string.Concat(text.AsSpan(0, max - 3).TrimEnd(), "...");
}
