# Your backlog

The shows you follow but have not started, ranked by how much they are likely worth your time, each with a plain verdict. Plus the shows you dropped, and whether to go back.

![Your backlog in the app](img/your-backlog.png)

## Where to find it
The page `/backlog`, linked from Up Next (the "Your backlog" card). The feature is called "Backlog triage" in the flag list and the README.

## Who gets it
- Feature flag `backlog-triage`, on by default.
- Every plan (Free, Pro, Family): the flag has no plan rule.
- Sign-in needed. Signed out, the page shows "Sign in to triage the shows you mean to watch."
- While the flag is off the page shows "not available" and the API answers 404.
- The "Dropped: worth going back?" section also needs the `worth-going-back` flag, which is off by default.

## What it shows
- **Totals.** Hours on your list; how long it takes to clear at your pace ("6 weeks to clear at your 5 h a week"); hours "saved by letting go"; hours "saved by essential cuts". The last three show only when they apply.
- **A group per verdict**, in this order:

  | Verdict key | Heading | Blurb on the page |
  |---|---|---|
  | `start-next` | Start next | The best value for your time. |
  | `worth-it` | Worth it | Good picks, after those. |
  | `long` | Long, but worth it | A big commitment. The essential cut gets you the best of it in less time. |
  | `ends-badly` | Ends badly | Good on the way, but the ending lets it down. Go in knowing. |
  | `let-it-go` | Let it go | Unlikely to be worth the hours, going by its ratings and your taste. |

- **Each show.** Episodes and running time, a link to its essential cut with the cut's length (long shows that have one), the reasons behind its value, and the value itself as a pill ("Worth your time, out of 10").
- **Dropped: worth going back?** Each dropped show with where you stopped, when, how much is left, and its comeback verdict (see the "Is it worth going back?" insight for those rules).

## How it's worked out
From your own follows, watches and ratings, plus each show's stored insights, on request.

**What is on the backlog.** Shows you follow with no watch at all, that have at least one aired regular episode. Analytics does not see Tracking's "plan to watch" status; followed and not started is what that status mostly means.

**Length.** A show's episodes are its aired regular episodes (specials are left out). Its minutes are their running times added up; an episode with no known running time counts as the average of the show's known ones.

**Value** (`ShowValue.Assess`), on the rating's 0–10 scale:
1. Start from the provider's rating. A show without one counts as `UnratedValue` = 7.0. Reason: "Rated 8.2".
2. **Your taste.** When you have liked genres and the show has genres: add `TasteWeight` 0.6 × (the share of the show's genres that you like − 0.5). All liked adds 0.3; none takes 0.3 away; half changes nothing. Reason, when any genre matches: "Your kind of show: Drama, Crime".
3. **How it ends**, from the show's landing verdict:

   | Verdict | Points | Reason |
   |---|---|---|
   | sticks | +0.3 | Sticks the landing |
   | great-finale | +0.3 | Great finale |
   | weaker-last-season | −0.1 | Weaker last season |
   | finale-lets-down | −0.3 | The finale lets it down |
   | fizzles | −0.5 | Fizzles out at the end |
   | as-it-ran, or none | 0 | (no reason) |

4. The value is rounded to two decimals.
5. A slow start adds a reason but does not change the value: when the show gets good `InsightRules.SlowStartMinutes` = 180 minutes in or later, "Slow start: gets good at S01E06, 4 h in".

**Your liked genres** (`ShowValue.LikedShows`, `ShowValue.LikedGenres`). A show you liked is one you rated `LikedStars` = 4 stars or more, or watched at least `FinishedShare` = 80% of. The liked genres are the genres of those shows. With four or more liked shows, a genre needs two of them, so one stray show does not define your taste.

**Verdict** (`Backlog.Assess`), the first that fits:
1. Value below `LetGoBelow` = 7.0: **let-it-go**.
2. The landing verdict is "fizzles" or "finale-lets-down" and the value is below `EndsBadlyBelow` = 8.0: **ends-badly**.
3. The show runs `Backlog.LongMinutes` = 2,400 minutes (40 hours) or more: **long**.
4. Otherwise **worth-it**.

Then the `StartNext` = 3 worth-it shows with the highest value become **start-next**. Long shows are never start-next.

Examples:
- Rated 8.2, genres Drama and Crime, you like both, sticks the landing, 30 hours: 8.2 + 0.3 + 0.3 = 8.8. Worth it, and start next if it is among your best three.
- Rated 7.1, one genre that you do not like, no ending verdict: 7.1 − 0.3 = 6.8. Let it go.
- Rated 8.4, genres half liked, fizzles: 8.4 + 0 − 0.5 = 7.9. Ends badly.
- Rated 8.6, 70 hours: Long, but worth it.

**Order** (`Backlog.Of`): by verdict in the order of the table above, then by value, highest first.

**Essential cut length.** For long shows, `cutMinutes` is the running time of the show's "lean" essential cut, when the show can be cut and the cut is shorter than the whole.

**Dropped shows.** A show is dropped when your latest watch of it is more than `InsightRules.StoppedAfterDays` = 30 days ago and aired episodes remain after the furthest one you watched. The `Comeback.MaxShows` = 40 most recently dropped are included.

**Totals:**
- `minutes`: the backlog shows' minutes plus what is left of each dropped show.
- `yourMinutesPerWeek`: your pace, as the catch-up planner measures it. Take your watches of the last `CatchUp.PaceWeeks` = 8 weeks, add up each day's minutes capped at 240 a day, and divide by 8.
- `weeksToClear`: `minutes` divided by the pace, rounded up. Null when the pace is 0.
- `letGoMinutes`: the minutes of let-it-go shows, plus what is left of dropped shows whose comeback verdict is "worse".
- `cutSavesMinutes`: for shows with a `cutMinutes`, the whole length minus the cut.

The page turns weeks into "N weeks" under 9, months (weeks / 4.35) under 104, and years after.

## When there's nothing to show
- No backlog shows and no dropped shows: "Nothing waiting. Follow shows you mean to start, and they're triaged here."
- A verdict group with no shows is not drawn.
- The pace tile is hidden when you have no recent pace; the two "saved" tiles when they are 0.
- The API always answers 200 and always includes the dropped shows; the page hides that section while `worth-going-back` is off.

## API
`GET /api/v1/me/backlog` on Analytics.API. Signed in. No parameters.

- 200 with the body below; 401 signed out; 404 while the flag is off.

```json
{
  "minutes": 21840,
  "yourMinutesPerWeek": 310,
  "weeksToClear": 71,
  "letGoMinutes": 3600,
  "cutSavesMinutes": 1500,
  "shows": [
    {
      "showId": "…", "title": "…", "posterUrl": "…",
      "episodes": 62, "minutes": 2976, "cutMinutes": 1476,
      "value": 9.1, "verdict": "long",
      "reasons": [ "Rated 8.5", "Your kind of show: Drama", "Sticks the landing" ]
    }
  ],
  "dropped": [
    {
      "showId": "…", "title": "…", "posterUrl": "…", "watched": 14, "aired": 40,
      "lastWatchedAtUtc": "2026-04-02T21:10:00",
      "stoppedAt": { "episodeId": "…", "seasonNumber": 2, "episodeNumber": 4, "title": "…" },
      "verdict": "better", "beforeYouStopped": 7.6, "ahead": 8.1, "aheadEpisodes": 26, "aheadMinutes": 1170,
      "betterFrom": { "seasonNumber": 3, "restOfSeason": false, "average": 8.3 },
      "getsGoodAt": null, "yourAverage": null
    }
  ]
}
```

A show's `verdict` is "start-next", "worth-it", "long", "ends-badly" or "let-it-go". A dropped show's `verdict` is "gets-good", "better", "same", "worse" or "unknown".

## In the code
- Rules: `src/TvTracker.InsightsEngine/Viewer/Backlog.cs`, `src/TvTracker.InsightsEngine/Viewer/ShowValue.cs` (value and reasons), `src/TvTracker.InsightsEngine/LandingVerdicts.cs` (ending points), `src/TvTracker.InsightsEngine/InsightRules.cs`
- Related rules it reuses: `Viewer/Comeback.cs` (dropped shows), `Viewer/CatchUp.cs` (`PaceOf`), `Viewer/EssentialCut.cs` (the lean cut)
- Endpoint: `src/Services/Analytics/Analytics.API/Apis/BacklogApi.cs`, with `Apis/ShowValueFacts.cs` (liked genres, running times), `ComebackApi.AllAsync`, `CatchUpApi.PaceAsync` and `ShowLoads` in `Apis/Viewer.cs`
- Page: `src/Clients/TvTracker.UI/Pages/BacklogPage.razor`; card on `Pages/UpNext.razor`; dropped rows drawn by `Components/ComebackText.razor`; client call `AnalyticsClient.GetBacklogAsync`
- Tests: `tests/Analytics.UnitTests/ShowValueTests.cs`, `tests/Analytics.IntegrationTests/ViewerInsightsApiTests.cs` (the backlog test)
