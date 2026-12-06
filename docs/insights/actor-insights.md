# Insights (person page)

What the catalog's shows say about an actor: how their shows rate, their best-rated show, the years their shows aired, who they keep working with, and how many people here follow their shows.

![Insights (person page) in the app](img/actor-insights.png)

## Where to find it

The "Insights" section (`section.insights`, heading "Insights") on a person's page, `/people/{id}`. The README calls it "actor insights".

## Who gets it

- **Flag:** none. Every plan has it.
- **Sign-in:** needed; the section isn't asked for when signed out.

## What it shows

**Tiles:**

- **Average rating:** "7.9 average TVmaze rating of their shows". Left out when none of their shows is rated.
- **Best rated:** the show's title (a link), "best rated · 9.2 · as Kim Wexler". Shown only when they have more than one show and the best one is rated.
- **Years:** "2009–2022", or one year when both are the same: "years their shows aired".
- **Followers:** "37 … users follow their shows". Shown only from 5 followers.

**Frequent co-stars:** up to six actors, each a link to their page, with "3 shows together:" and those shows as links.

**Footer:** "From the shows in the catalog and TVmaze ratings. Updated hourly."

## How it's worked out

Analytics.Worker rebuilds the insights every hour, for every actor who has a person id in the catalog.

1. **Their shows.** Every catalog show they have a cast credit in, counted once each, most popular first. Credits without a person id, and credits on shows not in the catalog, are left out.
2. **Average rating.** The mean of the catalog provider's (TVmaze's) ratings of their rated shows, rounded to two decimals.
3. **Best show.** The rated show with the highest rating, with the character they play in it.
4. **Years.** The first year is the year the earliest of their shows first aired; the last is the year of the latest aired episode of any of their shows. These are the shows' runs, not the years the actor appeared.
5. **Frequent co-stars.** Another actor counts when the two are credited in at least `PeopleInsights.MinSharedShows` = 2 of the same shows. Order: most shared shows first, then the co-star's best billing among those shows. Top `CoStarsPerPerson` = 6. Each shared show carries the co-star's character.
6. **Followers.** The number of distinct users of the app who follow at least one of their shows. Hidden below `InsightRules.MinUsersToShow` = 5, so no one's follows can be singled out.

Example: an actor is in three catalog shows, rated 8.8, 7.4 and unrated, which ran 2008–2013, 2015–2022 and 2024. The average is (8.8 + 7.4) ÷ 2 = 8.1, the best show is the one rated 8.8, and the years read "2008–2024". Another actor is in two of those three shows, so they are a frequent co-star with "2 shows together". Four users follow one of the shows and three others follow another: seven followers, which is shown.

## When there's nothing to show

- The person has no cast credit in a catalog show (a creator who never acted, say): the endpoint answers 404 and the section is left out.
- Each tile is left out when its figure is missing, and the co-stars list when no one shares two shows.
- The call fails: the section is hidden; the rest of the person page still works.

## API

Analytics.API, signed in.

`GET /api/v1/people/{personId}/insights`

- `404` for a person without insights.
- Response `200`, the stored document:

```json
{
  "personId": "…", "name": "…", "computedAtUtc": "2026-12-06T10:00:00Z",
  "showCount": 3,
  "averageShowRating": 8.1,
  "bestShow": { "showId": "…", "title": "…", "posterUrl": "…", "rating": 8.8, "character": "…" },
  "firstYear": 2008, "lastYear": 2024,
  "frequentCoStars": [
    { "personId": "…", "name": "…", "sharedShows": [ { "showId": "…", "title": "…", "posterUrl": "…", "rating": 8.8, "character": "…" } ] }
  ],
  "followers": 7
}
```

`averageShowRating`, `bestShow`, `firstYear`, `lastYear` and `followers` can be null.

## In the code

- `src/TvTracker.InsightsEngine/Lists/PeopleInsights.cs`: the rules.
- `src/TvTracker.InsightsEngine/PersonInsights.cs`, `PersonShow.cs`, `CoStar.cs`: the result types.
- `src/Services/Analytics/Analytics.Worker/Insights/Lists/PersonInsightsList.cs`: gathers each show's run and stores one row per actor.
- `src/Services/Analytics/Analytics.API/Apis/InsightsApi.cs`: `GetPersonInsightsAsync`.
- `src/Clients/TvTracker.UI/Components/PersonInsightsPanel.razor`, on `Pages/PersonPage.razor`.
- `tests/Analytics.UnitTests/PeopleInsightsTests.cs`.
