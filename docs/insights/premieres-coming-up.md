# Premieres coming up

Every season in the catalog that starts in the next 60 days, with how much there is to watch first and how many people here started following the show lately.

![Premieres coming up in the app](img/premieres-coming-up.png)

## Where to find it

The "Premieres coming up" section of the Insights page, `/insights`, with a sort select beside the heading (`aria-label="Sort premieres"`).

## Who gets it

- **Sign-in:** needed.
- **Flag:** none. Every plan has it.

## What it shows

One panel per premiere:

- **Poster, show title** (a link to the show page) and "season N".
- **Rating tag:** the show's rating on the catalog provider (TVmaze), when it has one.
- **When:** how far off it is, and the date and time in the viewer's local time.
- **Catch up:** "Catch up: 24 episodes, 18 h": the regular episodes that aired before this season and their running time. Left out when there are none (a brand-new show).
- **New followers:** "12 new followers in the last 4 weeks", when more than 0. Follow figures exist only for shows with at least 5 followers here.

The sort select offers "Soonest first" (the default), "Highest rated first" and "Most anticipated".

Only scheduled premieres are listed: a date from the provider. Forecast dates for seasons without one are not part of this list; they are on the show page's forecast panel.

## How it's worked out

Analytics.Worker rebuilds the list every hour from each show's "next premiere".

1. **A show's next premiere** (`NextPremiereInsight`) is the earliest of:
   - a regular season whose first episode is still to air, and
   - an announced season with a premiere date in the future and no episodes listed yet.

   Specials (season 0) never count: a special still to air isn't a premiere.
2. **Catch-up** is every aired regular episode in seasons before the premiering one, and the sum of their runtimes. Specials aren't part of catching up.
3. **Days since the previous season** is the whole days from the last of those episodes to the premiere (in the API; the page doesn't show it).
4. **The worker keeps premieres up to 90 days out** (`PremieresList.PremiereWindowDays`).
5. **The endpoint** returns those later than now and within the days asked for, sorted as asked:
   - `date`: soonest first;
   - `rating`: the show's provider rating, highest first (no rating counts as 0), then soonest;
   - `anticipated`: most follows started by the app's users in the last four weeks first (none counts as 0), then soonest.

Example: a show's season 2 has its first episode listed for 20 days from now. Season 1 had 10 episodes of 50 minutes, the last of them 400 days before the premiere. The entry reads "season 2", in 20 days, "Catch up: 10 episodes" with 500 minutes of running time.

A show appears once: only its next season, even if two are scheduled.

## When there's nothing to show

- No premieres in the window: "No season premieres in the next 60 days."
- While loading: "Loading…".

## API

Analytics.API, signed in.

`GET /api/v1/insights/premieres?days=&sort=&limit=`

- `days`: 1 to 90, default 60 (the page asks for 60).
- `sort`: `date` (default), `rating` or `anticipated`. Anything else sorts by date.
- `limit`: 1 to 100, default 50.

Response `200`:

```json
[
  {
    "showId": "…", "showTitle": "…", "posterUrl": "…", "genres": ["Drama"],
    "seasonNumber": 2,
    "premieresAtUtc": "2026-12-26T02:00:00+00:00",
    "showExternalRating": 8.3,
    "daysSincePreviousSeason": 400,
    "catchUpEpisodes": 10,
    "catchUpRuntimeMinutes": 500,
    "recentFollows": 12
  }
]
```

`recentFollows` is null when fewer than 5 users follow the show (`InsightRules.MinUsersToShow`); `daysSincePreviousSeason` is null for a first season.

## In the code

- `src/TvTracker.InsightsEngine/Shows/NextPremiereInsight.cs`, `Premiere.cs`: which season is next and what to catch up on.
- `src/TvTracker.InsightsEngine/Momentum.cs`: `RecentFollows` (the last four weeks).
- `src/Services/Analytics/Analytics.Worker/Insights/Lists/PremieresList.cs`: the 90-day window and the stored row.
- `src/Services/Analytics/Analytics.API/Apis/InsightsApi.cs`: `GetPremieresAsync`.
- `src/Clients/TvTracker.UI/Pages/Insights.razor`: the section.
- `tests/Analytics.IntegrationTests/InsightListsApiTests.cs`.
