# Previously on…

A short rewatch for coming back to a show after a long break. It picks a few episodes you have already seen that bring the story back, sized to the time you have.

![Previously on… in the app](img/previously-on.png)

## Where to find it

- On the show page, signed in: the card headed "Previously on {show title}" (`RefresherSection.razor`, section `#previously-on`). It appears only when a refresher is due.
- On Up Next (`/up-next`): the list "Back after a break", one row per followed show that is due one, each linking to `shows/{id}#previously-on`.

In the code this insight is called the refresher.

## Who gets it

- Flag `refresher`, on by default.
- Plans: Pro and Family (`"plans": "plus,family"`; the key `plus` is shown as "Pro"). While the `plans` flag is off, no plan limit applies.
- Sign-in needed.

## What it shows

On the show page:

- **Where you were:** "You last watched S02E05 · {title}, 7 months ago." The time reads "N months ago", "a year ago" (from 365 days) or "N years ago" (from 730 days).
- **Why now:** "Season 3 starts in 16 days, and you have 5 episodes (4 h) still to watch.", or "The next new episode airs in 3 days. A quick rewatch first:", or "You have 5 episodes (4 h) still to watch. A quick rewatch before you carry on:".
- **Time chips** (group "Time for the refresher"): 1 h, 2 h (the default), 4 h.
- **The plan:** episodes in air order, each with its title, why it was picked and its running time, and a rating pill: your own stars ("★ 4") when you rated it, otherwise the provider's rating. Titles are shown because every episode is one you have seen.
- **The total:** "3 episodes · 2 h 15 min · only episodes you've already seen".

Labels for the reasons (`why` in the API):

| `why` | Label |
| --- | --- |
| `left-off` | Where you left off |
| `season-premiere` | Season premiere |
| `before-you-stopped` | Just before you stopped |
| `season-best` | Season highlight |
| `last-season-finale` | Last season's finale |
| `last-season-best` | Last season's highlight |
| `two-parter` | Other half of a two-parter |

On Up Next each row shows "Last watched 7 months ago", then "· season 3 starts in 16 days" or "· 5 episodes to go", and a link "Previously on…: a 1 h 35 min refresher".

## How it's worked out

**Is there a refresher at all** (`Refresher.Build`)? You must have watched at least one aired regular episode, and there must be something to come back for: aired episodes after the furthest one you watched, or something scheduled (the next episode to air, or an announced season).

**Is it due?** `due` is true when your latest watch of the show is at least 120 days ago (`GapDays = 120`). The show page shows the card only when it is due.

**The rating used for picking:** your own stars × 2 when you rated the episode, otherwise the provider's rating. A refresher is about what you remember.

**Candidates, in this order.** "Seen" means watched episodes up to the furthest one. The "focus season" is the season of the furthest episode; the "previous season" is the latest earlier season you saw anything of.

1. The furthest episode you watched (`left-off`).
2. The first episode you saw of the focus season (`season-premiere`).
3. The seen episode just before the furthest one, when the furthest is at least the third seen episode of its season (`before-you-stopped`).
4. The two best-rated seen episodes of the focus season (`season-best`; `TopBest = 2`).
5. The last episode you saw of the previous season, if it is that season's last aired episode (`last-season-finale`).
6. The two best-rated seen episodes of the previous season (`last-season-best`).
7. The remaining rated episodes of the focus season, best first, then of the previous season.

**Filling the budget.** The limit is the budget plus a small overrun of `max(5, budget / 12)` minutes (`ViewerRules.Overrun`): 65 minutes for 1 h, 130 for 2 h, 260 for 4 h. Candidates are taken in order while they fit; one that does not fit is passed over and the next is tried. The first candidate (where you left off) is always taken, even if it alone is over the limit. A two-parter comes as a pair: if the picked episode's title has a part marker and a seen neighbour (the episode number before or after, same season) has one too, both are taken and count together. Missing runtimes count as the show's typical one. The plan is then listed in air order.

**The Up Next list** (`GET /me/refreshers`): followed shows whose latest watch is more than 120 days ago, the 40 most recently paused, each built with the 120-minute default. Those with something scheduled come first, soonest first; the rest follow, most recently watched first (`Refresher.DueFirst`).

**Worked example.** You stopped at S02E05 eight months ago; every episode runs 45 minutes; you have 2 hours.

- Limit: 120 + 10 = 130 minutes.
- S02E05 (left off): 45. S02E01 (premiere): 90. S02E04 (just before you stopped): 135, over the limit, passed over. Every other candidate is also 45 minutes, so none fits.
- Plan: S02E01 and S02E05, 1 h 30 min.
- With 4 hours the limit is 260 minutes and five 45-minute episodes fit (225 minutes).

## When there's nothing to show

- The show endpoint answers 204 when you have not watched the show, or have seen everything aired and nothing more is scheduled, or the show is unknown to Analytics.
- The show page shows nothing unless `due` is true (a break of 120 days or more).
- The Up Next list is hidden when empty.
- A budget outside 30–600 minutes is refused with 400: "Use 30 to 600 minutes."

## API

Both on Analytics.API.

- `GET /api/v1/shows/{showId}/refresher?minutes=120`: `minutes` from 30 to 600. 200, 204, or 400 for a bad budget. A refresher is returned even when it is not due yet (`due: false`).
- `GET /api/v1/me/refreshers`: the due refreshers for followed shows. 200 (possibly an empty list).
- 404 when the flag is off for the caller; 401 when signed out.

```json
{
  "showId": "…", "title": "…", "posterUrl": "…",
  "due": true,
  "lastWatchedAtUtc": "2026-04-02T20:15:00",
  "daysSince": 248,
  "leftOff": { "episodeId": "…", "seasonNumber": 2, "episodeNumber": 5, "title": "…", "minutes": 45,
               "rating": 8.0, "yourStars": 4, "why": "left-off" },
  "ahead": { "episodes": 5, "minutes": 225, "nextEpisodeId": "…", "nextSeason": 2, "nextEpisode": 6 },
  "returns": { "seasonNumber": 3, "premieresAtUtc": "2026-12-22T02:00:00+00:00", "newSeason": true },
  "budgetMinutes": 120,
  "planMinutes": 90,
  "plan": [ { "episodeId": "…", "seasonNumber": 2, "episodeNumber": 1, "title": "…", "minutes": 45,
              "rating": 8.3, "yourStars": null, "why": "season-premiere" } ]
}
```

`returns` is null when nothing is scheduled. `newSeason` is false for the next episode of a season already airing.

## In the code

- Rules: `src/TvTracker.InsightsEngine/Viewer/Refresher.cs`; `ViewerRules.Overrun` and `Split` in `Viewer/ViewerRules.cs`; the part-marker pattern is `EssentialCut.PartPattern`
- Endpoint: `src/Services/Analytics/Analytics.API/Apis/RefresherApi.cs`; `ShowLoads`, `NextPremieres` in `Apis/Viewer.cs`
- UI: `src/Clients/TvTracker.UI/Components/RefresherSection.razor`, `Pages/UpNext.razor` ("Back after a break"), `Models/Refresher.cs`
- Client: `AnalyticsClient.GetRefresherAsync`, `GetRefreshersAsync`
- Tests: `tests/Analytics.IntegrationTests/PaidInsightsApiTests.cs` (`A_refresher_is_due_for_a_followed_show_left_long_ago_with_more_to_watch`)
