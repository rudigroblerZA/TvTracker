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

AppHostIdentity.Configure(builder, identityApi, notificationsApi, appName);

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
else if (!publishing)
{
    // Running locally the sign-in pages are at Keycloak's own address, so their links back to the site (the login
    // theme's footer.ftl) need the web app's. Through the site, as deployed, they are relative and this stays unset.
    // As text: the address a browser uses. The endpoint itself would be turned into the one a container reaches it by.
    keycloak.WithEnvironment(context => context.EnvironmentVariables["TT_SITE_URL"] = webApp.GetEndpoint("http").Url);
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

AppHostPayments.Configure(builder, financialsApi, webApp, publishing, Secret);

// ---------------------------------------------------------------------------
// Deployment: what a publish adds or changes (README, Deploying). One machine, Docker Compose, one public site.
// ---------------------------------------------------------------------------

AppHostDeployment.Configure(builder, compose, postgres, keycloak, webApp, mobileBff, identityApi, financialsApi,
    notificationsApi, publishing, emailGivenToPublish);

builder.Build().Run();
