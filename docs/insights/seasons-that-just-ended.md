# Seasons that just ended

A list of the seasons across the catalog that finished in the last few weeks, each with a verdict: how it rated against the show's other seasons, how its finale did, and how many viewers here finished it.

![Seasons that just ended in the app](img/seasons-that-just-ended.png)

## Where to find it

The "Seasons that just ended" section of the Insights page, `/insights` (`aria-labelledby="verdicts-title"`), above the premieres. The same verdict for one show is the first highlight on its show page; this page documents the list.

## Who gets it

- **Flag:** `season-verdict`, off by default. Not limited to a plan.
- **Sign-in:** needed.

## What it shows

Under the heading: "How each did against the show's other seasons, a few days after its finale."

One line per season, newest finale first, at most 20:

- **Show title** (a link to the show page), then "season N, ended 5 days ago".
- **Headline,** from the verdict:

| Verdict | Headline | Colour |
| --- | --- | --- |
| best yet | "Its best season yet" | good |
| above | "One of its better seasons" | good |
| in line | "As good as the others" | neutral |
| below | "One of its weaker seasons" | warning |
| weakest yet | "Its weakest season yet" | warning |
| first season | "First season" | neutral |
| unranked | "Rated 8.2" | neutral |

- **Details,** joined with " · ": "Rated 8.6" (the season's rating), "others 8.1" (the median of the other seasons, when there are any to compare), "finale a high point" or "finale below the season" (nothing when the finale is in line), and "12 of 20 here finished it" (only with 5 or more viewers who started).

No episode titles are shown, so the list is free of spoilers.

## How it's worked out

Each show's verdict is worked out hourly by Analytics.Worker (`SeasonVerdictInsight`) and stored in the show's insight document. The list reads those documents. All ratings are the catalog provider's (TVmaze's) episode ratings.

**Which season.** The latest regular season (not specials) with:

- every listed episode aired, and at most `MaxEpisodes` = 60 episodes (longer "seasons" are a daily show's year);
- a finale that aired between `SeasonVerdict.From` = 3 days and `SeasonVerdict.Until` = 45 days ago;
- at least 3 rated episodes (`SeasonSummary.MinRatedEpisodes`);
- no later season with an aired episode.

**Is it really over?** The provider lists a weekly show's next episode only a few days ahead, so "every listed episode aired" isn't enough. A season is ready for a verdict:

- 3 days after the finale, when the show has ended, a later season is listed or announced, or the season (of more than one episode) came out on a single day;
- otherwise once it has been quiet for twice its usual gap between episodes (the median gap, ignoring gaps under half a day), and never less than `MinQuiet` = 7 days. For a weekly show that is 14 days after the finale;
- never, for a one-episode season with none of those signals.

**Season rating.** The mean of the season's rated episodes.

**Verdict against the other seasons.** "Other seasons" are the show's other regular seasons with at least 3 rated episodes. With their median, and `Margin` = 0.3:

1. No other season to compare: "first season" if no earlier regular season aired, else "unranked".
2. With at least `MinComparedForRecord` = 2 others and every one of them rated lower: "best yet"; every one rated higher: "weakest yet". A tie with any other season prevents both.
3. Rating at least 0.3 above the others' median: "above". At least 0.3 below: "below".
4. Otherwise "in line".

**Finale.** The finale is the last episode to air (episodes that aired together go by number). Rated at least 0.3 above the season's rating it is "strong"; at least 0.3 below, "weak"; else in line. No finale rating, no finale verdict.

**Viewers.** "Started" is the app's users who watched any episode of the season; "finished" is those who watched the finale. Both are hidden below `InsightRules.MinUsersToShow` = 5 who started.

**The list.** Every stored verdict whose finale aired within the last 45 days, newest finale first, cut to the limit. The 45 days are checked again when reading, so a stalled worker doesn't leave old seasons listed. The answer is cached for 5 minutes.

Example: a show's season 4 ended 16 days ago (weekly, no season 5 announced, so it became ready at 14 days). Its episodes average 8.6. Seasons 1 to 3 rated 8.0, 8.1 and 8.4: all lower, and there are three of them, so the verdict is "best yet". The finale is rated 9.1, which is 0.5 above 8.6: "strong". 20 users watched some of it and 12 watched the finale. The line reads "Its best season yet · Rated 8.6 · others 8.1 · finale a high point · 12 of 20 here finished it".

## When there's nothing to show

- No season has a verdict in the window: the whole section, heading included, is left out.
- The flag is off: the page doesn't ask for the list, and the endpoint answers 404.
- The call fails: the section is hidden; the rest of Insights still loads.

## API

Analytics.API, signed in.

`GET /api/v1/insights/season-verdicts?limit=`

- `limit`: 1 to 50, default 20.
- `404` while `season-verdict` is off for the caller.

Response `200`:

```json
[
  {
    "showId": "…",
    "title": "…",
    "verdict": {
      "number": 4, "episodes": 10,
      "finaleAiredAtUtc": "2026-11-20T02:00:00Z",
      "rating": 8.6, "ratedEpisodes": 10,
      "verdict": "best-yet",
      "othersMedian": 8.1, "seasonsCompared": 3, "seasonsHigher": 0, "seasonsLower": 3,
      "finaleRating": 9.1, "finale": "strong",
      "started": 20, "finished": 12,
      "readyAtUtc": "2026-12-04T02:00:00Z"
    }
  }
]
```

`verdict.verdict` is one of `best-yet`, `above`, `in-line`, `below`, `weakest-yet`, `first-season`, `unranked`; `verdict.finale` is `strong`, `in-line` or `weak` (`SeasonVerdicts` and `FinaleVerdicts` in `TvTracker.IntegrationEvents`). `othersMedian`, `finaleRating`, `finale`, `started` and `finished` can be null.

## In the code

- `src/TvTracker.InsightsEngine/Shows/SeasonVerdictInsight.cs`: the rules.
- `src/TvTracker.InsightsEngine/SeasonVerdict.cs`: the result and the 3-day and 45-day window.
- `src/Services/Analytics/Analytics.API/Apis/SeasonVerdictsApi.cs`: the list endpoint and its cache.
- `src/Clients/TvTracker.UI/Pages/Insights.razor`: the section; `Components/SeasonVerdictText.cs`: headline, colour and details.
- `tests/Analytics.UnitTests/ShowInsightTests.cs`, `tests/Analytics.IntegrationTests/InsightListsApiTests.cs`.
