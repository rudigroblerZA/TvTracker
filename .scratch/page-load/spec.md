# A page-load module for the UI: spec

Status: ready-for-agent

From the architecture review of 30 November 2026, candidate 4. A refactor of the shared UI (used by the web app and
the mobile app); pages should look and behave as they do now.

## Problem Statement

Almost every page does the same thing when it opens or when the member changes a filter: call a service, show a
loading state, and then either render the answer, show what went wrong, or ask the member to sign in. Many pages
also have to ignore an answer that arrives after a newer request was made (a search typed quickly, a filter changed
twice).

That one concept is written out in each page. 92 pages carry 141 catch blocks; 131 have the identical filter
(a failed request or "sign-in required"), and about 120 set the error message the same way. Pages that guard against
stale answers each keep their own counter and compare it by hand, and pages that should but don't are not easy to
spot.

The cost: a change to how failures are shown (a retry button, a different message when offline, the sign-in prompt)
means editing every page; a page that forgets the guard shows the wrong results; and there are no page-level tests,
because there is nothing smaller than a whole page to test this behaviour through.

## Solution

One module owns "load something for a page": it runs the call, tracks loading, turns a failure into the message the
UI already shows, drops an answer that is no longer the latest, and knows when sign-in is needed. A page hands it
the call and renders what it gets back. A matching piece of markup shows the loading, failed and sign-in states the
same way everywhere, for pages that don't need their own.

## User Stories

1. As a maintainer, I want the catch-and-describe block written once, so that changing how a failure is shown is one change.
2. As a maintainer, I want stale answers dropped by the module, so that no page keeps a counter.
3. As a maintainer writing a new page, I want to hand over a call and render the result, so that I can't forget the failure or sign-in case.
4. As a maintainer, I want a page that loads several things to load each independently, so that one failing doesn't blank the others (where pages do this today).
5. As a maintainer, I want actions (follow, rate, save) to use the same failure handling as loads, so that a button's error reads like a page's.
6. As a maintainer, I want the module to say nothing about layout, so that a page with its own loading skeleton keeps it.
7. As a reviewer, I want the stale-answer rule tested once without rendering a page, so that it is actually covered.
8. As a reviewer, I want a page that still catches these exceptions itself to stand out, so that stragglers are easy to find.
9. As a member, I want a search I typed quickly to show results for what I typed last (unchanged where guarded; fixed where a page forgot).
10. As a member, I want the same wording for the same failure on every page (unchanged).
11. As a member who is signed out, I want to be asked to sign in where a page needs it (unchanged).
12. As a member who is rate limited, I want the "try again in N seconds" message as now (unchanged).
13. As a mobile user offline, I want cached content and offline messages to behave as now (unchanged).
14. As a member, I want leaving a page mid-load to cause no error (unchanged).

## Implementation Decisions

- **Where it lives.** In the shared UI project's services, beside the client base and the error-describing helper it uses.
- **What it holds per load:** whether it is loading, the value once loaded, the failure message if any, and whether sign-in is needed. It exposes "load" (run this call; the latest call wins) and "run" for actions that return nothing.
- **It reuses the existing error description** and retry-after reading; it does not introduce new wording.
- **It catches exactly what pages catch today:** a failed request and "sign-in required". Anything else still surfaces as a bug. Cancellation when the page is disposed is swallowed.
- **Re-render** is the page's job: the module raises a change notification or returns when done, matching how pages call `StateHasChanged` now. It does not depend on a component base class, so it can be unit-tested as a plain class.
- **A small shared component** renders the standard loading, failed and sign-in states around a page's content. Using it is optional.
- **Migration is page by page.** Start with pages that have a stale-answer counter (search, the financial pages, anything with filters), then the simplest single-load pages, then the rest. A page is converted whole, never half.
- **The typed clients stay as they are.** They are shallow, but removing them would spread addresses and cache flags across the pages.
- **No new dependency** unless component-level tests are wanted; see below.

## Testing Decisions

- A good test here gives the module calls that complete in a chosen order, or fail, and asserts on the state a page would render. It does not render markup.
- **Unit tests for the module:** success; failure gives the described message; sign-in required is flagged, not described as an error; two loads where the first finishes last leave the second's value; a failure from a superseded load is ignored; a load after a failure clears the message; cancellation leaves no error; rate-limited failure carries the retry wording.
- **Prior art:** the UI unit tests that exercise plain classes from the shared UI project (the retry-after tests, the tonight planner tests).
- **No component tests in this spec.** The project has no component-testing library; adding one is a separate decision. The shared state component is thin enough to check by running the app.
- **By hand, once per migrated batch:** open the pages, break the network, sign out, type quickly in a search.

## Out of Scope

- Changing any message, layout or loading skeleton.
- Offline caching and the mobile app's sync queue.
- The typed clients and the models file.
- A component-testing library.
- Global error boundaries for unexpected exceptions.

## Further Notes

- Large by count (92 pages) but mechanical after the first few; convert in batches of about ten so each change is reviewable.
- Before starting, list the pages whose catch blocks do something extra (roll back optimistic state, keep stale content on screen, show a specific message). Those are the real interface requirements; the module must fit them, not the other way round.
- Stop and reconsider if more than a handful of pages need an escape hatch: that would mean the variation is real and the module is the wrong shape.
