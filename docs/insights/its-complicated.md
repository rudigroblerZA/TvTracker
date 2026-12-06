# It's complicated

Your relationship status with every show you follow or have started, in the words people use for their own (going steady, ghosted, situationship), and your overall status with TV.

![It's complicated in the app](img/its-complicated.png)

## Where to find it
The page `/its-complicated`, linked from Insights (the "It's complicated" card).

## Who gets it
- Feature flag `its-complicated`, on by default.
- Every plan (Free, Pro, Family): the flag has no plan rule.
- Sign-in needed. Signed out, the page shows "Sign in to see where you stand with your shows."
- While the flag is off the page shows "not available" and the API answers 404.

## What it shows
- **Your relationship status with TV.** One of "It's complicated", "In an open relationship", "In a relationship", "Single, but talking" or "Single", with a line that explains it.
- **Facts.** How many shows have a status; "N% of what you start, you leave without a word"; and your longest relationship with a show.
- **A group per status**, in a fixed order, the going concerns first. Each has its name, how many shows, what it means, and up to 12 shows with a line that says why in numbers. No episode is named. When a group has more, "And N more."
- **Footnote.** "Episodes marked in bulk (eight or more at once) count as watched, but not as when you watched them."

The statuses and their meanings, in the order shown:

| Key | Name | Meaning on the page |
|---|---|---|
| `steady` | Going steady | You watch it regularly, and there's more to come. |
| `committed` | Committed | Caught up, and waiting for it to come back. |
| `situationship` | Situationship | On and off for months. Never finished, never over. |
| `talking` | Talking stage | A few episodes in. Too early to say. |
| `soft-launch` | Soft launch | Followed, and nothing has happened yet. |
| `break` | On a break | A few quiet weeks. It could go either way. |
| `love-bombed` | Love-bombed | You came on strong, then vanished. |
| `ghosted` | Ghosted | You stopped without a word, with episodes left. |
| `toxic` | Toxic | You rate it low and keep watching anyway. |
| `got-away` | The one that got away | You loved it, and it ended. |
| `ex` | Exes on good terms | You saw it through to the end. |

## How it's worked out
From your own follows, watches and show ratings, on request. Nobody else's data is involved.

**What is known about each show.** Aired regular episodes and how many of them you watched (specials are left out of both); whether it has ended (status Ended or Cancelled); when you followed it; your stars; and when each watch was marked. "Quiet" below is the whole days since your latest mark. "Left" is aired minus watched.

**Bulk marks.** `ShowFactRules.BulkMark` = 8 or more episodes of one show marked at the same moment. They count as progress (watched, left, quiet), but not as when anything was watched, so they never make a love-bombing or a spell.

**The status is the first rule that fits** (`Relationships.Classify`):

1. **Soft launch**: nothing watched, and you follow it. (Nothing watched and not followed: no status.)
2. **Toxic**: you rated it `ToxicStars` = 2 stars or fewer, watched at least `ToxicEpisodes` = 8 episodes, and watched at least half of what has aired.
3. **Everything aired is watched:**
   - the show is still running: **Committed**;
   - it has ended and you rated it 5 stars: **The one that got away**;
   - it has ended otherwise: **Exes on good terms**.
4. **Love-bombed**: quiet for at least `LoveBombQuietDays` = 30 days, after coming on strong. Coming on strong means: of your marks not made in bulk, at least `BurstEpisodes` = 6 fall within the first `BurstDays` = 3 days from the first one, and those are at least 70% of every mark you ever made on the show.
5. **Ghosted**: quiet for at least `GhostedDays` = 60 days.
6. **Situationship**: your marks not made in bulk form at least `Spells` = 3 spells (a gap of more than `SpellGapDays` = 14 days starts a new spell), and they span at least `SituationshipDays` = 60 days from first to last.
7. **Talking stage**: `TalkingEpisodes` = 3 episodes or fewer watched, and quiet for less than `BreakDays` = 30 days.
8. **Going steady**: quiet for at most `SteadyDays` = 14 days.
9. Otherwise **On a break**.

Examples:
- You watched 7 episodes of a 10-episode season over one weekend, then nothing for 5 weeks. Rule 4: "7 episodes in 2 days, then nothing for 5 weeks." Love-bombed.
- You watched 20 of 60 episodes steadily and stopped 10 weeks ago. Rule 4 does not fit (no opening burst); rule 5 does: "Nothing for 2 months. 40 episodes left on read." Ghosted.
- You watched 4 episodes in January, 3 in March and 5 in June, the last a week ago, with episodes left. Three spells over more than 60 days: Situationship.
- You watched 12 of 30 episodes, the last 20 days ago, in one spell: rules 4 to 8 do not fit. On a break.

**The lines** give lengths of time in the largest unit that reads naturally: days up to two weeks, weeks up to 60 days, months up to two years, then years.

**Groups** (`Relationships.Of`): within a group, the show you last had contact with comes first (the latest mark, or the follow date for a soft launch), then by title. At most `MaxPerGroup` = 12 are listed; `count` is the full number.

**Your own status** (`Relationships.Overall`), when at least `Relationships.MinShows` = 3 shows have a status. Count "going" = going steady + committed; "messy" = situationship, on a break, love-bombed, ghosted and toxic; "early" = talking stage + soft launch.
1. Messy more than going: **It's complicated** ("1 situationship, 2 ghosted, against 1 going well.").
2. Going is 2 or more: **In an open relationship** ("Seeing N shows at once, and keeping up with all of them.").
3. Going is 1: **In a relationship** ("It's {title}. The rest is history.").
4. Any early: **Single, but talking** ("Nothing serious yet: N shows in the early days.").
5. Otherwise **Single** ("Everything you started is finished. Time to meet someone new.").

**Ghost rate**: (ghosted + love-bombed) divided by started shows, where started is every show with a status except soft launches. Shown from `Relationships.MinStarted` = 5 started shows.

**Longest relationship**: the show with the most days between its first and last mark (bulk marks included), when that is at least 30 days.

## When there's nothing to show
- No show with a status: "You're not seeing anyone. Follow a show or mark an episode watched, and come back."
- Fewer than 3 shows: the heading reads "Too early to say" with "It takes 3 shows to read a status. Here's where things stand so far." The groups still show. (`enough` is false and `status` is null.)
- The ghost-rate fact is hidden under 5 started shows; the longest-relationship fact when no show spans 30 days.
- The API always answers 200.

## API
`GET /api/v1/me/relationships` on Analytics.API. Signed in. No parameters.

- 200 with the body below; 401 signed out; 404 while the flag is off.

```json
{
  "enough": true,
  "shows": 14,
  "status": { "key": "complicated", "name": "It's complicated", "line": "1 situationship, 2 ghosted, against 1 going well." },
  "ghostRate": 0.25,
  "longest": { "showId": "…", "title": "…", "posterUrl": "…", "days": 812 },
  "groups": [
    {
      "key": "steady", "name": "Going steady", "meaning": "You watch it regularly, and there's more to come.", "count": 1,
      "shows": [ { "showId": "…", "title": "…", "posterUrl": "…", "line": "3 episodes in the last four weeks, 5 to go.", "watched": 11, "aired": 16 } ]
    }
  ]
}
```

`status.key` is "complicated", "open", "taken", "talking" or "single". `ghostRate` is 0–1.

## In the code
- Rules: `src/TvTracker.InsightsEngine/Viewer/Relationships.cs`
- Shared: `src/TvTracker.InsightsEngine/Facts/ShowFactRules.cs` (`BulkMark`, `HasEnded`), `src/TvTracker.InsightsEngine/Facts/ViewerFacts.cs` (`ShowProgress`)
- Endpoint: `src/Services/Analytics/Analytics.API/Apis/RelationshipsApi.cs`; progress per show from `Viewer.ProgressAsync` in `Apis/Viewer.cs`
- Page: `src/Clients/TvTracker.UI/Pages/ItsComplicatedPage.razor`; card on `Pages/Insights.razor`; client call `AnalyticsClient.GetRelationshipsAsync`
- Tests: `tests/Analytics.UnitTests/RelationshipsTests.cs`, `tests/UI.UnitTests/Pages/ItsComplicatedPageTests.cs`, `tests/Analytics.IntegrationTests/ViewerInsightsApiTests.cs`
