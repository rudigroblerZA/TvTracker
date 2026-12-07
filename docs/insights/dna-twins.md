# DNA twins

Shows that are made like this one but are about something else: the same shape (release, length, finales and so on) in other genres.

![DNA twins in the app](img/dna-twins.png)

## Where to find it

The section "Made like this, about something else" at the bottom of the show page, `/shows/{id}`, after "Shows like this". Its sub-line reads "DNA twins: shows built the same way as `<title>`, in other genres."

## Who gets it

- Flag `dna-twins`, on by default.
- Plans: Pro and Family (`"plans": "plus,family"` in `flagd.json`; `plus` is the key of the plan people see as "Pro").
- The endpoint has no sign-in requirement of its own, but answers 404 while the flag is off for the caller. A signed-out caller counts as on the Free plan.

## What it shows

A row of up to 6 show cards. Under each title: up to two traits the two shows share, then up to two of the twin's genres that this show does not have. For example "Drops all at once, big finales · but crime and mystery".

## How it's worked out

The insights engine works this out (`DnaTwins.Of`) from each show's [DNA](show-dna.md), which the insights run keeps in a table of its own (`show_dna`); `Recommender.DnaTwinsAsync` in Analytics gathers the shows for it.

A show is a twin of this one when all of these hold:

1. **Both have DNA**, and both are in Analytics' copy of the catalog.
2. **Same kind of show.** The kind is the first of the show's keywords that is one of: scripted, animation, reality, documentary, talk show, variety, game show, news, sports, award show, panel show. A drama's twin is not a reality show.
3. **About something else:**
   - genre overlap (Jaccard: genres in common ÷ genres in either) is at most `MaxGenreOverlap` = 0.34;
   - the twin has at least one genre this show lacks;
   - neither is on the provider's similar-shows list of the other;
   - they share no nanogenre.
4. **Made alike:** DNA similarity of at least `MinSimilarity` = 0.85. Similarity is the weighted average of 1 − |a − b| over the traits both shows have, and needs at least 5 shared traits (see [Show DNA](show-dna.md) for the weights).
5. **Alike in what sets them apart:** at least `MinSharedTraits` = 2 shared distinctive traits. A trait is shared and distinctive when both shows lean to the same end (same label) and both are at least 0.25 from the typical show's value.

Twins are ordered by similarity, highest first, then by popularity. Shared traits are listed strongest first (trait weight × the smaller of the two shows' distinctiveness). `OtherGenres` are the twin's genres that this show does not have.

**Example.** A crime drama and a workplace comedy, both scripted. Genres {Drama, Crime} and {Comedy}: overlap 0, and Comedy is new. Neither is on the other's similar list and they share no nanogenre. Their DNAs are 0.9 alike, and both are "Drops all at once" and "Short seasons", each far enough from typical. The comedy is a twin, shown as "Drops all at once, short seasons · but comedy".

Results are cached for 30 minutes per show and limit.

## When there's nothing to show

The section is absent when the list is empty: the show has no DNA yet, it is not in Analytics' catalog copy, or no show passes the rules. It is also absent when the flag is off or not in the viewer's plan (the endpoint answers 404).

## API

`GET /api/v1/shows/{showId}/dna-twins?limit=6` on Analytics.API.

- `limit`: 1 to 20, default 6 (values outside are clamped).
- `200` with a list, possibly empty:

```json
[ { "showId": "…", "title": "…", "posterUrl": "…", "similarity": 0.9,
    "sharedTraits": ["Drops all at once", "Short seasons"], "otherGenres": ["Comedy"] } ]
```

- `404` while the `dna-twins` flag is off for the caller.

## In the code

- `src/TvTracker.InsightsEngine/Lists/DnaTwins.cs`: `Of` and its thresholds; `Lists/ShowMatching.cs`: `SharedTraits`, `Jaccard`, `KindOf`.
- `src/Services/Analytics/Analytics.Data/Recommender.cs`: `DnaTwinsAsync`.
- `src/Services/Analytics/Analytics.API/Apis/RecommendationsApi.cs`: `GetDnaTwinsAsync`, `DnaTwinDto`.
- `src/TvTracker.IntegrationEvents/DnaTraits.cs` (`Similarity`, `Distinctiveness`, `LabelFor`), `ShowKinds.cs`.
- `src/Clients/TvTracker.UI/Components/DnaTwinsSection.razor`, `Services/RecommendationsClient.cs` (`GetDnaTwinsAsync`).
- Tests: `tests/Analytics.IntegrationTests/DnaTwinsTests.cs`.
