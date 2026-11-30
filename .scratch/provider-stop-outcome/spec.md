# One outcome for stopping a subscription at its provider: spec

Status: ready-for-agent

From the architecture review of 30 November 2026, candidate 2. Mostly a refactor; the two places where behaviour
changes are listed under "Behaviour that changes".

## Problem Statement

When the app ends a subscription itself (a full refund, a deleted account), it has to tell the payment provider to
stop it, or the provider renews it and charges someone who has no plan here.

Three parts of the payments code ask a provider to do something and each decides for itself what the answer meant:

- The background stopper reads the HTTP status of the failure: 404 or 410 means "already stopped", 400, 409 or 422
  means "refused, don't ask again", anything else means "try later". Those codes are facts about Stripe's and Polar's
  wire formats, guessed, and written in a class that is supposed to know nothing about either.
- The account-deletion handler treats every failure the same, so a subscription the provider has already ended
  (a 404) is queued to be stopped again.
- The member-facing cancel and resume endpoints treat every failure as "the provider didn't answer".

The stopper also has to build a made-up subscription record with empty fields, because the provider's cancel call
takes a whole subscription when it only reads the provider's id for it.

Nobody has yet confirmed what Stripe and Polar actually answer for an already-cancelled subscription. When someone
does, the fix today is in the stopper, not in the provider it concerns, and the deletion handler would still
disagree.

## Solution

Asking a provider to stop a subscription returns one of three outcomes: stopped, refused, or failed. Each provider
decides which, from its own answers. The stopper and the deletion handler act on the outcome and no longer look at
HTTP statuses or exceptions. The call takes the provider's subscription id, so no record has to be invented.

## User Stories

1. As a maintainer, I want each provider to say what its own answers mean, so that a finding from Polar's sandbox changes Polar's code only.
2. As a maintainer, I want the stopper to contain no HTTP status codes, so that it reads as scheduling and retrying and nothing else.
3. As a maintainer, I want account deletion and the stopper to agree on what "already stopped" is, so that a subscription the provider has ended isn't queued for nothing.
4. As a maintainer, I want to stop a subscription by the provider's id for it, so that no fake record is built to make the call.
5. As a maintainer adding a third provider, I want the stop outcome to be part of what I must implement, so that I can't forget to say what "refused" looks like.
6. As an operator, I want a stop the provider refuses outright dropped with one clear error, so that the log tells me to check it by hand (unchanged).
7. As an operator, I want a stop that fails for a passing reason retried with growing gaps and given up after thirty days (unchanged).
8. As an operator, I want a wrong or missing provider key to count as "failed, try later" and not "refused", so that fixing the key lets the queue drain.
9. As an operator, I want a provider that is not set up here to count as "failed" from both callers (unchanged since #342).
10. As a refunded member, I want my subscription stopped at the provider even if the first attempt didn't get through, so that I'm not charged again (unchanged).
11. As a member deleting my account, I want my records removed whether or not the provider answered, so that deletion doesn't wait on a third party (unchanged).
12. As a member cancelling or resuming from settings, I want the same message as today when the provider can't be reached (unchanged).
13. As a tester, I want a fake provider that returns each outcome directly, so that tests don't throw HTTP exceptions to simulate one.

## Implementation Decisions

- **The provider interface gains a stop operation** that takes the provider's subscription id and returns stopped, refused or failed, with the provider's message for the last two. It does not throw for an answer from the provider; cancellation of the request still propagates.
- **Each provider adapter maps its own answers.** Starting point, the same for Stripe and Polar until checked: 404 and 410 are stopped; 400, 409 and 422 are refused; everything else, including 401, 403, 429, 5xx, timeouts and a missing key, is failed. The mapping lives in the adapter, with a comment that it is unverified, and may differ between the two once it is checked.
- **The test provider** (used when nothing real is configured) returns stopped.
- **"Cancel at period end" and "resume" keep their present shape.** They are member-initiated, synchronous and reported as a 502 on any failure; they do not need three outcomes. The existing cancel call loses its "now" flag, since ending now is the new operation.
- **The stopper** calls the stop operation and keeps what it owns: which stops are due, retry timing, the alarm threshold, giving up after thirty days, the "renewed meanwhile" error, and carrying on when another copy of the service removed the row first. Its outcome type and status handling go.
- **The deletion handler** calls the same operation for each running subscription: stopped needs nothing more, refused is logged as an error and not queued, failed (or no such provider set up) is queued as today.
- **The shared wire helper** keeps turning unsuccessful answers into errors that carry the status; only the adapters catch them.
- **No schema change.** The queue table is untouched.
- **Docs.** The README's payments section and the deploy checklist's test-purchase step say where the mapping is and that it wants confirming in each provider's sandbox.

### Behaviour that changes

- Account deletion: a subscription the provider says is already gone (404, 410) is no longer queued for a retry.
- Account deletion: a subscription the provider refuses outright is logged as an error and not queued. Today it is queued, then dropped by the stopper on its first try with the same error.

## Testing Decisions

- A good test here sets what the provider answers and asserts what is left in the queue, what was asked of the provider and what happened to the member's records. It does not assert on exceptions or log text.
- **Adapter mapping, unit tests** for Stripe and Polar: a canned HTTP answer for each status class goes in, the outcome comes out. Prior art: the existing provider tests in the Financials unit tests that feed canned webhook bodies and fake HTTP answers.
- **Stopper and deletion, integration tests** on Postgres, through the stopper's "stop what is due" entry point and the deletion handler, with the fake provider returning each outcome. The existing cases stay (retried until it works, refused is dropped, given up after thirty days, renewed meanwhile is still stopped, provider not set up is queued); they stop simulating outcomes by throwing HTTP exceptions. New cases: deletion with an already-gone subscription queues nothing; deletion with a refusal queues nothing and removes the records.
- **Cancel and resume endpoint tests** stay as they are.
- Prior art: the payment-paths integration tests and their recording provider.

## Out of Scope

- Confirming the real status codes in Stripe's and Polar's sandboxes. This spec makes that a one-adapter change; it does not do it.
- Refunding a renewal the provider charged before the stop got through. It stays a manual step flagged by an error.
- Reading refund and dispute webhooks, including Polar's unpublished refund fields.
- Claiming queue rows so that two copies of the service never ask twice.
- Whether a renewed-meanwhile subscription should be stopped or left running: decided in #342 (stopped), not reopened here.

## Further Notes

- Small and self-contained: one interface change, two adapters, two callers, one fake. A good first one to take before the member-activity copy module.
- Three adapters exist (Stripe, Polar, the test provider), so the seam is real.
- Evidence and line references are in the architecture review of 30 November 2026.
