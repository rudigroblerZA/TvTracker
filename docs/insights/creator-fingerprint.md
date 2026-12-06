# Creator fingerprint

A creator's style, read from the shows they created or developed: the traits those shows share, where they differ, other people's shows made the same way, and creators with a similar style.

![Creator fingerprint in the app](img/creator-fingerprint.png)

## Where to find it

The "Creator fingerprint" section (`section.insights.fingerprint`) on a person's page, `/people/{id}`, below the actor insights. It appears only for people who have a fingerprint.

## Who gets it

- **Flag:** `creator-fingerprint`, off by default. Not limited to a plan.
- **Sign-in:** needed; the section isn't asked for when signed out.

## What it shows

- **Intro:** "How Mike Flanagan's shows are made, from the DNA of the 3 they created or developed."
- **Signature:** one tag per signature trait, strongest first, with how many shows lean that way: "Drops all at once · 3 of 3". With no signature trait: "No single style: their shows don't share a trait that sets them apart."
- **Range:** traits where their shows sit at opposite ends, such as "Short episodes to hour-long episodes".
- **Made the … way:** up to 8 shows by other people with the same fingerprint, each with the signature traits it shares.
- **Creators with a similar style:** up to 5 creators, each a link to their page, with the signature traits in common and up to four of their shows' titles.

## How it's worked out

Analytics.Worker rebuilds every fingerprint each hour.

**Show DNA** is a per-show insight: up to twelve traits, each a number from 0 to 1 with a name for each end (episode length: "Short episodes" to "Hour-long episodes"; release: "Weekly episodes" to "Drops all at once"; and so on). A value of 0.3 or less takes the low label, 0.7 or more the high label, and anything between has no label. A trait is *distinctive* when it has a label and is at least `DnaTraits.MinDistinctiveness` = 0.25 away from the typical show's value for that trait.

**Who gets a fingerprint.** Anyone credited with the role Creator or Developer on at least `CreatorFingerprints.MinShows` = 2 catalog shows that have DNA. Executive producers are left out: a producer's credits follow a production company, not a style.

**The fingerprint.** For each trait that at least two of their shows have, the mean of those shows' values.

**Signature.** A trait is part of the signature when:

1. its mean has a label and is distinctive, and
2. the number of their shows with that same label is at least two, and at least `SignatureAgreement` = two thirds of their shows that have the trait (rounded up).

Signature traits are ordered by strength: the trait's weight times how far the mean is from the typical value.

**Range.** Every trait not in the signature where at least one of their shows has the low label and at least one the high label.

**Made this way.** Only for creators with a signature. A show qualifies when:

- it is not one of theirs, they have no creator or developer credit on it, and it has at least one creator or developer credit (reality, talk and news shows rarely have one, and would otherwise match a drama's style);
- its DNA similarity to the fingerprint is at least `MinSimilarity` = 0.85. Similarity is the weighted mean of 1 − |a − b| over the traits both have, and needs at least `DnaTraits.MinSharedTraits` = 5 shared traits;
- it has, as a distinctive trait with the same label, at least two of the signature traits (or the only one, when the signature has one).

Order: most similar first, ties to the more popular show; top `MaxMatches` = 8.

**Similar creators.** Another creator with a fingerprint qualifies when the two never made a show together, their fingerprints' similarity is at least 0.85, and they share at least one signature label. Order: most similar first; top `MaxKindred` = 5.

Example: a creator has three shows with DNA. Their "release" values are 1.0, 1.0 and 0.9: the mean 0.97 takes the label "Drops all at once", the typical value for release is 0, so it is distinctive, and all 3 of 3 shows carry that label (two thirds of 3 is 2). It joins the signature as "Drops all at once · 3 of 3". Their "episode length" values are 0.2, 0.9 and 0.5: the mean 0.53 has no label, so it is not signature, but one show is "Short episodes" and one "Hour-long episodes", so the range lists "Short episodes to hour-long episodes".

## When there's nothing to show

- The person created or developed fewer than two catalog shows with DNA: the endpoint answers 404 and the section is left out.
- A fingerprint with no signature says "No single style…" and has neither a "Made the … way" list nor similar creators: both need a shared signature trait.
- Range, "Made the … way" and similar creators are each left out when empty.
- Flag off: the section is not rendered, and the endpoint answers 404.

## API

Analytics.API, signed in.

`GET /api/v1/people/{personId}/fingerprint`

- `404` for a person without a fingerprint, or while `creator-fingerprint` is off for the caller.
- Response `200`, the stored document:

```json
{
  "personId": "…", "name": "…", "computedAtUtc": "2026-12-06T10:00:00Z",
  "shows": [ { "showId": "…", "title": "…", "posterUrl": "…" } ],
  "traits": { "release": 0.97, "run-length": 0.12 },
  "signature": [ { "key": "release", "label": "Drops all at once", "shows": 3, "of": 3 } ],
  "range": [ "Short episodes to hour-long episodes" ],
  "madeThisWay": [ { "showId": "…", "title": "…", "posterUrl": "…", "similarity": 0.91, "sharedTraits": ["Drops all at once", "A short watch"] } ],
  "kindred": [ { "personId": "…", "name": "…", "similarity": 0.9, "sharedTraits": ["A short watch"], "showTitles": ["…"] } ]
}
```

`shows` and `showTitles` are most popular first.

## In the code

- `src/TvTracker.InsightsEngine/Lists/CreatorFingerprints.cs`: the rules.
- `src/TvTracker.InsightsEngine/CreatorFingerprint.cs`, `SignatureTrait.cs`, `FingerprintMatch.cs`, `KindredCreator.cs`, `FingerprintShow.cs`: the result types.
- `src/TvTracker.IntegrationEvents/DnaTraits.cs`: the traits, their labels, `Similarity` and `Distinctiveness`.
- `src/Services/Analytics/Analytics.Worker/Insights/Lists/CreatorFingerprintList.cs`: gathers each show's DNA and stores one row per creator.
- `src/Services/Analytics/Analytics.API/Apis/InsightsApi.cs`: `GetCreatorFingerprintAsync`.
- `src/Clients/TvTracker.UI/Components/CreatorFingerprintPanel.razor`, on `Pages/PersonPage.razor`.
- `tests/Analytics.UnitTests/CreatorFingerprintsTests.cs`.
