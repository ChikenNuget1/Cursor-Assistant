# ADR 0011: Web research through a search API, numbered sources, and a panel that never takes focus

- Status: Accepted
- Date: 2026-12-03

## Context

Phase 5 lets the assistant answer questions that need the web, with the milestone that while a game
has focus on one monitor, "what's the recommended build for this character?" gets researched, the
sources appear on another monitor without pulling the user out of the game, and a short answer is
spoken.

That needs three things the assistant didn't have: a way to search, a way to read pages, and
somewhere to show sources. Each comes with risks. A model that can fetch any address can be steered
by a web page into calling local services (`http://192.168.1.1/...`) or into sending what it has seen
to a site of an attacker's choosing, encoded in a URL. Opening the user's browser activates it, which
takes the keyboard away from the game. And whatever the model reads on the web is untrusted.

## Decision

**Search and page reading go through Tavily.** `CursorAssistant.Research` defines `ISearchProvider`
and `IPageReader`; `TavilyClient` implements both against Tavily's `/search` and `/extract`
endpoints. Tavily fetches pages on its servers, so nothing the model asks for is ever fetched from
this PC or its network. Reading uses basic extraction and retries with advanced extraction when the
text comes back short (pages built by scripts), returns Markdown cleaned of images and link
addresses, and cuts long pages at a line break near 15,000 characters. An optional `focus` asks
Tavily for the five most relevant passages instead. The key is a secret like the provider keys:
entered only in the settings window, read per request, sent only in the `Authorization` header, never
logged, audited, or shown to the model. HTTP errors become plain sentences (bad key, rate limit,
credits used up).

**The model never handles an address.** `web.search` returns numbered sources; `web.read_page` and
`research.show` take those numbers. `ResearchSession` (one per conversation, in memory only) numbers
results as they arrive, keeps a number for the whole conversation, reuses it when a page turns up
again, and drops any result whose address the URL policy refuses (other schemes, credentials in the
URL, local or private hosts). So the model can't make the app fetch or show an address it chose, and
it can't encode data into one. The only text the model sends anywhere is the search query (and the
read focus), which goes to Tavily. Both are marked sensitive, so the audit log records their length,
not their text. A new conversation, a provider change, a resume after the emergency stop, and an
agent restart all clear the session.

**Sources are graded.** `SourceGrader` gives each source a grade from who publishes it: Official
(vendor and product documentation, government and international bodies, `docs.`/`support.`-style
subdomains), Reputable (reference works, established news, tech, science and game publishers,
academic domains), Community (forums, Q&A, wikis anyone can edit, social media, video, blogs, and
any `forum.`/`community.` host even on a vendor's domain), or Unverified (anything else: nothing
supports trusting it). Lists match whole domain labels, most specific first, so lookalikes such as
`wikipedia.org.evil.example` get nothing. A source is flagged as possibly outdated when its publish
date is over two years old (one year for news) or, if undated, when its title names a year two or
more years back. The model sees the grade and the reason with every result, and the system prompt
tells it to prefer Official and Reputable sources and to say when sources disagree or may be out of
date. The grade is a guide, not a verdict, and the panel says so.

**The panel never takes focus.** `research.show` (topic, summary, source numbers) opens
`ResearchPanelWindow`, a WPF window with `WS_EX_NOACTIVATE`, `WS_EX_TOOLWINDOW`, shown without
activation and placed with `SWP_NOACTIVATE`. It goes on the monitor chosen in settings, or else one
the user isn't working on (the companion's, then the primary, then the largest), on the side away
from the companion; with one monitor it sits beside the user's window. It lists the sources with
grade badges and previews the selected one in WebView2. The preview is locked down: private
(InPrivate) profile, no dev tools, context menus, script dialogs, host objects, web messages,
autofill or password saving; downloads, permission requests, external protocol launches, basic-auth
and client-certificate prompts refused; new-window requests opened in place; and every navigation,
frame, and subresource checked against the URL policy, so pages can't reach local or private
addresses. "Open in my browser" is the user's own click.

**Tools.** `web.search` and `web.read_page` are a new `Research` category: Companion mode,
read-only, and not paused with screen awareness (they don't look at the screen). `research.show` is
`Presentation`, like the speech bubble. All three are in the default policy and can be disabled
there.

## Alternatives considered

- **Fetching pages from this PC** (HttpClient plus a readability extractor, or Playwright/CDP): more
  control and no third party, but it makes the app a fetcher of model-chosen addresses (SSRF against
  the local network, exfiltration through URLs) and needs DNS-rebinding defences. Rejected for now.
- **Brave Search, Bing, Google Programmable Search:** search only, so page reading would still be
  local. Tavily was chosen (by the user) because it does both and its free tier (1,000 credits a
  month) covers casual use.
- **Opening sources in the user's browser:** activates the browser and leaves the game. Kept only as
  the user's explicit "Open in my browser".
- **Showing extracted text instead of a live page:** safer still, but images, tables, and layout
  matter for builds and guides. The live preview is sandboxed instead.

## Consequences

- Research works in Companion mode, so a gamer can ask without raising the mode.
- Searches and pages read are processed by Tavily; the settings window says so. Without a key the
  tools say how to add one.
- Verified live: with Character Map standing in for the game, the panel opened on the other monitor,
  loaded two real pages, and switched between them; no window of the app or of WebView2 came to the
  front (a recorder sampled the foreground every few milliseconds).
- The preview loads pages from the user's connection, like visiting them. Hostnames aren't resolved
  before loading, so a public name pointing at a private address isn't caught by the URL policy
  (Chromium's own private-network protections still apply).
