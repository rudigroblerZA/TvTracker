# What's next

Forecasts for a show that is still running: whether it is likely to come back, when the next season is likely to start, and how the next season is likely to rate. Each comes with how sure it is.

![What's next in the app](img/whats-next.png)

## Where to find it

The "What's next" card in the Insights section ("What the numbers say") of the show page, `/shows/{id}`. The forecasts also give the "Season N, likely" (or "Overdue") and "Coming back?" cards in the [highlights](highlights.md).

The same card also shows [Will you finish it?](will-you-finish-it.md), a per-viewer insight with its own page. The card appears when either has something to say.

## Who gets it

- Flag `forecasts`, on by default.
- Plans: Pro and Family (`"plans": "plus,family"` in `flagd.json`; `plus` is the key of the plan people see as "Pro"). On Free the card and the forecast highlights are hidden.
- Sign-in needed.

## What it shows

- **Coming back?** "Coming back? 91% of 120 comparable seasons got another one (rated 8.0-8.5 after their second season, first aired since 2020; 90% across the catalog). A weak signal: the catalog is mostly popular shows, which usually return."
- **Next season's start**: "Season 4 is likely around March 2027 (Nov 2026 to Sep 2027, from the show's past waits between seasons)." It starts "If it comes back, season 4…" when the renewal line is also shown. When the latest date has passed: an "Overdue" tag and "Season 4 would usually have started by September 2027: the wait is now longer than 9 in 10 forecasts like this allowed for."
- **Next season's rating**: "Season 4 is likely to rate about 8.5 (8.1 to 8.8 on TVmaze). Seasons tend to land near the last one, pulled towards the show's average."
- **Footnote**: "Forecasts are checked against the catalog's past seasons every hour; the ranges are where 8 in 10 of those checks landed."

## How it's worked out

`OutlookInsight` runs for shows that have not ended (status neither Ended nor Cancelled) and have at least one regular season. It uses three models in `ForecastModels`. Each run trains them on every show's season history and backtests them on it: the model replays the past, and what it got wrong becomes its range.

A **season record** is a regular season with its episode count, how many have aired, its first air time, its last aired air time and its rating (the average provider rating of its aired, rated episodes; null with fewer than 3 rated). A season is **complete** when every listed episode has aired.

The renewal and start-date forecasts are given only **between seasons**: the latest season is complete and no later season is announced. A season that is already scheduled is a fact, shown as the [next premiere](next-premiere.md) instead. The rating forecast is given whenever it qualifies.

### Next season's rating (`RatingForecaster`)

- Uses the show's complete, rated seasons. Needs `MinSeasons` = 3 of them, and at least one backtest case in the catalog.
- **Forecast** = 0.7 × the latest such season's rating + 0.3 × the average of all of them, rounded to 1 decimal. It is for the season after the latest complete rated one. No forecast if that next season is already complete (just unrated).
- **Range**: the 10th to 90th percentile of the backtest's errors (actual − predicted), added to the forecast. Errors are kept in three bands by how much the show's own seasons vary (standard deviation of its season ratings below 0.15, from 0.15, from 0.3; `SpreadBands`). A band with fewer than `MinCasesPerBand` = 50 cases uses the errors of all bands.
- **Example**: seasons rated 8.0, 8.2 and 8.6. Average 8.27. Forecast = 0.7 × 8.6 + 0.3 × 8.27 = 8.5. The spread is 0.25, the middle band. If that band's errors ran from −0.4 to +0.3, the range would be 8.1 to 8.8.

### Coming back? (`RenewalCohorts`)

- **Training.** Every complete season in the catalog is labelled: followed by another season (or a later one announced) counts as renewed; an ended show's last season as not renewed. A running show's latest season is left out, since that is what is being forecast.
- **Groups.** A season belongs to a group by three things:
  - rating band: the season's rating rounded down to a half point, kept between 6 and 9 ("rated under 6.5", "rated 8.0-8.5", "rated 9 or more");
  - point in the run: first season, second, third or fourth, five to seven seasons in, eight or more;
  - era, by the year the show's first season began: before 2015, 2015-2019, since 2020.
- **Forecast.** Take the latest season's most specific group that has at least `MinComparable` = 30 seasons: band + run + era, then band + run, then band alone. `Share` is the renewed share of that group (2 decimals), `Comparable` its size, `Basis` its description, `Overall` the renewed share of every labelled season.
- No outlook when the latest season has no rating, or no group reaches 30.

### Next season's start (`PremiereForecaster`)

- A **wait** is the number of days from one season's last aired episode to the next season's first episode. Negative waits are dropped.
- Needs `MinWaits` = 2 past waits, and at least one backtest case.
- **Likely date** = the latest season's last aired episode + the median of the show's last three waits.
- **Range**: backtest errors are kept as ratios of (actual wait + 30) / (predicted wait + 30) (`Offset` = 30 days). The 10th and 90th percentile ratios give `Earliest` = (predicted + 30) × low − 30 days and `Latest` = (predicted + 30) × high − 30 days after the season ended, never before it.
- **Overdue**: today is past `Latest`.
- **Example**: waits of 300, 340, 420 and 380 days. The median of the last three is 380, so the likely start is 380 days after the latest season ended. With ratios of 0.65 and 1.7 (about what the code comments report for the development catalog), the range is 237 to 667 days after.

## When there's nothing to show

- No outlook for ended or cancelled shows, or shows with no regular season.
- Each line needs its own minimum: 3 complete rated seasons for the rating; 2 past waits for the start date; a rated latest season and a group of 30 for the renewal.
- The renewal and start-date lines are absent while a season is airing or a later season is announced.
- When all three are null and there is no "Will you finish it?" answer, the card is absent. It is also absent with the `forecasts` flag off or on a plan without it.

## API

Part of `GET /api/v1/shows/{showId}/insights` (Analytics.API, signed in). `outlook` is null when no part qualifies; each part can be null:

```json
"outlook": {
  "nextSeasonRating": { "seasonNumber": 4, "rating": 8.5, "low": 8.1, "high": 8.8, "backtested": 1440 },
  "renewal": { "afterSeason": 3, "share": 0.91, "comparable": 120,
               "basis": "rated 8.0-8.5 after their third or fourth season, first aired since 2020", "overall": 0.9 },
  "nextSeason": { "seasonNumber": 4, "likely": "2027-03-14", "earliest": "2026-11-20", "latest": "2027-09-02",
                  "overdue": false, "backtested": 2280 }
}
```

`backtested` is how many past cases the model was checked against in this run. The endpoint itself is not limited by the `forecasts` flag or by plan; the UI hides the card.

## In the code

- `src/TvTracker.InsightsEngine/Shows/OutlookInsight.cs`: which forecasts a show gets.
- `src/TvTracker.InsightsEngine/Forecasts/ForecastModels.cs`: `RatingForecaster`, `RenewalCohorts`, `PremiereForecaster` and their constants.
- `src/TvTracker.InsightsEngine/Outlook.cs`, `RatingForecast.cs`, `RenewalOutlook.cs`, `PremiereForecast.cs`, `InsightSources.cs` (`SeasonRecord`, `SeasonHistory`).
- `src/Services/Analytics/Analytics.Worker/Insights/InsightSourcesLoader.cs` (season history query), `InsightsPipeline.cs` (logs each run's backtest summary).
- `src/Clients/TvTracker.UI/Components/ShowOutlookPanel.razor`, `InsightHighlights.razor`.
- Tests: `tests/Analytics.UnitTests/ForecastTests.cs`.
