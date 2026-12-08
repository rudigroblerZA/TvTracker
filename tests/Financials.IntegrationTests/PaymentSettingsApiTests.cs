using System.Net;
using System.Net.Http.Json;
using System.Text;
using Financials.API.Apis;
using Financials.API.Payments;
using Financials.Data;
using Microsoft.EntityFrameworkCore;
using TvTracker.IntegrationEvents;
using TvTracker.Payments;

namespace Financials.IntegrationTests;

/// <summary>
/// The payment provider as admins set it on the Financials page, asked over HTTP where configuration names Stripe and
/// has none of its keys (<see cref="StripeWithoutKeysApp"/>): who may see the settings, what a save stores and what
/// it never gives back, the changes that are refused because they would stop plans being sold, and that what is saved
/// is what a checkout and a webhook then go by. There is one row of settings, so each test starts from none.
/// </summary>
public sealed class PaymentSettingsApiTests : IClassFixture<StripeWithoutKeysApp>, IAsyncLifetime
{
    private const string Settings = "/api/v1/admin/payments/settings";
    private const string SecretKey = "sk_test_51Habc123";
    private const string WebhookSecret = "whsec_9f8e7d6c";

    private static readonly SavePaymentSettingsRequest Nothing = new(null, null, null, null);

    private readonly StripeWithoutKeysApp app;
    private readonly string adminId = $"admin-{Guid.NewGuid():N}";
    private readonly string memberId = $"member-{Guid.NewGuid():N}";
    private readonly HttpClient admin;
    private readonly HttpClient member;

    public PaymentSettingsApiTests(StripeWithoutKeysApp app)
    {
        this.app = app;
        admin = app.Admin(adminId);
        member = app.ClientFor(memberId, "Ines");
    }

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    public async ValueTask InitializeAsync()
    {
        await using (var db = app.Context())
        {
            await db.PaymentSettings.ExecuteDeleteAsync(Ct);
        }
        await app.ReloadPaymentSettingsAsync();
        (app.Outside.StripeDown, app.Outside.IdentityDown) = (false, false);
    }

    public ValueTask DisposeAsync()
    {
        admin.Dispose();
        member.Dispose();
        return ValueTask.CompletedTask;
    }

    private Task<HttpResponseMessage> SaveAsync(SavePaymentSettingsRequest request) => admin.PutAsJsonAsync(Settings, request, Ct);

    private async Task<PaymentSettingsDto> SavedAsync(SavePaymentSettingsRequest request)
    {
        using var response = await SaveAsync(request);
        return await FinancialsApp.ReadAsync<PaymentSettingsDto>(response);
    }

    private async Task<PaymentSettings?> RowAsync()
    {
        await using var db = app.Context();
        return await db.PaymentSettings.AsNoTracking().SingleOrDefaultAsync(Ct);
    }

    private Task<HttpResponseMessage> CheckoutAsync() => member.PostAsJsonAsync("/api/v1/me/checkout", new CheckoutRequest(Plans.Plus, PlanPrices.Month), Ct);

    // --- Who may ------------------------------------------------------------------------------------------------------

    [Fact]
    public async Task A_visitor_is_asked_to_sign_in_and_a_member_is_told_there_is_nothing_there()
    {
        foreach (var method in (HttpMethod[])[HttpMethod.Get, HttpMethod.Put, HttpMethod.Delete])
        {
            using var asVisitor = await app.Visitor.SendAsync(Request(method), Ct);
            using var asMember = await member.SendAsync(Request(method), Ct);

            Assert.Equal((method, HttpStatusCode.Unauthorized), (method, asVisitor.StatusCode));
            Assert.Equal((method, HttpStatusCode.NotFound), (method, asMember.StatusCode));
        }
        Assert.Null(await RowAsync());

        static HttpRequestMessage Request(HttpMethod method) =>
            new(method, Settings) { Content = method == HttpMethod.Put ? JsonContent.Create(Nothing with { Provider = "" }) : null };
    }

    // --- What the page shows ------------------------------------------------------------------------------------------

    [Fact]
    public async Task With_nothing_saved_the_page_shows_configuration_and_what_the_provider_still_needs()
    {
        var page = await FinancialsApp.GetAsync<PaymentSettingsDto>(admin, Settings);

        Assert.Equal(("stripe", "configuration", "", "", null, ""),
            (page.Provider, page.ProviderFrom, page.StripeSecretKey, page.StripeWebhookSecret, page.StripePortalUrl, page.StripePortalUrlFrom));
        Assert.Equal(["polar", "stripe", "test"], page.Providers);
        Assert.Equal(["Stripe's secret key isn't set.", "Stripe's webhook signing secret isn't set."], page.Missing);
        Assert.Equal(StripeWithoutKeysApp.Site + "/plans", page.ReturnUrl);
        Assert.Equal(StripeWithoutKeysApp.Site + "/api/financials/api/v1/payments/webhooks/stripe", page.WebhookUrls["stripe"]);
        Assert.Equal(["polar", "stripe", "test"], page.WebhookUrls.Keys.Order());
        Assert.Equal((true, false, null, null, false), (page.CanStoreSecrets, page.HasStored, page.UpdatedAtUtc, page.UpdatedBy, page.KeysUnreadable));
    }

    [Fact]
    public async Task A_save_that_asks_for_nothing_records_nothing()
    {
        var empty = await SavedAsync(Nothing);
        var blank = await SavedAsync(new SavePaymentSettingsRequest(null, "   ", "", null));

        Assert.False(empty.HasStored);
        Assert.False(blank.HasStored);
        Assert.Null(await RowAsync());
    }

    // --- Saving -------------------------------------------------------------------------------------------------------

    [Fact]
    public async Task Stripes_keys_go_in_one_at_a_time_are_stored_encrypted_and_never_come_back()
    {
        var now = app.Time.GetUtcNow().UtcDateTime;

        using var first = await SaveAsync(Nothing with { StripeSecretKey = $"  {SecretKey} " });
        var firstBody = await first.Content.ReadAsStringAsync(Ct);
        var afterKey = (await first.Content.ReadFromJsonAsync<PaymentSettingsDto>(Ct))!;
        using var second = await SaveAsync(Nothing with { StripeWebhookSecret = WebhookSecret });
        var secondBody = await second.Content.ReadAsStringAsync(Ct);
        var afterBoth = (await second.Content.ReadFromJsonAsync<PaymentSettingsDto>(Ct))!;

        Assert.Equal(("settings", "", true, "site-admin", now), (afterKey.StripeSecretKey, afterKey.StripeWebhookSecret, afterKey.HasStored, afterKey.UpdatedBy, afterKey.UpdatedAtUtc!.Value));
        Assert.Equal(["Stripe's webhook signing secret isn't set."], afterKey.Missing);
        Assert.Equal(("stripe", "configuration", "settings", "settings"), (afterBoth.Provider, afterBoth.ProviderFrom, afterBoth.StripeSecretKey, afterBoth.StripeWebhookSecret));
        Assert.Empty(afterBoth.Missing);
        Assert.DoesNotContain(SecretKey, firstBody + secondBody, StringComparison.Ordinal);
        Assert.DoesNotContain(WebhookSecret, firstBody + secondBody, StringComparison.Ordinal);

        var row = await RowAsync();
        Assert.NotNull(row);
        Assert.Equal((null, "site-admin", adminId, now), (row.Provider, row.UpdatedBy, row.UpdatedById, row.UpdatedAtUtc));
        Assert.StartsWith("v1:", row.StripeSecretKey, StringComparison.Ordinal);
        Assert.StartsWith("v1:", row.StripeWebhookSecret, StringComparison.Ordinal);
        Assert.DoesNotContain(SecretKey, row.StripeSecretKey, StringComparison.Ordinal);
        Assert.DoesNotContain(Convert.ToBase64String(Encoding.UTF8.GetBytes(SecretKey)), row.StripeSecretKey, StringComparison.Ordinal);
        // The page read afresh says the same.
        Assert.Equal(afterBoth.Missing, (await FinancialsApp.GetAsync<PaymentSettingsDto>(admin, Settings)).Missing);
    }

    [Theory]
    [InlineData("paypal", null, null, null, "Choose a provider this service has: polar, stripe, test, or none.")]
    [InlineData(null, "pk_live_123", null, null, "Stripe's secret key starts with sk_ (or rk_ for a restricted key).")]
    [InlineData(null, "sk_live_12-3", null, null, "That isn't one of Stripe's keys: they are letters, digits and underscores, at most 255 of them.")]
    [InlineData(null, null, "sk_live_123", null, "Stripe's webhook signing secret starts with whsec_.")]
    [InlineData(null, null, null, "http://billing.stripe.com/p/login/abc", "The customer portal link is an https address.")]
    [InlineData(null, null, null, "billing.stripe.com", "The customer portal link is an https address.")]
    public async Task A_request_that_cant_be_right_is_refused_and_leaves_nothing_behind(string? provider, string? secretKey, string? webhookSecret, string? portal,
        string expected)
    {
        using var refused = await SaveAsync(new SavePaymentSettingsRequest(provider, secretKey, webhookSecret, portal));

        Assert.Equal(expected, await FinancialsApp.ProblemAsync(refused, "payments"));
        Assert.Null(await RowAsync());
    }

    [Fact]
    public async Task Choosing_a_provider_that_couldnt_sell_is_refused_and_leaves_nothing_behind()
    {
        using var refused = await SaveAsync(Nothing with { Provider = "polar" });

        Assert.StartsWith("That would stop plans being sold. Still needed: Polar's access token (Payments:Polar:AccessToken) isn't set.",
            await FinancialsApp.ProblemAsync(refused, "payments"), StringComparison.Ordinal);
        Assert.Null(await RowAsync());
        Assert.Equal("configuration", (await FinancialsApp.GetAsync<PaymentSettingsDto>(admin, Settings)).ProviderFrom);
    }

    [Fact]
    public async Task Choosing_a_provider_that_can_sell_puts_it_in_force_at_once()
    {
        var saved = await SavedAsync(Nothing with { Provider = " Test " });

        Assert.Equal(("test", "settings"), (saved.Provider, saved.ProviderFrom));
        Assert.Empty(saved.Missing);
        Assert.Equal("test", (await RowAsync())!.Provider);
        Assert.Equal("test", (await FinancialsApp.GetAsync<PlanPricesDto>(member, "/api/v1/plans/prices")).Provider);
    }

    [Fact]
    public async Task The_customer_portal_link_is_saved_and_an_empty_one_goes_back_to_configuration()
    {
        var saved = await SavedAsync(Nothing with { StripePortalUrl = " https://billing.stripe.com/p/login/abc " });
        var cleared = await SavedAsync(Nothing with { StripePortalUrl = "" });

        Assert.Equal(("https://billing.stripe.com/p/login/abc", "settings"), (saved.StripePortalUrl, saved.StripePortalUrlFrom));
        Assert.Equal((null, ""), (cleared.StripePortalUrl, cleared.StripePortalUrlFrom));
        Assert.Null((await RowAsync())!.StripePortalUrl);
    }

    [Fact]
    public async Task A_later_save_keeps_what_an_earlier_one_set()
    {
        await SavedAsync(new SavePaymentSettingsRequest(null, SecretKey, WebhookSecret, "https://billing.stripe.com/p/login/abc"));

        var saved = await SavedAsync(Nothing with { Provider = "stripe" });

        Assert.Equal(("stripe", "settings", "settings", "settings", "https://billing.stripe.com/p/login/abc"),
            (saved.Provider, saved.ProviderFrom, saved.StripeSecretKey, saved.StripeWebhookSecret, saved.StripePortalUrl));
        Assert.Empty(saved.Missing);
    }

    // --- Stopping sales ------------------------------------------------------------------------------------------------

    [Fact]
    public async Task Choosing_none_stops_sales_on_purpose()
    {
        await SavedAsync(new SavePaymentSettingsRequest(null, SecretKey, WebhookSecret, null));

        var stopped = await SavedAsync(Nothing with { Provider = "" });
        using var checkout = await CheckoutAsync();

        Assert.Equal(("", "settings"), (stopped.Provider, stopped.ProviderFrom));
        Assert.Empty(stopped.Missing);
        Assert.Equal(HttpStatusCode.ServiceUnavailable, checkout.StatusCode);
        Assert.Null((await FinancialsApp.GetAsync<PlanPricesDto>(member, "/api/v1/plans/prices")).Provider);
    }

    [Fact]
    public async Task Going_back_to_configuration_is_refused_while_the_saved_keys_are_what_sells()
    {
        await SavedAsync(new SavePaymentSettingsRequest(null, SecretKey, WebhookSecret, null));

        using var refused = await admin.DeleteAsync(Settings, Ct);

        Assert.Equal("That would stop plans being sold. Still needed: Stripe's secret key isn't set. Stripe's webhook signing secret isn't set. "
            + "The deployment's configuration doesn't have it. To stop selling on purpose, choose \"None\" first.", await FinancialsApp.ProblemAsync(refused, "payments"));
        Assert.NotNull(await RowAsync());
        Assert.Empty((await FinancialsApp.GetAsync<PaymentSettingsDto>(admin, Settings)).Missing);
    }

    [Fact]
    public async Task Going_back_to_configuration_deletes_what_was_saved_keys_included()
    {
        await SavedAsync(new SavePaymentSettingsRequest("", SecretKey, WebhookSecret, null));

        using var cleared = await admin.DeleteAsync(Settings, Ct);
        var page = await FinancialsApp.ReadAsync<PaymentSettingsDto>(cleared);

        Assert.Equal(("stripe", "configuration", "", false), (page.Provider, page.ProviderFrom, page.StripeSecretKey, page.HasStored));
        Assert.Equal(2, page.Missing.Count);
        Assert.Null(await RowAsync());
    }

    [Fact]
    public async Task Going_back_to_configuration_with_nothing_saved_changes_nothing()
    {
        using var cleared = await admin.DeleteAsync(Settings, Ct);

        Assert.False((await FinancialsApp.ReadAsync<PaymentSettingsDto>(cleared)).HasStored);
    }

    // --- What is saved is what is used ----------------------------------------------------------------------------------

    [Fact]
    public async Task Plans_cant_be_bought_until_the_provider_has_its_keys()
    {
        var asked = app.Outside.Asked.Count;

        using var checkout = await CheckoutAsync();

        Assert.Equal(HttpStatusCode.ServiceUnavailable, checkout.StatusCode);
        Assert.Equal("application/problem+json", checkout.Content.Headers.ContentType?.MediaType);
        Assert.Contains("Plans can't be bought here yet.", await checkout.Content.ReadAsStringAsync(Ct), StringComparison.Ordinal);
        await using var db = app.Context();
        Assert.False(await db.CheckoutSessions.AnyAsync(c => c.UserId == memberId, Ct));
        Assert.Equal(asked, app.Outside.Asked.Count);
    }

    [Fact]
    public async Task A_checkout_goes_to_Stripe_with_the_key_an_admin_saved_last_at_the_buyers_price()
    {
        await SavedAsync(new SavePaymentSettingsRequest(null, "sk_test_the_first", WebhookSecret, null));
        await SavedAsync(Nothing with { StripeSecretKey = SecretKey });

        using var checkout = await CheckoutAsync();

        Assert.Equal("https://checkout.stripe.test/c/pay/cs_test_1", (await FinancialsApp.ReadAsync<CheckoutDto>(checkout)).Url);
        await using var db = app.Context();
        var session = await db.CheckoutSessions.AsNoTracking().SingleAsync(c => c.UserId == memberId, Ct);
        Assert.Equal(("stripe", Plans.Plus, PlanPrices.Month, 2.49m, "EUR", null), (session.Provider, session.Plan, session.Interval, session.Amount, session.Currency, session.CompletedAtUtc));
        var asked = app.Outside.Asked.Last(r => r.Url.AbsoluteUri.StartsWith(OutsideWorld.Stripe, StringComparison.Ordinal));
        Assert.Equal((HttpMethod.Post, "/v1/checkout/sessions", $"Bearer {SecretKey}"), (asked.Method, asked.Url.AbsolutePath, asked.Authorization));
        var form = asked.Body.Split('&').Select(Uri.UnescapeDataString).ToList();
        Assert.Contains($"client_reference_id={session.Id}", form);
        Assert.Contains("line_items[0][price_data][unit_amount]=249", form);
        Assert.Contains("line_items[0][price_data][currency]=eur", form);
        Assert.Contains("line_items[0][price_data][recurring][interval]=month", form);
        Assert.Contains($"success_url={StripeWithoutKeysApp.Site}/plans?checkout=done", form);
        Assert.Contains($"cancel_url={StripeWithoutKeysApp.Site}/plans", form);
    }

    [Fact]
    public async Task A_checkout_Stripe_doesnt_answer_is_a_bad_gateway_and_charges_nothing()
    {
        await SavedAsync(new SavePaymentSettingsRequest(null, SecretKey, WebhookSecret, null));
        app.Outside.StripeDown = true;

        using var checkout = await CheckoutAsync();

        Assert.Equal(HttpStatusCode.BadGateway, checkout.StatusCode);
        Assert.Equal("application/problem+json", checkout.Content.Headers.ContentType?.MediaType);
        var body = await checkout.Content.ReadAsStringAsync(Ct);
        Assert.Contains("The payment provider didn't answer; try again in a moment.", body, StringComparison.Ordinal);
        // What Stripe said stays in the log.
        Assert.DoesNotContain("having a moment", body, StringComparison.Ordinal);
        await using var db = app.Context();
        Assert.Null((await db.CheckoutSessions.AsNoTracking().SingleAsync(c => c.UserId == memberId, Ct)).CompletedAtUtc);
        Assert.False(await db.Subscriptions.AnyAsync(s => s.UserId == memberId, Ct));
    }

    [Fact]
    public async Task Stripes_webhooks_are_checked_against_the_signing_secret_an_admin_saved()
    {
        const string Event = """{"id":"evt_1","type":"customer.created","data":{"object":{"id":"cus_1"}}}""";

        using var before = await StripeWebhookAsync(Event, WebhookSecret);
        await SavedAsync(new SavePaymentSettingsRequest(null, SecretKey, WebhookSecret, null));
        using var signed = await StripeWebhookAsync(Event, WebhookSecret);
        using var forged = await StripeWebhookAsync(Event, "whsec_someone_elses");
        using var unsigned = await StripeWebhookAsync(Event, null);

        Assert.Equal(HttpStatusCode.BadRequest, before.StatusCode);
        Assert.Equal(HttpStatusCode.OK, signed.StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, forged.StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, unsigned.StatusCode);
    }

    private async Task<HttpResponseMessage> StripeWebhookAsync(string body, string? secret)
    {
        using var request = new HttpRequestMessage(HttpMethod.Post, "/api/v1/payments/webhooks/stripe") { Content = new StringContent(body, Encoding.UTF8, "application/json") };
        if (secret is not null)
        {
            request.Headers.Add(StripePaymentProvider.SignatureHeader, PaymentSignature.Sign(body, secret, app.Time.GetUtcNow()));
        }
        return await app.Visitor.SendAsync(request, Ct);
    }

    // --- Another instance, and a settings key that changed --------------------------------------------------------------

    [Fact]
    public async Task What_another_instance_saved_is_in_force_once_the_settings_are_read_again()
    {
        await using (var db = app.Context())
        {
            db.PaymentSettings.Add(new PaymentSettings { Id = PaymentSettings.OnlyId, Provider = "test", UpdatedAtUtc = app.Time.GetUtcNow().UtcDateTime, UpdatedBy = "someone-else" });
            await db.SaveChangesAsync(Ct);
        }
        var stale = await FinancialsApp.GetAsync<PaymentSettingsDto>(admin, Settings);

        await app.ReloadPaymentSettingsAsync();
        var fresh = await FinancialsApp.GetAsync<PaymentSettingsDto>(admin, Settings);

        Assert.Equal(("stripe", false), (stale.Provider, stale.HasStored));
        Assert.Equal(("test", "settings", true, "someone-else"), (fresh.Provider, fresh.ProviderFrom, fresh.HasStored, fresh.UpdatedBy));
    }

    [Fact]
    public async Task A_save_is_checked_against_the_row_as_it_is_not_as_this_instance_last_read_it()
    {
        // Another instance stopped sales a moment ago; this one hasn't read that yet.
        await using (var db = app.Context())
        {
            db.PaymentSettings.Add(new PaymentSettings { Id = PaymentSettings.OnlyId, Provider = "", UpdatedAtUtc = app.Time.GetUtcNow().UtcDateTime });
            await db.SaveChangesAsync(Ct);
        }

        var saved = await SavedAsync(Nothing with { StripePortalUrl = "https://billing.stripe.com/p/login/abc" });

        Assert.Equal(("", "settings"), (saved.Provider, saved.ProviderFrom));
        Assert.Equal("", (await RowAsync())!.Provider);
    }

    [Fact]
    public async Task A_stored_key_that_cant_be_decrypted_counts_as_not_set_and_the_page_says_so()
    {
        await SavedAsync(new SavePaymentSettingsRequest(null, SecretKey, WebhookSecret, null));
        await using (var db = app.Context())
        {
            await db.PaymentSettings.ExecuteUpdateAsync(s => s.SetProperty(p => p.StripeSecretKey, "v1:bm90IHdoYXQgd2FzIHNhdmVkIGhlcmUgYXQgYWxsLCBub3QgYXQgYWxs"), Ct);
        }
        await app.ReloadPaymentSettingsAsync();

        var page = await FinancialsApp.GetAsync<PaymentSettingsDto>(admin, Settings);
        using var checkout = await CheckoutAsync();
        var entered = await SavedAsync(Nothing with { StripeSecretKey = SecretKey });

        Assert.Equal((true, "", "settings"), (page.KeysUnreadable, page.StripeSecretKey, page.StripeWebhookSecret));
        Assert.Equal(["Stripe's secret key isn't set."], page.Missing);
        Assert.Equal(HttpStatusCode.ServiceUnavailable, checkout.StatusCode);
        Assert.Equal((false, "settings"), (entered.KeysUnreadable, entered.StripeSecretKey));
        Assert.Empty(entered.Missing);
    }
}
