---
type: knowledge
title: TvTracker repository structure and implementation conventions
description: Captures the repository's architecture, build paths and service-specific implementation rules observed in source and documentation.
resource: tvtracker
tags:
  - dotnet
  - aspire
  - microservices
  - blazor
timestamp: 2026-12-15T09:40:20+02:00
---

# Summary

TvTracker is a .NET 10 and Aspire TV-tracking application with separate PostgreSQL-backed services, a shared Blazor UI, a MAUI host and RabbitMQ integration events.

# Decision log

- **Decision:** Keep service ownership and persistence boundaries separated.
  **Why:** The AppHost wires one database per service, and source and documentation require changes to stay inside the owning Data/API/worker projects.
  **Impact:** Cross-service changes use integration events, inbox/outbox records and explicit copies rather than shared database access.

- **Decision:** Keep domain algorithms outside API endpoints and worker orchestration.
  **Why:** Search, mix and insights behavior has dedicated modules with unit-testable rules.
  **Impact:** API and worker code should load facts or input, delegate calculations, then write or shape the result.

- **Decision:** Use source timestamps and removal tombstones for copied member activity.
  **Why:** RabbitMQ delivery can be late or duplicate, and an older event must not overwrite newer state or restore deleted state.
  **Impact:** Copy handlers preserve event/snapshot time, reject stale events and use `Removals` for undo operations.

- **Decision:** Treat privacy, erasure and exports as required surfaces of member-owned data.
  **Why:** Repository tests discover member columns through data models and verify deletion and export behavior.
  **Impact:** A new member-owned table requires handler, export and test coverage together.

# Alternatives considered

- Shared database access was excluded because the repository has separate service databases and source explicitly prohibits services reading another service's tables.
- Direct HTTP calls for shared catalog/tracking state were excluded for established Tracking and Ratings behavior; Catalog owns those member records directly.

# Follow-up

- Confirm whether Android and iOS build prerequisites belong in future Copilot guidance when mobile-specific work begins.
- Keep README feature and feature-flag tables synchronized when adding or changing flags.
