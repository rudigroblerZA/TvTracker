# Waiting room

The running shows you are caught up on, with when each one is back: the date when it is set, otherwise a forecast, otherwise "no word yet".

![Waiting room in the app](img/waiting-room.png)

## Where to find it

The page `/waiting` (`WaitingRoomPage.razor`), linked from Up Next under "More for your queue" ("Waiting room").

## Who gets it

- Flag `waiting-room`, on by default.
- No plan rule: every plan, including Free.
- Sign-in needed. Signed out, the page shows "Sign in to see when the shows you're caught up on are back."

## What it shows

One row per show (`ol.discovery`), soonest back first:

- **Poster, title and network** ("· HBO").
- **When it's back,** by `kind`:

| `kind` | Line |
| --- | --- |
| `episode` | "Next episode today / tomorrow / on Friday / on 14 March 2027" |
| `season` | "Season 3 premieres on 14 March 2027" (same day wording) |
| `forecast` | "Season 3 likely around March 2027 (Jan 2027 – Jun 2027)" |
| `forecast`, overdue | "Season 3 is overdue: it's been longer than its usual waits" |
| `unknown` | "No word on more yet" |

- **Renewal signal,** for forecasts and unknowns when the show has one: "78% of comparable seasons got another (a weak signal)".
- With the `while-you-wait` flag on, the intro links to "Something to watch while you wait →".

Dated lines are in normal text; forecasts and unknowns are muted.

## How it's worked out

Computed on request (`WaitingRoomApi.ComputeAsync`, `WaitingRoom.Of`).

**Which shows:** you have watched every aired regular episode (specials do not count), and the show's status is neither Ended nor Cancelled.

**When each is back,** first match wins:

1. `episode`: the soonest listed regular episode still to air belongs to the latest season that has aired episodes. The season is under way; that episode's air time is the date.
2. `season`: the show's stored insights have a next premiere (`ShowInsights.NextPremiere`). Its date and season number are used.
3. `season`: otherwise, the soonest listed episode still to air (in a later season). Its air time and season are used.
4. `forecast`: the stored insights have a next-season forecast (`Outlook.NextSeason`): a likely date with an earliest and latest (the 80% range), and whether it is already overdue.
5. `unknown`: none of the above.

For `forecast` and `unknown`, `renewal` carries how often comparable seasons got another one (`Outlook.Renewal.Share`, 0–1), when the show's insights have it.

**Order** (`WaitingRoom.Ordered`): dated returns (`episode`, `season`) first, then forecasts, then unknowns. Within a group, by date (a forecast by its likely date), soonest first; ties and unknowns by the latest aired episode, most recent first.

**Example.** You are caught up on three running shows. Show A is mid-season with its next episode listed for Friday: `episode`, first. Show B has no listed episodes but its insights forecast season 4 around March 2027: `forecast`, second. Show C has neither: `unknown`, last.

The forecasts and the renewal signal come from the hourly per-show insights; the waiting room only reads them.

## When there's nothing to show

- No caught-up running shows: "Nothing to wait for: you aren't caught up on any running show yet."
- A show you have skipped an aired episode of is not caught up and is not listed.
- Ended and cancelled shows are never listed.

## API

`GET /api/v1/me/waiting` on Analytics.API. No parameters. 200 always for a signed-in caller with the flag on (possibly an empty list); 404 when the flag is off; 401 when signed out.

```json
{
  "shows": [
    { "showId": "…", "title": "…", "posterUrl": "…", "network": "HBO",
      "kind": "season", "backAtUtc": "2027-03-14T02:00:00+00:00", "seasonNumber": 3,
      "likely": null, "earliest": null, "latest": null, "overdue": false,
      "renewal": null, "lastAiredUtc": "2026-05-24T02:00:00+00:00" },
    { "showId": "…", "title": "…", "posterUrl": "…", "network": null,
      "kind": "forecast", "backAtUtc": null, "seasonNumber": 4,
      "likely": "2027-03-10", "earliest": "2027-01-05", "latest": "2027-06-20", "overdue": false,
      "renewal": 0.78, "lastAiredUtc": "2026-02-11T03:00:00+00:00" }
  ]
}
```

## In the code

- Rules: `src/TvTracker.InsightsEngine/Viewer/WaitingRoom.cs`; `ShowProgress.AllWatched` in `Facts/ViewerFacts.cs`
- Endpoint: `src/Services/Analytics/Analytics.API/Apis/WaitingRoomApi.cs`; `Viewer.ProgressAsync` and `ShowDocuments` in `Apis/Viewer.cs`; `CopyRules.Running` in `Analytics.Data/CopyRules.cs`
- UI: `src/Clients/TvTracker.UI/Pages/WaitingRoomPage.razor`, `Models/WaitingRoom.cs`, `WaitingShow.cs`
- Client: `AnalyticsClient.GetWaitingRoomAsync` (cached for offline use)
- Tests: `tests/Analytics.UnitTests/ViewerInsightsTests.cs` (`A_show_is_back_with_its_next_episode_then_a_dated_season_then_unknown`, `The_waiting_room_lists_dated_returns_before_the_unknown`); `tests/Analytics.IntegrationTests/ViewerInsightsApiTests.cs` (`The_waiting_room_holds_the_running_shows_the_member_is_caught_up_on_with_their_next_episode`)
