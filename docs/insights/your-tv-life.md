# Your TV life

Every year of your life as a timeline: the biggest shows that premiered and ended that year, and what you watched in it.

![Your TV life in the app](img/your-tv-life.png)

## Where to find it
The page `/tv-life`, linked from Insights (the "Your TV life" tool link). You type the year you were born and press "Show my TV life".

## Who gets it
- Feature flag `tv-life`, on by default.
- Pro and Family plans (`plans: "plus,family"` in `flagd.json`; `plus` is the key of the plan the app calls Pro). On Free the Insights link is still shown, marked with the plan that unlocks it, and the API answers 404.
- Sign-in needed. Signed out, the page shows "Sign in to see your life in TV."
- Your birth year stays on the device (the page keeps it as a local preference, `tv-life:born`). It is sent with the request and not stored in any profile.

## What it shows
- **Facts on top.** How many years have TV in them, how many shows you have watched, your total time, and your biggest year. Then "The year you were born, X premiered." and "The oldest show you've watched is X (year) · N of your shows are older than you."
- **The timeline.** One entry per year, oldest first, marked with your age that year. Each can have:
  - **You:** the time you watched, "started N shows", "finished N", and the show you watched most.
  - **Premiered:** up to three shows that premiered that year.
  - **Ended:** up to two shows that ended that year.
- Shows you have watched some of are in bold.
- A year with nothing in the catalogue and nothing watched is left out.

## How it's worked out
From the catalogue and your own watches, in your profile's time zone (`tz`; UTC when missing or unknown). Nothing here is about anyone else, so there are no minimum counts.

**Premieres and finales** (`TvLife.Of`):
- A show's run is its first and last aired regular episode (specials are left out).
- A show premieres in the year its first regular episode aired.
- A show ends in the year its last regular episode aired, and only when its status is Ended or Cancelled.
- For each year, the shows are ordered by popularity, then provider rating. The top `PremieresPerYear` = 3 premieres and `FinalesPerYear` = 2 finales are shown.
- Only shows whose last episode aired in your birth year or later are considered, plus every show you have watched (so a show older than you can still be your oldest).

**Your years.** Your watches are grouped by local year. Bulk marks are left out of these: `ShowFactRules.BulkMark` = 8 or more episodes of one show marked at the same moment say when a back catalogue was entered, not when it was watched.
- `minutes`: the episodes' running times that year. An unknown running time adds 0.
- `started`: shows whose first counted watch falls in that year.
- `finished`: shows of which you have watched every aired regular episode, counted in the year of your latest watch of the show. Bulk marks count here. The show does not need to have ended.
- `topShow`: the show with the most minutes that year.
- A year has a "You" line only when it has at least one counted watch.

**Facts:**
- `showsWatched`: every show you have a watch on, bulk marks included, that is still in the catalogue.
- `totalMinutes`: the minutes of your counted watches.
- `biggestYear`: the year with the most minutes.
- `bornWith`: the most popular show that premiered in your birth year.
- `oldest` and `oldestYear`: the watched show with the earliest premiere.
- `olderThanYou`: the watched shows that premiered before your birth year.

Example: born in 1994. The 1994 entry is age 0 and lists the three most popular shows whose first episode aired in 1994. If you first marked a show in 2019 and watched its last aired episode in 2021, 2019 counts it under "started" and 2021 under "finished".

**Years covered:** from your birth year to the current year.

## When there's nothing to show
- Before a birth year is entered, only the form shows. The button is disabled while the field is empty.
- A birth year before `TvLife.EarliestBirthYear` = 1920 or after the current year is refused with 400: "Use a year from 1920 to {this year}."
- The "biggest year", "born with" and "oldest" lines are hidden when there is nothing for them. With an oldest show that is not older than you, the page says "nothing you've watched is older than you."
- With no watches, the timeline still shows the catalogue's premieres and finales.

## API
`GET /api/v1/me/tv-life?born={year}&tz={IANA time zone}` on Analytics.API. Signed in.

- `born` is required: 1920 to the current year.
- `tz` is optional. Missing or unknown means UTC.
- 200 with the body below; 400 (validation problem on `born`); 401 signed out; 404 while the flag is off for the caller (including a Free plan).

```json
{
  "born": 1994,
  "years": [
    {
      "year": 1994, "age": 0,
      "premieres": [ { "showId": "…", "title": "…", "posterUrl": "…", "rating": 8.9, "watched": true } ],
      "finales": [],
      "yours": null
    },
    {
      "year": 2021, "age": 27,
      "premieres": [], "finales": [],
      "yours": { "started": 4, "finished": 2, "minutes": 9120, "topShow": { "showId": "…", "title": "…", "posterUrl": "…", "rating": 8.4, "watched": true } }
    }
  ],
  "facts": {
    "olderThanYou": 3,
    "oldest": { "showId": "…", "title": "…", "posterUrl": "…", "rating": 8.6, "watched": true },
    "oldestYear": 1989,
    "bornWith": { "showId": "…", "title": "…", "posterUrl": "…", "rating": 8.9, "watched": true },
    "biggestYear": 2021,
    "totalMinutes": 61200,
    "showsWatched": 48
  }
}
```

## In the code
- Rules: `src/TvTracker.InsightsEngine/Viewer/TvLife.cs`
- Shared helpers: `src/TvTracker.InsightsEngine/Facts/ShowFactRules.cs` (`BulkMark`, `HasEnded`), `src/TvTracker.InsightsEngine/Facts/ViewerFacts.cs` (`ShowProgress.AllWatched`), `src/TvTracker.InsightsEngine/Viewer/ViewerRules.cs`
- Endpoint: `src/Services/Analytics/Analytics.API/Apis/TvLifeApi.cs`; progress per show from `Viewer.ProgressAsync` in `Apis/Viewer.cs`
- Page: `src/Clients/TvTracker.UI/Pages/TvLifePage.razor`; client call `AnalyticsClient.GetTvLifeAsync`
- Tests: `tests/Analytics.IntegrationTests/PaidInsightsApiTests.cs` (`Tv_life_sets_the_catalogs_years_beside_the_members_age_and_what_they_watched`)
