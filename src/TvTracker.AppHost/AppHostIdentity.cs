using Aspire.Hosting.Dotnet;

internal static class AppHostIdentity
{
    public static void Configure(IDistributedApplicationBuilder builder, IResourceBuilder<DotnetProjectResource> identityApi,
        IResourceBuilder<DotnetProjectResource> socialApi, string appName)
    {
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
                socialApi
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
    }
}
