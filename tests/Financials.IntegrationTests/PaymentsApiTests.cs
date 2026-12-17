using System.Net;
using System.Net.Http.Json;
using System.Text;
using Financials.API.Apis;
using Financials.API.Payments;
using Financials.Data;
using Microsoft.EntityFrameworkCore;
using TvTracker;
using TvTracker.IntegrationEvents;
using TvTracker.Payments;

namespace Financials.IntegrationTests;

/// <summary>
/// Buying a plan, asked over HTTP where the test provider sells (<see cref="FinancialsApp"/>): who may ask, the price
/// a buyer is shown and charged, what a checkout stores, the webhook that pays for it and what it answers a provider
/// that must or mustn't send again, and a member's subscription and records afterwards. Each test is a member of its
/// own.
/// </summary>
public sealed class PaymentsApiTests : IClassFixture<FinancialsApp>, IDisposable
{
    private readonly FinancialsApp app;
    private readonly string memberId = $"member-{Guid.NewGuid():N}";
    private readonly HttpClient member;

    public PaymentsApiTests(FinancialsApp app)
    {
        this.app = app;
        member = app.ClientFor(memberId, "Ines");
        (app.Outside.Region, app.Outside.IdentityDown) = ("DE", false);
    }

    public void Dispose() => member.Dispose();

    private Task<HttpResponseMessage> CheckoutAsync(string plan = Plans.Plus, string interval = PlanPrices.Month, HttpClient? buyer = null) =>
        (buyer ?? member).PostAsJsonAsync("/api/v1/me/checkout", new CheckoutRequest(plan, interval), Ct);

    private async Task<CheckoutSession?> SessionAsync(string? userId = null)
    {
        await using var db = app.Context();
        return await db.CheckoutSessions.AsNoTracking().Where(c => c.UserId == (userId ?? memberId)).OrderByDescending(c => c.CreatedAtUtc).FirstOrDefaultAsync(Ct);
    }

    private static string Paid(Guid session, string subscription, string? payment = null, string? id = null) =>
        $$"""{"id":"{{id ?? $"evt_{Guid.NewGuid():N}"}}","type":"payment.succeeded","subscription":"{{subscription}}","session":"{{session}}","payment":"{{payment ?? $"pay_{Guid.NewGuid():N}"}}","amount":2.49,"currency":"EUR"}""";

    /// <summary>
    /// The member checks out and the provider says it was paid; the provider's id for the subscription comes back.
    /// </summary>
    private async Task<string> SubscribeAsync()
    {
        using var checkout = await CheckoutAsync();
        Assert.Equal(HttpStatusCode.OK, checkout.StatusCode);
        var subscription = $"sub_{Guid.NewGuid():N}";
        using var paid = await app.TestWebhookAsync(Paid((await SessionAsync())!.Id, subscription));
        Assert.Equal(HttpStatusCode.OK, paid.StatusCode);
        return subscription;
    }

    // --- Who may ------------------------------------------------------------------------------------------------------

    [Fact]
    public async Task A_visitor_is_asked_to_sign_in_before_anything_about_plans_or_their_own_records()
    {
        (HttpMethod Method, string Url)[] routes =
        [
            (HttpMethod.Get, "/api/v1/plans/prices"), (HttpMethod.Get, "/api/v1/me/subscription"), (HttpMethod.Post, "/api/v1/me/checkout"),
            (HttpMethod.Post, "/api/v1/me/subscription/cancel"), (HttpMethod.Post, "/api/v1/me/subscription/resume"), (HttpMethod.Get, "/api/v1/me/export")
        ];

        foreach (var (method, url) in routes)
        {
            using var request = new HttpRequestMessage(method, url) { Content = method == HttpMethod.Post ? JsonContent.Create(new CheckoutRequest(Plans.Plus, PlanPrices.Month)) : null };
            using var answer = await app.Visitor.SendAsync(request, Ct);

            Assert.Equal((url, HttpStatusCode.Unauthorized), (url, answer.StatusCode));
        }
    }

    [Theory]
    [InlineData(FeatureFlags.Plans)]
    [InlineData(FeatureFlags.Payments)]
    public async Task With_plans_or_payments_switched_off_buying_is_gone_but_records_and_webhooks_are_not(string flag)
    {
        var subscription = await SubscribeAsync();
        app.Off.Add(flag);
        try
        {
            // Asked as a client of its own: the member's answer for the flag is kept a few seconds.
            using var asking = app.ClientFor(memberId);
            asking.DefaultRequestHeaders.Add(TvTracker.Tests.TestSignIn.EmailHeader, $"{Guid.NewGuid():N}@example.org");
            using var prices = await asking.GetAsync("/api/v1/plans/prices", Ct);
            using var mine = await asking.GetAsync("/api/v1/me/subscription", Ct);
            using var checkout = await CheckoutAsync(buyer: asking);
            using var cancel = await asking.PostAsync("/api/v1/me/subscription/cancel", null, Ct);
            var export = await FinancialsApp.GetAsync<PaymentsExportDto>(asking, "/api/v1/me/export");
            using var renewal = await app.TestWebhookAsync(
                $$"""{"id":"evt_{{Guid.NewGuid():N}}","type":"payment.succeeded","subscription":"{{subscription}}","payment":"pay_{{Guid.NewGuid():N}}","amount":2.49,"currency":"EUR"}""");

            Assert.Equal(HttpStatusCode.NotFound, prices.StatusCode);
            Assert.Equal(HttpStatusCode.NotFound, mine.StatusCode);
            Assert.Equal(HttpStatusCode.NotFound, checkout.StatusCode);
            Assert.Equal(HttpStatusCode.NotFound, cancel.StatusCode);
            Assert.True(export.Subscription!.Active);
            Assert.Equal(HttpStatusCode.OK, renewal.StatusCode);
            await using var db = app.Context();
            Assert.Equal(2, await db.Receipts.CountAsync(r => r.UserId == memberId, Ct));
        }
        finally
        {
            app.Off.Remove(flag);
        }
    }

    // --- Prices -------------------------------------------------------------------------------------------------------

    [Fact]
    public async Task Prices_are_those_of_the_buyers_region_and_say_who_sells()
    {
        var german = await FinancialsApp.GetAsync<PlanPricesDto>(member, "/api/v1/plans/prices");
        app.Outside.Region = "BR";
        var elsewhere = await FinancialsApp.GetAsync<PlanPricesDto>(member, "/api/v1/plans/prices");
        app.Outside.Region = null;
        var nowhere = await FinancialsApp.GetAsync<PlanPricesDto>(member, "/api/v1/plans/prices");

        // The stores taken from are a list, which a record compares by reference: StorePurchasesApiTests has them.
        Assert.Equal(new PlanPricesDto("EUR", 2.49m, 24.99m, 4.49m, 44.99m, "test"), german with { Stores = null });
        Assert.Equal(new PlanPricesDto("USD", 2.99m, 29.99m, 4.99m, 49.99m, "test"), elsewhere with { Stores = null });
        Assert.Equal(elsewhere with { Stores = null }, nowhere with { Stores = null });
    }

    [Fact]
    public async Task Without_Identitys_answer_the_default_prices_are_shown()
    {
        app.Outside.IdentityDown = true;

        var prices = await FinancialsApp.GetAsync<PlanPricesDto>(member, "/api/v1/plans/prices");

        Assert.Equal(("USD", 2.99m), (prices.Currency, prices.PlusMonth));
    }

    // --- Checkout -----------------------------------------------------------------------------------------------------

    [Fact]
    public async Task A_checkout_is_stored_for_the_buyer_at_their_regions_price_and_leads_to_the_providers_page()
    {
        var now = app.Time.GetUtcNow().UtcDateTime;

        using var checkout = await CheckoutAsync(Plans.Family, PlanPrices.Year);

        var url = (await FinancialsApp.ReadAsync<CheckoutDto>(checkout)).Url;
        var session = await SessionAsync();
        Assert.NotNull(session);
        Assert.Equal((memberId, "test", Plans.Family, PlanPrices.Year, 44.99m, "EUR", now, null),
            (session.UserId, session.Provider, session.Plan, session.Interval, session.Amount, session.Currency, session.CreatedAtUtc, session.CompletedAtUtc));
        Assert.Equal($"/dev/payments/checkout?session={session.Id}&plan=family&interval=year&amount=44.99&currency=EUR", url);
    }

    [Theory]
    [InlineData("free", "month")]
    [InlineData("gold", "month")]
    [InlineData("Plus", "month")]
    [InlineData("plus", "week")]
    [InlineData("plus", "")]
    public async Task A_plan_that_isnt_sold_or_a_term_that_isnt_offered_is_refused(string plan, string interval)
    {
        using var refused = await CheckoutAsync(plan, interval);

        Assert.Equal("Choose plus or family, by the month or the year.", await FinancialsApp.ProblemAsync(refused, "plan"));
        Assert.Null(await SessionAsync());
    }

    [Fact]
    public async Task A_checkout_isnt_made_at_a_guessed_price_when_Identity_doesnt_answer()
    {
        app.Outside.IdentityDown = true;

        using var checkout = await CheckoutAsync();

        Assert.Equal(HttpStatusCode.ServiceUnavailable, checkout.StatusCode);
        Assert.Equal("application/problem+json", checkout.Content.Headers.ContentType?.MediaType);
        Assert.Contains("Your account couldn't be read just now; try again in a moment.", await checkout.Content.ReadAsStringAsync(Ct), StringComparison.Ordinal);
        Assert.Null(await SessionAsync());
    }

    [Fact]
    public async Task A_second_checkout_while_a_subscription_runs_is_refused()
    {
        await SubscribeAsync();
        var first = await SessionAsync();

        using var second = await CheckoutAsync(Plans.Family);

        Assert.Equal(HttpStatusCode.Conflict, second.StatusCode);
        Assert.Contains("You already have a subscription; cancel it before buying another plan.", await second.Content.ReadAsStringAsync(Ct), StringComparison.Ordinal);
        Assert.Equal(first!.Id, (await SessionAsync())!.Id);
    }

    // --- The webhook --------------------------------------------------------------------------------------------------

    [Fact]
    public async Task A_paid_checkout_starts_the_buyers_subscription_and_tells_the_other_services()
    {
        var now = app.Time.GetUtcNow().UtcDateTime;
        using var checkout = await CheckoutAsync();
        var session = (await SessionAsync())!;
        var subscription = $"sub_{Guid.NewGuid():N}";

        using var paid = await app.TestWebhookAsync(Paid(session.Id, subscription));

        Assert.Equal(HttpStatusCode.OK, paid.StatusCode);
        var mine = await FinancialsApp.GetAsync<SubscriptionDto>(member, "/api/v1/me/subscription");
        Assert.Equal((Plans.Plus, PlanPrices.Month, true, false, now.AddMonths(1), null, "test", $"/dev/payments/subscription?id={subscription}&interval=month"),
            (mine.Plan, mine.Interval, mine.Active, mine.CancelAtPeriodEnd, mine.CurrentPeriodEndUtc, mine.EndedAtUtc, mine.Provider, mine.ManageUrl));
        Assert.Equal(now, (await SessionAsync())!.CompletedAtUtc);
        Assert.Single(app.Bus.Of<SubscriptionStartedIntegrationEvent>(), e => e.UserId == memberId && e.Plan == Plans.Plus);
    }

    [Fact]
    public async Task The_same_event_sent_again_is_acknowledged_and_applied_once()
    {
        using var checkout = await CheckoutAsync();
        var body = Paid((await SessionAsync())!.Id, $"sub_{Guid.NewGuid():N}");

        using var first = await app.TestWebhookAsync(body);
        using var again = await app.TestWebhookAsync(body);

        Assert.Equal(HttpStatusCode.OK, first.StatusCode);
        Assert.Equal(HttpStatusCode.OK, again.StatusCode);
        await using var db = app.Context();
        Assert.Equal(1, await db.Receipts.CountAsync(r => r.UserId == memberId, Ct));
    }

    [Fact]
    public async Task A_payment_for_a_checkout_the_app_doesnt_know_is_answered_so_the_provider_sends_it_again()
    {
        using var unknown = await app.TestWebhookAsync(Paid(Guid.NewGuid(), $"sub_{Guid.NewGuid():N}"));

        Assert.Equal(HttpStatusCode.UnprocessableEntity, unknown.StatusCode);
    }

    [Fact]
    public async Task A_second_subscription_paid_for_someone_who_has_one_is_a_conflict_and_isnt_applied()
    {
        using var first = await CheckoutAsync();
        var one = (await SessionAsync())!;
        app.Time.Advance(TimeSpan.FromSeconds(1));
        using var second = await CheckoutAsync(Plans.Family);
        var two = (await SessionAsync())!;

        using var paidOne = await app.TestWebhookAsync(Paid(one.Id, $"sub_{Guid.NewGuid():N}"));
        using var paidTwo = await app.TestWebhookAsync(Paid(two.Id, $"sub_{Guid.NewGuid():N}"));

        Assert.NotEqual(one.Id, two.Id);
        Assert.Equal(HttpStatusCode.OK, paidOne.StatusCode);
        Assert.Equal(HttpStatusCode.Conflict, paidTwo.StatusCode);
        Assert.Equal(Plans.Plus, (await FinancialsApp.GetAsync<SubscriptionDto>(member, "/api/v1/me/subscription")).Plan);
    }

    [Fact]
    public async Task A_webhook_that_isnt_signed_by_the_provider_or_is_stale_is_refused_with_nothing_applied()
    {
        using var checkout = await CheckoutAsync();
        var body = Paid((await SessionAsync())!.Id, $"sub_{Guid.NewGuid():N}");
        using var stale = new HttpRequestMessage(HttpMethod.Post, "/api/v1/payments/webhooks/test") { Content = new StringContent(body, Encoding.UTF8, "application/json") };
        stale.Headers.Add(PaymentSignature.Header, PaymentSignature.Sign(body, FinancialsApp.TestWebhookSecret, app.Time.GetUtcNow().AddMinutes(-10)));

        using var unsigned = await app.TestWebhookAsync(body, secret: null);
        using var forged = await app.TestWebhookAsync(body, secret: "someone-elses-secret");
        using var old = await app.Visitor.SendAsync(stale, Ct);
        // Signed for the test provider, sent to another's address.
        using var misdirected = await app.TestWebhookAsync(body, provider: "stripe");

        Assert.Equal(HttpStatusCode.BadRequest, unsigned.StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, forged.StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, old.StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, misdirected.StatusCode);
        using var mine = await member.GetAsync("/api/v1/me/subscription", Ct);
        Assert.Equal(HttpStatusCode.NoContent, mine.StatusCode);
    }

    [Fact]
    public async Task A_webhook_for_a_provider_the_service_doesnt_have_finds_nothing()
    {
        using var answer = await app.TestWebhookAsync("{}", provider: "paypal");

        Assert.Equal(HttpStatusCode.NotFound, answer.StatusCode);
    }

    [Fact]
    public async Task A_signed_webhook_the_app_cant_read_or_doesnt_act_on_is_a_bad_request()
    {
        using var notJson = await app.TestWebhookAsync("not json");
        using var noSubscription = await app.TestWebhookAsync("""{"id":"evt_1","type":"payment.succeeded"}""");
        using var otherType = await app.TestWebhookAsync("""{"id":"evt_2","type":"customer.created","subscription":"sub_1"}""");

        Assert.Equal(HttpStatusCode.BadRequest, notJson.StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, noSubscription.StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, otherType.StatusCode);
    }

    [Fact]
    public async Task A_webhook_body_larger_than_any_providers_event_is_turned_away_unread()
    {
        using var answer = await app.TestWebhookAsync(new string('x', PaymentsApi.MaxWebhookBodyBytes + 1));

        Assert.Equal(HttpStatusCode.RequestEntityTooLarge, answer.StatusCode);
    }

    [Theory]
    [InlineData("subscription.cancel_scheduled")]
    [InlineData("subscription.resumed")]
    [InlineData("subscription.ended")]
    public async Task A_change_to_a_subscription_the_app_doesnt_have_is_acknowledged(string type)
    {
        using var answer = await app.TestWebhookAsync($$"""{"id":"evt_{{Guid.NewGuid():N}}","type":"{{type}}","subscription":"sub_{{Guid.NewGuid():N}}"}""");

        Assert.Equal(HttpStatusCode.OK, answer.StatusCode);
    }

    // --- The member's subscription ---------------------------------------------------------------------------------------

    [Fact]
    public async Task Someone_who_never_bought_a_plan_has_no_subscription_and_nothing_to_cancel_or_resume()
    {
        using var mine = await member.GetAsync("/api/v1/me/subscription", Ct);
        using var cancel = await member.PostAsync("/api/v1/me/subscription/cancel", null, Ct);
        using var resume = await member.PostAsync("/api/v1/me/subscription/resume", null, Ct);

        Assert.Equal(HttpStatusCode.NoContent, mine.StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, cancel.StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, resume.StatusCode);
    }

    [Fact]
    public async Task Cancelling_keeps_the_plan_to_the_end_of_the_period_and_resuming_takes_it_back()
    {
        await SubscribeAsync();

        using var cancel = await member.PostAsync("/api/v1/me/subscription/cancel", null, Ct);
        var cancelled = await FinancialsApp.ReadAsync<SubscriptionDto>(cancel);
        using var resume = await member.PostAsync("/api/v1/me/subscription/resume", null, Ct);
        var resumed = await FinancialsApp.ReadAsync<SubscriptionDto>(resume);

        Assert.Equal((true, true), (cancelled.Active, cancelled.CancelAtPeriodEnd));
        Assert.Equal((true, false), (resumed.Active, resumed.CancelAtPeriodEnd));
        Assert.False((await FinancialsApp.GetAsync<SubscriptionDto>(member, "/api/v1/me/subscription")).CancelAtPeriodEnd);
    }

    [Fact]
    public async Task A_subscription_the_provider_ended_is_shown_as_over_with_no_page_to_manage_it_and_another_can_be_bought()
    {
        var subscription = await SubscribeAsync();

        using var ended = await app.TestWebhookAsync($$"""{"id":"evt_{{Guid.NewGuid():N}}","type":"subscription.ended","subscription":"{{subscription}}"}""");
        var mine = await FinancialsApp.GetAsync<SubscriptionDto>(member, "/api/v1/me/subscription");
        using var cancel = await member.PostAsync("/api/v1/me/subscription/cancel", null, Ct);
        using var again = await CheckoutAsync();

        Assert.Equal(HttpStatusCode.OK, ended.StatusCode);
        Assert.Equal((false, null), (mine.Active, mine.ManageUrl));
        Assert.NotNull(mine.EndedAtUtc);
        Assert.Equal(HttpStatusCode.NotFound, cancel.StatusCode);
        Assert.Equal(HttpStatusCode.OK, again.StatusCode);
        Assert.Single(app.Bus.Of<SubscriptionEndedIntegrationEvent>(), e => e.UserId == memberId);
    }

    [Fact]
    public async Task The_export_has_the_members_subscription_receipts_and_checkouts_and_nobody_elses()
    {
        await SubscribeAsync();
        using var other = app.ClientFor($"member-{Guid.NewGuid():N}");
        using var theirs = await CheckoutAsync(Plans.Family, PlanPrices.Year, other);

        var export = await FinancialsApp.GetAsync<PaymentsExportDto>(member, "/api/v1/me/export");
        using var stranger = app.ClientFor($"member-{Guid.NewGuid():N}");
        var none = await FinancialsApp.GetAsync<PaymentsExportDto>(stranger, "/api/v1/me/export");

        Assert.Equal((Plans.Plus, true), (export.Subscription!.Plan, export.Subscription.Active));
        var receipt = Assert.Single(export.Receipts);
        Assert.Equal((Plans.Plus, PlanPrices.Month, 2.49m, "EUR", "test", 0m), (receipt.Plan, receipt.Interval, receipt.Amount, receipt.Currency, receipt.Provider, receipt.RefundedAmount));
        var checkout = Assert.Single(export.Checkouts);
        Assert.Equal((Plans.Plus, 2.49m, "EUR", "test"), (checkout.Plan, checkout.Amount, checkout.Currency, checkout.Provider));
        Assert.NotNull(checkout.CompletedAtUtc);
        Assert.Equal(HttpStatusCode.OK, theirs.StatusCode);
        Assert.Null(none.Subscription);
        Assert.Empty(none.Receipts);
        Assert.Empty(none.Checkouts);
    }
}
