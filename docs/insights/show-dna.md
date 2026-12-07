# Show DNA

A profile of how a show is made and how it plays out: up to twelve traits, each placed on a scale between two plain-language ends, such as "Short episodes" and "Hour-long episodes".

![Show DNA in the app](img/show-dna.png)

## Where to find it

The "Show DNA" card in the Insights section ("What the numbers say") of the show page, `/shows/{id}`. Recommendations also use DNA ("Shows like this", [DNA twins](dna-twins.md)) whether or not the card is shown.

## Who gets it

- Flag `show-dna`, on by default, every plan. The flag only hides the card; DNA is computed and used by recommendations either way.
- Sign-in needed.

## What it shows

- **Intro**: "How it's made and how it plays out. Recommendations use it to find shows like this one."
- **Standout tags**: up to 5 trait labels that set the show apart from the typical show, most distinctive first. Hovering a tag shows its detail.
- **"All N traits"** (collapsed): each trait with its name, a marker on a track between its two ends, and the fact behind it ("About 47 min an episode").

## How it's worked out

`DnaInsight`, over aired regular episodes (specials are left out). Each trait is a measure scaled to 0-1 between two fixed anchors and clamped to that range. The anchors are about the 10th and 90th percentiles of the development catalog. They are fixed, so a show's DNA does not move as the catalog grows.

- **Linear** scaling: (value − low) / (high − low).
- **Log** scaling: (ln value − ln low) / (ln high − ln low), so 6 to 12 is as big a step as 12 to 24.

| Trait (key) | Measure | Anchors 0 → 1 | Ends (0 / 1) | Needs |
| --- | --- | --- | --- | --- |
| Episode length (`episode-length`) | Typical runtime: the upper median of known runtimes | 22 → 60 min, linear | Short episodes / Hour-long episodes | a known runtime |
| Season size (`season-size`) | Aired episodes ÷ seasons with aired episodes | 6 → 22, log | Short seasons / Long seasons | |
| Run length (`run-length`) | Total runtime in hours | 6 → 200 h, log | A short watch / A long commitment | runtime above 0 |
| Release (`release`) | Share of full seasons that dropped at once or in parts | 0 → 1 | Weekly episodes / Drops all at once | a full season |
| Wait between seasons (`pace`) | Median days from a season's last episode to the next one's first | 120 → 760 days, log | Back every year / Long waits between seasons | two aired seasons |
| Era (`era`) | Year of the first aired episode | 1995 → 2025, linear | A classic / Recent | |
| Acclaim (`acclaim`) | The provider's show rating | 6.8 → 8.6, linear | Mixed reviews / Acclaimed | a provider rating |
| Consistency (`consistency`) | 1 − the episode-rating spread scaled 0.25 → 0.75 | spread 0.75 → 0.25 | Rollercoaster / Steady | 20 rated episodes |
| Trajectory (`trajectory`) | Least-squares slope of season ratings, points per season | −0.25 → +0.25, linear | Fades over time / Gets better | 3 rated seasons |
| Peak (`peak`) | Position of the best-rated season: first = 0, last = 1 | index ÷ (count − 1) | Peaks early / Peaks late | 3 rated seasons |
| Finales (`finales`) | Average of finale rating minus the rest of its season | −0.1 → +0.55, linear | Quiet finales / Big finales | a finished, rated season |
| Completion (`completion`) | Share of our viewers who watched every aired regular episode | 0 → 1 | Often abandoned / Usually finished | 5 viewers |

Details:

- A **full season** is fully aired with at least 3 episodes. It **dropped** when it came out on one day, or on at most 3 days (`ShowTags.MaxDropDays`) with at least two episodes per day on average. This is the same rule as the "Drops all at once" [tag](show-tags.md).
- **Rated seasons** are regular seasons with at least 3 rated aired episodes.
- The consistency spread and finale figures come from [Episodes](episodes.md); completion from [Who's watching](whos-watching.md).
- **Label**: a value of 0.3 or less takes the low end's label, 0.7 or more the high end's; in between there is no label.
- **Detail** texts: "About 47 min an episode", "About 10 episodes a season", "62 h in all", "Released weekly" or "2 of 3 seasons released at once", "About 12 months between seasons" (days under 60: "About 45 days between seasons"), "First aired in 2019", "Rated 8.4 on TVmaze", "Episode ratings vary by 0.41", "+0.12 a season, on average", "Best season: 2 of 5", "Finales rate 0.35 above their season", "64% of our viewers finish it".

**Standout tags** (in the UI, `DnaTraits.Distinctiveness`): a trait stands out when it has a label and its value is at least `MinDistinctiveness` = 0.25 away from the typical show's value. Typical values (catalog medians): episode length 1, season size 0.39, run length 0.48, release 0, pace 0.51, era 0.8, acclaim 0.44, consistency 0.68, trajectory 0.47, peak 0.5, finales 0.48, completion 0.5. So the end a typical show sits at says little: "Recent" never stands out, and "Hour-long episodes" (value 0.70-0.75) and "Weekly episodes" (value 0.25-0.30) do so only at the edge of their label's range. "Short episodes" and "Drops all at once" always do.

**Example.** Episodes of 45 minutes: (45 − 22) / (60 − 22) = 0.61, in the middle, no label. Eight episodes a season: ln(8/6) / ln(22/6) = 0.22, "Short seasons"; 0.22 is 0.17 from the typical 0.39, so it is not a standout tag. Every season released on one day: release = 1, "Drops all at once", 1.0 from the typical 0, the top standout.

**Comparing two shows** (used by recommendations, `ShowMatching`): `DnaTraits.Similarity` is the weighted average of 1 − |a − b| over the traits both have; it needs at least `MinSharedTraits` = 5. Weights: episode length, season size, run length and acclaim 1; era and consistency 0.8; release 0.7; trajectory 0.6; pace and completion 0.5; peak and finales 0.4.

## When there's nothing to show

- No DNA with fewer than `MinAiredEpisodes` = 3 aired regular episodes.
- A trait without enough data is left out, so a show can have fewer than twelve.
- The card is absent when there are no traits or the `show-dna` flag is off. The standout line is absent when no trait stands out.

## API

Part of `GET /api/v1/shows/{showId}/insights` (Analytics.API, signed in). `dna` is null when the show has none:

```json
"dna": { "traits": [
  { "key": "episode-length", "value": 0.61, "label": null, "detail": "About 45 min an episode" },
  { "key": "release", "value": 1, "label": "Drops all at once", "detail": "3 of 3 seasons released at once" }
] }
```

Traits come in the order of the table above. Each run also keeps every show's traits in a table of their own (`show_dna`, written by `DnaList`) for recommendations to compare; when any show's DNA changed, members' stored picks are worked out again.

## In the code

- `src/TvTracker.InsightsEngine/Shows/DnaInsight.cs`: measures and anchors.
- `src/TvTracker.IntegrationEvents/DnaTraits.cs`: trait names, ends, weights, typical values, `LabelFor`, `Distinctiveness`, `Similarity` (shared with the UI).
- `src/TvTracker.InsightsEngine/ShowDna.cs`, `DnaTrait.cs`, `Tags/ShowTagRules.cs` (`DropsAtOnceRule.IsFull`, `IsDrop`).
- `src/Services/Analytics/Analytics.Worker/Insights/Lists/DnaList.cs`.
- `src/Clients/TvTracker.UI/Components/ShowDnaPanel.razor`.
