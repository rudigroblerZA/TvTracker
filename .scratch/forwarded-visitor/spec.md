# One module that knows who the visitor is: spec

Status: ready-for-agent

From the architecture review of 30 November 2026, candidate 3. A refactor with a new test surface; no behaviour is
meant to change.

## Problem Statement

Anonymous visitors are rate limited by their address. A visitor's request reaches a service through several hops
(the front door, then the web app or the mobile gateway, then the service), so each hop has to pass the visitor's
address on and the service has to know which part of what it receives to believe.

That convention ("the hop in front of the services names the visitor in `X-Forwarded-For`; only the last entry is
believed; the header counts only from the private network") is written out in nine places across four processes:
the front door's configuration, the web app's forwarded-header setup, two places in the web app that set the header
by hand, the shared UI's client that sets it on every call, the mobile gateway's transform, the rate limiter that
reads it, Catalog's search limiter that depends on that reading, and the AppHost setting that switches trust on.
The rule itself exists only in comments.

It has already gone wrong once in a way nobody noticed until a review: behind the front door every anonymous
visitor counted as one, and #338 had to fix it twice, once in the web app and once in the gateway. Nothing tests the
sending side, and the reading side is only reachable through the rate limiter.

## Solution

One small module, shared by every process, owns the convention in both directions: it names the visitor on a
request about to be sent, and reads the visitor from a request that was received. The web app, the mobile gateway
and the UI's client call it to send; the rate limiters call it to read. The header's name and the "last entry" rule
appear in that module and nowhere else in the code.

A test can then send through one side and read through the other, and fail when the two stop agreeing.

## User Stories

1. As a maintainer, I want the header's name and the "last entry" rule in one module, so that changing the convention is one change.
2. As a maintainer, I want every sender to name the visitor through the same call, so that a new sender can't format it differently.
3. As a maintainer, I want the limiters to ask "who is the visitor?" and not parse a header, so that a second reader can't parse it differently.
4. As a maintainer, I want the trust rule (private network only, one hop) to sit beside the reading rule, so that the two can be read together.
5. As a maintainer adding a new entry point (another gateway, a new server-side caller in the web app), I want one obvious call, so that I don't copy a header line from elsewhere.
6. As a reviewer, I want a test that sends as each sender does and reads as the limiter does, so that "every visitor counts as one" is caught before a deploy.
7. As a reviewer, I want a test that a visitor who writes their own address into the header is not believed, so that the limit can't be dodged.
8. As an operator, I want two anonymous visitors behind one front door limited separately (unchanged since #338).
9. As an operator, I want direct connections in development to keep working with the header ignored (unchanged).
10. As a signed-in member, I want to be limited by my account, not my address (unchanged).
11. As another service calling with a service account, I want to stay in the shared service bucket (unchanged).
12. As a mobile user behind the front door, I want my own address used, not the front door's (unchanged).

## Implementation Decisions

- **Where it lives.** In the shared service-defaults project, which the services and the gateway already reference. The shared UI project must be able to use the sending side: either it references the same small piece, or the piece is placed where both can (decide by what the mobile app's build allows; the MAUI client has no visitor address to send and must not pull in server-only dependencies).
- **Two operations.** Name the visitor on an outgoing request, given their address; read the visitor's address from an incoming request, or nothing when it names none.
- **The trust setup stays in the web app**, where the forwarded-headers middleware is configured, but the facts it encodes (one hop, private networks) move beside the reading rule or are referenced from it, so the comment that explains the convention is in one place.
- **Senders become callers:** the two hand-set headers in the web app, the UI's client base, and the mobile gateway's transform (which keeps its "don't add one when the front door already did" rule, expressed through the module).
- **Readers become callers:** the rate limiter's partition key. Catalog's search limiter keeps using the partition key.
- **The front door's configuration is not code** and stays as it is; the module's documentation names the two lines it depends on, and the deploy checklist keeps its one manual check.
- **No behaviour change** is intended. Partition keys keep their present format, since they key in-memory limiter state only.

## Testing Decisions

- A good test here builds a request the way a sender does and asks the reader who the visitor is; it does not assert on header strings.
- **Round trip, unit tests:** each sender's path through the module, read back by the reading side; a forged earlier entry is ignored; no header gives no visitor; an unparsable value gives no visitor; IPv6 works.
- **Partition key tests:** signed-in member, service account, anonymous with a visitor, anonymous without. Prior art: the rate-limiting tests in the service-defaults or Catalog unit tests, and the two-visitors-behind-one-address check described in the README's "Before production".
- **Gateway rule:** with a visitor already named, the gateway adds nothing; without, it names the peer.
- The existing limiter tests must pass unchanged.

## Out of Scope

- Changing the convention itself (for example to the standard `Forwarded` header, or to more than one trusted hop).
- The share-card route answering 404 when rate limited.
- Limits per plan, and what the limits are.
- The front door's configuration.

## Further Notes

- Small: one module, four call sites changed, one new test file. The value is the round-trip test more than the lines removed.
- If the UI project cannot share the module without dragging server dependencies into the mobile app, keep the sending side as a tiny standalone piece and have the test cover both; do not duplicate the header name.
