# When it gets good

Says whether a show is good from its first episode or, for a slow starter, the episode where it turns and how long it takes to get there.

![When it gets good in the app](img/when-it-gets-good.png)

## Where to find it

The "When it gets good" card in the Insights section ("What the numbers say") of the show page, `/shows/{id}`. It also gives the "Gets good" card in the [highlights](highlights.md).

## Who gets it

- Flag `gets-good`, on by default, every plan.
- Sign-in needed.

## What it shows

- **A slow start that turns**: "Gets good at S02E03 "Title", 4 h in (9 episodes). The episodes before it average 7.1 on TVmaze; from there, 8.1." The title is hidden by the spoiler shield unless you have watched that episode.
- **Drop-off note**: when the episode most viewers stop after (see [Who's watching](whos-watching.md)) comes before the turn, a line says "N% of our viewers who stopped did so after S01E04, before it gets good."
- **Good from the start**: "Good from the first episode: its opening episodes rate 8.3 on TVmaze, as well as the ones that follow."
- **Highlight card**: "At S02E03" with "4 h in · rated 7.1 → 8.1", or "From episode 1" with "Opens at 8.3, as good as what follows".

## How it's worked out

`GetsGoodInsight` reads the provider's ratings of aired regular episodes, in season and episode order.

1. **Opening run.** Take the first `OpeningRun` = 40 rated episodes. The show must be well rated (it has a provider rating, at least 5 rated aired episodes, and at least half of its aired episodes rated) and the opening run must have at least `MinRatedEpisodes` = 10 episodes.
2. **The bar** (`Settled`) is the median rating of the opening run. It is not the median of the whole show, because long-running shows' ratings drift up over the years.
3. **Opening** is the average of the first `OpeningEpisodes` = 3 rated episodes.
4. **Good from the start**: opening ≥ bar − `StrongStartMargin` (0.1).
5. **Nothing said**: opening above bar − `SlowStartMargin` (0.3) but below the good-from-the-start line. A mild start is not called either way.
6. **Slow start** (opening at least 0.3 below the bar): look for the turn. Candidates are the 3rd rated episode onwards, up to the smaller of `MaxTurn` = 25 and 60% of the opening run's length (rounded down), and each must have at least 3 rated episodes from it on. The turn is the first candidate where both hold:
   - the average of it and the next two rated episodes is at least the bar;
   - the average of it and the next nine rated episodes (fewer if the run ends) is at least bar − `StayMargin` (0.05).
7. **Worth naming**: at the first such candidate, the average of those ten must beat the average of all rated episodes before it by at least `MinLift` = 0.3. If not, nothing is said (the search stops there).
8. **How long it takes**: `EpisodesBefore` counts every aired regular episode before the turn, rated or not, and `MinutesBefore` sums their runtimes (unknown runtimes add 0).

**Example.** Twelve rated episodes of 45 minutes: 7.0, 7.1, 7.0, 7.3, 8.0, 8.1, 8.0, 8.2, 8.0, 8.1, 8.0, 8.1. The median is 8.0. The opening is (7.0 + 7.1 + 7.0) / 3 = 7.03, more than 0.3 below 8.0, so it is a slow start. Candidates run to the 7th episode (60% of 12, rounded down). At the 3rd and 4th episode the next three average 7.4 and 7.8, below the bar. At the 5th they average 8.03, and the eight episodes from it average 8.06, above 7.95. The episodes before average 7.1, a lift of 0.96. So it gets good at the 5th episode, 4 episodes and 3 h in.

A turn 180 minutes or more in is a "slow start" in the [worth-it score](worth-it.md), the backlog and time off.

## When there's nothing to show

No card and no highlight when: the show is not well rated, the opening run has fewer than 10 rated episodes, the start is mild (between 0.1 and 0.3 below the bar), no episode meets the turn rule within the limit, or the lift is under 0.3. Also when the `gets-good` flag is off.

## API

Part of `GET /api/v1/shows/{showId}/insights` (Analytics.API, signed in). `getsGood` is null when nothing is said:

```json
"getsGood": {
  "fromTheStart": false, "opening": 7.03, "settled": 8.0,
  "turn": { "episodeId": "…", "seasonNumber": 1, "episodeNumber": 5, "title": "…",
            "episodesBefore": 4, "minutesBefore": 180, "before": 7.1, "after": 8.06 }
}
```

`turn` is null when `fromTheStart` is true.

## In the code

- `src/TvTracker.InsightsEngine/Shows/GetsGoodInsight.cs`: the rule and its constants.
- `src/TvTracker.InsightsEngine/GetsGood.cs`, `GetsGoodTurn.cs`.
- `src/TvTracker.InsightsEngine/ShowInsightContext.cs` (`WellRated`, `RegularAired`), `InsightMath.cs` (`Median`).
- `src/Clients/TvTracker.UI/Components/GetsGoodPanel.razor`, `InsightHighlights.razor`.
- Tests: `tests/Analytics.UnitTests/ShowInsightTests.cs` (`A_slow_start_turns_where_the_ratings_settle`, `Good_from_the_start`, `Nothing_said`).
