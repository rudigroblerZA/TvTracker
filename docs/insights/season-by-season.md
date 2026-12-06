# Season by season

A chart of each season's rating, with the best and weakest season marked, whether the show is getting better or worse, and where it peaked.

![Season by season in the app](img/season-by-season.png)

## Where to find it

The "Season by season" card, first in the card grid of the Insights section ("What the numbers say") on the show page, `/shows/{id}`. The arc also gives "The arc" card in the [highlights](highlights.md).

## Who gets it

- No feature flag; every plan.
- Sign-in needed.

## What it shows

- **Trend line**: "Getting better season by season" (rising), "Rated lower season by season" (falling) or "Consistently rated across seasons" (steady).
- **Chart**: one column per season that has a provider rating, labelled "S1", "S2"… with the rating above it. This includes seasons with only one or two rated episodes and rated specials (as "S0"), which the best, weakest, trend and arc leave out. Columns are scaled across this show's own range, not 0-10, so a small difference is visible. Hovering a column gives "Season 2: 8.4 on TVmaze", plus our users' stars when there are enough.
- **Best and weakest**: marked in colour, with a legend, when the chart has 3 or more seasons.
- **Long runs**: with more than 12 seasons the chart is squeezed: ratings are printed only on the best and weakest, and labels only on season 1 and every fifth season.
- **The arc**, one of:
  - "Still peaking: season 5 is its best yet (8.9)."
  - "Peaked in season 2 (8.8); from season 4 on, it never got back there."
  - "Peaked in season 2 (8.8) and held up afterwards."

## How it's worked out

`SeasonsInsight` (stats, best, worst, trend) and `PatternsInsight` (the arc).

**Season stats.** For every season (specials are season 0): episode count, aired count, first and last air time, the runtime of its aired episodes, and a rating pair. The provider rating is the average of its aired, rated episodes, to 2 decimals. Our users' average counts only episodes with at least 5 ratings each, and shows only with 5 ratings in total.

**Seasons that count** (`RatedSeasons`). Regular seasons with at least `SeasonSummary.MinRatedEpisodes` = 3 rated aired episodes. Specials never count. The best and worst season, the trend and the arc all use only these.

**Best and worst.**

1. Rank the seasons that count by provider rating. This needs 2 of them.
2. With fewer than 2, rank regular seasons by our users' average instead (source `ours`); this also needs 2.
3. Best is the highest; worst the lowest, left out when it equals the best.

**Trend.** The least-squares slope of the counted seasons' ratings against their order (first = 0, second = 1, …), in rating points per season. Needs 3 seasons. Above `TrendThreshold` = +0.05 is "rising", below −0.05 "falling", else "steady".

**Arc.** Needs 3 counted seasons.

1. The peak is the first season to reach the highest rating.
2. A decline starts at the first season after the peak from which every later counted season, itself included, is at least `InsightRules.DeclineMargin` = 0.3 below the peak. If there is none, the show held up.
3. `PeakIsLatest` is true when the peak is the last counted season.

**Example.** Seasons rated 8.2, 8.8, 8.6, 8.3, 8.1. Best: season 2 (8.8). Worst: season 5 (8.1). Slope: −0.07 a season, so "falling". Arc: peak season 2. Season 3 is 0.2 below, not enough. Seasons 4 and 5 are 0.5 and 0.7 below, so the decline starts at season 4: "Peaked in season 2 (8.8); from season 4 on, it never got back there."

A decline costs points in the [worth-it score](worth-it.md), by the share of the running time from that season on.

## When there's nothing to show

- The card is absent with fewer than 2 seasons that have a provider rating.
- No trend line and no arc with fewer than 3 counted seasons.
- No best/weakest marks with fewer than 3 charted seasons.

## API

Part of `GET /api/v1/shows/{showId}/insights` (Analytics.API, signed in):

```json
"seasons": [ { "number": 1, "episodeCount": 10, "airedCount": 10,
               "firstAirsAtUtc": "…", "lastAirsAtUtc": "…", "runtimeMinutes": 450,
               "rating": { "external": 8.2, "ours": null, "ourCount": 3 } } ],
"bestSeason": { "number": 2, "rating": 8.8, "source": "external" },
"worstSeason": { "number": 5, "rating": 8.1, "source": "external" },
"trend": "falling",
"patterns": { "arc": { "peakSeason": 2, "peakRating": 8.8, "declineFromSeason": 4, "peakIsLatest": false } }
```

`trend` is `rising`, `falling`, `steady` or null. `source` is `external` or `ours`.

## In the code

- `src/TvTracker.InsightsEngine/Shows/SeasonsInsight.cs` (best, worst, trend), `Shows/PatternsInsight.cs` (`ArcFor`).
- `src/TvTracker.InsightsEngine/ShowInsightContext.cs` (`Seasons`, `RatedSeasons`, `SeasonSlope`, `SeasonSummary`), `SeasonStats.cs`, `SeasonHighlight.cs`, `Arc.cs`, `InsightRules.cs` (`DeclineMargin`).
- `src/Clients/TvTracker.UI/Components/SeasonBySeasonCard.razor`, `Components/Format.cs` (`Trend`), `InsightHighlights.razor`.
- Tests: `tests/Analytics.UnitTests/ShowSeasonRulesTests.cs` (`Well_rated_specials_are_not_a_season_in_the_arc_the_best_season_or_the_trend`, `A_decline_is_every_later_season_a_full_margin_below_the_peak`), `tests/UI.UnitTests/Components/ShowInsightsPanelTests.cs`.
