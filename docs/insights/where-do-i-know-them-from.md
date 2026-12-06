# Where do I know them from?

On a show's cast list, it tells you which actors you have seen before, in which of your shows, and who they played there.

![Where do I know them from? in the app](img/where-do-i-know-them-from.png)

## Where to find it

On the show page, in the "Cast" section (`CastSection.razor`, `aria-labelledby="cast-title"`). There is no page of its own. In the code this insight is called known faces.

## Who gets it

- Flag `known-faces`, **off** by default.
- No plan rule: when the flag is on, every plan gets it.
- Sign-in needed. Signed out, or with the flag off, the cast shows without it and no request is made.

## What it shows

- **A filter above the cast** (`div.known-filter`), only when you know at least one actor: chips "Everyone" and "N you know" ("1 you know" for one). The second shows only the actors you know.
- **Under each actor you know** (`span.known-from`): "You know them from {show} as {character}", listing up to three shows, joined with commas and "and". Each show links to its page.
- **Spoiler care:** for a show you are not caught up on, the line adds "(26 of 62 seen)", with the tooltip "Casts list today's regulars, so they may join after where you are." With the spoiler shield on, that whole entry reads "a show you're partway through" until you select it.

## How it's worked out

Computed on request from your own watches and ratings (`KnownFacesApi`, `KnownFaces.Of`). Nobody else's data is involved, so no minimum counts apply.

1. Take the show's cast members that are linked to a person, in billing order, one entry per person.
2. Find the other shows you have **seen**: any episode watched, or the show rated. Following alone does not count, since it says nothing about having watched it. The show you are looking at is left out.
3. For each cast member, find their roles in the main casts of those shows, one per show.
4. For each such show, work out `caughtUp`: true when you have watched its latest aired regular episode (by season and episode number), or when you rated the show without marking any episode watched. Skipping the odd earlier episode does not matter.
5. Order each actor's shows with caught-up ones first, then by how many episodes you watched, and keep the first three (`MaxFromPerPerson = 3`).
6. Drop cast members with no such show.

**Why `caughtUp` matters.** A cast is today's main cast, with no season per role. An actor in a show you are partway through may only arrive after where you are. Those lines are kept, because most actors are there from the start, but they are marked so the UI can treat them as possible spoilers.

**Example.** You are looking at show X. One of its actors is also in the main cast of show A, which you finished, and show B, where you have watched 26 of 62 aired episodes and not the latest one. Under that actor: "You know them from A as {character} and B as {character} (26 of 62 seen)". A comes first because you are caught up on it.

## When there's nothing to show

- You know none of the cast: no chips and no lines; the cast list looks as it does without the feature.
- Guest roles are not found: the provider lists main casts only.
- Cast members stored without a person id are skipped.

## API

`GET /api/v1/shows/{showId}/known-faces` on Analytics.API. 200 always for a signed-in caller with the flag on (an unknown show gives `castCount: 0` and no people); 404 when the flag is off for the caller; 401 when signed out.

```json
{
  "showId": "…",
  "castCount": 9,
  "people": [
    { "personId": "…", "name": "…", "character": "…",
      "from": [
        { "showId": "…", "title": "…", "posterUrl": "…", "character": "…",
          "watched": 62, "aired": 62, "caughtUp": true },
        { "showId": "…", "title": "…", "posterUrl": "…", "character": "…",
          "watched": 26, "aired": 62, "caughtUp": false }
      ] }
  ]
}
```

`castCount` is the number of distinct people in the show's cast, known to you or not. `people` are in billing order. `character` at the top level is who they play in this show; inside `from`, who they play there.

## In the code

- Rules: `src/TvTracker.InsightsEngine/Viewer/KnownFaces.cs`; `ShowProgress.LatestWatched` in `Facts/ViewerFacts.cs`; `CastCopy` in `Facts/ShowFacts.cs`
- Endpoint: `src/Services/Analytics/Analytics.API/Apis/KnownFacesApi.cs`; `Viewer.ProgressAsync` in `Apis/Viewer.cs`
- UI: `src/Clients/TvTracker.UI/Components/CastSection.razor` (on `Pages/ShowPage.razor`), `Components/Spoiler.razor`, `Models/KnownFaces.cs`
- Client: `AnalyticsClient.GetKnownFacesAsync`
- Tests: `tests/Analytics.IntegrationTests/PaidInsightsApiTests.cs` (`Known_faces_are_a_shows_cast_the_member_has_seen_in_something_else`)
