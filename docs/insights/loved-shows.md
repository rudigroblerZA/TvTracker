# Loved shows

The shows you love, each with a weight for how much, and every show you already know. It has no screen of its own: "From the makers you love" uses it to find the people who made your favourites and to leave out what you have already seen.

## Where to find it
Nowhere directly. The page "From the makers you love" (`/makers`, linked from For you) asks Analytics for your loved and known shows and sends them on to Catalog, which knows who made what. Neither service stores the other's data. The same definition of "loved" is used by Reunion radar.

## Who gets it
- Feature flag `makers-for-you`, on by default (the endpoint is gated by the flag of the page that uses it).
- Pro and Family plans (`plans: "plus,family"` in `flagd.json`; `plus` is the key of the plan the app calls Pro). On Free the API answers 404.
- Sign-in needed.

## What it shows
The answer has two lists:
- **Loved.** Shows that count as loved, each with a weight from 0.5 to 1, the most loved first.
- **Known.** Every show you rated, follow or have watched anything of, loved or not. "From the makers you love" leaves these out of its picks.

On the makers page this surfaces as "Your makers" ("Made X, Y") and the footnote "Shows created or developed by the makers of your 4- and 5-star shows and the ones you follow".

## How it's worked out
From your own show ratings, follows and watches (`Reunions.Love`, `Reunions.LoveWeight`).

1. **Known** is every show you have rated, follow, or have at least one watch on.
2. For each known show, the weight is:

   | Your history with the show | Weight |
   |---|---|
   | Rated 5 stars | 1 |
   | Rated 4 stars | 0.8 |
   | Rated 1, 2 or 3 stars | 0 (not loved, whatever else) |
   | Not rated, and followed | 0.5 |
   | Not rated, not followed, at least `MinWatchedEpisodes` = 3 episodes watched | 0.5 |
   | Not rated, not followed, fewer than 3 episodes watched | 0 |

3. **Loved** is the shows with a weight above 0, ordered by weight, cut to the `MaxLoved` = 300 most loved.

A rating always wins: a show you follow and rated 3 stars is known but not loved.

Example: you rated show A 5 stars, follow show B without rating it, watched two episodes of show C, and rated show D 2 stars after watching all of it. Loved is A (1) and B (0.5). Known is A, B, C and D.

## When there's nothing to show
- With no ratings, follows or watches, both lists are empty. The makers page then says: "Rate shows 4 or 5 stars, or follow them, and this finds the people who made them." and does not call Catalog.
- The API always answers 200.

## API
`GET /api/v1/me/loved` on Analytics.API. Signed in. No parameters.

- 200 with the body below; 401 signed out; 404 while the `makers-for-you` flag is off for the caller (including a Free plan).

```json
{
  "loved": [ { "showId": "…", "weight": 1 }, { "showId": "…", "weight": 0.5 } ],
  "known": [ "…", "…", "…" ]
}
```

The makers page posts this body unchanged to `POST /api/v1/makers/for-you` on Catalog.API, which reads at most 300 loved and refuses more than 5,000 known shows.

## In the code
- Rules: `src/TvTracker.InsightsEngine/Viewer/Reunions.cs` (`LoveWeight`, `Love`)
- Endpoint: `src/Services/Analytics/Analytics.API/Apis/LovedShowsApi.cs`; the loading is `ReunionsApi.LoveAsync` in `Apis/ReunionsApi.cs`
- Where it is used: `src/Clients/TvTracker.UI/Pages/MakersPage.razor` (client calls `AnalyticsClient.GetLovedShowsAsync`, then `CatalogClient.GetMakersForYouAsync`); `src/Services/Catalog/Catalog.API/Apis/MakersApi.cs`
- Tests: `tests/Analytics.UnitTests/ViewerInsightsTests.cs` (`Love_weights`), `tests/Analytics.IntegrationTests/ViewerInsightsApiTests.cs` (`Loved_shows_weigh_the_members_own_stars_follows_and_watches`)
