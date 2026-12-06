# Top episodes

The best single episodes in the catalog, overall or within one genre: great episodes of shows that are themselves well regarded.

![Top episodes in the app](img/top-episodes.png)

## Where to find it

The "Top episodes" section of the Insights page, `/insights`, with a genre select beside the heading (`aria-label="Genre"`).

## Who gets it

- **Sign-in:** needed. Insights shows "Sign in to see insights: upcoming premieres, top episodes and more." to a visitor.
- **Flag:** none. Every plan has it.

## What it shows

A numbered list of 20 episodes, best first. Each line has:

- **Show title,** a link to the show page.
- **Episode code and title,** such as S05E14, a link to the episode page.
- **Rating:** the catalog provider's (TVmaze's) rating of the episode, 0-10.
- **Stars from the app's users,** after the rating, only when at least 5 users rated the episode.

The genre select narrows the list to shows with that genre. Under the lists: "Ratings from TVmaze and … users. Updated hourly."

## How it's worked out

Analytics.Worker rebuilds the lists every hour.

1. **Only well-rated shows contribute** (`ShowInsightContext.WellRated`): the show has a provider rating, at least `MinRatedEpisodesForLists` = 5 aired episodes with a rating, and at least `MinRatedShareForLists` = 50% of its aired episodes rated. A sparsely rated show's episode ratings come from a few devoted fans (episodes averaging 9.7 for a show rated 6.4), which would otherwise top every list.
2. **Each show offers its two best episodes** (`TopEpisodeLists.MaxEpisodesPerShow` = 2): its aired episodes with the highest provider ratings, specials included. One show can't fill a list.
3. **Each episode gets a list score** (`ShowInsightContext.ListScore`):

   `score = show rating + (episode rating − mean rating of the show's rated aired episodes)`

   The provider gives no vote counts, so a raw episode rating from a handful of voters would win. The score rewards an episode for standing above its own show's usual level, and adds the show's overall standing.
4. **Order:** score, highest first; ties go to the more popular show (the provider's popularity figure).
5. **One list overall and one per genre** any contributing show has, each cut to `TopEpisodesPerList` = 50.

The rating printed on the line is the episode's own rating, not the score, so the list is not always in order of the printed number.

Example: Show A is rated 8.6 and its rated episodes average 8.4; its best episode is rated 9.6, so it scores 8.6 + (9.6 − 8.4) = 9.8. Show B is rated 7.2 with episodes averaging 7.9; its best episode is rated 9.8 and scores 7.2 + (9.8 − 7.9) = 9.1. Show A's episode ranks first although Show B's is rated higher.

The app's users' stars for an episode are shown only from `InsightRules.MinRatingsToShow` = 5 ratings, so no one's rating can be singled out. They play no part in the order.

## When there's nothing to show

- No list for the chosen genre, or nothing computed yet: "No rated episodes yet."
- While loading: "Loading…".

## API

Analytics.API, signed in.

`GET /api/v1/insights/top-episodes?genre=&limit=`

- `genre`: a genre name; left out for the overall ranking. An unknown genre gives an empty list.
- `limit`: 1 to 50, default 20.

Response `200`, a list in rank order:

```json
[
  {
    "episodeId": "…", "showId": "…", "showTitle": "…", "posterUrl": "…",
    "seasonNumber": 5, "episodeNumber": 14, "title": "…",
    "airsAtUtc": "2013-09-15T01:00:00+00:00",
    "rating": { "external": 9.8, "ours": 4.9, "ourCount": 12 }
  }
]
```

`rating.ours` is null below 5 ratings; `ourCount` is then 0.

## In the code

- `src/TvTracker.InsightsEngine/Lists/TopEpisodeLists.cs`: candidates, order, list length.
- `src/TvTracker.InsightsEngine/ShowInsightContext.cs`: `WellRated`, `ListScore`, `OurEpisodeRatings`.
- `src/Services/Analytics/Analytics.Worker/Insights/Lists/TopEpisodesList.cs`: stores the rows.
- `src/Services/Analytics/Analytics.API/Apis/InsightsApi.cs`: `GetTopEpisodesAsync`.
- `src/Clients/TvTracker.UI/Pages/Insights.razor`: the section.
- `tests/Analytics.UnitTests/TopEpisodeListsTests.cs`, `tests/Analytics.IntegrationTests/InsightListsApiTests.cs`.
