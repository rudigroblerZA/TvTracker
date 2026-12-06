# Show tags

Short labels for how a show is released and watched, such as "Bingeable", "Drops all at once" or "Fan favorite", each with the fact behind it.

![Show tags in the app](img/show-tags.png)

## Where to find it

- **Show page** (`/shows/{id}`): a row of tags at the top of the Insights section ("What the numbers say"), `ul.show-tags`. Each tag shows its label and its detail.
- **Show cards** (search results, home, lists and elsewhere): up to 2 tags per card.
- **Search**: a filter by tag.

## Who gets it

- No feature flag; every plan.
- Sign-in needed. Signed-out visitors see no tags on cards or show pages.

## What it shows

A tag has a key, a label and a detail. In the order they appear on the show page:

| Key | Label | Detail example |
| --- | --- | --- |
| `drops-at-once` | "Drops all at once" or "Drops in parts" | "Season 2: all 8 episodes on 14 Mar 2025" / "Season 2: 8 episodes in 2 drops" |
| `bingeable` | "Bingeable" | "8 episodes · 6.5 h" (one season) / "About 8 episodes a season · all 34 in 33 h" |
| `weekend-binge` | "Weekend binge" | "All of it in 6.5 h" |
| `fan-favorite` | "Fan favorite" | "★ 4.5 from 12 `<app name>` users" / "Rated 8.9 by TVmaze's viewers" |
| `limited-series` | "Limited series" | "One season, 7 episodes" |
| `quick-episodes` | "Quick episodes" | "About 22 min each" |
| `long-running` | "Long-running" | "12 seasons since 2005" |
| `prolific-creator` | "Prolific creator" or "Prolific producer" | "Chuck Lorre, 19 shows behind the camera" |

On the show page the prolific tag is left out when the "made by" block above already highlights a prolific maker.

On cards, tags are picked in this order of preference: fan-favorite, prolific-creator, weekend-binge, bingeable, drops-at-once, limited-series, long-running, quick-episodes. "Bingeable" is dropped when the show is also a weekend binge. A tag that search is filtered by comes first.

## How it's worked out

`TagsInsight` asks every tag rule in order. All rules count aired regular episodes only (no specials).

- **Drops all at once / in parts** (`DropsAtOnceRule`). Take the latest full season: fully aired, at least 3 episodes. If all its episodes came out on one UTC date: "Drops all at once". If they came out on at most `MaxDropDays` = 3 dates with at least two episodes per date on average (episodes ≥ 2 × dates): "Drops in parts". Otherwise no tag; weekly release is not tagged.
- **Bingeable** (`BingeableRule`). All of:
  - nothing left to air: at least one regular season has aired episodes, every listed regular season is fully aired, and at least 3 episodes have aired;
  - at most `BingeableMaxEpisodesPerSeason` = 10 aired episodes per aired season on average;
  - total runtime at most `BingeableMaxMinutes` = 3,000 minutes (50 h).
- **Weekend binge** (`WeekendBingeRule`). Nothing left to air (as above) and a total runtime above 0 and at most `WeekendBingeMaxMinutes` = 720 minutes (12 h).
- **Fan favorite** (`FanFavoriteRule`). Our users' average is at least `FanFavoriteMinStars` = 4.3 (the average exists only with 5 or more ratings); else the provider's show rating is at least `FanFavoriteMinExternal` = 8.5.
- **Limited series** (`LimitedSeriesRule`). Exactly one regular season with aired episodes, and the show has ended (status Ended or Cancelled).
- **Quick episodes** (`QuickEpisodesRule`). The typical runtime (upper median of known runtimes) is at most `QuickEpisodeMaxMinutes` = 30.
- **Long-running** (`LongRunningRule`). At least `LongRunningMinSeasons` = 10 regular seasons with aired episodes.
- **Prolific creator / producer** (`ProlificMakerRule`). Someone credited as making the show has at least `ProlificMinShows` = 10 shows behind the camera on the provider. The one with the most shows is named (ties go to the lower person id). The label is "Prolific creator" when their roles on this show include Creator or Developer, else "Prolific producer".

Runtimes in details are written as "45 min", "6.5 h" (under 10 hours) or "33 h".

**Example.** A finished show with 3 seasons of 8, 8 and 10 episodes of 50 minutes, the last season released on one day. Latest full season on one date: "Drops all at once". Average 8.7 episodes a season and 1,300 minutes in all: "Bingeable" ("About 9 episodes a season · all 26 in 22 h"). 1,300 minutes is over 720, so no "Weekend binge". Three seasons: not limited, not long-running. Typical runtime 50: no "Quick episodes".

After each run, changed tags are published as `ShowTagsChangedIntegrationEvent` so the catalog can filter search by tag; every show's tags are sent again after the worker starts and then daily.

## When there's nothing to show

- A show that matches no rule has an empty tag list, and the row is absent.
- A show with no stored document yet is missing from the batch result, and its cards show no tags.

## API

On Analytics.API, signed in:

- `GET /api/v1/shows/{showId}/insights`: the `tags` array of the show document.
- `GET /api/v1/insights/tags?ids={id},{id},…`: the tags of several shows at once, for cards.
  - `ids`: comma-separated show ids. Values that are not ids are ignored; duplicates count once. More than 100 gives `400` "At most 100 shows at a time."
  - `200` with an object keyed by show id. Shows without a document or without tags in it are left out.

```json
{ "0b6e…": [ { "key": "bingeable", "label": "Bingeable", "detail": "About 9 episodes a season · all 26 in 22 h" } ] }
```

## In the code

- `src/TvTracker.InsightsEngine/Tags/ShowTagRules.cs`: one class per rule.
- `src/TvTracker.InsightsEngine/ShowTags.cs` (keys and thresholds), `ShowTag.cs`, `Shows/TagsInsight.cs`.
- `src/Services/Analytics/Analytics.Worker/Insights/InsightsServiceCollectionExtensions.cs` (rule order), `InsightSourcesLoader.cs` (`ProlificMakerByShow`), `Publications/TagsPublication.cs`.
- `src/Services/Analytics/Analytics.API/Apis/InsightsApi.cs` (`GetTagsAsync`).
- `src/Clients/TvTracker.UI/Components/ShowInsightsPanel.razor`, `Components/ShowCard.razor`, `Components/ShowTagOptions.cs` (search filter labels), `Services/ShowTagStore.cs` (batching and card choice), `Services/AnalyticsClient.cs` (`GetTagsAsync`).
