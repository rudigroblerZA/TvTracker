# Taste twins

The people here whose show ratings track yours, kept anonymous, and the shows they loved that you have not rated, followed or watched.

![Taste twins in the app](img/taste-twins.png)

## Where to find it
The page `/taste-twins`, linked from For you (`/for-you`, the "Taste twins" card).

## Who gets it
- Feature flag `taste-twins`, on by default.
- Pro and Family plans (`plans: "plus,family"` in `flagd.json`; `plus` is the key of the plan the app calls Pro). On Free the For you card is still shown, marked with the plan that unlocks it, and the API answers 404.
- Sign-in needed. Signed out, the page shows "Sign in and rate a few shows to find your taste twins."

## What it shows
- **The summary line.** "13 taste twins · 86% agreement on the shows you've both rated · from your 24 ratings".
- **A notice** when there are no picks, saying why (see below).
- **You agree on.** Up to six shows that you and several of your twins both rated highly.
- **They loved, you haven't seen.** Up to twenty picks, each with "Loved by N of your twins · ★ 4.7 · rated 8.3" (the twins' average stars, and the provider's rating when there is one).

Nobody is named, and no figure is ever about fewer than five people.

## How it's worked out
From everyone's show ratings (1–5 stars), on request.

1. **You need ratings.** With fewer than `TasteTwins.MinRated` = 5 rated shows, nothing is compared.
2. **Candidates.** Everyone else who has rated at least `TasteTwins.MinShared` = 3 of the shows you rated. For each, the difference is the average of |their stars − your stars| over the shared shows. People whose difference is above `TasteTwins.MaxDifference` = 1.0 star are left out (this is done in the database).
3. **Agreement** = 1 − difference / 4. Identical stars on every shared show give 1; an average of one star apart gives `TasteTwins.MinAgreement` = 0.75, the lowest that counts.
4. **Choosing the twins.** Candidates are ranked by agreement × n / (n + 3), where n is the number of shared shows, so a perfect match on 3 shows does not beat a close one on 15. Ties go by user id, so the same people are chosen every time. The best `TasteTwins.MaxTwins` = 25 are the twins.
   Example: A shares 3 shows with you, all rated the same: agreement 1.0, rank 1.0 × 3/6 = 0.50. B shares 15 shows, 0.4 stars apart on average: agreement 0.90, rank 0.90 × 15/18 = 0.75. B ranks above A.
5. **The privacy rule.** With fewer than `InsightRules.MinUsersToShow` = 5 twins, nothing is shown, not even how many there are.
6. **The agreement shown** is the twins' average agreement (step 3, not the ranking figure), rounded to two decimals.
7. **Picks** (`TasteTwins.Choose`). Take the twins' ratings of 4 or 5 stars (`LovedStars` = 4) for shows you have not rated, followed or watched.
   - A show needs at least 5 different twins who loved it.
   - Its score is the sum, over those twins, of agreement × (stars − 3). So a 5-star rating counts twice a 4-star one, and a closer twin counts more.
   - Picks are ordered by score, then by the twins' average stars. At most `MaxPicks` = 20.
   - `loved` is how many twins rated it 4 or 5; `stars` is their average, to one decimal.
8. **You agree on.** Shows you rated 4 or 5 stars that at least 5 twins also rated 4 or 5, ordered by how many twins did. At most `MaxAgreeOn` = 6.

A show that is no longer in the catalogue is left out of both lists.

## When there's nothing to show
The API always answers 200. When there are no picks, `reason` says why, and the page shows it as a notice:
- Fewer than 5 rated shows: "Rate N more shows to find your taste twins." ("Rate 1 more show…" for one.) No summary line.
- Fewer than 5 twins: "Not enough people here share your taste yet. Rating more shows helps." `twins` is 0 and `agreement` is null, so the summary line is hidden.
- Enough twins but no pick with five of them behind it: "Your twins haven't loved anything you haven't seen yet." The summary line and "You agree on" still show.

## API
`GET /api/v1/me/taste-twins` on Analytics.API. Signed in. No parameters.

- 200 with the body below; 401 signed out; 404 while the flag is off for the caller (including a Free plan).

```json
{
  "ratedShows": 24,
  "twins": 13,
  "agreement": 0.86,
  "reason": null,
  "agreeOn": [ { "showId": "…", "title": "…", "posterUrl": "…" } ],
  "picks": [ { "showId": "…", "title": "…", "posterUrl": "…", "loved": 9, "stars": 4.7, "rating": 8.3 } ]
}
```

## In the code
- Rules: `src/TvTracker.InsightsEngine/Viewer/TasteTwins.cs`
- Shared: `src/TvTracker.InsightsEngine/InsightRules.cs` (`MinUsersToShow`)
- Endpoint: `src/Services/Analytics/Analytics.API/Apis/TasteTwinsApi.cs` (the candidate query runs in the database)
- Page: `src/Clients/TvTracker.UI/Pages/TasteTwinsPage.razor`; card on `Pages/ForYou.razor`; client call `AnalyticsClient.GetTasteTwinsAsync`
- Tests: `tests/Analytics.UnitTests/ViewerEdgeTests.cs` (`Fewer_twins_than_the_privacy_minimum_is_no_twins_at_all`, `Twins_who_agree_equally_are_chosen_the_same_way_whatever_order_they_come_in`), `tests/Analytics.IntegrationTests/PaidInsightsApiTests.cs`
