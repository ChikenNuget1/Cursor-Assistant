using CursorAssistant.Research;
using CursorAssistant.Security.Urls;

namespace CursorAssistant.Tests.Research;

public sealed class ResearchSessionTests
{
    private static readonly SearchQuery Query = new("raiden build");

    private readonly ResearchSession _session = new(new UrlGuard(["https", "http"], allowPrivateNetwork: false));

    private static SearchHit Hit(string url, string title = "Title") => new(title, url, "snippet", null, 0.5);

    [Fact]
    public void Sources_keep_their_numbers_across_searches_and_repeats_reuse_them()
    {
        IReadOnlyList<ResearchSource> first = _session.AddResults(Query, [Hit("https://a.example/1"), Hit("https://b.example/2")]);
        IReadOnlyList<ResearchSource> second = _session.AddResults(Query, [Hit("https://c.example/3"), Hit("https://A.example/1")]);

        Assert.Equal([1, 2], first.Select(s => s.Number));
        Assert.Equal([3, 1], second.Select(s => s.Number));
        Assert.Equal("https://b.example/2", _session.Resolve("2").Source!.Url);
    }

    [Theory]
    [InlineData("http://192.168.1.1/admin")]
    [InlineData("http://localhost:8080/")]
    [InlineData("file:///C:/Windows/win.ini")]
    [InlineData("https://user:pass@example.com/")]
    [InlineData("javascript:alert(1)")]
    [InlineData("http://intranet/")]
    public void Results_with_addresses_the_url_policy_refuses_are_dropped(string url)
    {
        IReadOnlyList<ResearchSource> added = _session.AddResults(Query, [Hit(url), Hit("https://ok.example/")]);

        ResearchSource only = Assert.Single(added);
        Assert.Equal("https://ok.example/", only.Url);
        Assert.Equal(1, only.Number);
    }

    [Theory]
    [InlineData("3")]
    [InlineData("#3")]
    [InlineData("[3]")]
    [InlineData("source 3")]
    [InlineData(" Source #3 ")]
    public void Sources_are_found_by_number_however_the_model_writes_it(string text)
    {
        _session.AddResults(Query, [Hit("https://a.example/1"), Hit("https://a.example/2"), Hit("https://a.example/3")]);

        Assert.Equal(3, _session.Resolve(text).Source?.Number);
    }

    [Theory]
    [InlineData("https://a.example/1")]
    [InlineData("-1")]
    [InlineData("1e3")]
    [InlineData("9")]
    public void Anything_but_a_known_number_is_refused(string text)
    {
        _session.AddResults(Query, [Hit("https://a.example/1")]);

        (ResearchSource? source, string? problem) = _session.Resolve(text);

        Assert.Null(source);
        Assert.NotNull(problem);
    }

    [Fact]
    public void The_panel_lists_chosen_sources_in_order_once_each()
    {
        _session.AddResults(Query, [Hit("https://a.example/1"), Hit("https://a.example/2"), Hit("https://a.example/3")]);

        (ResearchView? view, string? problem) = _session.Compose(" Raiden ", "Use the polearm.", "3, 1 ,3;2");

        Assert.Null(problem);
        Assert.Equal("Raiden", view!.Topic);
        Assert.Equal([3, 1, 2], view.Sources.Select(s => s.Number));
        Assert.Same(view, _session.LastView);
    }

    [Fact]
    public void The_panel_refuses_unknown_too_many_or_no_sources()
    {
        _session.AddResults(Query, Enumerable.Range(1, 10).Select(i => Hit($"https://a.example/{i}")));

        Assert.NotNull(_session.Compose("t", "s", "1, 42").Problem);
        Assert.NotNull(_session.Compose("t", "s", "1,2,3,4,5,6,7,8,9").Problem);
        Assert.NotNull(_session.Compose("t", "s", " , ").Problem);
        Assert.Null(_session.LastView);
    }

    [Fact]
    public void Pages_are_cached_by_source_and_focus()
    {
        _session.AddResults(Query, [Hit("https://a.example/1")]);
        var page = new PageText("https://a.example/1", "text", false, null);

        _session.CachePage(1, null, page);
        _session.CachePage(99, null, page);

        Assert.True(_session.TryGetPage(1, null, out PageText cached));
        Assert.Same(page, cached);
        Assert.False(_session.TryGetPage(1, "artifacts", out _));
        Assert.False(_session.TryGetPage(99, null, out _));
    }

    [Fact]
    public void A_new_conversation_forgets_everything()
    {
        _session.AddResults(Query, [Hit("https://a.example/1")]);
        _session.CachePage(1, null, new PageText("https://a.example/1", "text", false, null));
        _session.Compose("t", "s", "1");

        _session.Reset();

        Assert.Equal(0, _session.SourceCount);
        Assert.Null(_session.LastView);
        Assert.False(_session.TryGetPage(1, null, out _));
        Assert.Equal(1, _session.AddResults(Query, [Hit("https://z.example/")]).Single().Number);
    }

    [Fact]
    public void Search_results_are_formatted_with_their_numbers_and_grades()
    {
        IReadOnlyList<ResearchSource> sources = _session.AddResults(Query, [Hit("https://www.reddit.com/r/x", "Thread")]);

        string text = ResearchFormatter.Results(sources);

        Assert.StartsWith("[1] Thread\n", text.ReplaceLineEndings("\n"), StringComparison.Ordinal);
        Assert.Contains("reddit.com | Community (forum or Q&A site)", text, StringComparison.Ordinal);
    }
}
