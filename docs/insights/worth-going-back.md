# Worth going back?

For a show you stopped watching part-way, it tells you whether what is left is better than, the same as, or worse than the stretch where you stopped.

![Worth going back? in the app](img/worth-going-back.png)

## Where to find it

- On the show page, signed in: the card headed "Worth going back?" (`ComebackSection.razor`, `aria-labelledby="comeback-title"`). It appears only for a show you dropped.
- On the backlog (`/backlog`): the group "Dropped: worth going back?", one row per dropped show with the same verdict text.

In the code this insight is called the comeback.

## Who gets it

- Flag `worth-going-back`, **off** by default.
- No plan rule: when the flag is on, every plan gets it.
- Sign-in needed.

## What it shows

- **Where you stopped:** "You stopped at S02E04 · {title}, 3 months ago, with 14 episodes (11 h) left." The title is shown because you have seen that episode.
- **A headline and the figures behind it:**

| Verdict | Headline | Detail |
| --- | --- | --- |
| `gets-good` | It gets good soon | "Its slow start turns at S02E03, 4 episodes (3 h) after where you stopped." (or "the very next episode") |
| `better`, same season | It picks up later this season | "The rest of the season rates 8.1, against 7.4 for the episodes before you stopped." |
| `better`, later season | It gets better from season N | "Season 3 rates 8.1, against 7.4 for the episodes before you stopped." |
| `same` | More of the same | "What's left rates 7.5, like the 7.4 of where you stopped." |
| `worse` | It doesn't recover | "What's left rates 6.9, below the 7.4 of where you stopped." |
| `unknown` | Hard to say | "Too few of its episodes are rated to tell." |

- **Your own ratings:** when you rated three or more of its episodes, the detail ends with "You rated what you saw 7.0."
- The turn ahead is named by its number only, never its title, since you have not seen it.
- Colour: good for `gets-good` and `better`, bad for `worse`, neutral otherwise. The backlog lists dropped shows in the order gets-good, better, same, unknown, worse.

## How it's worked out

**Dropped** (`Comeback.Build`): you have watched at least one aired regular episode, your latest watch of the show is more than 30 days ago (`InsightRules.StoppedAfterDays = 30`), and aired episodes remain after the furthest one you watched. Episodes you skipped before that point do not count as left.

**Ratings** are the essential cut's: the provider's, averaged with our users' once 5 of them rated the episode.

**The two sides.**

- *Before you stopped:* the last 10 rated episodes (`Window = 10`) up to and including the furthest one you watched, in air order. An episode you skipped on the way counts too. Averaged and rounded to one decimal.
- *Ahead:* every rated episode after it, averaged and rounded to one decimal.
- Each side needs at least 3 rated episodes (`MinRated = 3`); otherwise it is null.

**Better from where?** With a "before" figure, the seasons ahead are checked in order (the rest of the season you stopped in comes first). The first one with at least 3 rated episodes whose average is at least 0.3 above the "before" figure (`Margin = 0.3`) is where it picks up.

**A slow start still ahead.** If the show's stored insights have a "gets good" turn and that episode is after the furthest one you watched, it is reported with how many episodes and minutes lie in between.

**The verdict, first match wins:**

1. `gets-good`: the turn is still ahead.
2. `unknown`: either side is null.
3. `better`: a season ahead clears the margin.
4. `worse`: "before" minus "ahead" is at least 0.3.
5. `same`: anything else.

**Your average:** your stars × 2 over the episodes of this show you rated, with three or more, rounded to one decimal.

**Worked example.** You stopped at S02E04. The last 10 rated episodes up to there average 7.4. The rest of season 2 (6 rated episodes) averages 7.5: 0.1 higher, not enough. Season 3 averages 7.9: 0.5 higher. Everything ahead averages 7.8. No slow-start turn is ahead. Verdict `better`, "It gets better from season 3".

**The backlog's list** (`ComebackApi.AllAsync`): shows whose latest watch is more than 30 days ago and that are not fully watched, the 40 most recently dropped (`MaxShows = 40`).

## When there's nothing to show

- The endpoint answers 204 unless you dropped the show: nothing watched, watched within the last 30 days, nothing left, or the show unknown to Analytics. The show page then shows no card.
- The backlog's group is hidden when no show is dropped or the flag is off.
- With too few ratings on either side the verdict is `unknown` ("Hard to say").

## API

`GET /api/v1/shows/{showId}/comeback` on Analytics.API. 200 with the verdict, or 204. 404 when the flag is off for the caller; 401 when signed out.

```json
{
  "showId": "…", "title": "…", "posterUrl": "…",
  "watched": 14, "aired": 28,
  "lastWatchedAtUtc": "2026-08-30T21:10:00",
  "stoppedAt": { "episodeId": "…", "seasonNumber": 2, "episodeNumber": 4, "title": "…" },
  "verdict": "better",
  "beforeYouStopped": 7.4,
  "ahead": 7.8,
  "aheadEpisodes": 14, "aheadMinutes": 672,
  "betterFrom": { "seasonNumber": 3, "restOfSeason": false, "average": 7.9 },
  "getsGoodAt": null,
  "yourAverage": 7.0
}
```

`betterFrom` is set only for `better`. `getsGoodAt` is `{ seasonNumber, episodeNumber, episodesAway, minutesAway }` when a turn is ahead.

There is no list endpoint of its own. The dropped shows come in the `dropped` field of `GET /api/v1/me/backlog`, which is behind the `backlog-triage` flag.

## In the code

- Rules: `src/TvTracker.InsightsEngine/Viewer/Comeback.cs`; `ViewerRules.Split` and `TurnAhead` in `Viewer/ViewerRules.cs`; `InsightRules.StoppedAfterDays`
- Endpoint: `src/Services/Analytics/Analytics.API/Apis/ComebackApi.cs` (`AllAsync` is called by `BacklogApi.cs`)
- UI: `src/Clients/TvTracker.UI/Components/ComebackSection.razor`, `Components/ComebackText.razor`, `Pages/BacklogPage.razor`, `Models/Comeback.cs`
- Client: `AnalyticsClient.GetComebackAsync` (and `GetBacklogAsync` for the list)
- Tests: `tests/Analytics.IntegrationTests/PaidInsightsApiTests.cs` (`Worth_going_back_compares_what_the_member_left_with_what_came_after`)
