# Highlights

The few findings about a show worth knowing first, as up to six coloured cards, each with a short kicker, a big headline and a line of detail.

![Highlights in the app](img/highlights.png)

## Where to find it

At the top of the Insights section ("What the numbers say") of the show page, `/shows/{id}`, under the tags: `ul.insight-highlights` (aria-label "Highlights").

## Who gets it

- The list itself has no flag and needs sign-in, like the rest of the section.
- Each card follows the flag of the insight it comes from. A card whose flag is off (or not in your plan) is hidden:
  - Season verdict: `season-verdict` (off by default).
  - Worth it?: `worth-it` (on, every plan).
  - Gets good: `gets-good` (on, every plan).
  - The ending: `endings` (on, every plan).
  - Forecast cards ("Season N, likely", "Overdue", "Coming back?"): `forecasts` (on; Pro and Family).
  - Scheduled next season, Episode to episode, The arc, Season finales: no flag.

## What it shows

Colours: green is good news, amber a caveat, red a warning, blue neutral. In this order, each only when its insight has something to say:

| Kicker | Headline | Detail | Colour |
| --- | --- | --- | --- |
| "Season 3 just ended" | The [season verdict](season-verdict.md), e.g. "Its best season yet" | "Rated 8.6 · others 8.1 · finale a high point · 12 of 20 here finished it" | green, amber or blue |
| "Worth it?" | "44 · Mixed" (see [Is it worth it?](worth-it.md)) | The factor with the largest points either way, else "Rated 8.2 · 62 h to watch" | green (worth it), blue (mostly), amber (mixed), red (hard to recommend) |
| "Gets good" | "At S02E03" or "From episode 1" (see [When it gets good](when-it-gets-good.md)) | "4 h in · rated 7.1 → 8.1" or "Opens at 8.3, as good as what follows" | blue for a turn, green from the start |
| "The ending" | The [landing](does-it-stick-the-landing.md) verdict | "Finale 9.4 · typical episode 8.3" | green, red, amber or blue |
| "Season 4" | When it starts, relative to now, e.g. "In 12 days" (see [Next season premiere](next-premiere.md)) | The date, and "catch up: 30 episodes, …" | blue |
| "Season 4, likely" | "Mar 2027" (see [What's next](whats-next.md)) | "Nov 2026 to Sep 2027" | blue |
| "Season 4" | "Overdue" | "Would usually have started by Sep 2027" | amber |
| "Coming back?" | "91%" | "of 120 comparable seasons got another · a weak signal" | blue |
| "Episode to episode" | "Steady", "Varied" or "Rollercoaster" (see [Episodes](episodes.md)) | "Rating spread 0.41" | green (steady), amber (rollercoaster), blue (varied) |
| "The arc" | "Still peaking" or "Peaked in season 2" (see [Season by season](season-by-season.md)) | "Season 5 is its best yet (8.9)" or "From season 4 on, it never got back there" | green or amber |
| "Season finales" | "Big finales" | "4 of 5 beat the rest of their season" | green |

## How it's worked out

The list is put together in the UI (`InsightHighlights`) from the show's insights document. Nothing is computed on the server for it.

1. Cards are added in the order of the table.
2. **Next season**: a scheduled premiere wins. The forecast card ("likely" or "Overdue") is used only when there is no scheduled premiere.
3. **The arc** card appears only when the best season is the latest rated one ("Still peaking") or a decline was found. A show that peaked and held up gets no card.
4. **Season finales** appears only when at least 2 finished, rated seasons were compared, more than half of their finales beat the rest of their season, and the average difference is at least 0.2.
5. The first `Max` = 6 cards are kept. This cut is made before the flags are applied, so a card hidden by its flag still takes one of the six places.

**Example.** A running show between seasons has a worth-it score, a turn, a forecast start date, a renewal outlook, a "varied" spread, a decline and big finales. It has no season verdict, landing or scheduled premiere. The cards are: Worth it?, Gets good, Season N likely, Coming back?, Episode to episode, The arc. Season finales would be seventh and is cut.

## When there's nothing to show

The list is absent when no card applies. A show with few ratings, no followers' data and nothing scheduled may have none.

## API

No endpoint of its own. It reads `seasonVerdict`, `worthIt`, `getsGood`, `landing`, `nextPremiere`, `outlook` and `patterns` from `GET /api/v1/shows/{showId}/insights` (Analytics.API, signed in).

## In the code

- `src/Clients/TvTracker.UI/Components/InsightHighlights.razor`: the cards, their order and the limit.
- `src/Clients/TvTracker.UI/Components/SeasonVerdictText.cs`, `WorthItPanel.razor` (`Headline`, `Tone`), `LandingPanel.razor` (`Headline`), `Feature.razor` (flag check per card).
- `src/Clients/TvTracker.UI/Components/ShowInsightsPanel.razor`: where it sits.
