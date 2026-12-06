# Your TV clock

When you watch: a week-by-hour picture of your last year of viewing, what kind of viewer that makes you, how your sittings go, and when you watch each of your top shows.

![Your TV clock in the app](img/your-tv-clock.png)

## Where to find it
The page `/tv-clock`, linked from Insights (the "Your TV clock" tool link).

## Who gets it
- Feature flag `tv-clock`, on by default.
- Pro and Family plans (`plans: "plus,family"` in `flagd.json`; `plus` is the key of the plan the app calls Pro). On Free the Insights link is still shown, marked with the plan that unlocks it, and the API answers 404.
- Sign-in needed. Signed out, the page shows "Sign in to see when you watch."

## What it shows
- **Labels.** Up to two viewer types, each with the share behind it, for example "Night owl · 41% after 10 pm". When none applies: "All-rounder · no time of day or week stands out."
- **Counts.** Episodes and hours watched in the period, and your peak hour ("Fridays at 21:00").
- **Your week.** A grid of 7 weekdays (Monday first) by 24 hours. A darker cell means more minutes. Under it, the share of minutes for mornings, daytime, evenings and late nights, and for weekends.
- **Your sittings.** How many sittings, the average episodes and time in one, the share that were binges of three or more, and your longest sitting with its show and date.
- **When you watch what.** Your five most watched shows, each with when you mostly watch it ("Mostly evenings, at weekends") and the time spent.
- **Bulk note.** "N episodes marked in bulk (eight or more at once) are left out: they say when you caught the app up, not when you watched."

## How it's worked out
From your own watches of the last year (marked at or after now minus one year), in your profile's time zone (`tz`; UTC when missing or unknown). Specials count like any episode.

1. **Bulk marks are left out.** `ShowFactRules.BulkMark` = 8 or more episodes of one show marked at the same moment. The number left out is returned as `bulkLeftOut`.
2. **Enough to say anything.** With fewer than `TvClock.MinWatches` = 10 watches left, only the counts are returned (`enough` is false).
3. **Placing a watch** (`TvClock.Placed`). A mark is usually made at the end of an episode, so the watch is placed at the mark minus half the episode's running time. An episode with no known running time counts as `DefaultRuntime` = 30 minutes. All of the episode's minutes go to the weekday and hour of that placed time, in your time zone.
   Example: you mark a 60-minute episode at 23:10. It is placed at 22:40, so 60 minutes go to the 22:00 cell of that day.
4. **Parts of the day** (`TvClock.Parts`): mornings 05:00–11:00, daytime 11:00–17:00, evenings 17:00–22:00, late nights 22:00–05:00. A share is that part's minutes divided by all minutes, rounded to two decimals.
5. **Weekend share**: Saturday's and Sunday's minutes over all minutes. An even week would be 2/7, about 29%.
6. **Labels.** Each label has a share and a fixed threshold:

   | Key | Name | Share of minutes | Threshold |
   |---|---|---|---|
   | `night-owl` | Night owl | 22:00–05:00 | 35% |
   | `early-bird` | Early bird | 05:00–11:00 | 30% |
   | `lunch-break` | Lunch-break viewer | 11:00–14:00 | 30% |
   | `prime-time` | Prime-timer | 19:00–23:00 | 50% |
   | `weekend-binger` | Weekend binger | Saturday and Sunday | 55% |
   | `weeknight-regular` | Weeknight regular | Monday to Friday (1 minus the weekend share) | 85% |

   A label applies when its share reaches its threshold. The labels that apply are ordered by share divided by threshold (how far past the threshold, relative to it), and the first two are shown.
   Example: 42% of minutes after 22:00 and 60% on weekends. Night owl is 0.42 / 0.35 = 1.2, weekend binger is 0.60 / 0.55 = 1.09. Both show, night owl first.
7. **Peak hour**: the grid cell with the most minutes.
8. **Sittings** (`TvClock.Sittings`). Go through the marks in order, across all shows. A mark joins the sitting of the mark before it when the time between the two marks is at most the later episode's running time plus `SittingGap` = 30 minutes. Otherwise it starts a new sitting.
   - A **binge** is a sitting of `TvClock.BingeEpisodes` = 3 or more episodes. The binge share is binges over all sittings.
   - The **longest sitting** is the one with the most episodes, then the most minutes. It is named after the show most of its episodes belong to; "and N more" counts the other shows in it. Its date is the day it started.
   Example: marks at 20:45, 21:40 and 22:30 for three 45-minute episodes. Each gap (55 and 50 minutes) is within 45 + 30 = 75 minutes, so this is one sitting of three episodes: a binge.
9. **When you watch what.** The `MaxShows` = 5 shows with the most minutes. For each: the part of the day holding most of its minutes and that part's share, and `weekend` when more than half of its minutes are on Saturday or Sunday. The page says "Mostly" when the part's share is 60% or more, otherwise "Often".

A show that is no longer in the catalogue still counts in the grid and the totals, but is not listed.

## When there's nothing to show
- Fewer than 10 watches in the last year, after bulk marks: "There's not enough to read a clock from yet: N episodes marked one at a time in the last year. Mark episodes as you watch them and come back." The API answers 200 with `enough: false`, an all-zero grid, empty lists and null `peak` and `sittings`.
- The sittings and shows sections are hidden when empty.

## API
`GET /api/v1/me/tv-clock?tz={IANA time zone}` on Analytics.API. Signed in.

- `tz` is optional. Missing or unknown means UTC.
- 200 with the body below; 401 signed out; 404 while the flag is off for the caller (including a Free plan).

```json
{
  "enough": true,
  "since": "2025-12-06",
  "episodes": 312,
  "minutes": 14280,
  "bulkLeftOut": 40,
  "grid": [[0, 0, 0, "… 24 hours of minutes, Monday first, 7 rows"]],
  "labels": [ { "key": "night-owl", "name": "Night owl", "share": 0.42 } ],
  "peak": { "weekday": 4, "hour": 21, "minutes": 620 },
  "periods": [ { "key": "morning", "name": "Mornings", "share": 0.03 }, "… daytime, evening, night" ],
  "weekendShare": 0.38,
  "sittings": {
    "count": 140, "averageEpisodes": 2.2, "averageMinutes": 102, "bingeShare": 0.31,
    "longest": { "date": "2026-02-14", "episodes": 8, "minutes": 410, "showId": "…", "title": "…", "posterUrl": "…", "shows": 1 }
  },
  "shows": [ { "showId": "…", "title": "…", "posterUrl": "…", "minutes": 2400, "period": "night", "periodShare": 0.71, "weekend": false } ]
}
```

`since` is the day of the first watch counted, or the day a year ago when there are none. `weekday` is 0 (Monday) to 6 (Sunday).

## In the code
- Rules: `src/TvTracker.InsightsEngine/Viewer/TvClock.cs`
- Shared helpers: `src/TvTracker.InsightsEngine/Viewer/ViewerRules.cs`, `src/TvTracker.InsightsEngine/Facts/ShowFactRules.cs` (`BulkMark`)
- Endpoint: `src/Services/Analytics/Analytics.API/Apis/TvClockApi.cs`
- Page: `src/Clients/TvTracker.UI/Pages/TvClockPage.razor`; client call `AnalyticsClient.GetTvClockAsync`
- Tests: `tests/Analytics.UnitTests/ViewerInsightsTests.cs` (the clock tests), `tests/Analytics.IntegrationTests/ViewerInsightsApiTests.cs`
