# Episodes

A show's episodes in numbers: how even they are, how its season finales do, its best episodes, the best of each season, and how the ratings spread.

![Episodes in the app](img/episodes.png)

## Where to find it

The "Episodes" card in the Insights section ("What the numbers say") of the show page, `/shows/{id}`. Consistency and finales also give the "Episode to episode" and "Season finales" cards in the [highlights](highlights.md).

## Who gets it

- No feature flag; every plan.
- Sign-in needed.

## What it shows

- **Consistency**, one sentence:
  - steady: "Episodes rarely stray far from the show's usual standard (spread 0.24)."
  - varied: "Some episodes stand out, some dip (spread 0.41)."
  - rollercoaster: "Episode quality swings widely, from standouts to misfires (spread 0.72)."
- **Finales**, one sentence:
  - one season compared: "The season finale rated 0.4 above the rest of the season."
  - at least half beat their season: "Finales deliver: 4 of 5 rated above the rest of their season, by +0.4 on average."
  - otherwise: "Finales tend to fall short: only 1 of 5 rated above the rest of their season (-0.2 on average)."
- **Top episodes**: up to 5, each with its provider rating, its code (S02E09), its title and, when there are enough, our users' stars. Titles of episodes you have not watched are hidden by the spoiler shield.
- **Best episode of each season**: one per season, shown when there are at least 2; open by default with 6 or fewer.
- **Episodes by TVmaze rating**: a column chart in half-point buckets, shown with at least 2 buckets.
- **`<app name>` users (N ratings)**: how many gave the show 5, 4, 3, 2 and 1 stars.

## How it's worked out

**Consistency** (`PatternsInsight`). The sample standard deviation (dividing by n − 1) of the provider ratings of all aired, rated episodes, rounded to 2 decimals. Needs `InsightRules.MinRatedEpisodesForConsistency` = 20 of them. Below `SteadySpread` = 0.3 is "steady"; `RollercoasterSpread` = 0.6 or more is "rollercoaster"; between is "varied".

**Finales** (`PatternsInsight`). For each regular season that is fully aired and has at least 3 rated episodes:

1. The finale is the season's last episode to air (episodes that aired together go by number).
2. Difference = the finale's rating − the average rating of the season's other rated episodes. A season whose finale is unrated is skipped.

`Seasons` is how many seasons were compared, `BeatSeasonAverage` how many differences are above 0, `AverageDifference` their mean to 2 decimals. Example: differences of +0.6, +0.3, −0.1 give 3 seasons, 2 that beat, and +0.27 on average.

**Top episodes** (`TopEpisodesInsight`). From all aired episodes, specials included, that have a provider rating or at least 5 ratings from our users. Ordered by provider rating (none counts as 0), then our users' average, then season and episode number, so ties come out in episode order. The first `TopEpisodesPerShow` = 5 are kept.

**Best episode of each season** (`PatternsInsight`). For each season with rated aired episodes (season 0 included), the highest provider rating; ties go to the lower episode number.

**Histograms** (`HistogramsInsight`).

- Provider: each aired, rated episode goes in the bucket floor(rating × 2) / 2, so 7.5 holds ratings from 7.5 up to 8. Every bucket from the lowest to the highest is listed, empty ones included.
- Our users: the count of each star value, 1 to 5, given to the show itself. Null with fewer than 5 ratings in total.

Our users' averages on episodes follow the same minimum: an episode's ratings count only with at least `InsightRules.MinRatingsToShow` = 5 of them.

Consistency feeds the [worth-it score](worth-it.md) and [Show DNA](show-dna.md); finales feed Show DNA.

## When there's nothing to show

- No consistency sentence with fewer than 20 rated episodes.
- No finale sentence with no finished season of 3 or more rated episodes and a rated finale.
- No top episodes with no rated aired episode.
- Our users' histogram needs 5 ratings of the show.
- The card is absent only when the document has no top episodes, patterns or histograms at all (documents stored before those parts existed).

## API

Part of `GET /api/v1/shows/{showId}/insights` (Analytics.API, signed in):

```json
"topEpisodes": [ { "episodeId": "…", "seasonNumber": 2, "episodeNumber": 9, "title": "…", "airsAtUtc": "…",
                   "rating": { "external": 9.6, "ours": 4.8, "ourCount": 14 } } ],
"patterns": {
  "finales": { "seasons": 3, "beatSeasonAverage": 2, "averageDifference": 0.27 },
  "seasonBests": [ { "seasonNumber": 1, "episodeId": "…", "episodeNumber": 8, "title": "…", "rating": 9.1 } ],
  "consistency": { "spread": 0.41, "label": "varied" },
  "arc": { "peakSeason": 2, "peakRating": 8.8, "declineFromSeason": 4, "peakIsLatest": false }
},
"histograms": { "ourStars": [0, 1, 2, 5, 6], "externalEpisodes": [ { "from": 7.5, "count": 12 } ] }
```

`ourStars[0]` is the count of 1-star ratings. `finales`, `consistency`, `arc` and `ourStars` can be null.

## In the code

- `src/TvTracker.InsightsEngine/Shows/PatternsInsight.cs`, `Shows/TopEpisodesInsight.cs`, `Shows/HistogramsInsight.cs`.
- `src/TvTracker.InsightsEngine/EpisodePatterns.cs`, `FinaleStats.cs`, `SeasonBest.cs`, `Consistency.cs`, `TopEpisode.cs`, `Histograms.cs`, `HistogramBucket.cs`, `InsightRules.cs`, `ShowInsightContext.cs` (`FinaleOf`, `OurEpisodeRatings`).
- `src/Clients/TvTracker.UI/Components/EpisodeInsightsCard.razor`, `InsightHighlights.razor`.
- Tests: `tests/Analytics.UnitTests/ShowSeasonRulesTests.cs` (`A_seasons_finale_is_the_last_to_air_not_the_highest_numbered`, `Top_episodes_that_tie_come_out_in_episode_order_whatever_order_they_were_loaded_in`), `tests/UI.UnitTests/Components/ShowInsightsPanelTests.cs` (`The_best_episodes_are_named_only_once_watched`).
