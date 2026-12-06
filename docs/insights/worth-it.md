# Is it worth it?

A 0-100 score for whether the hours a show takes pay off, with every part behind the score listed.

![Is it worth it? in the app](img/worth-it.png)

## Where to find it

The "Is it worth it?" card in the Insights section ("What the numbers say") of the show page, `/shows/{id}`. It also gives the "Worth it?" card in the [highlights](highlights.md) at the top of that section.

## Who gets it

- Flag `worth-it`, on by default, every plan.
- Sign-in needed (the show insights API refuses a signed-out caller).

## What it shows

- **Score**: a number out of 100, with a meter.
- **Verdict**: "Worth it", "Mostly worth it", "Mixed" or "Hard to recommend".
- **The parts**: a list that starts with "Rated 8.2 on TVmaze", then one line per factor with its points (for example "Fizzles out at the end −0.50"), then "Worth" with the total on the rating's scale.
- **Footnote**: the time to watch it all, "Still running, so the ending isn't in it yet." for a show that has not ended, and "From TVmaze's episode ratings: 50 is a typical show."

The highlight card shows the score and verdict, and under them the factor with the largest points either way. With no factors it shows "Rated 8.2 · 62 h to watch".

## How it's worked out

`WorthItInsight` runs last, after the stages whose findings it reads.

1. **Start from the provider's rating** of the show (0-10).
2. **Add the factors that apply.** At most one of each kind:
   - **Start.** If [When it gets good](when-it-gets-good.md) found a turn at least `InsightRules.SlowStartMinutes` = 180 minutes in: `SlowStartPoints` = −0.15, or twice that (−0.30) at `VerySlowStartMinutes` = 600 minutes or more. Text: "Slow start: gets good at S02E03, 4 h in". Otherwise, if the show is good from the start: `GoodStartPoints` = +0.10, "Good from the first episode". A turn less than 180 minutes in adds nothing.
   - **Decline.** If the arc found a season from which the show stayed below its peak (see [Season by season](season-by-season.md)): `DeclinePoints` = −0.6 × the share of the regular seasons' running time that falls in that season and later, rounded to 2 decimals. Text: "Weaker from season 5: 40% of its running time".
   - **Ending.** From the [landing](does-it-stick-the-landing.md) verdict: sticks +0.3 ("Sticks the landing"), great finale +0.3 ("Great finale"), weaker last season −0.1 ("Weaker last season"), finale lets down −0.3 ("The finale lets it down"), fizzles −0.5 ("Fizzles out at the end"). "Ends as it ran" and no verdict add nothing.
   - **Consistency.** From the episode-rating spread (see [Episodes](episodes.md)): rollercoaster `RollercoasterPoints` = −0.15 ("Uneven: its episodes vary a lot"), steady `SteadyPoints` = +0.10 ("Steady: its episodes rarely dip"). "Varied" adds nothing.
3. **Value** = rating + the sum of the points, rounded to 2 decimals.
4. **Score** = 100 × (value − `WorthItScale.ZeroAt`) / (`FullAt` − `ZeroAt`), clamped to 0-100 and rounded. `ZeroAt` = 6.0 and `FullAt` = 9.0, so a value of 7.5 scores 50.
5. **Verdict**: 75 and up "worth-it", 50-74 "mostly", 30-49 "mixed", under 30 "hard-to-recommend".

The anchors are fixed, not percentiles, so a show's score moves only when the show does.

**Example.** A show rated 8.2 gets good 4 hours in (−0.15), is weaker from season 5 over 40% of its running time (−0.6 × 0.4 = −0.24), fizzles out (−0.5) and has varied episodes (nothing). Value = 8.2 − 0.89 = 7.31. Score = 100 × (7.31 − 6.0) / 3.0 = 43.7, which rounds to 44: "Mixed".

`RuntimeMinutes` is the running time of the aired regular episodes. `StillRunning` is true when the show's status is neither Ended nor Cancelled. A running show has no landing verdict, so the ending is not in its score.

## When there's nothing to show

No score, and no card or highlight, when the show has no provider rating or fewer than `MinRatedEpisodes` = 5 aired episodes with a provider rating. The card is also absent while the `worth-it` flag is off.

## API

Part of `GET /api/v1/shows/{showId}/insights` (Analytics.API, signed in; 404 when the show has no document). The `worthIt` field is null when there is no score:

```json
"worthIt": {
  "score": 44, "verdict": "mixed", "rating": 8.2, "value": 7.31,
  "factors": [ { "key": "start", "points": -0.15, "text": "Slow start: gets good at S02E03, 4 h in" } ],
  "runtimeMinutes": 3720, "stillRunning": false
}
```

Factor keys: `start`, `decline`, `ending`, `consistency`. Verdicts: `worth-it`, `mostly`, `mixed`, `hard-to-recommend`.

## In the code

- `src/TvTracker.InsightsEngine/Shows/WorthItInsight.cs`: the rule and its constants.
- `src/TvTracker.InsightsEngine/WorthIt.cs`, `WorthItFactor.cs`, `WorthItFactors.cs`, `WorthItScale.cs`, `WorthItVerdicts.cs`.
- `src/TvTracker.InsightsEngine/LandingVerdicts.cs` (`Ending`: the points for each ending), `InsightRules.cs` (`SlowStartMinutes`).
- `src/Services/Analytics/Analytics.Worker/Insights/InsightsServiceCollectionExtensions.cs`: registered last.
- `src/Clients/TvTracker.UI/Components/WorthItPanel.razor`, `InsightHighlights.razor`.
- Tests: none aimed at the score itself; `tests/Analytics.UnitTests/DiscoveryListsTests.cs` uses `WorthIt` results for the Worth your time list.
