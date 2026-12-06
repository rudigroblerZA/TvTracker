# Call it

Predict what a show's next season will rate before it premieres. When the season is over, see how close you were and whether you beat the app's forecast model.

![Call it in the app](img/call-it.png)

## Where to find it
- **Your record:** the page `/calls`, linked from Insights (the "Call it" card).
- **Making a call:** the "Call it" card in the insights panel of a show's page (`/shows/{id}`), between the endings card and the outlook card.

## Who gets it
- Feature flag `call-it`, on by default.
- Every plan (Free, Pro, Family): the flag has no plan rule.
- Sign-in needed. Signed out, `/calls` shows "Sign in to call your shows' next seasons."
- While the flag is off the page shows "not available", the card is not drawn, and the API answers 404.

## What it shows
**On a show's page (the card):**
- Before you call: "What will season N rate on TVmaze? Make your call before it premieres…", a slider from 5 to 10 in steps of 0.1 (starting at 8.0), and a "Call it" button.
- After you call: "Your call for season N: 8.4", then "the model says 8.0 (7.6 to 8.4)" when the model has a forecast for that season, and "everyone: 8.2 from 12 calls" when at least 5 people have called it. "Change" and "Take back" links.
- When it locks: "Locks when it premieres on {date}." or "No premiere date yet; it locks when one airs."
- Your earlier calls on the show, one line each.

**On `/calls`:**
- **You against the model.** Calls scored, your average miss, the model's average miss, and "W–L calls won against it". Shown once a call is scored.
- **Your calls.** Each call in one line. Open: "Season 3: you called 8.4, the model 8.0." with "Locks 12 Jan." or "No premiere date yet." Airing: "Season 3 is airing: you called 8.4, the model 8.0. Scored when it's over." Scored: "Season 3 rated 8.25: you called 8.4 (off by 0.15), the model 8.0. You beat the model." (or "The model was closer." or "A tie with the model.").
- **Shows you follow, to call next.** Up to 12 suggestions: "season 4, premieres 3 Mar 2027" or "season 4, no date yet". The call itself is made on the show's page.

## How it's worked out
**Which season can be called** (`Calls.OpenSeason`). Only shows that have not ended (status is not Ended or Cancelled). The open season is the one after the latest season with an aired regular episode; season 1 for a show that has not aired yet. As soon as a season's first episode airs, that season is no longer the open one, so its calls are locked: they can no longer be changed or taken back.

**What a call is** (`Calls.Accepts`, `Calls.Kept`). A rating from 1 to 10, kept to one decimal. (The slider on the page offers 5 to 10.) You have one call per season; calling again replaces it.

**No anchoring.** The model's forecast and everyone's average are returned only after you have called.
- The **model** is the show's next-season rating forecast from its insights document (rating, with a low and a high that form its 80% range), used only when it is for the open season. Its rating at the moment you call is kept with your call, because the forecast moves as the show airs. Changing your call stores the forecast as it stands then.
- The **crowd** is the average of everyone's calls on the season, yours included, to one decimal. It needs `InsightRules.MinUsersToShow` = 5 callers.

**A call's state** (`Calls.State`): "scored" once it has an actual rating; otherwise "airing" when the season's first dated episode has aired; otherwise "open".

**Scoring** (`Calls.SeasonScore`, run by `SeasonCallScorer` in Analytics.Worker after each insights run). A season is scored when both are true:
1. It is over: the show's season verdict is about this season, or a later season has an aired episode, or the show has ended.
2. It has at least `SeasonSummary.MinRatedEpisodes` = 3 aired regular episodes with a provider rating.

The actual rating is the average provider rating of those episodes, rounded to two decimals. Until both hold, the calls wait.

**Beating the model** (`Calls.Beat`). Your miss is |your call − actual| and the model's is |model − actual|, each rounded to two decimals. The smaller miss wins; equal misses are a tie. A call with no stored model rating is scored but has no winner.

Example: you called 8.4 and the model said 8.0. The season's rated episodes average 8.25. Your miss is 0.15, the model's 0.25: you beat the model.

**Your record** (`Calls.Record`), over scored calls: `scored` is how many; `averageMiss` is your mean miss; `modelAverageMiss` is the model's mean miss over the calls it had a forecast for; `beatModel` and `modelWon` count wins each way (ties count for neither).

**Order of your calls** (`Calls.Ordered`): airing first, then open, then scored; within each, the soonest premiere first.

**Suggestions** (`Calls.Suggestions`): for each show you follow that has not ended and has aired something, its open season, unless you have called it already. Seasons with a premiere date come first, soonest first; then the rest by the show's popularity. At most `MaxSuggestions` = 12.

## When there's nothing to show
- **The card** is not drawn when the show has ended and you never called it (the API answers 404), or when the call cannot be loaded.
- For an ended show you did call, the card shows only your past calls.
- **`/calls`** with no calls and no suggestions: "Follow a running show, then make your call on its page." The record panel is hidden until a call is scored.
- A call outside 1 to 10 is refused: "A call is a rating from 1 to 10."

## API
All on Analytics.API, signed in. Each answers 401 signed out and 404 while the flag is off.

**`GET /api/v1/shows/{showId}/call`**: the card for one show.
- 200 with the body below; 404 when the show is unknown, or has ended and you have no calls on it.

```json
{
  "seasonNumber": 3,
  "premieresAtUtc": "2027-01-12T02:00:00+00:00",
  "mine": 8.4,
  "model": { "rating": 8.0, "low": 7.6, "high": 8.4 },
  "crowd": { "rating": 8.2, "callers": 12 },
  "past": [ { "showId": "…", "title": "…", "posterUrl": "…", "seasonNumber": 2, "rating": 7.9, "model": 8.1, "actual": 8.02, "state": "scored", "beatModel": false, "premieresAtUtc": "2025-03-02T02:00:00+00:00" } ]
}
```

`seasonNumber` is null for an ended show. `mine`, `model` and `crowd` are null until you call; `model` also when there is no forecast for the season, and `crowd` under 5 callers. `premieresAtUtc` is the season's first dated episode, when one is listed.

**`PUT /api/v1/shows/{showId}/call`** with `{ "rating": 8.4 }`: makes or changes your call on the open season.
- 200 with the same body as the GET; 400 (validation problem on `rating`) outside 1 to 10; 404 when the show is unknown or has ended.

**`DELETE /api/v1/shows/{showId}/call`**: takes back your call on the open season. A call on a season that has premiered stays.
- 204 always.

**`GET /api/v1/me/calls`**: your record, your calls and suggestions.

```json
{
  "record": { "scored": 6, "averageMiss": 0.31, "modelAverageMiss": 0.28, "beatModel": 2, "modelWon": 3 },
  "calls": [ { "showId": "…", "title": "…", "posterUrl": "…", "seasonNumber": 3, "rating": 8.4, "model": 8.0, "actual": null, "state": "open", "beatModel": null, "premieresAtUtc": "2027-01-12T02:00:00+00:00" } ],
  "suggestions": [ { "showId": "…", "title": "…", "posterUrl": "…", "seasonNumber": 4, "rating": 0, "model": null, "actual": null, "state": "open", "beatModel": null, "premieresAtUtc": null } ]
}
```

A suggestion has the shape of a call with `rating` 0: it is not a call yet.

## In the code
- Rules: `src/TvTracker.InsightsEngine/Viewer/Calls.cs`; the forecast type is `src/TvTracker.InsightsEngine/RatingForecast.cs`
- Endpoints: `src/Services/Analytics/Analytics.API/Apis/CallItApi.cs`
- Scoring job: `src/Services/Analytics/Analytics.Worker/SeasonCallScorer.cs`
- UI: `src/Clients/TvTracker.UI/Pages/CallsPage.razor` (also holds `Outcome`, the one-line wording), `src/Clients/TvTracker.UI/Components/CallItPanel.razor` (drawn by `Components/ShowInsightsPanel.razor` on `Pages/ShowPage.razor`); client calls `AnalyticsClient.GetMyCallsAsync`, `GetShowCallAsync`, `SetShowCallAsync`, `DeleteShowCallAsync`
- Tests: `tests/Analytics.UnitTests/CallRulesTests.cs`, `tests/Analytics.UnitTests/SeasonCallScoreTests.cs`, `tests/Analytics.UnitTests/ViewerInsightsTests.cs` (beat, state, record), `tests/Analytics.IntegrationTests/CallItApiTests.cs`
