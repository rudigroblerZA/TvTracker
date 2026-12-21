using System.Net;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json.Nodes;
using Financials.API.Apis;
using Financials.API.Payments;
using Financials.API.Services;
using Financials.Data;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using TvTracker.IntegrationEvents;

namespace Financials.IntegrationTests;

/// <summary>
/// A plan bought in the Android app through Google Play (<see cref="GooglePlayApp"/>): the app presents the purchase's
/// token, the service asks Play what it is, and the subscription, its receipts and the plan follow what Play says, at
/// once and as it renews, is cancelled, runs out or is refunded. Play is the test's own (<see cref="OutsideWorld"/>);
/// each test is a member, and a purchase, of its own.
/// </summary>
public sealed class StorePurchasesApiTests : IClassFixture<GooglePlayApp>, IDisposable
{
    private readonly GooglePlayApp app;
    private readonly string memberId = $"member-{Guid.NewGuid():N}";
    private readonly string token = $"play-token-{Guid.NewGuid():N}-{new string('x', 200)}";
    private readonly string order = $"GPA.{Guid.NewGuid():N}";
    private readonly HttpClient member;

    public StorePurchasesApiTests(GooglePlayApp app)
    {
        this.app = app;
        member = app.ClientFor(memberId, "Ines");
        app.Outside.GoogleDown = false;
    }

    public void Dispose() => member.Dispose();

    private DateTime Now => app.Time.GetUtcNow().UtcDateTime;

    /// <summary>
    /// A purchase as Play's subscriptionsv2.get describes one.
    /// </summary>
    private string Purchase(string product = "plus_month", string state = PlayPurchase.Active, DateTime? expiry = null, string? order = null,
        bool autoRenew = true, string? tag = null, bool acknowledged = false, string? linked = null) => new JsonObject
        {
            ["kind"] = "androidpublisher#subscriptionPurchaseV2",
            ["subscriptionState"] = state,
            ["acknowledgementState"] = acknowledged ? "ACKNOWLEDGEMENT_STATE_ACKNOWLEDGED" : "ACKNOWLEDGEMENT_STATE_PENDING",
            ["linkedPurchaseToken"] = linked,
            ["externalAccountIdentifiers"] = new JsonObject { ["obfuscatedExternalAccountId"] = tag ?? StoreProducts.AccountTag(memberId) },
            ["lineItems"] = new JsonArray(new JsonObject
            {
                ["productId"] = product,
                ["expiryTime"] = (expiry ?? Now.AddMonths(1)).ToString("yyyy-MM-ddTHH:mm:ss.fffZ", System.Globalization.CultureInfo.InvariantCulture),
                ["latestSuccessfulOrderId"] = order ?? this.order,
                ["autoRenewingPlan"] = new JsonObject
                {
                    ["autoRenewEnabled"] = autoRenew,
                    ["recurringPrice"] = new JsonObject { ["currencyCode"] = "ZAR", ["units"] = "54", ["nanos"] = 990000000 }
                }
            })
        }.ToJsonString();

    private Task<HttpResponseMessage> ClaimAsync(string? purchaseToken = null, string store = StoreProducts.GooglePlay, HttpClient? as_ = null) =>
        (as_ ?? member).PostAsJsonAsync("/api/v1/me/store-purchases", new StorePurchaseRequest(store, purchaseToken ?? token), Ct);

    /// <summary>
    /// Play has the purchase and the member's app presents it.
    /// </summary>
    private async Task BuyAsync()
    {
        app.Outside.PlayPurchases[token] = Purchase();
        using var claimed = await ClaimAsync();
        Assert.Equal(HttpStatusCode.OK, claimed.StatusCode);
    }

    /// <summary>
    /// A Pub/Sub push of a Play notification about the purchase.
    /// </summary>
    private Task<HttpResponseMessage> NotifyAsync(JsonObject? notification = null, string? secret = GooglePlayApp.NotificationToken, string? about = null)
    {
        var inner = notification ?? new JsonObject { ["subscriptionNotification"] = new JsonObject { ["version"] = "1.0", ["notificationType"] = 2, ["purchaseToken"] = about ?? token } };
        inner["packageName"] ??= GooglePlayApp.Package;
        var body = new JsonObject
        {
            ["message"] = new JsonObject { ["data"] = Convert.ToBase64String(Encoding.UTF8.GetBytes(inner.ToJsonString())), ["messageId"] = "1" },
            ["subscription"] = "projects/couch/subscriptions/play"
        };
        return app.Visitor.PostAsync($"/api/v1/payments/stores/googleplay/notifications{(secret is null ? "" : $"?token={secret}")}",
            new StringContent(body.ToJsonString(), Encoding.UTF8, "application/json"), Ct);
    }

    private async Task<Subscription?> SubscriptionAsync(string? purchaseToken = null)
    {
        await using var db = app.Context();
        return await db.Subscriptions.AsNoTracking().SingleOrDefaultAsync(s => s.ProviderSubscriptionId == (purchaseToken ?? token), Ct);
    }

    private async Task<List<PaymentReceipt>> ReceiptsAsync()
    {
        await using var db = app.Context();
        return await db.Receipts.AsNoTracking().Where(r => r.UserId == memberId).OrderBy(r => r.PeriodEndUtc).ToListAsync(Ct);
    }

    private List<OutsideWorld.Request> AskedOfPlay(string ending) =>
        [.. app.Outside.Asked.Where(r => r.Url.AbsoluteUri.Contains(Uri.EscapeDataString(token), StringComparison.Ordinal) && r.Url.AbsolutePath.EndsWith(ending, StringComparison.Ordinal))];

    // --- Buying -------------------------------------------------------------------------------------------------------

    [Fact]
    public async Task The_prices_say_which_stores_purchases_are_taken_from()
    {
        var prices = await FinancialsApp.GetAsync<PlanPricesDto>(member, "/api/v1/plans/prices");

        Assert.Equal([StoreProducts.GooglePlay], prices.Stores);
        Assert.Equal(StoreProducts.AccountTag(memberId), prices.StoreAccount);
    }

    [Fact]
    public async Task An_admin_can_check_that_Play_has_every_product_ready_to_buy()
    {
        using var admin = app.Admin();
        app.Outside.PlayProducts = """
            {"subscriptions":[
              {"productId":"plus_month","basePlans":[{"basePlanId":"monthly","state":"ACTIVE"}]},
              {"productId":"plus_year","basePlans":[{"basePlanId":"yearly","state":"DRAFT"}]},
              {"productId":"family_month","basePlans":[{"basePlanId":"old","state":"INACTIVE"},{"basePlanId":"monthly","state":"ACTIVE"}]},
              {"productId":"a_hat","basePlans":[{"basePlanId":"monthly","state":"ACTIVE"}]}
            ]}
            """;

        var check = await FinancialsApp.GetAsync<StoreCheckDto>(admin, "/api/v1/admin/payments/stores/googleplay/check");

        Assert.Equal((true, false), (check.Configured, check.Ready));
        Assert.Equal(
            [("plus_month", PlayProduct.Ready), ("plus_year", PlayProduct.NoActiveBasePlan), ("family_month", PlayProduct.Ready), ("family_year", PlayProduct.Missing)],
            check.Products.Select(p => (p.Id, p.State)));
        Assert.NotNull(check.Problem);
        // Not for members: the answer names what the business sells and how its store account is set up.
        using var asMember = await member.GetAsync("/api/v1/admin/payments/stores/googleplay/check", Ct);
        Assert.Equal(HttpStatusCode.NotFound, asMember.StatusCode);
    }

    [Fact]
    public async Task The_check_says_what_Google_said_when_it_wont_answer_as_the_service_account()
    {
        using var admin = app.Admin();
        app.Outside.GoogleDown = true;
        try
        {
            var check = await FinancialsApp.GetAsync<StoreCheckDto>(admin, "/api/v1/admin/payments/stores/googleplay/check");

            Assert.Equal((true, false), (check.Configured, check.Ready));
            Assert.Contains("Google Play couldn't be asked", check.Problem, StringComparison.Ordinal);
            Assert.Empty(check.Products);
        }
        finally
        {
            app.Outside.GoogleDown = false;
        }
    }

    [Fact]
    public async Task A_purchase_Play_confirms_starts_the_members_subscription_at_what_Play_charged_and_is_acknowledged()
    {
        app.Outside.PlayPurchases[token] = Purchase(product: "family_year", expiry: Now.AddYears(1));

        using var claimed = await ClaimAsync();

        var mine = await FinancialsApp.ReadAsync<SubscriptionDto>(claimed);
        Assert.Equal((Plans.Family, PlanPrices.Year, true, false, Now.AddYears(1), StoreProducts.GooglePlay, true),
            (mine.Plan, mine.Interval, mine.Active, mine.CancelAtPeriodEnd, mine.CurrentPeriodEndUtc, mine.Provider, mine.AtStore));
        Assert.Equal($"https://play.google.com/store/account/subscriptions?package={GooglePlayApp.Package}", mine.ManageUrl);
        var receipt = Assert.Single(await ReceiptsAsync());
        Assert.Equal((54.99m, "ZAR", order, Now.AddYears(1)), (receipt.Amount, receipt.Currency, receipt.ProviderPaymentId, receipt.PeriodEndUtc));
        Assert.Single(app.Bus.Of<SubscriptionStartedIntegrationEvent>(), e => e.UserId == memberId && e.Plan == Plans.Family);
        // No checkout happened here, so none is counted in the revenue report or shown in the member's export.
        await using (var db = app.Context())
        {
            Assert.False(await db.CheckoutSessions.AnyAsync(c => c.UserId == memberId, Ct));
        }
        // Play was asked as the service account, and told the purchase was taken up (else it refunds it in three days).
        Assert.All(AskedOfPlay(""), r => Assert.Equal($"Bearer {OutsideWorld.GoogleAccessToken}", r.Authorization));
        Assert.Single(AskedOfPlay(":acknowledge"), r => r.Url.AbsolutePath.Contains("/subscriptions/family_year/tokens/", StringComparison.Ordinal));
    }

    [Theory]
    [InlineData("cancel")]
    [InlineData("resume")]
    public async Task A_plan_bought_in_the_store_is_cancelled_or_kept_there_not_here(string change)
    {
        await BuyAsync();

        using var refused = await member.PostAsync($"/api/v1/me/subscription/{change}", null, Ct);

        Assert.Equal(HttpStatusCode.Conflict, refused.StatusCode);
        Assert.Empty(AskedOfPlay(":cancel"));
    }

    [Fact]
    public async Task Presenting_the_same_purchase_again_changes_nothing()
    {
        await BuyAsync();

        using var again = await ClaimAsync();

        Assert.Equal(HttpStatusCode.OK, again.StatusCode);
        Assert.Single(await ReceiptsAsync());
        Assert.Single(app.Bus.Of<SubscriptionStartedIntegrationEvent>(), e => e.UserId == memberId);
    }

    [Fact]
    public async Task A_purchase_started_by_or_recorded_for_another_account_is_refused()
    {
        app.Outside.PlayPurchases[token] = Purchase(tag: StoreProducts.AccountTag("someone-else"));
        using var tagged = await ClaimAsync();
        Assert.Equal(HttpStatusCode.Conflict, tagged.StatusCode);
        Assert.Null(await SubscriptionAsync());

        await BuyAsync();
        using var other = app.ClientFor($"member-{Guid.NewGuid():N}");
        using var taken = await ClaimAsync(as_: other);
        Assert.Equal(HttpStatusCode.Conflict, taken.StatusCode);
        Assert.Equal(memberId, (await SubscriptionAsync())!.UserId);
    }

    [Fact]
    public async Task What_Play_doesnt_confirm_as_a_running_plan_isnt_recorded()
    {
        using var unknown = await ClaimAsync();
        Assert.Equal(HttpStatusCode.NotFound, unknown.StatusCode);

        app.Outside.PlayPurchases[token] = Purchase(product: "a_hat");
        using var notAPlan = await ClaimAsync();
        Assert.Equal(HttpStatusCode.BadRequest, notAPlan.StatusCode);

        app.Outside.PlayPurchases[token] = Purchase(state: PlayPurchase.Pending);
        using var pending = await ClaimAsync();
        Assert.Equal(HttpStatusCode.Accepted, pending.StatusCode);

        app.Outside.PlayPurchases[token] = Purchase(state: "SUBSCRIPTION_STATE_EXPIRED", expiry: Now.AddDays(-2));
        using var expired = await ClaimAsync();
        Assert.Equal(HttpStatusCode.Conflict, expired.StatusCode);

        using var noToken = await ClaimAsync(purchaseToken: "");
        Assert.Equal(HttpStatusCode.BadRequest, noToken.StatusCode);

        Assert.Null(await SubscriptionAsync());
        Assert.Empty(AskedOfPlay(":acknowledge"));
    }

    [Fact]
    public async Task A_store_whose_purchases_cant_be_checked_is_refused_before_anything_is_believed()
    {
        using var apple = await ClaimAsync(store: StoreProducts.AppStore);

        Assert.Equal(HttpStatusCode.NotFound, apple.StatusCode);
        Assert.Null(await SubscriptionAsync());
    }

    [Fact]
    public async Task A_purchase_beside_a_running_subscription_is_left_unacknowledged_for_Play_to_refund()
    {
        await using (var db = app.Context())
        {
            db.Subscriptions.Add(new Subscription
            {
                Id = Guid.CreateVersion7(),
                UserId = memberId,
                Provider = "stripe",
                ProviderSubscriptionId = $"sub_{Guid.NewGuid():N}",
                Plan = Plans.Plus,
                Interval = PlanPrices.Month,
                Status = SubscriptionStatus.Active,
                CurrentPeriodEndUtc = Now.AddDays(20),
                CreatedAtUtc = Now,
                UpdatedAtUtc = Now
            });
            await db.SaveChangesAsync(Ct);
        }
        app.Outside.PlayPurchases[token] = Purchase();

        using var claimed = await ClaimAsync();

        Assert.Equal(HttpStatusCode.Conflict, claimed.StatusCode);
        Assert.Null(await SubscriptionAsync());
        Assert.Empty(AskedOfPlay(":acknowledge"));
    }

    [Fact]
    public async Task When_Play_doesnt_answer_nothing_is_recorded_and_the_app_is_told_to_come_back()
    {
        app.Outside.PlayPurchases[token] = Purchase();
        app.Outside.GoogleDown = true;

        using var claimed = await ClaimAsync();

        Assert.Equal(HttpStatusCode.BadGateway, claimed.StatusCode);
        Assert.Null(await SubscriptionAsync());
    }

    [Fact]
    public async Task An_upgrade_ends_the_purchase_it_replaces()
    {
        await BuyAsync();
        var upgraded = $"play-token-{Guid.NewGuid():N}";
        app.Outside.PlayPurchases[upgraded] = Purchase(product: "family_month", order: $"GPA.{Guid.NewGuid():N}", linked: token);

        using var claimed = await ClaimAsync(upgraded);

        Assert.Equal(HttpStatusCode.OK, claimed.StatusCode);
        Assert.Equal(SubscriptionStatus.Ended, (await SubscriptionAsync())!.Status);
        Assert.Equal((SubscriptionStatus.Active, Plans.Family), ((await SubscriptionAsync(upgraded))!.Status, (await SubscriptionAsync(upgraded))!.Plan));
    }

    // --- Afterwards: Play's notifications -----------------------------------------------------------------------------

    [Fact]
    public async Task A_renewal_Play_reports_extends_the_period_with_a_receipt_of_its_own_and_counts_once()
    {
        await BuyAsync();
        app.Outside.PlayPurchases[token] = Purchase(expiry: Now.AddMonths(2), order: this.order + "..0", acknowledged: true);

        using var first = await NotifyAsync();
        using var again = await NotifyAsync();

        Assert.Equal((HttpStatusCode.OK, HttpStatusCode.OK), (first.StatusCode, again.StatusCode));
        Assert.Equal(Now.AddMonths(2), (await SubscriptionAsync())!.CurrentPeriodEndUtc);
        Assert.Equal([order, order + "..0"], (await ReceiptsAsync()).Select(r => r.ProviderPaymentId));
        Assert.Single(app.Bus.Of<SubscriptionStartedIntegrationEvent>(), e => e.UserId == memberId);
    }

    [Fact]
    public async Task Cancelling_and_resubscribing_in_Play_show_on_the_subscription()
    {
        await BuyAsync();

        app.Outside.PlayPurchases[token] = Purchase(state: PlayPurchase.Cancelled, autoRenew: false, acknowledged: true);
        using var cancelled = await NotifyAsync();
        Assert.True((await SubscriptionAsync())!.CancelAtPeriodEnd);

        app.Outside.PlayPurchases[token] = Purchase(acknowledged: true);
        using var resumed = await NotifyAsync();
        Assert.False((await SubscriptionAsync())!.CancelAtPeriodEnd);
        Assert.Equal(SubscriptionStatus.Active, (await SubscriptionAsync())!.Status);
    }

    [Fact]
    public async Task A_failed_renewal_in_Plays_grace_period_is_noted_and_the_member_told()
    {
        await BuyAsync();
        app.Outside.PlayPurchases[token] = Purchase(state: PlayPurchase.InGracePeriod, expiry: Now.AddMonths(1).AddDays(3), acknowledged: true);

        using var notified = await NotifyAsync();

        var subscription = (await SubscriptionAsync())!;
        Assert.Equal((SubscriptionStatus.Active, Now.AddMonths(1)), (subscription.Status, subscription.CurrentPeriodEndUtc));
        Assert.NotNull(subscription.PaymentFailedAtUtc);
        Assert.Single(app.Bus.Of<BillingNoticeIntegrationEvent>(), e => e.UserId == memberId && e.Kind == BillingNotices.PaymentFailed);
    }

    [Theory]
    [InlineData("SUBSCRIPTION_STATE_EXPIRED")]
    [InlineData("SUBSCRIPTION_STATE_ON_HOLD")]
    public async Task A_purchase_that_no_longer_pays_for_the_plan_ends_it(string state)
    {
        await BuyAsync();
        app.Outside.PlayPurchases[token] = Purchase(state: state, acknowledged: true);

        using var notified = await NotifyAsync();

        Assert.Equal(SubscriptionStatus.Ended, (await SubscriptionAsync())!.Status);
        Assert.Single(app.Bus.Of<SubscriptionEndedIntegrationEvent>(), e => e.UserId == memberId);
    }

    [Fact]
    public async Task A_hold_that_recovers_brings_the_plan_back()
    {
        await BuyAsync();
        app.Outside.PlayPurchases[token] = Purchase(state: "SUBSCRIPTION_STATE_ON_HOLD", acknowledged: true);
        using var held = await NotifyAsync();

        app.Outside.PlayPurchases[token] = Purchase(expiry: Now.AddMonths(2), order: this.order + "..0", acknowledged: true);
        using var recovered = await NotifyAsync();

        Assert.Equal((SubscriptionStatus.Active, Now.AddMonths(2)), ((await SubscriptionAsync())!.Status, (await SubscriptionAsync())!.CurrentPeriodEndUtc));
        Assert.Equal(2, app.Bus.Of<SubscriptionStartedIntegrationEvent>().Count(e => e.UserId == memberId));
    }

    [Fact]
    public async Task A_refund_in_full_is_on_the_receipt_ends_the_plan_and_queues_the_stop()
    {
        await BuyAsync();

        using var voided = await NotifyAsync(new JsonObject
        {
            ["voidedPurchaseNotification"] = new JsonObject { ["purchaseToken"] = token, ["orderId"] = order, ["productType"] = 1, ["refundType"] = 1 }
        });

        Assert.Equal(HttpStatusCode.OK, voided.StatusCode);
        var receipt = Assert.Single(await ReceiptsAsync());
        Assert.Equal(receipt.Amount, receipt.RefundedAmount);
        Assert.Equal(SubscriptionStatus.Ended, (await SubscriptionAsync())!.Status);
        await using var db = app.Context();
        Assert.True(await db.ProviderStops.AnyAsync(s => s.ProviderSubscriptionId == token, Ct));
    }

    [Fact]
    public async Task A_notification_is_taken_only_with_the_token_and_only_as_a_reason_to_ask_Play()
    {
        await BuyAsync();
        app.Outside.PlayPurchases[token] = Purchase(state: "SUBSCRIPTION_STATE_EXPIRED", acknowledged: true);

        using var unsigned = await NotifyAsync(secret: null);
        using var wrong = await NotifyAsync(secret: "a-guess");
        using var anotherApp = await NotifyAsync(new JsonObject
        {
            ["packageName"] = "com.someone.else",
            ["subscriptionNotification"] = new JsonObject { ["purchaseToken"] = token }
        });

        Assert.Equal((HttpStatusCode.BadRequest, HttpStatusCode.BadRequest, HttpStatusCode.BadRequest), (unsigned.StatusCode, wrong.StatusCode, anotherApp.StatusCode));
        Assert.Equal(SubscriptionStatus.Active, (await SubscriptionAsync())!.Status);

        // One about a purchase nobody has presented, and Play's own test message: acknowledged, nothing to do.
        using var unknown = await NotifyAsync(about: "a-token-nobody-presented");
        using var test = await NotifyAsync(new JsonObject { ["testNotification"] = new JsonObject { ["version"] = "1.0" } });
        Assert.Equal((HttpStatusCode.OK, HttpStatusCode.OK), (unknown.StatusCode, test.StatusCode));
    }

    [Fact]
    public async Task A_notification_while_Play_doesnt_answer_is_refused_so_it_comes_again()
    {
        await BuyAsync();
        app.Outside.GoogleDown = true;

        using var notified = await NotifyAsync();

        Assert.Equal(HttpStatusCode.BadGateway, notified.StatusCode);
    }

    // --- Afterwards: without notifications ----------------------------------------------------------------------------

    [Fact]
    public async Task A_subscription_whose_period_has_ended_is_asked_about_so_a_renewal_isnt_missed()
    {
        // Other tests' subscriptions run on from the same clock, so this one is put in the past, not the clock forward.
        app.Outside.PlayPurchases[token] = Purchase(expiry: Now.AddMinutes(-5));
        using var claimed = await ClaimAsync();
        Assert.Equal(HttpStatusCode.OK, claimed.StatusCode);
        app.Outside.PlayPurchases[token] = Purchase(expiry: Now.AddMonths(1), order: this.order + "..0", acknowledged: true);
        using var refresher = new StoreSubscriptionRefresher(app.Services.GetRequiredService<IServiceScopeFactory>(), app.Time,
            app.Services.GetRequiredService<IOptions<PaymentOptions>>(), NullLogger<StoreSubscriptionRefresher>.Instance);

        Assert.True(await refresher.RefreshAsync(Ct) >= 1);

        Assert.Equal(Now.AddMonths(1), (await SubscriptionAsync())!.CurrentPeriodEndUtc);
        Assert.Equal(2, (await ReceiptsAsync()).Count);
    }

    // --- Stopping it at Play ------------------------------------------------------------------------------------------

    [Fact]
    public async Task The_apps_own_stop_tells_Play_to_take_no_more_payments_unless_Play_has_already_stopped()
    {
        await BuyAsync();
        await using var scope = app.Services.CreateAsyncScope();
        var provider = scope.ServiceProvider.GetRequiredService<PaymentProviders>().Named(StoreProducts.GooglePlay)!;
        var subscription = (await SubscriptionAsync())!;

        await provider.CancelAsync(subscription, now: true, Ct);
        Assert.Contains("DEVELOPER_REQUESTED_STOP_PAYMENTS", Assert.Single(AskedOfPlay(":cancel")).Body, StringComparison.Ordinal);

        app.Outside.PlayPurchases[token] = Purchase(state: PlayPurchase.Cancelled, autoRenew: false);
        await provider.CancelAsync(subscription, now: true, Ct);
        Assert.Single(AskedOfPlay(":cancel"));
    }
}

/// <summary>
/// Where Play isn't set up, nothing is taken from it.
/// </summary>
public sealed class StorePurchasesNotSetUpTests(FinancialsApp app) : IClassFixture<FinancialsApp>
{
    [Fact]
    public async Task Without_Plays_settings_no_store_is_offered_and_its_purchases_and_notifications_find_nothing()
    {
        using var member = app.ClientFor($"member-{Guid.NewGuid():N}");

        var prices = await FinancialsApp.GetAsync<PlanPricesDto>(member, "/api/v1/plans/prices");
        using var claimed = await member.PostAsJsonAsync("/api/v1/me/store-purchases", new StorePurchaseRequest(StoreProducts.GooglePlay, "a-token"), Ct);
        using var notified = await app.Visitor.PostAsync("/api/v1/payments/stores/googleplay/notifications?token=anything", new StringContent("{}", Encoding.UTF8, "application/json"), Ct);

        Assert.Empty(prices.Stores!);
        Assert.Null(prices.StoreAccount);
        Assert.Equal((HttpStatusCode.NotFound, HttpStatusCode.NotFound), (claimed.StatusCode, notified.StatusCode));
        // And the admins' check says so without asking Google anything.
        using var admin = app.Admin();
        var check = await FinancialsApp.GetAsync<StoreCheckDto>(admin, "/api/v1/admin/payments/stores/googleplay/check");
        Assert.Equal((false, false), (check.Configured, check.Ready));
    }
}
