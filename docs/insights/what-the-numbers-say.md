# What the numbers say

The Insights section of a show page: the show's computed insights in one place. This page covers the section as a whole and its row of headline figures (rating, time to watch, followers, viewers up to date). Each card inside it has its own page.

![What the numbers say in the app](img/what-the-numbers-say.png)

## Where to find it

On the show page (`/shows/{id}`), below the season list. The section has the eyebrow "Insights" and the heading "What the numbers say" (`<section class="insights">`).

## Who gets it

- No feature flag for the section itself, the tags, the highlights that have no flag, the figures, Season by season, Episodes, Who's watching or Shared cast. Every plan gets them.
- Sign-in is needed. The API refuses a signed-out caller, and the UI does not ask for insights when nobody is signed in, so the section is absent.
- Some cards inside it have their own flags: [Is it worth it?](worth-it.md) (`worth-it`), [When it gets good](when-it-gets-good.md) (`gets-good`), [Does it stick the landing?](does-it-stick-the-landing.md) (`endings`), [What's next](whats-next.md) (`forecasts`), [Show DNA](show-dna.md) (`show-dna`) and the [season verdict](season-verdict.md) highlight (`season-verdict`).

## What it shows

In this order:

- **Made by**: who made the show, from the catalog (not an insight).
- **Tags**: see [Show tags](show-tags.md).
- **Highlights**: up to six coloured cards. See [Highlights](highlights.md).
- **Figures** (`.stat-tiles`), each shown only when there is data:
  - **TVmaze rating**: the provider's rating of the show (0-10).
  - **`<app name>` users**: our users' average stars and how many rated, for example "★ 4.2 (12)".
  - **Time to watch it all**: the running time of every aired regular episode, with the episode count ("to watch it all · 62 episodes").
  - **Following**: how many of our users follow the show now, the change in new follows, and a sparkline of new follows per week over the last 8 weeks.
  - **Up to date**: the share of viewers who have watched every aired regular episode ("of 40 viewers are up to date").
- **Cards** (`.insight-grid`): [Season by season](season-by-season.md), [Episodes](episodes.md), [Is it worth it?](worth-it.md), [When it gets good](when-it-gets-good.md), [Does it stick the landing?](does-it-stick-the-landing.md), [Call it](call-it.md), [What's next](whats-next.md), [Show DNA](show-dna.md), [Who's watching](whos-watching.md), [Shared cast](shared-cast.md).
- **Footer**: "Ratings from TVmaze and `<app name>` users. Updated hourly."

## How it's worked out

The whole section comes from one stored document per show. Analytics.Worker recomputes every show's document shortly after it starts and then every `Analytics:RefreshInterval` (default one hour). It runs the engine's stages in a fixed order, each adding its part: seasons, top episodes, run, next premiere, shared cast, patterns, tags, histograms, viewing, momentum, DNA, outlook, gets good, landing, season verdict, worth it. Analytics.API returns the stored document unchanged.

Rules shared by every part:

- **Aired** means the episode's air time is at or before the run's clock.
- **Regular episodes** are those in season 1 and up. Specials (season 0) are left out of the run, the tags, completion, DNA and the season comparisons.
- **Privacy minimums.** An average from our users shows only with at least `InsightRules.MinRatingsToShow` = 5 ratings. Viewing and follow figures need at least `InsightRules.MinUsersToShow` = 5 users.

The figures:

- **Rating pair.** `External` is the provider's show rating. `Ours` is the sum of our users' stars divided by the count, rounded to 2 decimals, and null with fewer than 5 ratings. `OurCount` is always given.
- **Run** (`RunInsight`). Counts aired regular episodes only. `Seasons` is the number of regular seasons with at least one aired episode. `RuntimeMinutes` is the sum of those episodes' runtimes; an episode with no known runtime adds 0. `LongestBreak` is the largest gap, in whole days, from one aired season's last aired episode to the next aired season's first episode.
- **Momentum** (`MomentumInsight`). Needs at least 5 current followers, else it is null. Each follow is put in a week by `weeksAgo = floor(days since the follow / 7)`; weeks 0 to 7 are kept, oldest first. `RecentFollows` is the sum of the last four weeks, `PreviousFollows` the four before.
  - The UI text is "no new follows in 4 weeks" when recent is 0; "+N in 4 weeks" when previous is 0; otherwise "+N in 4 weeks (up X%)" or "(down X%)", where X = |recent − previous| × 100 / previous in whole numbers.
  - Example: 3 follows in the last 28 days and 2 in the 28 before reads "+3 in 4 weeks (up 50%)".
- **Up to date** is `Viewing.CompletionRate`; see [Who's watching](whos-watching.md).

## When there's nothing to show

- Signed out, or the show has no stored document yet (a newly added show before the next run): the whole section is absent. The API answers 404 for a show without a document.
- A figure without data is left out: no TVmaze rating, fewer than 5 ratings from our users, no aired regular episodes, fewer than 5 followers, fewer than 5 viewers.

## API

`GET /api/v1/shows/{showId}/insights` on Analytics.API. Requires a signed-in caller. No query parameters.

- `200` with the stored `ShowInsights` document as JSON (camelCase).
- `404` when the show has no document.

Top-level fields: `showId`, `title`, `computedAtUtc`, `rating` (`external`, `ours`, `ourCount`), `seasons[]`, `bestSeason`, `worstSeason`, `trend`, `topEpisodes[]`, `run` (`seasons`, `airedEpisodes`, `runtimeMinutes`, `firstAiredUtc`, `lastAiredUtc`, `longestBreak`), `nextPremiere`, `sharedCast[]`, `histograms`, `viewing`, `momentum` (`followers`, `newFollowsByWeek[8]`, `recentFollows`, `previousFollows`), `patterns`, `tags[]`, `dna`, `outlook`, `getsGood`, `landing`, `seasonVerdict`, `worthIt`.

The endpoint is not behind any feature flag: the document carries every part, and the UI decides what to show.

## In the code

- `src/TvTracker.InsightsEngine/ShowInsights.cs`: the document.
- `src/TvTracker.InsightsEngine/ShowInsightContext.cs`, `InsightSources.cs`, `InsightRules.cs`, `InsightMath.cs`: shared figures, minimums and maths.
- `src/TvTracker.InsightsEngine/Shows/RunInsight.cs`, `Shows/MomentumInsight.cs`, `RunFacts.cs`, `Momentum.cs`, `RatingPair.cs`.
- `src/Services/Analytics/Analytics.Worker/Insights/InsightsPipeline.cs`, `InsightSourcesLoader.cs`, `InsightsServiceCollectionExtensions.cs` (stage order), `src/Services/Analytics/Analytics.Worker/InsightsRefresher.cs` (schedule).
- `src/Services/Analytics/Analytics.API/Apis/InsightsApi.cs` (`GetShowInsightsAsync`).
- `src/Clients/TvTracker.UI/Components/ShowInsightsPanel.razor`, `Components/Format.cs` (`Growth`, `Duration`), `Services/AnalyticsClient.cs` (`GetShowInsightsAsync`).
- Tests: `tests/Analytics.UnitTests/ShowInsightTests.cs`, `ShowSeasonRulesTests.cs`, `tests/UI.UnitTests/Components/ShowInsightsPanelTests.cs`.
