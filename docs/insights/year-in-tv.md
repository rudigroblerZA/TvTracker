# Year in TV

A recap of one year of your viewing: how much you watched, your top shows, your rhythm, how your taste moved since the year before, and what you finished, caught up on and left behind.

![Year in TV in the app](img/year-in-tv.png)

## Where to find it
The page `/year`, with the year in the address (`/year?year=2025`) so a recap can be bookmarked. It is linked from Stats (`/stats`, the "Your year in TV" tool link). The page heading reads "Your 2026 in TV".

## Who gets it
- Feature flag `year-in-tv`, on by default.
- Pro and Family plans (`plans: "plus,family"` in `flagd.json`; `plus` is the key of the plan the app calls Pro). On Free the Stats link is still shown, marked with the plan that unlocks it, and the API answers 404.
- Sign-in needed. Signed out, the page shows "Sign in to see your year in TV."

## What it shows
- **Year chips.** Every year you have viewing in, latest first, when there is more than one.
- **Tiles.** Hours watched; episodes; shows, and how many were new to you; days with TV, and your longest run of days.
- **Bulk note.** "N episodes marked many at once aren't counted, since when you watched them isn't known."
- **Most watched.** Your top five shows by time, with episodes and time each.
- **Your rhythm.** Busiest month, biggest day, the network you watched most with its share of your time, and a bar per genre (top five).
- **How your taste moved since the year before.** Up to three lines such as "More "short episodes" · Episode length", from the DNA of the shows you watched. (Show DNA is the set of 0–1 traits each show has in its insights.)
- **Highlights.** The best rated episode you watched, and "You called it": a well-rated show you followed before most of its followers here.
- **Finished / Caught up / Left behind.** Up to eight shows each, as chips.

## How it's worked out
From your own watches and follows and the catalogue, in your profile's time zone (`tz`; UTC when missing or unknown). Only "called it" looks at other people, and it has its own minimum.

**Which watches count.** Bulk marks are left out: `ShowFactRules.BulkMark` = 8 or more episodes of one show marked at the same moment ("watched up to S05E10") say when they were marked, not watched. The number left out of the shown year is returned as `bulk`. Each remaining watch falls on its local date.

**Which year** (`YearInTv.Split`). The year asked for, when it lies between your first year with viewing and the current year. Otherwise the latest year with viewing. With no viewing at all, the current year.

**The figures** (`YearInTv.Of`), all over the shown year's watches:
- `episodes`: the number of watches. Specials count.
- `minutes`: the episodes' running times added up. An episode with no known running time adds 0.
- `shows`: shows watched that are still in the catalogue. `newShows`: those whose first counted watch ever falls in this year.
- `daysWatched`: local dates with at least one watch. `longestStreak`: the most dates in a row within the year.
- `busiestDay` and `busiestMonth`: the most minutes, then the most episodes.
- `topShows`: the `MaxShows` = 5 shows with the most minutes, then the most episodes.
- `genres`: a show's minutes count towards every one of its genres; the five genres with the most minutes, each with its share of the year's minutes. Because a show can have several genres, the shares can add up to more than 100%.
- `topNetwork`: the network with the most minutes and its share.
- `bestEpisode`: the regular (non-special) episode with the highest provider rating among those you watched. On a tie, the one you watched first.

**Finished, caught up, left behind** (`YearInTv.Progress`). For each show watched in the year, most watched first, looking at its aired regular episodes and at all your watches of it (bulk marks included, since a bulk-marked show is watched all the same):
- **Finished**: the show has ended (status Ended or Cancelled), every aired regular episode is watched, and the last one in air order is among this year's counted watches.
- **Caught up**: the same, for a show that is still running.
- **Left behind**: not every episode is watched, and your latest watch of the show is more than `InsightRules.StoppedAfterDays` = 30 days before the judging moment. That moment is now for the current year, and 31 December 23:59:59 UTC for a past year (`YearInTv.AsOf`).
- Each list holds at most `MaxListed` = 8.

**Taste shift** (`YearInTv.Shift`). Needs watches in both the shown year and the year before.
1. For each year, average each DNA trait over the year's shows, weighting each show by the minutes you watched of it (at least 1).
2. Keep the traits whose averages differ by at least `YearInTv.MinShift` = 0.1.
3. Show the `MaxShifts` = 3 largest moves. Each names the end of the trait you moved towards: its high end when this year's value is higher, its low end when lower.

Example: "episode length" averaged 0.62 last year and 0.45 this year. The move is 0.17, so it is listed, towards the trait's low end.

**Called it** (`YearInTv.CalledIt`).
1. Take the shows you followed during the year (local year) whose provider rating is at least `CalledItMinRating` = 7.5.
2. Keep those with at least `InsightRules.MinUsersToShow` = 5 followers here, you included.
3. For each, "ahead" is the share of the other followers who followed after you.
4. Keep those where ahead is at least 0.5. Show the one with the highest ahead, then the highest rating.

Example: you followed a show rated 8.1 in March. Nine other people follow it, seven of them from April on. Ahead is 7 / 9 = 78%: "followed 14 March, before 78% of its 10 followers here".

## When there's nothing to show
- No counted watches in the shown year: "Nothing watched in 2026 yet. Mark episodes as you watch and your year fills in here." The API still answers 200, with zeros and empty lists.
- The year chips show only with more than one year.
- The taste section is hidden without a year before to compare with, or when no trait moved 0.1.
- "You called it" is hidden unless a show passes all four steps above.
- Finished, Caught up and Left behind are each hidden when empty.

## API
`GET /api/v1/me/year?year={year}&tz={IANA time zone}` on Analytics.API. Signed in.

- `year` is optional. A year outside the range described above falls back to the latest year with viewing; it is not an error.
- `tz` is optional. Missing or unknown means UTC.
- 200 with the body below; 401 signed out; 404 while the flag is off for the caller (including a Free plan).

```json
{
  "year": 2026,
  "years": [2026, 2025, 2024],
  "episodes": 412, "minutes": 18340, "shows": 23, "newShows": 9, "bulk": 62,
  "daysWatched": 171, "longestStreak": 12,
  "busiestDay": { "date": "2026-02-14", "episodes": 8, "minutes": 410 },
  "busiestMonth": { "month": 2, "name": "February", "episodes": 61, "minutes": 2790 },
  "topShows": [ { "showId": "…", "title": "…", "posterUrl": "…", "episodes": 40, "minutes": 2200 } ],
  "genres": [ { "name": "Drama", "minutes": 11200, "share": 0.61 } ],
  "topNetwork": { "name": "HBO", "minutes": 4100, "share": 0.22 },
  "finished": [], "caughtUp": [], "leftBehind": [],
  "bestEpisode": { "showId": "…", "showTitle": "…", "posterUrl": "…", "seasonNumber": 2, "episodeNumber": 9, "title": "…", "rating": 9.4 },
  "shift": [ { "key": "…", "name": "…", "from": 0.45, "to": 0.62, "toward": "…" } ],
  "calledIt": { "showId": "…", "title": "…", "posterUrl": "…", "followedAtUtc": "2026-03-14T19:02:00", "ahead": 0.78, "followers": 10, "rating": 8.1 }
}
```

In `shift`, `from` is the shown year's value and `to` is the year before's. `finished`, `caughtUp` and `leftBehind` hold the same show objects as `topShows`.

## In the code
- Rules: `src/TvTracker.InsightsEngine/Viewer/YearInTv.cs` (the longest run of days reuses `Streaks.Runs` in `Viewer/Streaks.cs`)
- Shared helpers: `src/TvTracker.InsightsEngine/Viewer/ViewerRules.cs`, `src/TvTracker.InsightsEngine/Facts/ShowFactRules.cs` (`BulkMark`, `HasEnded`), `src/TvTracker.InsightsEngine/InsightRules.cs`
- Endpoint: `src/Services/Analytics/Analytics.API/Apis/YearInTvApi.cs`
- Page: `src/Clients/TvTracker.UI/Pages/YearInTvPage.razor`; link on `Pages/StatsPage.razor`; client call `AnalyticsClient.GetYearInTvAsync`
- Tests: `tests/Analytics.UnitTests/ViewerInsightsTests.cs` (the recap's year, the judging moment), `tests/Analytics.UnitTests/ViewerEdgeTests.cs` (a season dropped at once), `tests/Analytics.IntegrationTests/PaidInsightsApiTests.cs`
