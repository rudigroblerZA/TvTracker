# Who's watching

How this app's viewers get through a show: how many watched each season, the episode after which most of those who stop do so, and the share who are up to date.

![Who's watching in the app](img/whos-watching.png)

## Where to find it

On the show page, `/shows/{id}`, in the Insights section ("What the numbers say"):

- the "Who's watching" card in the card grid;
- the "of N viewers are up to date" figure in the row of figures;
- a line in [When it gets good](when-it-gets-good.md) when the drop-off comes before the turn.

## Who gets it

- No feature flag; every plan.
- Sign-in needed.

## What it shows

- **Drop-off**: "Most viewers who stop do so after S01E04 (20% of viewers)." The episode's title follows the code, hidden by the spoiler shield.
- **Viewers per season**: a bar per season with its number of viewers, shown when at least 2 seasons qualify.
- **Up to date** (figure): "64% of 25 viewers are up to date".

## How it's worked out

`ViewingInsight`, from our users' watched marks on the show.

1. **Viewers**: the distinct users with at least one watched episode of the show. With fewer than `InsightRules.MinUsersToShow` = 5 there is no viewing insight at all.
2. **Completion rate**: the share of viewers who have watched every aired regular episode, to 2 decimals. Specials do not count, so a viewer who skipped them has still finished. Null when no regular episode has aired.
3. **Viewers per season**: for each season (specials are season 0), the distinct users who watched any of its episodes. Seasons with fewer than 5 viewers are left out.
4. **Drop-off**:
   - A viewer has **stopped** when their latest watch of the show is more than `InsightRules.StoppedAfterDays` = 30 days old. People in the middle of a binge do not count.
   - Their stopping point is their furthest aired regular episode, in season and episode order. Viewers whose furthest episode is the latest aired one are not counted: they are caught up, not stopped.
   - The drop-off is the episode where the most viewers stopped, and it needs at least 5 of them. Ties go to the earlier episode.
   - `Share` is those viewers divided by all viewers, to 2 decimals.

**Example.** 40 viewers. 12 have watched all 30 aired regular episodes: completion 0.30, "30% of 40 viewers are up to date". Of the viewers who have not watched for over 30 days, 8 are furthest at S01E04 and 5 at S02E01. The drop-off is S01E04, with 8 stopped and a share of 0.20 ("20% of viewers").

The completion rate is also the Completion trait of [Show DNA](show-dna.md).

## When there's nothing to show

- Fewer than 5 viewers: `viewing` is null; no card, no figure.
- The card needs a drop-off or at least 2 seasons with 5 or more viewers each. With neither it is absent, though the "up to date" figure can still show.
- No drop-off when no single episode has 5 stopped viewers.

## API

Part of `GET /api/v1/shows/{showId}/insights` (Analytics.API, signed in). `viewing` is null below the minimum:

```json
"viewing": {
  "viewers": 40, "completionRate": 0.3,
  "seasons": [ { "number": 1, "viewers": 38 }, { "number": 2, "viewers": 21 } ],
  "dropOff": { "seasonNumber": 1, "episodeNumber": 4, "title": "…", "stopped": 8, "share": 0.2 }
}
```

## In the code

- `src/TvTracker.InsightsEngine/Shows/ViewingInsight.cs`.
- `src/TvTracker.InsightsEngine/Viewing.cs`, `SeasonViewers.cs`, `DropOff.cs`, `InsightRules.cs` (`MinUsersToShow`, `StoppedAfterDays`).
- `src/Services/Analytics/Analytics.Worker/Insights/InsightSourcesLoader.cs` (`LoadShowsAsync` loads each show's watches).
- `src/Clients/TvTracker.UI/Components/ShowInsightsPanel.razor` (card and figure), `GetsGoodPanel.razor` (drop-off note).
