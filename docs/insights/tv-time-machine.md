# TV time machine

A week of TV history: what premiered, what ended and which episodes stood out. With no date it is this week in every past year; with a date it is that date's week, plus what was on air then.

![TV time machine in the app](img/tv-time-machine.png)

## Where to find it

- `/time-machine`, linked from "More insights" at the foot of the Insights page.
- A date travelled to is in the address, so a trip can be shared: `/time-machine?date=1994-09-22`.
- A teaser on Home, "This week in TV history" (`TimeMachineTeaser`), with a link to the page.

## Who gets it

- **Flag:** `time-machine`, on by default.
- **Plans:** Pro and Family (plan keys `plus` and `family` in `flagd.json`). On Free the Insights link is shown locked, the page is "not available" and the endpoint answers 404. While the `plans` flag is off, nothing is limited by plan.
- **Sign-in:** needed. A visitor sees "Sign in to travel through TV history."

## What it shows

- **Travel to a date:** a date field from 1 January 1950 to yesterday and a Go button; once travelling, a link "Back to this week in TV history". Under it: "A birthday, an anniversary, the day you moved house: see what premiered, ended and was on that week."
- **Heading:** "This week in TV history: 3 Dec – 9 Dec", or "The week of 22 September 1994".
- **Premiered:** series premieres that week, best known first, up to 12.
- **Ended:** series finales of shows that have ended, best known first, up to 12.
- **Best episode of each year** (this week in history) or **Best episodes that week** (one date): up to 12 episodes.
- **On air then** (one date only): up to 16 shows that had an episode around that date, each with "Season N".
- **Each episode line:** poster, show title, episode code and title, "23 October 2008 · 18 years ago", "rated 9.1" when the episode has a rating, and a "Watched" tag when the viewer has watched it.
- **Footer:** "Air dates and ratings from TVmaze, for shows in the catalog."

**The Home teaser** lists up to four moments from this week in history, alternating the best-known premieres and finales: "Once Upon a Time premiered 15 years ago (23 October 2011)".

## How it's worked out

Computed on request by Analytics.API from its copy of the catalog: episode air times, the provider's (TVmaze's) ratings and each show's popularity. Only regular episodes count; specials (season 0) are left out.

**The week.** The date in the middle and `TimeMachine.HalfWeek` = 3 days either side: seven calendar days. Days are calendar days in the viewer's profile time zone (UTC when none is known), so an evening premiere in New York counts on its own day.

- With no date, the middle day is today's month and day in every year from 1950 (`TimeMachine.Earliest`) up to last year. 29 February becomes the 28th in other years. This year's week is not included.
- With a date, it is that one week.

**Premiered.** An episode whose air time is the air time of its show's first regular episode. One per show; when several episodes aired at once, the lowest-numbered. Order: the show's popularity, highest first, then its rating. Top `MaxMilestones` = 12.

**Ended.** An episode whose air time is that of the show's last regular episode, and only when the show's status is ended (a season finale of a running show is not an ending). One per show; when several aired at once, the highest-numbered. Same order, top 12.

**Best episodes.** Episodes with a rating, from shows with a rating, where the episode is at most `MaxAboveShow` = 1.5 above its show. An episode rated 10 for a show rated 7.4 is left out: thinly rated shows get a few devoted fans' 10s. Ordered by episode rating, ties to the more popular show. Then:

- this week in history: the best one of each year's week, latest year first, up to `MaxBestEpisodes` = 12. So the list covers the 12 most recent years that have a rated episode in the week;
- one date: the best of the week, one per show, up to 12.

**On air then** (one date only). Shows with a regular episode within `OnAirDays` = 7 days either side of the date, each at the latest season it had an episode of in that span. Best known first, top `MaxOnAir` = 16.

**Watched.** The marks are the only part that is about the viewer: an episode is marked when they have a watch recorded for it. The rest of the answer is cached for 24 hours per date and time zone, and shared by everyone in that zone.

Example: on 6 December 2026 with no date, the weeks are 3–9 December of 1950 through 2025. A show whose first episode aired on 5 December 2011 is listed under Premiered as "15 years ago". Travelling to 22 September 1994 looks at 19–25 September 1994 for premieres, finales and best episodes, and at 15–29 September 1994 for what was on air.

## When there's nothing to show

- Nothing premiered, ended or was rated in the week: "Nothing in the catalog aired that week."
- A section with no entries is left out.
- A date before 1950 or not in the past: the API answers 400 with "Pick a date from 1950 up to yesterday."; the page's date field doesn't offer such dates.
- The Home teaser is left out when there are no premieres or finales, or when the call fails.

## API

Analytics.API, signed in.

`GET /api/v1/insights/time-machine?date=&tz=`

- `date`: `yyyy-MM-dd`, from 1950-01-01 up to yesterday in the caller's time zone; left out for this week in every past year.
- `tz`: the caller's IANA time zone id; UTC when missing or unknown.
- `400` for a date out of range; `404` while `time-machine` is off for the caller.

Response `200`:

```json
{
  "date": "1994-09-22",
  "everyYear": false,
  "premieres": [
    {
      "showId": "…", "showTitle": "…", "posterUrl": "…",
      "episodeId": "…", "seasonNumber": 1, "episodeNumber": 1, "title": "…",
      "airedAtUtc": "1994-09-23T00:00:00+00:00", "rating": 8.1, "watched": true
    }
  ],
  "finales": [],
  "bestEpisodes": [],
  "onAir": [ { "showId": "…", "title": "…", "posterUrl": "…", "seasonNumber": 6 } ]
}
```

`date` is the week's middle day (today when none was asked for). `onAir` is empty for this week in every past year.

## In the code

- `src/TvTracker.InsightsEngine/Viewer/TimeMachine.cs`: the weeks, the rules and the limits.
- `src/Services/Analytics/Analytics.API/Apis/TimeMachineApi.cs`: loads the episodes, caches the answer, adds the watched marks.
- `src/Clients/TvTracker.UI/Pages/TimeMachinePage.razor`, `Components/TimeMachineEpisodes.razor`, `Components/TimeMachineTeaser.razor` (on `Pages/Home.razor`).
- `src/Clients/TvTracker.UI/Services/AnalyticsClient.cs`: `GetTimeMachineAsync`.
- `tests/Analytics.IntegrationTests/TimeMachineQueryTests.cs`, `tests/Analytics.IntegrationTests/ViewerInsightsApiTests.cs`.
