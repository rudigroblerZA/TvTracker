# TvTracker repository instructions

## Build and run

- Run the complete local stack with `dotnet run --project src/TvTracker.AppHost`.
  It uses Docker or Podman for PostgreSQL/pgvector, Redis, RabbitMQ, Keycloak, flagd and optional model runner resources.
  Development sign-in: `demo/demo`; app administrator: `admin/admin`.
- Restore pinned tools with `dotnet tool restore`. This installs the pinned `dotnet-ef` and `dotnet-reportgenerator` versions.
- Run the CI-style release build with `dotnet build TvTracker.slnx -c Release -p:TvTrackerEnforceWarnings=true`.
  CI does not build `src/Clients/MobileApp`; it builds `src/TvTracker.AppHost` and `src/Tools/Catalog.ImportCli` and `src/Tools/TvTracker.LoadGen`.
- Run the CI whitespace check with `dotnet format whitespace . --folder --verify-no-changes`.
- For a migration:
  `dotnet ef migrations add <Name> --project src/Services/<Service>/<Service>.Data --output-dir Migrations`
- `Directory.Build.props` enables nullable reference types, latest recommended analyzers and build-time code style checks.
  CI treats all warnings as errors and NuGet audit warnings as errors.

## Tests

Test projects use xUnit v3 on Microsoft.Testing.Platform. `dotnet test` accepts a project directory or test project, for example:

```bash
dotnet test tests/Social.IntegrationTests -c Release
```

Unit tests need no external services. Integration tests use Testcontainers for their own PostgreSQL databases; `EventBus.IntegrationTests` also uses RabbitMQ. Each test class receives an isolated migrated database.

Run one test class or method from a built executable:

```bash
tests/Social.IntegrationTests/bin/Release/net10.0/Social.IntegrationTests -class "*PredictionsApiTests"
tests/Social.IntegrationTests/bin/Release/net10.0/Social.IntegrationTests -method "*name_of_test*"
```

UI behavior is tested with bUnit in `tests/UI.UnitTests`. CI runs every `tests/*/*.csproj`, writes Cobertura coverage, merges it with ReportGenerator and enforces the line-coverage floor in `.github/workflows/ci.yml`.

## Architecture

TvTracker is a .NET 10 and Aspire application composed of independently owned services:

- Catalog owns shows, episodes, cast, member follows, watches, lists, ratings, comments, votes and moderation.
- Identity owns profiles and plan state; Keycloak owns sign-in and password recovery.
- Social owns follows, feed activity, groups and pick rounds.
- Notifications owns digests and notification delivery.
- Analytics owns copies used for insights and recommendations; the insights worker recomputes results.
- Financials owns plans, payments, affiliates and financial reporting.

The AppHost at `src/TvTracker.AppHost` defines infrastructure, service resources and local publishing. It supplies separate databases: `identitydb`, `catalogdb`, `financialsdb`, `notificationsdb`, `analyticsdb` and `socialdb`. Services communicate through integration events over RabbitMQ and persist an outbox/inbox; they do not read each other's database tables.

`src/Clients/TvTracker.UI` contains every shared Razor page and component. `src/Clients/WebApp` is the Blazor host and `src/Clients/MobileApp` is the MAUI Blazor Hybrid host. Mobile requests go through `src/ApiGateways/Mobile.Bff`; UI HTTP access is organized under `ApiClients`.

The catalog's domain modules are deliberately separated:

- `src/Services/Catalog/Catalog.Search` contains title, semantic and combined search ordering/paging.
- `src/Services/Catalog/Catalog.Mixes` contains Blend and Mixtape rules and show selection.
- `src/TvTracker.InsightsEngine` contains pure per-show and per-viewer insight rules, result types and recommendation/taste matching rules.
- `src/Services/Catalog/Catalog.Embeddings` owns embedding-provider setup and model handling.

Search, mix, and insight API endpoints should only validate input and shape responses; put matching, ranking and threshold changes in the corresponding engine module and cover them with unit tests.

## Repository conventions

- Keep C# and Razor source files UTF-8 BOM encoded. Keep generated EF migration files exactly as `dotnet ef` generates them.
- Service models, `DbContext`, design-time factories and migrations live in `src/Services/<Service>/<Service>.Data`, not in the API project. A service's API or worker may reference only its own Data project.
- `BannedSymbols.txt` rejects `DateTime.UtcNow` and `new HttpClient(...)` outside permitted exceptions. Use injected `TimeProvider` and `IHttpClientFactory`.
- Add integration-event handlers that change a database through `db.HandleOnceAsync(e, handler, apply, ct)`. Keep `apply` to database work. Do not add separate processed/marked/save calls.
- Event timestamps and snapshot timestamps control stale-copy repair. Preserve `AsOfUtc`, `StatusAsOfUtc`, `RatedAtUtc`, `RecordedAtUtc`, `FollowedAtUtc`, `FollowAsOfUtc`, `StarsAsOfUtc`, or the equivalent for a new copy. Use `SnapshotRepair.Of` for owner snapshots and stamp copied rows with event or snapshot time, never the copying service's clock.
- For copies that can be undone, use `Removals`/`UseRemovals()` and mark both removal and restoration behavior. Event reordering must not restore a deleted row.
- Integration events for a member implement `IAboutMember`. A `UserDeletedIntegrationEvent` handler must call `MarkErasedAsync` before deleting member data so later events cannot recreate it.
- Member-owned tables must be covered in `UserDeletedIntegrationEvent` handling, the service's `GET api/v1/me/export`, and privacy tests.
- Catalog owns member tracking and ratings in `catalogdb`; do not create new Tracking or Ratings services or copies for member watches, follows or ratings.
- Analytics recommendations read member signals from the copied `user_follows`, `user_episode_watches` and `user_show_ratings` rows. Mark recommendation work due through `MarkRecommendationsDueAsync` or `MarkAllRecommendationsDueAsync` inside the event handler's `apply`.
- Feature flags are constants in `src/TvTracker.ServiceDefaults/FeatureFlags.cs` and entries in `src/TvTracker.AppHost/Flags/flagd.json`. Flags enabled by default must also be in `FeatureFlags.OnByDefault`; `FlagDefaultsTests` verifies both sources.
- Plan limits go through `IUserPlans.AllowanceAsync(http)` and `PlanRefusal.Problem(...)`; an endpoint must not read plan copies or the `plans` flag directly.
- Read `README.md` for detailed feature behavior and configuration. Search specific sections rather than loading it wholesale.

