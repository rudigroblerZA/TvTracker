# Shared cast

Other shows in the catalog that share an actor, or a character, with this one. The same card also notes the show's longest break between seasons.

![Shared cast in the app](img/shared-cast.png)

## Where to find it

The "Shared cast" card, last in the card grid of the Insights section ("What the numbers say") on the show page, `/shows/{id}`.

## Who gets it

- No feature flag; every plan.
- Sign-in needed.

## What it shows

- **Shared cast**: up to 12 lines such as "Bob Odenkirk is also in Better Call Saul (Saul Goodman)". When the provider lists the same character in both shows it reads "also appears as" instead of "is also in". The name links to the person's page when their id is known; the other show links to its page; the character there follows in brackets.
- **Longest break**: "Longest break: 2.1 years between seasons 3 and 4." Shown only when the break is over 180 days. Written in years from 365 days ("2.1 years"), in whole months from 60 days ("7 months"), else in days.

## How it's worked out

**Shared cast** (`SharedCastInsight`).

1. Go through this show's cast in billing order.
2. For each credit, find credits on other shows that are:
   - the **same actor**: the same catalog person id, so two actors who share a name are not matched. Credits stored before ids were sent match by name;
   - or the **same character**: one of the provider's character ids is on both credits.
3. Keep only shows that are in the catalog.
4. `SameCharacter` is true when the two credits share a character id.
5. Order: shared characters first, then this show's billing order, then the other show's popularity, highest first.
6. One line per actor and other show. The first `SharedCastPerShow` = 12 are kept.

**Longest break** (`RunInsight`). Among regular seasons with aired episodes, taken in order, the gap in whole days from one season's last aired episode to the next season's first episode. The largest gap is kept, with the two season numbers.

**Example.** The show's lead (billing 1) is also in two other catalog shows, with popularity 80 and 60. Its third-billed actor plays the same character in a spin-off. The spin-off line comes first ("also appears as"), then the lead's two shows, the more popular first.

## When there's nothing to show

- No shared-cast list when no cast member appears in another catalog show.
- No break line when the longest break is 180 days or less, or the show has fewer than 2 aired seasons.
- The card is absent when both are missing.

## API

Part of `GET /api/v1/shows/{showId}/insights` (Analytics.API, signed in):

```json
"sharedCast": [ { "personName": "…", "characterHere": "…", "otherShowId": "…", "otherShowTitle": "…",
                  "otherShowPosterUrl": "…", "characterThere": "…", "sameCharacter": false, "personId": "…" } ],
"run": { "longestBreak": { "afterSeason": 3, "beforeSeason": 4, "days": 770 } }
```

`personId` is null for credits stored before ids were sent. `longestBreak` is null with fewer than two aired seasons.

## In the code

- `src/TvTracker.InsightsEngine/Shows/SharedCastInsight.cs`, `SharedCast.cs`, `InsightSources.cs` (`CastByShow`, `CastByPerson`, `CastByCharacter`, `PersonKey`).
- `src/TvTracker.InsightsEngine/Shows/RunInsight.cs`, `RunFacts.cs`, `SeasonBreak.cs`.
- `src/Clients/TvTracker.UI/Components/SharedCastCard.razor`.
- Tests: `tests/UI.UnitTests/Components/ShowInsightsPanelTests.cs` (`Shared_cast_and_a_long_break_between_seasons_are_said`).
