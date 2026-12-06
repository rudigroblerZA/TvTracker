# Fits your time off

You say how many hours you have (a day, a weekend, a week off) and it suggests finished shows you can watch from start to end in that time, so you get the ending too.

![Fits your time off in the app](img/fits-your-time-off.png)

## Where to find it

- The page `/time-off` (`TimeOffPage.razor`). The hours are in the address: `/time-off?hours=40`.
- Linked from Up Next under "More for your queue" ("Fits your time off"), and from Tonight's plan ("More than an evening?").

## Who gets it

- Flag `time-off`, **off** by default.
- No plan rule: when the flag is on, every plan gets it.
- Sign-in needed. Signed out, the page shows "Sign in to find finished shows that fit your time off."

## What it shows

- **Time chips** (group "How much time you have"): "A day" (6 h), "A weekend" (12 h), "A long weekend" (20 h, the default), "A week off" (40 h), and a box for any number of hours from 2 to 200.
- **A mix that fills it:** two or three shows that together fill the time better than any single one, with a line such as "2 shows, 19 h of your 20 hours." (or ": a little over your 20 hours.").
- **One show, start to finish:** up to 10 single shows, best first.
- **Each show:** poster, title, "10 episodes · 9 h" (plus "· limited series" when tagged so), a list of reasons, and a pill with its value out of 10 (tooltip "Worth your time, out of 10"). Shows with a good ending (verdict `sticks` or `great-finale`) are tinted.

The reasons are built in this order, each only when it applies: "Rated 8.4", "Your kind of show: Drama, Crime", the ending ("Sticks the landing", "Great finale", "Weaker last season", "The finale lets it down"), and "Slow start: gets good at S01E05, 3 h in".

## How it's worked out

**The shelf** (`TimeOffApi.ShelfAsync`): every show whose status is Ended or Cancelled and that has at least one aired regular episode, with its episode count and running time. An episode without a runtime counts as the mean of the show's known ones. The shelf is the same for everyone and is cached for one hour.

**Candidates for you** (`TimeOff.Candidates`):

- not started (you have no watch on any of its episodes);
- at least 60 minutes long (`MinMinutes = 60`);
- not ending in a fizzle (landing verdict `fizzles`).

**Value** (`ShowValue.Assess`), on the rating's 0–10 scale, rounded to two decimals:

- Start from the provider's rating, or 7.0 when the show has none (`UnratedValue = 7.0`).
- Taste: when you have liked genres and the show has genres, add `0.6 × (shared genres ÷ the show's genres − 0.5)` (`TasteWeight = 0.6`). All genres liked adds 0.3; none takes 0.3 away.
- Ending (`LandingVerdicts.Ending`): `sticks` +0.3, `great-finale` +0.3, `weaker-last-season` −0.1, `finale-lets-down` −0.3. Other verdicts add nothing.
- A slow start is named as a reason when the show gets good 180 minutes in or later (`InsightRules.SlowStartMinutes = 180`). It does not change the value.

**Your liked genres** (`ShowValue.LikedShows`, `LikedGenres`): a show counts as liked when you rated it 4 stars or more (`LikedStars = 4`), or watched at least 80% of its aired regular episodes (`FinishedShare = 0.8`). Their genres are your liked genres. With four or more liked shows, a genre needs two of them.

**What fits** (`TimeOff.Of`), for a budget of `hours × 60` minutes:

- The overrun is `max(5, budget ÷ 12)` minutes (`ViewerRules.Overrun`).
- A show is worth offering when it runs no longer than budget + overrun and its value is at least 7.3 (`MinValue = 7.3`).
- Order: value, highest first; then longest first; then title; then id.
- **Single fits:** those that fill at least a quarter of the budget (`MinFill = 0.25`), the first 10 (`MaxFits = 10`).
- **The mix:** every pair and triple of the best 30 worth offering (`MixCandidates = 30`) that fits within budget + overrun is scored `Σ minutes × (value − 6.5)` (`MixValueFloor = 6.5`), and the highest score wins. It is offered only if it fills at least 60% of budget + overrun (`MinMixFill = 0.6`) and runs longer than the longest single fit.

**Worked example (20 hours).** Budget 1,200 minutes, overrun 100, so a show may run up to 1,300 minutes and a single fit must run at least 300.

- Show A: rated 8.4, genres Drama and Crime, you like Drama, verdict `sticks`, 780 minutes. Value = 8.4 + 0.6 × (1/2 − 0.5) + 0.3 = 8.7.
- Show B: rated 8.0, one genre, which you like, no verdict, 480 minutes. Value = 8.0 + 0.3 = 8.3.
- Both are single fits. Together they run 1,260 minutes, within 1,300. That is at least 60% of 1,300 (780) and longer than the longest single fit (780), so the mix A + B is offered, provided no other pair or triple scores higher than 780 × 2.2 + 480 × 1.8 = 2,580.

## When there's nothing to show

- No single fit and no mix: "Nothing finished fits N hours that you haven't started. Try more time."
- Hours outside 2–200 are refused by the API with 400 ("Use 2 to 200 hours."). The page clamps the value to that range.
- While loading: "Finding shows that fit…".

## API

`GET /api/v1/me/time-off?hours=20` on Analytics.API.

- `hours`: 2 to 200, default 20.
- 200 with the result; 400 for hours out of range; 404 when the flag is off for the caller; 401 when signed out.

```json
{
  "budgetMinutes": 1200,
  "fits": [
    { "showId": "…", "title": "…", "posterUrl": "…", "episodes": 13, "minutes": 780,
      "value": 8.7, "landing": "sticks", "limited": false,
      "reasons": ["Rated 8.4", "Your kind of show: Drama", "Sticks the landing"] }
  ],
  "mix": { "shows": [ /* same shape as a fit, best first */ ], "minutes": 1260 }
}
```

`mix` is null when no mix beats the single fits.

## In the code

- Rules: `src/TvTracker.InsightsEngine/Viewer/TimeOff.cs`, `Viewer/ShowValue.cs`, `Viewer/Shelf.cs`; `LandingVerdicts.cs`; `ViewerRules.Overrun`
- Endpoint: `src/Services/Analytics/Analytics.API/Apis/TimeOffApi.cs` (the cached shelf and `CandidatesAsync`, shared with While you wait), `Apis/ShowValueFacts.cs` (liked genres, running times)
- UI: `src/Clients/TvTracker.UI/Pages/TimeOffPage.razor`, `Models/TimeOff.cs`, `TimeOffShow.cs`, `TimeOffMix.cs`
- Client: `AnalyticsClient.GetTimeOffAsync`
- Tests: `tests/Analytics.UnitTests/TimeOffTests.cs`, `ShowValueTests.cs`; `tests/Analytics.IntegrationTests/ViewerInsightsApiTests.cs` (`Time_off_takes_two_to_two_hundred_hours`), `PaidInsightsApiTests.cs` (`Time_off_fits_whole_shows_the_member_hasnt_started_into_the_hours_they_have`)
