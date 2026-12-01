using System.Net.Http.Json;
using Aspire.Hosting.Dotnet;
using Microsoft.Extensions.Configuration;

var builder = DistributedApplication.CreateBuilder(args);

// White label: the app's name in the UI, page titles and the text services write ("★ 4.5 from 12 <name> users").
// Passed to the web app and the services that put it in text; the phone has its own (MobileSettings.AppName).
var appName = builder.Configuration["Branding:AppName"] is { Length: > 0 } configuredName ? configuredName : "TV Tracker";

// Secrets are Aspire secret parameters (Parameters:<name>: locally the AppHost's user secrets, set with `aspire secret
// set`; else environment variables, or azd's environment secrets in a deployment). Running locally, one that isn't set
// takes its development value, which matches Realms/tvtracker-realm.json; a publish never carries those, so a
// deployment has to be given every one. Identity.API puts them into Keycloak's realm on start (client secrets:
// RealmSecretsSeeder; the app admin's password: AdminAccountSeeder), so a realm imported from the file doesn't keep the
// development values.
IResourceBuilder<ParameterResource> Secret(string name, string developmentValue)
{
    if (!builder.ExecutionContext.IsPublishMode && string.IsNullOrEmpty(builder.Configuration[$"Parameters:{name}"]))
    {
        builder.Configuration[$"Parameters:{name}"] = developmentValue;
    }
    return builder.AddParameter(name, secret: true);
}

// A service of ours, run from its project file (the path is from this folder; the project file lists the same ones, so
// that building the AppHost builds them).
IResourceBuilder<DotnetProjectResource> Project(string name, string path) => builder.AddDotnetProject(name, path);

// Where a publish goes: one machine running Docker Compose. `aspire publish` writes a compose file and an .env of the
// parameters it needs (README, Deploying). Running locally, this does nothing.
var compose = builder.AddDockerComposeEnvironment("tvtracker");
var publishing = builder.ExecutionContext.IsPublishMode;

// ---------------------------------------------------------------------------
// Infrastructure (containers; Docker or Podman must be running)
// ---------------------------------------------------------------------------

// The pgvector image is Postgres plus the vector extension, for semantic search. Same major version and Debian release
// (trixie, whose collation version existing databases were created with) as Aspire's default postgres image.
var postgres = builder.AddPostgres("postgres")
    .WithImage("pgvector/pgvector", "0.8.7-pg18-trixie")
    // While developing: a REPL command on the resource, a signed-in psql in the dashboard's terminal dock (a preview
    // feature of Aspire). Whoever can use the dashboard gets it, as the superuser: keep the dashboard to yourself.
    .WithRepl()
    .WithLifetime(ContainerLifetime.Persistent);
// Same volume WithDataVolume would create, but mounted where Postgres 18 keeps its data: WithDataVolume picks the path
// from the image tag, and doesn't recognise pgvector's tags as Postgres 18.
postgres.WithVolume(VolumeNameGenerator.Generate(postgres, "data"), "/var/lib/postgresql");

// One database per service: no service reads another's tables.
var identityDb = postgres.AddDatabase("identitydb");
var catalogDb = postgres.AddDatabase("catalogdb");
var trackingDb = postgres.AddDatabase("trackingdb");
var ratingsDb = postgres.AddDatabase("ratingsdb");
var researchDb = postgres.AddDatabase("researchdb");
var financialsDb = postgres.AddDatabase("financialsdb");
var recommendationsDb = postgres.AddDatabase("recommendationsdb");
var notificationsDb = postgres.AddDatabase("notificationsdb");
var analyticsDb = postgres.AddDatabase("analyticsdb");
var socialDb = postgres.AddDatabase("socialdb");

// Redis holds the web app's server-side tokens and the keys that protect its sign-in cookie, so it keeps its data
// across restarts: without the volume, restarting Redis signs everyone out.
// WithRepl: as for Postgres, a signed-in redis-cli.
var redis = builder.AddRedis("redis").WithDataVolume().WithRepl();

// The queues are durable (events waiting to be handled, retries, dead letters); the volume is what keeps them when
// the broker's container is replaced.
var eventBus = builder.AddRabbitMQ("eventbus")
    .WithDataVolume()
    .WithManagementPlugin()
    .WithLifetime(ContainerLifetime.Persistent);

// Keycloak: sign-up, sign-in, password reset, external logins. The "tvtracker" realm is imported from ./Realms
// on first start. It listens on a fixed port (8080) so token issuers stay the same for the web app, the services
// and the Android emulator (10.0.2.2:8080). Admin console: http://localhost:8080 (admin / the parameter below).
var keycloakAdminPassword = Secret("keycloak-admin-password", "admin");

var keycloak = builder.AddContainer("keycloak", "quay.io/keycloak/keycloak", "26.4")
    // Locally, development mode on its own file database. Published, production mode on Postgres (see Deployment below).
    .WithArgs(publishing ? "start" : "start-dev", "--import-realm")
    .WithEnvironment("KC_BOOTSTRAP_ADMIN_USERNAME", "admin")
    .WithEnvironment("KC_BOOTSTRAP_ADMIN_PASSWORD", keycloakAdminPassword)
    .WithEnvironment("KC_HEALTH_ENABLED", "true")
    // The web app can proxy the login pages (WebApp:PublicUrl below); Keycloak builds their links from X-Forwarded-*.
    .WithEnvironment("KC_PROXY_HEADERS", "xforwarded")
    .WithVolume("tvtracker-keycloak-data", "/opt/keycloak/data")
    .WithBindMount("./Realms", "/opt/keycloak/data/import", isReadOnly: true)
    // The sign-in pages in the app's colours (Themes/tvtracker/login): the realm's login theme, which the realm file
    // names and Identity.API sets on a realm imported before there was one (RealmSecretsSeeder).
    .WithBindMount("./Themes", "/opt/keycloak/themes", isReadOnly: true)
    .WithHttpEndpoint(port: 8080, targetPort: 8080, name: "http")
    .WithHttpEndpoint(targetPort: 9000, name: "management")
    .WithHttpHealthCheck("/health/ready", endpointName: "management")
    .WithLifetime(ContainerLifetime.Persistent);

var keycloakUrl = keycloak.GetEndpoint("http");

// flagd: the OpenFeature flag server, reading ./Flags/flagd.json and picking up edits to it while running. Services
// and the web app evaluate flags through the OpenFeature SDK (flagd provider, ConnectionStrings:flagd); the mobile
// app through the BFF's /features route, over OFREP. Nothing waits for it: with flagd down, flags take their defaults.
// Flags/overrides.json is a second source, written by the flags page (Identity.API); for a key in both, flagd uses the
// later source. It isn't checked in, so it's created empty when missing.
var flagsDirectory = Path.Combine(builder.AppHostDirectory, "Flags");
var flagOverrides = Path.Combine(flagsDirectory, "overrides.json");
if (!builder.ExecutionContext.IsPublishMode && !File.Exists(flagOverrides))
{
    File.WriteAllText(flagOverrides, "{ \"flags\": {} }\n");
}
var flagd = builder.AddFlagd("flagd")
    .WithBindFileSync("./Flags/")
    .WithArgs("--uri", "file:./flags/overrides.json")
    .WithLifetime(ContainerLifetime.Persistent);

// The Keycloak clients' secrets and the app admin's password (see Secret above).
var webClientSecret = Secret("web-client-secret", "tvtracker-web-dev-secret");
var identityAdminClientSecret = Secret("identity-admin-client-secret", "tvtracker-identity-admin-dev-secret");
var appAdminPassword = Secret("app-admin-password", "admin");
// The internal client other services sign in as to call the sync worker's imports, replay and overrides.
var internalClientSecret = Secret("internal-client-secret", "tvtracker-internal-dev-secret");

// ---------------------------------------------------------------------------
// Services
// ---------------------------------------------------------------------------

var identityApi = Project("identity-api", "../Services/Identity/Identity.API/Identity.API.csproj")
    .WithReference(identityDb).WaitFor(identityDb)
    .WithReference(flagd)
    .WithReference(eventBus).WaitFor(eventBus)
    .WithEnvironment("Identity__Url", keycloakUrl)
    .WithEnvironment("Identity__AdminClientSecret", identityAdminClientSecret)
    .WithEnvironment("Keycloak__AdminUsername", "admin")
    .WithEnvironment("Keycloak__AdminPassword", keycloakAdminPassword)
    .WithEnvironment("Keycloak__ClientSecrets__tvtracker-web", webClientSecret)
    .WithEnvironment("Keycloak__ClientSecrets__tvtracker-identity-admin", identityAdminClientSecret)
    .WithEnvironment("Keycloak__ClientSecrets__tvtracker-internal", internalClientSecret)
    .WithEnvironment("Keycloak__ServiceClients__tvtracker-internal", "Internal service calls")
    // Where the flags page writes its overrides: the AppHost's folder locally; published, the folder mounted into
    // both this service and flagd (Deployment below).
    .WithEnvironment("Flags__Directory", publishing ? "/flags" : flagsDirectory)
    .WaitFor(keycloak)
    .WithHttpHealthCheck("/health");

var catalogApi = Project("catalog-api", "../Services/Catalog/Catalog.API/Catalog.API.csproj")
    .WithEnvironment("Branding__AppName", appName)
    .WithReference(catalogDb).WaitFor(catalogDb)
    .WithReference(flagd).WithReference(identityApi)
    .WithReference(redis).WaitFor(redis)
    .WithReference(eventBus).WaitFor(eventBus)
    .WithEnvironment("Identity__Url", keycloakUrl)
    .WithHttpHealthCheck("/health");

var trackingApi = Project("tracking-api", "../Services/Tracking/Tracking.API/Tracking.API.csproj")
    .WithReference(trackingDb).WaitFor(trackingDb)
    .WithReference(flagd)
    .WithReference(eventBus).WaitFor(eventBus)
    .WithReference(redis).WaitFor(redis)
    .WithEnvironment("Identity__Url", keycloakUrl)
    .WithHttpHealthCheck("/health");

var ratingsApi = Project("ratings-api", "../Services/Ratings/Ratings.API/Ratings.API.csproj")
    .WithReference(ratingsDb).WaitFor(ratingsDb)
    .WithReference(eventBus).WaitFor(eventBus)
    .WithReference(redis).WaitFor(redis)
    .WithReference(flagd)
    .WithEnvironment("Identity__Url", keycloakUrl)
    .WithHttpHealthCheck("/health");

var recommendationsApi = Project("recommendations-api", "../Services/Recommendations/Recommendations.API/Recommendations.API.csproj")
    .WithReference(recommendationsDb).WaitFor(recommendationsDb)
    .WithReference(eventBus).WaitFor(eventBus)
    .WithReference(redis).WaitFor(redis)
    .WithReference(flagd)
    .WithEnvironment("Identity__Url", keycloakUrl)
    .WithHttpHealthCheck("/health");

var notificationsApi = Project("notifications-api", "../Services/Notifications/Notifications.API/Notifications.API.csproj")
    // For the app's name as an admin set it in Settings (BrandingRefresher).
    .WithReference(identityApi)
    .WithEnvironment("Branding__AppName", appName)
    .WithReference(notificationsDb).WaitFor(notificationsDb)
    .WithReference(catalogApi)
    .WithReference(eventBus).WaitFor(eventBus)
    .WithReference(flagd)
    .WithEnvironment("Identity__Url", keycloakUrl)
    .WithHttpHealthCheck("/health");

// Analytics.API owns analyticsdb; the worker consumes catalog and rating events and computes insights hourly.
var analyticsApi = Project("analytics-api", "../Services/Analytics/Analytics.API/Analytics.API.csproj")
    .WithReference(analyticsDb).WaitFor(analyticsDb)
    .WithReference(flagd)
    .WithEnvironment("Identity__Url", keycloakUrl)
    .WithHttpHealthCheck("/health");

var analyticsWorker = Project("analytics-worker", "../Services/Analytics/Analytics.Worker/Analytics.Worker.csproj")
    // For the app's name as an admin set it in Settings (BrandingRefresher).
    .WithReference(identityApi)
    .WithEnvironment("Branding__AppName", appName)
    .WithReference(analyticsDb)
    .WithReference(eventBus).WaitFor(eventBus)
    .WaitFor(analyticsApi)
    .WithEnvironment("Identity__Url", keycloakUrl)
    .WithHttpHealthCheck("/health");

// Social.API: who follows whom, and the feed of their activity, built from tracking and rating events.
var socialApi = Project("social-api", "../Services/Social/Social.API/Social.API.csproj")
    // For the app's name as an admin set it in Settings (BrandingRefresher).
    .WithReference(identityApi)
    .WithEnvironment("Branding__AppName", appName)
    .WithReference(socialDb).WaitFor(socialDb)
    .WithReference(eventBus).WaitFor(eventBus)
    .WithReference(flagd)
    .WithEnvironment("Identity__Url", keycloakUrl)
    .WithHttpHealthCheck("/health");

// Research: moderators enrich a show from Wikidata, Wikipedia, TMDB (Research:TmdbApiKey) and pages they add, with an
// insight drafted by Model Runner's chat model; saved research is the show's trusted record, and its catalog fields
// (summary, network, premiere date) override the provider's through the sync worker.
var researchApi = Project("research-api", "../Services/Research/Research.API/Research.API.csproj")
    .WithReference(researchDb).WaitFor(researchDb)
    .WithReference(eventBus).WaitFor(eventBus)
    .WithReference(flagd).WithReference(identityApi)
    .WithReference(catalogApi)
    .WithEnvironment("Identity__Url", keycloakUrl)
    .WithHttpHealthCheck("/health");
// TMDB's key, for research sources: plain configuration locally (Research:TmdbApiKey); in a deployment the secret
// parameter tmdb-api-key, so it isn't written into the published manifest.
if (builder.Configuration["Parameters:tmdb-api-key"] is { Length: > 0 })
{
    researchApi.WithEnvironment("Research__TmdbApiKey", builder.AddParameter("tmdb-api-key", secret: true));
}
else if (!builder.ExecutionContext.IsPublishMode && builder.Configuration["Research:TmdbApiKey"] is { Length: > 0 } tmdbKey)
{
    researchApi.WithEnvironment("Research__TmdbApiKey", tmdbKey);
}

// Financials: the business's money. It sells the plans (checkout, the providers' webhooks, subscriptions and receipts)
// and tells Identity.API when a member starts or stops paying; it owns the affiliate programs, which it publishes for
// Catalog.API to build where-to-watch links from, and keeps the clicks Catalog reports and the sales the networks do;
// and it keeps the books: that income against the costs an admin enters. It asks Identity for a buyer's region and for
// the account counts, with the caller's own token, and takes part in the data export and account deletion for the
// payment records it keeps.
var financialsApi = Project("financials-api", "../Services/Financials/Financials.API/Financials.API.csproj")
    .WithReference(financialsDb).WaitFor(financialsDb)
    // Read once, at start, to bring across what payments and affiliates kept while they were Identity's and Catalog's
    // (LegacyImport); nothing else here touches those databases. Remove these two references together with
    // LegacyImport once every deployment has started Financials once and its copy has been checked.
    .WithReference(identityDb).WaitFor(identityDb).WithReference(catalogDb).WaitFor(catalogDb)
    .WithReference(flagd)
    .WithReference(eventBus).WaitFor(eventBus)
    .WithReference(identityApi)
    .WithEnvironment("Identity__Url", keycloakUrl)
    // It never says the app's name, so it needn't follow it.
    .WithEnvironment("Branding__Refresh", "false")
    .WithHttpHealthCheck("/health");

// The data export collects each service's data for the user.
// Moderators (Ratings.API's moderation page): admins and Moderation:Users. Moderation:BlockedTerms are refused in posts.
foreach (var section in new[] { "Admin:Users", "Moderation:Users", "Moderation:BlockedTerms" })
{
    foreach (var item in builder.Configuration.GetSection(section).GetChildren())
    {
        ratingsApi.WithEnvironment($"{section.Replace(":", "__")}__{item.Key}", item.Value);
        if (section != "Moderation:BlockedTerms")
        {
            researchApi.WithEnvironment($"{section.Replace(":", "__")}__{item.Key}", item.Value);
        }
    }
}

// Admin:Users (Keycloak usernames) may use the feature flags page. The app's own admin account (admin / admin in
// development, separate from Keycloak's console admin in the master realm) is in the realm file, and Identity.API
// creates it in a realm imported before it was added.
foreach (var admin in builder.Configuration.GetSection("Admin:Users").GetChildren())
{
    identityApi.WithEnvironment($"Admin__Users__{admin.Key}", admin.Value);
    // ...and Catalog.API's admin pages.
    catalogApi.WithEnvironment($"Admin__Users__{admin.Key}", admin.Value);
    // ...and the financials: the books, revenue, payment settings and the affiliate programs and report.
    financialsApi.WithEnvironment($"Admin__Users__{admin.Key}", admin.Value);
}
identityApi
    .WithEnvironment("Admin__Account__Username", "admin")
    .WithEnvironment("Admin__Account__Password", appAdminPassword);

identityApi
    .WithReference(trackingApi)
    .WithReference(ratingsApi)
    .WithReference(recommendationsApi)
    .WithReference(notificationsApi)
    .WithReference(socialApi)
    .WithReference(analyticsApi)
    .WithReference(researchApi)
    .WithReference(financialsApi);

// The sync worker publishes catalog events, so it starts once the consuming services are healthy
// (their health includes "queue bound and consuming") and Catalog.API has created the schema.
var catalogSync = Project("catalog-sync", "../Services/Catalog/Catalog.SyncWorker/Catalog.SyncWorker.csproj")
    .WithReference(catalogDb)
    .WithReference(eventBus)
    .WithReference(redis)
    .WaitFor(catalogApi)
    .WaitFor(trackingApi)
    .WaitFor(recommendationsApi)
    .WaitFor(notificationsApi)
    .WaitFor(analyticsWorker)
    .WaitFor(socialApi)
    .WithEnvironment("Identity__Url", keycloakUrl)
    .WithHttpHealthCheck("/health");

// Where the catalog comes from: TVmaze unless the AppHost's Catalog:Provider says "wikidata" (CC0), "tvdb" (TheTVDB) or
// "mock". Catalog.API is told too, since it matches the provider's ids (history imports, character trails) by the
// shows' source; the web app is told further down, for the footer's credit.
var catalogProvider = builder.Configuration["Catalog:Provider"] is { Length: > 0 } configuredProvider ? configuredProvider.Trim().ToLowerInvariant() : null;
if (catalogProvider is not null)
{
    catalogApi.WithEnvironment("Catalog__Provider", catalogProvider);
    catalogSync.WithEnvironment("Catalog__Provider", catalogProvider);
}
// GIFs in comments, from GIPHY: its API key (locally, user secrets: Parameters:giphy-api-key). It is a browser key,
// handed to signed-in readers, since GIPHY's terms ask for its API to be called from the client. Without one there
// are no GIFs. A deployment always has the parameter, empty until there is a key (GIPHY_API_KEY).
if (builder.ExecutionContext.IsPublishMode || builder.Configuration["Parameters:giphy-api-key"] is { Length: > 0 })
{
    ratingsApi.WithEnvironment("Giphy__ApiKey", builder.AddParameter("giphy-api-key"));
}
// JustWatch's Partner API, for where to watch country by country: a secret parameter (locally, user secrets:
// Parameters:justwatch-token). The token comes with a contract with JustWatch; without one the catalog keeps its own
// guess. A deployment always has the parameter, empty until there is a token (JUSTWATCH_TOKEN).
if (builder.ExecutionContext.IsPublishMode || builder.Configuration["Parameters:justwatch-token"] is { Length: > 0 })
{
    catalogSync.WithEnvironment("JustWatch__Token", builder.AddParameter("justwatch-token", secret: true));
}
// Another address for it (JustWatch:BaseUrl), for trying the integration against a stand-in before there is a contract.
if (!builder.ExecutionContext.IsPublishMode && builder.Configuration["JustWatch:BaseUrl"] is { Length: > 0 } justWatchUrl)
{
    catalogSync.WithEnvironment("JustWatch__BaseUrl", justWatchUrl);
}
// TheTVDB needs the project's API key: a secret parameter (locally, user secrets: Parameters:tvdb-api-key), and a
// subscriber's PIN when the key is on TheTVDB's user-supported model (Parameters:tvdb-pin).
if (catalogProvider == "tvdb")
{
    catalogSync.WithEnvironment("Tvdb__ApiKey", builder.AddParameter("tvdb-api-key", secret: true));
    if (builder.Configuration["Parameters:tvdb-pin"] is { Length: > 0 })
    {
        catalogSync.WithEnvironment("Tvdb__Pin", builder.AddParameter("tvdb-pin", secret: true));
    }
}

// The sync worker's callers sign in as the internal client; the worker accepts nothing else on its internal APIs.
foreach (var caller in new[] { catalogApi, ratingsApi, researchApi, analyticsApi, analyticsWorker, socialApi })
{
    caller.WithEnvironment("Internal__ClientSecret", internalClientSecret);
}

// The embedding model for semantic search: the "Embeddings" section of the AppHost's configuration (Model, and any
// Models:{id} settings, such as a Docker Model Runner endpoint). Passed to both, since Catalog.API embeds search terms
// with the model the sync worker embedded the shows with; changing the model re-embeds the catalog.
foreach (var (key, value) in Microsoft.Extensions.Configuration.ConfigurationExtensions.AsEnumerable(builder.Configuration.GetSection("Embeddings"), makePathsRelative: true))
{
    if (value is not null)
    {
        var name = "Embeddings__" + key.Replace(":", "__");
        catalogApi.WithEnvironment(name, value);
        catalogSync.WithEnvironment(name, value);
    }
}

// Docker Model Runner serves the default embedding model (dmr/qwen3-embedding-0.6b). The AppHost runs it as a
// container (CPU; the model is kept in a volume), unless ModelRunner:Url points at one already running, such as
// Docker Desktop's (http://localhost:12434, which can use the GPU). The sync worker pulls the model on first start;
// until it's ready, search matches titles only. Not started for an in-process model: the built-in server models
// are the dmr/ ones, and a custom one says Source: Server.
var embeddingModelId = builder.Configuration["Embeddings:Model"] ?? "";
// The chat model Research drafts insights with; pulled with the dashboard's command. The
// default is small enough for a CPU (qwen3 0.6B, ~400 MB).
var chatModel = builder.Configuration["ModelRunner:ChatModel"] is { Length: > 0 } configuredChat ? configuredChat : "ai/qwen3:0.6B-Q4_K_M";
researchApi.WithEnvironment("Research__ChatModel", chatModel);
var servedModel = embeddingModelId.StartsWith("dmr/", StringComparison.Ordinal)
    || string.Equals(builder.Configuration[$"Embeddings:Models:{embeddingModelId}:Source"], "Server", StringComparison.OrdinalIgnoreCase);
if (!servedModel)
{
    // Nothing to do: Catalog.API and the sync worker run the model themselves.
}
else if (builder.Configuration["ModelRunner:Url"] is { Length: > 0 } modelRunnerUrl)
{
    var endpoint = modelRunnerUrl.TrimEnd('/') + "/engines/v1/";
    catalogApi.WithEnvironment("Embeddings__Endpoint", endpoint);
    catalogSync.WithEnvironment("Embeddings__Endpoint", endpoint);
    researchApi.WithEnvironment("Research__ChatEndpoint", endpoint);
}
else
{
    var modelRunner = builder.AddContainer("model-runner", "docker/model-runner", "v1.2.9")
        .WithHttpEndpoint(targetPort: 12434, name: "http")
        .WithVolume("tvtracker-model-runner", "/models")
        .WithHttpHealthCheck("/models")
        .WithLifetime(ContainerLifetime.Persistent);
    var endpoint = ReferenceExpression.Create($"{modelRunner.GetEndpoint("http")}/engines/v1/");
    catalogApi.WithEnvironment("Embeddings__Endpoint", endpoint).WaitFor(modelRunner);
    catalogSync.WithEnvironment("Embeddings__Endpoint", endpoint).WaitFor(modelRunner);
    researchApi.WithEnvironment("Research__ChatEndpoint", endpoint);

    // Model Runner serves only the embedding model until a chat model is pulled: this adds a "Pull <model>" command to
    // the model-runner resource on the dashboard (Model Runner's own pull API, which the sync worker also uses).
    modelRunner.WithHttpCommand("/models/create", $"Pull {chatModel}", commandName: "pull-chat-model",
        commandOptions: new HttpCommandOptions
        {
            Method = HttpMethod.Post,
            Description = $"Pulls {chatModel} for drafting research insights. Large models take minutes.",
            IconName = "ArrowDownload",
            PrepareRequest = context =>
            {
                context.Request.Content = JsonContent.Create(new { from = chatModel });
                return Task.CompletedTask;
            }
        });
}

// Search asks the sync worker to import matches from the provider. Until the worker is up, search uses what the catalog has.
catalogApi.WithReference(catalogSync);

// Moderators' accepted corrections, and saved research, are applied to the catalog by the sync worker.
ratingsApi.WithReference(catalogSync);
// Favourite-character votes are checked against the show's cast.
ratingsApi.WithReference(catalogApi);
researchApi.WithReference(catalogSync);

// The ops dashboard (/ops on Catalog.API) includes Analytics' and Research's stats.
catalogApi.WithReference(analyticsApi);
// Taste Match: Analytics asks the catalog, which has the vectors, how alike two sets of shows are.
analyticsApi.WithReference(catalogApi);
// And Social, which keeps blocks, before one member answers another's match.
analyticsApi.WithReference(socialApi);
catalogApi.WithReference(researchApi);

// On first start (no shows yet), Analytics asks the sync worker to replay the catalog.
analyticsWorker.WithReference(catalogSync);
socialApi.WithReference(catalogSync);

// ---------------------------------------------------------------------------
// Gateways and clients
// ---------------------------------------------------------------------------

// The MAUI app talks to the services only through this gateway (http://localhost:5110, or 10.0.2.2:5110 from the Android emulator).
var mobileBff = Project("mobile-bff", "../ApiGateways/Mobile.Bff/Mobile.Bff.csproj")
    .WithReference(flagd.GetEndpoint("ofrep"))
    .WithReference(identityApi)
    .WithReference(catalogApi)
    .WithReference(trackingApi)
    .WithReference(ratingsApi)
    .WithReference(recommendationsApi)
    .WithReference(notificationsApi)
    .WithReference(analyticsApi)
    .WithReference(socialApi)
    .WithReference(researchApi)
    .WithReference(financialsApi);

// WebApp:PublicUrl: the web app's address when it's reached through one forwarded address only (a cloud session's
// preview), where the browser can't reach Keycloak. Sign-in then goes through the web app (SignInThroughWebApp), and
// Identity.API allows that address as a redirect. Unset, the browser signs in at Keycloak's address.
var webPublicUrl = builder.Configuration["WebApp:PublicUrl"];
if (!string.IsNullOrEmpty(webPublicUrl))
{
    identityApi.WithEnvironment("Keycloak__WebPublicUrl", webPublicUrl);
}

// A mail account for Keycloak (any SMTP service): with it people can reset a forgotten password and new accounts
// confirm their address; without it Keycloak can send nothing. Identity.API puts it on the realm (RealmSecretsSeeder).
// Locally it comes from user secrets (Parameters:smtp-host, smtp-from and, where the server asks for them, smtp-user
// and smtp-password; smtp-port when it isn't 587, smtp-encryption when the port doesn't say it); a deployment has them in .env, empty until there's an account
// (README, Mail for password reset).
identityApi.WithEnvironment("Branding__AppName", appName);
if (builder.ExecutionContext.IsPublishMode)
{
    identityApi
        .WithEnvironment("Keycloak__Smtp__Host", builder.AddParameter("smtp-host", ""))
        .WithEnvironment("Keycloak__Smtp__Port", builder.AddParameter("smtp-port", ""))
        .WithEnvironment("Keycloak__Smtp__Encryption", builder.AddParameter("smtp-encryption", ""))
        .WithEnvironment("Keycloak__Smtp__From", builder.AddParameter("smtp-from", ""))
        .WithEnvironment("Keycloak__Smtp__User", builder.AddParameter("smtp-user", ""))
        .WithEnvironment("Keycloak__Smtp__Password", builder.AddParameter("smtp-password", "", secret: true));
}
else if (builder.Configuration["Parameters:smtp-host"] is { Length: > 0 } && builder.Configuration["Parameters:smtp-from"] is { Length: > 0 })
{
    identityApi
        .WithEnvironment("Keycloak__Smtp__Host", builder.AddParameter("smtp-host"))
        .WithEnvironment("Keycloak__Smtp__From", builder.AddParameter("smtp-from"))
        .WithEnvironment("Keycloak__Smtp__Port", builder.Configuration["Parameters:smtp-port"] ?? "")
        .WithEnvironment("Keycloak__Smtp__Encryption", builder.Configuration["Parameters:smtp-encryption"] ?? "")
        .WithEnvironment("Keycloak__Smtp__User", builder.Configuration["Parameters:smtp-user"] ?? "");
    if (builder.Configuration["Parameters:smtp-password"] is { Length: > 0 })
    {
        identityApi.WithEnvironment("Keycloak__Smtp__Password", builder.AddParameter("smtp-password", secret: true));
    }
}
else
{
    // Locally, with no mail account: Mailpit, a mail catcher. Everything the app and Keycloak send lands in its
    // inbox (the "mailpit" resource's link in the dashboard) and goes no further, so password reset, confirming
    // a new account's address, alerts and the weekly digest can all be tried (README, Mail for password reset).
    var mailpit = builder.AddContainer("mailpit", "axllent/mailpit", "v1.27")
        .WithHttpEndpoint(targetPort: 8025, name: "http")
        .WithEndpoint(targetPort: 1025, name: "smtp", scheme: "tcp")
        .WithLifetime(ContainerLifetime.Persistent);
    var mailFrom = "no-reply@tvtracker.localhost";
    // Keycloak is a container beside it, so it reaches Mailpit by name on the container network.
    identityApi
        .WithEnvironment("Keycloak__Smtp__Host", "mailpit")
        .WithEnvironment("Keycloak__Smtp__Port", "1025")
        // Said outright: Mailpit speaks plain SMTP, whatever user or encryption a developer's own settings still hold.
        .WithEnvironment("Keycloak__Smtp__Encryption", "none")
        .WithEnvironment("Keycloak__Smtp__User", "")
        .WithEnvironment("Keycloak__Smtp__From", mailFrom);
    // The app's own email, unless it has an Azure Communication Services account (below).
    if (builder.Configuration["Parameters:email-connection-string"] is not { Length: > 0 })
    {
        var smtp = mailpit.GetEndpoint("smtp");
        notificationsApi
            .WithEnvironment("Email__Smtp__Host", smtp.Property(EndpointProperty.Host))
            .WithEnvironment("Email__Smtp__Port", smtp.Property(EndpointProperty.Port))
            .WithEnvironment("Email__SenderAddress", mailFrom);
    }
}

// Sign in with Google: the Google client's id and secret (Google Cloud console, an "OAuth client ID" of type "Web
// application"), which Identity.API gives to Keycloak (RealmSecretsSeeder). Locally they come from user secrets
// (Parameters:google-client-id and google-client-secret) and nothing happens without both; a deployment has them in
// .env, empty until there's a Google client. The address to allow in Google's console is
// <where people reach Keycloak>/realms/tvtracker/broker/google/endpoint (README, Sign in with Google).
if (builder.ExecutionContext.IsPublishMode)
{
    identityApi
        .WithEnvironment("Keycloak__Google__ClientId", builder.AddParameter("google-client-id", ""))
        .WithEnvironment("Keycloak__Google__ClientSecret", builder.AddParameter("google-client-secret", "", secret: true));
}
else if (builder.Configuration["Parameters:google-client-id"] is { Length: > 0 } && builder.Configuration["Parameters:google-client-secret"] is { Length: > 0 })
{
    identityApi
        .WithEnvironment("Keycloak__Google__ClientId", builder.AddParameter("google-client-id"))
        .WithEnvironment("Keycloak__Google__ClientSecret", builder.AddParameter("google-client-secret", secret: true));
}

// Email (alerts and the weekly digest), through Azure Communication Services: the secret parameter
// email-connection-string and Email:SenderAddress. Without them, development sends to Mailpit (above) and a deployment
// sends none (deliveries show as failed; digests are off). Links in the digest point at the web app's public address.
var emailGivenToPublish = builder.Configuration["Parameters:email-connection-string"] is { Length: > 0 } && builder.Configuration["Email:SenderAddress"] is { Length: > 0 };
if (emailGivenToPublish)
{
    var sender = builder.Configuration["Email:SenderAddress"]!;
    notificationsApi
        .WithEnvironment("Email__ConnectionString", builder.AddParameter("email-connection-string", secret: true))
        .WithEnvironment("Email__SenderAddress", sender);
}
if ((builder.Configuration["Digest:BaseUrl"] ?? webPublicUrl) is { Length: > 0 } digestBaseUrl)
{
    notificationsApi.WithEnvironment("Digest__BaseUrl", digestBaseUrl);
}

var webApp = Project("webapp", "../Clients/WebApp/WebApp.csproj")
    .WithExternalHttpEndpoints()
    .WithEnvironment("Branding__AppName", appName)
    // Who runs the app and how to reach them, for the privacy policy and terms (README, Privacy and terms).
    .WithEnvironment("Catalog__Provider", catalogProvider ?? "")
    .WithReference(flagd)
    .WithReference(redis).WaitFor(redis)
    .WithEnvironment("Identity__Url", keycloakUrl)
    .WithEnvironment("Identity__WebClientSecret", webClientSecret)
    .WaitFor(keycloak)
    .WithReference(identityApi)
    .WithReference(catalogApi).WaitFor(catalogApi)
    .WithReference(trackingApi).WaitFor(trackingApi)
    .WithReference(ratingsApi)
    .WithReference(recommendationsApi)
    .WithReference(notificationsApi)
    .WithReference(analyticsApi)
    .WithReference(socialApi)
    .WithReference(researchApi)
    .WithReference(financialsApi);
if (!string.IsNullOrEmpty(webPublicUrl))
{
    webApp.WithEnvironment("WebApp__PublicUrl", webPublicUrl);
}

// Affiliate programs kept in configuration (Affiliates:Programs here, in user secrets or the environment) are
// Financials.API's to read now. They used to be set on Catalog.API: a deployment that put them in catalog-api's own
// environment moves them to financials-api's (README, Affiliate links).
foreach (var setting in builder.Configuration.GetSection("Affiliates:Programs").AsEnumerable().Where(s => s.Value is not null))
{
    financialsApi.WithEnvironment(setting.Key.Replace(":", "__"), setting.Value);
}

// The test affiliate network (running locally only; Affiliates:TestNetwork=false turns it off): a pretend network, so
// affiliate links, postbacks and the report can be tried without a real program. Test programs set up in Settings, and
// any service no program covers, send their where-to-watch clicks through the web app's /dev/affiliate-network page,
// which can report a sale to Financials.API (TestAffiliateNetwork, AffiliateNetworks.TestNetwork).
if (!builder.ExecutionContext.IsPublishMode && !string.Equals(builder.Configuration["Affiliates:TestNetwork"], "false", StringComparison.OrdinalIgnoreCase))
{
    const string testNetworkKey = "test-network-key";
    financialsApi
        .WithEnvironment("Affiliates__TestNetwork__Url", webApp.GetEndpoint("http"))
        .WithEnvironment("Affiliates__TestNetwork__Key", testNetworkKey);
    webApp.WithEnvironment("Affiliates__TestNetworkKey", testNetworkKey);
}

// The key Financials.API encrypts with what an admin enters on the Financials page (Stripe's keys): a secret of the
// deployment's own, made up once and kept, so the database alone doesn't give those keys away. Change it and the keys
// saved under the old one can no longer be read; they are then entered again.
financialsApi.WithEnvironment("Payments__SettingsKey", Secret("payment-settings-key", "tvtracker-payment-settings-dev-key"));

// Payments. A deployment sells through Stripe: its secret key and webhook
// signing secret are secret parameters, the customer portal's login link and the plan page's public address plain ones,
// all required. Running locally, Stripe sells in test mode once its key is given (user secrets:
// Parameters:stripe-secret-key and stripe-webhook-secret, from `stripe listen`; README, Payments); otherwise the test
// provider does, its checkout being the web app's /dev/payments page, which signs the webhooks it sends Financials with a
// secret the two share.
// Both values, locally: a webhook secret left unset would be a parameter with no value, which Financials waits on for ever.
var stripeLocally = !string.IsNullOrEmpty(builder.Configuration["Parameters:stripe-secret-key"])
    && !string.IsNullOrEmpty(builder.Configuration["Parameters:stripe-webhook-secret"]);
// Polar (a merchant of record, for where Stripe opens no accounts) the same way: locally once its token and webhook
// secret are given, against its sandbox unless Polar:ApiBase says otherwise. With both providers' keys given, Polar sells.
var polarLocally = !string.IsNullOrEmpty(builder.Configuration["Parameters:polar-access-token"])
    && !string.IsNullOrEmpty(builder.Configuration["Parameters:polar-webhook-secret"]);
if (publishing)
{
    // A deployment names its provider (PAYMENT_PROVIDER: stripe or polar; scripts/deploy.sh fills in stripe), and
    // carries both providers' settings, empty until there is an account: each one's webhooks are checked whichever
    // sells. The address the buyer is sent back to is the plan page at the site's public address (Deployment below).
    financialsApi
        .WithEnvironment("Payments__Provider", builder.AddParameter("payment-provider", "stripe"))
        .WithEnvironment("Payments__Stripe__SecretKey", builder.AddParameter("stripe-secret-key", secret: true))
        .WithEnvironment("Payments__Stripe__WebhookSecret", builder.AddParameter("stripe-webhook-secret", secret: true))
        .WithEnvironment("Payments__Stripe__PortalUrl", builder.AddParameter("stripe-portal-url"))
        .WithEnvironment("Payments__Polar__AccessToken", builder.AddParameter("polar-access-token", "", secret: true))
        .WithEnvironment("Payments__Polar__WebhookSecret", builder.AddParameter("polar-webhook-secret", "", secret: true))
        .WithEnvironment("Payments__Polar__PortalUrl", builder.AddParameter("polar-portal-url", ""))
        .WithEnvironment("Payments__Polar__Products__PlusMonth", builder.AddParameter("polar-product-plus-month", ""))
        .WithEnvironment("Payments__Polar__Products__PlusYear", builder.AddParameter("polar-product-plus-year", ""))
        .WithEnvironment("Payments__Polar__Products__FamilyMonth", builder.AddParameter("polar-product-family-month", ""))
        .WithEnvironment("Payments__Polar__Products__FamilyYear", builder.AddParameter("polar-product-family-year", ""));
}
else if (polarLocally || stripeLocally)
{
    // A real provider needs an absolute address to send the buyer back to: the web app's own, here, https when its
    // launch profile has it (an endpoint that doesn't exist never resolves, and Financials would wait on it for ever).
    var webScheme = webApp.Resource.Annotations.OfType<EndpointAnnotation>().Any(e => e.Name == "https") ? "https" : "http";
    financialsApi.WithEnvironment("Payments__ReturnUrl", ReferenceExpression.Create($"{webApp.GetEndpoint(webScheme)}/settings/plan"));
    // The optional settings, only where given: a parameter with no value is one Financials waits on for ever.
    void Optional(string setting, string parameter)
    {
        if (builder.Configuration[$"Parameters:{parameter}"] is { Length: > 0 })
        {
            financialsApi.WithEnvironment(setting, builder.AddParameter(parameter));
        }
    }
    if (polarLocally)
    {
        financialsApi
            .WithEnvironment("Payments__Provider", "polar")
            .WithEnvironment("Payments__Polar__ApiBase", builder.Configuration["Polar:ApiBase"] is { Length: > 0 } polarApi ? polarApi : "https://sandbox-api.polar.sh/")
            .WithEnvironment("Payments__Polar__AccessToken", builder.AddParameter("polar-access-token", secret: true))
            .WithEnvironment("Payments__Polar__WebhookSecret", builder.AddParameter("polar-webhook-secret", secret: true));
        Optional("Payments__Polar__PortalUrl", "polar-portal-url");
        Optional("Payments__Polar__Products__PlusMonth", "polar-product-plus-month");
        Optional("Payments__Polar__Products__PlusYear", "polar-product-plus-year");
        Optional("Payments__Polar__Products__FamilyMonth", "polar-product-family-month");
        Optional("Payments__Polar__Products__FamilyYear", "polar-product-family-year");
    }
    else
    {
        financialsApi
            .WithEnvironment("Payments__Provider", "stripe")
            .WithEnvironment("Payments__Stripe__SecretKey", builder.AddParameter("stripe-secret-key", secret: true))
            .WithEnvironment("Payments__Stripe__WebhookSecret", builder.AddParameter("stripe-webhook-secret", secret: true));
        Optional("Payments__Stripe__PortalUrl", "stripe-portal-url");
        // A stand-in for Stripe's API (Stripe's stripe-mock, or a recorder) when testing without an account.
        if (builder.Configuration["Stripe:ApiBase"] is { Length: > 0 } apiBase)
        {
            financialsApi.WithEnvironment("Payments__Stripe__ApiBase", apiBase);
        }
    }
}
else
{
    // The test pages are linked relative to the page the buyer is on, so the browser keeps the origin (http or https)
    // it signed in on and its sign-in cookie.
    var paymentsSecret = Secret("payments-test-webhook-secret", "tvtracker-payments-dev-secret");
    financialsApi
        .WithEnvironment("Payments__Provider", "test")
        .WithEnvironment("Payments__ReturnUrl", "/settings/plan")
        .WithEnvironment("Payments__Test__WebhookSecret", paymentsSecret);
    webApp.WithEnvironment("Payments__Test__WebhookSecret", paymentsSecret);
}

// ---------------------------------------------------------------------------
// Deployment: what a publish adds or changes (README, Deploying). One machine, Docker Compose, one public site.
// ---------------------------------------------------------------------------

if (publishing)
{
    // The site's host name (tv.example.com), which must point at the machine. The mobile gateway is under it, at /api;
    // api-host gives it a host name of its own as well (api.tv.example.com), for a deployment that wants one.
    var publicHost = builder.AddParameter("public-host");
    var apiHost = builder.AddParameter("api-host", "");
    var publicUrl = ReferenceExpression.Create($"https://{publicHost}");

    // The front door: Caddy, the only container with ports on the machine. It gets and renews the certificates, and
    // sends /api to the mobile gateway and the rest of the site to the web app (Deploy/Caddyfile, which scripts/deploy.sh
    // copies into the deployment and extends when there's an api-host). Nothing else is reachable from outside.
    builder.AddContainer("caddy", "docker.io/library/caddy", "2.10")
        .WithBindMount("./Deploy/Caddyfile", "/etc/caddy/Caddyfile", isReadOnly: true)
        .WithVolume("tvtracker-caddy-data", "/data")
        .WithEnvironment("PUBLIC_HOST", publicHost)
        .WithEnvironment("API_HOST", apiHost)
        .WithEnvironment("WEBAPP_UPSTREAM", webApp.GetEndpoint("http").Property(EndpointProperty.HostAndPort))
        .WithEnvironment("API_UPSTREAM", mobileBff.GetEndpoint("http").Property(EndpointProperty.HostAndPort))
        .WithHttpEndpoint(port: 80, targetPort: 80, name: "http")
        .WithHttpsEndpoint(port: 443, targetPort: 443, name: "https")
        .WithExternalHttpEndpoints();

    // Sign-in goes through the site: the web app passes Keycloak's login pages on at the public address, so Keycloak
    // itself (and its admin console) has no address outside. Keycloak keeps its data in Postgres, in a database of its
    // own, which the Postgres container creates the first time it starts.
    postgres.WithEnvironment("POSTGRES_DB", "keycloakdb");
    keycloak
        .WithEnvironment("KC_DB", "postgres")
        .WithEnvironment("KC_DB_URL_HOST", postgres.Resource.Name)
        .WithEnvironment("KC_DB_URL_DATABASE", "keycloakdb")
        .WithEnvironment("KC_DB_USERNAME", "postgres")
        .WithEnvironment("KC_DB_PASSWORD", postgres.Resource.PasswordParameter)
        // Plain HTTP inside the machine's Docker network. Keycloak is told its public address, so every token names
        // that as its issuer and every link it shows people leads there, while the services may still call it at its
        // private address (the "backchannel"): without both, a token got at one address is refused at the other.
        .WithEnvironment("KC_HTTP_ENABLED", "true")
        .WithEnvironment("KC_HOSTNAME", publicUrl)
        .WithEnvironment("KC_HOSTNAME_BACKCHANNEL_DYNAMIC", "true")
        .WaitFor(postgres);
    // Backups: a container with Postgres's own tools dumps every database once a day into a folder on the machine
    // (Deploy/backup.sh; README, Deploying). The same image as the server, so pg_dump matches it.
    builder.AddContainer("backup", "pgvector/pgvector", "0.8.7-pg18-trixie")
        .WithBindMount("./Deploy/backup.sh", "/backup.sh", isReadOnly: true)
        .WithBindMount("./Deploy/backups", "/backups")
        .WithEntrypoint("/bin/bash")
        .WithArgs("/backup.sh")
        .WithEnvironment("PGHOST", postgres.Resource.Name)
        .WithEnvironment("PGUSER", "postgres")
        .WithEnvironment("PGPASSWORD", postgres.Resource.PasswordParameter)
        .WithEnvironment("BACKUP_KEEP_DAYS", builder.AddParameter("backup-keep-days"))
        .WithEnvironment("BACKUP_HOUR_UTC", builder.AddParameter("backup-hour-utc"))
        .WaitFor(postgres);
    // And off the machine: a container with rclone copies each backup, the flag overrides and .env, encrypted, to
    // S3-compatible storage every hour (Deploy/offsite.sh; README, Deploying). It waits, doing nothing, until the
    // offsite-* settings are filled in.
    builder.AddContainer("offsite", "rclone/rclone", "1.71")
        .WithBindMount("./Deploy/offsite.sh", "/offsite.sh", isReadOnly: true)
        .WithBindMount("./Deploy/backups", "/backups")
        .WithBindMount("./Flags", "/flags", isReadOnly: true)
        .WithBindMount("./Deploy/env", "/deploy.env", isReadOnly: true)
        .WithEntrypoint("/bin/sh")
        .WithArgs("/offsite.sh")
        .WithEnvironment("OFFSITE_BUCKET", builder.AddParameter("offsite-bucket", ""))
        .WithEnvironment("OFFSITE_ENDPOINT", builder.AddParameter("offsite-endpoint", ""))
        .WithEnvironment("OFFSITE_REGION", builder.AddParameter("offsite-region", ""))
        .WithEnvironment("OFFSITE_ACCESS_KEY", builder.AddParameter("offsite-access-key", ""))
        .WithEnvironment("OFFSITE_SECRET_KEY", builder.AddParameter("offsite-secret-key", "", secret: true))
        .WithEnvironment("OFFSITE_PASSPHRASE", builder.AddParameter("offsite-passphrase", "", secret: true))
        .WithEnvironment("OFFSITE_KEEP_DAYS", builder.AddParameter("offsite-keep-days", ""));

    webApp.WithEnvironment("WebApp__PublicUrl", publicUrl);
    financialsApi.WithEnvironment("Payments__ReturnUrl", ReferenceExpression.Create($"https://{publicHost}/settings/plan"));
    identityApi
        .WithEnvironment("Keycloak__WebPublicUrl", publicUrl)
        // The flags folder flagd reads, so the flags page's overrides reach it.
        .PublishAsDockerComposeService((_, service) => service.Volumes.Add(new()
        {
            Name = "flags",
            Type = "bind",
            Source = "${FLAGD_BINDMOUNT_0}",
            Target = "/flags",
            ReadOnly = false
        }));
    notificationsApi.WithEnvironment("Digest__BaseUrl", publicUrl);

    var contactEmail = builder.AddParameter("contact-email");
    // Browser push: a deployment always has the two keys, empty until someone makes a pair (WEBPUSH_PUBLIC_KEY,
    // WEBPUSH_PRIVATE_KEY in .env; `npx web-push generate-vapid-keys`). Empty, the browser isn't offered push at all.
    // Push services are told the operator's address as who is sending.
    notificationsApi
        .WithEnvironment("WebPush__PublicKey", builder.AddParameter("webpush-public-key", ""))
        .WithEnvironment("WebPush__PrivateKey", builder.AddParameter("webpush-private-key", "", secret: true))
        .WithEnvironment("WebPush__Subject", ReferenceExpression.Create($"mailto:{contactEmail}"));
    // The app's own email (alerts, the weekly digest), likewise settable after the fact: EMAIL_CONNECTION_STRING (Azure
    // Communication Services) and EMAIL_SENDER_ADDRESS. Not when the publish was given them itself (above).
    if (!emailGivenToPublish)
    {
        notificationsApi
            .WithEnvironment("Email__ConnectionString", builder.AddParameter("email-connection-string", "", secret: true))
            .WithEnvironment("Email__SenderAddress", builder.AddParameter("email-sender-address", ""));
    }

    // Every visitor reaches the web app through Caddy: it takes the address Caddy names as the visitor's, so the
    // services limit each anonymous visitor on their own and not all of them as one (WebApp's FrontDoor).
    webApp.WithEnvironment("FrontDoor__Trusted", "true");

    // Who runs the site and how to reach them: the privacy policy and terms show both.
    webApp
        .WithEnvironment("Branding__Operator", builder.AddParameter("operator-name"))
        .WithEnvironment("Branding__ContactEmail", contactEmail)
        // Optional, and wanted before selling to the public: the operator's postal address, its company number and
        // where it's registered, and whose law the terms are under (docs/legal-review.md).
        .WithEnvironment("Branding__OperatorAddress", builder.AddParameter("operator-address", ""))
        .WithEnvironment("Branding__CompanyNumber", builder.AddParameter("company-number", ""))
        .WithEnvironment("Branding__GoverningLaw", builder.AddParameter("governing-law", ""));

    // Every service: Keycloak is reached by plain HTTP on the private network, and a token someone got through the
    // site names the public address as its issuer.
    foreach (var project in builder.Resources.OfType<DotnetProjectResource>().ToList())
    {
        // Where its project file is, from this folder, as a label on its service in the compose file:
        // scripts/deploy.sh builds each service's image from the project named there.
        var projectFile = Path.GetRelativePath(builder.AppHostDirectory, project.GetProjectMetadata().ProjectPath).Replace('\\', '/');
        builder.CreateResourceBuilder(project)
            .WithEnvironment("Identity__RequireHttpsMetadata", "false")
            .WithEnvironment("Identity__PublicUrl", publicUrl)
            .PublishAsDockerComposeService((_, service) => service.Labels["tvtracker.project"] = projectFile);
    }

    compose.ConfigureComposeFile(file =>
    {
        foreach (var (name, service) in file.Services)
        {
            // Back up after a crash or a reboot; start order isn't guaranteed, so a service that starts before what it
            // needs fails and is started again.
            service.Restart = "unless-stopped";
            // Docker keeps each container's output for ever unless told otherwise. Capped here (five files of 20 MB
            // each), so the disk doesn't fill and logs, which can hold network addresses, don't outlive their use:
            // the privacy policy says they're kept for a limited time.
            service.Logging = new() { Driver = "json-file", Options = new() { ["max-size"] = "20m", ["max-file"] = "5" } };
            // A ceiling on each container's memory, so one that runs away is stopped and restarted by itself instead of
            // starving the machine and everything else on it. Set well above what each uses when idle (measured on a
            // 16 GB machine: the .NET services about 150 MB each, Keycloak 700 MB, Model Runner 880 MB), and they add up
            // to more than the machine has on purpose: they are ceilings, not shares. .NET sizes its heap to its own.
            service.Deploy = new()
            {
                Resources = new()
                {
                    Limits = new()
                    {
                        Memory = name switch
                        {
                            "postgres" => "4g",
                            "model-runner" => "3g",
                            // The catalog's services hold the whole-catalog answers and run the imports; the worker
                            // loads every show's facts for the insights.
                            "keycloak" or "catalog-api" or "catalog-sync" or "analytics-worker" => "2g",
                            "caddy" or "flagd" or "backup" or "offsite" => "512m",
                            _ => "1g"
                        }
                    }
                }
            };
            // The Aspire dashboard (logs, traces, metrics) is for whoever runs the machine: on its loopback address
            // only, to be reached through an SSH tunnel.
            if (name.EndsWith("-dashboard", StringComparison.Ordinal))
            {
                service.Ports = ["127.0.0.1:18888:18888"];
                // The released image for the Aspire version in use. Left alone, the publisher names the nightly
                // registry's image for this major.minor (mcr.microsoft.com/aspire/nightly/dashboard:17.0), a tag that
                // moves; this one doesn't, and goes up with the Aspire packages.
                var aspire = typeof(DistributedApplication).Assembly.GetName().Version!;
                service.Image = $"mcr.microsoft.com/aspire/dashboard:{aspire.Major}.{aspire.Minor}.{aspire.Build}";
            }
        }
    });
}
else
{
    // Running locally, the web app and the gateway are opened directly.
    webApp.WithExternalHttpEndpoints();
    mobileBff.WithExternalHttpEndpoints();
    webApp
        .WithEnvironment("Branding__Operator", builder.Configuration["Branding:Operator"] ?? "")
        .WithEnvironment("Branding__ContactEmail", builder.Configuration["Branding:ContactEmail"] ?? "")
        .WithEnvironment("Branding__OperatorAddress", builder.Configuration["Branding:OperatorAddress"] ?? "")
        .WithEnvironment("Branding__CompanyNumber", builder.Configuration["Branding:CompanyNumber"] ?? "")
        .WithEnvironment("Branding__GoverningLaw", builder.Configuration["Branding:GoverningLaw"] ?? "");
}

builder.Build().Run();
