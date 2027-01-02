# TV Tracker

A TV Time–style app for tracking shows: what you follow, what you've watched, when new episodes air, and what to watch next.

> [!WARNING]
> **AI-Generated Experiment:** Roughly 90% of this project was created using AI as an experiment to better understand AI capabilities and workflows. Expect rough edges, unoptimized code, or unexpected behavior—please review the code carefully before using it in production.

Built as eShop-style microservices on .NET 10 and Aspire, with a Blazor web app and a MAUI Blazor Hybrid mobile app
that share one Razor component library. The design behind it is in the "TV Tracker – Service Design" doc.

> **Build status:** everything builds without errors with `dotnet build` on the .NET 10 SDK. The MAUI app
> (`src/Clients/MobileApp`) needs the MAUI workload: its Android build compiles, and makes a signed app bundle for
> Google Play (Mobile app, Releasing the Android app); it has not been run on a device from this repository's CI, and
> iOS has not been built.

What sets it apart: universes and their timelines, the essential cut, Tonight's plan, the waiting room with forecasts
of when a show is back, search by meaning and computed show tags. Many more features are built but off by default
(see [Feature flags](#feature-flags)); each is described below.

## Prerequisites

- .NET 10 SDK
- Docker Desktop or Podman (Aspire runs PostgreSQL, Redis, RabbitMQ, Keycloak and Docker Model Runner as containers)
- The Aspire CLI (`dotnet tool install -g Aspire.Cli`, or Aspire's install script): the AppHost uses its bundle
  (`AspireUseCliBundle`), and it gives `aspire secret` and `aspire terminal` below
- For the mobile app only: the MAUI workload (`dotnet workload install maui`), plus Xcode for iOS or the Android SDK for Android

## Setup guides

- [Set up Google sign-in](docs/setup-google.md)
- [Set up payments](docs/setup-payments.md) (Stripe, Polar and Google Play)

## Run it

```bash
dotnet run --project src/TvTracker.AppHost
```

The Aspire dashboard opens. The first run pulls container images and imports the Keycloak realm, so it takes a few minutes.
When everything is running, open the `webapp` link and sign in:

- Demo user: **demo / demo**
- App admin: **admin / admin**, who gets Settings → Admin (the feature flags page). It's a user of the app's realm,
  separate from Keycloak's own console admin.
- Or create an account from the sign-in page (Keycloak handles sign-up and password reset)

The catalog is filled from **[TVmaze](https://www.tvmaze.com/api)** (free, no API key). Every hour the sync worker imports the 40 most
popular shows airing today: the US and GB broadcast schedules plus streaming, without news, talk, sports and daily soaps.
The catalog grows as the schedule changes. Imported shows are refreshed when TVmaze says they changed (its update
list, read hourly), and a show is refreshed promptly when someone follows it; otherwise every 3 days while an episode
has just aired, weekly while running, and monthly once ended. The first sync takes a minute or two, because calls are
throttled to stay under TVmaze's limit of 20 calls every 10 seconds, and searches and history imports go ahead of the
background jobs. Settings are under `TvMaze` in `Catalog.SyncWorker/appsettings.json`.

TVmaze still calls some long-finished shows "Running" (Girls, Peaky Blinders). A show with nothing aired for 4 years and
nothing scheduled is shown as ended until a new episode is scheduled. Users' follows, watches and ratings are re-sent
daily to the services that keep copies of them, so a lost event repairs itself within a day.

If TVmaze's combined show request fails (a 5xx after the retries; seen during an outage), the sync worker switches to
separate requests for 15 minutes. It fetches the show, episodes, seasons, cast and images in parallel; those kept
working when the combined request didn't.
- **Needed:** the show, episodes and seasons. If one of them fails, the show isn't imported this time.
- **Optional:** cast and images. If they fail, the show imports without them, and a refresh keeps what it already had.
- **One show at a time:** a show TVmaze keeps failing is skipped (imports), retried in an hour (refreshes and the
  creatives backfill), and doesn't stop the others.

Search finds any show on TVmaze, not just imported ones. Before searching, Catalog.API asks the sync worker
(`POST /api/v1/imports/search`, internal only) to import TVmaze's top 5 matches it doesn't have yet, then searches the catalog.
A new search term takes a second or two. Each term goes to TVmaze at most once every 6 hours. If the worker is down or takes
longer than 10 seconds, search returns what the catalog already has, and the import still finishes for the next search.

Search is forgiving about how a title is typed. Titles containing the term come first, best match first: the show
whose title is the term (with or without a leading "The"), then titles with a word starting with it, then the rest,
most popular first within each. Case and accents never matter ("elite" finds Élite, "pokemon" Pokémon). When fewer
than five titles contain it, titles spelled nearly the same follow (Postgres `pg_trgm`): "breakng bad" finds Breaking
Bad, "greys anatomy" Grey's Anatomy. Both kinds of match use a trigram index on the title with accents removed. The search page suggests catalog shows as you type (`GET /api/v1/shows/suggest`), lists people whose
name matches above the results with the shows they're known for (`GET /api/v1/people/search?q=`, cast members
only), and puts shows that match by meaning rather than title under their own heading.

Search also matches by meaning. After the title matches come up to 30 shows whose title, genres, network and summary are close in meaning ("naval crime investigators" finds NCIS,
"cooking competition" finds The Great British Bake Off). The vectors come from all-MiniLM-L6-v2, run locally with ONNX
Runtime (`Catalog.Embeddings`), so there's no API key or extra container. The model (about 90 MB) is downloaded from
Hugging Face on first start, checksummed, and cached in the user's local app data folder (`Embeddings:ModelDirectory`
to change it). Until it loads, search matches titles only.

The model is a setting: `Embeddings:Model` in the AppHost's `appsettings.json`. The AppHost passes its whole
`Embeddings` section to Catalog.API and the sync worker, so both use the same model. Three are built in:

| Model | Runs | Notes |
| --- | --- | --- |
| `all-MiniLM-L6-v2` | In-process (ONNX), ~90 MB download | Fast; matches below a cosine distance of 0.65 |
| `bge-small-en-v1.5` | In-process (ONNX), ~130 MB download | About twice as slow; separates related from unrelated shows more clearly, and finds some that MiniLM misses ("time travel mystery in a small german town" → Dark); matches below 0.45 |
| `dmr/qwen3-embedding-0.6b` (default) | Docker Model Runner, ~640 MB model | Ranked best of the server models on the test searches (top-1 30/41, top-3 34/41, against nomic's 18 and 27); ~130 ms a search on a CPU; matches below 0.46 |
| `dmr/nomic-embed-text-v1.5` | Docker Model Runner, ~270 MB model | The previous default; matches below 0.38 |

**Docker Model Runner** serves models from Docker Hub's `ai/` namespace over an OpenAI-compatible API. It runs the
default model, so semantic search needs nothing installed beyond Docker.
- **Container:** the AppHost runs `docker/model-runner` as the `model-runner` container, on CPU. Models are kept
  in the `tvtracker-model-runner` volume.
- **First start:** the sync worker pulls the model from Docker Hub (~640 MB). Until it's ready, search matches
  titles only, then the catalog is embedded within a few minutes. If the pull fails, for example because Docker Hub
  rate-limits it, it retries every minute.
- **Your own Model Runner:** set `ModelRunner:Url` in the AppHost's configuration (e.g. `http://localhost:12434`)
  to use one that's already running instead of the container.
  - With Docker Desktop: enable Model Runner with host-side TCP support. It can use your GPU.
  - With Docker Engine: install the `docker-model-plugin`.
  - The sync worker pulls the model there too, if it's missing.
- **Endpoint:** the AppHost sets `Embeddings:Endpoint` for every server model to its Model Runner. A model's own
  `Embeddings:Models:{id}:Endpoint` takes precedence; without either, it's `http://localhost:12434/engines/v1/`.
- **In-process instead:** set `Embeddings:Model` to `all-MiniLM-L6-v2`, which ranked best on the earlier test
  searches and needs no server. The AppHost then doesn't start Model Runner at all.
- **Other servers:** any server with the same `POST /embeddings` API works (llama.cpp, Ollama, vLLM).
- **When it's down,** or doesn't have the model, search answers with title matches only, and the sync worker
  embeds once it's back. Each service logs one warning per outage.
- **Another model:** add it under `Embeddings:Models:{id}` with `Source: Server`, `ServedModel` (e.g.
  `ai/embeddinggemma`), `Dimensions: 384`, `MaxDistance`, and the model's `QueryPrefix` and `DocumentPrefix`.
  - Set `Truncate: true` for a model trained to be shortened (Matryoshka models such as Qwen3-Embedding, nomic and EmbeddingGemma):
    its longer vectors are cut to the column's 384 dimensions.
  - A model that makes 384 dimensions natively needs no truncation. A longer one without `Truncate` is refused,
    since cutting other models loses most of their meaning.

**Qwen3-Embedding 0.6B** became the default after 41 test searches over the 846-show catalog ("chemistry teacher
becomes a drug dealer" → Breaking Bad, "vets in the yorkshire dales" → All Creatures Great and Small): it put the
expected show first for 30 and in the top 3 for 34 (MRR 0.78), against nomic's 18, 27 and 0.57. It finds what nomic
missed (Stranger Things, The Sopranos' therapist, The Expanse) and keeps unrelated searches ("knitting patterns for
beginners") at 0.46 or further, where nomic let them within its cutoff. MiniLM and bge-small weren't run on this set.

An earlier comparison, on 42 test searches over a 595-show catalog (TVmaze's top 500 plus the hourly imports), MiniLM put the expected show
first for 27 and in the top 3 for 35; bge-small did so for 24 and 31, and found slightly more of the expected shows in
the top 10 (84% against 82%). Each model wins different searches: bge-small finds Dark for "time travel mystery in a
small german town" (10th against 64th) and The Mandalorian for "bounty hunter protects a child in a galaxy far away"
(31st against 213th); MiniLM finds Breaking Bad and Doctor Who from descriptions bge-small misses. With both cutoffs,
8 unrelated searches ("best mortgage rates", "replace a car battery") match nothing, apart from bge-small matching
"best mortgage rates" to two property shows. MiniLM ranks better than bge-small and runs about 2.5× faster. Changing the model re-embeds the catalog within a few minutes; until then semantic
results are limited to the shows already embedded with the new model. Any built-in setting can be overridden, e.g.
`Embeddings:Models:bge-small-en-v1.5:MaxDistance`, and another BERT-style ONNX model with a WordPiece `vocab.txt` can be
added under `Embeddings:Models:{id}`: `BaseUrl`, `OnnxSha256`, `VocabSha256`, `Dimensions`, `MaxDistance`, plus
`Pooling` (`Mean` or `Cls`), `MaxTokens`, `QueryPrefix` and `DocumentPrefix` as the model needs. Models must make
384-dimension vectors, the size of the `show_embeddings` column; services refuse to start otherwise. The sync worker embeds new and refreshed shows every 30 seconds
and keeps the vectors in `show_embeddings`, a pgvector column with an HNSW index. Postgres runs from the
`pgvector/pgvector` image for that.

**Universes** (`/universes`, and "Shared universe" on show pages) finds spin-offs, sequels, revivals, crossovers and
franchises. The 625-show dev catalog has 35, all real:
- **Shared characters:** the Marvel shows (10, with Agents of S.H.I.E.L.D., Hawkeye and Daredevil: Born Again),
  Dexter, Yellowstone, Bosch, Breaking Bad and Better Call Saul, Doctor Who and Torchwood, Frasier's revival.
- **Franchise names:** One Chicago, NCIS (7 shows), Star Trek (7), Star Wars, 9-1-1, FBI.

**Each universe's page:**
- **Timeline (the default):** one bar per show across the years, split into seasons, with today marked.
  - **Seasons:** aired seasons are solid and scheduled ones hatched; hover a season for its dates and episodes, or
    open a show's "Season dates" to list them (the way to them on a phone).
  - **When each started:** every later show says how long after the first it started ("Chicago P.D. · 1 year
    3 months after Chicago Fire", "Chicago Med · 3 years 1 month after").
  - **Overlap:** a line says how many ran at once ("All 3 on air together since November 2015"; for NCIS, "4 of
    these shows on air together since October 2026").
- **Watch order:** every episode of the universe's shows in the order it aired, so crossovers land in sequence.
  - **Show colours:** each row is coloured by show, with the list grouped by year.
  - **Crossover events** are marked when the shows' episodes share a title within a week. Found so far: One Chicago's
    "Infection" (Fire, then Med, then P.D.) and "In the Trenches", and NCIS's "Sister City" and "Pandora's Box"
    with New Orleans. Airing the same night isn't enough, since One Chicago airs back to back every week.
  - **Leaving shows out:** untick a show to drop it from the order; the address keeps the choice
    (`?view=order&hide=…`).
  - **Signed in:** the page tracks your place across all the shows. It shows how many aired episodes you've
    watched and the hours left, and the next episode with a "Mark watched" button. Ticking an episode marks it
    watched, and "Up to here" marks everything before it too.
  - **Opens where you are:** the year of your next episode, or the first year if you haven't started. A universe
    like NCIS has over 1,100 episodes, so only open years are drawn.
  - **API:** `GET /api/v1/shows/{id}/universe/watch-order` (public).
- **Crossover alerts** (`crossover-alerts` flag): when a crossover is coming up in a universe whose shows you follow:
  - **Notification:** two weeks ahead, once ("Crossover ahead: Reckoning. Airs across Chicago Fire, Chicago Med and
    Chicago P.D., starting in 6 days."), to followers of any of its shows, under the "new episodes" preference.
  - **Up Next:** "Crossover ahead" lists each show's part and air date, and where you are in it: caught up, so many
    to catch up on, not started or not following. The total to catch up on links to the universe's watch order.
  - **API:** `GET /api/v1/crossovers` (the next 30 days) and `POST /api/v1/crossovers` with `{ "showIds": [...] }`
    (those involving the shows), on Catalog.API, public.
- **Links:** a map of the shows with arcs joining linked ones. Colour shows the kind of link: continues the story,
  crossover, revival, or same franchise (dashed). Thickness shows how many characters they share. Selecting a show
  lists its links, with the characters and actors.
- **The address** holds the view (`?view=map`).

**How links are found:**
- **Characters:** TVmaze gives each show its own character ids, even for the same character in a spin-off, so
  characters are matched by name. The same actor playing a character with the same name counts, ignoring titles,
  nicknames and aliases ("Matt Murdock / Daredevil" matches "Matt Murdock").
  - Only scripted and animated shows count, and self roles and narrators don't.
  - A link needs two shared characters, or one with a full name.
- **Franchise names:** catch franchises whose crossovers are guest appearances, which TVmaze's main casts don't list.
  Two shows are one franchise when:
  - one title extends the other's name before a colon ("NCIS: Sydney" with "NCIS" or "NCIS: Origins"); or
  - both start with the same word and share two or more makers (creators, developers, executive producers):
    "Chicago Fire", "Chicago P.D." and "Chicago Med" share seven.

  One shared maker isn't enough: "Tyler Perry's …" shows share a producer, not a story.

**API:** `GET /api/v1/universes` and `GET /api/v1/shows/{id}/universe` (Catalog.API, public). The second includes
each show's season dates for the timeline. The universe map is cached for 30 minutes.

**Tonight's plan** (`/tonight`, linked from Home and Up Next; signed in) fills an evening from the shows you're
watching and your watchlist.
- **You choose:** the time (30 minutes to 3 hours, or any number), a mood (a chip such as "Light & funny" or
  "Mind-bending", or your own words), and Mix it up (up to three shows) or One show.
- **You get:** which shows, and how many of each one's next episodes, landing close to the time. Each pick says
  why ("Fits “Light & funny”", "You're in the middle of it", "On your watchlist").
  - Example: for 2 hours of "Light & funny", it gave two Ted Lasso episodes and two of The Patrick Star Show,
    exactly 2 hours.
  - **Swap** drops a show and plans again.
  - **Start watching** opens the first episode.
  - **I watched all of this** marks the plan watched.
  - The address holds the settings (`/tonight?minutes=90&mood=…&one=true`).
- **Tonight for two:** "Watching: With …" picks someone you follow (or "Plan tonight with …" on their page). The plan
  then comes from the shows you both follow or have started.
  - **Nobody skips anything:** it picks up after whoever is behind. Episodes the one ahead has seen are marked
    "Rewatch for …", and count for less, so a show you're level on wins.
  - **Too far apart:** a show where one of you is more than 3 episodes ahead is left out and listed below the plan.
  - **No titles:** episodes show as numbers, since the other person may not have seen them.
  - **We watched all of this** marks the plan watched for you; they mark their own.
  - Needs you to see their activity, as watching together does. Behind the `tonight-together` flag (and `social`).
  - **API:** `GET /api/v1/people/{id}/tonight?perShow=8` on Social.API.
- **How the mood is matched:** with the same vectors as search by meaning. If the embedding model is down, it
  plans from what you're watching alone and says so.
- **How it chooses:** see `TonightPlanner`.
  - **Score:** each show's score mixes its mood fit with continuity. A show watched in the last two weeks beats one
    left for months, and both beat starting something new.
  - **Choice:** a small knapsack over each show's next episodes, in order. It may run over by a few minutes (an
    episode rarely fits exactly), never more.
  - **Mixes:** in a mix, no show takes more than three-quarters of the evening, unless that would leave it under
    three-quarters full.
- **API:** `GET /api/v1/tonight/queue` (Catalog.API, signed in) gives the queue, with runtimes and the show's
  typical one where an episode has none. `POST /api/v1/shows/mood` (Catalog.API, rate-limited like search) scores
  shows against a mood.

**Where the cast went next** (on every show page, under the cast; `cast-afterwards` flag): for a show that has
ended, each main cast member's main roles in shows that premiered after the finale, earliest first; for a running show,
the roles they've taken since it started. It leads with the biggest of them (Breaking Bad: Bob Odenkirk as Jimmy
McGill in Better Call Saul) and says how many of the cast went on to another main role. Shows outside the catalog
link to a search, which imports them. Main casts only, as TVmaze lists them, so guest arcs and films don't appear;
members whose credits haven't been fetched yet are counted as pending. It works signed out.
- **API:** `GET /api/v1/shows/{id}/afterwards` (Catalog.API, public, cached an hour per show).

**From the makers** (TV's answer to following a director). Two parts:
- **From the same creators** (on every show page; `makers` flag, free): each of the show's creators and developers
  with their other shows, coming (soonest first) and newest first, with years and rating; projects TVmaze has
  in development with no date come last. Breaking Bad lists Vince Gilligan's Better
  Call Saul, Battle Creek and Pluribus. Shows outside the catalog link to a search, which imports them. It works signed out.
- **From the makers you love** (`/makers`, from For you; `makers-for-you` flag, Pro and Family): the creators and
  developers behind your 4- and 5-star shows and the ones you follow or watch, weighted by how much you love their
  shows. It lists what's new or coming from them, then their shows you haven't seen, best first: each pick's score is
  its makers' love × its rating / 10, and it says who made it and which of your shows you know them from.
- **Data:** the crew credits TVmaze returns with each maker's career (`/people/{id}/crewcredits`), already fetched for
  every creator and developer in the catalog, so it costs no extra calls. Executive producers aren't counted: their
  credits follow a production company. Until a maker's credits are in, the pages say so.
- **API:** `GET /api/v1/shows/{id}/makers` (Catalog.API, public, cached an hour); `GET /api/v1/me/loved` (Analytics.API,
  your loved and known shows) and `POST /api/v1/makers/for-you` (Catalog.API, signed in), which the page joins.

**Memorable lines** (on show and episode pages; `memorable-lines` flag): lines and short exchanges from
[Wikiquote](https://en.wikiquote.org), credited to it under CC BY-SA 4.0. The show page shows the three shortest
exchanges about the whole show (or, when its page has none, from the first episode with lines, which says the least),
with how many quotes there are across how many episodes. Each episode page shows up to six of its own, behind the
spoiler shield until you've watched it, and links Wikiquote for the rest. Shows without a Wikiquote page show nothing.
It works signed out.
- **Where they come from:** the sync worker finds each show's Wikiquote page through Wikidata (by TVmaze id), then
  reads the page and its season pages one at a time, ten seconds apart, most popular shows first, about a show a
  minute. Lines are refreshed every 60 days.
- **Not scripts:** scripts and transcripts are copyrighted (BBC Writersroom's, the only official ones online, forbid
  any computer analysis), so the app never fetches them. Wikiquote's quotes are chosen and kept short by its editors.
- **API:** `GET /api/v1/shows/{id}/quotes` and `GET /api/v1/episodes/{id}/quotes` (Catalog.API, public; 404 for a show
  with none).

**Who said it?** (`/who-said-it`, from Discover; `who-said-it` flag): a round of five lines from Memorable lines,
each with three or four of the show's characters to choose from. Signed in, every line comes from an episode you've
watched, and the choices are characters with lines in those episodes, so it can't spoil a scene or introduce someone
you haven't met. After each answer it says which episode the line is from. Signed out, or before any of your shows
have lines, it uses popular shows' first episodes instead, and says so.
- **API:** `POST /api/v1/quiz/who-said-it` (Catalog.API, public) with `episodeIds`, the watched episodes; the page
  gathers them from the member's progress for up to 20 started shows.

**TV atlas** (`/atlas`, from Discover; and "Where it's set" on show pages; `tv-atlas` flag): where shows are set, on a
world map. Signed in, it maps the shows you follow, with how many of them are on the map, the places with the most
shows, and your TV passport (the countries your shows have taken you to); "Popular shows" maps the catalog's 150 most
popular instead, and is what signed-out visitors see. Select a dot to see the shows set there. "Filmed in" maps where
the same shows were filmed instead, and **Stand-in cities** lists the filming places that play somewhere else (Atlanta
playing Indiana for Stranger Things). A show page says where it's set and where it was filmed, with a small map (dots
for settings, rings for filming places) and a line for each stand-in.
- **Where it comes from:** Wikidata's narrative and filming locations for each show (found by TVmaze id), kept when the
  place has coordinates on Earth. The sync worker looks shows up 100 at a time, most popular first, and again monthly. Plenty of
  shows have none (17 of a sample of 30 popular ones did), and those simply aren't on the map.
- **The map** is drawn from Natural Earth's public-domain land outlines, shipped with the app, so it loads no map tiles
  from anyone.
- **API:** `GET /api/v1/shows/{id}/settings` and `POST /api/v1/atlas` with `showIds` (Catalog.API, public; the page
  sends the user's follows, so the catalog never stores them).

**Episode lengths** (on show pages, and `/episode-lengths` from Discover; `episode-lengths` flag): how long a show's
episodes run, season by season. The show page draws a bar per season (its typical episode, in minutes) and says
whether episodes got longer, shorter or kept steady, and which season changed most. The Discover page lists the scripted
shows whose episodes grew and the ones that were trimmed, first season against latest, most popular first. It works signed out.
- **The rule:** each season's median runtime, so a long finale or special doesn't move it; seasons with fewer than
  three timed episodes are drawn faded and left out of the verdict. Longer or shorter means a fifth or more and at
  least eight minutes. Daily shows are left out.
- **API:** `GET /api/v1/shows/{id}/episode-lengths` (404 with fewer than two seasons to compare) and
  `GET /api/v1/episode-lengths` (Catalog.API, public).

**Between seasons** (on show pages, and `/season-gaps` from Discover; `season-gaps` flag): how long a show kept its
viewers waiting. The show page draws each wait between seasons as a bar, says how far apart seasons usually came and
which wait was longest, and for a running show how long it's been since the last episode and when it's back, if dated.
The Discover page lists popular scripted shows' longest waits (under five years), the shows revived after five years or
more, and the running shows with nothing new for a year or more. It works signed out.
- **The rule:** a wait runs from a season's last episode to the next season's first, from TVmaze's air dates; a next
  season with a date still to come counts as a scheduled wait. Daily shows are left out.
- **API:** `GET /api/v1/shows/{id}/season-gaps` and `GET /api/v1/season-gaps` (Catalog.API, public).

**Cast ages** (on show pages, and `/cast-ages` from Discover; `cast-ages` flag): how old the main cast was at a show's
latest episode (its finale, once it's ended), as bars, with the cast's median age and its youngest and oldest member; and
who grew up on screen (Stranger Things' Millie Bobby Brown, 12 → 21). The Discover page lists popular scripted shows
where two or more of the cast grew up on screen, and the youngest and oldest casts (Star Wars: Skeleton Crew's median
14, Slow Horses' 66). It works signed out.
- **Grew up on screen:** 6 to 15 at the first episode and 18 or over by the latest, in a run of up to 15 years.
- **A known gap:** TVmaze lists today's main cast without saying when anyone joined, so a later arrival can look like a
  child at the premiere (Kaley Cuoco joined Charmed in its last season). The run cap rules out most such cases, the list
  needs two per show, and both pages say so.
- **API:** `GET /api/v1/shows/{id}/cast-ages` and `GET /api/v1/cast-ages` (Catalog.API, public).

**Characters' names** (`/names`, from Discover; `character-names` flag): type a first name to find the TV characters who
share it (Jesse: Jesse Pinkman, Jesse Custer, Jesse Katsopolis and 18 more), how common it is (161st), how many there
were in each decade by the show's premiere, and who has it as a surname. Without a name, the page lists the most common
women's and men's names and each decade's top five. John is first by far (243 characters), three times Sarah, the
most common woman's name. Each result links to its show page when the show is in the catalog. It works signed out.
- **Where the names come from:** the main casts of shows across TVmaze (the actors' cast credits), plus the catalog's
  casts; about 21,000 characters with a first and last name. Titles ("Detective", "Dr.", "Lady"), nicknames in quotes
  and self roles are left out, and a one-word role ("Bartender") isn't counted, since it can't be told from a name.
- **Women's and men's names** go by the actor's gender on TVmaze, so a voice role can land on the other side.
- **API:** `GET /api/v1/character-names` and `GET /api/v1/character-names/{name}` (Catalog.API, public).

**Title formulas** (on show pages, and `/title-formulas` from Discover; `title-formulas` flag): shows whose episode
titles follow a pattern, found in TVmaze's titles rather than listed by hand. Friends' "The One…" (234 of 236), Monk's
"Mr. Monk…", Scrubs' "My…", Stranger Things' and The Mandalorian's chapters, 24's "Day…", and The Big Bang Theory's
"The…" (278 of 279). The show page gives the formula, the first three titles that follow it, and the ones that break it
(Friends: only the finale, "The Last One"); titles you haven't watched stay behind the spoiler shield. The Discover
page lists scripted and animated shows by kind: the same opening, chapters and parts, and always the same article. It
works signed out.
- **The rule:** the most common opening of one to three words. A phrase counts from two in five titles, one word from
  three in five, and "The" (or another language's article) from nine in ten. Placeholders such as "Episode 5" and
  "TBA" are left out, as are daily shows, and a show needs six real titles.
- **API:** `GET /api/v1/shows/{id}/title-formula` (404 when there's none) and `GET /api/v1/title-formulas` (Catalog.API, public).

**Episode grid** (on show pages; `episode-grid` flag): every regular episode's TVmaze rating, one row per season and one
square per episode, coloured from green (8.5+) to red (under 6), with each season's average at the end of its row. Above
it, the best and weakest episodes and the best run of five in a row: Game of Thrones peaks with "Blackwater" (9.2) and
bottoms out with its finale (5.3); The Simpsons' best run is in season 6. Each square opens its episode. Titles show only
for episodes you've watched, or with the spoiler shield off, and signed in, your watched episodes are outlined. Long
shows scroll inside the grid. It works signed out.
- **Left out:** specials, shows with fewer than six rated episodes, and daily shows (a season over 60 episodes).
- **API:** `GET /api/v1/shows/{id}/episode-grid` (Catalog.API, public; 404 when there's too little to chart).

**Birthdays** (`/birthdays`, from Discover; `birthdays` flag): the catalog's actors born on a day, best known first, with
the age they turn (or would have turned), round birthdays marked, and the role they're best known for: on 1 November,
Penn Badgley turns 40 (Joe Goldberg in You). Pick another day, or give your own birthday to see your birthday twins.
Your birthday stays on the device, like Your TV life's birth year; only the day is sent. It works signed out.
- **Best known** weighs every catalog role by the show's popularity and how high they're billed, so a lead outranks a
  supporting player in a show of the same popularity.
- **29 February** birthdays are listed on 28 February in other years.
- **API:** `GET /api/v1/birthdays?date=yyyy-MM-dd` (Catalog.API, public; the client sends its local date).

**Milestones** (`/milestones`, from Discover; `milestones` flag): shows about to reach their 100th, 150th, 200th, 250th,
300th, 400th, 500th… episode in the next four months, and those that did in the last 30 days, with the date in your time
zone and a countdown: Chicago Fire's 300th in 4 days, Law & Order: SVU's 600th, Abbott Elementary's 100th. Signed in,
the shows you follow are marked. Scripted and animated shows by default; a box adds every other kind (talk, news, reality, sports, game shows…). No
episode titles, since a milestone episode is often an event. It works signed out.
- **The catalog's count:** regular episodes in season and episode order, specials left out, so a network that counts
  its own way may celebrate one either side. A number TVmaze lists twice (a same-night crossover) counts once. Daily
  shows are left out.
- **API:** `GET /api/v1/milestones?all=true|false` (Catalog.API, public).

**Bring your history** (`/settings/import`, from Settings; `history-import` flag; free, signed in): import what you
watched elsewhere, dates included. It reads the official TV Time archive (the GDPR zip: `tracking-prod-records-v2.csv`,
`followed_tv_show.csv`, the older `seen_episode.csv`), the TV Time Out and Liberator files, a Trakt export (history or
watched JSON), IMDb's ratings or watchlist CSV, or any CSV with a show, a season, an episode and a date. The file is read in the app and only the episodes
and dates are sent, so Year in TV, Your TV clock and Streaks read your past as it happened; other importers keep the
episodes and lose the dates.
- **IMDb:** IMDb's exports list titles, not episodes, so a rated series is rated here (1 to 10 halved and rounded up: a 7
  or 8 is 4 stars) and a series on the watchlist is planned. Episodes and movies in the file are skipped (an episode row
  names its own IMDb id, not its show's or its number). A show you've already rated here keeps your rating.
- **Shows are found** by IMDb id, TheTVDB id (what TV Time uses) or by title and year, and added to the catalog when it lacks
  them, a few a minute, with progress shown; a title that can't be matched is listed with a search link, and importing
  the file again picks it up. Specials and numbering the catalog counts differently are reported, not guessed.
- **Dates:** TV Time's times have no zone and are read in your profile's time zone; a bare date lands mid-day; a watch
  with no date is marked as of today. The earliest time for an episode wins; rewatches aren't kept.
- **Limits:** a file of up to 64 MB. An archive is measured as it is unpacked, not by what it says of itself: up to
  5,000 files, 64 MB a file and 256 MB in all, 2 million rows, and a row of up to a million characters (a field of
  100,000). A JSON file is read an item at a time, each up to 4 MB. Past any of these the file is refused with the reason, and nothing is imported.
- **Nothing is undone:** episodes already marked stay as they are, so running an import twice adds nothing. Shows the
  export says you'd planned or stopped get that status; shows with watches are followed from their first watch.
- **API:** `POST /api/v1/history/resolve` (Catalog.API, signed in, up to 10 shows a call) and
  `POST /api/v1/watched/import` (Catalog.API, up to 500 watches with their times).
- **Sample files to try it with** are in `samples/history-import/`: a TV Time archive, TV Time Out files, a Trakt export,
  IMDb's ratings and watchlist, and a CSV by title, all made up, with real TheTVDB and IMDb ids.

**Every insight has a page of its own** in [`docs/insights`](docs/insights/README.md): where it is, who gets it, what
it shows, how it's worked out and its API, with a screenshot.

**Streaks** (`/streaks`, from Insights and Up Next; `streaks` flag; free, signed in): days and weeks in a row with
something watched, and the shows you keep up with as they air: each new episode watched within 7 days of airing,
episode after episode ("MobLand: 4 in a row, up to S02E06"). The page lists what's due to keep a run going ("S02E07 by
Fri 6 Nov keeps your 4-episode run") and says when a daily or weekly streak needs something watched today or this week.
- **Your time zone:** days and weeks are local (Monday to Sunday), and a streak stays alive until the end of the next
  day or week, so it isn't lost at midnight before the evening's episode.
- **Kept up:** episodes from before the first one you kept up don't count against you, an episode still inside its week
  is due rather than missed, and a whole season dropped at once counts if you watch it within the week. Episode numbers
  only, no titles.
- **Back-catalogue marks don't count** (8 or more of a show at once), as on Your TV clock and Year in TV.
- **API:** `GET /api/v1/me/streaks?tz=` (Analytics.API, signed in).

**Far from home** (`/far-from-home`, from Discover, and a section on show pages; `far-from-home` flag): actors born
outside the country their show is set in. Ted Lasso is set in England with Jason Sudeikis and Brendan Hunt born in the
US; The Boys is set in the US with Karl Urban and Antony Starr born in New Zealand; Fargo has Martin Freeman, and
Shōgun's leads were born in the US and New Zealand. The page lists popular shows whose leads (the first three billed)
were born elsewhere, and, for each country with ten or more shows set there, where their main casts were born: of 1,537
cast members in US-set shows, 133 were born in the UK and 79 in Canada. It works signed out.
- **Born, not from:** TVmaze gives a birthplace, not a nationality or an upbringing (Glenn Howerton was born in Japan
  and raised in Florida), so the page says "born in".
- **One setting country:** the setting is Wikidata's, as the TV atlas has it; a show set in several countries, or with
  no setting, has no section. Scripted shows only, since animated casts are voices.
- **API:** `GET /api/v1/shows/{id}/cast-origins` (204 when there's nothing to say) and `GET /api/v1/far-from-home`
  (Catalog.API, public).

**Same name** (`/namesakes`, from Discover, and a section on show pages; `namesakes` flag): other shows with the same
title, and what they share. Doctor Who (2005) lists the 1963 series and the 2023 one, which brings back David Tennant
and Catherine Tate; Ghosts (2021) lists the British Ghosts it came from; Matlock (2024) the 1986 Matlock. The page has
three lists of popular shows: **Came back** (some of the same cast), **Another country** (the same title and kind made
elsewhere, none of the cast) and **Years apart** (ten years or more, same country, none of the cast). Where TVmaze gives
a streaming show no country (Frasier on Paramount+), the language decides instead. It works signed out.
- **Facts, not claims:** a title alone can't tell a remake from a namesake (Friends of 1979 has nothing to do with
  Friends), so the page gives the years, network, country, kind and shared cast, and leaves the verdict to you.
- **Found by title:** the sync worker searches TVmaze for each catalog show's title, 20 shows a minute and each again
  monthly, so a new catalog fills in over the first hour. Case, punctuation, "&" and a trailing "(2024)" or "(US)" don't
  count; any other difference does. TVmaze's search returns 10 shows, so a very common title can miss some.
- **Not in the catalog:** a namesake the catalog doesn't have links to a search, which imports it.
- **API:** `GET /api/v1/shows/{id}/namesakes` and `GET /api/v1/namesakes` (Catalog.API, public).

**Six degrees** (`/degrees`, from Discover; `six-degrees` flag) finds the shortest chain of actors between any two
shows: someone from the first was in a second show with someone from a third, and so on, up to six actors. Game of
Thrones to The Office is two (Aidan Gillen to The Wire, Amy Ryan to The Office); Breaking Bad to Friends is three, through
two shows the catalog doesn't have yet (each is marked, with a search to add it). "Challenge me" picks two popular shows
that connect, says how many steps, and keeps the chain hidden until you ask. It works signed out.
- **Main casts only:** TVmaze lists a show's regulars, not guest roles, so chains run longer than the real world's, and
  reality, game and talk shows (whose casts play themselves) link to nothing. Of 40 random pairs of popular shows, 27
  connected (2 in one step, 8 in two, 17 in three, 1 in four); the 12 that didn't involved a reality or game show, or an
  anime whose cast has no other catalog credits.
- **API:** `GET /api/v1/degrees?from={id}&to={id}` (Catalog.API, public): the chain, 204 when none within six, 404
  for an unknown show. `GET /api/v1/degrees/challenge`: two shows and their distance.

**Mixtape** (`/mixtape`, from Discover and Blend; `mixtape` flag) is Blend for three to five shows: the shows that fit
all of them, not just one. Breaking Bad + Ozark + Better Call Saul gives The Lincoln Lawyer, Bosch and Criminal Minds;
Stranger Things + Severance + Black Mirror gives Travelers, Westworld and The Expanse; The Office + Superstore + Abbott
Elementary gives Seinfeld, The Good Place and Brooklyn Nine-Nine. Each pick shows how close it is to each show (a bar in
the shows' colours), the one it's closest to, and a genre it takes from one of them; shows you follow say so. The
address holds the shows, so a mixtape can be shared, and it works signed out.
- **How:** it averages the shows' search vectors, gathers candidates nearest the average and nearest each show, and
  ranks them by their distance to the farthest of the shows. Picks must be the same kinds of show as the mixtape's
  (three scripted shows give scripted picks).
- **API:** `GET /api/v1/shows/mixtape?ids=a,b,c` on Catalog.API.

**Blend** (`/blend`, and "Blend … with another show" on every show page) finds the shows that sit between two others:
Breaking Bad × The Office gives The Gentlemen, Brooklyn Nine-Nine and BEEF; NCIS × Friends gives Scrubs and
Brooklyn Nine-Nine. A slider leans the blend towards either show. Each match shows where it sits between the two and the
genres it takes from each. The address holds the blend, so it can be shared, and it works signed out.
- **How:** the same engine as Mixtape (`ShowMixer`, in `Catalog.Mixes`), for two shows with a lean: it mixes the two shows' search
  vectors, gathers the shows nearest the mix and nearest each of the two, keeps the same kinds of show, and ranks them
  by their distance to the farther of the two, so a show close to only one of them ranks low.
- **Checking search by meaning:** `dotnet run --project src/Tools/Catalog.ImportCli -- search-eval --cases <file>` runs the
  descriptions in a file of your own against the running app and reports where the show each
  describes comes (first, top three, MRR) and whether unrelated searches find nothing. `--out` and `--baseline`
  compare runs. It searches with `import=false`, so it adds nothing to the catalog.
- **Checking a change:** `dotnet run --project src/Tools/Catalog.ImportCli -- mix-eval --cases <file>` runs a list of mixes
  of your own against the running app (what each must and must not return); `--out` saves the
  answers and `--baseline` compares a later run with them. Mixtapes need `--token` of a member on Pro.
- **Follows from a blend:** a result links to the show with `?from=blend` (`mixtape` from Mixtape), and Catalog.API counts
  new follows by that source in the `follows.started` metric. A count only.
- **Loose blends:** when even the best match is farther from one show than search's cutoff for "similar"
  (Stranger Things × The Great British Bake Off), the page says the two have little in common.
- **API:** `GET /api/v1/shows/blend?a={id}&b={id}&lean=50` (lean 0-100, how much like the first show). The pickers use
  `GET /api/v1/shows/suggest?q=`: up to 8 catalog title matches, without the TVmaze import search does, so it's cheap
  enough to call as you type.

Search is rate limited (429 with `Retry-After` when over), per signed-in user, or per client IP for anonymous visitors
(the last `X-Forwarded-For` entry: the mobile gateway adds it, and the web app forwards each browser's address, captured
when the page loads). Calls with neither, from other services, share one larger limit. The web app doesn't retry 429s or
count them toward its circuit breaker, so one visitor hitting the limit can't affect others. Behind a reverse proxy, configure
ForwardedHeaders in the web app so it sees browsers' addresses rather than the proxy's. Separately, at most 30 new search terms a minute go to TVmaze across all callers; past that, search
answers from the catalog. Title suggestions (`shows/suggest`) are counted apart, with a larger allowance for typing: 60
in a burst and then five a second for each visitor (`SuggestPerClientBurst`, `SuggestPerClientPerMinute`; the boxes ask
at most four times a second), and a term over 120 characters gets none. Limits are under `SearchRateLimit` in
Catalog.API's configuration (see `SearchRateLimitOptions`).

The catalog has one source at a time, set by `Catalog:Provider`: `tvmaze` (the default), `wikidata`, `tvdb` or `mock`.
To work offline, set `Catalog:Provider` to `mock` to use `MockCatalogProvider`: 24 invented shows whose air dates are relative
to the current week, so there are always episodes that aired recently and episodes coming up. They have no pictures unless
`Catalog:MockPictures` is the address of a folder of them (`scripts/store-screenshots` draws a set). Shows are stored per provider,
so switching leaves the other provider's shows in the database without refreshing them. Set it in the AppHost's
configuration (`Catalog__Provider`), which passes it to the sync worker and Catalog.API alike.

**Wikidata as the catalog** (`Catalog:Provider=wikidata`): the catalog from [Wikidata](https://www.wikidata.org), whose data
is CC0 (no licence terms at all), with each show's overview from its English Wikipedia article (CC BY-SA, else Wikidata's
one-line description). Shows, seasons, episodes with air dates and runtimes, cast with their characters, creators and
executive producers, careers and acting credits all come from it, and search is Wikidata's own. It has no ratings, no
where-to-watch, no similar shows and no change feed (refreshes go by the timer), episodes have a day rather than a time,
and coverage is good for well-known shows and thin for the rest: Breaking Bad's 62 episodes are all there and dated,
Friends' 236 are there but only 66 dated. Memorable lines and the TV atlas find shows by their TVmaze id, so
they stay empty for Wikidata's shows (both say so in the log and don't run). Requests are one at a time, a
second apart, with searches and history imports ahead of background work, since Wikimedia limits addresses hard; a show
takes three or four requests, so a history import adds missing shows more slowly than with TVmaze.

**TheTVDB as the catalog** (`Catalog:Provider=tvdb`): the catalog from [TheTVDB](https://thetvdb.com)'s v4 API.

- **It needs a key.** TheTVDB gives one per project (a licensed key, or a free one on its user-supported model, which
  also needs a subscriber's PIN). Give it to the AppHost as a secret parameter, in its user secrets locally:

  ```bash
  cd src/TvTracker.AppHost
  aspire secret set "Catalog:Provider" "tvdb"
  aspire secret set "Parameters:tvdb-api-key" "<your key>"
  aspire secret set "Parameters:tvdb-pin" "<a subscriber's PIN>"   # only for a user-supported key
  ```

  A deployment gives `tvdb-api-key` like its other secrets. With the parameter unset, the Aspire dashboard asks for
  it and the sync worker waits; started on its own without `Tvdb:ApiKey`, the worker stops at start and says so. A key
  TheTVDB refuses shows as failed requests in the worker's log, and searches find nothing new; the worker then
  waits 5 minutes before trying the key again, so it doesn't send TheTVDB a sign-in for every request.
- **What comes from it:** shows with their poster, backdrop and banner, network, genres and status; seasons and regular
  episodes (in aired order, specials left out) with air dates, runtimes and overviews; the main cast with
  their characters; creators and executive producers, and how many shows each has made. Search is TheTVDB's own.
  Imported shows are refreshed from its update feed (records created or updated), hourly, as with TVmaze. The feed is
  everything TheTVDB changed, so the week read when the worker starts stops at 100 pages and uses what it read.
- **In English:** a show made in another language is titled and described in `Tvdb:Language` (`eng`) where TheTVDB has
  the translation, its episodes too (their listing is read a second time for that), and search hits likewise; what
  has no translation stays in the original.
- **Air times:** TheTVDB has a day per episode and one time for the series, in the show's country. An episode airs
  on its day at that time in the country's time zone (Eastern for the US and Canada); with no time given, at 20:00
  there, so an evening episode isn't announced a day early. A country the app has no zone for is read as UTC.
- **TV Time histories fit best here:** a TV Time export identifies shows by their TheTVDB id, which is this provider's
  own id, so no lookup is needed. IMDb exports are matched through TheTVDB's remote-id search.
- **What it doesn't have:** ratings, where to watch and similar shows; people come without birthdays, and an actor's other shows aren't
  read, so the reunion radar and "where you know them from" have nothing for these shows. "Continuing" is all TheTVDB
  says of a running show, so none reads as renewed or cancelled. Memorable lines and the TV atlas find
  shows by their TVmaze id and stay empty, as with Wikidata.
- **Featured and popular shows** are TheTVDB's best-scored for `Tvdb:FeaturedCountries` (`usa` and `gbr` unless set;
  setting it replaces them) whose original language is `Tvdb:FeaturedLanguage` (`eng`, separate from the
  language titles are read in): its filter answers one list per country, so a bulk import of "the most popular"
  reaches only as far as those lists. Its score, an open-ended count, becomes the catalog's 0-100 popularity by its logarithm.
- **The credit:** TheTVDB's licence asks for its attribution wherever the data shows; the footer carries it
  ("Metadata provided by TheTVDB…") when this provider is configured, and the terms, the privacy policy and people's
  pages name TheTVDB as the source. The phone app can't read the backend's setting: set `MobileSettings.CatalogSource`
  to `tvdb` before building it. Read TheTVDB's terms before running a public
  deployment: a commercial app needs a licensed key.
- **Not tried against the live API:** the provider is written to TheTVDB's published v4 specification and tested with
  responses shaped as it documents them; no key was at hand to run it for real.

Each source's credit is in the app footer: TVmaze's data is licensed CC BY-SA, which requires it; TheTVDB's licence
words its own; Wikidata's (CC0) needs none, but its Wikipedia overviews are CC BY-SA. TVmaze has no keywords, "similar shows" or
per-region streaming availability, so similar-show lists are empty, keywords are the show type and language, and a worldwide
streaming service (e.g. Netflix) is listed under each region in `TvMaze:WatchRegions`.

**Landing page** (the home page, signed out; `Components/Welcome.razor`): what the app is, for a visitor. A hero with
a look at the product, the catalog in numbers, a live search by meaning, a section each for insights, blending tastes,
nanogenres and universes,
the discovery tools, the plans, and a last call to sign up.

- **Only what's there.** A section whose feature flag is off isn't shown, and a feature that needs a paid plan carries
  the plan's name. It's about TV shows: the app doesn't track films.
- **Real where it can be.** The numbers (`GET /api/v1/numbers` on Catalog.API: shows, episodes, people), the nanogenre
  cloud, the universe map and the posters are the catalog's own, and link to their pages. The charts are an example
  profile and each says "Example": a visitor has no history to draw.
- **Search by meaning is live,** not a picture: the box asks the catalog's own search (titles first, then meaning),
  starting with "buddy cop". Four examples to press, six results, and a link to the full search page. The examples were
  picked for answering well on the catalog as it is; check them again if the catalog changes much.
- **Look:** a dark-first canvas of its own (light theme has its counterpart), glass panels, purple, blue and cyan. In
  the charts only purple and cyan carry meaning; the pair was checked for colour-blind separation in both themes.
  Motion stops for anyone who asks their device for less of it.
- **Keep it in step** when a feature's flag, plan or wording changes.
- **Tried** in a browser at desktop and phone widths, dark and light, with the showcased flags on and with the
  checked-in flags (where Blend, nanogenres and the paid insights are off, so those sections don't show).

**Comments** (episode pages): words, emoji, a GIF, or any mix, hidden until you've watched the episode as before.

- **You can edit your own.** "Edit" on your comment changes its words and its spoiler mark; its GIF stays as posted.
  An edited comment says "edited". New words go through the same word check as a new comment, an edit doesn't lift
  what readers' flags hid, and a comment a moderator removed can't be changed.
- **They refresh on their own.** While an episode page is open it asks for the comments again every 20 seconds, so
  other people's appear without a reload. What you chose to reveal (unwatched, spoilers) stays revealed.
- **Emoji:** a row of twelve under the box adds one to what you're writing; any emoji typed in works too.
- **GIFs come from GIPHY and are off until there is a key.**
  ```bash
  cd src/TvTracker.AppHost
  aspire secret set "Parameters:giphy-api-key" "<your key>"
  ```
  In a deployment it's `GIPHY_API_KEY` in the `.env` file. `Giphy:Rating` on Catalog.API (`g`, `pg`, `pg-13` or `r`;
  `pg` by default) caps what searches return.
  - **GIPHY's terms shape it.** Its API is to be called from the client, and its media addresses may not be stored.
    So the reader's browser searches and shows GIFs itself (`wwwroot/gifs.js`), the key is handed to signed-in
    readers (it is a browser key, not a secret), and a comment stores only the GIF's id.
  - **Picked, never uploaded.** There is no upload, so nothing a user posts is hosted here.
  - **Clearing the key takes every GIF off the site:** no picker, and the GIFs already posted aren't sent to readers.
  - **Moderation is unchanged:** a GIF comment is flagged and hidden like any other; a moderator sees its GIF as a
    link to its page on giphy.com.
  - **Before going live:** a new GIPHY key is a beta key, limited to 100 calls an hour for the whole site, so apply
    for a production key. "Powered by GIPHY" is shown in the picker as text; GIPHY's terms ask for its approved mark,
    which comes with the production application. The privacy policy says what GIPHY sees.
- **Tried** in a browser with two signed-in readers and GIPHY's answers faked (there is no key yet): words with emoji, a
  GIF on its own through the picker, and each reader seeing the other's comment within 20 seconds without reloading.
  Not tried: a real GIPHY key, or clearing the key with GIFs already posted.

**Show page look:** the show page wears the landing page's look (`.show-page` in `app.css`, laid over the page's own
classes, so its components are unchanged). The hero is a glass panel with the gradient glow and a larger title.
Insights sit on a canvas of their own under "What the numbers say": findings as glass cards with their tone as a bar
down the side, bigger figures, and charts in the landing page's purple and cyan. Best and weakest seasons and rating
tones keep green, red and neutral: those colours carry meaning. Light theme has its counterpart.

**Watch on Netflix:** a streaming show's page has a "▶ Watch on Netflix" button (and the same link under Where to watch)
that goes straight to the show on the service: `netflix.com/title/…`, `tv.apple.com/show/…`, `hbomax.com/show/…`,
`primevideo.com/detail/…`, Disney+, Hulu, Peacock and others. On a phone, the OS opens these in the service's app when
it's installed (iOS universal links, Android app links); the MAUI app hands external links to the OS. Where TVmaze has
no page for the show on the service, the link searches the service for it ("Find it on Netflix") when the service has a
search that works signed out, else goes to its home page. A show on a network whose official site is a streaming
service's show page is listed under that service (House of the Dragon on HBO Max). Only a known service's show-page
addresses count as the show's page (`netflix.com/title/…`, not `netflix.com/browse` or a network's own site). The detail
API's `watchProviders[].link` says which (`WatchLink`: site, search or title). Shows pick up their links on their next
refresh. The button is behind the `watch-now` flag.

**Where to watch from JustWatch** (off until there is a token): with a JustWatch Partner API token, where-to-watch is
what JustWatch lists for the show in each country (stream, free, rent, buy) instead of the guess from TVmaze's network.

- **The token comes with a contract.** JustWatch's Partner API isn't self-serve: you sign with them and they issue a
  token. Until then nothing changes.
  ```bash
  cd src/TvTracker.AppHost
  aspire secret set "Parameters:justwatch-token" "<your token>"
  ```
  In a deployment it's `JUSTWATCH_TOKEN` in the `.env` file (empty by default).
- **How it's filled:** the sync worker asks about the most popular shows first, in batches of 25 per country, and asks
  again after `JustWatch:RefreshDays` (7). The countries are `JustWatch:Regions`, or `TvMaze:WatchRegions` when that's
  empty; a country JustWatch isn't active in is left to the guess. At most `JustWatch:RequestsPerMinute` (60) requests
  a minute: JustWatch publishes no limit. A show JustWatch turns down (a 4xx) keeps what it has
  for the country and is asked about again a day later, so it doesn't hold up the shows after it. JustWatch being
  down or slow (a 5xx, a timeout, an answer that can't be read) only ends that country's round, and each failed
  round in a row doubles the wait before the next, up to an hour. A show that alone keeps failing so is asked about
  last after three such rounds, and put off for a day once another show answers in the same round.
- **Which show:** by IMDb id (stored from TVmaze on a show's next refresh); a show without one is looked up by title
  and premiere year, and taken only when both match what comes back.
- **What a country shows:**
  - **JustWatch knows the show:** only JustWatch's rows, with a "Streaming data and links by JustWatch" credit linking
    to the show's page there, as its linking rules ask. No offers means "Not on any service here at the moment".
  - **It doesn't:** the catalog's guess, as before (back on the show's next refresh if JustWatch had known it).
- **Links are JustWatch's own** (`click.justwatch.com/…`), passed on untouched. Clicks are still counted by `/go`, but
  never sent through an affiliate program: the attribution on those links is JustWatch's.
- **Names:** a service the catalog knows keeps the catalog's name ("Prime Video", not "Amazon Prime Video"), so
  affiliate programs and "your services" keep matching; others get JustWatch's name.
- **Tried:** against a stand-in server shaped like JustWatch's published API examples, not the real API (there is no
  token yet): shows known, unknown and with no offers in a country, the credit, and a click through `/go`. The first
  run with a real token is the first real test; `JustWatch:BaseUrl` on the AppHost points the worker elsewhere.

**TMDB's rating** (off until there is a token): with a TMDB API token, a show page says what TMDB's users rate the
show ("TMDB 8.4 (7500)") beside the app's own stars, as a link to the show's page on themoviedb.org.

- **The token** is the "API Read Access Token" of a TMDB account (Settings, API). Locally:
  ```bash
  aspire secret set "Parameters:tmdb-token" "<your token>"
  ```
  In a deployment it's `TMDB_TOKEN` in the `.env` file (empty by default).
- **Which shows:** those TVmaze gives an IMDb id for; TMDB is asked by that id and nothing else, so a show is never
  given another's rating by a likeness of titles. The sync worker asks about the most popular first, 50 shows a
  round with a minute between rounds, at most `Tmdb:RequestsPerMinute` (120) requests a minute, and asks again after
  `Tmdb:RefreshDays` (7). A show TMDB turns down (a 4xx) keeps the rating it has and is asked about again a day
  later, so it doesn't hold up the shows after it. TMDB being down or slow (a 5xx, a timeout, an answer that can't
  be read) only ends the round, and each failed round in a row doubles the wait before the next, up to an hour. A
  show that alone keeps failing so is asked about last after three such rounds, and put off for a day once another
  show answers in the same round. A show whose IMDb id changes loses the rating it had under the old one and is
  asked about again, there and at JustWatch.
- **What shows:** the average to one decimal and the number of votes, once at least 10 have voted. A show TMDB
  doesn't know, or with fewer votes, has nothing.
- **Beside, not instead:** TVmaze's rating stays what the insights, forecasts and tags go by. TMDB's is only shown.
- **TMDB's notice** ("This product uses the TMDB API but is not endorsed or certified by TMDB.") is the link's
  tooltip. TMDB's terms also ask for its logo where its data is credited, and for an agreement with TMDB before
  commercial use: neither is in place.
- **Tried:** against canned answers shaped like TMDB's documented `find` response, not the real API (there is no
  token here). The first run with a real token is the first real test.

**Affiliate links, measured** (`affiliates` flag): with the flag on, the "Watch on" button and the Where to watch links go
through the web app's `/go/{showId}` redirect, which asks Catalog.API to count the click and sends the viewer on, in a
new tab, to the same link the page lists. When an affiliate program covers the service and region, the link is the
program's tracked link with a click id the network reports back with each sale. A service with no program gets its
plain link and is still counted, so the report shows what each service's traffic would bring a deal. On the phone the
link opens the web app's address in the browser and is counted there, as a signed-out click.

- **Disclosed on the page:** with the flag on, Where to watch says some links are affiliate links and that a commission
  may be earned, the "Watch on" button carries "We may earn a commission", and the links are marked `rel="sponsored"`.
  The note doesn't say which link is in a program: the page only learns that at the click.
- **The report** (`/settings/affiliates`, Settings → Admin, admins only): clicks out, the share through a program, sales
  and their rate, commission per currency and per click, by day, service, link (button or list), the viewer's plan
  (signed out, free, plus, family), and the shows sending the most. Services with clicks and no program are named as
  worth a deal.
- **Programs are set up in Settings** (`/settings/affiliates`, the Programs section, admins only): a name, the services
  as where-to-watch names them (`*` for all), two-letter regions (empty for all), the currency it pays in, the network's
  link and the postback key. Saved programs are in Catalog's database and take effect within a minute, no restart. The
  link must be an https address with `{url}` where the service's own link goes (escaped) and `{click}` for the click id;
  the key is 16 characters or more and is never shown again. A program can be switched off without losing it: links
  stop using it, and sales for clicks already sent through it still count. A removed program's later sales aren't
  taken, so switch off rather than remove while sales may still come in. A click tries live programs from Settings
  first (one naming its services before a `*` one), then configuration's, then test programs.
- **Test programs**, for before there's a real deal: tick **Test program** and the program needs no link or key. Its
  clicks go through the built-in test network's page (below), named for the program, so the report has numbers per
  service from day one. **Add test programs for the main services** adds one each for Netflix, Prime Video, Disney+,
  Hulu, Apple TV, HBO Max, Paramount+ and Peacock; a fresh local database gets them on first start. Netflix has no
  public affiliate programme, so its entry stays a test one until there's a direct deal. Where the test network isn't
  running (production), test programs aren't used and their services get plain, still counted, links.
  A service that already has a program doesn't get a starter test program.
- **Programs in configuration** still work, under Financials.API's `Affiliates:Programs` (re-read on change), for
  deployments that keep them with their secrets. A program in Settings with the same name wins:

  ```json
  "Affiliates": {
    "Programs": [
      {
        "Name": "netflix-us", "Services": [ "Netflix" ], "Regions": [ "US" ], "Currency": "USD",
        "Template": "https://network.example/c/123?u={url}&subId1={click}",
        "PostbackKey": "a long random secret"
      }
    ]
  }
  ```

  A program that isn't valid isn't used, and the report says so.
- **Sales** come from the network's server-to-server postback, to the mobile gateway's public address
  (`https://PUBLIC_HOST/api` in a deployment):
  `/financials/api/v1/affiliates/postback/{name}?click={click}&transaction={id}&amount={commission}&key={secret}`. A wrong
  key, an unknown program or a click that didn't go through that program gets 404; the same transaction twice is
  counted once. Postbacks work with the flag off, so sales from earlier clicks still count.
- **Trying it locally:** the AppHost runs the test network by default, and the flag is on. Click any where-to-watch
  link: it goes through a pretend network page in the web app (`/dev/affiliate-network`, the generic test link), where
  **Report a sale** sends a commission through the real postback and **Continue to the service** sends you on. The
  click and the sale then show in `/settings/affiliates` and `/settings/revenue` (sign in as `admin`). Live programs
  still win for their services. To run without it:

  ```bash
  dotnet run --project src/TvTracker.AppHost -- --Affiliates:TestNetwork false
  ```

- **Privacy:** a click keeps the show, service, link, region, where it was clicked and the plan, never who clicked:
  no user id, address or browser. Nothing about clicks is in the data export or needs deleting with an account.

**Revenue, in one place** (`/settings/revenue`, Settings → Admin, admins only): everything that can bring money in,
over 7, 30 or 90 days. Subscriptions: what running subscriptions bring in a month per currency (a yearly plan counts
as a twelfth), money received in the window, paying accounts and the share of all accounts that pay (the free-to-paid
rate), the funnel from new accounts to checkouts started, checkouts paid and new subscriptions, how many ended, and
who pays by plan and billing interval. Affiliate links: commission, clicks, sales and how many programs are live or
test. Then both by day. Counts only: nothing names a person. The subscription half is Identity.API's
`GET /api/v1/admin/revenue?days=30`; the affiliate half is Catalog's affiliate report.

**Financials** (`/settings/financials`, Settings → Admin, admins only): what's left once the costs are paid. Income
(subscription payments and affiliate commission) against the costs an admin enters, month by month.

- **Costs** are entered on the page: a name, a category (hosting, data licences, services, payments, marketing, legal
  and accounting, people, other), an amount and currency, and how it's paid.
  - **Every month:** counted in each month it runs for any part of, until its end date if it has one.
  - **Every year:** counted a twelfth each month, so one bill doesn't make one month look like a loss.
  - **Once:** counted in the month it's paid.
- **Each month** shows subscriptions, affiliate commission, estimated payment fees, costs and what's left; the window
  is 3, 12 or 24 months, by UTC month, this month included.
- **Today's rate:** what the running subscriptions bring in a month, after their fee share, less the costs running
  today. It answers "do subscriptions cover the running costs yet?".
- **Fees are an estimate:** a percent of each payment plus a fixed part, 2.9% and 0.30 unless `Financials:PaymentFeePercent`
  and `Financials:PaymentFeeFixed` on Financials.API say otherwise. Set them from the payment provider's own statement.
- **Currencies are kept apart.** Nothing is converted: each currency anything was earned or spent in has its own
  figures and table. No tax is worked out.
- **Where it comes from:** its own service, Financials.API (port 5115, database `financialsdb`, gateway route
  `/api/v1/financials`). `GET /api/v1/financials?months=12` answers with the whole statement: the service keeps the
  costs (table `cost_items`), the subscriptions and receipts, and the affiliate clicks and sales, so the statement is
  read from its own database: subscription income by the month it was paid, commission by the month the network
  reported the sale (left out, and said to be off, while the `affiliates` flag is off). Costs: `GET`, `POST`,
  `PUT /{id}` and `DELETE /{id}` under `/api/v1/financials/costs`. Anyone but an admin gets 404.
- **What it owns, and what it asks and tells the others:**
  - **Payments:** checkout, the providers' webhooks, subscriptions, receipts and the payment settings
    ([Plans](#plans)). A member's plan stays Identity.API's: Financials publishes `SubscriptionStarted` when a
    subscription starts or comes back and `SubscriptionEnded` when nothing of the member's is running any more, and
    Identity moves the plan (an ending only while it's still that subscription's plan, so an admin's change stands).
    A new subscriber's plan therefore changes a moment after the payment, not in the same instant.
  - **A buyer's region** (prices are by region) and **the account counts** on the revenue report are asked of
    Identity.API with the caller's own token (`GET /api/v1/profile`, `GET /api/v1/admin/accounts`), 5 seconds, no
    retry. Without an answer a checkout is refused (503) rather than priced by guess, and the revenue report shows
    the money with no accounts.
  - **Affiliates:** the programs, the clicks, the networks' postbacks and the report. Catalog.API still builds each
    where-to-watch link, from a copy of the programs Financials publishes (`AffiliateProgramsChanged`: on a change,
    at start and hourly; the newest wins), and reports each click as an event (`OutboundClicked`) under the id the
    link carries. A postback that beats its click (the test network's page, within a second) is given three seconds
    for the click to arrive.
  - **A deleted account:** on `UserDeleted` its running subscriptions are stopped at their providers and its payment
    records removed; the data export includes them (`GET /api/v1/me/export`).
  - **Upgrading a deployment from before the move:**
    - **Its data no longer comes across by itself.** Financials.API used to copy the old payment and affiliate records
      from Identity's and Catalog's databases the first time it started, and that copy has been taken out. A
      deployment that never started a version with Financials in it has to deploy commit `768130bf` first, check the
      records came across, and only then this one: otherwise it starts with no subscriptions, receipts or sales.
    - **The old tables** are dropped by `scripts/deploy.sh`: `payment_settings`, `checkout_sessions`,
      `payment_receipts`, `subscriptions` and `processed_payment_events` in `identitydb`; `affiliate_conversions`,
      `outbound_clicks` and `affiliate_programs` in `catalogdb`. It makes a full backup first, and keeps a database's
      old tables, saying so, when the backup fails or when none of their rows can be found by id in `financialsdb` (the
      copy never happened, or everything in them has been deleted since). Only the backups have them after that, until they are deleted by age
      (Deploying, Backups).
    - **Addresses already registered keep working through the gateway:** webhooks sent to
      `/api/identity/api/v1/payments/webhooks/{provider}` and postbacks to
      `/api/catalog/api/v1/affiliates/postback/{name}` are passed on to Financials. New registrations use the
      `/api/financials/...` addresses the settings pages show. A provider pointed straight at Identity.API's own port,
      not the gateway (local `stripe listen`), has to be pointed at Financials' instead.
    - **`Affiliates:Programs` set on catalog-api's own environment** (`Affiliates__Programs__0__Name` and so on) moves
      to financials-api's; set in the AppHost's configuration it is passed to Financials already.
    - **The payment settings' key** (`PAYMENT_SETTINGS_KEY`) is the same one, now given to Financials, so keys an
      admin entered still open.
- **Moved from Identity.API:** costs were first kept in Identity's database. That table is dropped and its rows are
  not copied, so costs entered before the move have to be entered again.
- **Payment provider** (a section of the same page): which provider sells plans, Stripe's keys, the customer portal
  link, and the rate the provider charges.
  - **It lies over configuration.** A field left alone keeps the deployment's value (`Payments:*`, `STRIPE_*`);
    "Go back to configuration" deletes what was set here, keys included. A change takes effect at once, and on
    another instance of the service within a minute.
  - **Keys go in and never come back.** They are stored encrypted (AES-GCM) under `Payments:SettingsKey`, the
    AppHost's `payment-settings-key` secret (`PAYMENT_SETTINGS_KEY` in a deployment, made up once by `deploy.sh`).
    The page only says whether each is set and where from. Change that secret and the saved keys can't be read:
    enter them again. Without it, keys can only come from configuration.
  - **A change that would stop sales is refused:** choosing a provider that lacks a key, taking a key from the one
    selling, or going back to a configuration that doesn't have the keys. A provider that isn't selling yet can be
    set up one key at a time (Stripe's webhook secret only exists once its endpoint is registered). "None" stops
    selling on purpose.
  - **Read before the first request.** The stored settings are read as the service starts, so configuration alone
    never sells through an account an admin switched off. If a saved key can't be decrypted because the settings key
    changed, the service logs a warning and the page says to enter the keys again. A settings key shorter than 16
    characters stops the service at start.
  - **Two admins at once:** a save or a clear locks the settings for its length, so the second is checked against
    what the first left.
  - **The fee rate** set here is the one the estimate uses; without it, the configured `Financials:PaymentFee*`.
  - **Identity.API now starts without Stripe's keys.** It used to refuse to start when Stripe was the provider and a
    key was missing. Now plans simply aren't sold until the keys are there, from configuration or this page, and the
    service says so in its log when it starts.
  - **Endpoints:** `GET`, `PUT` and `DELETE /api/v1/admin/payments/settings` (Financials.API) and
    `/api/v1/financials/fees` (Financials.API). Admins only: anyone else gets 404. Saves are logged with who, never
    the values.
  - **Tried** as the admin with the development setup: Stripe without keys and a key of the wrong kind were refused;
    keys, the portal link and a fee rate were saved, showed as "set here" with the fields empty again, and survived a
    reload; "None" stopped sales; going back to configuration restored the test provider. Not tried: selling
    through Stripe with keys entered here (the local setup has no absolute return address, so Stripe can't be
    chosen), or a real Stripe account.
- **Tried:** as the admin, three costs were added (monthly, yearly, once), one changed and one deleted, and the months
  and totals followed each time, beside the development data's real payments and commission; `demo` sees neither
  the link nor the figures; the page doesn't scroll sideways on a phone. What a cost may be (its category, amount,
  currency, dates) is covered by unit tests, not tried on the page; so are the statement's sums. With Catalog.API stopped, and then
  Identity.API too, the page answered in about 6 seconds with the costs and a note of what was missing.

Show pages open with the show's artwork: TVmaze's large background image across the top, faded into the page, with
the poster overlapping it. A show without one gets TVmaze's thin logo banner as a strip instead, and a show with
neither keeps the plain poster layout. An image that fails to load falls back to the next. Shows imported earlier
get their banner on their next refresh.

Useful local addresses:

| What | Address |
| --- | --- |
| Web app | https://localhost:7120 |
| Mobile BFF | http://localhost:5110 |
| Keycloak admin console | http://localhost:8080 (admin / admin) |
| RabbitMQ management | link on the Aspire dashboard |
| flagd (feature flags) | `src/TvTracker.AppHost/Flags/flagd.json`; see [Feature flags](#feature-flags) |

### Secrets and terminals

**Secrets** the AppHost needs locally (an API key, a mail account, Stripe's test key) are its secret parameters,
kept in its user secrets, outside the repository. Set them with the Aspire CLI, from `src/TvTracker.AppHost`:

```bash
aspire secret set "Parameters:tvdb-api-key" "<your key>"
aspire secret list            # what's set
aspire secret delete "Parameters:tvdb-api-key"
```

It is the same store `dotnet user-secrets` writes to, so values set either way are seen by both. One that isn't
set takes its development value (AppHost.cs, `Secret`); a deployment has no such defaults and takes every one
from its `.env`.

**Terminals:** the `postgres` and `redis` resources each have a **REPL** command in the dashboard (the resource's
menu), or `aspire resource postgres repl`. It opens a signed-in `psql` or `redis-cli` inside the running server, as
a tab in the dashboard's terminal dock; `aspire terminal ps` lists the open ones. Only when running locally.

- **The session is in the dashboard.** The Aspire CLI can open and list these sessions but not attach to them.
  For `psql` in a shell without the dashboard:
  `docker exec -it <the postgres container> sh -c 'PGPASSWORD=$POSTGRES_PASSWORD psql -U postgres'`.
- **Anyone who can use the dashboard gets these shells,** signed in as the database's superuser and into the Redis
  that holds sign-in sessions. That is fine on your own machine, where the dashboard asks for its login token. Don't
  share the dashboard through a tunnel or a forwarded port with people you wouldn't give the databases to.
- **A preview feature of Aspire:** the terminal dock and the REPL command may change with an Aspire update.

### Tests and CI

Unit tests cover the services' rules (title matching, crossovers, Wikiquote parsing, overrides, streaks, the essential
cut, forecasts, the season verdict, recommendations, quiet hours and the digest, payments, moderation), that the
flags on in flagd.json match `FeatureFlags.OnByDefault`, and the shared UI's history import and Tonight's planner. They need no database, network or running AppHost:

```bash
dotnet test tests/Catalog.UnitTests
dotnet test tests/Analytics.UnitTests
dotnet test tests/Notifications.UnitTests
dotnet test tests/Identity.UnitTests
dotnet test tests/Financials.UnitTests
dotnet test tests/UI.UnitTests
```

**Integration tests** drive a module through its own interface against a real Postgres, the image the AppHost runs,
started in a container by the tests themselves (Testcontainers; `tests/Shared`). They need Docker and nothing else
running:

```bash
dotnet test tests/Financials.IntegrationTests # the subscription ledger, cancel and resume, the export, a deleted account, and the one-off copy
dotnet test tests/Privacy.IntegrationTests    # every service forgets a deleted member: each database is filled from its model, then searched
dotnet test tests/Identity.IntegrationTests   # a member's plan as subscription events move it
dotnet test tests/Catalog.IntegrationTests    # show sync: a scripted provider in; catalog rows and published events out. Follows, watches, lists, ratings, comments and votes over HTTP
dotnet test tests/EventBus.IntegrationTests   # the event bus against a real RabbitMQ: who hears an event, the retries, the dead letters and their replay
```

- **The subscription ledger** (`SubscriptionLedger.ApplyAsync`): a first payment, the same event again, a checkout
  the app doesn't know yet, one subscription per checkout and one running per person, renewals and their receipts,
  cancel and resume, an ending (and an admin's change in between), a lapsed subscription paid again. Two races are
  made to happen rather than hoped for, by putting the other writer between the ledger's check and its save: two
  checkouts paid at once (the database's one-running index refuses the second) and one event delivered twice at once.
- **Favourite-character votes** (`CharacterVotesApi`): a vote is one upsert, so voting again changes it; the counts
  and the reader's own pick from one grouped query; nothing shown and no vote without a watch; the show taken from
  the watch, not the request; someone outside the cast refused unless the catalog can't say; a vote removed when its
  episode is unwatched; a show's favourites limited to its cast.
- **Show sync** (`CatalogSynchronizer`): importing and refreshing through a scripted provider at the
  `ICatalogProvider` seam. What is stored, which events go out and in what order, a moved episode, a new season, a
  show ending, corrections surviving a refresh, the Wikidata supplement filling only what's empty, and one person
  across shows.
- **Each test class gets a database of its own,** migrated as the service migrates it; tests in a class keep apart
  by using their own users and shows.

GitHub Actions (`.github/workflows/ci.yml`) builds the services, the web app and the tools and runs every project in
`tests/` on each pull request and on `main`. To make a red run block merging, require the "build-and-test" check in the
repository's branch protection (Settings, Branches).

CI measures which lines the tests reach (`--coverage` on every test project, merged by `reportgenerator`): the summary
is on the run's page and the full report is its `coverage` artifact. A run fails when line coverage is under the floor
in `ci.yml` (`FLOOR`, kept a few points under the current figure); raise the floor as the figure rises. To see
it locally, run the test loop from `.github/workflows/ci.yml` and then its `dotnet reportgenerator` line.

Builds run the SDK's latest recommended analyzers and build-time code style checks. CI sets
`TvTrackerEnforceWarnings=true`, making every warning an error. A rule the codebase answers by convention instead of by
changing code is switched off in `.editorconfig`, with the reason beside it. NuGet vulnerability warnings are errors in
every build.

`BannedSymbols.txt` rejects direct `DateTime.UtcNow` and `HttpClient` construction: a service takes its clock from an
injected `TimeProvider` and its clients from `IHttpClientFactory`. No file is excepted. Three kinds of project are left
out whole: the tests (fixtures make clients and read the wall clock), the command-line tools under `src/Tools` (no host
to inject from) and the MAUI app (its own package versions).

### Backing up development data

`scripts/backup.sh` saves every Postgres database (`pg_dump`, one file each) and Keycloak's `tvtracker` realm with its
users to `backups/<UTC timestamp>` (git-ignored); `scripts/restore.sh <dir>` puts them back. Either takes
`--databases-only` or `--keycloak-only`.

- **Users keep their ids:** Keycloak's own export carries each user's id and password hash, and every service keys its
  data on that id. Re-creating a user by hand gives a new id, and their follows, watches and ratings no longer belong
  to anyone.
- **Keycloak is stopped for a few seconds** during a backup, since its embedded database is held open while it runs;
  sign-in is unavailable meanwhile.
- **Restore with the AppHost stopped** (the script refuses otherwise): services would write over a database mid-restore.
  Each database's objects are replaced in one transaction. Keycloak's current database is moved aside in its volume
  (`h2-replaced-<timestamp>`), never deleted, and the realm imported into a fresh one.
- **A corrupted Keycloak** ("File corrupted while reading record" at start) was the reason for these: after a Docker
  crash its H2 file wouldn't open. Keycloak's export could still read it, and a restore of that export brought every
  user back with their id.

### Bulk import

`tvtracker-import` (`src/Tools/Catalog.ImportCli`) fills the catalog in bulk while the AppHost is running. It starts a job
on the sync worker (`/api/v1/imports/bulk`, internal only), which imports the shows through the same synchronizer
and rate limit as everything else (about two shows a second with TVmaze), and the tool shows the job's progress. The
shows come from whichever provider the catalog was set up with (`Catalog:Provider`: TVmaze unless said otherwise, or
Wikidata or TheTVDB), so titles are matched there and ids are that provider's:

```bash
cd src/Tools/Catalog.ImportCli
dotnet run -- titles shows.txt     # the provider's best match for each line (# comments and blank lines skipped; - for stdin)
dotnet run -- ids 82 431 169       # show ids at the provider, here TVmaze's (or --file ids.txt)
dotnet run -- top 500              # the provider's most popular shows; with TVmaze its whole index is read first (about 4 minutes)
dotnet run -- status               # follow the running import, or show the last one
dotnet run -- cancel               # stop after the current show
```

Shows already in the catalog are skipped, so running a job again picks up where a cancelled or interrupted one stopped.
One job runs at a time, at most 5000 shows each. Ctrl+C stops following, not the import (`--detach` doesn't follow
at all). The tool talks to `http://localhost:5107` (`--url` or `TVTRACKER_SYNC_URL` to change it), and signs in at
Keycloak (`--keycloak` or `TVTRACKER_KEYCLOAK_URL`, `http://localhost:8080` by default) as the internal client, since
the sync worker's APIs answer nothing else: in development its default secret works, elsewhere pass the AppHost's
`internal-client-secret` (`--client-secret` or `TVTRACKER_INTERNAL_SECRET`). Exit codes: 0 done,
2 done with some shows failing, 1 cancelled, failed or unreachable. Job state lives in the worker's memory, so a
worker restart ends the job. Imported shows publish the usual catalog events and are embedded for semantic search
within a minute.

**Against a deployment** the sync worker has no address outside the stack, so the tool runs as a container on the
stack's network: `scripts/deploy.sh` builds its image, and `scripts/deploy-import.sh` runs it with the deployment's
addresses and the internal client's secret from `.env`, passing its arguments through:

```bash
scripts/deploy-import.sh top 500                 # in ~/tvtracker; give another directory first to use that
scripts/deploy-import.sh titles - < shows.txt    # a file goes in on standard input
scripts/deploy-import.sh status
scripts/deploy-import.sh wikidata run
```

### Wikidata jobs

Two background jobs add [Wikidata](https://www.wikidata.org)'s data to the catalog, each on its own slow timer.
The same tool runs them now and follows them:

```bash
dotnet run --project src/Tools/Catalog.ImportCli -- wikidata run              # both
dotnet run --project src/Tools/Catalog.ImportCli -- wikidata run atlas fill   # only these
dotnet run --project src/Tools/Catalog.ImportCli -- wikidata status
```

| Job | Service | What it does | On its own |
| --- | --- | --- | --- |
| `atlas` | Sync worker | Where each show is set and filmed, for the TV atlas | 25 shows every 2 minutes; each show again after 30 days |
| `fill` | Sync worker | Gap-fill: an overview, network, premiere date and poster for shows that lack one | 25 shows every 2 minutes; each show again after 30 days |

- **Run now** works through everything due, batch after batch, without the pauses; `run` follows until the jobs
  have caught up (`--detach` doesn't follow; Ctrl+C stops following, not the jobs).
- **Gap-fill** finds a show's Wikidata item by the provider's id (TVmaze's or TheTVDB's) and keeps what Wikidata has
  in its own table (`show_supplements`), never in the show itself.
  - **Only empty fields:** the synchronizer puts a value in on each sync while the provider gives none, so a refresh
    doesn't empty it again, and the provider's value wins as soon as it has one. An accepted correction still wins
    over both.
  - **The overview** is the English Wikipedia article's lead, else Wikidata's one-line description; the poster is the
    item's image, which for some shows is a logo or title card.
  - A show with something to fill in is refreshed at once, which publishes the change like any other.
- **A job that can't run says why:** `atlas` needs the catalog to be TVmaze's (it finds shows by TVmaze id), and
  `fill` TVmaze's or TheTVDB's.
- **Address:** the sync worker's, as for imports. It is asked as the internal client.
- **Exit codes:** 0 caught up, 2 a job was off or its last round failed, 1 unreachable.
- **API** (internal client only): `GET /api/v1/wikidata/jobs` and `POST /api/v1/wikidata/jobs/{atlas|fill}/run` on
  the sync worker. A job's state lives in its memory.

### Load testing

`tvtracker-load` (`src/Tools/TvTracker.LoadGen`) generates load against a running AppHost. Load-test users sign in
through Keycloak and use the app through the Mobile BFF, so the gateway and every service see realistic traffic: the
Aspire dashboard's metrics and traces fill up as they would with real users.

```bash
cd src/Tools/TvTracker.LoadGen
dotnet run -- setup --users 50                 # once: a load-test Keycloak client and users load-0001 … load-0050
dotnet run -- run --users 50 --duration 5m     # browse for 5 minutes
dotnet run -- run -u 20 -d 2m --think 200ms --writes --csv run.csv   # busier, and follow, watch and rate
dotnet run -- cleanup                          # delete the users and everything they did
```

- **What users do:** each signs in, then visits pages until the run ends, each page a burst of the requests the app
  makes for it: a show page (six services), home (with the plan and the app's name, which every page asks for), an
  episode, a search, stats and the calendar. Shows come from the catalog's trending list and a few genres. `--writes`
  adds following, marking watched and rating, and now and then unfollowing so long runs stay bounded.
- **A search is the search page's:** suggestions as the term is typed, then the search itself with the people search
  beside it. The terms are words in titles, descriptions ("slow burn mystery"), typos and missing apostrophes
  ("breakng bad", "greys anatomy"), which reach the near-spelling matches, and actors' names.
- **Only what's switched on:** the feed, tonight, the waiting room, universes, and the friends and community-insights
  parts of a show page belong to feature flags the services enforce. The warm-up asks for each once (without counting
  it); one that answers 404 (the flag is off, or it isn't in a free user's plan) is left out and named at the start of
  the run. A service that can't be reached counts as on, so it shows in the report as errors.
- **A term's first search is timed apart** ("a term's first: may import"): the catalog then asks its provider for
  matches it doesn't have, at most once in six hours a term, and can wait ten seconds for them. So a reads-only run
  can still add a few shows to the catalog, and that row measures the provider, not the app.
- **Pacing:** `--ramp-up` (default 10s) starts users evenly; `--think` (default 1s, ±50%) is the pause between pages;
  `--think 0` runs flat out.
- **Output:** a progress line every 5 seconds (req/s, p95, errors), then a table per endpoint: count, req/s, errors,
  429s, 404s and p50/p95/p99/max. Errors are 5xx and failed connections; 429s (the services' per-user rate limits) and
  404s (a feature flag off, "not following") are counted apart. The exit code is 2 when there were errors.
- **Cleanup** signs each user in and deletes the account the way Settings does, so every service drops their data.
- **Development only:** `setup` uses Keycloak's console admin (`--admin-password`, default `admin`) and creates a
  `tvtracker-loadgen` client that accepts passwords directly.
- A first run on a laptop-class sandbox: 5 users at 300 ms think time with writes gave about 55 req/s, p95 ~110 ms
  once warm (the first seconds are slower while caches fill), and no errors.

#### Demo data

`seed` fills the app with users who look like people, so insights, the social feed and the figures that need 5 or more
users behind them have something to show:

```bash
cd src/Tools/TvTracker.LoadGen
dotnet run -- seed --prefix seed- --users 40             # seed-0001 … seed-0040, password load-test
dotnet run -- seed --prefix seed- --users 40 --months 24 --seed 7
dotnet run -- cleanup --prefix seed-                     # remove them and everything they did
```

- **Each user** gets a name, a time zone and a taste (crime, comedy, genre, prestige drama, animation or easy viewing),
  and follows 8 to 20 shows, most in those genres: some finished, some still watching, some stopped part way, some
  only planned, with the status to match.
- **Dated history:** watches go through Bring your history's import, so each keeps its time: evenings in the user's
  zone, an episode every few days with the odd binge, going back `--months` (default 12), and never before an episode
  aired.
- **Ratings that agree:** stars follow a quality each show has for everyone, the user's taste for its genres and a
  little noise (lower for a show they stopped), so taste twins and the community figures look real. Some episodes are
  rated too, a few get a short comment, and each user follows a few of the others.
- **A group with a league:** the first four users seeded form the group "Finale club". With `plot-twist` on and a
  season finale in the next 30 days among the shows they follow, they open a Plot twist league on it and each answers
  its questions; otherwise the run says why there is none.
- **Once per user:** a user's display name keeps where they are: while seeding it says so and names the seed ("Ava K.
  (seeding, seed 1)"), and once every write has gone through it's the plain name. So running it again, with any
  `--seed`, skips finished users and finishes a half-done one with the seed it started with; new users also follow
  earlier ones (any user with the prefix). The same `--seed` and catalog give each user the same name, taste and shows;
  watch dates count back from the day it runs.

#### Test personas

`personas` creates ten fixed people to test the app as, each shaped to show a different part of it. Sign in at the web
app as `persona-<name>` with the password (`load-test` unless `--password` says otherwise):

```bash
cd src/Tools/TvTracker.LoadGen
dotnet run -- personas                                   # safe to run again
dotnet run -- cleanup --prefix persona-                  # remove them and everything they did
```

| Persona | Who | Look at |
| --- | --- | --- |
| `persona-tess` | Tess Harper, London: two and a half years of dated history, 20 shows, half finished (the TV Time refugee) | Year in TV, Your TV clock, Your TV life, taste twins, Your taste, For you |
| `persona-marco` | Marco Bellini, New York: running crime shows only, each episode within a day of airing | Streaks (kept up), Spoiler watch, the waiting room, Up Next, the calendar, season verdicts |
| `persona-priya` | Priya Nair, Kolkata: whole seasons of science fiction in a few late nights | Your TV clock (night, binges), Fits your time off, While you wait, Will you finish it? |
| `persona-walt` | Walt Brennan, Chicago: period drama, nothing watched for seven months, shows stopped part way, a planned backlog | Previously on…, Is it worth going back?, Backlog triage, Will you finish it? (stalled) |
| `persona-nia` | Nia Dlamini, Johannesburg: an account and nothing else | Every empty state, the first follow, Bring your history |
| `persona-kenji` | Kenji Watanabe, Sydney: anime, on **Pro**, a day ahead of UTC | Pro features (Essential cut on long anime, Tonight's plan, the reunion radar, Mixtape), dates near midnight |
| `persona-rosa` | Rosa Alvarez, Los Angeles: comedy, owns a **Family** plan | The plan page's family section (invite link, members), Tonight for two with Leo |
| `persona-leo` | Leo Alvarez, Los Angeles: Rosa's family member | Pro through a family without paying, the member's plan page, Tonight for two with Rosa |
| `persona-mira` | Mira Novak, Berlin: crime and legal drama, a **moderator** (`personas` gives her the role), many comments | The moderation page; her follow request to Sam stays pending |
| `persona-sam` | Sam Okafor, Toronto: legal and medical drama, a **private profile** | Follow requests (Marco's approved, Mira's waiting), what others see of a private profile |

- **Their history** works as `seed`'s does (dated watches through the history import, ratings that agree, a few
  comments), but each persona's taste, time zone, number of shows and pace are fixed: evenings, keeping up as episodes
  air, bingeing, or stopping months ago. Their full name and their own time zone mark a persona whose history is seeded (a new account
  starts with its Keycloak name in UTC), so a rerun skips it.
- **Who they are** is set again on every run, as the app's admin (`--app-admin-password`, `admin` in development) and as
  themselves: Kenji's Pro and Rosa's Family plan, Leo joining Rosa's family, Sam's private profile, the follows between
  them, and Sam approving Marco. The plans need the `plans` flag on to make a difference.
- **They follow each other** (Tess is the most followed), so the social feed and "people you follow" on show pages have
  something in them. Nia follows no one and no one follows her.
- **Give it a few minutes** after a first run: the personas send about 4,000 dated watches, and the other services work
  through those events in order, so Social shows a persona's name, and Analytics their insights, once they catch up
  (Analytics' insights also wait for its hourly run).

### Ops dashboard

A one-page dashboard, refreshed every 10 seconds. An app admin (the `tvtracker-admin` role) opens it from Settings, Admin, "Ops
dashboard": the web app serves it at `/ops` with the admin's sign-in, in a deployment too, and anyone else gets a 404.
In development it is also at http://localhost:5102/ops (Catalog.API) with no sign-in. Analytics'
figures are answered only to Catalog.API, which asks as the internal client. It shows:
- **Catalog:** what it holds (shows by status, episodes, people and credits), and the semantic index (current, stale, missing).
- **Sync:** shows due for refresh and when the last sync ran.
- **TVmaze budget, last hour:** calls against what the limiter allows, 429s, calls waiting now for people and in the
  background, and per caller (search import, history import, refresh, cast credits, …) its calls and how long they
  waited for a permit. The same figures go to the Aspire dashboard as the `TvTracker.Catalog.TvMaze` meter
  (`tvmaze.calls` by caller, lane and status; `tvmaze.permit.wait`).
- **Analytics:** insights computed and when, counts of users, ratings, watches and follows, top episodes, upcoming premieres
  and the shows with the most shared cast.
- **Backfills:** cast credits fetched this month (the reunion radar's data), shows with their makers, and careers.
- **Wikimedia:** Memorable lines (quotes stored, shows read within 60 days, Wikiquote pages found) and the TV atlas
  (shows looked up this month, with a setting, with a filming place, places). Wikimedia rate-limits shared addresses
  hard, so a count that stays put usually means a job is waiting out a 429.
- **Discovered structure:** nanogenres (clusters and pairings, shows covered, the largest), universes (the largest),
  and characters the same actor plays across catalog shows (character trails).
- **Computed insights:** shows with DNA, creator fingerprints, forecasts, "when it gets good" turns, season verdicts out
  now, and the top of Worth the wait.
- **Curation:** catalog overrides by field (accepted corrections).
- **Actors, shows and genres:** the most-credited actors, recently added shows (and whether they're indexed yet), and genres.
- **Bulk import:** the latest bulk import job.
- **Data quality:** how much of TVmaze's data is missing (unrated episodes, runtimes, placeholder titles, numbering,
  genres), and whether Analytics' copy of the catalog is in step.
- **Feature flags:** every flag, on or off, as flagd answers a signed-out caller.
- **Dead letters:** events no service could handle after three retries (1 s, 10 s, 60 s apart), and show alerts Social
  gave up on, with a button that
  sends them back to the service each came from. App admins can do the same anywhere with
  `POST /api/v1/ops/dead-letters/replay` on Catalog.API (`?max=`, up to 500).

**Ops portal, without the web app:** `dotnet run --project src/Tools/TvTracker.OpsPortal` opens http://localhost:5130
beside a running AppHost. It is a developer's tool: nobody signs in, it listens on this machine only and it is never
deployed. Refreshed every 10 seconds, it shows:
- **Services:** each one's health (what its `/health` says, or "Down" when it doesn't answer) and, under it, every
  alert it checks with what that last found, firing or not: `outbox-backlog: 3 events unpublished, the oldest 12 min
  old` is a service's outbox backlog. A service says so at `/ops/alerts`, mapped in Development only. A service
  that isn't healthy also lists the checks that failed and why (`rabbitmq: Connection refused`), from its
  `/ops/health`, mapped in Development only too; `/health` itself stays one word.
- **Members and money, last 30 days:** accounts, new ones and those on a paid plan (Identity.API's `/ops/stats`), and
  paying accounts, what the running subscriptions come to a month, payments received and checkouts paid of started
  (Financials.API's `/ops/stats`). Both are mapped in Development only, with no sign-in.
- **Catalog:** its headline figures, dead letters and the feature flags.

The full dashboard above is at http://localhost:5130/ops, from Catalog.API's Development-only page. A service at another address than its launch
profile's is given as `--Services:catalog-api=http://localhost:6002` (the AppHost's names: `identity-api`,
`catalog-api`, `catalog-sync`, `analytics-api`, `analytics-worker`, `social-api`,
`financials-api`, `mobile-bff`, `webapp`).

Catalog.API gathers the other services' sections server-side (`/api/v1/ops/stats` on Analytics.API,
`/api/v1/imports/bulk/current` on the sync worker); a service that's down just leaves its section empty. Since it
isn't signed in, it and the stats endpoints are only mapped in Development.

### Alerts

Each service checks a few conditions a minute (the first two minutes after start) and says when one starts or stops:

| Alert | Where | Fires when |
| --- | --- | --- |
| `outbox-backlog` | every service with an outbox | an event saved to the outbox is still unpublished after 5 minutes |
| `dead-letters` | Catalog.API | `tvtracker_dead_letters` holds anything (see the ops page to replay) |
| `insights-run` | Analytics.Worker | the last insights run failed, or none finished in two intervals |
| `tvmaze-errors` | Catalog.SyncWorker | 10%+ of 20 or more TVmaze calls in 15 minutes failed (5xx, no answer, 429) |

A firing alert shows three ways: the service turns **Degraded** on the Aspire dashboard (its `/health` names the alert;
still 200, so nothing restarts it), one error log `Alert {Alert} firing: …` (and an information log when it's resolved),
and the `tvtracker.alerts.firing` gauge (1 or 0, tagged `alert`) on the `TvTracker.Alerts` meter, for a monitoring
backend's alert rules. `Alerts:Interval` and `Alerts:FirstCheck` change the timing.

### Feature flags

Blend, Universes, Essential cut, Tonight's plan (and planning it for two), Reunion radar, the Show DNA panel, DNA twins, When it gets good, Creator fingerprint, the TV time machine, Does it stick the landing?, Previously on…, the catch-up planner, Is it worth going back?, Backlog triage, Fits your time off, the spoiler shield, Where do I know them from?, Holiday episodes, the season verdict, the character trail, the watch-now button, crossover alerts, the weekly digest, taste twins, network report cards, Year in TV, mixtapes, the worth-it score, Call it, Six degrees, Your TV life, Where the cast went next, From the makers, Spoiler watch, Memorable lines, Who said it?, Your TV clock, It's complicated, the TV atlas, Episode lengths, Between seasons, Cast ages, Characters' names, Title formulas, the episode grid, Birthdays, Milestones, Same name, Far from home, Streaks, Bring your history, episode duels, the waiting room, While you wait, Social (following and the feed), the forecasts and nanogenres sit behind [OpenFeature](https://openfeature.dev) feature flags,
served by [flagd](https://flagd.dev) (the `flagd` resource on the Aspire dashboard). Flags live in
`src/TvTracker.AppHost/Flags/flagd.json`, and an edit applies while everything runs, with no restart.

**On by default: a small core.** Tracking, Up Next, the calendar, search, Discover, For you, ratings, lists, stats and
notifications have no flag and are always there. Of the flagged features above, flagd.json turns on these and leaves
the rest off (built and documented below, but hidden, with their endpoints answering 404):

| Flag | Why it stays on |
| --- | --- |
| `history-import` | Bringing a TV Time or Trakt history is how someone switches trackers |
| `spoiler-shield` | A tracker that spoils the next episode loses trust |
| `watch-now` | Where to watch, on every show page |
| `waiting-room` | When each caught-up show is back |
| `forecasts` | "What's next" on show pages: when the next season is likely, and whether you'll finish |
| `tonight-plan` | What to watch tonight, the daily question |
| `universes` | Franchise timelines and watch order, the clearest thing other trackers don't have |
| `essential-cut` | The shorter way through a long show |
| `social` | Following people and the feed |
| `list-links` | A list anyone can open by link, which brings people in |
| `affiliates` | Where-to-watch clicks counted and sent through affiliate programs: a way to earn |

- **Plans, payments and the Family plan are on too** (they're switches, not features to use); see [Plans](#plans).
- **Off features' background jobs still run** (Wikiquote lines, the atlas, cast credits, nanogenres), so turning a
  flag back on shows its feature at once.

| Flag | Gates |
| --- | --- |
| `blend` | `/blend`, its Discover card (and nav link when signed out), the "Blend … with another show" link on show pages |
| `universes` | `/universes` and universe pages, its Discover card (and nav link when signed out), and the "Shared universe" section on show pages |
| `essential-cut` | `/shows/{id}/essential-cut` and its teaser on show pages |
| `tonight-plan` | `/tonight` and its links on Home and Up Next |
| `tonight-together` | Tonight for two: the "Watching" choice on `/tonight`, the link on people's pages, and its endpoint |
| `watch-groups` | Groups and pick rounds: `/groups`, invite links (`/invite/{code}`), the links on the feed, the people page and friends' profiles, and their endpoints. Also needs `social` |
| `plot-twist` | Plot twist, a group's prediction league on a finale: the section on a group's page, `/groups/{id}/leagues/new`, `/leagues/{id}`, and their endpoints. Also needs `social` and `watch-groups` |
| `reunion-radar` | `/reunions` and its link on For you |
| `makers` | From the same creators on show pages, and its endpoint |
| `makers-for-you` | `/makers` and its link on For you, and the loved-shows and for-you endpoints (Pro and Family) |
| `show-dna` | The Show DNA panel on show pages (recommendations use DNA either way) |
| `dna-twins` | "Made like this, about something else" on show pages, and its endpoint |
| `endings` | "Does it stick the landing?" on ended shows' pages, and the Great endings list on Discover |
| `time-machine` | `/time-machine`, its teaser on Home and link on Insights, and its endpoint |
| `creator-fingerprint` | The "Creator fingerprint" section on person pages, and its endpoint |
| `gets-good` | "When it gets good" on show pages, its line in "Will you finish it?", and the Worth the wait list on Discover |
| `nanogenres` | Nanogenre chips on show pages, `/nanogenres`, the search filter and their endpoints (recommendations use them either way) |
| `forecasts` | "What's next" on show pages, "Will you finish them?" on Stats, and the finish-outlook endpoints |
| `known-faces` | "You know them from" on show pages' cast, and its endpoint |
| `holiday-episodes` | `/holidays`, its line on Home when a holiday is near and its link on Insights, and its endpoints |
| `season-verdict` | The season verdict on show pages, Insights' "Seasons that just ended", its endpoint and its notifications |
| `character-trail` | Character links on show pages' cast, the trail page, and its endpoint |
| `watch-now` | The "▶ Watch on Netflix" button on show pages |
| `affiliates` | Where-to-watch links through the counted `/go` redirect, `/settings/affiliates` and its Settings link, and the outbound and report endpoints (not postbacks) |
| `crossover-alerts` | Crossover notifications, "Crossover ahead" on Up Next, and the crossovers endpoints |
| `weekly-digest` | The weekly digest email, its Settings section and preview |
| `taste-twins` | `/taste-twins`, its For you link, and its endpoint |
| `network-reports` | `/networks`, its Discover link, and its endpoint |
| `year-in-tv` | `/year`, its Stats link, and its endpoint |
| `mixtape` | `/mixtape`, its Discover card and Blend link, and its endpoint |
| `taste-match` | Taste Match: the Match view of My shows (`/shows?view=match`: start one, your matches; `/match` sends you there), `/match/{token}` (a friend's answer and the result), its share card (`/match/{token}/card.png`), its Blend link, the inbox item that tells the inviter, and its endpoints. On by default; free. |
| `your-services` | Logos and prices on network report cards, `/services`, and its endpoints |
| `family-plan` | The Family plan's invites and members: `/settings/family`, `/family/join/{token}`, and their endpoints |
| `list-links` | A list's link (`/l/{token}`), its section on the list page, and its endpoints |
| `plans` | Plans: Free's limits on lists (3, no sharing), `/settings/plan` and the admins' `/settings/plans`; off, nobody is limited |
| `worth-it` | "Is it worth it?" on show pages, its highlight, and the Worth your time list on Discover |
| `episode-duels` | `/shows/{id}/duels`, its show page link, and Catalog.API's duels endpoints |
| `character-voting` | "Favourite character" on episode pages, "Fan favourites" on show pages, and Catalog.API's character vote endpoints |
| `waiting-room` | `/waiting`, its Up Next link, and its endpoint |
| `while-you-wait` | `/while-you-wait`, its Up Next and waiting-room links, and its endpoint (Pro and Family) |

- **Turning one off or on:** set its `defaultVariant` to `"off"` or `"on"`. When one comes on for good, add it to
  `FeatureFlags.OnByDefault` too (a unit test fails until the two agree).
  - The UI then hides its links and sections, and its pages say "Not available".
  - Its API endpoints answer 404.
  - The UI keeps an answer for up to 30 seconds.
- **For some users only:** add flagd `targeting`. The context has `targetingKey` (the user's Keycloak id) and `email`. For example, to keep Universes from one user:

  ```json
  "targeting": { "if": [ { "==": [ { "var": "email" }, "demo@example.com" ] }, "off" ] }
  ```

  flagd's `fractional` operator does percentage rollouts on `targetingKey`.
- **If flagd is down:** each flag is what flagd.json says by default (`FeatureFlags.OnByDefault` in code), so a flag
  server outage neither takes features away nor brings back the ones turned off. Targeting and the admins' overrides
  don't apply until it's back.
- **From the app:** admins get Settings → Admin → Feature flags (`/settings/flags`). Each flag can follow
  flagd.json, or be turned on or off for everyone.
  - **Admins:** the accounts with the Keycloak realm role `tvtracker-admin`: the `admin` account (admin / admin) by
    default. For anyone else, demo included, the page and its API answer 404. A username makes nobody an admin.
  - **The admin account** is in the realm file; Identity.API also creates it at startup when it's missing (a realm
    imported before it was added), and gives it the role.
  - **Making someone else an admin:** in Keycloak's console, realm `tvtracker`, Users, their account, Role mapping,
    Assign role (filter by realm roles): `tvtracker-admin`, or `tvtracker-moderator` for a moderator. It counts from
    their next token, within 15 minutes or at their next sign-in, and so does taking it away. A deployment's console
    isn't reachable, so there it is done on the machine, with Keycloak's own tool (the first command asks for the
    password, `KEYCLOAK_ADMIN_PASSWORD` in the deployment's `.env`; `remove-roles` takes a role away):
    ```bash
    docker compose -p tvtracker exec keycloak /opt/keycloak/bin/kcadm.sh config credentials --server http://localhost:8080 --realm master --user admin
    docker compose -p tvtracker exec keycloak /opt/keycloak/bin/kcadm.sh add-roles -r tvtracker --uusername THEIR-USERNAME --rolename tvtracker-moderator
    ```
  - **From before there were roles** admins and moderators were the usernames in `Admin:Users` and
    `Moderation:Users` in the AppHost's `appsettings.json`. A deployment that has those lists keeps them for one start:
    Identity.API gives the accounts they name the roles, logs a warning for each (check they are who you meant) and
    for each name with no account, and never reads the lists again.
  - **Whose the admin account is:** Identity.API records the id of the account it made (or first took over) on the
    realm, and goes by that, not by the username. An account from before there was a record is taken over once:
    it gets the configured password, its one-time codes, passkeys and linked accounts are removed, its address is
    set to `APP_ADMIN_EMAIL`, or without one `admin@example.com` (or, when another account holds that, a made-up `app-admin-…@example.com`),
    and last it is signed out. An admin can't delete their own account in Settings (409): the app could be
    left with none. If a different account turns up under the admin's username later, it is switched off, never
    given the admin's password, and Identity.API logs a critical error instead of "is ready in Keycloak": delete
    that account in Keycloak's console and restart Identity.API.
  - **Where changes go:** `Flags/overrides.json`, which flagd reads after flagd.json, so an override wins. It isn't
    checked in, and flagd.json is never edited. An override applies to everyone, ignoring flagd.json's targeting;
    "flagd.json" removes it.
  - **How fast:** services within seconds; the UI keeps answers for 30 seconds (the admin's own at once).
  - **Only in development:** Identity.API writes the file in the AppHost's Flags folder, which is bind-mounted into
    flagd, so it needs the two on one disk.
  - **API:** `GET /api/v1/admin/flags` and `PUT /api/v1/admin/flags/{key}` (`{ "on": true | false | null }`) on
    Identity.API.

### Plans

Three plans, behind the `plans` flag (on by default, with `payments` and `family-plan`), on top of what a visitor
without an account gets:

| Who | Gets |
| --- | --- |
| **Not registered** | The catalog: shows, episodes, people, search and Universes. No insights: those need an account (the services refuse a signed-out caller) |
| **Free** (registered) | Tracking, ratings, lists, history import, following people, and the basic insights: a show's Insights panel, the Insights and Discover pages, stats, the waiting room, the spoiler shield |
| **Pro** | Every insight that's turned on: Free's, plus Tonight's plan, the essential cut and forecasts today |
| **Family** | The same features as Pro, for the owner and up to 5 people they invite |

- **A plan is a set of feature flags:** a Pro feature has `"plans": "plus,family"` in its flag's metadata. A feature
  that's turned off is in no plan: turn its flag on to add it to Pro (or to everyone, without the plan rule).
- **The name:** the paid plan is "Pro" everywhere a person reads it. Its key is still `plus` (in flagd.json, stored
  plans, events and the payment provider's records), so nothing stored had to change.
- **With `plans` off,** nothing is limited by plan and Pro's features are open to every account.

Pro and Family are bought on `/settings/plan` through a payment
provider: Stripe or Polar in a deployment (and locally once either's test key is given), else, in development, a test provider.

- **Insights by plan:** 21 features carry the Pro rule (essential cut, Tonight's plan and Tonight for two, catch-up,
  Previously on…, Year in TV, taste twins, reunion radar, DNA twins, Mixtape, spoiler watch, Your TV life, Your TV
  clock, Your services, forecasts, From the makers you love, While you wait, the TV atlas, Milestones, network report
  cards, the TV time machine), and all 21 are turned on: they are what
  Pro adds, and `/settings/plan` lists them. Each of those flags has a
  plan rule in `Flags/flagd.json` (`"plans": "plus,family"` in its metadata), and an admin can put any feature into the
  paid plans, or take it out, on `/settings/flags`. On Free, a paid tool's card shows a Pro tag and its page says what
  Pro adds; `/settings/plan` lists each plan's insights from the flags. The services refuse a locked insight (404).
- **Free:** tracking, ratings and lists without a plan limit (up to the service's cap of 100 lists). **Pro:** Your
  services and the Pro features. Every plan can share lists, on its profile and by link. Lists were capped at 3 on
  Free and sharing was Pro-only at first; both opened to everyone, since a cap on lists is a cap on tracking and
  shared lists bring people in.
- **Family** (`family-plan` flag): Pro for the owner and up to 5 people they invite, on one subscription.
  - **Inviting:** `/settings/family` gives the owner an invite link (`/family/join/{token}`), which they can share or
    turn off. Whoever opens it signs in (or signs up) and joins while there's room.
  - **Members** get Pro's benefits while the owner pays for Family, with their own lists, ratings and watches; the
    owner sees only their names. A person is in one family at most; an owner with members can't join another.
  - **Leaving:** a member can leave, the owner can remove them, and a family ends when its owner stops paying for it or
    deletes their account. Anything made on the plan stays, as with any downgrade. Removing a member replaces the
    invite link, so the one they joined by doesn't let them back in; the owner's page shows the new one to share.
  - **API** (Identity): `GET /api/v1/me/family`, `POST`/`DELETE /api/v1/me/family/invite`,
    `DELETE /api/v1/me/family/members/{userId}`, `DELETE /api/v1/me/family/membership`,
    `GET /api/v1/family/invites/{token}` and `POST /api/v1/family/join` (`{"token":…}`; 409 with the reason when the
    family is full, ended, or you're in another).
- **Buying** (`payments` flag): each paid plan's card on `/settings/plan` has its price by the month and by the year,
  for your profile's region. Pro is $2.99 a month or $29.99 a year, Family $4.99 or $49.99; other regions' prices are
  set in `Payments:Prices` on Financials.API. A purchase takes you to the provider's checkout and back, and the plan
  changes as soon as the provider confirms the payment (within seconds). One subscription at a time: to switch between
  Pro and Family, cancel and buy the other.
  - **Cancelling:** you keep the plan until the period you paid for ends, then go back to Free (nothing you made goes),
    and you can take the cancellation back until then. If a renewal never arrives, the plan ends 3 days after the period
    (`Payments:GraceDays`).
  - **Receipts** are in your data export, with the subscription. Deleting your account stops the subscription at once
    and deletes the payment records here (the provider keeps its own for its books).
  - **Trying it locally:** the AppHost turns on the test provider. "Buy" goes to the web app's `/dev/payments` page,
    which charges nothing; "Pay" sends Financials a signed webhook as a real provider would. Its subscription page
    (linked from your plan) renews it or ends it at once, to try a renewal or a period's end.
  - **Stripe:** "Buy" uses hosted checkout and "Manage billing" opens Stripe's customer portal. See
    [Set up payments](docs/setup-payments.md#stripe) for configuration.
  - **Polar** (polar.sh) is a merchant of record and provides hosted checkout. See
    [Set up payments](docs/setup-payments.md#polar) for product, webhook and credential setup.
  - **In the phone app, through its store.** The app stores require their own billing for a subscription bought
    inside an app, so there the plan page sells through the store the app came from, after the .NET MAUI billing
    sample (`IBillingService` in the shared UI; `BaseBillingService` and one `BillingService.<Store>.cs` per store in
    `src/Clients/MobileApp/Services/Billing`, each compiled for its own target alone).
    - **The products** are the same in every store: one auto-renewing subscription for each plan and term, under the
      ids `plus_month`, `plus_year`, `family_month`, `family_year` (`StoreProducts`). The store sets and shows the
      price; a product the store doesn't have isn't offered.
    - **The store's word isn't taken for it.** The app buys, then presents the purchase
      (`POST /api/v1/me/store-purchases`, `{"store": "googleplay", "token": "..."}`); Financials asks the store what
      the purchase is and records it through the same ledger as a provider's webhook: subscription, receipts at what
      the store charged, the plan change. A purchase carries a hash of the member's id, and one that carries another
      account's, or is already another member's, is refused (409). One the service can't record (the member already
      has a subscription) isn't acknowledged, and Play refunds it within three days.
    - **Which stores:** the app sells through its store only where Financials can check that store's purchases
      (`stores` in `GET /api/v1/plans/prices`); a store it can't check would take the money and move no plan.
      **Google Play is checked; the App Store and the Microsoft Store are not yet**, so the iOS, Mac and Windows apps
      have the store's half written (StoreKit, `Windows.Services.Store`) and sell nothing until Financials can verify
      their purchases (the App Store Server API; the Microsoft Store's collections API).
    - **Google Play setup, notifications and configuration check:** see
      [Set up payments](docs/setup-payments.md#google-play-billing).
    - **Afterwards:** a renewal extends the period with a receipt of its own (Play's order id, so it counts once); a
      cancellation in Play shows as "ends on"; Play's grace period after a failed renewal tells the member; on hold,
      paused, expired or revoked ends the plan, and a hold that recovers brings it back. A store's subscription is
      cancelled and resumed in the store: the plan page links there instead of offering Cancel, on the web too.
      Deleting the account, or a full refund, stops the subscription at Play.
    - **Restore purchases** on the plan page presents whatever the store account owns: a new phone, a reinstall, or
      a purchase whose report didn't get through (the page also does this quietly each time it opens).
    - **Not tried against Google Play:** the verification is written to Google's published API (androidpublisher v3)
      and tested against a stand-in for it; the Android app builds with the Play Billing Library (8), but no purchase
      has been made on a device. The iOS, Mac Catalyst and Windows billing files compile against Apple's and
      Microsoft's reference assemblies and have never been built into an app or run.
  - **Admins** can still set anyone's plan on `/settings/plans`; a subscription ending moves back only the plan it paid
    for.
  - **API** (Identity): `GET /api/v1/plans/prices`, `GET /api/v1/me/subscription` (204 without one),
    `POST /api/v1/me/checkout` (`{"plan": "plus" | "family", "interval": "month" | "year"}`, the checkout's address
    back; 409 with a subscription running, 503 with no provider), `POST /api/v1/me/subscription/cancel` and
    `/resume`, and the providers' `POST /api/v1/payments/webhooks/{provider}` (`test` or `stripe`; signed, 400
    otherwise; 200 for a signed event the app doesn't act on, so Stripe doesn't retry it).
- **Where it shows:** `/settings/plan` compares the plans and shows yours. If a plan has a list limit again, the lists
  page says "2 of 3 lists on Free" and turns Create off at it. Lists and sharing still go through the plan's
  `MaxLists` and `ShareLists`, so a plan can get a limit back without new plumbing.
- **Nothing is taken away:** lists made before the limits, or while on Pro, stay, shared ones stay shared, and a free
  user can still edit, unshare or delete them. Only a new list or a new share is refused.
- **Setting a plan:** admins search people and pick a plan on `/settings/plans`. A change reaches
  Catalog.API, which enforces the limits on lists, within seconds.
- **API:**
  - `GET /api/v1/me/plan` (Identity) gives the caller's plan and its limits.
  - `GET /api/v1/admin/plans/users?q=` and `PUT /api/v1/admin/plans/users/{userId}` (`{"plan":"plus"}`) are for
    admins (404 for anyone else).
  - `GET /api/v1/lists/limits` (Catalog.API) gives what the lists endpoints enforce.
  - Past a limit, Catalog.API answers 403 with a problem of type `plan-limit` naming the plan that allows it.

### Profile pictures

People set a picture in Settings → Profile; it shows beside their name on their profile, in people lists, in the feed,
among friends on a show, and (their own) in the header. Without one, their initial shows.

- **Two ways:** upload a picture, or give the https address of one elsewhere. Whichever was done last is the picture.
- **Uploads** are cropped to a square and shrunk to 256 pixels in the browser (`wwwroot/avatar.js`), then kept by
  Identity.API in its database (`profile_avatars`), so they are backed up and deleted with the account. Identity
  takes JPEG, PNG and WebP up to 256 KB, going by the file's first bytes; SVG is refused.
- **Serving:** `GET /api/v1/avatars/{userId}` on Identity.API needs no sign-in. A profile's `avatar` is that path with
  a `v` that changes on each upload, so browsers keep a picture for good. The web app passes pictures on at
  `/avatars/{userId}`; the phone loads them through the gateway.
- **A picture elsewhere** is fetched once by Identity.API when the profile is saved with a new address, and kept and
  served like an upload: nobody else's browser or phone is sent to that site, which would learn who looked and when,
  and the UI loads no avatar that isn't a kept picture's path. The fetch (`AvatarFetcher`) takes https only (up to 3
  redirects, each checked), only public addresses (not this machine, private or link-local ones, checked as it
  connects), JPEG, PNG or WebP up to 1 MB, within 5 seconds, without a proxy; anything else is refused with a reason
  and the profile isn't saved. Clearing the address keeps the picture; Remove takes away both. An address saved
  before this is fetched in the background a minute after Identity.API starts (`AvatarBackfill`). One that can't be
  is tried again at the next start, and forgotten when its owner saves their profile and it still can't.
- **How the rest know:** Identity's profile events carry the avatar, and Social keeps it with the name.
- **API:** `PUT /api/v1/me/avatar` (`{ "image": "<base64>" }`) and `DELETE /api/v1/me/avatar`, signed in.
- **Not there yet:** comments and community notes show names only, and the data export doesn't include the picture.

### List links

A list's page has **Get a link** (behind the `list-links` flag): anyone with the link (`/l/{token}`) sees the list,
read-only, without signing in or having an account.

- **What it shows:** the list's name, description and shows (each linking to its show page), not who made it.
- **Separate from profile sharing:** a private profile or a block doesn't stop a link; sending it is the owner's choice.
- **Turn off link** stops it working at once; a new link has a new address. Deleting the list or the account ends it too.
- **Share link** opens the share sheet on a phone and copies the link elsewhere.
- **The address** is the web app's own on the web; the phone uses `MobileSettings.WebAddress` (this machine in
  development, so set it to the public address for a release).
- **API:** `POST` / `DELETE /api/v1/lists/{id}/link` (owner), and `GET /api/v1/linked-lists/{token}` (anyone) on Catalog.API.
  The token is 128 random bits, so links can't be guessed.

### Navigation

- **Main sections only:** signed in, the top navigation is Home, Up Next, My shows, Discover, For you,
  Insights, Feed, Search and Inbox. Each section's tools are cards at the top of its page:
  - Up Next: backlog, waiting room, Tonight's plan and time off.
  - My shows: lists, and the calendar as its second view (`/shows?view=calendar`; `/calendar` still leads there).
  - Discover: Blend, Mixtape, Six degrees, Universes, nanogenres and network report cards.
  - For you: reunion radar and taste twins.
  - Insights: the time machine and holiday episodes.
  - Stats: Year in TV.
- **On a phone** the cards show only their names, two to a row, so the page's own content starts on the first screen.
- **Signed out,** the navigation is Home, Search, Discover, Blend and Universes.

### Mail for password reset

Keycloak sends two emails of its own: the link to reset a forgotten password, and the one that confirms a new
account's address. It can send neither until it has a mail account, and any SMTP service will do (Amazon SES,
Postmark, Brevo, a mailbox at your domain's host).

- **Give it to the app:** the server, the address mail comes from, and the sign-in the server asks for.
  - deployed: in the deployment's `.env`, then run `scripts/deploy.sh` again:

    | Setting | |
    | --- | --- |
    | `SMTP_HOST` | The mail server, e.g. `email-smtp.eu-west-1.amazonaws.com` |
    | `SMTP_FROM` | The address mail comes from, e.g. `no-reply@tv.example.com`; the service must allow it |
    | `SMTP_USER`, `SMTP_PASSWORD` | The account's sign-in; empty for a server that asks for none |
    | `SMTP_PORT` | 587 when empty. 465 uses SSL; every other port STARTTLS, except 25 and 1025 with no sign-in, which use none |
    | `SMTP_ENCRYPTION` | `starttls`, `ssl` or `none`, when the port doesn't say it |

  - locally: `aspire secret set "Parameters:smtp-host" "<host>"` and likewise `smtp-from`, `smtp-user`,
    `smtp-password`, `smtp-port` and `smtp-encryption`, in `src/TvTracker.AppHost`.
- **Locally there's a mail catcher:** with no mail account set, the AppHost runs [Mailpit](https://mailpit.axllent.org)
  and points Keycloak and the app's own email at it. Open the `mailpit` resource's link in the Aspire dashboard to
  read what was sent: password reset, the link confirming a new account's address, alerts and the weekly digest.
  Nothing leaves the machine. Setting `smtp-host` and `smtp-from` replaces it with a real account for Keycloak.
- **What happens:** Identity.API puts the account on Keycloak's realm on start (`RealmSecretsSeeder`), as a step of
  its own: a mail setting Keycloak refuses doesn't hold up the client secrets or Google sign-in.
  - **Mail comes from the app's name:** the one set in Settings when there is one, and a rename there reaches
    Keycloak at once.
  - **Taking it away:** empty `SMTP_HOST` (or `SMTP_FROM`) and deploy again. The realm's mail account is removed and
    new accounts stop being asked to confirm their address. A mail account set by hand in Keycloak's console isn't
    the app's and is left alone.
- **New accounts confirm their address:** with a mail account, registering sends a confirmation link and the account
  can't be used until it's followed. That keeps the app's own emails going only to addresses that are someone's.
  `Keycloak:Smtp:VerifyEmail=false` on Identity.API leaves it off. Accounts made by the app (the admin, load-test
  users, personas) count as confirmed, as do ones that sign in with Google.
- **An address is the app's only once it is confirmed.** Until then the profile and the alerts have none, and no alert or
  digest is emailed, whichever service is asked. Without a mail account nobody can follow a link, so a new member's
  address isn't used unless they sign in with Google, or you tick "Email verified" on their account in Keycloak's
  console; it is taken over when they next open the app. An address the app saved before it had this rule stays.
- **Accounts that are already there** are marked as confirmed when confirming is first switched on, so nobody who
  registered before the mail account is held at "verify your email" (someone with a mistyped address could never
  get past it). Their addresses have not been checked.
- **Tried** against a local mail catcher: "Forgot Password?" on the sign-in page sent a reset email from the app's
  name with a working link; a new registration was held at "Email verification" and its confirmation email arrived;
  the existing `demo` and `admin` accounts still signed in.
- A deployment's mail account is Keycloak's only. The app's own emails (alerts, the weekly digest) go through Azure
  Communication Services there (`email-connection-string`); locally they go to Mailpit unless that is set.

### Sign in with Google

See [Set up Google sign-in](docs/setup-google.md) for the Google Cloud OAuth client and local or deployment
configuration. Google Play billing is separate; see [Set up payments](docs/setup-payments.md#google-play-billing).

### Landing page, privacy and terms

- **Landing page:** signed out, Home (`/`) opens with what the app does, "Get started free" (Keycloak's sign-in page,
  where Register creates the account), the four things that set it apart, and what Free, Pro and Family include, with
  Trending below. Signed in, Home is unchanged.
- **Privacy** (`/privacy`) and **Terms** (`/terms`), linked from Settings (its last section) and, while signed out, from every page's footer; readable signed out. They
  describe what the app actually does:
  - **Privacy:** who runs it; what's stored (network addresses in rate limits and logs included); what stays on the
    device; what each use rests on (the agreement, a legal duty, a legitimate interest, the user's choice); what
    others see; who else gets data (hosting, Stripe, email delivery, push services, streaming links, the pictures'
    host); data kept abroad; cookies; how long things are kept (backups and logs included); security; rights, export
    and deletion in Settings; and where to complain (EU authorities, the UK's ICO, South Africa's Information
    Regulator).
  - **Terms:** personal use; accounts and age; posts, moderation and reporting; where the show data comes from and
    that where-to-watch is inferred; plans, automatic renewal, cancelling, a 14-day refund on a first purchase,
    failed payments and price changes; ending and closing; what the operator is responsible for; whose law applies.
  - Keep them in step when a feature stores something new or sends data somewhere new, and change
    `PrivacyPage.LastUpdated` with the text.
- **Who runs it:** `Branding:Operator` (the legal name; default the app's name) and `Branding:ContactEmail`, and for
  a seller the law also wants `Branding:OperatorAddress`, `Branding:CompanyNumber` (a phrase, such as "registered in
  South Africa, no. 2026/123456/07") and `Branding:GoverningLaw` (whose law the terms are under). The AppHost passes
  them to the web app; in a deployment they're `OPERATOR_NAME`, `CONTACT_EMAIL`, `OPERATOR_ADDRESS`, `COMPANY_NUMBER`
  and `GOVERNING_LAW` in `.env`.
- **Reviewed, not legal advice:** the pages were checked against the code, but a lawyer still has to confirm them
  for the country the operator is established in.

### White label and theme

- **In Settings, for admins:** Settings → Admin → **Name and company** (`/settings/branding`) sets the app's name, an
  accent colour, and the company behind it (legal name, contact email, postal address, registration, governing law),
  which the privacy policy and terms show. No restart:
  - **Who sees it when:** the admin's own copy of the web app at once; everyone else's pages, the phone app, and the
    services that put the name in what they write (the weekly digest's subject, push titles, default list names)
    within a minute.
  - **What's left empty keeps the configured value** (`Branding:*` below, or `.env` in a deployment), so configuration
    still sets the defaults and Settings overrides them field by field.
  - **The accent colour** is six hex digits; it's used as given on a light background and lightened automatically on
    a dark one, and the gradients' second colour follows it. The header's TV mark becomes its outline in that colour.
  - **Stored** in Identity's database (`site_settings`, one row). `GET /api/v1/branding` needs no sign-in, since the
    signed-out pages show it; `PUT /api/v1/admin/branding` is for admins.
- **App name:** `Branding:AppName` in the AppHost's `appsettings.json` (default "TV Tracker"), or the
  `Branding__AppName` environment variable when starting the AppHost. It names the header, page and browser titles,
  "… users" in insights and Discover, the ops page, and the title of a push notification without one. The AppHost
  passes it to the web app, Catalog.API, Analytics.Worker and Social.API.
  - **Phone:** `-p:TvTrackerAppName="Couch Club"` when building the app (or `app_name` in the Android workflow)
    names it on the home screen and inside. The Android TV banner spells "TV Tracker" out as a picture, so under
    another name the build uses one with the TV alone (`Resources/WhiteLabel/tv_banner.png`); a banner of your own,
    320x180 and named `tv_banner.png`, is given as `-p:TvTrackerTvBanner=/path/to/tv_banner.png`.
  - **Sign-in pages:** Identity.API sets the Keycloak realm's name (`displayName`) to the app's when it starts and
    when an admin saves the name in Settings, so the sign-in pages and Keycloak's mail say it too.
  - **About page** (`/about`, linked from Settings and, signed out, from the footer): the app's name, version and
    build. On the web the build is the commit it was built from; in the phone app it is the store's build number
    (`ApplicationVersion`). Under any name but TV Tracker it also says "Powered by TV Tracker".
- **Sign-in pages:** Keycloak's sign in, register, forgotten-password and related pages wear the app's look (its
  colours, type, brand mark and buttons) through a Keycloak login theme, `src/TvTracker.AppHost/Themes/tvtracker/login`:
  a stylesheet over Keycloak's own theme (`keycloak.v2`), so the pages themselves stay Keycloak's.
  - **Where it's set:** the realm file names it (`loginTheme`), and Identity.API sets it on a realm imported before
    the theme existed. The AppHost mounts `Themes` into Keycloak; a deployment mounts it from the checkout.
  - **What it doesn't follow:** the accent colour and theme chosen in the app. It uses the default colours, and
    light or dark as the device says. Change the colours at the top of `resources/css/tvtracker.css`.
  - **After changing it in a deployment,** restart Keycloak (`docker compose -p tvtracker restart keycloak`): in
    production mode it caches themes.
- **Theme:** the ☀/☾ button in the header switches between light and dark. Settings → Theme also offers Same as
  device (the default). On a phone-width screen the header drops its Sign out button to fit one row; Sign out is in
  Settings. Kept per device or browser, and applied before the page
  first paints, so a saved choice doesn't flash the other theme. Available signed out too.

### Mobile app

The mobile app isn't started by the AppHost. With the AppHost running, run `src/Clients/MobileApp` from Visual Studio,
VS Code (C# Dev Kit + .NET MAUI extension) or Rider on an Android emulator, iOS simulator, Mac or Windows.

- It talks to the Mobile BFF and Keycloak on `localhost` (`10.0.2.2` from the Android emulator); see `Services/MobileSettings.cs`.
  On a physical phone on the same network, build with this machine's LAN address: `-p:TvTrackerLocalHost=192.168.1.20`.
- Sign-in opens Keycloak in the system browser and returns via `tvtracker://callback`. On Windows the sign-in page
  opens inside the app instead (MAUI's web authenticator doesn't work there). A sign-in that fails says why.
- Only Keycloak refusing to renew the app's sign-in ends it. While Keycloak is down or the connection drops half way, the
  member stays signed in and the app does as it does offline: what it has saved, and changes sent later.
- When a sign-in ends by itself, a banner says so, and a comment, tip, correction, list change, league question or
  moderator's edit being written is back in its form after signing in again, for the same member only. The web app
  keeps it in the browser tab meanwhile.
- Signing out revokes the app's refresh token at Keycloak (the realm's `protocol/openid-connect/revoke`) before it
  forgets it, so a copy of the token stops working too. Without a connection it waits five seconds at most and signs
  out all the same; the token then lasts until the realm's offline session runs out or is ended in Keycloak.
- Deep links: `tvtracker://shows/{id}` opens a show.
- **Building on Linux** (Android only; iOS and Mac Catalyst need a Mac):
  ```bash
  dotnet workload install maui-android
  USER=$(whoami) dotnet build src/Clients/MobileApp -t:InstallAndroidDependencies -f net10.0-android \
    -p:AndroidSdkDirectory=$HOME/android-sdk -p:AcceptAndroidSDKLicenses=True
  dotnet build src/Clients/MobileApp -f net10.0-android -p:AndroidSdkDirectory=$HOME/android-sdk
  ```
- On Android the main sections (Up Next, My shows, Discover, Insights, Search) are a bar floating at the foot of the screen instead of links in the header (`IPlatformServices.BottomBar`, `Layout/BottomBar.razor`); the other platforms and the web keep the header.
- Offline: show pages, Up Next, lists and progress are cached in SQLite; follows, watched marks, ratings, reactions, list changes, notifications read and recommendations dismissed offline are queued and sent when the connection is back. While they wait, the saved pages are shown as changed: Up Next moves on to the episode after one marked watched (when the show's page and that season were opened before; otherwise the show leaves the list until the service says what is next), a show unfollowed or no longer being watched leaves it, and a show followed to watch joins it at its first episode not watched (when its page and seasons were opened before); a show followed is among the followed, lists show what was renamed, deleted, put in and taken out, and stars given show as given. The banner says how many changes are waiting, when they are being sent, and if the service wouldn't take one. A season, or everything up to an episode, marked at once is ticked from the seasons the phone has saved, so one never opened stays as it was until it is sent. A reaction shows as chosen and counted, a notification read shows as read and leaves the unread count, and a recommendation dismissed leaves the list. Saved pages not refreshed for 60 days are dropped.

#### Android TV

The Android app installs on Android TV and Google TV as it is: the same package, no separate build.

- **What makes it a TV app:** the manifest says a touchscreen and the TV launcher (`leanback`) are both optional, the
  main activity answers the TV home screen's launcher, and the home screen shows `Resources/Images/tv_banner.png`.
- **Sign-in on a TV** opens Keycloak's page inside the app, since a TV may have no browser.
- **Getting around** is the remote's arrows and OK. On a TV the app loads `tv.js`, which moves the focus to the nearest
  link, button or field in the arrow's direction (along a row or column first), scrolls through long stretches of
  reading, and leaves the arrows to a text field's caret or a slider until its end. A link that wraps is placed by
  its lines, and something the nearest-thing rule would never land on (a button alone at the end of a row) is
  stopped at on the way past, so everything on a page can be reached. OK presses what has the focus.
  What the focus goes to is scrolled clear of the header, however tall that is (one row, or two under a long app name).
  Back goes back a page, and leaves the app from the first one (on a phone too).
  The script's rules are tested in `tests/TvRemote` (`node --test tests/TvRemote/tv.test.mjs`, also a step in CI).
- **How it looks on a TV:** the header's links instead of the phone's bottom bar, everything a size larger, a margin
  at the screen's edges, and a thick ring round what has the focus (`html.tv` in `app.css`).
- **Try it:** `dotnet build src/Clients/MobileApp -t:Run -f net10.0-android` with an Android TV emulator or a TV
  connected over `adb connect <ip>`.
- **Google Play:** add the Android TV form factor to the app in the Play Console (it asks for a TV banner and TV
  screenshots) and upload the same bundle. It has not been run on a TV from this repository.

#### Releasing the Android app

A release is a signed app bundle (`.aab`) built for one deployment: its host is built in, and everything goes over https.

- **What a Release build does differently from a debug one:**
  - It talks to `https://PUBLIC_HOST/` (the site), `https://PUBLIC_HOST/api/` (the gateway) and
    `https://PUBLIC_HOST/realms/tvtracker` (sign-in), from `-p:TvTrackerPublicHost=PUBLIC_HOST`. Without that property
    a Release build fails, so one that talks to `10.0.2.2` can't be shipped by mistake.
    The host comes from that property alone: the app's source names none, so a build never sends sign-ins and
    tokens to a deployment it wasn't built for.
  - Plain http is refused (`usesCleartextTraffic` is on in debug builds only) and sign-in requires https.
  - It is an app bundle, with R8 shrinking and obfuscating the Java side, as Google Play asks.
- **Never backed up:** in any build, the app's data is left out of cloud backups and phone-to-phone transfers. The
  offline cache holds the signed-in person's data, and their tokens can't be restored, so a restore would leave a cache
  with no owner.
- **Building against your own deployment from the IDE:** copy `src/Clients/MobileApp/MobileApp.local.props.example` to
  `MobileApp.local.props` (ignored by git) and put your host there in place of `tv.example.com`. The project file
  itself names no host, so a build for another deployment, and CI's, are unaffected; a `-p:TvTrackerPublicHost=` on
  the command line still wins.
- **The signing key** (once; keep the file and its password somewhere safe, since Play ties the app to it):
  ```bash
  keytool -genkeypair -v -keystore upload.keystore -alias upload -keyalg RSA -keysize 2048 -validity 10000
  ```
- **Build it by hand:**
  ```bash
  printf '%s' 'THE-KEYSTORE-PASSWORD' > /safe/place/password   # read by the build; never on the command line
  dotnet publish src/Clients/MobileApp -c Release -f net10.0-android -p:AndroidSdkDirectory=$HOME/android-sdk \
    -p:TvTrackerPublicHost=tv.example.com -p:TvTrackerCatalogSource=tvmaze \
    -p:ApplicationDisplayVersion=1.0 -p:ApplicationVersion=1 \
    -p:AndroidSigningKeyStore=/safe/place/upload.keystore -p:AndroidSigningKeyAlias=upload \
    -p:AndroidSigningKeyPass=file:/safe/place/password -p:AndroidSigningStorePass=file:/safe/place/password
  ```
  The bundle is `bin/Release/net10.0-android/publish/com.tvtracker.mobile-Signed.aab`. `ApplicationVersion` is the
  build number: every upload needs a higher one than the last. `ApplicationDisplayVersion` is what people see.
- **Or from GitHub** (Actions → Android → Run workflow): it asks for the host and the version, and keeps the signed
  bundle as the run's artifact. It needs three repository secrets: `ANDROID_KEYSTORE_BASE64`
  (`base64 -w0 upload.keystore`), `ANDROID_KEYSTORE_PASSWORD` and `ANDROID_KEY_ALIAS`. The same workflow builds the
  app on any pull request that touches it.
- **Before the first upload, in the app:**
  - `ApplicationId` in `MobileApp.csproj` is `com.tvtracker.mobile`. It can never change once the app is on Play, so
    set it to a name under a domain you own first.
  - `-p:TvTrackerAppName=...` (and the TV banner), if the app isn't called TV Tracker.
  - The deployment's Keycloak realm must have the `tvtracker-mobile` client with `tvtracker://callback` as a redirect
    (the realm the AppHost ships has it).
- **In Play Console** (none of this is in the repository):
  - **Privacy policy:** `https://PUBLIC_HOST/privacy`.
  - **Account deletion:** Play asks for a web address where people can ask for their account to be deleted, as well as
    a way in the app. Both are Settings → Your data → Delete account; the address is `https://PUBLIC_HOST/settings`.
  - **Data safety form:** what the app collects is listed in the privacy policy: account details (name, email), what
    people watch, rate and write, and, with affiliate links on, where-to-watch clicks without who clicked. Nothing is
    sold; data goes over https; people can export and delete it.
  - **Sign-in for the reviewer:** a test account's username and password, since the app is of little use signed out.
  - **Content rating, target audience, store listing** (name, descriptions, icon, phone screenshots, feature graphic).
  - **GIFs from GIPHY and people's comments** make this an app with user-generated content: say so, and say that
    comments can be flagged and are moderated.
  - **Paid plans:** Play requires its own billing for a subscription bought inside an app, and doesn't allow sending
    people to another checkout. So the app never links to the web's checkout (`IPlatformServices.SellsPlans` is
    false on the phone), and sells through Play Billing once the backend can check Play's purchases
    ([Set up payments](docs/setup-payments.md#google-play-billing)): the four subscriptions made in the Play Console
    and `GOOGLE_PLAY_PACKAGE` and `GOOGLE_PLAY_SERVICE_ACCOUNT` set on the deployment. Until then the plan page shows
    the plans and what the person has, and offers nothing to buy. A plan bought on the web is honoured in the app
    either way.
- **Push notifications** are in the Android app once it is built with a Firebase project's four values and the
  deployment has a Notification Hubs hub (below). Built without them, the app doesn't offer push. A TV isn't
  offered it either. Tapping a notification opens the page it is about, and one that arrives while the app is open
  is shown too. The device's token is registered again when Firebase replaces it, and checked at each start.
  - **Firebase:** add an Android app with the package `com.tvtracker.mobile` to a Firebase project, and from its
    `google-services.json` pass `-p:TvTrackerFirebaseAppId=` (`mobilesdk_app_id`), `-p:TvTrackerFirebaseApiKey=`
    (`current_key`), `-p:TvTrackerFirebaseProjectId=` (`project_id`) and `-p:TvTrackerFirebaseSenderId=`
    (`project_number`) to the build. The release workflow passes them from the repository secrets
    `FIREBASE_APP_ID`, `FIREBASE_API_KEY`, `FIREBASE_PROJECT_ID` and `FIREBASE_SENDER_ID` when all four are set.
  - **Notification Hubs:** make a hub in Azure, give it the Firebase project's service-account key (FCM v1), and
    set the hub's connection string as `PUSH_HUB_CONNECTION_STRING` (and `PUSH_HUB_NAME` if it isn't `tvtracker`)
    in the deployment's `.env`.
  - None of this has run on a phone yet: the code compiles and the hub's side is tested against a stand-in.
- **The site's links open in the app** once the deployment says which app is its own. Until then they open in the
  browser, and everything else works as before.
  - **Set it up:** copy the **SHA-256 certificate fingerprint** from Play Console (your app → App integrity → App
    signing) into `ANDROID_APP_CERTIFICATES` in the deployment's `.env`, and run `deploy.sh` again. It has to be the *app
    signing key* certificate: Play signs what people install with its own key, not your upload key. To test a build
    you install yourself, add your upload key's too, after a comma (`keytool -list -v -keystore upload.keystore`).
    `ANDROID_APP_PACKAGE` is only for an app with another `ApplicationId`.
  - **Check it:** `https://PUBLIC_HOST/.well-known/assetlinks.json` lists the package and fingerprint (404 means none is
    set). On a phone with the app: `adb shell pm get-app-links com.tvtracker.mobile` says `verified` for the host. Android
    asks when the app is installed, so an app installed earlier needs `adb shell pm verify-app-links --re-verify
    com.tvtracker.mobile`, an update, or some days.
  - **Which links:** shows, episodes, people, lists, shared lists, members, groups, universes and invitations. Taste
    Match links stay in the browser, because the app opens their picture there itself.
  - **Sign-in is safer with it.** Any app may claim `tvtracker://` links, the sign-in's among them (PKCE makes a caught
    code useless, but the sign-in fails). On Android 12 and later, once the phone has verified the site, sign-in comes
    back to `https://PUBLIC_HOST/app/signed-in`, which only this app is given. Identity.API adds that address to the
    `tvtracker-mobile` client as it starts. Older phones, TVs and iOS keep `tvtracker://callback`. If the browser loads
    the page itself, a button on it hands the sign-in to the app.
  - None of this has run on a phone yet.
- **Not there yet:** push on iOS and Windows (only Android has a token provider), and iOS universal links (iOS opens
  `tvtracker://` links only).

## Architecture

| Project | Path | Purpose |
| --- | --- | --- |
| TvTracker.AppHost | `src/TvTracker.AppHost` | Aspire orchestration; `Realms/` holds the Keycloak realm |
| TvTracker.ServiceDefaults | `src/TvTracker.ServiceDefaults` | OpenTelemetry, health checks, service discovery, resilience (a failed call is retried, but a POST is sent once, as it may have been carried out), JWT validation |
| TvTracker.EventBus | `src/TvTracker.EventBus` | `IEventBus`, handlers, subscriptions |
| TvTracker.EventBus.RabbitMQ | `src/TvTracker.EventBus.RabbitMQ` | RabbitMQ implementation (one queue per service, retry-once then drop) |
| TvTracker.Persistence | `src/TvTracker.Persistence` | EF Core outbox, inbox (idempotent consumers), database initialisation |
| TvTracker.InsightsEngine | `src/TvTracker.InsightsEngine` | The insights worked out from facts: per show (worth it, gets good, endings, forecasts, DNA, tags) and per viewer (streaks, essential cut, catch-up, backlog, Year in TV, taste, taste twins, reunion radar and the rest of the on-request insights). No database, HTTP or flags: Analytics.Worker and Analytics.API load the facts and store or serve the results |
| TvTracker.IntegrationEvents | `src/TvTracker.IntegrationEvents` | Event contracts |
| Identity.API | `src/Services/Identity` | Profile, timezone/region, account deletion, data export (Keycloak does sign-in) |
| Catalog.Data / Catalog.API | `src/Services/Catalog` | Shows, seasons, episodes, cast and people (actor pages), where to watch, search (title and semantic), schedule; and what members do with shows: follows, statuses, watched episodes, progress, Up Next, calendar, lists and stats; ratings, summaries, spoiler-safe comments, reactions, viewers' tips, flags, corrections and moderation |
| Catalog.ImportCli | `src/Tools` | `tvtracker-import`: bulk import by titles, TVmaze ids or top N, through the sync worker |
| TvTracker.LoadGen | `src/Tools` | `tvtracker-load`: load-test users browsing (and tracking) through the Mobile BFF, with a per-endpoint report |
| TvTracker.OpsPortal | `src/Tools` | `tvtracker-ops`: a developer's page of which services are up and the catalog's ops figures, on localhost with no sign-in |
| Catalog.Embeddings | `src/Services/Catalog` | Text embeddings for semantic search: the model (served by Docker Model Runner by default, or in-process with ONNX Runtime) and how close counts as a match |
| Catalog.Search | `src/Services/Catalog` | Search: by title and near-spelling, by meaning, and the three put into pages |
| Catalog.Mixes | `src/Services/Catalog` | Blend and Mixtape: the shows that sit between two or more others |
| Catalog.SyncWorker | `src/Services/Catalog` | Imports/refreshes shows from the provider (including search matches for Catalog.API), embeds shows for semantic search, detects changes, publishes events, detects aired episodes |
| Social.API | `src/Services/Social` | Following people, the activity feed, people search and pages, the "share my activity" setting; and members' alerts (`Social.API/Notifications`): preferences, quiet hours, devices, inbox, the weekly digest, push / web push / email delivery |
| Financials.API | `src/Services/Financials` | The business's money: selling plans (checkout, the providers' webhooks, subscriptions, receipts; it tells Identity.API when a member starts or stops paying), the affiliate programs, clicks and commission (Catalog.API builds the links from the programs it publishes), the revenue report, and the monthly statement of that income against the costs an admin enters |
| Analytics.Worker / Analytics.API | `src/Services/Analytics` | Insights for signed-in users: best and worst seasons, top episodes, season trends, episode patterns, run facts, premiere build-up, shared cast, discovery lists, actor insights, your taste |
| Mobile.Bff | `src/ApiGateways/Mobile.Bff` | YARP gateway for the mobile app (`/catalog/...`, `/identity/...`, ...; `/tracking/...` and `/ratings/...` go to Catalog.API and `/notifications/...` to Social.API, which those services became part of) |
| TvTracker.UI | `src/Clients/TvTracker.UI` | Every page and component, shared by web and mobile |
| WebApp | `src/Clients/WebApp` | Blazor web app; OIDC sign-in, tokens kept server-side in Redis (a set for each sign-in, so signing out of one browser leaves the others), browser push |
| MobileApp | `src/Clients/MobileApp` | MAUI Blazor Hybrid app; OIDC + PKCE, SQLite offline store, deep links |

How events flow:

- **Catalog.SyncWorker** publishes `ShowAdded`, `ShowUpdated`, `EpisodesScheduled` (one per show sync, up to 500 episodes each), `EpisodeAired`, `SeasonAnnounced`, `ShowStatusChanged`.
- **Catalog.API** publishes what members do with shows: `ShowFollowed`, `ShowUnfollowed`, `EpisodeWatched`, `EpisodeUnwatched`, `ShowCompleted`,
  and `ShowRated`, `EpisodeRated`, `ShowRatingRemoved`, `EpisodeRatingRemoved`. **Identity.API** publishes `UserRegistered`, `UserProfileUpdated`, `UserDeleted`, and a daily `UserProfileSnapshot` per user.
- Events are saved in each service's outbox table in the same transaction as the change, then published; a background publisher retries anything left behind.
- Consumers record processed event ids, so redelivered events are ignored.
- **Analytics.Worker** keeps its own copy of the catalog and of our users' ratings, watched episodes and follows from
  these events and recomputes insights hourly (Analytics.API only reads the results). Figures from our users (rating
  averages and histograms, viewers, drop-off, follows) appear only with at least 5 users behind them. Ratings, watches
  and follows made before Analytics existed aren't replayed; they accumulate from then on. On its first start it asks the sync worker to replay the
  catalog (`POST /api/v1/imports/replay`, internal), so shows imported before it existed reach it too.
- **What Analytics shows:**
  - **Show page — tags:**
    - **Drops all at once:** the latest season released in one day, or "drops in parts" for up to 3 batches.
    - **Bingeable:** about 10 episodes a season or fewer, under 50 hours in all, nothing left to air.
    - **Weekend binge:** everything aired in 12 hours or less.
    - **Fan favorite:** our users average 4.3★ or more, from at least 5 ratings, or TVmaze rates it 8.5 or higher.
    - **Limited series, quick episodes** (30 minutes or less) and **long-running** (10 seasons or more).
    - **Prolific creator / prolific producer:** made by someone credited on 10 or more shows on TVmaze. The label depends
      on whether they created this show. The catalog sends who made each show with its show events, and people's career
      totals as `PeopleCareersUpdatedIntegrationEvent`, so Analytics can tag the show. It appears on cards and in the
      search filter, and the show page shows the fuller "made by" block instead.

    Weekly release isn't tagged, since nearly every show has it. Discover has matching bingeable, weekend-binge and
    fan-favorite lists.

    Show cards (search results, home, For you, lists and the rest) also carry up to two tags, for signed-in users.
    The cards on a page ask together, so their tags come from Analytics in one batched request
    (`GET /api/v1/insights/tags?ids=…`).

    Search can filter by tag for signed-in users. The filter is a "kind of show" dropdown, or `tags=bingeable,fan-favorite` on
    `GET /api/v1/shows`, where shows must have every tag listed. The API answers 401 to a tag filter without a valid
    token; the rest of search stays public, and a shared `?tag=` link opened while signed out searches without the tag. Analytics sends tag changes to the catalog after each
    hourly run (`ShowTagsChangedIntegrationEvent`). It also sends every show's tags after it starts and then daily, in
    case an event is lost. The catalog keeps them in `shows.Tags`, so the filter runs inside the search query and
    paging, title matches and similar-meaning matches all respect it.
    Cards in filtered results show the filtered tag first.
  - **Show page — episode patterns:** consistency, from the spread of episode ratings (steady below 0.3, rollercoaster
    from 0.6), where the show peaked and whether it declined after, whether finales beat the rest of their season, and
    each season's best episode.
  - **Discover page** (`/discover`, its own menu item) — discovery lists, overall or by genre, 30 shows each. The
    list and genre are in the address (`/discover?list=bingeable&genre=Drama`), so a list can be shared:
    - hidden gems: rated 7.5+, outside the catalog's most popular 40% on TVmaze, and few of our users follow them;
    - most consistent and biggest rollercoasters, among well-rated shows;
    - best season finales;
    - great endings: well-rated (7.5+) ended shows that stick the landing, most popular first;
    - worth the wait: well-rated shows (7.5+) with a slow start that rate at least 0.4 higher from the episode where
      they get good, most popular first (Person of Interest, Dark, Slow Horses, Severance).
    - worth your time: shows whose worth-it score says worth it (75+), best first.
  - **Show page — prolific creators and producers:** who made the show, featuring the most prolific person.
    - **Prolific** means credited behind the camera on 10 or more shows on TVmaze. Dick Wolf has 57 and Chuck Lorre 19.
    - **What it shows:** their totals, best-known shows, and their other shows in the catalog.
    - **Who's featured:** the most prolific person, plus any other prolific creator. A production company's other
      executive producers aren't listed.
    - **Data:** the sync worker imports creators, developers and executive producers with each show, from
      `/shows/{id}/crew`. That's a separate request, because TVmaze's crew embed can return 502 when the rest works. A
      failed crew call doesn't stop the import; the creatives are filled in within the hour. Every minute it also fetches 30 people's careers from `/people/{id}/crewcredits`, refreshed when TVmaze says the person changed (else every 120 days): every
      creator, and anyone credited on two or more catalog shows. Shows imported before this are backfilled at 30 a minute.
    - **Person pages:** they show the same career line and a "Made" row.
  - **Person page — actor insights:** their shows' average rating, best-rated show, the years their shows aired,
    co-stars they share two or more shows with, and how many of our users follow their shows.
  - **Essential cut** (`/shows/{id}/essential-cut`, linked from long shows' pages): a shorter way through a long
    show, from its episode ratings.
    - **What it keeps:** each season keeps its premiere, finale, best episode and both halves of two-parters.
    - **What it skips:** the season's lowest-rated episodes that sit clearly below its average, so a weak season
      is thinned rather than skipped whole, and an evenly rated one loses little.
    - **Levels:**
      - **Light:** up to 15% of a season, rated a full spread below its average.
      - **Lean:** up to 30%, half a spread below.
      - **Essentials:** up to 50%, a quarter below.
    - **On One Piece** (1,180 rated episodes) it cuts 510 hours to 443, 376 or 324. Without any filler data, it skips
      53%, 70% or 78% of the canonical filler. At "light" a skipped episode is filler 3.6× as often as an average one.
      Breaking Bad loses 10% at "light".
    - **The page:** hours and episodes saved, the biggest runs to skip ("S2007 E35–E44, rated 7.2 against the
      season's 8.6") and a chip per episode.
    - **Elsewhere:** Backlog triage and the catch-up planner use the same cut.
    - **From where you are:** for a show you've started, it shows the next episode the cut keeps and what's left in full and
      in the cut.
    - **Spoiler-safe:** episode titles stay hidden unless you ask for them.
    - **Ratings:** TVmaze's, averaged with our users' once 5 rate an episode.
    - **Which shows:** it needs 20 or more aired episodes, 80% of them rated.
    - **API:** `GET /api/v1/shows/{id}/essential-cut?level=lean` on Analytics.API, signed in, computed on request.
  - **Previously on…** (show page, signed in; "Back after a break" on Up Next): a short rewatch for coming back to
    a show after a break of 4 months or more, when there's more to watch or a new season or episode is scheduled.
    - **What it picks:** only episodes you've watched, so nothing new is given away. Where you left off, that season's
      premiere and the episode before you stopped, then the season's best, last season's finale and best.
    - **Your ratings first:** an episode you rated counts by your stars (×2), others by TVmaze's rating.
    - **Time:** 1, 2 or 4 hours (a chip each). Picks are taken in that order while they fit, with Tonight's plan's
      small overrun; where you left off is always in. Two-parters come together.
    - **Context:** when you last watched and what, and the season premiere it's for ("Season 3 starts in 16 days"), or
      what's still to watch.
    - **Up Next:** followed shows due one, the ones coming back soonest first, each linking to its refresher.
    - **API:** `GET /api/v1/shows/{id}/refresher?minutes=120` (204 when there's nothing to go back to) and
      `GET /api/v1/me/refreshers` on Analytics.API, signed in, computed on request from your own watches.
  - **Catch-up planner** (show page, signed in; "Before the premiere" on Up Next): for a followed show with a new
    season in the next 120 days, what's left to watch first and a week-by-week plan to get there.
    - **What's left:** everything aired after the furthest episode you've watched (all of it for a show you haven't
      started), with its hours.
    - **The pace:** "About 3 episodes (2 h) a week", against your own: what you've watched across all shows over the
      last 8 weeks. Verdicts: comfortable (half your pace or less), doable, tight (up to 1.5×) or behind, with how
      late you'd finish at your pace. Marking old seasons all at once doesn't count as a binge: a day counts for at
      most 4 hours.
    - **Essential cut:** when the cut ("lean") saves 10% or more of the time, it's offered as the other path, and the
      weeks follow it.
    - **The weeks:** split by running time, so long episodes spread out ("This week: S05E11–E16 · 6 h"). Two show;
      the rest open with "All N weeks".
    - **API:** `GET /api/v1/shows/{id}/catch-up?cut=false` (204 when nothing's due or you're caught up) and
      `GET /api/v1/me/catch-up` on Analytics.API, signed in, computed on request.
  - **Is it worth going back?** (show page, signed in; dropped shows on the backlog): for a show you dropped (episodes
    left, nothing watched for 30 days), whether what's left is better than where you stopped.
    - **Compared with where you stopped:** the last 10 rated episodes you watched, not the whole show, since that
      stretch is likely why you stopped.
    - **Verdicts:** "It gets good soon" (a slow start's turn is still ahead: The Office at S02E03, 4 episodes on), "It
      gets better from season 2" or "picks up later this season" (a season's remainder 0.3+ higher: Foundation), "More
      of the same", "It doesn't recover" (0.3+ lower: Dexter after season 4), or "Hard to say" (too few ratings).
    - **Spoiler-free:** the turn ahead is named by its number only.
    - **API:** `GET /api/v1/shows/{id}/comeback` (204 unless you dropped it) on Analytics.API, signed in.
  - **Backlog triage** (`/backlog`, signed in; linked from Up Next): the shows you follow but haven't started,
    ranked by how much they're likely worth your time, plus the ones you dropped.
    - **Worth your time:** TVmaze's rating, ±0.3 for whether its genres are ones you like (from shows you rated 4+ or
      watched 80% of), and how it ends (+0.3 sticks the landing, −0.5 fizzles). Each show lists its reasons.
    - **Verdicts:** Start next (the best 3), Worth it, Long but worth it (40 h or more; the essential cut is offered),
      Ends badly, and Let it go (under 7).
    - **Totals:** the hours on your list, how long it takes at your pace, and what letting go and essential cuts save.
    - **Dropped shows:** each with its "worth going back?" verdict.
    - **The backlog** is followed shows with nothing watched: Analytics doesn't see Catalog's "plan to watch" status.
    - **API:** `GET /api/v1/me/backlog` on Analytics.API, signed in.
  - **Fits your time off** (`/time-off`, signed in; linked from Tonight's plan): finished shows you can watch start to
    end in the time you have: a day, a weekend, a long weekend, a week off, or any number of hours.
    - **Which shows:** ended, not started, rated to at least 7.3 for you, and not ones that fizzle out. A single show
      fills at least a quarter of the time.
    - **A mix:** two or three shows that fill the time better than one, when there are (Firefly and The Haunting of Hill
      House in 20 hours).
    - **API:** `GET /api/v1/me/time-off?hours=20` on Analytics.API, signed in, about 50 ms.
  - **Community** (show and episode pages, signed in):
    - **Flag** a comment or tip: spoiler, abusive, spam, off-topic, or wrong. Three people flagging hides it until a
      moderator looks; two flagging it as a spoiler marks it a spoiler instead. The author still sees a hidden post,
      with why.
    - **From viewers:** tips about a show or an episode ("the first two episodes are slow"), 10-1000 characters, with
      a spoiler box. Others mark them helpful, and the most helpful lead. Behind the `community-insights` flag.
    - **Suggest a correction** (under a show's summary, or an episode's details): the summary, an episode's title,
      air date, runtime or summary, or something else. A moderator accepts it, and it replaces TVmaze's value in the
      catalog on every refresh from then on; "something else" is only recorded. Your suggestions and their status are
      at `/corrections`. Behind the `corrections` flag.
    - **Light moderation:** words in `Moderation:BlockedTerms` are refused; posts with a link are held for review (the
      author sees them meanwhile); each person may post 20 comments, tips and corrections and flag 30 times an hour.
    - **Moderators** (admins, and accounts with the Keycloak role `tvtracker-moderator`) get Settings → Admin → Moderation
      (`/moderation`): flagged and held posts (restore or remove), suggested corrections (accept, with an edit if
      needed, or reject), recently accepted ones (revert), and a log.
    - **API** (Catalog.API): `POST /api/v1/comments/{id}/flag`, `POST /api/v1/community-insights/{id}/flag`,
      `GET`/`POST /api/v1/shows/{id}/community-insights[?episodeId=]`, `PUT`/`DELETE /api/v1/community-insights/{id}/helpful`,
      `POST /api/v1/corrections`, `GET /api/v1/me/corrections`, and `/api/v1/moderation/...`. Included in the data
      export and deleted with the account.
  - **Spoiler shield** (Settings): hides titles and summaries of episodes you haven't watched, on the show page (its
    episodes, next and latest, top episodes, season bests, when it gets good), the episode page, Up Next and the
    calendar. A hidden title shows when you select it. It's a setting of the device or browser, not the account.
  - **Theme** (Settings): light, dark, or the device's, per device or browser.
  - **Where do I know them from?** (show pages' cast, signed in): under each actor you've seen before, the shows you
    saw them in and who they played ("You know them from Breaking Bad as Saul Goodman"). "N you know" filters the cast
    to them.
    - **Seen:** a show with a watched episode, or rated. Followed alone doesn't count.
    - **Spoilers:** casts are today's regulars, with no seasons, so an actor in a show you're partway through may only
      arrive after where you are. Those lines say how far you are ("26 of 62 seen"), and with the spoiler shield on
      they read "a show you're partway through" until selected.
    - **Main casts only:** TVmaze doesn't list guest roles, so a guest spot isn't found.
    - **API:** `GET /api/v1/shows/{id}/known-faces` on Analytics.API, computed on request from your own data.
  - **Season verdict** (show pages, Insights, and the inbox of the show's followers): how a season that just ended did.
    - **What it says:** the season's TVmaze rating against the show's other seasons ("its best season yet", "one of its
      better seasons", "as good as the others", "one of its weaker", "its weakest yet", "first season", or just its
      rating when its earlier seasons have too few ratings to compare), whether
      the finale was a high point or a let-down, and how many viewers here who started the season have finished it
      (with 5 or more who started).
    - **When:** from 3 days after the finale (ratings come in) until 45 days after. A season counts as over when the show
      has ended, a later season is listed or announced, or the whole season dropped at once; otherwise once it's been
      quiet for twice its usual gap between episodes (14 days for a weekly show).
    - **Where:** the first highlight on the show page; "Seasons that just ended" on Insights; and once, as a
      notification to the show's followers, with its own switch in Settings → Notifications ("How a season did, once
      it ends"; it started as your "new seasons" setting).
    - **API:** the show document's `seasonVerdict`, and `GET /api/v1/insights/season-verdicts?limit=` (Analytics.API).
      Behind the `season-verdict` flag, which also stops the notifications (checked for each follower, so a flag
      aimed at some people holds them back from the others only).
  - **Holiday episodes** (`/holidays`; on Home within 3 weeks of a holiday, and linked from Insights): Halloween,
    Thanksgiving, Christmas and the holidays, New Year's Eve and Valentine's Day.
    - **From your shows** (signed in): every holiday episode of the shows you follow, placed against how far you are:
      up next, skipped (behind where you are), watched, not started, or ahead of you. Comedies, animated, reality and
      game shows are marked "stands alone, usually"; ahead in anything else is "ahead of you in the story". Ones you
      can watch now come first. Titles you haven't watched follow the spoiler shield.
    - **Best known:** the most popular shows' holiday episodes, two per show. **Made for the season:** shows named after
      the holiday (Halloween Wars), whose every episode would match.
    - **How they're found:** the holiday's words (Halloween, trick or treat, Treehouse of Horror, Thanksgiving, Christmas,
      Hanukkah, Festivus, Valentine, …) in an episode's title, or in its summary if it aired around the holiday. Out of
      season a summary mostly mentions one in passing. Daily shows (more than 60 episodes in a season) are left out.
    - **API** (Catalog.API, public): `GET /api/v1/holidays`, `GET /api/v1/holidays/{key}` (best known), and
      `POST /api/v1/holidays/{key}/shows` with `{ "showIds": [...] }` (all of those shows' episodes; a POST, since a
      follow list doesn't fit in a URL).
  - **Character trail** (`/people/{personId}/characters/{showId}`, from a show page's cast, where a character name
    reads "Karen Page · 4 shows"): every show where the same actor plays the same character, in the order they first
    aired.
    - **Matching:** Universes' name rules ("Dr. Frasier W. Crane" is "Dr. Frasier Crane"), over the catalog's casts and
      the actor's TVmaze credits, so Cheers is on Frasier's trail though it isn't in the catalog (it links to search,
      which imports it). Roles as themselves have no trail.
    - **Signed in:** your progress in each show you follow, and "Add all to your watchlist" for the rest.
    - **Limits:** TVmaze lists main casts only, so guest appearances are missing, and a character who joins in a
      later season counts for the whole show. Same actor only: a recast character isn't followed.
    - **API:** `GET /api/v1/people/{personId}/characters/{showId}` on Catalog.API (public); show detail's cast has
      `trailShows`. Behind the `character-trail` flag.
  - **Taste twins** (`/taste-twins`, linked from For you; `taste-twins` flag): people here whose show ratings track
    yours, and what they loved that you haven't rated, followed or watched.
    - **Twins:** agreement is 1 − the average star difference / 4 on shows you've both rated (3 or more), weighted
      towards bigger overlaps; the best 25 with 75% or more agreement count. You need 5 ratings.
    - **Anonymous:** nobody is named; nothing shows with fewer than 5 twins, and a pick or a shared favourite needs 5 twins behind it.
    - **The page:** how many twins and how closely you agree, the shows you agree on, and their picks ("Loved by 13 of
      your twins · ★ 4.7").
    - **API:** `GET /api/v1/me/taste-twins` on Analytics.API, signed in.
  - **Network report cards** (`/networks`, linked from Discover; `network-reports` flag): for every network or streamer
    with 5 or more shows here, how its shows rate, how its ended shows land (sticks the landing, fizzles), the share of
    seasons that come back, the typical wait between seasons, how often it drops whole seasons at once, and its best
    shows and great endings. Each figure is set against the whole catalog (green when clearly better, red when clearly
    worse), and the cards sort by any of them.
    - **From the provider's data,** recomputed hourly, so nothing about our users is in it.
    - **Logos and prices** (`your-services` flag): each card shows the logo of the service the network's shows are on
      and its estimated price ("On Paramount+ · from $8.99 a month · free over the air in the US"), and "You have it"
      for services you've picked. Prices are the cheapest US plan, checked by hand (October 2026, from
      [Stream-Wiser](https://stream-wiser.com/prices)); MGM+ and discovery+ are shown without one, since it couldn't
      be confirmed. Directory: `NetworkServices` in IntegrationEvents.
    - **API:** `GET /api/v1/insights/networks` on Analytics.API, signed in (`baseline` is the whole catalog).
  - **Your services** (`/services`, from the report cards; Pro and Family; `your-services` flag): pick the streaming
    services you pay for.
    - **The report:** your monthly total, and per service the hours you watched on it in the last 30 days, its cost per
      hour, the shows behind them, and the shows you follow with episodes on it in the next 30 days.
    - **Verdicts:** good value (up to $2 an hour, a rental's price), pricey (more), quiet (nothing watched, but your
      shows are coming) and could pause (nothing watched, nothing coming). Free and unpriced services are listed without a
      verdict on cost.
    - **Not on your services:** services you haven't picked that have your followed shows coming.
    - **Bulk marks** (8+ of a show's episodes at once) aren't counted as watching, as in Year in TV.
    - **API** (Analytics.API): `GET /api/v1/networks/services` (directory, prices and logos), `GET`/`PUT
      /api/v1/me/services`, `GET /api/v1/me/services/report`. Free gets 403 `plan-limit` on saving and the report.
  - **Year in TV** (`/year`, linked from Stats; `year-in-tv` flag): your year of viewing, any year you watched in.
    - **What's in it:** hours, episodes, shows (and how many were new to you), days with TV and your longest run of
      days, your busiest month and biggest day, most watched shows, time by genre, the network you watched most,
      the best rated episode you watched, and what you finished, caught up on and left behind.
    - **Taste shift:** how the DNA of what you watched moved since the year before ("more short episodes").
    - **Called it:** a show rated 7.5+ that you followed before at least half of its followers here (with 5 or more).
    - **Bulk marks:** 8 or more of a show's episodes marked at once ("watched up to S05E10") aren't counted, since when
      you watched them isn't known; the page says how many were left out.
    - **API:** `GET /api/v1/me/year?year=&tz=` on Analytics.API, signed in.
  - **Favourite character** (episode pages; `character-voting` flag): once you've watched an episode, vote for the cast
    member who stood out in it. One vote per episode: pick someone else to change it, or yours again to take it back.
    - **Hidden until watched:** no counts before you've watched the episode, since who stood out gives it away.
    - **Fan favourites:** a show's page lists the five cast members with the most votes across its episodes.
    - **Only the show's cast:** a vote names someone in the cast the catalog has for the episode's show.
    - **What is kept:** your pick per episode, as the catalog's id for the cast member. It is in your data export and
      goes when your account does.
  - **Episode duels** (`/shows/{id}/duels`, linked from show pages; `episode-duels` flag): rank a show's episodes you've
    watched by picking the better of two, or skipping a pair you can't call. Your ranking builds as you go, with each
    episode's wins and losses; "Start over" forgets them.
    - **Pairs:** the episode in the fewest duels against one close to it in your ranking that it hasn't met, since
      close calls are what the ranking still needs to learn.
    - **Ranking:** a Bradley-Terry model of your answers, so the order doesn't depend on when you answered, and one
      lucky win doesn't put an episode on top.
    - **Only watched episodes;** unwatching one takes it out of the ranking.
    - **API** (Catalog.API, signed in): `GET`, `POST {winnerId, loserId}` and `DELETE` on `/api/v1/shows/{id}/duels`.
  - **Waiting room** (`/waiting`, linked from Up Next; `waiting-room` flag): running shows you're caught up on, soonest
    back first: the next episode or season premiere when it's dated, else the forecast from the show's own past waits
    (with "overdue" past its range), with how often comparable shows came back as a weak signal.
    - **API:** `GET /api/v1/me/waiting` on Analytics.API, signed in.
  - **While you wait** (`/while-you-wait`, linked from Up Next and the waiting room; `while-you-wait` flag, Pro and
    Family): for each show you're caught up on that's back between a week and six months from now (dated, or a
    forecast's likely month), up to three finished shows you haven't started that you can watch from start to end before
    it returns, at your own pace over the last 8 weeks (5 hours a week assumed when you've watched nothing lately). Picks
    are chosen for how alike they are to the show you're waiting for, by genres and show DNA, then by how much they're
    worth your time; each says when you'd finish and how many days you'd have to spare, and a show picked for one wait
    isn't offered for the next. Shows that fizzle out at the end aren't picked, and a pick that isn't like the show ("a
    change of pace") has to be worth 7.5 or more.
    - **API:** `GET /api/v1/me/while-you-wait` on Analytics.API, signed in.
  - **Reunion radar** (`/reunions`, linked from For you): shows where two or more actors from shows you love work
    together again.
    - **Shows you love:** rated 4 or 5 stars, or followed or watched and not rated lower.
    - **Where it looks:** every show on TVmaze the actors are in the main cast of, not just the catalog. A show outside
      the catalog links to search, which imports it.
    - **Ranking:** favourites count more (5 stars over 4 over unrated), and so do bigger roles in them (the leads over
      the rest of the billing). "New and coming soon" lists shows premiering soon or in the last year.
    - **Not reunions:** spin-offs and revivals (any of them playing the same character: those are Universes),
      shows you already follow, rated or watched, and roles as themselves.
    - **Data:** the sync worker fetches each catalog actor's roles from `/people/{id}/castcredits?embed=show`, 30
      people a minute, leads of popular shows first, refreshed when TVmaze says they changed (else every 120 days). Until
      everyone is fetched, the page says how
      many of your shows' actors are still to come.
    - **API:** `GET /api/v1/me/reunions` on Analytics.API, signed in, computed on request from your own data.
  - **Does it stick the landing?** (ended shows' pages, signed in; spoiler-free): the finale and final season against
    the rest of the show, from TVmaze's ratings, without naming the finale.
    - **Verdicts:** "Sticks the landing" (The Americans, Succession, Better Call Saul), "Great finale, weaker last
      season" (The Office), "The finale lets it down" (Seinfeld), "Fizzles out" (Game of Thrones, Dexter, How I Met Your
      Mother), "Weaker last season" (a finale in line, at the end of a weak season), and "Ends as it ran" (Breaking
      Bad, Friends).
    - **How:** the finale (the last regular episode to air) 0.3+ above or below the median episode is strong or
      weak; the final season 0.3+ below the median season is weak, even with two seasons; its rank ("2nd best of 6")
      needs three. Ties read as ties ("ties for its best"). A show whose final season has too few rated episodes to
      check gets no verdict: 232 of 289 ended shows get one.
    - **Great endings:** a Discover list of well-rated (7.5+) ended shows that stick the landing, most popular first.
  - **Is it worth it?** (show pages, signed in; `worth-it` flag): a 0-100 score for whether the hours pay off, with
    every part behind it, and the first of the page's highlights.
    - **How:** TVmaze's rating, moved by what the other insights found:
      - a slow start: −0.15, or −0.3 when it gets good 10 h or more in; good from the first episode +0.1;
      - a decline: −0.6 × the share of the running time from the season it sets in;
      - the ending: sticks or great finale +0.3, weaker last season −0.1, finale lets down −0.3, fizzles −0.5;
      - the spread of episode ratings: a rollercoaster −0.15, steady +0.1.
    - **Score:** 6.0 on that scale is 0 and 9.0 is 100, so a typical show scores 50. The verdicts are worth it (75+),
      mostly worth it (50+), mixed (30+) and hard to recommend.
    - **Examples:** Breaking Bad 100, Better Call Saul 97, The Wire 88, Game of Thrones 66, Dexter 56, Severance 52,
      How I Met Your Mother 22. A running show's ending isn't in it yet, and the panel says so.
    - **Who gets one:** shows with a TVmaze rating and 5 or more rated episodes (595 of 846).
    - **Worth your time:** a Discover list of the shows rated worth it, best scores first, most popular among equals.
  - **Spoiler watch** (`/spoilers`, signed in; linked from Up Next; `spoiler-watch` flag): your followed and started
    shows with episodes from the last two weeks you haven't seen, riskiest first: high, some or low risk, which
    episode makes it so (a finale, a premiere, or just the latest; numbers only, never a title), how many episodes
    it takes to be safe, and roughly when the risk calms down if nothing more airs.
    - **The score:** each unseen episode counts 1 (a finale 2, a premiere 1.5), fading by e^(−days/5), all times
      the show's popularity (0-1). High from 1.0, some from 0.4; under 0.1 a show isn't listed.
    - **API:** `GET /api/v1/me/spoiler-watch` on Analytics.API.
  - **Your TV clock** (`/tv-clock`, signed in; linked from Insights; `tv-clock` flag): when you watch, from your last
    year of watches in your own time zone. A weekday-by-hour heatmap with your peak hour; what kind of viewer that makes
    you (night owl, early bird, lunch-break viewer, prime-timer, weekend binger, weeknight regular), each with the share
    behind it; your sittings (episodes in a row, how often they're binges of three or more, and your longest); and when
    you watch each of your top shows. Bulk marks (eight or more at once) are left out and counted.
    - **API:** `GET /api/v1/me/tv-clock?tz=…` on Analytics.API.
  - **It's complicated** (`/its-complicated`, signed in; pinned on Insights; `its-complicated` flag, every plan): your
    relationship status with each show you follow or started, and your own with TV ("It's complicated: 1 situationship,
    2 ghosted, against 1 going well"). The first that fits:
    - **Soft launch:** followed, nothing watched.
    - **Toxic:** rated 2 stars or fewer, with 8 or more episodes and half the show watched.
    - **Committed** (caught up on a running show), **the one that got away** (finished, five stars, ended) and **exes
      on good terms** (finished).
    - **Love-bombed:** 6 or more episodes in the first 3 days, most of all you ever watched, then nothing for 30 days.
    - **Ghosted:** episodes left and nothing for 60 days.
    - **Situationship:** watched in 3 or more spells (two quiet weeks start a new one) over 60 days or more, unfinished.
    - **Talking stage** (3 episodes or fewer, the last within 30 days), **going steady** (watched in the last 14
      days), else **on a break**.
    - **Your status:** it's complicated (more messy shows than ones going well), in an open relationship (two or more
      going well), in a relationship (one), single but talking, or single. It needs 3 shows.
    - **Also:** the share of started shows you ghosted or love-bombed (from 5 started), and your longest relationship.
    - **Bulk marks** (8 or more at once) count as progress but never as a love-bombing or a spell. No episode is named.
    - **API:** `GET /api/v1/me/relationships` on Analytics.API.
  - **Your TV life** (`/tv-life`, signed in; linked from Insights; `tv-life` flag): type the year you were born and get
    every year of your life down a timeline, your age as the marker: the catalog's biggest premieres and finales that
    year (the ones you've watched in bold), and your own year where you watched anything (hours, shows started and
    finished, the show you watched most). On top: how many of your shows are older than you, the oldest, the show that
    premiered the year you were born, and your biggest year. Your birth year stays on the device; nothing is stored.
    - **API:** `GET /api/v1/me/tv-life?born=1985&tz=…` on Analytics.API.
  - **TV time machine** (`/time-machine`, signed in; a teaser on Home and a link on Insights): a week of TV history.
    - **This week in TV history** (the default): what premiered and what ended this week in past years, and the
      best-rated episode of each year that week. Home shows four of the best-known milestones ("Once Upon a Time
      premiered 15 years ago").
    - **Travel to a date** (a birthday, say; the date is in the address): that week's premieres, finales, best
      episodes, and the shows on air then with their season. The week of 22 September 1994: Friends and ER premiered;
      Seinfeld, Frasier and The X-Files were on.
    - **Marks** the episodes you've watched. Episodes rated 1.5+ above their show are left out of the best ones (a
      few fans' 10s on thinly rated shows).
    - **Your calendar:** weeks and dates are in your profile's time zone.
    - **API:** `GET /api/v1/insights/time-machine[?date=yyyy-MM-dd][&tz=IANA id]` on Analytics.API, computed on request
      and cached for the day.
  - **Creator fingerprint** (person pages, signed in): a creator's style, from the DNA of the shows they created or
    developed (two or more with DNA; 110 people in the development catalog).
    - **Signature:** distinctive traits most of their shows share. Mike Flanagan: "Drops all at once · 3 of 3, A short
      watch · 3 of 3"; Dick Wolf: "Long seasons, A long commitment, Back every year"; Vince Gilligan: "Acclaimed, Peaks
      late". Creators with no shared trait say so ("No single style"), and every fingerprint lists its range: the
      traits where their shows sit at opposite ends.
    - **Made the X way:** other people's shows with the same fingerprint (DNA similarity 0.85+, sharing the signature):
      Mike Flanagan → 3 Body Problem, Time; Chuck Lorre → The Goldbergs, Superstore.
    - **Creators with a similar style:** Mike Flanagan → Guy Ritchie, Neil Gaiman; Dick Wolf → Julie Plec, Bruno Heller.
    - **API:** `GET /api/v1/people/{id}/fingerprint` on Analytics.API (404 for anyone without one).
  - **When it gets good** (show pages, signed in): the episode where a slow-starting show turns, how long it takes to
    get there, and how much better it rates from there. Severance: "Gets good at S01E06 “Hide and Seek”, 4 h in (5
    episodes). The episodes before it average 7.2 on TVmaze; from there, 7.8." Shows that don't need warming up say
    "Good from the first episode".
    - **How:** TVmaze's episode ratings over the opening run (the first 40 rated episodes). A slow start opens 0.3+
      below that run's median; it turns at the first episode where the next three reach the median and the next ten
      hold it, within the first 25 episodes, and only when that's 0.3+ better than before.
    - **Checked:** The Office turns at S02E03, Succession at S02E01, The Wire at S01E07, Community and The Good Place
      at S01E07. 102 of 625 shows have a turn and 206 are good from the start; the rest say nothing.
    - **Personal:** "Will you finish it?" says "Hang on: it gets good in 2 episodes (1 h 29 min), at S01E06 …" when
      you've not reached the turn. If our viewers most often stop before the turn, the show page says so.
  - **Show DNA** (show pages, signed in): how a show is made and how it plays out, as 12 traits on a scale between two
    plain ends. Examples: "Short episodes" ↔ "Hour-long episodes", "Weekly episodes" ↔ "Drops all at once",
    "Rollercoaster" ↔ "Steady", "Fades over time" ↔ "Gets better", "Quiet finales" ↔ "Big finales".
    - **Tags:** the page tags the traits that set the show apart from a typical one. Most shows are hour-long, weekly and
      recent, so those don't count. Breaking Bad is "Acclaimed, Peaks late".
    - **Where it comes from:** episode runtimes, season sizes and air dates, TVmaze's show and episode ratings, and
      our users' completion rate once 5 or more have watched.
    - **Recommendations:**
      - Similar shows and For you blend DNA into their ranking. DNA reorders shows about similar things, and never makes
        a show about something else similar.
      - A different kind of show (reality against scripted) or language counts for much less.
      - In For you, a show's standing (TVmaze's rating, and how popular it is) decides up to a fifth of its score, so of
        two shows as much to your taste the well-liked one comes first. A show nobody has rated counts as little known.
      - A change to these rules reaches everyone's stored list when `ForYou.RulesVersion` goes up with it: the worker
        works out again, as it starts, the lists that an older version made.
      - The reason names the shared distinctive traits: "Same DNA: short episodes, long seasons", or "Same DNA as Severance:
        long waits between seasons, big finales".
    - **DNA twins** (show pages, public): "Made like this, about something else". Shows of the same kind whose DNA is
      close (0.85 or more) and that share at least two distinctive traits, but share few genres, no nanogenre, and
      aren't on each other's similar-shows lists. Each says what they share and what it's about instead: Ted Lasso →
      Silo ("Peaks early, long waits between seasons · but science-fiction and mystery"); The Office → Scrubs; Stranger
      Things → MINDHUNTER. `GET /api/v1/shows/{id}/dna-twins` on Analytics.API.
  - **Nanogenres** (chips on show pages, `/nanogenres`, a search filter; public): fine-grained genres found in the
    catalog itself, with no list written down. Ted Lasso is a "Sports comedy"; Wednesday both a "Supernatural comedy"
    and a "Mystery comedy"; The Simpsons an "Animated family comedy".
    - **Clusters:** the sync worker clusters shows by their text embeddings (what they're about) and their genres and
      type (what kind of show), 60% the latter. Groups are kept from 3 shows; ones over 30 are split again.
    - **More than one per show:** a show also joins any group it's as close to as that group's typical member.
    - **Names:** from the specific genres most of a group shares ("Medical drama", "Cooking reality"). A group with
      nothing specific in common is dropped rather than given a vague name. That's why pure comedies like The Office
      have none.
    - **Small genre pairings:** an uncommon pairing shared by 2 to 15 shows counts too ("Sports comedy": Ted Lasso and
      The League).
    - **Refresh:** every 6 hours. On the development catalog: 50 nanogenres, 393 of 625 shows in at least one.
    - **Recommendations:** shared nanogenres count towards similarity, and give the plainest reason: "Also a sports
      comedy", or "Another sports comedy, like Ted Lasso".
    - **API:** `GET /api/v1/nanogenres`, `GET /api/v1/nanogenres/{slug}`, and `nanogenre=` on search (Catalog.API).
  - **What's next** (show pages, signed in): forecasts for running shows, each with how sure it is.
    - **Comes back?** For a show between seasons with nothing announced: the share of comparable seasons (same
      rating band, point in the run and era) that got another one, against the catalog's overall 92%. It's labelled
      a weak signal, because the catalog is mostly popular shows, which usually return.
    - **When:** the next season's likely start, from the median of the show's last three waits between seasons, with
      an 80% range. Past the range, it says the show is overdue.
    - **How it'll rate:** 0.7 × the latest season's rating + 0.3 × the show's average, with an 80% range that's wider for
      shows whose seasons vary more.
    - **Backtested every run:** each model replays the catalog's history (what it would have said after every past
      season) and keeps the misses as its range. On the development catalog, ratings are off by 0.33 on average
      (1,440 seasons) and start dates by 22 days at the median (2,291 waits).
  - **Call it** (`/calls`, linked from Insights, and a card on show pages; `call-it` flag): predict what a running show's
    next season will rate on TVmaze, before it premieres, and see whether you beat the forecast above.
    - **Making a call:** a slider from 5 to 10 on the show page; change or take it back until the season's first episode
      airs, when it locks.
    - **No peeking:** the card shows the model's forecast and everyone's average call (from 5 callers) only after
      you've called. The forecast also sits in "What's next" on the same page; the card doesn't hide that.
    - **Scored** once the season is over (the season verdict calls it, a later season airs, or the show ends): the
      season's average episode rating, how far off you were, and whether you or the model came closer.
    - **Your record** (`/calls`): calls scored, your average miss against the model's, calls won against it, and your
      followed shows' next seasons to call, soonest premiere first.
    - **API:** `GET`/`PUT`/`DELETE /api/v1/shows/{id}/call` and `GET /api/v1/me/calls` on Analytics.API (signed in).
  - **Will you finish it?** (show pages, and "Will you finish them?" on Stats): for shows you're part-way through,
    from your own watches. It shows facts, not a probability: there isn't enough history per person for an honest one.
    - **Pace:** your pace over the last four weeks, and when it gets you to the end of what's aired.
    - **Status:** on track (watched in the last 14 days), slowing, or stalled (nothing for 30 days).
    - **Your record:** "You finished 2 of the 3 other shows you got this far into", from 3 comparable shows.
    - **Drop-off:** the episode many of our viewers stop at, when it's still ahead of you (from 5 viewers).
    - **API:** `GET /api/v1/me/finish-outlook` and `GET /api/v1/shows/{id}/finish-outlook` on Analytics.API.
  - **Stats page — your taste:** computed on request from your own data only. Months follow your profile's time zone,
    and "finished" counts regular episodes (a special never keeps a show from being finished).
    - How your ratings compare with TVmaze's (stars doubled to its 0-10).
    - The genres you rate highest.
    - Time watched over the last 12 months.
    - Shows you're caught up on, watching, or dropped (nothing watched for 30 days).

  Watched events carry the time the user watched, so episodes the mobile app marks while offline count in the right month.
- **Social.API** builds the feed from Catalog.API's events about members (watched, finished, followed a show, rated a show),
  keeps show titles and episode numbers from the catalog (asking the sync worker for a replay on its first start, like
  Analytics), and names from Identity's events and daily snapshots.
  - **Following people:** one way, no approval. Search by name at `/feed/people`; each person has a page at `/users/{id}`.
  - **The feed** (`/feed`, in the menu): what the people you follow watched, finished, started following and rated,
    newest first. Episodes of one show watched within 6 hours are one item ("S02E01–S02E04 · 4 episodes"). Episode
    titles are never shown: a follower may not have seen them.
  - **Taken back:** unwatching, unfollowing a show or removing a rating takes it out of the feed. A follow that comes
    with a watch of the same show (watching follows it) is shown as the watch only.
  - **Privacy:** Settings → Social.
    - **Share what I watch…** (on by default): turned off, nobody sees any of your activity, including what's already
      in their feed; your page says you don't share.
    - **Private profile:** people ask to follow you, and only those you approve see your activity, lists and followers;
      others see just your name. Requests are under Feed → People. Making the profile public approves every request.
    - **Block** (on a person's page): neither of you sees the other anywhere (search, pages, feed, lists, show pages),
      and any follows between you end. Unblock under Feed → People.
  - **People you follow, on a show page:** who follows, watches or rated it, and how far they are ("Up to S03E04 · 28
    of 62", "Finished", ★★★★☆), furthest along first.
  - **Watching together** (on a person's page): shows you both follow or have started, both your progress, and who's
    ahead. Shows you're both part-way through come first.
  - **Shared lists:** tick "Share on your profile" on one of your lists. It appears on your page, at
    `/users/{id}/lists/{listId}`, for whoever can see your profile; changes show straight away, and unticking takes it
    back.
  - **History is included** for the show page and watching together: they use your whole watch history (Catalog.API's
    daily snapshots fill Social's copy), while the feed starts from when Social was added.
  - **Groups and picking together** (behind `watch-groups`): a group is up to 10 people who choose the next show to
    start. Start one at `/groups` (linked from the feed, the people page and a friend's profile).
    - **Joining is by invite link** (`/invite/{code}`), good for a week: a group's link for as many people as the
      group has room for, a friend's link for one person. Accepting makes the two
      of you follow each other; a group's link also adds them to the group. Without a group it is just a way to become
      friends: "Invite a friend" on the people page makes such a link.
    - **A pick round:** each member suggests up to 3 shows and votes yes, maybe or no on every one. Shows on several
      members' lists that none of them has started are offered as ideas (only from members who share their activity).
    - **It ends** when everyone has suggested a show and voted on everything, at its closing time if one was set, or
      when a member closes it. Votes alone don't end it, so nobody's vote closes the round before they have
      suggested anything; a member with nothing to suggest says so ("I've nothing to suggest",
      `POST /api/v1/rounds/{id}/pass`), and a member who leaves isn't waited for.
    - **A closing time is kept** whether or not anyone is looking: Social.API closes due rounds once a minute, and
      at once when someone opens the group or the round.
    - **The pick is sent as the round closes**, so it is on members' lists and in their inboxes within a moment.
    - **Blocks:** nobody joins a group with someone in it they have blocked or been blocked by, and blocking someone
      takes them out of the groups you made and takes you out of the other groups you share with them.
    - **Asking for an invite link again** gives the same link while it has more than half its week left. Yes counts 2 and maybe 1; ties go to fewer noes, then more lists, then the earlier suggestion. A round where
      nothing got a yes or a maybe has no pick.
    - **A closing time** is chosen when the round starts: none, a day, 3 days or a week.
    - A show the group picked before isn't offered as an idea again, and its place on members' lists doesn't count
      for it in a tie.
    - **The pick goes on members' lists** as a show they plan to watch (Catalog.API hears
      `GroupPickDecidedIntegrationEvent`), except for a member who voted no on it or already follows it. Each member
      also gets an inbox notification, and one who voted no can still add it from the group's page.
    - **Adding a friend without a link:** "Pick a show with …" on the profile of someone you follow and who follows
      you opens `/groups?with={id}`, where you start a group with them or add them to one of yours
      (`POST /api/v1/groups/{id}/members`). They get an inbox notification and can leave.
    - **When a round starts** the other members get an inbox notification.
    - Members are equal: anyone can invite, start or close a round, and leave. A group nobody is left in is removed.
    - **API:** `POST /api/v1/invites`, `GET /api/v1/invites/{code}`, `POST /api/v1/invites/{code}/accept`,
      `GET|POST /api/v1/groups`, `GET /api/v1/groups/{id}`, `DELETE /api/v1/groups/{id}/members/me`,
      `POST /api/v1/groups/{id}/rounds` (`closesInDays`, 1 to 30, counted by the service), `GET /api/v1/rounds/{id}`, `POST /api/v1/rounds/{id}/suggestions`,
      `PUT /api/v1/rounds/{id}/votes`, `POST /api/v1/rounds/{id}/pass`, `POST /api/v1/rounds/{id}/close` on Social.API.
  - **Plot twist** (behind `plot-twist`): a group bets on what
    happens in a finale.
    - **A league** is a group's, one an episode. Any member starts it from the group's page: they choose a season
      finale airing in the next 30 days of a show the members follow (only members who share their activity count,
      and their own), and write 1 to 10 questions.
    - **A question** is yes or no (10 points), pick one of 2 to 10 options (15) or a number (15, and 8 for one off).
      Ten templates start a league quickly; none names a show or anything that happens.
    - **Players:** a member plays by joining ("Play"); nobody has to. Only players are shown the questions, since a
      question can itself give away what happened earlier in the show. Whoever opens a league plays it.
    - **Open:** players answer and change their answers, and see nobody else's. Any player can add, remove or
      reorder questions, but not change or remove one somebody has answered.
    - **It locks when the episode first airs**, read from the episode each time, so an air date that moves takes the
      lock with it. From then nobody's answers change, and everyone's are shown side by side.
    - **Settling:** a player whose own watch history has the episode says what each answer was; the others who have
      watched say the same or something else, and can change what they said until it is final. It is final at once
      when at least two say the same and they are more than half of the players who have watched; otherwise 24 hours
      after the first say, with the answer most gave. A tie leaves the question without an answer, and nobody scores
      on it. Social.API looks for answers that have waited their day once a minute.
    - **Results are each player's to unlock:** what was said, the answers and the scores are shown only to a player
      who has marked the episode watched. "Show me anyway" shows them after a warning, but doesn't let them settle.
    - **Scores:** a league has one scoreboard, the points of each player over its settled questions.
    - **Episode titles are never shown**: a finale's title can give its story away. A league is named by show and
      episode number.
    - **Inbox notifications**, each once and none saying anything of the story, anyone's answers or who won: the
      other members when a league opens; 24 hours before the lock, the members who haven't answered every question
      (not for a league opened inside that day); the players when every answer is final. Social.API publishes
      `PlotTwistNewsIntegrationEvent` and its own alert handlers file it; inbox only, as a group's pick is.
    - Leaving the group, or deleting the account, takes a player's answers and what they said happened with them.
    - An air time that moves moves the lock, and an older schedule arriving late doesn't move it back.
    - The rules are `PredictionRules` in Social.API (`Predictions/`), with no database or HTTP code.
    - **API:** `GET|POST /api/v1/groups/{id}/leagues`, `GET /api/v1/groups/{id}/league-offers`,
      `GET /api/v1/leagues/{id}` (`?spoilers=true` for results without having watched),
      `PUT /api/v1/leagues/{id}/questions`, `POST /api/v1/leagues/{id}/players`,
      `PUT /api/v1/leagues/{id}/predictions`, `PUT /api/v1/questions/{id}/answer-vote` on Social.API.
  - **Data:** included in the data export and deleted with the account. Behind the `social` flag.
  - **API:** `GET /api/v1/feed?before=…`, `GET /api/v1/people?q=…`, `GET /api/v1/people/{id}`,
    `POST|DELETE /api/v1/people/{id}/follow`, `GET /api/v1/people/{id}/followers|following`, `GET /api/v1/me/social`,
    `PUT /api/v1/me/social/settings` (`shareActivity`, `private`), `GET /api/v1/me/follow-requests`,
    `POST /api/v1/me/follow-requests/{id}/approve`, `DELETE /api/v1/me/follow-requests/{id}`,
    `POST|DELETE /api/v1/people/{id}/block`, `GET /api/v1/me/blocks`, `GET /api/v1/people/{id}/lists/{listId}`,
    `GET /api/v1/shows/{id}/friends`, `GET /api/v1/people/{id}/together` on Social.API (port 5111), all signed in.
- The sync worker starts only after the consuming services report healthy, which includes "queue bound and consuming", so no early events are lost.

## Database schema

Catalog, Analytics, Financials, Identity, Notifications and Social use EF Core migrations
(`Catalog.Data/Migrations`, `Analytics.Data/Migrations`, `Financials.Data/Migrations`, `Identity.Data/Migrations`, `Notifications.Data/Migrations`,
`Social.Data/Migrations`); each service's API applies its own at startup. Identity's and Notifications'
first migrations (`InitialCreate`) are their `EnsureCreated` schemas, so a database made before they moved to migrations is
marked as having it and upgraded in place.

Every service with a database keeps its model, `DbContext`, design-time factory and migrations in its own `X.Data`
project beside `X.API` (`src/Services/X/X.Data`, namespace `X.Data`); the API references it and applies the
migrations. Only a service's own API and workers reference its Data project.

After changing a model, add a migration (the `dotnet-ef` version is pinned in `dotnet-tools.json`):

```bash
dotnet tool restore
dotnet ef migrations add <Name> --project src/Services/Catalog/Catalog.Data --output-dir Migrations
# or, for Analytics:
dotnet ef migrations add <Name> --project src/Services/Analytics/Analytics.Data --output-dir Migrations
# or, for Financials:
dotnet ef migrations add <Name> --project src/Services/Financials/Financials.Data --output-dir Migrations
# or, for Identity:
dotnet ef migrations add <Name> --project src/Services/Identity/Identity.Data --output-dir Migrations
# or, for Notifications:
dotnet ef migrations add <Name> --project src/Services/Notifications/Notifications.Data --output-dir Migrations
# or, for Social:
dotnet ef migrations add <Name> --project src/Services/Social/Social.Data --output-dir Migrations
```

**Upgrading a local database created before migrations:** Catalog.API stops with a message saying the database
can't be upgraded in place. Stop the AppHost, delete the Postgres data volume (`docker volume ls | grep postgres`,
then `docker volume rm <name>`) and start it again; every database is recreated and the catalog re-imported.
Keycloak users are kept, since Keycloak has its own volume.

## Configuration still to do

| Feature | What to set | Where |
| --- | --- | --- |
| Mobile push (Android) | An Azure Notification Hubs hub with the Firebase project's key, and the Firebase project's four values in the app's build (Releasing the Android app) | Social.API user secrets `NotificationHubs:ConnectionString`, or `PUSH_HUB_CONNECTION_STRING` in a deployment; `-p:TvTrackerFirebase...` for the app |
| Email | Azure Communication Services connection string and sender | Social.API user secrets `Email:ConnectionString`, `Email:SenderAddress` |
| Google sign-in | Google Cloud OAuth client credentials | [Set up Google sign-in](docs/setup-google.md) |

Until configured, each notification channel logs what it would have sent (visible in the Aspire dashboard logs); the in-app inbox always works.
A phone or browser alert that had nothing to be sent with is kept as skipped, not sent (`notification_deliveries`). Email deployed without its settings never has its text logged, and is kept as failed.

**Push on a phone is the member's, not the phone's:** signing out of the app takes the device off their account and
gives up its push token, so the next member to sign in there isn't shown the last one's alerts and turns push on for
themselves. Signed out without a connection, the phone gives the token up once it has one; the device then stays listed
on the account until it is removed there. A removed device leaves the account at once, and the push service within
seconds, or once that service answers again. A device removed under Settings → Notifications stays removed when the push service changes its token.
When the token changes, the phone registers the new one as the device it had, in one call (`replaces` on
`POST /notifications/api/v1/devices`); the answer is 410 when that device was removed.

A member has alerts sent to 20 phones and browsers at most: one more takes the place of the one longest unseen
(`NotificationsApi.MaxDevices`). A phone or browser in use registers again once a day, so it isn't that one (`PushDevice.SeenEvery`). A browser's push service is given 15 seconds to answer, and an answer over 16 KB fails that send.

**Push in a browser** needs nothing set up: Settings → Notifications → "Turn on notifications on this device". The key
alerts are signed with is made up by the AppHost on its first local run (kept with its other secrets, `Parameters:webpush-private-key`)
and by `scripts/deploy.sh` in a deployment. Push needs https (or localhost).
- **Turning it on** also ticks "Browser notifications" under "Send them by", or nothing would be sent: Social.API saves the two together (`turnOn` on `POST /api/v1/devices`).
- **Signing out** ends the browser's push and takes it off the member's devices. A session that merely runs out doesn't.
- **iPhone and iPad** (iOS 16.4 or later) only have it for a site added to the Home Screen and opened from there;
  Settings says so in the browser.
- **Addresses:** Social.API posts to the address the browser gives, so only an https one, by name and on the usual port,
  is taken, and only a public address is connected to, whatever the name leads to. Behind an outgoing HTTP proxy
  (`HTTPS_PROXY`) the proxy looks names up, so it should refuse the deployment's own network itself.

**Installing the web app:** a phone or computer can install the site ("Add to Home Screen", "Install"), under the app's
own name: the web app serves `/manifest.webmanifest` with the name as Settings has it, and the icons in its `wwwroot`
(`icon-*.png`, `apple-touch-icon.png`), which are the phone app's picture. A white-labelled deployment replaces those files.

**"Send me a test notification"** (Settings → Notifications) sends one at once by phone, browser and email, and says of
each whether it was sent, is off, has no device or address to go to, isn't set up in this deployment, or failed (why is
in Social.API's log). It leaves nothing in the inbox and ignores quiet hours. "Sent" means the delivering service took it.
Five an hour each (`RateLimits:TestNotificationsPerHour`); `POST /api/v1/test` on Social.API.

**Alerts for a show's followers are made off the event queue:** hearing a new episode, an announced season, a status
change, a season verdict or a crossover only sets the event down (`notification_pending_alerts`); a worker in
Social.API then writes each follower's inbox item and deliveries. A well-followed show's alert so doesn't hold up the
follows, watches and group news Social hears next. One that fails is tried again after a growing wait, and goes to
the dead letters after eight attempts (about 20 minutes): replaying them (Ops dashboard) makes the alert once the cause is fixed.

**How long the inbox keeps things:** an item goes 90 days after you read it, and an unread one after a year. The log of
what was sent by phone, browser or email (each delivery) is kept for 30 days. A daily pass trims both.

**Weekly digest** (`weekly-digest` flag; Settings → Notifications): one email a week instead of an email per alert, on
the day and from the hour you pick, in your time zone. Phone and browser alerts carry on.
- **What's in it:** "Coming up this week", the next 7 days of episodes of the shows you follow and haven't muted, with
  premieres marked; and what you were told since the last digest: crossovers, how seasons did, new seasons and endings,
  and new episodes counted per show.
- **Preview:** "Preview this week's digest" in Settings shows it as it would go out now.
- **Flag:** checked per person, so a `weekly-digest` flag aimed at some people sends only theirs; anyone it's off for
  gets theirs on their next digest day after it turns on.
- **Sending:** checked every 15 minutes; at most one in six days, and a week with nothing in it sends nothing. Links
  in the email go to `Digest:BaseUrl` (the web app, `https://localhost:7120` by default). Like other email, it logs
  until `Email:*` is configured.
- **Not in it yet:** Up Next and what people you follow finished, which live in Catalog and Social; Notifications
  can't read them for a user without the user's token.
- **API:** `GET /api/v1/digest/preview` on Social.API (signed in; `/notifications/...` at the gateway), and the `weeklyDigest`, `digestDay` and
  `digestHour` preference fields.

## Deploying

A deployment is one machine running Docker Compose. `scripts/deploy.sh` does all of it: it publishes the AppHost to a
compose file (`aspire publish`), builds each service's container image, fills in the settings, and starts everything.

```bash
# On the server, in a checkout of this repository. First run:
PUBLIC_HOST=tv.example.com \
OPERATOR_NAME="Example Ltd" CONTACT_EMAIL=hello@example.com \
scripts/deploy.sh            # deploys into ~/tvtracker; pass another directory to use that

# Later, to deploy a newer checkout: the settings are remembered.
git pull && scripts/deploy.sh
```

A deploy also clears away what the removed Research service left behind: its container, its database (`researchdb`,
dropped by `scripts/deploy.sh`; it held members' ids and names), its queue on the event broker (deleted by each
service as it starts) and the values it put on shows (removed by the sync worker as it starts, so the provider's
come back).

Recommendations became part of Analytics, and a deploy finishes that move too: `scripts/deploy.sh` copies the shows
members said they aren't interested in from `recommendationsdb` into `analyticsdb` and then drops the old database
(kept, and tried again next time, if the copy didn't happen), and each service deletes the old `Recommendations.API`
queue as it starts. Members' picks are worked out again from Analytics' own copies. The gateway still answers
`/recommendations/...` for phone apps installed before the move.

Tracking and Ratings became part of Catalog, with one database between them, and a deploy finishes that move as well:

- `scripts/deploy.sh` stops the old `tracking-api` and `ratings-api` containers before anything starts.
- Catalog.API, as it starts and before it answers anything, copies members' rows out of `trackingdb` and `ratingsdb`
  into `catalogdb` (follows, watched episodes, lists, ratings, comments, votes, the moderation log, who was erased,
  and events not yet sent), and records each database it has brought across in `moved_databases`. The old services'
  copies of the catalog and of each other aren't moved: Catalog has those at first hand.
- The script drops an old database once that record is there. If it isn't after five minutes, the database is kept
  and the next deploy looks again.
- Catalog.API takes over what was still waiting in the old services' queues on the event broker, then deletes them.
- The gateway still answers `/tracking/...` and `/ratings/...` for phone apps installed before the move.

This one can't be walked back by deploying the previous version: once the old databases are dropped, the earlier
Tracking and Ratings services would start empty.

Notifications became part of Social the same way:

- `scripts/deploy.sh` stops the old `notifications-api` container before anything starts.
- Social.API, as it starts, copies members' rows out of `notificationsdb` into `socialdb`'s `notification_*` tables
  (preferences, per-show preferences, devices, the inbox, deliveries, which events the alert handlers have dealt
  with, who was erased, and events not yet sent) and records it in `moved_databases`. The old service's copy of who
  follows which show isn't moved: alerts go by Social's own (`user_shows`).
- The script drops `notificationsdb` once that record is there, and keeps it for the next deploy if it isn't.
- Social.API takes over what was still waiting in the `Notifications.API` queue, then deletes it.
- The gateway still answers `/notifications/...`, and the push, browser-push and email settings are now Social.API's
  (`NotificationHubs`, `WebPush`, `Email`; the deploy's own variables keep their names).
- A member's data export carries their alerts under `social.notifications`, no longer as a part of its own.
- Rows of a member whose deletion either service had recorded aren't kept: they are removed in the same step as the
  copy, since the deletion's event, heard again from the old queue, is one Social has already dealt with.
- Dead letters that failed in a merged service's queue are replayed to the queue of the service it became part of
  (`MergedServices.Queues`: Tracking and Ratings to Catalog, Notifications to Social), whichever service does the
  replaying. `scripts/deploy.sh` names the same services, and a test fails when the two lists differ.

This can't be walked back either, once `notificationsdb` is dropped.

**What the machine needs:** Docker with the compose plugin, the .NET SDK (`global.json`), the Aspire CLI
(`dotnet tool install -g Aspire.Cli`), `jq` and `openssl`; ports 80 and 443 open; and both host names pointing at it
in DNS before the first run, since the certificates are issued when it starts. About 8 GB of memory and 20 GB of disk
is a sensible minimum: there are 20 containers, and the embedding model is about 640 MB.

**What you get**

- **One front door.** Caddy is the only container with ports on the machine. It gets and renews Let's Encrypt
  certificates, redirects http to https, and sends `PUBLIC_HOST` to the web app. Nothing else is reachable from outside.
- **The mobile gateway is under `/api`** on the same host: `https://PUBLIC_HOST/api/catalog/api/v1/shows` reaches the
  gateway as `/catalog/api/v1/shows`. It is what the phone app talks to, and where Stripe and affiliate networks
  send their webhooks. One host name and one DNS record are enough. Set `API_HOST` in `.env` (and point its DNS at
  the machine) to give the gateway a host name of its own as well, such as `api.tv.example.com`; both then work.
- **Sign-in through the site.** Keycloak runs in production mode on Postgres and has no address of its own: the web
  app passes its login pages on under `https://PUBLIC_HOST/realms/…`, so its admin console isn't exposed (admins and moderators: Feature flags, Making someone else an admin). The realm is
  the development one without its demo and admin users and client secrets, requiring HTTPS and locking accounts
  after repeated wrong passwords.
- **Secrets made once.** The deployment directory's `.env` holds every setting. Passwords and client secrets are
  generated on the first run and kept; Identity.API puts them into Keycloak on start. The app's admin signs in as
  `admin` with `APP_ADMIN_PASSWORD` from that file.
- **The admin's email address.** Set `APP_ADMIN_EMAIL` in `.env` and deploy, and password-reset mail and alerts for
  `admin` reach you; without it the address is `admin@example.com`, which gets no mail. It needs an address no other
  account on the site has: if one does, the admin keeps the address it had and Identity.API logs a warning. The app shows
  the new address once the admin's page is loaded with a new token, within a quarter of an hour. Emptying the setting
  later leaves the address as it is.
- **Behind your own reverse proxy.** If the machine already runs a proxy of yours on ports 80 and 443 (your own
  Caddy, nginx, a load balancer) that holds the certificate, set `PROXY_PORT` in `.env`, say `PROXY_PORT=8088`, and
  run `scripts/deploy.sh` again. The deployment's Caddy then asks for no certificate, listens in plain HTTP on that
  port of the machine only (`127.0.0.1`), and takes your proxy's word for who the visitor is (the last address in
  `X-Forwarded-For` that isn't a proxy's, so one a visitor writes into the header themselves isn't believed). Have your proxy send
  the site there with the `Host` header kept, which Caddy does by default:

  ```
  tv.example.com {
      reverse_proxy 127.0.0.1:8088
  }
  ```

  The gateway is still under `/api` on the same name, so one entry is enough. Without `PROXY_PORT` the deployment
  wants ports 80 and 443 for itself, and beside another proxy it can't start or sign-in goes nowhere. Empty it and
  deploy again to go back.
- **If the database refuses the password.** Keycloak (and every service) failing with
  `FATAL: password authentication failed for user "postgres"` means the Postgres volume was made with another
  password than the one now in `.env`. Postgres takes `POSTGRES_PASSWORD` only when its volume is first made, so this
  happens when `.env` is deleted and made afresh, or a deploy goes into another folder, while the volume stays (it
  belongs to the compose project `tvtracker`, not to the folder). `scripts/deploy.sh` checks for it and stops with
  the ways out:
  - put the old `.env`'s `POSTGRES_PASSWORD` line back, and deploy again; or
  - `scripts/deploy-db-password.sh` sets the database's password to the one in `.env`, keeping all the data. It
    stops the services, starts Postgres once by itself in single-user mode (which asks for no password, and which
    only someone with the volume can do), and starts everything again; or
  - `docker compose -p tvtracker --project-directory ~/tvtracker down -v` starts empty, deleting everything.

  Keep `.env` with the backups for this reason: the `offsite` container copies it for you.
- **If you can't sign in** to a deployment:
  - **`demo` / `demo` and `admin` / `admin` don't exist there.** They are the development logins. The admin is
    `admin` with the password in `.env` (`grep APP_ADMIN_PASSWORD ~/tvtracker/.env`); everyone else registers from the
    sign-in page.
  - **Give a first start a minute.** Identity.API sets Keycloak up once Keycloak is running (the realm's secrets,
    then the admin account); `scripts/deploy.sh` waits for that before it says "Deployed". Until then the admin
    doesn't exist, and "Invalid username or password" is what Keycloak says.
  - **Nobody can register until then either.** A new deployment's realm starts with registration off, so the
    admin's username can't be taken before the admin account exists; Identity.API opens it once it has made the
    account. If the sign-in page still has no "Register" link, Identity.API didn't get that far: read its log, and
    restart it. Closing registration yourself later in Keycloak's console stays as you set it.
  - **With a mail account set** (`SMTP_HOST`), a new account can't be used until the link in its confirmation email
    is followed.
  - **The site answers only at `PUBLIC_HOST`.** By the machine's IP address or another name there's no certificate
    and the page doesn't load at all; `PUBLIC_HOST`'s DNS record has to point at the machine, with ports 80 and 443
    open, for the certificate to be issued.
  - **What went wrong** is in `docker compose -p tvtracker logs keycloak identity-api webapp`: Keycloak logs each
    failed sign-in with its reason (`user_not_found`, `invalid_user_credentials`, `invalid_redirect_uri`).
- **Data in Docker volumes:** Postgres (nine app databases and Keycloak's), Redis, RabbitMQ, the embedding model and
  Caddy's certificates. Deploying again keeps them.
- **Daily backups** of every database, kept for two weeks on the machine (Backups, below).
- **Filling the catalog:** the sync worker imports on its own schedule; `scripts/deploy-import.sh top 500` imports in
  bulk straight away (Bulk import, above).
- **Feature flags** come from `Flags/flagd.json` in the checkout, copied on each deploy; what an admin changes on the
  flags page is kept in the deployment directory's `flags/overrides.json`, which both flagd and Identity.API mount.
- **Container logs are capped** at five files of 20 MB each per service, so they neither fill the disk nor keep
  network addresses for longer than they're useful.
- **Services restart** after a crash or a reboot. They start in no particular order, so on the first start a few fail
  once and are started again; that settles within a minute or two.
- **Logs, traces and metrics** go to the Aspire dashboard, on the machine's loopback address only:
  `ssh -L 18888:localhost:18888 <server>`, then `http://localhost:18888`.

**Backups**

A `backup` container dumps every database on the Postgres server (the nine the services own and Keycloak's, so
accounts and their passwords too) with `pg_dump`, one file each, into the deployment directory's
`backups/<UTC timestamp>`.

- **When:** once a day at `BACKUP_HOUR_UTC` (3 by default), and straight away on a start that finds no backup from
  the last day. Each dump is read back before the backup counts; one cut short is never left looking whole.
- **How long:** `BACKUP_KEEP_DAYS` (14 by default); older ones are deleted after each new one. Both are in `.env`.
- **One now:** `docker compose -p tvtracker exec backup bash /backup.sh once` (before a risky change, say).
- **Putting one back:** `scripts/deploy-restore.sh latest` (or a backup's name; `--list` shows them). It stops
  everything but Postgres, replaces each database in the backup with the backup's, and starts the stack again.
  Whatever people did after that backup is lost.
- **Off the machine:** the backups above are on the same disk as the data, so they undo a bad deploy or a mistake,
  not a lost machine. An `offsite` container copies them elsewhere once it has somewhere to copy to: any
  S3-compatible storage (AWS S3, Backblaze B2, Cloudflare R2, Hetzner Object Storage). Make a private bucket and a
  key that can read and write it, fill these in in `.env` and run `scripts/deploy.sh` again:

  | Setting | |
  | --- | --- |
  | `OFFSITE_BUCKET` | The bucket, with a folder inside it if you like: `my-bucket/tvtracker` |
  | `OFFSITE_ENDPOINT` | The storage's address, e.g. `https://s3.eu-central-003.backblazeb2.com`; empty for AWS |
  | `OFFSITE_REGION` | Its region, where the provider asks for one |
  | `OFFSITE_ACCESS_KEY`, `OFFSITE_SECRET_KEY` | The key |
  | `OFFSITE_PASSPHRASE` | What everything is encrypted with before it leaves. Make up a long one |
  | `OFFSITE_KEEP_DAYS` | How long a copy is kept there (30 by default) |

  - **What goes:** each finished backup, within a minute of being made, and with it (and once an hour)
    `flags/overrides.json` and `.env` (every secret; with it a replacement machine is the old one again). All of it is encrypted with the passphrase, so the storage provider
    can read none of it; each backup's copy is read back and compared before it counts.
  - **Keep the passphrase somewhere else** (a password manager). It's in `.env` on the machine, and the copy of
    `.env` is encrypted with it: lose the machine without it and the copies can't be read.
  - **Copies are only added.** Ones older than `OFFSITE_KEEP_DAYS` are deleted, but only once a backup from the
    last two days has arrived, so a machine that stops making backups never empties the storage.
  - **Is it working:** `docker compose -p tvtracker logs offsite` says "copied <backup> to <bucket>" for each new
    backup, or what went wrong. `scripts/deploy-restore.sh --offsite-list` shows what's there.
  - **Putting one back:** `scripts/deploy-restore.sh --offsite latest` (or a name) fetches it into `backups/` and
    restores it.
  - **A replacement machine:** get `.env` back first, then deploy and restore:

    ```bash
    docker run --rm --entrypoint sh -v "$PWD/src/TvTracker.AppHost/Deploy/offsite.sh:/offsite.sh:ro" \
      -e OFFSITE_BUCKET=... -e OFFSITE_ENDPOINT=... -e OFFSITE_ACCESS_KEY=... -e OFFSITE_SECRET_KEY=... \
      -e OFFSITE_PASSPHRASE=... rclone/rclone:1.71 /offsite.sh env > ~/tvtracker/.env   # after mkdir ~/tvtracker
    scripts/deploy.sh && scripts/deploy-restore.sh --offsite latest
    ```
  - **Tried** against a local S3 server, with the Postgres, backup and offsite containers from the published
    compose file: a backup was copied within a minute of being made and nothing in the storage was readable; with
    the table emptied and the local backups deleted, the copy was fetched and restored and the row was back; a
    wrong passphrase was refused; an old copy was deleted only after a new backup arrived. Not yet tried against a
    real provider, or through `scripts/deploy.sh` and `deploy-restore.sh --offsite` on a whole deployment.
- **Not in it:** RabbitMQ's queued events and Redis (sign-in sessions; people sign in again), and the catalog's
  embedding model, which is downloaded again.
- **Tried** on a local deployment: a backup of all ten databases; then the profiles table emptied and the realm
  disabled; then `deploy-restore.sh latest`, after which the profile was back and the admin could sign in again.

**Settings in `.env` you may want to fill in** (then run the script again)

| Setting | For |
| --- | --- |
| `STRIPE_SECRET_KEY`, `STRIPE_WEBHOOK_SECRET`, `STRIPE_PORTAL_URL` | Selling Pro and Family through Stripe. See [Set up payments](docs/setup-payments.md#stripe). |
| `PAYMENT_PROVIDER`, `POLAR_ACCESS_TOKEN`, `POLAR_WEBHOOK_SECRET`, `POLAR_PRODUCT_*`, `POLAR_PORTAL_URL` | Selling through Polar (`PAYMENT_PROVIDER=polar`; `stripe` when left empty). See [Set up payments](docs/setup-payments.md#polar). |
| `GOOGLE_PLAY_PACKAGE`, `GOOGLE_PLAY_SERVICE_ACCOUNT`, `GOOGLE_PLAY_NOTIFICATION_TOKEN` | Selling Pro and Family in the Android app through Google Play. See [Set up payments](docs/setup-payments.md#google-play-billing). |
| `PROXY_PORT` | The local port your own reverse proxy sends the site to, when you run one in front (see Behind your own reverse proxy, above) |
| `OFFSITE_BUCKET` and the other `OFFSITE_*` | Copies of the backups off the machine, encrypted (see Backups, above) |
| `SMTP_HOST`, `SMTP_FROM`, `SMTP_USER`, `SMTP_PASSWORD`, `SMTP_PORT`, `SMTP_ENCRYPTION` | A mail account, so password reset works and new accounts confirm their address (see [Mail for password reset](#mail-for-password-reset)) |
| `GOOGLE_CLIENT_ID`, `GOOGLE_CLIENT_SECRET` | Sign in with Google (see [Set up Google sign-in](docs/setup-google.md)) |
| `PUSH_HUB_CONNECTION_STRING`, `PUSH_HUB_NAME` | Push to the Android app through Azure Notification Hubs: the hub's connection string and its name (`tvtracker` unless set). Empty, a phone's push is logged, not sent |
| `ANDROID_APP_CERTIFICATES`, `ANDROID_APP_PACKAGE` | The site's links open in the Android app: the SHA-256 fingerprints it is signed with, separated by commas, and its package (`com.tvtracker.mobile` unless set). See [Releasing the Android app](#releasing-the-android-app). Empty, links open in the browser |
| `WEBPUSH_PRIVATE_KEY` | Browser push: nothing to set, `deploy.sh` makes the key up once and keeps it. The private key of a pair you already have works too (its public key comes from it). Changing it ends every browser's push until its member turns it on again. Push services are told `CONTACT_EMAIL` as the sender |
| `EMAIL_CONNECTION_STRING`, `EMAIL_SENDER_ADDRESS` | The app's own email (alerts, the weekly digest): an Azure Communication Services connection string and the address it sends from. Empty, no email is sent. Set `SMTP_HOST` as well: without it new members can't confirm their address, and get no email (see [Mail for password reset](#mail-for-password-reset)) |
| `APP_ADMIN_EMAIL` | The app admin's own address, so password reset and alerts reach them. Empty, it is `admin@example.com`, which gets no mail |
| `OPERATOR_NAME`, `CONTACT_EMAIL` | Shown in the privacy policy and terms |
| `OPERATOR_ADDRESS`, `COMPANY_NUMBER`, `GOVERNING_LAW` | The operator's postal address, its registration ("registered in …, no. …") and whose law the terms are under: shown in the privacy policy and terms, and wanted by law from anyone selling to the public |

**Memory ceilings.** Each container has a limit on its memory (`AppHost.cs`, where the compose file is shaped):
Postgres 4 GB, Model Runner 3 GB, Keycloak, the catalog's two services and the analytics worker 2 GB, the small helpers
512 MB, everything else 1 GB. One that runs away is stopped and restarted by itself instead of starving the machine.
They are ceilings, not shares, and add up to more than a 16 GB machine has; none has been tried under real load, so
raise one if its container is restarted for memory (`docker inspect -f '{{.State.OOMKilled}}' <container>`).

**Tried:** the script was run end to end, twice (a first deploy and a redeploy), on one machine with
`PUBLIC_HOST=localhost`, where Caddy uses its own certificate authority instead of Let's Encrypt. All 21 containers
came up, the ten databases and the realm were created, the secrets reached Keycloak, and an admin signed in through
the site over HTTPS and opened the admin pages. Not tried: a public host name with a real certificate, and the
catalog import from inside the containers (the test machine's network blocked their outbound HTTPS).

## Before production

Deploying works (above). This is what still stands between that and charging the public.

**Already in place**

- **Development-only parts stay there:** the test payment provider, the test affiliate network and its starter
  programs, the `/ops` pages and OpenAPI exist only in Development. A publish carries no development secrets and
  always uses Stripe.
- **Health checks** (`/health`, `/alive`) are served in every environment. They answer with the overall status only.
- **Logs** are one JSON object a line outside Development.
- **Database upgrades** run at start under a Postgres advisory lock, so two copies of a service starting together take
  turns; a database that doesn't exist yet is created.
- **The web app** keeps the keys behind its sign-in cookie in Redis (restarts and deploys don't sign people out),
  sends its cookie over HTTPS only, sends `nosniff` and a referrer policy, and refuses framing by other sites.
- **Email that isn't configured isn't faked:** outside Development an alert's delivery shows as failed and weekly
  digests are off, and no address or message is written to a log.
- **Deleting an account** removes its data before its login, so a failure part-way leaves a login that can ask again.
  From then on every service refuses the member's other browsers and phones (401), though their access tokens are valid
  for up to 15 minutes more (`UseErasedMemberCheck`): a page opened with one would otherwise make their profile again.
- **A service that stops answering** holds a page for 10 seconds at most, on the web and the phone, before the page
  says it can't connect (the phone shows what it saved). Changes and the data export are waited for longer.
- **Rate limits count each visitor.** Signed-in people are limited by who they are. Anonymous ones are limited by
  address, which behind Caddy has to be the visitor's and not Caddy's: Caddy sends the visitor's address alone
  (`header_up X-Forwarded-For {client_ip}`, right behind a proxy of your own too), and the web app believes it only on
  a connection from the private network (`FrontDoor:Trusted`, set in a deployment; `WebApp/Services/FrontDoor.cs`).
  Tried with two visitors through one address: before, the first to hit a limit locked the second out; now each has
  their own.

**Still to do**

- **Backups off the machine need an account.** The `offsite` container (Deploying, Backups) copies them once the
  `OFFSITE_*` settings name a bucket; until then the daily backups sit on the same disk as the data.
- **Payments beyond the happy path.** Stripe checkout collects no tax (a decision, for now). Deleting an account
  deletes its receipts, which the law may want kept. What is acted on now:
  - **A refund** is recorded on its receipt and comes off the books. One in full, of the payment for the period the
    subscription is in, ends the subscription at once, so the plan goes with the money, and queues it to be stopped
    at the provider too, so it doesn't renew and charge again. A stop the provider doesn't answer is tried again (after
    2 minutes, then 4, 8 and so on, 6 hours at most) and logged as an error from the fifth failure; one the provider
    refuses outright is dropped with an error, and one that keeps failing is given up after 30 days; a deleted account's subscription that couldn't be stopped at once is retried the same way. A partial refund, or one of an earlier period's payment, changes the
    books only; one that doesn't say how much is logged and changes nothing.
  - **A failed renewal** is noted, the plan page says so, and the subscription runs on while the provider tries
    again (a failure that arrives after the payment that followed it is passed over); it ends when the provider gives up, or `Payments:GraceDays` after the period.
  - **The member is told** of either: an inbox item, and an email when email is configured, whatever their alert
    settings. The same goes for the reminders: 42 and then 14 days before a yearly plan renews
    (`Payments:EarlyRenewalReminderDays`, `Payments:RenewalReminderDays`), and every 6 months that a monthly plan is
    still running and what it costs (`Payments:ContinuingReminderMonths`); 0 turns one off, and `RenewalReminderDays`
    at 0 turns off both of a yearly plan's. The UK's subscription
    rules (from 2027) ask for these; the 42 days is this app's choice, to be checked against the final guidance.
  - **Not yet:** at Stripe, a refund or a dispute names a charge the app can't tie to its receipts, so it is logged
    as an error for someone to act on by hand. Polar, as the seller, handles disputes itself and reports them as
    refunds. Polar doesn't publish the fields of a refunded order, so that webhook is read on a best guess (a refund
    that doesn't say how much is taken as one in full): try a refund in Polar's sandbox before relying on it.
- **One copy of each service.** Notification delivery, digests, the sync worker and the analytics worker don't claim
  their work, so two copies would do it twice. One machine runs one of each, so this matters only when scaling out.
- **Events at first start.** Services start in no order, and an event published before its queue exists is dropped
  by the broker. On a first start with nothing to publish yet that's harmless; after that the queues exist.
- **Mobile.** Android: build a Release for the deployment's host (Mobile app, Releasing the Android app), which is
  https-only and names the gateway and sign-in. iOS still needs `NSAllowsLocalNetworking` removed by hand.
- **Data terms.** TVmaze's data is CC BY-SA and its posters are hot-linked; where-to-watch is inferred from TVmaze's
  network and web-channel fields, not a licensed availability feed. Check TVmaze's terms for commercial use before
  charging for the app, and TheTVDB's before turning it on. JustWatch's data comes under its partner
  contract: follow its terms on attribution, linking and caching before turning the token on. TMDB's API is free for
  non-commercial use with attribution; an app that sells plans needs TMDB's agreement, and its logo beside the rating.
- **A lawyer's reading.** The privacy policy and terms were reviewed against the code and rewritten,
  which leaves things for someone qualified to confirm, starting with where the operator is
  established.

## Package versions

Versions live in `Directory.Packages.props` (the MAUI app pins its own in its project file). Aspire is on 17.0.0
for hosting (`AspireVersion` there, which the `Aspire.Hosting.*` entries use); the services' client integrations
and the flagd hosting package carry their own versions. The AppHost is a plain `Microsoft.NET.Sdk` project that
references `Aspire.Hosting.AppHost`. `AppHost.cs` names the project file each service runs from, and the project file
references the same ones for build order only, so building the AppHost still builds them.
Run `aspire update` (or `dotnet list package --outdated`) to bring them up to date.

## Not built yet

**Qwen3-Embedding-8B as a built-in embedding model** (backlog; started and set aside). What the first attempt found:
- **The model:** `ai/qwen3-embedding:8B-Q4_K_M` on Docker Hub (4.7 GB; also `hf.co/Qwen/Qwen3-Embedding-8B-GGUF:Q4_K_M`,
  which Model Runner can pull from Hugging Face). 4096 dimensions, trained to be shortened (MRL), so it can be cut to
  the column's 384 like nomic. Queries take an instruction (`Instruct: …\nQuery:`), documents none.
- **It needs two per-model settings first:**
  - **A longer request timeout:** on 4 CPU cores a search takes ~2 s and a show ~6 s, so the sync worker's 32-show
    batches take minutes, past the server client's 60 s.
  - **A smaller context in Model Runner** (`POST /engines/_configure` with `context-size`, before the model loads):
    with Model Runner's default 40,960 tokens, llama.cpp didn't load within Model Runner's 5 minutes on a CPU;
    2,048 loaded in about 3.5 minutes. Inputs are cut at 512 tokens anyway.
- **Still to do:** tune its `MaxDistance` (and compare MRR with the others) on the 42 test searches, about an hour of
  embedding on a CPU, and decide whether it's only worth offering with a GPU (Docker Desktop's Model Runner via
  `ModelRunner:Url`).
- **Docker Hub's anonymous pull limit** (429) blocked the `ai/` pull in the sandbox, which is why the Hugging Face copy
  was used there.

## Licence

Proprietary: all rights reserved (see `LICENSE`). Third-party components and data keep their own licences and terms.
