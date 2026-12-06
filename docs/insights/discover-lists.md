# Discover

Ten ranked lists of shows across the whole catalog, each built from one rule: hidden gems, most consistent, rollercoasters, best finales, bingeable, weekend binges, fan favorites, worth your time, worth the wait and great endings. Each list exists overall and once per genre.

![Discover in the app](img/discover-lists.png)

## Where to find it

The Discover page, `/discover` (its own menu item, also linked from the foot of Insights). The lists are the tabs under the three pinned cards; the genre select (`aria-label="Genre"`) sits beside them. The chosen list and genre are in the address, so a list can be shared: `/discover?list=bingeable&genre=Drama`. The first list (hidden gems) and "All genres" are left out of the address.

## Who gets it

- **Sign-in:** needed. A visitor sees "Sign in to discover hidden gems, bingeable shows, fan favorites and more."
- **Flag:** the lists themselves have none, and every plan has them.
- **Three tabs follow other features' flags** in the UI: Worth your time shows only while `worth-it` is on, Worth the wait while `gets-good` is on, Great endings while `endings` is on. All three flags are on by default and are not limited to a plan. The API serves all ten lists whatever the flags say; only the tabs are hidden.

## What it shows

- **Tabs:** one per list, in this order: Hidden gems, Most consistent, Rollercoasters, Best finales, Bingeable, Weekend binges, Fan favorites, Worth your time, Worth the wait, Great endings.
- **Description:** one line under the tabs saying what the list is.
- **Up to 30 shows,** numbered, best first. Each has its poster, its title (a link to the show page) and a detail line.
- **Detail line:** "Show rated 8.4" (the catalog provider's rating, TVmaze's, 0-10) followed by the list's own figure:

| List | Figure on the line |
| --- | --- |
| Hidden gems | none beyond the show's rating |
| Most consistent, Rollercoasters | "Episode spread 0.21" |
| Best finales | "Finale rated 9.6", plus the finale's episode code and title as a link |
| Bingeable, Weekend binges | "33 h to watch it all" |
| Fan favorites | "★ 4.6 from … users" when the app's own users make it a favourite; nothing more when TVmaze's rating does |
| Worth your time | "Worth it: 87 / 100" |
| Worth the wait | "Gets good here: rated 0.6 higher from this episode on", plus that episode's code and title as a link |
| Great endings | "Finale rated 9.4" (no episode is named, so the finale isn't spoiled) |

- **Footer:** "Ratings from TVmaze and … users. Updated hourly."

## How it's worked out

Analytics.Worker rebuilds every list each hour from each show's finished insight document. Every list is made for all genres together (stored under genre `""`) and again for each genre any show has, keeping only shows with that genre. Each is ranked from 0 and cut to `ListLength` = 30.

Some terms the rules share:

- **Well rated** (`ShowInsightContext.WellRated`): the show has a provider rating, at least `MinRatedEpisodesForLists` = 5 aired episodes with a rating, and at least `MinRatedShareForLists` = 50% of its aired episodes rated. Sparsely rated shows get their episode ratings from a few devoted fans, so they are kept out of episode-based lists.
- **Spread** (`Consistency.Spread`): the sample standard deviation of the ratings of the show's aired, rated episodes, rounded to two decimals. It exists only with `MinRatedEpisodesForConsistency` = 20 rated episodes.
- **Popularity:** the provider's popularity figure for the show.
- **Followers:** how many of the app's users follow the show.

### Hidden gems (`hidden-gems`)

A show qualifies when all of these hold:

1. It has at least one aired episode.
2. Its rating is at least `HiddenGemMinRating` = 7.5.
3. Its popularity is below the cutoff. The cutoff is the popularity of the least popular show among the catalog's most popular `HiddenGemPopularShare` = 40%. The cutoff is taken over the whole catalog, also for a genre's list. With too few shows for 40% to be one show, nothing is too popular.
4. Fewer than `InsightRules.MinUsersToShow` = 5 users follow it.

Order: rating, highest first; ties go to the less popular show.

Example: in a catalog of 10 shows, 40% is 4 shows, so the cutoff is the 4th most popular show's popularity. A show rated 8.1 that ranks 7th by popularity and has 2 followers is a gem; the same show with 5 followers is not.

### Most consistent (`most-consistent`)

Well-rated shows that have a spread and are rated at least `MostConsistentMinRating` = 7.5 (so dull-but-steady shows don't top it). Order: smallest spread first; ties go to the higher rating.

### Rollercoasters (`rollercoasters`)

Well-rated shows that have a spread and are rated at least `RollercoasterMinRating` = 7.0. Order: largest spread first, then higher rating, then show id (spreads are rounded, so ties are common).

### Best finales (`best-finales`)

A list of season finales, not of shows; a show can appear twice.

1. Only well-rated shows contribute.
2. A season's finale counts when the season is a regular one (not specials), every listed episode has aired, the season has at least `SeasonSummary.MinRatedEpisodes` = 3 rated episodes, and the finale itself is rated. The finale is the last episode to air; episodes that aired together go by episode number.
3. Each finale gets the list score also used by [top episodes](top-episodes.md): the show's rating plus how far the finale's rating is above the mean of the show's rated episodes.
4. A show contributes its best `TopEpisodeLists.MaxEpisodesPerShow` = 2 finales by that score.

Order: score, highest first; ties go to the more popular show. The figure shown is the finale's own rating.

Example: a show rated 8.5 whose rated episodes average 8.2 has a finale rated 9.5. Its score is 8.5 + (9.5 − 8.2) = 9.8.

### Bingeable (`bingeable`)

Shows tagged `bingeable`. The tag needs all of:

- every regular season listed has fully aired, at least one has aired, and at least 3 regular episodes have aired (nothing left to wait for);
- at most `BingeableMaxEpisodesPerSeason` = 10 aired regular episodes per aired season on average;
- at most `BingeableMaxMinutes` = 3,000 minutes (50 hours) of aired regular episodes in all.

Order: rating, highest first (no rating counts as 0); ties go to the more popular show. The figure is the minutes to watch it all.

### Weekend binges (`weekend-binges`)

Shows tagged `weekend-binge`: nothing left to air (as above), and everything aired runs more than 0 and at most `WeekendBingeMaxMinutes` = 720 minutes (12 hours). Ordered like Bingeable.

### Fan favorites (`fan-favorites`)

Shows tagged `fan-favorite`: the app's users average at least `FanFavoriteMinStars` = 4.3 stars (shown only from `MinRatingsToShow` = 5 ratings), or the provider rates the show at least `FanFavoriteMinExternal` = 8.5.

Order: the app's own favourites (4.3★ or more) first, then by users' average stars, then provider rating, then popularity. The figure is the users' average when that is what qualified it, else 0 (and the page then shows only the provider's rating).

### Worth your time (`worth-your-time`)

Shows whose worth-it score has the verdict "worth it", which is a score of 75 or more out of 100. Order: score, highest first; ties (scores cap at 100) go to the more popular show.

### Worth the wait (`worth-the-wait`)

Slow starters that get clearly better. A show qualifies when:

1. Its "when it gets good" insight names a turn: the episode where a slow-starting show becomes good.
2. The rated episodes from the turn (it and the next nine) average at least `WorthTheWaitMinLift` = 0.4 above the rated episodes before it.
3. The show is rated at least `WorthTheWaitMinRating` = 7.5.

Order: most popular first. Ordering by the lift was tried and put thinly rated old shows at the top. The figure is the lift, and the entry names the turn episode.

### Great endings (`great-endings`)

Ended shows rated at least `GreatEndingsMinRating` = 7.5 whose landing verdict is "sticks the landing". That verdict means the finale rates at least 0.3 above the show's median episode and the final season is not 0.3 or more below the median season. A strong finale after a weak last season ("great finale") is not on this list. Order: most popular first, then finale rating. The figure is the finale's rating.

## When there's nothing to show

- A list with no shows (common for a narrow genre) reads "Nothing here yet." or "Nothing here yet for Drama."
- An unknown `list` in the address falls back to hidden gems; the API answers 404 for an unknown list name.
- A tab whose flag is off is not shown, and its `list` in the address falls back to hidden gems.

## API

Analytics.API, signed in.

`GET /api/v1/insights/discover/{list}?genre=&limit=`

- `list`: one of `hidden-gems`, `most-consistent`, `rollercoasters`, `best-finales`, `bingeable`, `weekend-binges`, `fan-favorites`, `worth-the-wait`, `great-endings`, `worth-your-time`. Anything else: 404.
- `genre`: a genre name; left out for the overall list. An unknown genre gives an empty list.
- `limit`: 1 to 30, default 20 (the page asks for 30).

Response `200`, a list in rank order:

```json
[
  {
    "showId": "…", "showTitle": "…", "posterUrl": "…",
    "showExternalRating": 8.4,
    "value": 0.6,
    "episodeId": "…", "seasonNumber": 1, "episodeNumber": 6, "episodeTitle": "…"
  }
]
```

`value` is the list's figure (see the table above). The episode fields are set only for best finales and worth the wait.

## In the code

- `src/TvTracker.InsightsEngine/Lists/DiscoveryLists.cs`: the rules, thresholds and ordering; `src/TvTracker.InsightsEngine/DiscoveryLists.cs`: the list names.
- `src/TvTracker.InsightsEngine/ShowTags.cs`, `Tags/ShowTagRules.cs`: the bingeable, weekend-binge and fan-favorite tags.
- `src/TvTracker.InsightsEngine/ShowInsightContext.cs`: `WellRated` and `ListScore`.
- `src/Services/Analytics/Analytics.Worker/Insights/Lists/DiscoveryList.cs`: gathers each show's candidate and stores the rows.
- `src/Services/Analytics/Analytics.API/Apis/InsightsApi.cs`: `GetDiscoveryAsync`.
- `src/Clients/TvTracker.UI/Pages/Discover.razor`: the page, tab labels, descriptions and detail lines.
- `tests/Analytics.UnitTests/DiscoveryListsTests.cs`, `tests/Analytics.IntegrationTests/InsightListsApiTests.cs`.
