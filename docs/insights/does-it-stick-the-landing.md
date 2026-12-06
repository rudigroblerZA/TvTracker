# Does it stick the landing?

For a show that has ended: how its finale and final season rate against the rest of the show. It is spoiler-free and never names the finale.

![Does it stick the landing? in the app](img/does-it-stick-the-landing.png)

## Where to find it

The "Does it stick the landing?" card in the Insights section ("What the numbers say") of an ended show's page, `/shows/{id}`. It also gives "The ending" card in the [highlights](highlights.md).

## Who gets it

- Flag `endings`, on by default, every plan.
- Sign-in needed.

## What it shows

- **Verdict tag**, one of: "Sticks the landing", "Great finale, weaker last season", "The finale lets it down", "Fizzles out", "Weaker last season", "Ends as it ran".
- **The finale**: "The finale rates 9.4, higher than any other episode (typical: 8.3)". Depending on the counts it reads "higher than any other episode", "lower than any other episode", "above N% of its episodes" or "below N% of its episodes". For "Ends as it ran" and "Weaker last season" it reads "close to its typical episode (8.3)". The share never rounds to 0% or 100% unless it is exactly that.
- **The final season**: "the final season is its best", "ties for its best", "is its weakest", "ties for its weakest", or "is its 2nd best of 6". With two seasons: "the final season holds up" or "the final season rates well below the first". With one season, nothing.
- **Footnote**: "Spoiler-free: from TVmaze's ratings of the last episode and season against the rest."
- **Highlight card**: the verdict, with "Finale 9.4 · typical episode 8.3". Green for sticks and great finale, red for fizzles and finale lets down, amber for weaker last season, blue otherwise.

## How it's worked out

`LandingInsight`, from the provider's episode ratings.

1. **Only ended shows**: status Ended or Cancelled.
2. **The finale** is the last aired regular episode in air order. Episodes that aired at the same time go by season and episode number. A special is never the finale.
3. **Enough ratings**: at least `MinRatedEpisodes` = 10 rated aired regular episodes, at least `MinRatedShare` = 60% of the aired regular episodes rated, and the finale itself rated.
4. **Finale against the show**: compare the finale's rating with the median of all rated regular episodes. `FinaleMargin` = 0.3 or more above is strong; 0.3 or more below is weak; nearer is in line.
5. **Final season against the others**: take the seasons that count (regular seasons with at least 3 rated aired episodes; a season's rating is the average of its rated aired episodes). The final season must be one of them, or there is no verdict. It is weak when there is more than one such season and it is `SeasonMargin` = 0.3 or more below the median of those seasons (the final season included).
6. **Verdict**:

| Finale | Final season not weak | Final season weak |
| --- | --- | --- |
| Strong | `sticks` | `great-finale` |
| Weak | `finale-lets-down` | `fizzles` |
| In line | `as-it-ran` | `weaker-last-season` |

7. **Counts for the wording**: `RatedHigher` and `RatedLower` are the other rated episodes above and below the finale (ties are in neither), out of `OtherEpisodes`. `SeasonsHigher` and `SeasonsLower` are the same for the final season among `SeasonsCompared` other seasons. `FinalSeasonRank` (1 = best) is given only with `MinRankedSeasons` = 3 or more seasons that count.

**Example.** An ended show's finale rates 9.4 and its median episode 8.3: 1.1 above, so strong. Its seasons rate 8.1, 8.4, 8.3 and 8.6 (the last). The median season is 8.35, and the final season is above it, so not weak. Verdict: "Sticks the landing". No other season rates higher, so the text says "the final season is its best".

The verdict feeds the [worth-it score](worth-it.md) (+0.3 to −0.5).

## When there's nothing to show

No card when: the show is still running; fewer than 10 rated regular episodes; under 60% of them rated; the finale has no rating; or the final season has fewer than 3 rated episodes. Also when the `endings` flag is off.

## API

Part of `GET /api/v1/shows/{showId}/insights` (Analytics.API, signed in). `landing` is null when there is no verdict:

```json
"landing": {
  "verdict": "sticks", "finaleRating": 9.4, "showMedian": 8.3, "finaleBeats": 1.0,
  "finalSeasonRank": 1, "rankedSeasons": 4,
  "ratedHigher": 0, "ratedLower": 61, "otherEpisodes": 61,
  "seasonsCompared": 3, "seasonsHigher": 0, "seasonsLower": 3
}
```

`finaleBeats` (`ratedLower / otherEpisodes`) is kept for documents stored before the counts existed; new readers should use the counts.

## In the code

- `src/TvTracker.InsightsEngine/Shows/LandingInsight.cs`: the rule and its constants.
- `src/TvTracker.InsightsEngine/Landing.cs`, `LandingVerdicts.cs`.
- `src/TvTracker.InsightsEngine/ShowInsightContext.cs` (`RatedSeasons`, `SeasonSummary.MinRatedEpisodes`), `Facts/ShowFactRules.cs` (`HasEnded`).
- `src/Clients/TvTracker.UI/Components/LandingPanel.razor`, `InsightHighlights.razor`.
- Tests: `tests/Analytics.UnitTests/ShowInsightTests.cs` (`A_strong_finale_sticks_the_landing`, `A_weak_season_and_finale_fizzle_out`, `A_great_finale_after_a_weaker_season`, `A_running_show_has_no_landing`).
