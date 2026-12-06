# Catch-up planner

For a show with a new season on the way, it tells you how much you still have to watch, how much that is per week, and whether that is realistic at the pace you usually watch.

![Catch-up planner in the app](img/catch-up.png)

## Where to find it

- On the show page, signed in: the card headed "Catch up before season N" (`CatchUpSection.razor`, section `#catch-up`). It appears only when there is a plan.
- On Up Next (`/up-next`): the list "Before the premiere", one row per show, each linking to `shows/{id}#catch-up`.

## Who gets it

- Flag `catch-up`, on by default.
- Plans: Pro and Family (`"plans": "plus,family"`; the key `plus` is shown as "Pro"). While the `plans` flag is off, no plan limit applies.
- Sign-in needed.

## What it shows

On the show page:

- **The premiere:** "Season 3 starts 14 March (in 28 days). You have **12 episodes (10 h)** to watch first."
- **Path chips** (group "Which path"), only when the essential cut is offered: "Every episode · 10 h" and "Essential cut · 8 h". Choosing one reloads the plan for that path.
- **The verdict line:** "About 3 episodes (2 h 30 min) a week." followed by how that compares with your pace:
  - `comfortable`: "Comfortable: about half of what you usually watch (X a week)."
  - `doable`: "Doable at your usual pace (X a week)."
  - `tight`: "Tight: more than your usual X a week."
  - `behind`: "At your usual X a week, you'd finish about N weeks after it starts."
  - no pace: "Spread over the weeks until it starts."
  - For comfortable and doable it adds "Or start by 24 Feb." When the full path is shown and the cut would give a better verdict, it adds "The essential cut makes it doable."
- **The weeks:** "This week", then "Week of 21 Feb", each with its episode count, running time and episodes as ranges ("S02E01–E04, E06 · S03E01"). Two weeks show; the rest open under "All N weeks".

On Up Next each row shows "Season 3 in 28 days · 12 episodes (10 h) to go", a tag with the verdict (or "Plan" without a pace) and the per-week line. The list always uses the full path.

## How it's worked out

**Which shows.**

- The next premiere is the soonest of: a listed episode numbered 1 that has not aired, and the soonest announced season still to come (`NextPremiere.Of` with `premieresOnly: true`). The next episode of a season already airing does not count.
- It must be within 120 days (`CatchUp.HorizonDays = 120`).
- You must have something left: aired regular episodes after the furthest one you have watched. Episodes you skipped earlier do not count. For a show you have not started, everything aired counts.
- The Up Next list looks only at shows you follow. The show-page endpoint answers for any show.

**Your pace** (`CatchUp.PaceOf`): the running time of every episode you marked watched in the last 8 weeks (`PaceWeeks = 8`), across all shows, summed per UTC day. A day counts for at most 240 minutes (`MaxMinutesPerDay = 240`), so marking old seasons all at once is not read as a binge. The total is divided by 8 (whole minutes). Episodes without a runtime add 0.

**A path** (`PathOf`), for the full path and for the cut:

- `daysLeft` = days to the premiere, rounded up, at least 1. `weeks = daysLeft / 7`.
- `minutesPerWeek = ceil(total minutes / weeks)`; `episodesPerWeek = episodes / weeks`, to one decimal. Episodes without a runtime count as the show's typical one (the upper median of known runtimes).
- Verdict against your pace: `comfortable` when minutes per week ≤ 0.5 × pace, `doable` when ≤ pace, `tight` when ≤ 1.5 × pace, otherwise `behind`. Null when your pace is 0.
- `startBy` = the premiere date minus `ceil(total × 7 / pace)` days. Null without a pace.

**The essential cut path.** If the show can be cut, the lean cut's decisions are applied to the episodes ahead. The cut is offered only when it is at least 10% shorter than the full path (`MinCutSaving = 0.1`).

**The weeks** (`Weeks`). The chosen path is split into `max(1, daysLeft / 7)` weeks (whole weeks) by running time, not by count, so long episodes spread out. Week *k* ends where the running total reaches its share of the whole; an episode goes into a week when at least half of it fits; the last week takes what is left. Week *k* starts on today (UTC) plus 7 × *k* days.

**Worked example.** 12 episodes of 50 minutes are left (600 minutes). The premiere is 28 days away. Your pace is 240 minutes a week.

- Weeks = 4. Minutes per week = ceil(600 / 4) = 150. Episodes per week = 3.0.
- 150 is more than half of 240 and no more than 240: `doable`.
- Start by: premiere − ceil(600 × 7 / 240) = premiere − 18 days.
- The weeks: targets of 150, 300 and 450 minutes, so 3 episodes in each of the 4 weeks.

## When there's nothing to show

- No plan (204 from the show endpoint; the card is not rendered) when no premiere is within 120 days, when you are caught up, or when the show is unknown to Analytics.
- The Up Next list is hidden when it is empty.
- With a pace of 0 (nothing with a runtime watched in 8 weeks) the plan still shows, with no verdict and no start-by date.

## API

Both on Analytics.API.

- `GET /api/v1/shows/{showId}/catch-up?cut=false`: the plan for one show. `cut=true` lays the weeks out along the essential cut when it is offered. 200 with a plan, or 204.
- `GET /api/v1/me/catch-up`: a list of plans for followed shows, soonest premiere first, always on the full path. 200 (possibly an empty list).
- 404 when the flag is off for the caller; 401 when signed out.

```json
{
  "showId": "…", "title": "…", "posterUrl": "…",
  "premiere": { "seasonNumber": 3, "premieresAtUtc": "2027-03-14T02:00:00+00:00" },
  "daysLeft": 28,
  "full": { "episodes": 12, "minutes": 600, "episodesPerWeek": 3.0, "minutesPerWeek": 150,
            "verdict": "doable", "startBy": "2027-02-24" },
  "cut": null,
  "yourMinutesPerWeek": 240,
  "path": "full",
  "weeks": [ { "starts": "2027-02-14", "minutes": 150,
               "episodes": [ { "episodeId": "…", "seasonNumber": 2, "episodeNumber": 1, "title": "…", "minutes": 50 } ] } ]
}
```

`cut` has the same shape as `full` when offered. `path` is `"full"` or `"cut"`.

## In the code

- Rules: `src/TvTracker.InsightsEngine/Viewer/CatchUp.cs`; `NextPremiere` and `ShowLoad` in `Facts/ViewerFacts.cs`; `ViewerRules.Split` in `Viewer/ViewerRules.cs`
- Endpoint: `src/Services/Analytics/Analytics.API/Apis/CatchUpApi.cs` (also `PaceAsync`, the pace While you wait and the backlog share); `NextPremieres` and `ShowLoads` in `Apis/Viewer.cs`
- UI: `src/Clients/TvTracker.UI/Components/CatchUpSection.razor`, `Pages/UpNext.razor` ("Before the premiere"), `Models/CatchUpPlan.cs`
- Client: `AnalyticsClient.GetCatchUpAsync`, `GetCatchUpsAsync`
- Tests: `tests/Analytics.UnitTests/ViewerInsightsTests.cs` (next premiere, capped day in the pace); `tests/Analytics.IntegrationTests/PaidInsightsApiTests.cs` (`Catch_up_plans_the_episodes_before_a_followed_shows_premiere_at_the_members_own_pace`)
