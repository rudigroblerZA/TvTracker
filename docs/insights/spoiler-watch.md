# Spoiler watch

It tells you which of your shows have spoilers going round right now, how risky each is, how much you would need to watch to be safe, and when the risk should calm down.

![Spoiler watch in the app](img/spoiler-watch.png)

## Where to find it

The page `/spoilers` (`SpoilerWatchPage.razor`), linked from Up Next under "More for your queue" ("Spoiler watch").

## Who gets it

- Flag `spoiler-watch`, on by default.
- Plans: Pro and Family (`"plans": "plus,family"`; the key `plus` is shown as "Pro"). While the `plans` flag is off, no plan limit applies.
- Sign-in needed. Signed out, the page shows "Sign in to see which of your shows have spoilers about."

## What it shows

One row per show (`ul.spoiler-list`, each row carrying its level as a CSS class), riskiest first:

- **Level:** "High risk", "Some risk" (`medium`) or "Low risk".
- **Title and poster.**
- **What makes it risky:** "The season 2 finale (S02E10), and 2 more you haven't seen, aired 2 days ago." A premiere reads "The season 3 premiere (S03E01)"; any other episode is just its code.
- **What it takes to be safe:** "3 episodes (2 h 30 min) to be safe", or "You haven't started it"; then "· calms down around Fri 11 Dec" when there is a date.
- **A footnote** explaining the score.

No episode titles are shown or sent: a title can be a spoiler in itself.

## How it's worked out

Computed on request (`SpoilerWatchApi`, `SpoilerWatch.Of`).

**Which shows:** those you follow or have watched any episode of.

**Which episodes:** their regular episodes (no specials) that aired in the last 14 days (`WindowDays = 14`) and that you have not watched.

**Each unseen episode's risk** = weight × e^(−days since it aired ÷ 5) (`DecayDays = 5`).

- Weight 2 for a finale (`FinaleWeight = 2`): the highest-numbered listed episode of a season with nothing left to air.
- Weight 1.5 for a premiere (`PremiereWeight = 1.5`): episode number 1.
- Weight 1 otherwise.

**The show's score** = popularity ÷ 100 × the sum of its episodes' risks, rounded to two decimals. Popularity is the provider's, clamped to 0–100: a popular show's twist is everywhere, an obscure one's is not.

**Level:** `high` from 1.0 (`High = 1.0`), `medium` from 0.4 (`Medium = 0.4`), otherwise `low`. A show scoring 0.1 or less (`Floor = 0.1`) is not listed.

**The episode named** (`latest`) is the one with the highest risk, not necessarily the newest.

**Calms around:** for a score of 0.4 or more, now + ln(score ÷ 0.4) × 5 days. That is when the score would fall to the edge of low if nothing more airs. Null for low-risk shows.

**To be safe:** every aired regular episode of the show you have not watched (`behind`), and their running time (`behindMinutes`; a missing runtime adds 0). `started` says whether you have watched any of the show.

**Worked example.** A show with popularity 80 has two unseen episodes: the season finale, aired 2 days ago, and the episode before it, aired 9 days ago.

- Finale: 2 × e^(−2/5) = 1.34. Other episode: 1 × e^(−9/5) = 0.17.
- Score: 0.8 × (1.34 + 0.17) = 1.20. Level `high`.
- Calms around: now + ln(1.20 ÷ 0.4) × 5 = about 5.5 days from now.

An unwatched finale of a show with popularity 100, on the night it airs, scores 2.0.

## When there's nothing to show

- No listed shows: "You're safe: nothing you follow has aired an episode you haven't seen in the last two weeks."
- A show is also left out when its score is 0.1 or less, for example an unpopular show or an episode from nearly two weeks ago.

## API

`GET /api/v1/me/spoiler-watch` on Analytics.API. No parameters. 200 always for a signed-in caller with the flag on (possibly an empty list); 404 when the flag is off for the caller; 401 when signed out.

```json
{
  "shows": [
    { "showId": "…", "title": "…", "posterUrl": "…",
      "level": "high", "score": 1.2, "unseen": 2,
      "latest": { "seasonNumber": 2, "episodeNumber": 10, "airedAtUtc": "2026-12-04T02:00:00+00:00", "kind": "finale" },
      "behind": 3, "behindMinutes": 150,
      "calmsAround": "2026-12-11T14:00:00+00:00",
      "started": true }
  ]
}
```

`kind` is `finale`, `premiere` or `episode`.

## In the code

- Rules: `src/TvTracker.InsightsEngine/Viewer/SpoilerWatch.cs`; `ShowProgress` in `Facts/ViewerFacts.cs`
- Endpoint: `src/Services/Analytics/Analytics.API/Apis/SpoilerWatchApi.cs`; `Viewer.ProgressAsync` in `Apis/Viewer.cs`
- UI: `src/Clients/TvTracker.UI/Pages/SpoilerWatchPage.razor`, `Models/SpoilerWatch.cs`, `SpoilerRisk.cs`, `SpoilerEpisode.cs`
- Client: `AnalyticsClient.GetSpoilerWatchAsync`
- Tests: `tests/Analytics.UnitTests/ViewerInsightsTests.cs` (`An_unseen_finale_of_a_popular_show_is_the_riskiest`); `tests/Analytics.IntegrationTests/PaidInsightsApiTests.cs` (`Spoiler_watch_weighs_the_recent_episodes_the_member_hasnt_seen_by_how_new_they_are`)
