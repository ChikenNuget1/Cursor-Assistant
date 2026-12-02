using CursorAssistant.Research;

namespace CursorAssistant.Tests.Research;

public sealed class SourceGraderTests
{
    private static readonly DateTimeOffset Now = new(2026, 12, 3, 12, 0, 0, TimeSpan.Zero);

    [Theory]
    [InlineData("https://learn.microsoft.com/en-us/dotnet/", SourceGrade.Official)]
    [InlineData("https://www.cdc.gov/flu/", SourceGrade.Official)]
    [InlineData("https://www.gov.uk/guidance", SourceGrade.Official)]
    [InlineData("https://www.nhs.uk/conditions/", SourceGrade.Official)]
    [InlineData("https://genshin.hoyoverse.com/en/news", SourceGrade.Official)]
    [InlineData("https://docs.someproduct.io/setup", SourceGrade.Official)]
    [InlineData("https://en.wikipedia.org/wiki/Raiden", SourceGrade.Reputable)]
    [InlineData("https://www.reuters.com/world/", SourceGrade.Reputable)]
    [InlineData("https://game8.co/games/Genshin-Impact/archives/1", SourceGrade.Reputable)]
    [InlineData("https://www.cs.ox.ac.uk/research", SourceGrade.Reputable)]
    [InlineData("https://www.reddit.com/r/Genshin_Impact/", SourceGrade.Community)]
    [InlineData("https://genshin-impact.fandom.com/wiki/Raiden_Shogun", SourceGrade.Community)]
    [InlineData("https://answers.microsoft.com/en-us/windows", SourceGrade.Community)]
    [InlineData("https://gamefaqs.gamespot.com/boards/", SourceGrade.Community)]
    [InlineData("https://forums.ubisoft.com/thread/1", SourceGrade.Community)]
    [InlineData("https://www.youtube.com/watch?v=abc", SourceGrade.Community)]
    [InlineData("https://best-builds-guide.xyz/raiden", SourceGrade.Unverified)]
    [InlineData("https://203.0.113.7/page", SourceGrade.Unverified)]
    public void Sources_are_graded_by_who_publishes_them(string url, SourceGrade expected)
    {
        Assert.Equal(expected, SourceGrader.Grade(url).Grade);
    }

    [Fact]
    public void Lookalike_domains_do_not_inherit_a_grade()
    {
        Assert.Equal(SourceGrade.Unverified, SourceGrader.Grade("https://notwikipedia.org/wiki/x").Grade);
        Assert.Equal(SourceGrade.Unverified, SourceGrader.Grade("https://wikipedia.org.evil.example/wiki/x").Grade);
    }

    [Fact]
    public void Old_dated_pages_may_be_outdated_and_news_ages_faster()
    {
        DateTimeOffset eighteenMonthsAgo = Now.AddMonths(-18);

        Assert.False(SourceGrader.Assess("https://ign.com/a", "Guide", eighteenMonthsAgo, Now).PossiblyOutdated);
        SourceAssessment news = SourceGrader.Assess("https://ign.com/a", "Guide", eighteenMonthsAgo, Now, SearchTopic.News);
        Assert.True(news.PossiblyOutdated);
        Assert.Equal("published Jun 2025", news.AgeNote);
        Assert.True(SourceGrader.Assess("https://ign.com/a", "Guide", Now.AddYears(-3), Now).PossiblyOutdated);
    }

    [Fact]
    public void Undated_pages_are_judged_by_the_year_in_their_title()
    {
        Assert.True(SourceGrader.Assess("https://ign.com/a", "Best Raiden build (2023 update)", null, Now).PossiblyOutdated);
        Assert.False(SourceGrader.Assess("https://ign.com/a", "Best Raiden build 2025", null, Now).PossiblyOutdated);
        Assert.False(SourceGrader.Assess("https://ign.com/a", "Best Raiden build", null, Now).PossiblyOutdated);
        Assert.Equal("Reputable (established publisher), possibly outdated (the title says 2023)",
            SourceGrader.Assess("https://ign.com/a", "Tier list 2021-2023", null, Now).Describe());
    }
}
