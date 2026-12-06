# Streaks

How many days and weeks in a row you have watched something, and which airing shows you keep up with, episode after episode, within a week of each one airing.

![Streaks in the app](img/streaks.png)

## Where to find it
The page `/streaks`. It is linked from Insights (the "Streaks" card) and from Up Next (the "Streaks" tool link: "What to watch this week to keep your streaks going").

## Who gets it
- Feature flag `streaks`, on by default.
- Every plan (Free, Pro, Family): the flag has no plan rule.
- Sign-in needed. Signed out, the page shows "Sign in to see your streaks."
- While the flag is off the page shows "not available" and the API answers 404.

## What it shows
- **Days in a row.** Your current run of days with at least one episode watched. Under it, either "Watch something today to keep it" (the run is alive but nothing is watched today yet) or "Best: N, from date to date" (your longest run ever).
- **Weeks in a row.** The same for weeks, Monday to Sunday. The warning reads "Watch something this week to keep it". The longest run's dates are its first Monday and its last Sunday.
- **Episodes kept up in a row, your best.** The longest kept-up run you have ever had on any show, with the show's name. Shown only when there is one.
- **Watch to keep them going.** Aired episodes that are still inside their 7-day window and would extend a current kept-up run. Each line reads like "S02E07 by Fri 6 Nov keeps your 4-episode run" ("by today" and "by tomorrow" for the nearest deadlines). Episodes are given by number only, never by title, because a due episode is one you have not seen.
- **Kept up.** The shows with a current kept-up run of 2 or more: "4 in a row, up to S02E06", with "· best N" when the show's longest run was longer than the current one.
- **Bulk note.** "N episodes marked in bulk (a back catalogue at once) aren't counted." Shown when any marks were left out.

## How it's worked out
Everything comes from your own watches, placed in your profile's time zone (the `tz` parameter; UTC when missing or unknown). Nobody else's data is involved, so there are no minimum counts.

**Bulk marks are left out first.** A bulk mark is `ShowFactRules.BulkMark` = 8 or more episodes of one show marked at the same moment. Such a mark says when a back catalogue was entered, not when it was watched. The number left out is returned as `bulkLeftOut`.

**Days and weeks** (`Streaks.Calendar`, `Streaks.Runs`):
1. Take the local dates of the remaining watches. Any episode counts, specials included.
2. A run is consecutive dates (or consecutive weeks, each week starting on Monday).
3. The longest run is the longest such sequence ever.
4. The current run is the run that ends today or yesterday (this week or last week). A run that ended earlier is over, and the current streak is 0.
5. `atRisk` is true when the current run ended yesterday (last week): it is still alive, but needs a watch today (this week). So a streak is not lost at midnight; it is lost when the following day (week) ends with nothing watched.

Example: today is Thursday. You watched on Monday, Tuesday and Wednesday. Days in a row is 3 and at risk. Watch anything on Thursday and it becomes 4. Watch nothing, and on Friday it is 0.

**Kept up** (`Streaks.KeptUp`, `Streaks.AcrossShows`), per show:
1. Take the show's aired regular episodes (season 1 and up; specials are left out), in air order, then by season and episode number.
2. Each episode is one of:
   - **kept**: watched no later than `Streaks.KeptUpDays` = 7 days after it aired, and no earlier than 1 day before it aired (the allowance covers a premiere screening or a mark made across time zones). When an episode has several watches, the earliest counts.
   - **due**: not watched, and its 7 days are not up yet. It is neither kept nor missed.
   - **missed**: watched too late (or too early), or not watched and the 7 days are over.
3. Episodes before the first kept one are ignored, so a show you joined late does not start with a broken run.
4. Due episodes are set aside. Over the rest, the **current run** is the number of kept episodes at the end with no miss among them, and the **longest run** is the longest unbroken sequence of kept episodes.
5. A show appears under "Kept up" when its current run is at least `MinKeptUp` = 2. Its due episodes then appear under "Watch to keep them going", with the deadline as a date in your time zone.
6. "Your best" is the longest run on any show, when it is at least 2.
7. A whole season released at once counts if each episode is watched within 7 days of the release.

Example: a show airs on Mondays at 21:00 UTC. You watched episodes 3, 4 and 5 two days after each aired, and episode 6 aired yesterday. Kept up shows "3 in a row, up to S01E05", and the due list shows S01E06 with next Monday as the deadline. If episode 6 is still unwatched when its 7 days end, the run drops to 0 and the show leaves the list.

**Order and limits** (`Streaks.Shown`): kept-up shows are ordered by the longest current run first, then title; due episodes by the soonest deadline, then the longer run, then the earlier episode. Each list shows at most `Streaks.MaxShows` = 12. A show that is no longer in the catalogue is left out.

**What is left out and why**
- Bulk marks, for days, weeks and kept-up alike. An episode marked only as part of a bulk mark has no watch time here, so for kept-up it counts as not watched: due while its window is open, missed after.
- Specials, for kept-up only.
- Episodes that aired more than 7 days before your earliest counted watch are not loaded; they could not have been kept.

## When there's nothing to show
- With no watches, both tiles show 0 and the "Kept up" section says: "None running right now. Watch two new episodes of an airing show within a week of each airing to start one."
- "Watch to keep them going" and the "your best" tile are hidden when empty.
- The API always answers 200 with zeros and empty lists; there is no 204.

## API
`GET /api/v1/me/streaks?tz={IANA time zone}` on Analytics.API. Signed in.

- `tz` is optional. Missing or unknown means UTC.
- 200 with the body below; 401 signed out; 404 while the flag is off.

```json
{
  "keptUpDays": 7,
  "bulkLeftOut": 24,
  "days":  { "current": 3, "longest": 12, "longestFrom": "2026-03-02", "longestTo": "2026-03-13", "atRisk": true },
  "weeks": { "current": 9, "longest": 9, "longestFrom": "2026-09-07", "longestTo": "2026-11-08", "atRisk": false },
  "keptUp": [ { "showId": "…", "title": "…", "posterUrl": "…", "current": 4, "longest": 6, "season": 2, "episode": 6 } ],
  "due":    [ { "showId": "…", "title": "…", "posterUrl": "…", "season": 2, "episode": 7, "watchBy": "2026-11-06", "streak": 4 } ],
  "best":   { "showId": "…", "title": "…", "posterUrl": "…", "current": 4, "longest": 6, "season": 1, "episode": 8 }
}
```

In `keptUp`, `season` and `episode` are the latest episode of the current run. In `best`, they are the last episode of the longest run. `best` is null when no show has a run of 2.

## In the code
- Rules: `src/TvTracker.InsightsEngine/Viewer/Streaks.cs`
- Shared helpers: `src/TvTracker.InsightsEngine/Viewer/ViewerRules.cs` (local dates, Monday-first weekdays), `src/TvTracker.InsightsEngine/Facts/ShowFactRules.cs` (`BulkMark`, `BulkMarks`)
- Endpoint: `src/Services/Analytics/Analytics.API/Apis/StreaksApi.cs` (time zone from `Viewer.Zone` in `Apis/Viewer.cs`)
- Page: `src/Clients/TvTracker.UI/Pages/StreaksPage.razor`; client call `AnalyticsClient.GetStreaksAsync`
- Tests: `tests/Analytics.UnitTests/StreaksTests.cs`, `tests/Analytics.IntegrationTests/ViewerInsightsApiTests.cs`
