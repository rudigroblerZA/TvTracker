using Aspire.Hosting.Dotnet;

internal static class AppHostPayments
{
    public static void Configure(IDistributedApplicationBuilder builder, IResourceBuilder<DotnetProjectResource> financialsApi,
        IResourceBuilder<DotnetProjectResource> webApp, bool publishing, Func<string, string, IResourceBuilder<ParameterResource>> secret)
    {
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
                .WithEnvironment("Payments__Polar__Products__FamilyYear", builder.AddParameter("polar-product-family-year", ""))
                // Google Play, for plans the Android app sells there: empty until there is a Play Console account.
                .WithEnvironment("Payments__GooglePlay__PackageName", builder.AddParameter("google-play-package", ""))
                .WithEnvironment("Payments__GooglePlay__ServiceAccountJson", builder.AddParameter("google-play-service-account", "", secret: true))
                .WithEnvironment("Payments__GooglePlay__NotificationToken", builder.AddParameter("google-play-notification-token", "", secret: true));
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
            var paymentsSecret = secret("payments-test-webhook-secret", "tvtracker-payments-dev-secret");
            financialsApi
                .WithEnvironment("Payments__Provider", "test")
                .WithEnvironment("Payments__ReturnUrl", "/settings/plan")
                .WithEnvironment("Payments__Test__WebhookSecret", paymentsSecret);
            webApp.WithEnvironment("Payments__Test__WebhookSecret", paymentsSecret);
        }

        // Locally, Google Play's settings where given (user secrets), whoever sells on the web: a parameter with no
        // value is one Financials waits on for ever.
        if (!publishing)
        {
            foreach (var (setting, parameter, isSecret) in new[]
            {
                ("Payments__GooglePlay__PackageName", "google-play-package", false),
                ("Payments__GooglePlay__ServiceAccountJson", "google-play-service-account", true),
                ("Payments__GooglePlay__NotificationToken", "google-play-notification-token", true)
            })
            {
                if (builder.Configuration[$"Parameters:{parameter}"] is { Length: > 0 })
                {
                    financialsApi.WithEnvironment(setting, builder.AddParameter(parameter, secret: isSecret));
                }
            }
        }
    }
}
