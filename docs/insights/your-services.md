# Your services

Pick the streaming services you pay for and see what each one costs per hour you actually watched on it, and whether the shows you follow give you a reason to keep it.

![Your services in the app](img/your-services.png)

## Where to find it

`/services`, linked from the top of [Network report cards](network-report-cards.md) (`/networks`). The page links back with "← Network report cards".

## Who gets it

- **Flag:** `your-services`, on by default.
- **Plans:** Pro and Family (plan keys `plus` and `family` in `flagd.json`). Two things enforce it:
  - the flag's plan rule: on Free the page is "not available" and the endpoints answer 404;
  - the plan limit `PlanLimits.TrackServices` (false on Free, true on Pro and Family): where the flag is on for a Free account, the page shows "Keeping your services is part of Pro and Family." with a link to the plans, and saving or asking for the report answers 403.
- While the `plans` flag is off, nothing is limited by plan.
- **Sign-in:** needed. A visitor sees "Sign in to see what your streaming services cost you."

## What it shows

**Totals panel:**

- **Monthly total:** "$30.97 a month", the sum of the picked services with a known price.
- **Hours:** "14 h watched in 30 days", across the picked services.
- **Overall cost per hour:** "$2.21 an hour, all together", when both the total and the hours are above zero.
- **Unknown prices:** "One of your services has no known price, so it isn't in the total."

**One card per picked service,** most watched first:

- **Verdict line:**

| Verdict | Line | Colour |
| --- | --- | --- |
| `value` | "Good value: $1.80 an hour" | good |
| `pricey` | "Pricey: $2.25 an hour" | warning |
| `quiet` | "Nothing watched lately, but your shows are coming" | neutral |
| `pause` | "Could pause: nothing watched, nothing coming" | bad |
| `free` | "Free, so nothing to weigh" | neutral |
| `unpriced` | "No known price, so no cost per hour" | neutral |

- **Facts:** "$8.99 a month · 5 h watched" (or "Free", or "Price unknown").
- **Watched:** up to five shows watched on it in the window, with the time on each, most first.
- **Coming:** up to five followed shows with episodes on it in the next 30 days, each "from 12 Dec", soonest first.

**Not on your services:** services you haven't picked that have episodes of shows you follow in the next 30 days, with their price and those shows.

**What you pay for:** a checkbox per service in the directory, with its logo and price ("from $8.99 a month", a note such as "UK; free with ads", or "Price unknown"), and a Save button. Beside it: "Prices: the cheapest US plan a month, checked October 2026."

## How it's worked out

Computed on request by Analytics.API from the viewer's own watches and follows.

**A show's service** is its network's, from a hand-kept table (`NetworkServices`): 20 services, and the catalog network names that map to each. US broadcast networks map to the service their shows stream on (CBS to Paramount+, NBC to Peacock, ABC, FX and FOX to Hulu). A show whose network isn't in the table belongs to no service and is left out of the report.

**Prices** are estimates: the US list price of each service's cheapest plan a month (with ads where offered), checked by hand in October 2026 (`NetworkServices.PricesAsOf`). A price of 0 means free to watch; no price means unknown (MGM+, discovery+, BBC iPlayer, Tencent Video).

**Watched.** The viewer's watches from the last `ServicesReport.WindowDays` = 30 days, grouped by show: episodes counted, runtimes summed (an episode with no runtime adds 0 minutes). Bulk marks are left out: `ShowFactRules.BulkMark` = 8 or more episodes of one show marked at the same moment say when the episodes were marked, not when they were watched.

**Coming.** Regular episodes (not specials) of followed shows airing after now and within the next 30 days, per show, with the first of them.

**Per service:**

1. Minutes: the sum over its watched shows.
2. Cost per hour: monthly price ÷ (minutes ÷ 60), rounded to cents. Only when the price is above 0 and something was watched.
3. Verdict:
   - no price: `unpriced`;
   - price 0: `free`;
   - nothing watched: `quiet` when a followed show has episodes coming on it, else `pause`;
   - otherwise `pricey` when the cost per hour is above `PriceyPerHour` = $2 (about a rental's price), else `value`.

**Lists.** Picked services are ordered by minutes watched, most first. "Not on your services" takes every service some watched or coming show is on, drops the ones picked, keeps those with something coming, and orders them by how many shows are coming.

Example: Netflix is $8.99 a month. Five hours watched on it in the last 30 days is $8.99 ÷ 5 = $1.80 an hour: good value. Four hours is $2.25 an hour: pricey. Nothing watched, with a followed Netflix show back in two weeks: quiet. Nothing watched and nothing coming: could pause. Marking 10 episodes of a Netflix show as watched in one go adds nothing to its hours.

## When there's nothing to show

- No services picked yet: the totals read $0.00 and "Pick your services below to see what each one costs you."
- "Not on your services" is left out when no unpicked service has a followed show coming.
- A Free account with the flag on sees the plan note in place of the report and the picker. Services saved before a downgrade are kept but can't be changed.
- Flag off or not on the viewer's plan: the page shows "not available".

## API

Analytics.API, signed in. Every route answers `404` while `your-services` is off for the caller.

`GET /api/v1/networks/services`: the directory.

```json
{
  "pricesAsOf": "October 2026",
  "pricesSource": "https://stream-wiser.com/prices",
  "services": [
    { "key": "netflix", "name": "Netflix", "monthlyUsd": 8.99, "note": "Standard with ads; $19.99 without", "logo": "data:image/png;base64,…", "networks": ["Netflix"] }
  ]
}
```

`logo` is the service's site icon as a `data:` URI, fetched by the server and kept for a week; null when it couldn't be fetched.

`GET /api/v1/me/services`: `{ "plan": "plus", "allowed": true, "services": ["netflix", "hulu"] }`. `allowed` is whether the caller's plan lets them keep services.

`PUT /api/v1/me/services` with `{ "services": ["netflix"] }` replaces the caller's services and returns the same shape.

- `400` validation problem when `services` is missing ("Services is required (an empty list for none).") or names an unknown key ("Unknown service: x.").
- `403`, problem type `plan-limit`, when the plan doesn't allow it.

`GET /api/v1/me/services/report`

- `403`, problem type `plan-limit`, when the plan doesn't allow it.
- Response `200`:

```json
{
  "windowDays": 30,
  "monthlyUsd": 21.48,
  "unknownPrices": 0,
  "minutes": 840,
  "services": [
    {
      "key": "netflix", "name": "Netflix", "monthlyUsd": 8.99,
      "minutes": 300, "costPerHour": 1.80, "verdict": "value",
      "watched": [ { "showId": "…", "title": "…", "minutes": 300, "episodes": 6, "nextAirsAtUtc": null } ],
      "coming": [ { "showId": "…", "title": "…", "minutes": 0, "episodes": 3, "nextAirsAtUtc": "2026-12-12T08:00:00+00:00" } ]
    }
  ],
  "missing": [],
  "pricesAsOf": "October 2026"
}
```

`missing` has the same shape as `services`.

## In the code

- `src/TvTracker.InsightsEngine/Viewer/ServicesReport.cs`: the window, cost per hour, verdicts and ordering.
- `src/TvTracker.IntegrationEvents/NetworkServices.cs`: the services, their prices and the networks on each.
- `src/TvTracker.InsightsEngine/Facts/ShowFactRules.cs`: `BulkMark` and `BulkMarks`.
- `src/Services/Analytics/Analytics.API/Apis/ServicesApi.cs`: the four endpoints, the logos, the plan check.
- `src/TvTracker.IntegrationEvents/Plans.cs`: `PlanLimits.TrackServices`.
- `src/Clients/TvTracker.UI/Pages/YourServicesPage.razor`: the page and its wording.
- `tests/Analytics.IntegrationTests/ServicesApiTests.cs`, `tests/UI.UnitTests/Pages/YourServicesPageTests.cs`.
