# Insights

One page for each insight TvTracker works out: where it is in the app, who gets it, what it shows, how it is worked out, what happens when there is nothing to show, its API and where the code is.

An insight here is something computed from ratings, air dates and what members watched, follow and rate. The one exception is [From viewers](from-viewers.md), which members write.

## About the screenshots

The screenshots are the app's own pages, rendered with an invented sample: about twenty made-up shows and a member, "ann", on the Family plan with every flag on. Her history and the sample community's were run through the real insights engine, so every figure in a picture is one the rules produced.

- Two panels show hand-written sample content, because nothing computes it from a history: the twins listed under [DNA twins](dna-twins.md) and the tips under [From viewers](from-viewers.md).
- [Loved shows](loved-shows.md) has no screen of its own, so it has no picture.
- [Taste Match](taste-match.md) shows the screen a match starts from.
- Tall pages are cut off at the bottom.

## On a show's page

The Insights section of `/shows/{id}` ("What the numbers say") and the panels around it. Computed hourly by `Analytics.Worker` from the rules in `TvTracker.InsightsEngine` (`Shows/`, `Tags/`, `Forecasts/`).

| Insight | What it is | Flag | Plans |
| --- | --- | --- | --- |
| [What the numbers say](what-the-numbers-say.md) | The Insights section of a show page: the show's computed insights in one place. | none | Every plan |
| [Highlights](highlights.md) | The few findings about a show worth knowing first, as up to six coloured cards, each with a short kicker, a big headline and a line of detail. | per card | Every plan |
| [Show tags](show-tags.md) | Short labels for how a show is released and watched, such as "Bingeable", "Drops all at once" or "Fan favorite", each with the fact behind it. | none | Every plan |
| [Is it worth it?](worth-it.md) | A 0-100 score for whether the hours a show takes pay off, with every part behind the score listed. | `worth-it` (on) | Every plan |
| [When it gets good](when-it-gets-good.md) | Says whether a show is good from its first episode or, for a slow starter, the episode where it turns and how long it takes to get there. | `gets-good` (on) | Every plan |
| [Does it stick the landing?](does-it-stick-the-landing.md) | For a show that has ended: how its finale and final season rate against the rest of the show. | `endings` (on) | Every plan |
| [Season by season](season-by-season.md) | A chart of each season's rating, with the best and weakest season marked, whether the show is getting better or worse, and where it peaked. | none | Every plan |
| [Episodes](episodes.md) | A show's episodes in numbers: how even they are, how its season finales do, its best episodes, the best of each season, and how the ratings spread. | none | Every plan |
| [What's next](whats-next.md) | Forecasts for a show that is still running: whether it is likely to come back, when the next season is likely to start, and how the next season is likely to rate. | `forecasts` (on) | Pro, Family |
| [Season verdict](season-verdict.md) | For a few weeks after a season ends: how it rated against the show's other seasons, how its finale did, and how many viewers here who started it have finished it. | `season-verdict` (off) | Every plan |
| [Next season premiere](next-premiere.md) | When a show's next season starts, once it is scheduled or announced with a date, and how much there is to watch first to be ready for it. | none | Every plan |
| [Show DNA](show-dna.md) | A profile of how a show is made and how it plays out: up to twelve traits, each placed on a scale between two plain-language ends, such as "Short episodes" and "Hour-long episodes". | `show-dna` (on) | Every plan |
| [DNA twins](dna-twins.md) | Shows that are made like this one but are about something else: the same shape (release, length, finales and so on) in other genres. | `dna-twins` (on) | Pro, Family |
| [Who's watching](whos-watching.md) | How this app's viewers get through a show: how many watched each season, the episode after which most of those who stop do so, and the share who are up to date. | none | Every plan |
| [Shared cast](shared-cast.md) | Other shows in the catalog that share an actor, or a character, with this one. | none | Every plan |
| [From viewers](from-viewers.md) | Tips about a show or an episode written by people who watched it, with the ones most viewers found helpful first. | `community-insights` (off) | Every plan |

## Across the catalog

Lists made across shows from the per-show results (`Lists/` in the engine).

| Insight | What it is | Flag | Plans |
| --- | --- | --- | --- |
| [Discover](discover-lists.md) | Ten ranked lists of shows across the whole catalog, each built from one rule: hidden gems, most consistent, rollercoasters, best finales, bingeable, weekend binges, fan favorites, worth your time, worth the wait and great endings. | none | Every plan |
| [Top episodes](top-episodes.md) | The best single episodes in the catalog, overall or within one genre: great episodes of shows that are themselves well regarded. | none | Every plan |
| [Premieres coming up](premieres-coming-up.md) | Every season in the catalog that starts in the next 60 days, with how much there is to watch first and how many people here started following the show lately. | none | Every plan |
| [Seasons that just ended](seasons-that-just-ended.md) | A list of the seasons across the catalog that finished in the last few weeks, each with a verdict: how it rated against the show's other seasons, how its finale did, and how many viewers here finished it. | `season-verdict` (off) | Every plan |
| [Network report cards](network-report-cards.md) | A card for every network and streaming service with enough shows in the catalog: how its shows rate, how its ended shows end, how often a season is followed by another, and how long it keeps viewers waiting. | `network-reports` (on) | Pro, Family |
| [Your services](your-services.md) | Pick the streaming services you pay for and see what each one costs per hour you actually watched on it, and whether the shows you follow give you a reason to keep it. | `your-services` (on) | Pro, Family |
| [TV time machine](tv-time-machine.md) | A week of TV history: what premiered, what ended and which episodes stood out. | `time-machine` (on) | Pro, Family |
| [Creator fingerprint](creator-fingerprint.md) | A creator's style, read from the shows they created or developed: the traits those shows share, where they differ, other people's shows made the same way, and creators with a similar style. | `creator-fingerprint` (off) | Every plan |
| [Insights (person page)](actor-insights.md) | What the catalog's shows say about an actor: how their shows rate, their best-rated show, the years their shows aired, who they keep working with, and how many people here follow their shows. | none | Every plan |

## About you

Worked out for one viewer when the page asks, from their own watches, follows and ratings (`Viewer/` in the engine).

| Insight | What it is | Flag | Plans |
| --- | --- | --- | --- |
| [Your taste](your-taste.md) | How your star ratings compare with TVmaze's, the genres you rate highest, how much you watched in each of the last 12 months, and how many of your shows you are caught up on, still watching, or have dropped. | none | Every plan |
| [Streaks](streaks.md) | How many days and weeks in a row you have watched something, and which airing shows you keep up with, episode after episode, within a week of each one airing. | `streaks` (on) | Every plan |
| [Your TV clock](your-tv-clock.md) | When you watch: a week-by-hour picture of your last year of viewing, what kind of viewer that makes you, how your sittings go, and when you watch each of your top shows. | `tv-clock` (on) | Pro, Family |
| [Your TV life](your-tv-life.md) | Every year of your life as a timeline: the biggest shows that premiered and ended that year, and what you watched in it. | `tv-life` (on) | Pro, Family |
| [Year in TV](year-in-tv.md) | A recap of one year of your viewing: how much you watched, your top shows, your rhythm, how your taste moved since the year before, and what you finished, caught up on and left behind. | `year-in-tv` (on) | Pro, Family |
| [It's complicated](its-complicated.md) | Your relationship status with every show you follow or have started, in the words people use for their own (going steady, ghosted, situationship), and your overall status with TV. | `its-complicated` (on) | Every plan |
| [Your backlog](your-backlog.md) | The shows you follow but have not started, ranked by how much they are likely worth your time, each with a plain verdict. | `backlog-triage` (on) | Every plan |
| [Essential cut](essential-cut.md) | A shorter way through a long show. | `essential-cut` (on) | Pro, Family |
| [Catch-up planner](catch-up.md) | For a show with a new season on the way, it tells you how much you still have to watch, how much that is per week, and whether that is realistic at the pace you usually watch. | `catch-up` (on) | Pro, Family |
| [Previously on…](previously-on.md) | A short rewatch for coming back to a show after a long break. | `refresher` (on) | Pro, Family |
| [Worth going back?](worth-going-back.md) | For a show you stopped watching part-way, it tells you whether what is left is better than, the same as, or worse than the stretch where you stopped. | `worth-going-back` (off) | Every plan |
| [Will you finish it?](will-you-finish-it.md) | For a show you are part-way through, it lays out the facts that decide whether you will finish: your pace and the date it gets you to the end, whether you have stalled, how you did with other shows from this far in, and what lies ahead. | `forecasts` (on) | Pro, Family |
| [Waiting room](waiting-room.md) | The running shows you are caught up on, with when each one is back: the date when it is set, otherwise a forecast, otherwise "no word yet". | `waiting-room` (on) | Every plan |
| [While you wait](while-you-wait.md) | For each show you are caught up on that is coming back, it suggests up to three finished shows you could watch from start to end before the return, chosen for how much they resemble the show you are waiting for. | `while-you-wait` (on) | Pro, Family |
| [Fits your time off](fits-your-time-off.md) | You say how many hours you have (a day, a weekend, a week off) and it suggests finished shows you can watch from start to end in that time, so you get the ending too. | `time-off` (off) | Every plan |
| [Spoiler watch](spoiler-watch.md) | It tells you which of your shows have spoilers going round right now, how risky each is, how much you would need to watch to be safe, and when the risk should calm down. | `spoiler-watch` (on) | Pro, Family |
| [Call it](call-it.md) | Predict what a show's next season will rate before it premieres. | `call-it` (on) | Every plan |
| [Where do I know them from?](where-do-i-know-them-from.md) | On a show's cast list, it tells you which actors you have seen before, in which of your shows, and who they played there. | `known-faces` (off) | Every plan |
| [Reunion radar](reunion-radar.md) | Other shows where two or more actors from a show you love work together again. | `reunion-radar` (on) | Pro, Family |
| [Taste twins](taste-twins.md) | The people here whose show ratings track yours, kept anonymous, and the shows they loved that you have not rated, followed or watched. | `taste-twins` (on) | Pro, Family |
| [Taste Match](taste-match.md) | A member sends a friend a link, the friend answers with the shows they love (no account needed), and both see a score for how well their TV tastes match, what they share, where they differ, and shows to watch together. | `taste-match` (on) | Every plan |
| [Loved shows](loved-shows.md) | The shows you love, each with a weight for how much, and every show you already know. | `makers-for-you` (on) | Pro, Family |

## Flags and plans

- A flag is a feature flag in `flagd.json`; "on" or "off" is its default there.
- "Pro, Family" means the flag has `"plans": "plus,family"`. `plus` is the key of the plan the app calls Pro. While the `plans` flag is off, no plan limit applies.
- Every insight needs sign-in, except opening and answering a Taste Match link.
