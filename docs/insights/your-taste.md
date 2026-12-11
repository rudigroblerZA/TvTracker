# Your taste

How your star ratings compare with TVmaze's, the genres you rate highest, how much you watched in each of the last 12 months, and how many of your shows you are caught up on, still watching, or have dropped.

![Your taste in the app](img/your-taste.png)

## Where to find it
The "Your taste" section of the Stats page (`/stats`, reached from the account menu's "Stats" link). It sits below the page's own totals, which come from Catalog.API and are not part of this insight. The "Will you finish them?" list inside the section is a separate insight (the `forecasts` flag).

## Who gets it
- No feature flag: the endpoint is always there.
- Every plan (Free, Pro, Family).
- Sign-in needed. Signed out, the Stats page shows a sign-in prompt.
- The section is an extra: when Analytics cannot be reached, the rest of the Stats page still shows and this section is left out.

## What it shows
- **Rating bias.** A tag ("Generous rater", "Tough critic" or "In line with TVmaze") and a sentence: "Across N ratings, your stars (doubled to TVmaze's 0-10) are 0.8 points above TVmaze's on average."
- **You liked more than TVmaze / You liked less than TVmaze.** Up to three shows each, with your stars against the provider's rating ("★ 5 vs 7.4").
- **Genres you rate highest.** A bar per genre with your average stars and how many shows you rated in it.
- **The last 12 months.** A column per month, by time watched.
- **Finished, watching, dropped.** Three tiles, labelled "caught up", "watching" and "dropped (nothing for 30+ days)", and under "Pick one back up?" the five shows you dropped most recently, with "W of A episodes · last watched …".

## How it's worked out
From your own ratings and watches only, so it is always current and needs no minimum numbers of other people.

**Rating bias** (`Taste.Bias`):
1. For every show you rated that has a provider rating: difference = your stars × 2 − the provider's rating (0–10).
2. The same for every episode you rated that has a provider rating.
3. With fewer than `MinComparedRatings` = 3 differences, there is no bias.
4. The average difference is rounded to two decimals. Within `Taste.InLineMargin` = 0.5 of zero it is "in line"; above, "kinder"; below, "harsher".
5. "Kinder" lists the shows you rated at least `ListedDifference` = 1 point above the provider, largest difference first, at most `MaxListedShows` = 3. "Harsher" is the same below. Only shows are listed, not episodes.

Example: you gave 5 stars to a show rated 7.4 (difference +2.6), 4 stars to one rated 8.5 (−0.5) and 3 stars to one rated 6.0 (0). The average is +0.7: "Generous rater", and the first show is listed under "You liked more than TVmaze".

**Genres** (`Taste.Genres`): each rated show counts in every one of its genres. A genre needs `MinRatedPerGenre` = 2 rated shows. Genres are ordered by your average stars, then by how many shows you rated, and the first `MaxGenres` = 8 are shown. The provider's average for the same shows is returned too.

**Months** (`Taste.Months`): episodes and minutes for each of the `Taste.MonthsShown` = 12 months up to and including the current one, in your profile's time zone (`tz`; UTC when missing or unknown). A watch at 21:00 on 31 January in New York counts in January there, though it is February in UTC. An unknown running time adds 0 minutes. Bulk marks are not left out here.

**Finished, watching, dropped** (`Taste.Progress`), over every show you have a watch on that is still in the catalogue:
- **Finished**: every aired regular episode is watched (specials never keep a show from being finished). The page labels this tile "caught up".
- **Dropped**: episodes left, and your latest watch of the show is more than `InsightRules.StoppedAfterDays` = 30 days ago.
- **Watching**: episodes left, and a watch within those 30 days.
- "Pick one back up?" lists the `MaxRecentlyDropped` = 5 dropped shows with the most recent last watch.

## When there's nothing to show
- Fewer than three comparable ratings: "Rate a few more shows or episodes to see how your taste compares with TVmaze's." (`bias` is null.)
- The genres block is hidden when no genre has two rated shows.
- The months chart is hidden when every month has 0 minutes.
- The three tiles are hidden when all three counts are 0.
- The API always answers 200; empty parts come back as null or empty lists.

## API
`GET /api/v1/me/taste?tz={IANA time zone}` on Analytics.API. Signed in.

- `tz` is optional and only affects the months. Missing or unknown means UTC.
- 200 with the body below; 401 signed out.

```json
{
  "bias": {
    "compared": 41, "averageDifference": 0.7, "label": "kinder",
    "kinder":  [ { "showId": "…", "title": "…", "posterUrl": "…", "stars": 5, "externalRating": 7.4 } ],
    "harsher": []
  },
  "genres": [ { "genre": "Drama", "rated": 12, "averageStars": 4.25, "averageExternal": 8.1 } ],
  "months": [ { "year": 2026, "month": 1, "episodes": 31, "minutes": 1420 }, "… 12 entries, oldest first" ],
  "progress": {
    "finished": 9, "watching": 4, "dropped": 6,
    "recentlyDropped": [ { "showId": "…", "title": "…", "posterUrl": "…", "watched": 14, "aired": 62, "lastWatchedAtUtc": "2026-08-02T20:15:00" } ]
  }
}
```

`label` is "kinder", "harsher" or "in line".

## In the code
- Rules: `src/TvTracker.InsightsEngine/Viewer/Taste.cs`
- Shared: `src/TvTracker.InsightsEngine/InsightRules.cs` (`StoppedAfterDays`), `src/TvTracker.InsightsEngine/Facts/ViewerFacts.cs` (`ShowProgress`)
- Endpoint: `src/Services/Analytics/Analytics.API/Apis/TasteApi.cs`; progress per show from `Viewer.ProgressAsync` in `Apis/Viewer.cs`
- UI: `src/Clients/TvTracker.UI/Pages/StatsPage.razor` (the `<h2>Your taste</h2>` section); client call `AnalyticsClient.GetTasteAsync`
- Tests: `tests/Analytics.UnitTests/ViewerInsightsTests.cs` (`Rating_above_the_provider_is_kinder_and_needs_three_to_compare`)
