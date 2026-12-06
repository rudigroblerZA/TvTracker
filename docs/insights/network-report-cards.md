# Network report cards

A card for every network and streaming service with enough shows in the catalog: how its shows rate, how its ended shows end, how often a season is followed by another, and how long it keeps viewers waiting. Each figure is set against the whole catalog.

![Network report cards in the app](img/network-report-cards.png)

## Where to find it

`/networks`, linked from the tools at the foot of the Discover page ("Network report cards"). The cards are `article.network-card` elements inside `div.network-cards`; the sort chips are in `nav[aria-label="Sort by"]`.

## Who gets it

- **Flag:** `network-reports`, on by default.
- **Plans:** Pro and Family (plan keys `plus` and `family` in `flagd.json`). On Free the page is "not available" and the endpoint answers 404. While the `plans` flag is off, nothing is limited by plan.
- **Sign-in:** needed. A visitor sees "Sign in to compare networks and streamers."
- **Logos, prices and "You have it"** on the cards need the `your-services` flag as well (on by default, Pro and Family). The cards stand without them.

## What it shows

**Sort chips:** Most shows (the default), Best endings, Most renewals, Shortest waits, Best rated. Networks without the figure being sorted on go last.

**Each card:**

- **Name,** with the service's logo and a "You have it" tag when the network's service is one the viewer picked in [Your services](your-services.md).
- **Price line,** when the network maps to a known service: "On Paramount+ · from $8.99 a month · free over the air in the US". The "On …" part is left out when the service has the network's own name. A service with no known price shows its note or "Price unknown"; a free one its note or "Free".
- **Summary:** "42 shows · 30 ended · rated 7.4 on average".
- **Ends strongly:** the share of judged endings that are strong, "of N endings", and the catalog's share.
- **Fizzles out:** the share of judged endings that fizzle, shown only when above zero.
- **Seasons that come back:** the share of decided seasons that were followed by another, and the catalog's.
- **Typical wait between seasons:** the median wait, as days under 60 days and as months (days ÷ 30.4, rounded) from there, and the catalog's.
- **Drops whole seasons at once:** the share of its shows whose latest season dropped at once, shown only from 10%.
- **Best rated:** up to three shows with their ratings.
- **Great endings:** up to three shows that stick the landing, each with its finale's rating.

**Colour:** Ends strongly, Seasons that come back and the wait turn green when clearly better than the catalog and red when clearly worse. "Clearly" means a difference of at least 5 percentage points or 10% of the figure compared against, whichever is larger. For the wait, shorter is better.

**Footnote** (with the service directory): "Prices are estimates: the cheapest US plan a month (with ads where there are any), checked October 2026 (source). Check the service before you sign up."

## How it's worked out

Analytics.Worker rebuilds the cards every hour. Everything comes from the catalog provider's data (TVmaze) and the shows' insight documents; no figure is about the app's users.

**Which networks.** Shows are grouped by network name; names that differ only by case or outer spaces are one network, under the first show's spelling. A network gets a card with at least `NetworkReports.MinShows` = 5 catalog shows. One more report, named `*`, covers every show in the catalog (including those with no network): the baseline.

**Shows, ended, average rating.** Counts of the network's shows and of those that have ended; the mean of the provider's ratings of its rated shows, rounded to two decimals.

**Endings.** Uses each show's landing verdict ("does it stick the landing?"), which exists only for ended shows with enough rated episodes to judge the final season.

- Judged: shows with a verdict.
- Ends strongly: verdicts "sticks the landing" or "great finale", over judged.
- Fizzles out: verdict "fizzles", over judged.
- The API also carries "as it ran" and "weaker" ("weaker last season" or "finale lets it down") counts.
- Needs at least `MinJudged` = 3 judged shows, else the card has no endings rows.

**Renewals.** A season counts once its fate is known:

- for an ended show, every aired season is decided;
- for a running show, every aired season that a later one (listed or announced) follows is decided; its latest season is still open.

Renewed seasons are those followed by another. "Seasons that come back" is renewed ÷ decided, with at least 3 decided seasons. The provider has no "cancelled" status, so "over after one season" can't be told from a limited series and is not reported.

**Waits.** For each pair of consecutive aired seasons of a show: the days from the earlier season's last aired episode to the later season's first, when greater than zero. The card shows the median over all the network's waits, rounded to whole days, with at least 3 waits.

**Drops at once.** The share of the network's shows tagged "drops at once": the latest fully aired regular season (three or more episodes) came out on one day, or in at most `ShowTags.MaxDropDays` = 3 release days with two or more episodes per day on average.

**Best rated.** The network's rated shows by rating, ties to the more popular, top `MaxShows` = 3.

**Great endings.** Shows whose verdict is "sticks the landing" only (the same shows as Discover's Great endings list, without its 7.5 rating bar), best finale rating first, top 3. This is narrower than "Ends strongly", which also counts a great finale after a weak last season.

The baseline carries no show lists.

Example: a network has 12 shows, 8 ended. Six ended shows have a verdict: 3 stick the landing, 1 great finale, 1 as it ran, 1 fizzles. Ends strongly is 4 ÷ 6 = 67% "of 6 endings"; Fizzles out is 17%. If the catalog's share is 40%, the difference is 27 points, more than the 5-point minimum, so 67% is green. Its ended shows aired 20 seasons and its running shows have 9 aired seasons already followed by another: 29 decided. With 21 of them followed by another season, Seasons that come back is 72%.

## When there's nothing to show

- No network has five shows yet, or nothing has been computed: "Nothing yet: report cards are worked out hourly, for networks with five or more shows here."
- A card leaves out any row whose minimum isn't met (fewer than 3 judged endings, decided seasons or waits), and the Best rated or Great endings line when empty.
- Flag off or not on the viewer's plan: the page shows "not available" and does not call the API.

## API

Analytics.API, signed in.

`GET /api/v1/insights/networks`

- No parameters. `404` while `network-reports` is off for the caller.
- Response `200`: `{ "baseline": NetworkReport | null, "networks": [NetworkReport] }`, networks with the most shows first, then by name.

```json
{
  "network": "HBO",
  "computedAtUtc": "2026-12-06T10:00:00Z",
  "shows": 12, "ended": 8, "averageRating": 7.9,
  "endings": { "judged": 6, "sticks": 4, "asItRan": 1, "weaker": 0, "fizzles": 1 },
  "renewals": { "decided": 29, "renewed": 21 },
  "medianWaitDays": 420, "waits": 17,
  "dropsAtOnce": 0.08,
  "best": [ { "showId": "…", "title": "…", "posterUrl": "…", "rating": 9.1 } ],
  "greatEndings": [ { "showId": "…", "title": "…", "posterUrl": "…", "rating": 9.6 } ]
}
```

`endings.sticks` includes great finales. `endings`, `renewals`, `medianWaitDays` and `averageRating` can be null. In `greatEndings`, `rating` is the finale's.

The logos, prices and the viewer's own services come from `GET /api/v1/networks/services` and `GET /api/v1/me/services`, described under [Your services](your-services.md).

## In the code

- `src/TvTracker.InsightsEngine/Lists/NetworkReports.cs`: what a card takes from a show and how a report is made; `NetworkReports.cs`: `MinShows`, `MinJudged`, the baseline's name.
- `src/TvTracker.InsightsEngine/NetworkReport.cs`, `NetworkEndings.cs`, `NetworkRenewals.cs`, `NetworkShow.cs`: the result types.
- `src/Services/Analytics/Analytics.Worker/Insights/Lists/NetworkReportList.cs`: stores one row per network and the baseline.
- `src/Services/Analytics/Analytics.API/Apis/NetworkReportsApi.cs`: the endpoint.
- `src/Clients/TvTracker.UI/Pages/NetworksPage.razor`: the page, sorting, colours and wording.
- `src/TvTracker.IntegrationEvents/NetworkServices.cs`: which service a network's shows are on, and prices.
- `tests/Analytics.UnitTests/NetworkReportsTests.cs`, `tests/Analytics.IntegrationTests/InsightListsApiTests.cs`.
