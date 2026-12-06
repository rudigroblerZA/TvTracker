# Essential cut

A shorter way through a long show. It tells you which episodes to watch and which to skip, season by season, and how many hours that saves.

![Essential cut in the app](img/essential-cut.png)

## Where to find it

- The page `/shows/{id}/essential-cut` (`EssentialCutPage.razor`). The level is in the address (`?level=light` or `?level=essentials`; no parameter means lean), so a cut can be bookmarked or shared.
- A one-line teaser on the show page, under the overview: "**Essential cut**: 443 h instead of 510 h, 1,020 of 1,180 episodes" (`EssentialCutTeaser.razor`). It shows only when the show can be cut and the lean cut is shorter than the whole show.
- Backlog triage links to it for long shows, and the catch-up planner offers it as a second path.

## Who gets it

- Flag `essential-cut`, on by default.
- Plans: Pro and Family (`"plans": "plus,family"` in `flagd.json`; the paid plan's key is `plus`, shown as "Pro"). While the `plans` flag is off, no plan limit applies.
- Sign-in needed. The page has `[Authorize]`, the teaser sits inside the show page's signed-in block, and the endpoint refuses signed-out callers.
- The "From our moderators" block on the page also needs the `episode-notes` flag (off by default). The cut itself follows any stored notes whether or not that flag is on.

## What it shows

- **Level buttons** (radio group "How much to cut"): **Light** "Only the clear misses", **Lean** "The weaker episodes too", **Essentials** "Just the core".
- **Totals:** "Whole show" (hours, episodes), "Essential cut" (hours, episodes), and "You save" (hours and the share of the show's running time).
- **From where you are:** only when you have watched at least one episode. "Up next in the cut" links to the next unwatched episode the cut keeps, and a line says how much is left in full and in the cut. If nothing kept is left: "You're caught up: nothing left to watch in the cut."
- **Biggest skips:** up to 5 runs of consecutive skipped episodes within a season, longest first ("S05E21–E31 · 11 episodes · … · rated 7.2 against the season's 8.6", or "marked skippable by a moderator", or "not rated").
- **From our moderators:** each episode with a moderator's note, whether it is essential or skippable, the reason, and a link to the source.
- **Season by season:** one chip per episode, coloured as watch, skip or watched. The tooltip gives the episode code, its rating and why it is kept or skipped. Titles are left out unless you tick "Show episode titles (may spoil)". Seasons are open by default when the show has 8 seasons or fewer.

The tooltip wording for each reason (`why` in the API):

| `why` | Tooltip |
| --- | --- |
| `series-premiere` | watch: the first episode |
| `season-premiere` | watch: season premiere |
| `season-finale` | watch: season finale |
| `series-finale` | watch: the last episode |
| `two-parter` | watch: part of a two-parter |
| `best-of-season` | watch: the season's best |
| `above-average` | watch |
| `unrated` | watch: not rated, kept to be safe |
| `below-average` | skip: well below the season's average |
| `noted-essential` | watch: marked essential |
| `noted-skippable` | skip: marked skippable |

## How it's worked out

The cut is computed on request, per season, over the show's aired regular episodes. Specials (season 0) and unaired episodes are left out.

**The rating of an episode** (`EssentialCut.Rating`): the provider's rating (0–10). Once at least 5 of our users have rated the episode (`InsightRules.MinRatingsToShow = 5`), it is the mean of the provider's rating and our users' average (stars × 2), rounded to one decimal. With no provider rating, our users' average alone is used (again only from 5 ratings).

**Running time:** an episode without a runtime counts as the show's typical one, the upper median of the known runtimes (`InsightMath.TypicalRuntime`).

**Levels** (`EssentialCut.Levels`):

| Level | Share of a season that may be skipped | Margin (in the season's standard deviations) |
| --- | --- | --- |
| `light` | 0.15 | 1.0 |
| `lean` | 0.3 | 0.5 |
| `essentials` | 0.5 | 0.25 |

**For each season without a "skippable" note:**

1. Work out the season's average rating and its spread (population standard deviation of the rated episodes; 0 with fewer than two).
2. The bar is `average − max(0.1, margin × spread)`. `MinMargin = 0.1` stops tiny differences in an evenly rated season from counting.
3. Protect these episodes, in this order of naming:
   - any episode with a moderator's note (`noted-essential`);
   - the season's first aired episode (`series-premiere` for the show's first season, otherwise `season-premiere`);
   - the season's last aired episode, if the season has more than one episode and nothing more of it is still to air (`season-finale`; `series-finale` when the show's status is Ended, nothing at all is unaired and it is the last season);
   - the highest-rated episode (`best-of-season`).
4. Among the unprotected episodes rated at or below the bar, skip the lowest-rated first, up to `floor(episodes × share)`.
5. Keep multi-part stories whole. Two neighbouring episodes are one story when both titles carry a part marker ("Part 1", "Part Two", "Pt. 2", "(1)") and the second is the part after the first; where a number cannot be read, the titles must match once the markers are removed. If one part is kept and the other skipped, both are kept (`two-parter`). This repeats until nothing changes, so a kept part 3 brings back part 2 and then part 1.
6. Everything else is kept: `above-average` if rated, `unrated` if not.

**Moderators' notes come first.** A season with any episode marked skippable is decided by its notes alone, at every level: skippable episodes are skipped, everything else is kept, and ratings add nothing.

**From where you are:** everything after the furthest episode you have watched counts as left. Episodes you skipped earlier on do not.

**Worked example (one 10-episode season, lean).** Ratings: E1 8.0, E2 8.2, E3 6.5, E4 8.0, E5 7.4, E6 8.1, E7 9.0, E8 7.9, E9 8.0, E10 8.4.

- Average 7.95, spread 0.62.
- Lean bar: 7.95 − max(0.1, 0.5 × 0.62) = 7.64. Budget: floor(10 × 0.3) = 3.
- Protected: E1 (premiere), E10 (finale), E7 (best).
- At or below 7.64 and unprotected: E3 (6.5) and E5 (7.4). Both are skipped; 8 of 10 are kept.
- At light the bar is 7.95 − 0.62 = 7.33 and the budget is 1, so only E3 is skipped.

## When there's nothing to show

- **Fewer than 20 aired episodes** (`MinEpisodes = 20`): `available` is false and the page shows "It has N episodes; the essential cut is for shows with 20 or more."
- **Fewer than 80% of aired episodes rated** (`MinRatedShare = 0.8`) and no episode has a note: "Only N of its M episodes are rated, too few to tell the essential ones." A show with at least one note can be cut even when too few episodes are rated.
- **Show not known to Analytics:** the endpoint answers 404 and the page says "This show has no episodes in Insights yet."
- The teaser shows nothing when the cut is unavailable or saves no time.

## API

`GET /api/v1/shows/{showId}/essential-cut?level=lean` on Analytics.API.

- `level`: `light`, `lean` (default) or `essentials`, case-insensitive.
- 200 with the cut; 400 (validation problem on `level`) for another value; 404 when the show is unknown or the flag is off for the caller; 401 when signed out.

```json
{
  "showId": "…", "title": "…", "level": "lean",
  "available": true, "reason": null,
  "full": { "episodes": 62, "minutes": 2976 },
  "cut":  { "episodes": 51, "minutes": 2448 },
  "seasons": [
    { "number": 1, "episodes": 7, "kept": 7, "minutesSaved": 0,
      "items": [ { "episodeId": "…", "episodeNumber": 1, "title": "…", "rating": 8.9, "keep": true,
                   "why": "series-premiere", "watched": true, "note": null, "noteSource": null } ] }
  ],
  "skips": [ { "seasonNumber": 2, "fromEpisode": 4, "toEpisode": 5, "episodes": 2, "minutes": 96,
               "averageRating": 7.9, "seasonAverage": 8.6, "noted": false } ],
  "progress": { "nextEpisodeId": "…", "nextSeason": 2, "nextEpisode": 3,
                "fullRemaining": { "episodes": 53, "minutes": 2544 },
                "cutRemaining":  { "episodes": 43, "minutes": 2064 } },
  "noted": 0
}
```

When `available` is false, `cut` equals `full`, `seasons` and `skips` are empty and `progress` is null. `progress` is also null when you have watched nothing.

## In the code

- Rules: `src/TvTracker.InsightsEngine/Viewer/EssentialCut.cs`
- Endpoint: `src/Services/Analytics/Analytics.API/Apis/EssentialCutApi.cs` (also `RatingsAsync`, the ratings other insights share)
- Notes: `EpisodeNoteCopy` in `src/TvTracker.InsightsEngine/Facts/ShowFacts.cs`; marks in `EpisodeMarks` (`src/TvTracker.IntegrationEvents/ResearchEvents.cs`)
- UI: `src/Clients/TvTracker.UI/Pages/EssentialCutPage.razor`, `Components/EssentialCutTeaser.razor`, `Models/EssentialCut.cs`
- Client: `AnalyticsClient.GetEssentialCutAsync`
- Tests: `tests/Analytics.UnitTests/EssentialCutTests.cs`; `tests/Analytics.IntegrationTests/PaidInsightsApiTests.cs` (`The_essential_cut_says_why_a_short_show_has_none`)
