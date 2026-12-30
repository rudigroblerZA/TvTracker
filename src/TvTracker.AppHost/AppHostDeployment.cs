using Aspire.Hosting.Docker;
using Aspire.Hosting.Dotnet;

internal static class AppHostDeployment
{
    /// <summary>
    /// The Aspire dashboard a deployment runs.
    /// </summary>
    private const string DashboardImage = "mcr.microsoft.com/aspire/dashboard:17.0.1";

    public static void Configure(IDistributedApplicationBuilder builder, IResourceBuilder<DockerComposeEnvironmentResource> compose,
        IResourceBuilder<PostgresServerResource> postgres, IResourceBuilder<ContainerResource> keycloak,
        IResourceBuilder<DotnetProjectResource> webApp, IResourceBuilder<DotnetProjectResource> mobileBff,
        IResourceBuilder<DotnetProjectResource> identityApi, IResourceBuilder<DotnetProjectResource> financialsApi,
        IResourceBuilder<DotnetProjectResource> socialApi, bool publishing, bool emailGivenToPublish)
    {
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
            // The Android app's package and the certificates it is signed with (ANDROID_APP_PACKAGE and
            // ANDROID_APP_CERTIFICATES in .env), so a phone opens the site's links in the app. Empty, they open in the browser.
            webApp
                .WithEnvironment("AndroidApp__Package", builder.AddParameter("android-app-package", "com.tvtracker.mobile"))
                .WithEnvironment("AndroidApp__Certificates", builder.AddParameter("android-app-certificates", ""));
            financialsApi.WithEnvironment("Payments__ReturnUrl", ReferenceExpression.Create($"https://{publicHost}/settings/plan"));
            identityApi
                .WithEnvironment("Keycloak__WebPublicUrl", publicUrl)
                // Where the phone app's sign-in comes back once the phone has verified the site (WebApp's AndroidAppLinks).
                .WithEnvironment("Keycloak__AppSignInUrl", ReferenceExpression.Create($"https://{publicHost}/app/signed-in"))
                // The flags folder flagd reads, so the flags page's overrides reach it.
                .PublishAsDockerComposeService((_, service) => service.Volumes.Add(new()
                {
                    Name = "flags",
                    Type = "bind",
                    Source = "${FLAGD_BINDMOUNT_0}",
                    Target = "/flags",
                    ReadOnly = false
                }));
            socialApi.WithEnvironment("Digest__BaseUrl", publicUrl);

            var contactEmail = builder.AddParameter("contact-email");
            // Browser push: one key, which scripts/deploy.sh makes up once and keeps (WEBPUSH_PRIVATE_KEY in .env). Deployed
            // some other way and left empty, the browser isn't offered push at all.
            // Push services are told the operator's address as who is sending.
            socialApi
                .WithEnvironment("WebPush__PrivateKey", builder.AddParameter("webpush-private-key", "", secret: true))
                .WithEnvironment("WebPush__Subject", ReferenceExpression.Create($"mailto:{contactEmail}"));
            // Phone push: an Azure Notification Hubs connection string and the hub's name (PUSH_HUB_CONNECTION_STRING,
            // PUSH_HUB_NAME in .env). Empty, a phone's token is stored and nothing is sent to it.
            socialApi
                .WithEnvironment("NotificationHubs__ConnectionString", builder.AddParameter("push-hub-connection-string", "", secret: true))
                .WithEnvironment("NotificationHubs__HubName", builder.AddParameter("push-hub-name", "tvtracker"));
            // The app's own email (alerts, the weekly digest), likewise settable after the fact: EMAIL_CONNECTION_STRING (Azure
            // Communication Services) and EMAIL_SENDER_ADDRESS. Not when the publish was given them itself (above).
            if (!emailGivenToPublish)
            {
                socialApi
                    .WithEnvironment("Email__ConnectionString", builder.AddParameter("email-connection-string", "", secret: true))
                    .WithEnvironment("Email__SenderAddress", builder.AddParameter("email-sender-address", ""));
            }

            // Every visitor reaches the web app through Caddy: it takes the address Caddy names as the visitor's, so the
            // services limit each anonymous visitor on their own and not all of them as one (WebApp's FrontDoor).
            webApp.WithEnvironment("FrontDoor__Trusted", "true");

            // The app admin's own address (APP_ADMIN_EMAIL in .env). Empty, it is admin@example.com, which gets no mail.
            identityApi.WithEnvironment("Admin__Account__Email", builder.AddParameter("app-admin-email", ""));

            // Who runs the site and how to reach them: the privacy policy and terms show both.
            webApp
                .WithEnvironment("Branding__Operator", builder.AddParameter("operator-name"))
                .WithEnvironment("Branding__ContactEmail", contactEmail)
                // Optional, and wanted before selling to the public: the operator's postal address, its company number and
                // where it's registered, and whose law the terms are under.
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
                        // A released image, pinned. Left alone, the publisher names the nightly registry's image for this
                        // major.minor (mcr.microsoft.com/aspire/nightly/dashboard:17.0), a tag that moves. It doesn't follow
                        // the Aspire packages either: they can be ahead of the newest dashboard image, and a tag that
                        // isn't there stops the deploy at the pull. Change DashboardImage when a newer one is wanted.
                        service.Image = DashboardImage;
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
    }
}
