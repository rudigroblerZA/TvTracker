# Reunion radar

Other shows where two or more actors from a show you love work together again.

![Reunion radar in the app](img/reunion-radar.png)

## Where to find it

The page `/reunions` (`Reunions.razor`), linked from a pinned card on For you ("Reunion radar").

## Who gets it

- Flag `reunion-radar`, on by default.
- Plans: Pro and Family (`"plans": "plus,family"`; the key `plus` is shown as "Pro"). While the `plans` flag is off, no plan limit applies.
- Sign-in needed. Signed out, the page shows "Sign in to see where the actors from your favourite shows work together again."

## What it shows

- **A notice while data is still arriving:** "Still looking up what N of your shows' actors have been in. More reunions will turn up as they're found."
- **"New and coming soon":** reunions in shows that are upcoming or premiered within the last year.
- **"Already out there":** the rest. When there are no new ones, this list is headed "Together again".
- **Each reunion** (`ol.reunions`): the other show's poster and title, when it runs ("Premieres 3 Mar 2027", "Coming", "2024 – now", "2019") and its rating; "From {your show}: 2 together again"; and each actor with their roles, "{character then} → {character now}" (with "voices" for a voice role).
- A show that is not in the catalog links to search by its title, which imports it; one in the catalog links to its page.

## How it's worked out

Computed on request from your own ratings, follows and watches (`ReunionsApi`, `Reunions.Love`, `Reunions.Find`). Nobody else's data is involved, so no minimum counts apply.

**Shows you love** (`Reunions.LoveWeight`):

| Your relation to the show | Weight |
| --- | --- |
| Rated 5 stars | 1 |
| Rated 4 stars | 0.8 |
| Rated 1–3 stars | 0 (not loved) |
| Not rated, and followed or at least 3 episodes watched (`MinWatchedEpisodes = 3`) | 0.5 |

The radar starts from at most 150 loved shows, the highest weights first (`MaxLoved = 150`).

**Casts:** the loved shows' main casts, leaving out roles as themselves (`IsSelfRole`): no character name, a character such as "Himself", "Narrator", "Host", "Various" or "Voice", or a character with the actor's own name.

**Credits:** each of those actors' main-cast roles in any show the provider knows, in the catalog or not.

**A reunion** is another show in which two or more (`MinActors = 2`) distinct actors of one loved show both have a role. It is not counted when:

- the other show is one you already know (rated, followed, or any episode watched);
- any of the actors plays the same character in both shows. That is a spin-off or revival, which belongs to Universes. Characters match when any alias ("Frank Castle / The Punisher") of one equals an alias of the other after dropping titles ("Dr", "Detective"), quoted nicknames and punctuation; a shorter name of two or more words also matches when it is contained in the longer one.

**Score** = the loved show's weight × Σ over the reunited actors of `1 ÷ (1 + order ÷ 3)`, rounded to two decimals. `order` is the actor's billing position in your show (`BillingHalfLife = 3`: a role billed three places down counts half as much as the lead).

**Listing:** a show reached from several loved shows is listed once, from the one giving the highest score. Reunions are ordered by score, then by the number of actors, and the first 40 are returned (`MaxReunions = 40`).

**New:** the other show's status is Upcoming, or it premiered within the last year.

**Worked example.** You rated a show 5 stars (weight 1). Its actors with billing order 0 and 3 are both in the main cast of another show you have not seen, playing different characters.

- Score = 1 × (1 ÷ (1 + 0/3) + 1 ÷ (1 + 3/3)) = 1 × (1 + 0.5) = 1.5.
- Had you only followed the show (weight 0.5), the score would be 0.75.

## When there's nothing to show

- No loved shows: "Rate shows 4 or 5 stars, or follow them, and the radar looks for their actors working together again."
- Loved shows but no reunions: "No reunions among the actors of your N favourite shows yet." (or "your favourite show").
- Guest roles are not found: the provider's casts are main casts only.
- Actors whose credits have not been fetched yet are counted in `actorsPending`; their reunions appear once the credits arrive.
- While loading: "Scanning…".

## API

`GET /api/v1/me/reunions` on Analytics.API. No parameters. 200 always for a signed-in caller with the flag on; 404 when the flag is off for the caller; 401 when signed out.

```json
{
  "lovedShows": 12,
  "actorsPending": 3,
  "reunions": [
    { "show": { "externalId": "…", "showId": null, "title": "…", "posterUrl": "…",
                "status": "Upcoming", "premiered": "2027-03-03", "rating": null },
      "from": { "showId": "…", "title": "…", "posterUrl": "…" },
      "people": [ { "personId": "…", "name": "…", "characterThen": "…", "characterNow": "…", "voice": false } ],
      "score": 1.5,
      "isNew": true }
  ]
}
```

`lovedShows` is the number of loved shows the radar looked from (at most 150). `show.showId` is null for a show outside the catalog. `people` are in billing order of your show.

## In the code

- Rules: `src/TvTracker.InsightsEngine/Viewer/Reunions.cs`; `CastCopy` and `PersonCastCreditCopy` in `Facts/ShowFacts.cs`
- Endpoint: `src/Services/Analytics/Analytics.API/Apis/ReunionsApi.cs` (`LoveAsync` is shared with From the makers you love and `GET /me/loved`)
- UI: `src/Clients/TvTracker.UI/Pages/Reunions.razor`, `Models/ReunionRadar.cs`, `Reunion.cs`, `ReunionShow.cs`, `ReunionSource.cs`, `ReunionPerson.cs`; the card on `Pages/ForYou.razor`
- Client: `AnalyticsClient.GetReunionsAsync` (cached for offline use)
- Tests: `tests/Analytics.UnitTests/ViewerInsightsTests.cs` (`Two_actors_of_a_loved_show_together_elsewhere_is_a_reunion`, `The_same_character_again_is_a_universe_not_a_reunion`, `Love_weights`); `tests/Analytics.IntegrationTests/PaidInsightsApiTests.cs` (`The_reunion_radar_finds_where_two_of_a_loved_shows_cast_are_together_again`)
