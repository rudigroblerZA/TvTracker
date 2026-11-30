# Declare a service once in the AppHost: spec

Status: needs-triage

From the architecture review of 30 November 2026, candidate 5, rated speculative there. Written up so the decision
can be made; not ready to hand to an agent until someone agrees it is worth doing.

## Problem Statement

The AppHost describes the whole system: 14 projects, their databases, the event bus, identity, the gateway, the web
app, and everything a deployment needs. It is 885 lines, has changed 42 times in three weeks, and has no tests.

Facts about a service are spread through it. Adding a service, or giving one a new trait, means remembering to edit
several separate lists:

- the services Identity asks for a member's data export;
- the routes and references of the mobile gateway;
- the references of the web app;
- the services the catalog sync waits for because they consume its events;
- the services allowed to be called with the internal service account;
- the services that are given the list of admins;
- and, outside the AppHost, the list of clients in the shared UI.

Missing one is not a build error. It shows up later as a missing export, an unreachable route, an event published
before its queue exists, or an admin page that refuses an admin. The same settings are also repeated per service
(the identity address 13 times, the health check 12 times).

## Solution

Each service is declared once, with its traits: has a database, consumes events, exports member data, has admin
pages, is reachable through the gateway and the web app, may be called by other services. The lists above are then
built from the declarations, so a service with a trait is in every list that trait implies.

## User Stories

1. As a maintainer adding a service, I want to declare it in one place, so that it appears in the gateway, the web app and every list its traits imply.
2. As a maintainer giving a service admin pages, I want to add one trait, so that it receives the admin list without my finding the loop.
3. As a maintainer giving a service member data, I want one trait to add it to Identity's export, so that the privacy tests and the running system agree.
4. As a maintainer adding an event consumer, I want it waited for automatically, so that a first start doesn't drop an event.
5. As a maintainer, I want the settings every service gets (identity address, health check, flags, telemetry) applied by the declaration, so that they are not repeated.
6. As a maintainer, I want a service's own special settings to stay visible next to its declaration, so that nothing real is hidden in a helper.
7. As a reviewer, I want a test that lists each service's traits and what follows from them, so that a forgotten list fails a build.
8. As an operator, I want the published compose file to be the same before and after (unchanged).
9. As a developer, I want `dotnet run` on the AppHost to start the same resources with the same names and ports (unchanged).

## Implementation Decisions

- **A declaration helper** inside the AppHost project: name, project, and traits. It applies the common settings and records the traits.
- **Derived lists** replace the hand-written ones: export sources for Identity, gateway and web app references, sync waits, internal-caller audience, admin list recipients.
- **Per-service configuration stays where it is**, attached to the declared resource. The helper covers only what is common or derivable.
- **Resource names, ports, environment variable names and the order of waits do not change.** The published output is the contract with the deployment scripts.
- **The UI's client list** is outside the AppHost; this spec does not unify it, but the test below can check the two agree.

## Testing Decisions

- A good test here builds the AppHost's model and asserts on relationships (this service is referenced by the gateway; that one receives the admin list), not on the helper's internals.
- **A model test** using Aspire's testing support: every service with a trait is in each list the trait implies; every service has a health check and the identity address.
- **A publish comparison, once:** generate the compose file before and after the change and diff them; the diff must be empty or explained line by line.
- **Prior art:** none; the AppHost has no tests today, which is part of the cost of this work.

## Out of Scope

- Splitting the AppHost into several files by area (worth considering separately, and cheaper).
- Changing what is deployed, memory limits, parameters or secrets.
- The per-service `Program.cs` files.

## Further Notes

- Why speculative: the per-service configuration is real, so the file stays long; the gain is that a forgotten list becomes impossible, and that a first test exists.
- A cheaper first step that captures most of the value: keep the file as it is and add the model test alone, asserting the relationships. If that test is easy to write and catches the mistakes, the helper may not be needed.
- Open question for triage: has a forgotten list actually caused a bug here? If not, do only the test.
