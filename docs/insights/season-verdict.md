# Season verdict

For a few weeks after a season ends: how it rated against the show's other seasons, how its finale did, and how many viewers here who started it have finished it. It is spoiler-free.

![Season verdict in the app](img/season-verdict.png)

## Where to find it

The first card in the [highlights](highlights.md) of the show page's Insights section, `/shows/{id}`, with the kicker "Season N just ended". The same verdicts feed "Seasons that just ended" on the Insights page and a one-time notification to the show's followers; see [Seasons that just ended](seasons-that-just-ended.md).

## Who gets it

- Flag `season-verdict`, **off** by default. No plan rule: when turned on, every plan gets it.
- Sign-in needed.

## What it shows

- **Kicker**: "Season 3 just ended".
- **Headline**: "Its best season yet", "One of its better seasons", "As good as the others", "One of its weaker seasons", "Its weakest season yet", "First season", or "Rated 8.4" when earlier seasons have too few ratings to compare.
- **Details**, joined with " · ": "Rated 8.6", "others 8.1" (the other seasons' median), "finale a high point" or "finale below the season", and "12 of 20 here finished it".
- **Colour**: green for best yet and better; amber for weaker and weakest; blue otherwise.

## How it's worked out

`SeasonVerdictInsight`.

1. **The season**: the latest regular season where every listed episode has aired, with at most `MaxEpisodes` = 60 episodes (longer "seasons" are daily shows' years), whose last episode aired between `SeasonVerdict.From` = 3 days and `SeasonVerdict.Until` = 45 days ago.
2. **It must be rated**: at least 3 rated aired episodes. Its rating is the average provider rating of those episodes.
3. **Not old news**: no verdict if any episode of a later season has aired.
4. **Is it really over?** The provider lists a weekly show's next episode only a few days ahead, so "every listed episode aired" is not enough. The season can be called over 3 days after its finale when one of these holds:
   - the show has ended (status Ended or Cancelled);
   - a later season is listed or announced;
   - the season has more than one episode and all came out on one day.

   Otherwise it must have been quiet for twice its usual gap between episodes (the median gap, ignoring gaps under half a day), and at least `MinQuiet` = 7 days. A weekly show waits 14 days. A one-episode season with none of the signals above gets no verdict.
5. **Against the other seasons**: the others are the regular seasons with at least 3 rated episodes, this one excluded. Count how many rate higher and lower (ties in neither) and take their median.
   - No others: `first-season` when no earlier regular season has aired, else `unranked`.
   - `best-yet`: at least `MinComparedForRecord` = 2 others, all rated lower.
   - `weakest-yet`: at least 2 others, all rated higher.
   - `above`: `Margin` = 0.3 or more above the others' median.
   - `below`: 0.3 or more below it.
   - `in-line`: otherwise.
6. **The finale** is the season's last episode in air order (same-time episodes go by number). Against the season's rating: `strong` at 0.3 or more above, `weak` at 0.3 or more below, else `in-line`; null when the finale has no rating.
7. **Viewers**: `Started` is our users who watched any episode of the season; `Finished` those who watched its finale. Both are null with fewer than `InsightRules.MinUsersToShow` = 5 who started.

**Example.** Season 3 of a weekly show ends on 1 March and season 4 is announced, so the verdict is ready on 4 March and stays until 15 April. Season 3 rates 8.6; seasons 1 and 2 rate 8.0 and 8.2. Both others are lower and there are two of them: "Its best season yet". The finale rates 9.1, 0.5 above the season: "finale a high point". Twenty viewers started the season and twelve watched the finale: "12 of 20 here finished it".

**Notification.** The worker sends `SeasonVerdictIntegrationEvent` once, when a show's document has a verdict for a season its stored document did not, and only within 2 days of `ReadyAtUtc` (`SeasonVerdictPublication.FreshFor`), so a first run or a long outage does not announce six weeks of seasons at once.

## When there's nothing to show

No verdict when: no season finished 3 to 45 days ago; the season has more than 60 episodes or fewer than 3 rated; a later season has started airing; or the season cannot yet be called over. The highlight is hidden while the `season-verdict` flag is off, though the document still carries the verdict.

## API

Part of `GET /api/v1/shows/{showId}/insights` (Analytics.API, signed in). `seasonVerdict` is null when there is none:

```json
"seasonVerdict": {
  "number": 3, "episodes": 10, "finaleAiredAtUtc": "2026-03-01T02:00:00Z",
  "rating": 8.6, "ratedEpisodes": 10, "verdict": "best-yet",
  "othersMedian": 8.1, "seasonsCompared": 2, "seasonsHigher": 0, "seasonsLower": 2,
  "finaleRating": 9.1, "finale": "strong", "started": 20, "finished": 12,
  "readyAtUtc": "2026-03-04T02:00:00Z"
}
```

Verdicts: `best-yet`, `above`, `in-line`, `below`, `weakest-yet`, `first-season`, `unranked`. Finale: `strong`, `in-line`, `weak` or null.

## In the code

- `src/TvTracker.InsightsEngine/Shows/SeasonVerdictInsight.cs`: the rule and its constants.
- `src/TvTracker.InsightsEngine/SeasonVerdict.cs` (`From`, `Until`), `src/TvTracker.IntegrationEvents/SeasonVerdicts.cs` (`SeasonVerdicts`, `FinaleVerdicts`).
- `src/Services/Analytics/Analytics.Worker/Insights/Publications/SeasonVerdictPublication.cs`.
- `src/Clients/TvTracker.UI/Components/InsightHighlights.razor`, `Components/SeasonVerdictText.cs` (wording and colour).
- Tests: `tests/Analytics.UnitTests/ShowInsightTests.cs` (`A_season_better_than_the_last_is_called_above_once_another_is_announced`, `The_best_of_three_seasons_is_best_yet_and_a_strong_finale_is_strong`, `No_verdict_once_it_is_old_news`).
