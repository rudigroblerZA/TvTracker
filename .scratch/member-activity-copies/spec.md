# One member-activity copy module: spec

Status: ready-for-agent

From the architecture review of 30 November 2026, candidate 1. A refactor: nothing a member sees changes, except
where the review found the copies disagree (listed under "Behaviour that changes").

## Problem Statement

Five services keep their own copy of what a member did: the shows they follow, the episodes they have watched, the
ratings they gave. Each copy is kept in step with its owner (Tracking or Ratings) by three kinds of message: "did"
(followed, watched, rated), "undid" (unfollowed, unmarked, rating removed) and a daily snapshot that repairs what
was lost.

Keeping a copy right when messages arrive late or out of order takes a protocol: stamp the row with when the event
was sent, leave out anything older than what is already there, remember what was taken back so an older message
can't put it back, and make a "did" and an "undid" that arrive together wait for each other. That protocol is
written out by hand for every copy: six copies across Analytics, Social, Recommendations, Notifications and Ratings,
about 22 near-identical blocks.

The cost has shown up in every recent change. Each rule landed one service at a time (#331, #336, #338, #341, #342),
each needed its own tests in each service, and reviews kept finding the service that had been missed (Ratings'
watched episodes in #342). The copies have also drifted: Analytics repairs its ratings with its own loop and treats
a row recorded at the very moment the snapshot was taken as gone, where the shared repair keeps it.

A maintainer who adds a copy, or a rule, has to know all of this and repeat it correctly.

## Solution

One module owns the protocol. A handler says which copy it is keeping (the kind, the rows, the key, which column
holds the event time, how to make a row) and passes the event on; the module decides what happens. The existing
pieces (the removal records, the snapshot diff, the event-time stamp, the per-member lock) become its
implementation and stop being called from handlers.

A new copy is then a declaration plus three one-line handlers, and a new rule is one change, proved once.

## User Stories

1. As a maintainer, I want the rule for a late "did" after an "undid" written once, so that fixing it fixes every copy.
2. As a maintainer, I want the rule for a late "undid" after a newer "did" written once, so that a re-follow or re-watch is never lost in one service only.
3. As a maintainer, I want snapshot repair to behave the same for every copy, so that a snapshot taken before a removal never brings a row back anywhere.
4. As a maintainer, I want a row recorded after a snapshot was taken kept by every copy, so that the newest activity is never undone by an older snapshot.
5. As a maintainer, I want the edge case "recorded at the same instant the snapshot was taken" decided once, so that copies stop disagreeing about it.
6. As a maintainer adding a new copy, I want to declare it and get the whole protocol, so that I can't forget the removal record or the lock.
7. As a maintainer, I want bulk events (many episodes marked at once) handled by the module, so that no handler loops over ids itself.
8. As a maintainer of Recommendations, I want the module to tell me what a "did", "undid" or repair actually changed, so that the per-show watched count is derived from that and not from a second query.
9. As a maintainer of Ratings, I want to refresh a field on rows the snapshot confirms (the show an episode belongs to), so that the copy can still correct itself from the snapshot.
10. As a maintainer, I want a member with thousands of watched episodes repaired without loading and tracking every row needlessly, so that the daily snapshot stays cheap.
11. As a maintainer, I want every "undid" applied the same way with respect to the inbox, so that I don't have to reason about which handlers are safe to repeat.
12. As a reviewer, I want the protocol's cases proved in one test suite, so that a service's own tests only need to show it is wired up.
13. As a reviewer, I want a handler that keeps a copy to contain no protocol calls, so that a missed rule is visible as "this handler doesn't use the module".
14. As a member, I want an episode I unmarked to stay unmarked everywhere, so that spoilers stay hidden and my stats, recommendations and alerts agree.
15. As a member, I want a show I unfollowed to stay unfollowed everywhere, so that I stop being told about it.
16. As a member whose account was deleted, I want nothing about me to come back in any copy, so that deletion holds (unchanged: the inbox already guarantees this, and the module must not weaken it).

## Implementation Decisions

- **Where it lives.** With the inbox and the removal records, in the shared persistence project. It needs the database (advisory locks, set-based deletes), so it cannot live with the pure snapshot diff in the integration-events project. The pure diff stays where it is and is called by the module.
- **What a handler supplies.** A description of one copy: its removal kind, its rows, how a row is keyed within a member, which property carries the event time, and how to build a row from an event or a snapshot entry. Optional hooks: refresh a confirmed row from the snapshot's entry (Ratings), and extra fields a "did" carries (when it was watched, the stars).
- **Three operations.** Did (one or many items), undid (one item), repair (from a snapshot). Each returns what it changed (added, removed, left alone), so a caller that derives something from the rows (Recommendations' count) reads the result.
- **Rules the module owns**, all existing today:
  - A row carries the time of the newest event applied to it; an older event leaves it alone.
  - "Undid" records the removal first, then deletes the row unless the row is newer than the event.
  - "Did" for an item with no row is left out when the item was removed after the event was sent.
  - Repair adds what is missing unless it was removed after the snapshot was taken, removes what is gone unless it was recorded after the snapshot was taken, and stamps new rows with the snapshot's time.
  - "Did" and "undid" for one member and kind wait for each other.
  - Times come from the event or the snapshot, never the copying service's clock.
- **Still inside `HandleOnceAsync`.** The module does database work only and is called from a handler's `apply`. It does not replace the inbox.
- **Ratings in Analytics.** Show and episode ratings there are a copy with a value (the stars). The module covers them: "did" updates the value when the event is newer, and repair may refresh the value of a confirmed row when the row is not newer than the snapshot. Analytics' hand-written ratings repair goes.
- **What stays outside.** Social's follows and ratings are a flag and a value on one shared row per member and show, stamped separately, with no removal records. Recommendations' follow and rating signals are the same shape. Both keep their own code; the spec does not force them into the module. Recommendations' legacy count fallback for members counted before rows existed also stays where it is.
- **Removal records and locks** are no longer called by handlers. They stay public only if something outside the module still needs them; otherwise they become internal.
- **No schema change.** No migration is expected. The stored removal kinds and handler names do not change.
- **CLAUDE.md** is updated: the paragraph on copies points at the module, and says a handler keeping such a copy does not call the removal records or the snapshot diff itself.
- **Glossary.** Create `GLOSSARY.md` with the terms this names: copy, owner, did, undid, snapshot repair, removal record.

### Behaviour that changes

- A row whose event time equals the snapshot's time exactly: today Analytics' ratings (and Social's follow flag, which is out of scope) treat it as gone; the shared repair keeps it. The module keeps it everywhere it covers.
- Notifications' unfollow runs inside the inbox like the others. It was safe outside it; this is for consistency.
- Analytics' "undid" deletes with one statement instead of load-then-remove. Same result.

## Testing Decisions

- A good test here drives the module's three operations with events and snapshots in a chosen order of arrival and asserts on the rows left, never on which internal step ran.
- **The module's own suite** runs against Postgres (the locks and set-based deletes need it), using a small test context with one plain copy and one copy with a value. It carries every protocol case once: late "did" after "undid", late "undid" after a newer "did", snapshot before a removal, snapshot after a re-do, row recorded after the snapshot, row at the same instant as the snapshot, bulk "did" with some items removed, repeat delivery, and the reported changes.
- **One concurrency test**: a "did" and an "undid" for the same member applied on two connections at once end with no row. This was listed as untested in #342.
- **Per-service tests shrink to wiring.** Each `LateEventTests` keeps one case per copy showing the handler reaches the module (an unmark that an older snapshot doesn't undo), plus the cases for what stays outside (Social's flags, Recommendations' signals and count, show and schedule events, deleted members).
- **Prior art:** the existing `LateEventTests` in Analytics, Social, Ratings and Privacy; `SnapshotRepairTests` for the pure diff; `HandledOnceTests` in Tracking for a shared persistence helper tested on a real database.
- The existing suites must pass unchanged before any test is trimmed, apart from the equal-instant case above.

## Out of Scope

- Social's follow and rating flags, and Recommendations' follow and rating signals.
- Copies of things that are not member activity (shows, schedules, profiles, plans).
- The inbox, the deleted-member record and member deletion handlers.
- Any change to events or snapshots as their owners publish them.
- Removing the legacy inbox-row reads added in #342 (separate, once no deployment runs the older build).

## Further Notes

- Do it one copy at a time behind green tests: watches first (four services, nearly identical), then follows, then Analytics' ratings.
- The interface is deliberately not fixed here. If two shapes look plausible (a described copy passed to free functions, or an object per copy), design it twice and pick the one where the Ratings and Recommendations handlers come out shortest.
- Evidence and line references are in the architecture review of 30 November 2026.
