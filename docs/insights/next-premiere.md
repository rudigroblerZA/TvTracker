# Next season premiere

When a show's next season starts, once it is scheduled or announced with a date, and how much there is to watch first to be ready for it.

![Next season premiere in the app](img/next-premiere.png)

## Where to find it

A card in the [highlights](highlights.md) of the show page's Insights section, `/shows/{id}`, with the kicker "Season N". The same facts feed [Premieres coming up](premieres-coming-up.md).

## Who gets it

- No feature flag; every plan.
- Sign-in needed.

## What it shows

- **Kicker**: "Season 4".
- **Headline**: how far away the premiere is, relative to now, for example "In 12 days".
- **Detail**: the premiere date in your time zone ("14 Mar 2027"), then, when there are earlier episodes, " · catch up: 30 episodes, 22 h 30 min".

When this card is shown, the forecast card for the next season's start ("Season N, likely") is not: a scheduled season is a fact, not a forecast.

## How it's worked out

`NextPremiereInsight`.

1. **Candidates**:
   - every regular season whose first episode airs after now;
   - every announced season with a premiere date after now and no episodes listed yet.
2. The candidate with the earliest premiere is the next premiere. Specials (season 0) are never candidates.
3. **Catch-up**: `CatchUpEpisodes` counts the aired regular episodes of seasons numbered below the upcoming one. `CatchUpRuntimeMinutes` sums their runtimes (unknown runtimes add 0). Specials are not part of catching up.
4. **Wait**: `DaysSincePreviousSeason` is the whole days from the last of those aired episodes to the premiere; null when there are none.

**Example.** Seasons 1 to 3 have aired, 30 episodes of 45 minutes, the last on 1 June 2026. Season 4's first episode is listed for 14 March 2027. The next premiere is season 4, with 30 episodes and 1,350 minutes to catch up, 286 days after the previous season ended.

A season that has started is not a premiere any more: once its first episode has aired, the next candidate, if any, takes over.

## When there's nothing to show

`nextPremiere` is null, and the card absent, when no regular season starts in the future and no announced season has a future premiere date. The forecast in [What's next](whats-next.md) may then say when one is likely.

## API

Part of `GET /api/v1/shows/{showId}/insights` (Analytics.API, signed in):

```json
"nextPremiere": {
  "seasonNumber": 4, "premieresAtUtc": "2027-03-14T01:00:00+00:00",
  "daysSincePreviousSeason": 286, "catchUpEpisodes": 30, "catchUpRuntimeMinutes": 1350
}
```

## In the code

- `src/TvTracker.InsightsEngine/Shows/NextPremiereInsight.cs`, `Premiere.cs`.
- `src/TvTracker.InsightsEngine/ShowInsightContext.cs` (`RegularSeasonStats`, `RegularAired`), `InsightSources.cs` (`AnnouncedSeasons`).
- `src/Clients/TvTracker.UI/Components/InsightHighlights.razor`.
- Tests: `tests/Analytics.UnitTests/ShowSeasonRulesTests.cs` (`A_special_still_to_air_is_not_the_next_premiere_and_specials_are_not_catch_up`).
