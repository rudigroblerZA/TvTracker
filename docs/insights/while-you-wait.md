# While you wait

For each show you are caught up on that is coming back, it suggests up to three finished shows you could watch from start to end before the return, chosen for how much they resemble the show you are waiting for.

![While you wait in the app](img/while-you-wait.png)

## Where to find it

The page `/while-you-wait` (`WhileYouWaitPage.razor`). Linked from a pinned card on Up Next ("While you wait") and from the waiting room's intro ("Something to watch while you wait →").

## Who gets it

- Flag `while-you-wait`, on by default.
- Plans: Pro and Family (`"plans": "plus,family"`; the key `plus` is shown as "Pro"). While the `plans` flag is off, no plan limit applies.
- Sign-in needed. Signed out, the page shows "Sign in to find something to watch while your shows are away."

## What it shows

- **Your pace,** one line at the top:
  - measured: "At your pace of 5 h a week over the last 8 weeks."
  - nothing watched: "You haven't watched anything in the last 8 weeks, so this assumes 5 h a week."
  - no runtimes: "The episodes you've watched lately have no running times, so this assumes 5 h a week."
- **One section per awaited show** (heading is the show's title), soonest return first, with when it is back and the room you have: "Season 3 premieres on 14 March 2027, in 42 days · room for 30 h at your pace". For a forecast: "Season 3 likely around March 2027, about 42 days away (a forecast)". For a mid-season return: "Next episode on …, in N days".
- **Up to three picks** per show. Each has a poster, title, "10 episodes · 25 h · done around 7 March, 7 days to spare", reasons, and a pill with its value out of 10. The spare time reads "just in time", "a day to spare", "N days to spare" or, from 14 days, "N weeks to spare". Picks at least half alike (`alike ≥ 0.5`) are tinted.
- **Reasons:** "Also drama, crime" (shared genres), "Made alike: slow-burn, ensemble" (shared DNA traits), or "A change of pace"; then the show's own reasons (taste, ending, slow start) without the rating line, and without the taste line when genres were already named.

## How it's worked out

It joins three things already computed elsewhere: the waiting room, the catch-up planner's pace, and the candidates of Fits your time off.

**A return in view** (`WhileYouWait.Awaited`). Start from the waiting room. A show counts when its return is:

- a dated episode or premiere, read as a date in your time zone (the `tz` parameter); or
- a forecast's likely date, unless the forecast is overdue;

and that date is 7 to 180 days from today in your calendar (`MinDays = 7`, `MaxDays = 180`). Nearer, there is no time to start anything; further, the forecast is too loose. Shows with no date at all are left out.

**Your pace** (`WhileYouWait.PaceFor`): the catch-up planner's minutes a week over the last 8 weeks (each UTC day capped at 240 minutes). When that is 0, 300 minutes a week is assumed (`AssumedMinutesPerWeek = 300`), with the reason `nothing-watched` or, if you did mark episodes but they had no runtimes, `no-runtimes`.

**The budget** for a wait: `floor(days left × pace ÷ 7)` minutes.

**Candidates** are those of Fits your time off: ended or cancelled shows you have not started, at least 60 minutes long, not ending in a fizzle, each with a value (the provider's rating adjusted for your liked genres and the ending).

**Alike** (`WhileYouWait.Alike`), from 0 to 1, is the average of the parts that are known:

- *Genres:* shared genres ÷ all genres of the two shows together (Jaccard overlap), when both have genres.
- *DNA:* the two shows' DNA similarity, rescaled so 0.65 becomes 0 and 0.95 becomes 1 (`(similarity − 0.65) ÷ 0.3`, clamped), when both have DNA.

With neither known, alike is 0. Below 0.35 (`MinAlikeToName = 0.35`) the pick is called "A change of pace" and no likeness is named. "Made alike" names up to two distinctive traits both shows share, and only when the raw DNA similarity is at least 0.75.

**Picking** (`WhileYouWait.Plan`). Waits are planned soonest first. For each, a candidate must:

- be worth at least 7.0 (`MinValue = 7.0`);
- run no longer than the budget;
- finish in time: today + `ceil(minutes × 7 ÷ pace)` days is on or before the return;
- be at least 0.35 alike, or else be worth at least 7.5 (`MinValueForChangeOfPace = 7.5`);
- not already be picked for an earlier wait.

The score is `value + 2.0 × alike` (`AlikeWeight = 2.0`). The top three (`PicksPerWait = 3`) are taken, highest score first, longer shows first on a tie.

**Worked example.** A show is back in 42 days. Your pace is 300 minutes a week.

- Budget: floor(42 × 300 ÷ 7) = 1,800 minutes (30 h).
- Candidate X: 1,500 minutes, value 8.1. Finishes in ceil(1,500 × 7 ÷ 300) = 35 days: 7 days to spare.
- The awaited show's genres are Drama, Crime, Thriller; X's are Drama, Crime. Genre overlap = 2 ÷ 3 = 0.67. DNA similarity 0.86 rescales to 0.70. Alike = 0.68.
- Score: 8.1 + 2.0 × 0.68 = 9.47.
- Candidate Y is worth 8.6 but shares nothing (alike 0): score 8.6. X ranks first even though Y is rated higher. Y can still be picked as "A change of pace", because 8.6 ≥ 7.5.

## When there's nothing to show

- No show with a return in view: "Nothing to fill: none of the shows you're caught up on has a return between a week and six months away. The waiting room has the rest." The API then returns an empty `waits` list with a pace of 0.
- A wait with no pick that fits: "Nothing finished that you haven't started fits in that time."
- While loading: "Working out what fits…".

## API

`GET /api/v1/me/while-you-wait?tz=Europe/London` on Analytics.API.

- `tz`: your IANA time zone id, optional. Missing or unknown means UTC.
- 200 always for a signed-in caller with the flag on; 404 when the flag is off for the caller; 401 when signed out.

```json
{
  "yourMinutesPerWeek": 300,
  "paceAssumed": false,
  "paceAssumedBecause": null,
  "waits": [
    { "showId": "…", "title": "…", "posterUrl": "…", "kind": "season",
      "backAt": "2027-01-17", "seasonNumber": 3, "daysLeft": 42, "budgetMinutes": 1800,
      "picks": [
        { "showId": "…", "title": "…", "posterUrl": "…", "episodes": 30, "minutes": 1500,
          "value": 8.1, "landing": "sticks", "alike": 0.68,
          "finishesAround": "2027-01-10", "daysToSpare": 7,
          "reasons": ["Also drama, crime", "Sticks the landing"] }
      ] }
  ]
}
```

`paceAssumedBecause` is `"nothing-watched"`, `"no-runtimes"` or null. `kind` is `episode`, `season` or `forecast`.

## In the code

- Rules: `src/TvTracker.InsightsEngine/Viewer/WhileYouWait.cs`; `Viewer/WaitingRoom.cs`, `Viewer/TimeOff.cs` (`Candidates`), `Viewer/ShowValue.cs`, `Viewer/CatchUp.cs` (`PaceOf`); `ViewerRules.LocalDate`
- Endpoint: `src/Services/Analytics/Analytics.API/Apis/WhileYouWaitApi.cs`, which calls `WaitingRoomApi.ComputeAsync`, `CatchUpApi.PaceDetailsAsync` and `TimeOffApi.CandidatesAsync`; `Viewer.Zone` in `Apis/Viewer.cs`
- UI: `src/Clients/TvTracker.UI/Pages/WhileYouWaitPage.razor`, `Models/WhileYouWait.cs`
- Client: `AnalyticsClient.GetWhileYouWaitAsync` (cached for offline use)
- Tests: `tests/Analytics.UnitTests/WhileYouWaitTests.cs`; `tests/Analytics.IntegrationTests/PaidInsightsApiTests.cs` (`While_you_wait_gives_each_awaited_show_the_days_and_minutes_until_it_is_back`)
