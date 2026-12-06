# Taste Match

A member sends a friend a link, the friend answers with the shows they love (no account needed), and both see a score for how well their TV tastes match, what they share, where they differ, and shows to watch together.

![Taste Match in the app](img/taste-match.png)

## Where to find it

- **Starting one, and your matches:** the Match view of My shows, `/shows?view=match` (the "Match" button in the My shows view switcher). `/match` redirects there.
- **A match:** `/match/{token}`. The same address is the friend's invitation, the inviter's waiting page and, once answered, the result.
- **The share card:** `/match/{token}/card.png` on the web site, which is also the picture a pasted link shows.

## Who gets it

- **Flag:** `taste-match`, on by default. Not limited to a plan: Free has it.
- **Sign-in:** needed to start a match and to see your matches. Opening a match, answering it as a guest, deleting it from the device that answered and loading its card need no sign-in: the link is the key. Those calls are rate limited by address.

## What it shows

**Match view of My shows** (`MatchStartView`):

- **Intro** and a "Start a match" button, with "Uses the shows you rate highly, follow and watch."
- **After starting:** "Send this link to one friend. It works for 30 days.", the link, and a "Share link" button.
- **Shows it could name:** up to 8 of the member's own shows, each with a tick. "The result only names shows you both love. These are yours that it could name; untick any you'd rather it didn't. They still count towards the score."
- **Your matches:** every match the member started or answered that hasn't expired, newest first. A done one reads "Sam · 73% match · 2 days ago"; an open one "Waiting for a friend · sent 3 hours ago".

**The friend's invitation** (`/match/{token}`, not yet answered):

- **Signed in:** "Sam wants to match TV taste with you", the same list of shows it could name, and "See your match". Their own rated, followed and watched shows are used.
- **Signed out:** "Pick 3 or more shows you love. No account needed." A search box, the picks as removable tags, an optional first name (30 characters), a grid of trending shows to tap, and a button that reads "Pick 2 more" until three are picked. At most 8 can be picked.

**The inviter's view while open:** "Waiting for your friend", the link, "Share link" and "Cancel this match".

**The result** (`MatchResult`):

- **Names and score:** "You × Sam", "73% match", and one sentence for the score.
- **You both love:** up to 4 shows both love.
- **You're both into:** up to 3 genres strong on both sides.
- **Where you differ:** "You bring the crime; Sam brings the comedy."
- **Watch together:** up to 6 shows neither knows that sit between the two tastes, each with what it takes from whom ("Crime from you · Comedy from Sam", or "Drama, like both"). With little in common, a notice says "Not much overlap, so these are the middle ground."
- **The card** as a picture, with "Save the picture for stories".
- **Actions:** "Share this match", "Match with someone else", "Plan an evening together" (only when both are members and the `tonight-together` flag is on for the viewer), and "Delete this match" for either of the two.
- **For a guest:** an invitation to make an account ("Your match and your picks come with you"). Back from signing in, "Keep this match" attaches it to the account, and the picks are then offered to follow.

A result is readable by anyone with the link, so it only names what both people may show.

## How it's worked out

**A side** is the shows one person loves, each with a weight.

- A member's come from their ratings, follows and watches (`Reunions.LoveWeight`): 5 stars weighs 1, 4 stars 0.8, 3 stars or fewer nothing; an unrated show that is followed, or has at least 3 watched episodes, weighs 0.5. Only the heaviest `TasteMatch.MaxScored` = 50 are scored (ties go by show id).
- A guest's are their picks, each weighing 1.

A member's side isn't stored: it is read when the friend answers, so the inviter's side is as it stands at that moment.

**The score has three parts,** each from 0 to 1. Each is a share or an average, never a count, so three picks against three hundred loved shows still give a sensible number.

1. **Alike** (weight `AlikeWeight` = 0.5): how close the two sets of shows are in meaning. The catalog works this out from its show vectors (embeddings). For each show on one side it takes the nearest show on the other side and turns the distance into closeness: 1 for the same show, falling to 0 at the distance between two unrelated shows (the median distance between pairs of the catalog's 200 most popular shows). These are averaged by weight, in both directions, and the two directions are averaged.
2. **Kinds** (weight `KindsWeight` = 0.3): whether they watch the same kinds of thing. Each show's weight goes to each of its genres, giving each side its genre shares (which add up to 1); the part is the cosine of the two sides' shares.
3. **Shared** (weight `SharedWeight` = 0.2): shows both love. Each shared show counts its smaller weight; the sum is divided by the smaller side's total weight.

`score = round(100 × (0.5 × alike + 0.3 × kinds + 0.2 × shared) ^ 0.6)`, kept between `MinScore` = 15 and `MaxScore` = 99.

The power (`Curve` = 0.6) lifts the middle: two people with similar taste still differ on most individual shows, so the raw parts run low. The floor is there so thin input doesn't read as an insult; the cap because nobody is a perfect match. The code notes that the weights, curve and bands were tuned on local test members only.

Example: alike 0.6, kinds 0.8, shared 0.25. The weighted sum is 0.30 + 0.24 + 0.05 = 0.59; 0.59 to the power 0.6 is 0.729; the score is 73.

**The sentence** depends on the band: 90 and up, 75–89, 55–74, 35–54, under 35. Each band has three sentences, friendly at every level (a 73 reads, for instance, "Plenty in common, and enough apart to surprise each other."). Which of the three is picked from the match's token, so a pair always sees the same one.

**You both love.** Shows on both sides that neither asked not to have named, ordered by the smaller of the two weights, then the sum, then title. Top `MaxBothLove` = 4.

**You're both into.** Genres whose share is at least 10% on each side, ordered by the smaller share. Top `MaxBothInto` = 3.

**Where you differ.** For each side, the genre whose share is furthest ahead of the other side's, by at least 10 percentage points. Shown only when both sides have one.

**Watch together.** The catalog seeds its mix engine (the one behind Blend and Mixtape) with each side's 3 heaviest shows, each side counting half whatever its size, and returns up to 40 shows that are on neither side. Analytics then drops anything either person already knows: for a member, any show they rated, follow or watched; for a guest, their picks. The first `MaxWatchTogether` = 6 are shown. With fewer than `MinWatchTogether` = 3 the block is left out, not padded. The reason on each is the genres it shares with the inviter's seeds only, the friend's seeds only, or both. "Loose" is the mix engine's own flag for seeds with little in common.

**Shows not to name.** Each member can untick shows before their side is used (the inviter while the match is open, the friend when accepting). An unticked show still counts towards the score but is never listed under "You both love".

**Order doesn't matter** for the score, the shared shows and the genres; only "where you differ" and the reasons say who is who.

**The life of a match:**

- Starting needs at least `MinLoved` = 5 loved shows, and a member may have at most 20 matches waiting for a friend.
- The first answer finishes the match. The result is stored and never recomputed. Two answers at once can't both win; the second finds the link gone.
- The inviter gets an inbox notification when the friend answers.
- A signed-in friend needs at least 3 loved shows; a guest picks 3 to 8 (`MinPicks`, `MaxPicks`).
- An open link expires after 30 days, a finished match after 365 days. Expired matches read as gone at once.
- A guest who answered is handed a key once. It lets that device delete the match, or attach it to an account made afterwards.
- **Blocks:** a signed-in person can't open, answer or claim a match when there is a block between them and either of its two people; it reads as gone. If the Social service can't be asked, a match can still be read (without telling either member who the other is) but not answered or claimed.

**The card** pictures up to 4 posters: the shows both love when there are any, else the watch-together shows, with the label "You both love" or "Watch together", the two first names (or "A friend"), the score and the sentence. Two sizes: `link` (1200×630, the default) and `story` (1080×1920).

## When there's nothing to show

- **Unknown, expired, deleted or blocked link:** "This match is no longer open: the link has expired or the match was deleted." with "Start one of your own".
- **Too few loved shows to start:** "Rate or follow 2 more shows first: a match needs 5 you love."
- **20 open matches:** "You have 20 matches waiting for a friend. Cancel one to start another."
- **A signed-in friend with fewer than 3 loved shows:** "Rate or follow a few shows first, or sign out and pick 3 for this match."
- **Opening your own link and accepting:** "This is your own match: send the link to a friend."
- **A pick too new to have a vector** (a side needs 3 shows the catalog can compare): "One of those is too new to compare yet. Pick one more show." For a member: "Too few of your shows can be compared yet. Try again in a few minutes."
- **Catalog or Social can't be reached:** "Couldn't check that just now. Try again in a moment."
- **A claim that can't be made:** "This match can't be kept: it is already on an account, or the link isn't the one you answered from."
- **Result sections** with nothing in them (no shared shows, no shared genres, fewer than three suggestions) are left out.

## API

Analytics.API. Every route answers `404` while `taste-match` is off for the caller. Refusals marked 409 are problem responses titled "Not yet" with a `code` field.

Signed in:

| Call | What it does | Answers |
| --- | --- | --- |
| `POST /api/v1/me/matches` | Starts a match | `200` `{ token, nameable: [{ showId, title, posterUrl }] }`; `409` `too-few-shows`, `too-many-open` |
| `GET /api/v1/me/matches` | The caller's matches, newest first | `200` `[{ token, state, role, otherName, score, createdAtUtc, doneAtUtc }]` |
| `PUT /api/v1/me/matches/{token}/unnamed` | The inviter's shows not to name, body `{ unnamed: [id] }`, while open | `204`; `404` |
| `POST /api/v1/matches/{token}/accept` | A member friend answers with their own shows, optional body `{ unnamed: [id] }` | `200` match view; `404`; `409` `own-match`, `too-few-shows`, `pick-another`; `503` |
| `POST /api/v1/matches/{token}/claim?key=` | A guest who has since signed in attaches the match | `200` `{ match, picks }`; `404`; `503` |

With the link (no sign-in, rate limited):

| Call | What it does | Answers |
| --- | --- | --- |
| `GET /api/v1/matches/{token}` | Opens a match | `200` match view; `404` |
| `POST /api/v1/matches/{token}/picks` | A guest answers, body `{ showIds: [id], name }` | `200` match view with `guestKey`; `404`; `409` `too-few-picks`, `pick-another`; `503` |
| `DELETE /api/v1/matches/{token}?key=` | Deletes it: the inviter, the member friend, or the guest with their key | `204`; `404` |
| `GET /api/v1/matches/{token}/card.png?size=` | The card, `link` (default) or `story` | `200` PNG; `404` unless the match is done |

The match view:

```json
{
  "token": "…",
  "state": "done",
  "inviterName": "Alex", "friendName": "Sam",
  "you": "inviter",
  "result": {
    "score": 73,
    "line": "Plenty in common, and enough apart to surprise each other.",
    "bothLove": [ { "showId": "…", "title": "…", "posterUrl": "…" } ],
    "bothInto": ["Drama", "Crime"],
    "differ": { "inviter": "Crime", "friend": "Comedy" },
    "watchTogether": [ { "showId": "…", "title": "…", "posterUrl": "…", "fromInviter": ["Crime"], "fromFriend": ["Comedy"], "fromBoth": ["Drama"] } ],
    "loose": false
  },
  "nameable": null, "guestKey": null, "otherUserId": null,
  "minPicks": 3, "maxPicks": 8
}
```

`state` is `open` or `done`; `you` is `inviter`, `friend` or null; `result` is null while open; `nameable` is set for a signed-in friend on an open match; `otherUserId` only when both are members, the match is done and no block is known between them.

Catalog.API has the services-only `POST /api/v1/shows/taste-match`, which Analytics calls with show ids and weights (never whose they are) and which returns `alike`, each side's seeds, the suggestions and `loose`.

## In the code

- `src/TvTracker.InsightsEngine/Viewer/TasteMatch.cs`: the score, the bands and what a result may name. `Viewer/Reunions.cs`: `LoveWeight`.
- `src/Services/Catalog/Catalog.Mixes/TasteMatcher.cs`: `TasteRules` (closeness, alike, seeds) and `TasteMatcher`; `src/Services/Catalog/Catalog.API/Apis/TasteMatchApi.cs`: the services-only endpoint.
- `src/Services/Analytics/Analytics.API/Apis/TasteMatchApi.cs`, `TasteMatchApi.Results.cs`, `TasteMatchApi.Cards.cs`: the matches, the result, blocks and the card. `Services/CatalogMatchClient.cs`, `Services/SocialBlocksClient.cs`, `Services/MatchCard.cs`.
- `src/Services/Analytics/Analytics.Data/Model.cs`: `TasteMatchRow`, `OpenFor` (30 days) and `KeptFor` (365 days).
- `src/Clients/TvTracker.UI/Pages/MatchPage.razor`, `Pages/MatchStartPage.razor`, `Components/MatchStartView.razor` (on `Pages/MyShows.razor`), `Components/MatchResult.razor`, `Components/MatchNameable.razor`.
- `src/Clients/WebApp/Program.cs`: serves `/match/{token}/card.png` from the web site.
- `tests/Analytics.UnitTests/TasteMatchTests.cs`, `MatchCardTests.cs`; `tests/Analytics.IntegrationTests/TasteMatchApiTests.cs`.
