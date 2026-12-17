using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Financials.API.Apis;
using Financials.API.Payments;
using Financials.Data;
using TvTracker.IntegrationEvents;

namespace Financials.UnitTests;

/// <summary>
/// Google Play's side of store purchases, without Play: its account of a purchase read into what the app acts on, what
/// that means for the subscription the app has (<see cref="GooglePlayRules"/>), its notifications, the statement the
/// service account signs in with, and the products the stores sell. The payload shapes are Google's published API
/// (androidpublisher v3, purchases.subscriptionsv2, and the real-time developer notifications reference).
/// </summary>
public class GooglePlayTests
{
    private const string Token = "a-purchase-token";
    private static readonly DateTime PeriodEnd = new(2026, 12, 20, 9, 0, 0, DateTimeKind.Utc);

    private static PlayPurchase Play(string state = PlayPurchase.Active, DateTime? expiry = null, bool autoRenew = true, string? order = "GPA.1") =>
        new(state, "plus_month", expiry ?? PeriodEnd, autoRenew, order, 2.99m, "USD", true, null, null);

    private static Subscription Have(SubscriptionStatus status = SubscriptionStatus.Active, bool cancelled = false) => new()
    {
        UserId = "ines",
        Provider = StoreProducts.GooglePlay,
        ProviderSubscriptionId = Token,
        Plan = Plans.Plus,
        Interval = "month",
        Status = status,
        CurrentPeriodEndUtc = PeriodEnd,
        CancelAtPeriodEnd = cancelled
    };

    private static List<PaymentEventKind> Kinds(PlayPurchase play, Subscription? have) => [.. GooglePlayRules.Changes(Token, play, have, null).Select(e => e.Kind)];

    [Fact]
    public void Plays_answer_is_read_into_the_product_period_price_and_who_started_it()
    {
        var purchase = PlayPurchase.Read("""
            {"kind":"androidpublisher#subscriptionPurchaseV2","regionCode":"ZA","startTime":"2026-11-20T09:00:00.123Z",
             "subscriptionState":"SUBSCRIPTION_STATE_ACTIVE","acknowledgementState":"ACKNOWLEDGEMENT_STATE_PENDING",
             "linkedPurchaseToken":"the-one-before",
             "externalAccountIdentifiers":{"obfuscatedExternalAccountId":"a-tag"},
             "lineItems":[{"productId":"family_year","expiryTime":"2027-11-20T09:00:00.500Z","latestSuccessfulOrderId":"GPA.3-2-1",
               "autoRenewingPlan":{"autoRenewEnabled":true,"recurringPrice":{"currencyCode":"ZAR","units":"899","nanos":990000000}},
               "offerDetails":{"basePlanId":"yearly"}}]}
            """);

        Assert.Equal(new PlayPurchase(PlayPurchase.Active, "family_year", new DateTime(2027, 11, 20, 9, 0, 0, 500, DateTimeKind.Utc), true, "GPA.3-2-1", 899.99m, "ZAR",
            false, "a-tag", "the-one-before"), purchase);
        Assert.Equal(DateTimeKind.Utc, purchase!.ExpiryUtc.Kind);
    }

    [Fact]
    public void A_cancelled_or_prepaid_purchase_doesnt_renew_and_an_answer_that_isnt_a_purchase_is_nothing()
    {
        var cancelled = PlayPurchase.Read("""{"subscriptionState":"SUBSCRIPTION_STATE_CANCELED","lineItems":[{"productId":"plus_month","expiryTime":"2026-12-20T09:00:00Z","autoRenewingPlan":{}}]}""");
        var prepaid = PlayPurchase.Read("""{"subscriptionState":"SUBSCRIPTION_STATE_ACTIVE","lineItems":[{"productId":"plus_month","expiryTime":"2026-12-20T09:00:00Z","prepaidPlan":{}}]}""");

        Assert.Equal((false, true, null), (cancelled!.AutoRenew, cancelled.Entitles, cancelled.Amount));
        Assert.False(prepaid!.AutoRenew);
        Assert.Null(PlayPurchase.Read("""{"subscriptionState":"SUBSCRIPTION_STATE_ACTIVE","lineItems":[]}"""));
        Assert.Null(PlayPurchase.Read("""{"error":{"code":400}}"""));
        Assert.Null(PlayPurchase.Read("not json"));
    }

    [Theory]
    [InlineData(PlayPurchase.Active, true)]
    [InlineData(PlayPurchase.Cancelled, true)]
    [InlineData(PlayPurchase.InGracePeriod, true)]
    [InlineData(PlayPurchase.Pending, false)]
    [InlineData("SUBSCRIPTION_STATE_ON_HOLD", false)]
    [InlineData("SUBSCRIPTION_STATE_PAUSED", false)]
    [InlineData("SUBSCRIPTION_STATE_EXPIRED", false)]
    [InlineData("SUBSCRIPTION_STATE_PENDING_PURCHASE_CANCELED", false)]
    public void Only_a_purchase_that_is_paid_for_now_entitles(string state, bool entitles) => Assert.Equal(entitles, Play(state).Entitles);

    [Fact]
    public void A_new_purchase_is_a_first_payment_naming_its_checkout_and_Plays_order()
    {
        var session = Guid.NewGuid();

        var paid = Assert.Single(GooglePlayRules.Changes(Token, Play(), null, session));

        Assert.Equal(new PaymentEvent("paid:GPA.1", PaymentEventKind.Paid, Token, session, "GPA.1", 2.99m, "USD", PeriodEnd), paid);
    }

    [Fact]
    public void What_agrees_with_Play_changes_nothing() => Assert.Empty(Kinds(Play(), Have()));

    [Fact]
    public void An_expiry_past_the_period_the_app_has_is_a_renewal_under_its_own_order()
    {
        var renewal = Assert.Single(GooglePlayRules.Changes(Token, Play(expiry: PeriodEnd.AddMonths(1), order: "GPA.1..0"), Have(), null));

        Assert.Equal(("paid:GPA.1..0", PaymentEventKind.Paid, "GPA.1..0", PeriodEnd.AddMonths(1)), (renewal.Id, renewal.Kind, renewal.PaymentId, renewal.PeriodEndUtc));
    }

    [Fact]
    public void Auto_renew_going_off_or_coming_back_is_a_cancellation_or_its_undoing()
    {
        Assert.Equal([PaymentEventKind.CancelScheduled], Kinds(Play(PlayPurchase.Cancelled, autoRenew: false), Have()));
        Assert.Equal([PaymentEventKind.Resumed], Kinds(Play(), Have(cancelled: true)));
        Assert.Empty(Kinds(Play(PlayPurchase.Cancelled, autoRenew: false), Have(cancelled: true)));
        // Bought and cancelled before the app heard of it: both, payment first.
        Assert.Equal([PaymentEventKind.Paid, PaymentEventKind.CancelScheduled], Kinds(Play(PlayPurchase.Cancelled, autoRenew: false), null));
    }

    [Fact]
    public void Plays_grace_period_is_a_failed_payment_under_the_last_paid_order_so_it_is_said_once()
    {
        var events = GooglePlayRules.Changes(Token, Play(PlayPurchase.InGracePeriod, expiry: PeriodEnd.AddDays(3)), Have(), null);

        // The paid event carries the order already applied, which the ledger knows as a duplicate.
        Assert.Equal(["paid:GPA.1", "failed:GPA.1"], events.Select(e => e.Id));
    }

    [Theory]
    [InlineData("SUBSCRIPTION_STATE_EXPIRED")]
    [InlineData("SUBSCRIPTION_STATE_ON_HOLD")]
    [InlineData("SUBSCRIPTION_STATE_PAUSED")]
    public void A_purchase_that_stopped_paying_ends_a_running_subscription_and_only_that(string state)
    {
        Assert.Equal([PaymentEventKind.Ended], Kinds(Play(state), Have()));
        Assert.Empty(Kinds(Play(state), Have(SubscriptionStatus.Ended)));
        Assert.Empty(Kinds(Play(state), null));
    }

    [Fact]
    public void A_purchase_waiting_on_its_payment_changes_nothing_and_one_paid_again_comes_back()
    {
        Assert.Empty(Kinds(Play(PlayPurchase.Pending), Have()));
        Assert.Equal([PaymentEventKind.Paid], Kinds(Play(order: "GPA.1..3"), Have(SubscriptionStatus.Ended)));
    }

    [Fact]
    public void Events_Play_gives_no_id_for_get_one_of_their_own_each_time()
    {
        var first = Assert.Single(GooglePlayRules.Changes(Token, Play("SUBSCRIPTION_STATE_EXPIRED"), Have(), null));
        var second = Assert.Single(GooglePlayRules.Changes(Token, Play("SUBSCRIPTION_STATE_EXPIRED"), Have(), null));

        Assert.NotEqual(first.Id, second.Id);
        Assert.True(first.Id.Length <= 128);
    }

    private static string Push(string notification) =>
        "{\"message\":{\"data\":\"" + Convert.ToBase64String(Encoding.UTF8.GetBytes(notification)) + "\",\"messageId\":\"7\"},\"subscription\":\"projects/p/subscriptions/s\"}";

    [Fact]
    public void A_notification_says_which_purchase_to_ask_about_or_which_order_was_refunded()
    {
        const string App = "com.tvtracker.mobile";

        Assert.Equal(new PlayNotification("tok"), PlayNotification.Read(Push("""{"version":"1.0","packageName":"com.tvtracker.mobile","eventTimeMillis":"1","subscriptionNotification":{"version":"1.0","notificationType":4,"purchaseToken":"tok"}}"""), App));
        Assert.Equal(new PlayNotification("tok", "GPA.1", true), PlayNotification.Read(Push("""{"packageName":"com.tvtracker.mobile","voidedPurchaseNotification":{"purchaseToken":"tok","orderId":"GPA.1","productType":1,"refundType":1}}"""), App));
        Assert.Equal(new PlayNotification("tok", "GPA.1", false), PlayNotification.Read(Push("""{"packageName":"com.tvtracker.mobile","voidedPurchaseNotification":{"purchaseToken":"tok","orderId":"GPA.1","productType":1,"refundType":2}}"""), App));
        // Nothing to do: Play's test message, a one-time product, a one-time product's refund.
        Assert.Equal(new PlayNotification(""), PlayNotification.Read(Push("""{"packageName":"com.tvtracker.mobile","testNotification":{"version":"1.0"}}"""), App));
        Assert.Equal(new PlayNotification(""), PlayNotification.Read(Push("""{"packageName":"com.tvtracker.mobile","oneTimeProductNotification":{"purchaseToken":"tok","sku":"hat"}}"""), App));
        Assert.Equal(new PlayNotification(""), PlayNotification.Read(Push("""{"packageName":"com.tvtracker.mobile","voidedPurchaseNotification":{"purchaseToken":"tok","orderId":"GPA.1","productType":2,"refundType":1}}"""), App));
    }

    [Theory]
    [InlineData("""{"packageName":"com.someone.else","subscriptionNotification":{"purchaseToken":"tok"}}""")]
    [InlineData("""{"subscriptionNotification":{"purchaseToken":"tok"}}""")]
    [InlineData("not json")]
    public void A_notification_for_another_app_or_one_that_cant_be_read_is_nothing(string notification) =>
        Assert.Null(PlayNotification.Read(Push(notification), "com.tvtracker.mobile"));

    [Fact]
    public void A_push_without_a_message_or_with_data_that_isnt_base64_is_nothing()
    {
        Assert.Null(PlayNotification.Read("{}", "com.tvtracker.mobile"));
        Assert.Null(PlayNotification.Read("""{"message":{"data":"***"}}""", "com.tvtracker.mobile"));
    }

    [Fact]
    public void The_service_account_signs_in_with_a_statement_Google_can_check_against_its_key()
    {
        using var rsa = RSA.Create(2048);
        var key = JsonSerializer.Serialize(new { client_email = "billing@couch.iam.gserviceaccount.test", private_key = rsa.ExportPkcs8PrivateKeyPem() });
        var now = new DateTimeOffset(2026, 12, 17, 10, 0, 0, TimeSpan.Zero);

        var parts = GooglePlayAccess.Assertion(key, "https://oauth2.googleapis.com/token", now).Split('.');

        Assert.Equal(3, parts.Length);
        static byte[] Decode(string part) => Convert.FromBase64String(part.Replace('-', '+').Replace('_', '/').PadRight(part.Length + ((4 - (part.Length % 4)) % 4), '='));
        Assert.Equal("""{"alg":"RS256","typ":"JWT"}""", Encoding.UTF8.GetString(Decode(parts[0])));
        using var claims = JsonDocument.Parse(Decode(parts[1]));
        Assert.Equal(("billing@couch.iam.gserviceaccount.test", GooglePlayAccess.Scope, "https://oauth2.googleapis.com/token", now.ToUnixTimeSeconds(), now.AddHours(1).ToUnixTimeSeconds()),
            (claims.RootElement.GetProperty("iss").GetString(), claims.RootElement.GetProperty("scope").GetString(), claims.RootElement.GetProperty("aud").GetString(),
                claims.RootElement.GetProperty("iat").GetInt64(), claims.RootElement.GetProperty("exp").GetInt64()));
        Assert.True(rsa.VerifyData(Encoding.ASCII.GetBytes($"{parts[0]}.{parts[1]}"), Decode(parts[2]), HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1));
        // The key file in base64, as a deployment's one-line setting has it, signs in as the same account.
        var fromBase64 = GooglePlayAccess.Assertion(Convert.ToBase64String(Encoding.UTF8.GetBytes(key)) + "\n", "https://oauth2.googleapis.com/token", now).Split('.');
        Assert.Equal(parts[1], fromBase64[1]);
    }

    [Theory]
    [InlineData("not json")]
    [InlineData("""{"client_email":"a@b.test"}""")]
    [InlineData("""{"client_email":"a@b.test","private_key":"not a key"}""")]
    public void A_key_file_that_isnt_one_says_so_by_its_setting(string key)
    {
        var error = Assert.Throws<InvalidOperationException>(() => GooglePlayAccess.Assertion(key, "https://oauth2.googleapis.com/token", DateTimeOffset.UnixEpoch));

        Assert.Contains("Payments:GooglePlay:ServiceAccountJson", error.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void The_stores_sell_one_product_for_each_paid_plan_and_term_and_nothing_else_is_a_plan()
    {
        Assert.Equal(["plus_month", "plus_year", "family_month", "family_year"], StoreProducts.All);
        Assert.Equal((Plans.Family, "year"), StoreProducts.Parse("family_year"));
        Assert.Null(StoreProducts.Parse("free_month"));
        Assert.Null(StoreProducts.Parse(null));
        // What a purchase carries for its account: the same each time, not the id, and short enough for Play (64).
        Assert.Equal(StoreProducts.AccountTag("ines"), StoreProducts.AccountTag("ines"));
        Assert.NotEqual(StoreProducts.AccountTag("ines"), StoreProducts.AccountTag("otto"));
        Assert.Equal(64, StoreProducts.AccountTag("ines").Length);
    }

    [Fact]
    public void Plays_settings_count_once_the_package_and_the_key_are_both_there()
    {
        Assert.False(new GooglePlayOptions().Configured);
        Assert.False(new GooglePlayOptions { PackageName = "com.tvtracker.mobile" }.Configured);
        Assert.True(new GooglePlayOptions { PackageName = "com.tvtracker.mobile", ServiceAccountJson = "{}" }.Configured);
        Assert.Empty(PaymentsApi.Stores(new PaymentOptions()));
        Assert.Equal([StoreProducts.GooglePlay], PaymentsApi.Stores(new PaymentOptions { GooglePlay = new() { PackageName = "p", ServiceAccountJson = "{}" } }));
    }
}
