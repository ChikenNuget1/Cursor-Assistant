using System.Net;
using System.Text.Json;
using CursorAssistant.Research;
using CursorAssistant.Tests.TestSupport;

namespace CursorAssistant.Tests.Research;

public sealed class TavilyClientTests
{
    private const string Key = "tvly-test-key-123456";
    private const string Json = "application/json";

    private readonly FakeHttpHandler _http = new();

    private TavilyClient Client(string? key = Key) => new(new HttpClient(_http), () => key);

    [Fact]
    public async Task A_search_sends_the_key_only_in_the_authorization_header_and_reads_the_results()
    {
        _http.Respond(HttpStatusCode.OK, """
            {"query":"q","results":[
              {"title":"Raiden  Shogun\nBuild","url":"https://game8.co/raiden","content":"Use the Engulfing Lightning.","score":0.91,"published_date":"Wed, 15 Nov 2023 18:22:19 GMT"},
              {"title":"No address","url":"","content":"skipped"}
            ],"response_time":1.2}
            """, Json);

        IReadOnlyList<SearchHit> hits = await Client().SearchAsync(new SearchQuery("raiden build", SearchTopic.News, SearchRecency.Month), CancellationToken.None);

        SearchHit hit = Assert.Single(hits);
        Assert.Equal("Raiden Shogun Build", hit.Title);
        Assert.Equal("https://game8.co/raiden", hit.Url);
        Assert.Equal(new DateTimeOffset(2023, 11, 15, 18, 22, 19, TimeSpan.Zero), hit.Published);

        (HttpRequestMessage request, string body) = Assert.Single(_http.Requests);
        Assert.Equal("https://api.tavily.com/search", request.RequestUri!.ToString());
        Assert.Equal("Bearer", request.Headers.Authorization!.Scheme);
        Assert.Equal(Key, request.Headers.Authorization.Parameter);
        Assert.DoesNotContain(Key, body, StringComparison.Ordinal);

        using JsonDocument sent = JsonDocument.Parse(body);
        Assert.Equal("raiden build", sent.RootElement.GetProperty("query").GetString());
        Assert.Equal("basic", sent.RootElement.GetProperty("search_depth").GetString());
        Assert.Equal("news", sent.RootElement.GetProperty("topic").GetString());
        Assert.Equal("month", sent.RootElement.GetProperty("time_range").GetString());
        Assert.False(sent.RootElement.GetProperty("include_raw_content").GetBoolean());
    }

    [Fact]
    public async Task Without_a_key_nothing_is_sent()
    {
        TavilyClient client = Client(key: null);

        Assert.False(client.IsConfigured);
        var ex = await Assert.ThrowsAsync<ResearchException>(() => client.SearchAsync(new SearchQuery("x"), CancellationToken.None));
        Assert.Equal(TavilyClient.NotConfiguredMessage, ex.Message);
        Assert.Empty(_http.Requests);
    }

    [Theory]
    [InlineData(HttpStatusCode.Unauthorized, "rejected the API key")]
    [InlineData((HttpStatusCode)429, "Wait a minute")]
    [InlineData((HttpStatusCode)432, "monthly credits are used up")]
    [InlineData((HttpStatusCode)433, "spending limit")]
    [InlineData(HttpStatusCode.BadGateway, "problem on its side")]
    public async Task Errors_become_plain_messages_without_the_key(HttpStatusCode status, string expected)
    {
        _http.Respond(status, "{\"detail\":{\"error\":\"bad key " + Key + "\"}}", Json);

        var ex = await Assert.ThrowsAsync<ResearchException>(() => Client().SearchAsync(new SearchQuery("x"), CancellationToken.None));

        Assert.Contains(expected, ex.Message, StringComparison.Ordinal);
        Assert.DoesNotContain(Key, ex.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_bad_request_includes_tavilys_short_reason()
    {
        _http.Respond(HttpStatusCode.BadRequest, """{"detail":{"error":"Query is too long."}}""", Json);

        var ex = await Assert.ThrowsAsync<ResearchException>(() => Client().SearchAsync(new SearchQuery("x"), CancellationToken.None));

        Assert.Equal("Tavily refused the request: Query is too long.", ex.Message);
    }

    [Fact]
    public async Task A_short_basic_read_is_retried_with_advanced_extraction_and_the_text_is_cleaned()
    {
        _http.Respond(HttpStatusCode.OK, """{"results":[{"url":"https://a.example/p","raw_content":"Loading..."}],"failed_results":[]}""", Json);
        string longText = "# Build\n\n![banner](https://cdn.example/x.png)\nUse [Engulfing Lightning](https://a.example/weapon_(5*)) for\u0007 energy.\n\n\n\n"
            + string.Join('\n', Enumerable.Repeat("Artifact: Emblem of Severed Fate, 4-piece set bonus.", 20));
        _http.Respond(HttpStatusCode.OK, JsonSerializer.Serialize(new { results = new[] { new { url = "https://a.example/p", raw_content = longText } } }), Json);

        PageText page = await Client().ReadAsync("https://a.example/p", focus: null, CancellationToken.None);

        Assert.Equal(2, _http.Requests.Count);
        Assert.Contains("\"extract_depth\":\"basic\"", _http.Requests[0].Body, StringComparison.Ordinal);
        Assert.Contains("\"extract_depth\":\"advanced\"", _http.Requests[1].Body, StringComparison.Ordinal);
        Assert.StartsWith("# Build\n\nUse Engulfing Lightning for energy.\n\nArtifact:", page.Text, StringComparison.Ordinal);
        Assert.DoesNotContain("cdn.example", page.Text, StringComparison.Ordinal);
        Assert.False(page.Truncated);
    }

    [Fact]
    public async Task A_focus_asks_tavily_for_the_most_relevant_passages()
    {
        _http.Respond(HttpStatusCode.OK, JsonSerializer.Serialize(new { results = new[] { new { url = "https://a.example/p", raw_content = new string('a', 500) } } }), Json);

        await Client().ReadAsync("https://a.example/p", "artifact set", CancellationToken.None);

        using JsonDocument sent = JsonDocument.Parse(_http.Requests[0].Body);
        Assert.Equal("artifact set", sent.RootElement.GetProperty("query").GetString());
        Assert.Equal(5, sent.RootElement.GetProperty("chunks_per_source").GetInt32());
        Assert.Equal("https://a.example/p", sent.RootElement.GetProperty("urls")[0].GetString());
    }

    [Fact]
    public async Task Long_pages_are_cut_at_a_line_break()
    {
        string text = string.Join('\n', Enumerable.Range(0, 2000).Select(i => $"Line {i} of a very long page."));
        _http.Respond(HttpStatusCode.OK, JsonSerializer.Serialize(new { results = new[] { new { url = "https://a.example/p", raw_content = text } } }), Json);

        PageText page = await Client().ReadAsync("https://a.example/p", null, CancellationToken.None);

        Assert.True(page.Truncated);
        Assert.True(page.Text.Length <= TavilyClient.MaxPageChars);
        Assert.EndsWith("of a very long page.", page.Text, StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_page_nobody_can_read_is_reported_plainly()
    {
        _http.Respond(HttpStatusCode.OK, """{"results":[],"failed_results":[{"url":"https://a.example/p","error":"blocked"}]}""", Json);
        _http.Respond(HttpStatusCode.OK, """{"results":[],"failed_results":[{"url":"https://a.example/p","error":"blocked"}]}""", Json);

        var ex = await Assert.ThrowsAsync<ResearchException>(() => Client().ReadAsync("https://a.example/p", null, CancellationToken.None));

        Assert.Contains("couldn't be read", ex.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Network_failures_become_research_errors()
    {
        var client = new TavilyClient(new HttpClient(new ThrowingHandler()), () => Key);

        var ex = await Assert.ThrowsAsync<ResearchException>(() => client.SearchAsync(new SearchQuery("x"), CancellationToken.None));

        Assert.Contains("couldn't reach Tavily", ex.Message, StringComparison.Ordinal);
    }

    private sealed class ThrowingHandler : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) =>
            throw new HttpRequestException("No such host is known.");
    }
}
