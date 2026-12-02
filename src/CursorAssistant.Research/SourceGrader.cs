using System.Globalization;
using System.Text.RegularExpressions;

namespace CursorAssistant.Research;

/// <summary>How much a source can be trusted, judged from who publishes it.</summary>
public enum SourceGrade
{
    /// <summary>The maker of the thing, or a government or standards body: official sites and documentation.</summary>
    Official,

    /// <summary>An established publisher, reference work, or academic site.</summary>
    Reputable,

    /// <summary>Forums, wikis anyone can edit, social media, videos, and personal blogs.</summary>
    Community,

    /// <summary>A site the grader doesn't know, so nothing supports trusting it.</summary>
    Unverified,
}

/// <summary>A source's grade, whether it may be out of date, and a few words on why.</summary>
public sealed record SourceAssessment(SourceGrade Grade, string Reason, bool PossiblyOutdated, string? AgeNote)
{
    /// <summary>For example "Official (government site)" or "Community (forum), possibly outdated (published Mar 2022)".</summary>
    public string Describe()
    {
        string text = $"{Grade} ({Reason})";
        return PossiblyOutdated ? $"{text}, possibly outdated ({AgeNote})" : text;
    }
}

/// <summary>
/// Grades sources by their address, with lists of well-known sites and a few naming rules, and flags
/// ones that may be out of date. It is a guide for the model and the user, not a guarantee: a reputable
/// site can be wrong, and an unknown one can be right.
/// </summary>
public static partial class SourceGrader
{
    /// <summary>A dated page older than this may be out of date.</summary>
    public static readonly TimeSpan StaleAfter = TimeSpan.FromDays(730);

    /// <summary>For news searches, a page older than this may be out of date.</summary>
    public static readonly TimeSpan NewsStaleAfter = TimeSpan.FromDays(365);

    private static readonly string[] CommunityLabels = ["forum", "forums", "community", "communities", "discuss", "discussion", "discussions", "answers", "social", "boards"];

    private static readonly string[] DocumentationLabels = ["docs", "doc", "developer", "developers", "support", "learn", "help", "kb", "documentation"];

    // Most specific entry wins, so answers.microsoft.com (community) beats microsoft.com (official).
    private static readonly Dictionary<string, (SourceGrade Grade, string Reason)> Sites = BuildSites();

    public static SourceAssessment Assess(string url, string title, DateTimeOffset? published, DateTimeOffset now, SearchTopic topic = SearchTopic.General)
    {
        (SourceGrade grade, string reason) = Grade(url);
        (bool outdated, string? note) = Age(title, published, now, topic);
        return new SourceAssessment(grade, reason, outdated, note);
    }

    public static (SourceGrade Grade, string Reason) Grade(string url)
    {
        if (!Uri.TryCreate(url, UriKind.Absolute, out Uri? uri) || uri.HostNameType != UriHostNameType.Dns)
        {
            return (SourceGrade.Unverified, "unknown site");
        }

        string host = uri.IdnHost.ToLowerInvariant().TrimEnd('.');
        string[] labels = host.Split('.');

        (SourceGrade Grade, string Reason)? listed = null;
        string? listedEntry = null;
        for (int i = 0; i < labels.Length - 1 && listed is null; i++)
        {
            string candidate = string.Join('.', labels, i, labels.Length - i);
            if (Sites.TryGetValue(candidate, out (SourceGrade, string) entry))
            {
                listed = entry;
                listedEntry = candidate;
            }
        }

        // A forum on a vendor's own domain is still people's posts, unless that exact host is listed.
        string first = labels[0] == "www" && labels.Length > 2 ? labels[1] : labels[0];
        if (CommunityLabels.Contains(first) && !string.Equals(listedEntry, host, StringComparison.Ordinal))
        {
            return (SourceGrade.Community, "forum");
        }

        if (listed is { } site)
        {
            return site;
        }

        if (IsGovernment(labels))
        {
            return (SourceGrade.Official, "government site");
        }

        if (IsAcademic(labels))
        {
            return (SourceGrade.Reputable, "academic site");
        }

        if (labels.Length > 2 && DocumentationLabels.Contains(first))
        {
            return (SourceGrade.Official, "product documentation");
        }

        return (SourceGrade.Unverified, "unknown site");
    }

    private static (bool Outdated, string? Note) Age(string title, DateTimeOffset? published, DateTimeOffset now, SearchTopic topic)
    {
        if (published is { } date && date <= now)
        {
            TimeSpan limit = topic == SearchTopic.News ? NewsStaleAfter : StaleAfter;
            return now - date > limit
                ? (true, "published " + date.ToString("MMM yyyy", CultureInfo.InvariantCulture))
                : (false, null);
        }

        // Undated pages: a title like "Best builds 2023" says when it was written.
        int newest = 0;
        foreach (Match match in Year().Matches(title))
        {
            int year = int.Parse(match.ValueSpan, CultureInfo.InvariantCulture);
            if (year >= 1990 && year <= now.Year)
            {
                newest = Math.Max(newest, year);
            }
        }

        return newest > 0 && newest <= now.Year - 2 ? (true, $"the title says {newest}") : (false, null);
    }

    private static bool IsGovernment(string[] labels)
    {
        string tld = labels[^1];
        string second = labels.Length > 1 ? labels[^2] : string.Empty;
        return tld is "gov" or "mil" or "int"
            || second is "gov" or "gouv" or "gob" or "go" or "govt" or "gc" or "nhs" or "bund" && tld.Length == 2
            || tld == "eu" && second == "europa";
    }

    private static bool IsAcademic(string[] labels)
    {
        string tld = labels[^1];
        string second = labels.Length > 1 ? labels[^2] : string.Empty;
        return tld == "edu" || second is "edu" or "ac" && tld.Length == 2;
    }

    private static Dictionary<string, (SourceGrade, string)> BuildSites()
    {
        var sites = new Dictionary<string, (SourceGrade, string)>(StringComparer.Ordinal);
        void Add(SourceGrade grade, string reason, params string[] hosts)
        {
            foreach (string host in hosts)
            {
                sites[host] = (grade, reason);
            }
        }

        Add(SourceGrade.Official, "official documentation",
            "learn.microsoft.com", "developer.mozilla.org", "docs.python.org", "python.org", "w3.org", "whatwg.org", "ietf.org",
            "rfc-editor.org", "nodejs.org", "docs.github.com", "kernel.org", "rust-lang.org", "go.dev", "golang.org", "java.com",
            "docs.oracle.com", "isocpp.org", "cppreference.com", "postgresql.org", "mysql.com", "sqlite.org", "git-scm.com",
            "docker.com", "kubernetes.io", "react.dev", "vuejs.org", "angular.dev", "typescriptlang.org", "nuget.org", "npmjs.com",
            "pypi.org", "unity.com", "unrealengine.com", "godotengine.org", "blender.org", "archlinux.org", "debian.org", "ubuntu.com");
        Add(SourceGrade.Official, "official site",
            "microsoft.com", "windows.com", "xbox.com", "apple.com", "google.com", "android.com", "chromium.org", "mozilla.org",
            "amazon.com", "aws.amazon.com", "nvidia.com", "amd.com", "intel.com", "steampowered.com", "valvesoftware.com",
            "playstation.com", "nintendo.com", "epicgames.com", "ea.com", "blizzard.com", "battle.net", "riotgames.com",
            "leagueoflegends.com", "playvalorant.com", "hoyoverse.com", "mihoyo.com", "ubisoft.com", "bethesda.net", "rockstargames.com",
            "square-enix.com", "bandainamcoent.com", "capcom.com", "sega.com", "minecraft.net", "mojang.com", "roblox.com",
            "pathofexile.com", "warframe.com", "callofduty.com", "fortnite.com", "who.int", "un.org", "europa.eu", "oecd.org", "imf.org",
            "worldbank.org", "github.blog", "openai.com", "anthropic.com");
        Add(SourceGrade.Reputable, "reference work",
            "wikipedia.org", "britannica.com", "merriam-webster.com", "oxfordreference.com", "dictionary.cambridge.org", "investopedia.com");
        Add(SourceGrade.Reputable, "established publisher",
            "reuters.com", "apnews.com", "bbc.com", "bbc.co.uk", "nytimes.com", "theguardian.com", "washingtonpost.com", "wsj.com",
            "bloomberg.com", "ft.com", "economist.com", "npr.org", "pbs.org", "cnn.com", "cbc.ca", "abc.net.au", "aljazeera.com",
            "theverge.com", "arstechnica.com", "wired.com", "techcrunch.com", "engadget.com", "zdnet.com", "cnet.com", "tomshardware.com",
            "anandtech.com", "pcworld.com", "howtogeek.com", "techradar.com", "theregister.com", "9to5mac.com", "macrumors.com",
            "nature.com", "science.org", "sciencedirect.com", "springer.com", "wiley.com", "pnas.org", "thelancet.com", "nejm.org",
            "bmj.com", "mayoclinic.org", "clevelandclinic.org", "hopkinsmedicine.org", "ign.com", "gamespot.com", "pcgamer.com",
            "polygon.com", "eurogamer.net", "rockpapershotgun.com", "kotaku.com", "gamerant.com", "thegamer.com", "vg247.com",
            "gamesradar.com", "dexerto.com", "game8.co", "mobalytics.gg", "maxroll.gg", "icy-veins.com", "u.gg", "op.gg",
            "prydwen.gg", "metacritic.com", "howlongtobeat.com", "pcgamingwiki.com", "digitalfoundry.net");
        Add(SourceGrade.Reputable, "preprint archive", "arxiv.org");
        Add(SourceGrade.Community, "forum or Q&A site",
            "reddit.com", "stackoverflow.com", "stackexchange.com", "superuser.com", "serverfault.com", "askubuntu.com",
            "quora.com", "answers.microsoft.com", "discussions.apple.com", "steamcommunity.com", "gamefaqs.gamespot.com",
            "resetera.com", "neogaf.com", "hoyolab.com", "discord.com", "github.com", "gitlab.com", "news.ycombinator.com");
        Add(SourceGrade.Community, "wiki anyone can edit",
            "fandom.com", "wiki.gg", "fextralife.com", "wikia.org", "neoseeker.com", "gamepress.gg", "wikihow.com");
        Add(SourceGrade.Community, "social media or video",
            "youtube.com", "youtu.be", "x.com", "twitter.com", "facebook.com", "instagram.com", "tiktok.com", "twitch.tv",
            "threads.net", "bsky.app", "linkedin.com", "pinterest.com");
        Add(SourceGrade.Community, "blog",
            "medium.com", "dev.to", "substack.com", "blogspot.com", "wordpress.com", "tumblr.com", "hashnode.dev");
        return sites;
    }

    [GeneratedRegex(@"(?<!\d)(?:19|20)\d\d(?!\d)")]
    private static partial Regex Year();
}
