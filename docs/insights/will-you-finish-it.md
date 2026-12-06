# Will you finish it?

For a show you are part-way through, it lays out the facts that decide whether you will finish: your pace and the date it gets you to the end, whether you have stalled, how you did with other shows from this far in, and what lies ahead.

![Will you finish it? in the app](img/will-you-finish-it.png)

## Where to find it

- On the show page, signed in: the first lines of the "What's next" card in the Insights panel (`ShowOutlookPanel.razor`, which renders `FinishOutlookText.razor`; CSS class `finish-outlook`).
- On Stats (`/stats`): the list headed "Will you finish them?" (`ul.finish-list`), one entry per show in progress.

In the code this insight is called the finish outlook.

## Who gets it

- Flag `forecasts`, on by default. The same flag covers the show's forecasts in the "What's next" card.
- Plans: Pro and Family (`"plans": "plus,family"`; the key `plus` is shown as "Pro"). While the `plans` flag is off, no plan limit applies.
- Sign-in needed.
- The "it gets good" line also needs the `gets-good` flag (on by default, every plan).

## What it shows

- **Status tag and progress:** "On track", "Slowing down" or "Stalled", then "14 of 28 episodes · 11 h left".
- **Pace:**
  - with a pace: "At 2 episodes a week, you'd finish what's aired by 14 February 2027."
  - stalled, no pace: "Nothing watched since 12 October 2026."
  - otherwise: "Last watched 3 days ago."
- **Your record:** "You finished 2 of the 3 other shows you got this far into."
- **It gets good ahead:** "Keep going: it gets good in 2 episodes (1 h 30 min), at S01E06 “{title}”." The lead is "Keep going" when on track and "Hang on" otherwise; with nothing in between it reads "it gets good with the next episode".
- **Drop-off ahead:** "32% of our viewers stopped after S01E04 “{title}”, which is still ahead of you."

It does not give a probability. There is too little history per person for an honest one.

## How it's worked out

Computed on request from your own watches (`FinishOutlook.Of`). Only aired regular episodes count; specials do not.

**Which shows:** those you have started (at least one aired regular episode watched) and not fully watched.

**Status,** from the days since your latest watch of the show:

- `on-track`: 14 days or fewer (`OnTrackDays = 14`);
- `slowing`: more than 14 and up to 30 (`InsightRules.StoppedAfterDays = 30`);
- `stalled`: more than 30.

**Pace:** your watches of this show in the last 28 days (`PaceDays = 28`) divided by 4, in episodes per week. It is shown to one decimal; the finish date is worked out from the unrounded figure.

**Finish date:** today (UTC) plus `ceil(episodes left / pace × 7)` days. "Left" is every aired regular episode you have not watched, including ones skipped earlier. Null when the pace is 0.

**Minutes left:** the runtimes of those episodes; one without a runtime adds 0.

**Your record:** the other shows you have started where your share watched (watched ÷ aired) is at least your share on this show. It is shown only with 3 or more such shows (`MinComparable = 3`). "Finished" counts those where you have watched every aired regular episode.

**Drop-off ahead:** the show's stored insights name the episode after which most of our viewers stopped. It is shown when that episode comes after the furthest one you have watched.

**Gets good ahead:** the show's "gets good" turn, when it comes after the furthest episode you have watched, with the episodes and minutes in between.

**Order of the list:** on track first, then slowing, then stalled; within each, most recently watched first.

**Worked example.** A show has 28 aired episodes and you have watched 14. You watched 4 of them in the last 28 days, the latest 3 days ago.

- Status: `on-track`.
- Pace: 4 ÷ 4 = 1.0 episodes a week.
- Finish date: today + ceil(14 ÷ 1.0 × 7) = today + 98 days.
- Your share is 50%. You have started 5 other shows; you got at least 50% into 3 of them and finished 2. Record: "You finished 2 of the 3 other shows you got this far into."

## When there's nothing to show

- The show endpoint answers 204 when you have not started the show or have watched everything aired. The "What's next" card then shows only the forecasts, or nothing.
- The Stats list is hidden when no show is in progress.
- Without a pace there is no finish date. With fewer than 3 comparable shows there is no record line.

## API

Both on Analytics.API.

- `GET /api/v1/me/finish-outlook`: a list, one per show in progress. 200 (possibly an empty list).
- `GET /api/v1/shows/{showId}/finish-outlook`: one show. 200 or 204.
- 404 when the `forecasts` flag is off for the caller; 401 when signed out.

```json
{
  "showId": "…", "title": "…", "posterUrl": "…",
  "watched": 14, "aired": 28, "minutesLeft": 672,
  "status": "on-track",
  "lastWatchedAtUtc": "2026-12-03T21:40:00",
  "episodesPerWeek": 1.0,
  "finishBy": "2027-03-14",
  "record": { "comparable": 3, "finished": 2 },
  "dropOffAhead": { "seasonNumber": 2, "episodeNumber": 6, "title": "…", "stopped": 9, "share": 0.32 },
  "getsGoodAhead": { "seasonNumber": 2, "episodeNumber": 3, "title": "…", "episodesAway": 2, "minutesAway": 90 }
}
```

`finishBy`, `record`, `dropOffAhead` and `getsGoodAhead` are null when they do not apply.

## In the code

- Rules: `src/TvTracker.InsightsEngine/Viewer/FinishOutlook.cs`; `ShowProgress` in `Facts/ViewerFacts.cs`; `ViewerRules.Split` and `TurnAhead`; `DropOff.cs`, `GetsGoodTurn.cs`
- Endpoint: `src/Services/Analytics/Analytics.API/Apis/FinishOutlookApi.cs`; `Viewer.ProgressAsync` in `Apis/Viewer.cs`
- UI: `src/Clients/TvTracker.UI/Components/FinishOutlookText.razor`, `Components/ShowOutlookPanel.razor` (inside `ShowInsightsPanel.razor`), `Pages/StatsPage.razor`, `Models/FinishOutlook.cs`
- Client: `AnalyticsClient.GetFinishOutlookAsync`, `GetFinishOutlooksAsync`
- Tests: `tests/Analytics.UnitTests/ViewerEdgeTests.cs` (`A_finish_date_comes_from_the_pace_itself_not_the_rounded_figure_shown`); `tests/Analytics.IntegrationTests/PaidInsightsApiTests.cs` (`The_finish_outlook_says_when_a_show_in_progress_will_be_done_at_the_pace_it_is_being_watched`)
