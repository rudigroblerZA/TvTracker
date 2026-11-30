using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Financials.Data;
using Microsoft.Extensions.Options;
using TvTracker.IntegrationEvents;
using TvTracker.Payments;
using static Financials.API.Payments.ProviderWire;

namespace Financials.API.Payments;

/// <summary>
/// Polar (polar.sh), a merchant of record: it is the seller, so it charges and pays the sales tax and VAT wherever the
/// buyer is, and pays out to countries Stripe doesn't open accounts in (South Africa among them). Over its REST API
/// with a plain HttpClient, like <see cref="StripePaymentProvider"/>: three calls and four webhook events.
/// <list type="bullet">
/// <item><b>Products are made at Polar first:</b> one recurring product for each plan and interval
/// (<see cref="PolarOptions.Products"/>), since at Polar the product, not the price, says how often it renews. The
/// amount still comes from <c>Payments:Prices</c>: the checkout overrides the product's price with the session's own
/// (<c>prices</c>, an ad-hoc fixed price), so there is one price list.</item>
/// <item><b>Checkout:</b> a checkout session for that product, with the app's session id in its metadata, which Polar
/// copies to the order and the subscription, and the user's id as the customer's external id.</item>
/// <item><b>Webhooks</b> (Standard Webhooks: <c>webhook-id</c>, <c>webhook-timestamp</c>, <c>webhook-signature</c>):
/// <c>order.paid</c> for a subscription is a payment (the first one names the checkout),
/// <c>subscription.canceled</c> with its period still running a cancellation scheduled,
/// <c>subscription.uncanceled</c> one taken back, <c>subscription.revoked</c> the end. Anything else signed is
/// acknowledged and ignored. The delivery's <c>webhook-id</c> is the event's id: Polar's payload has none of its own,
/// and that header stays the same when a delivery is retried.</item>
/// <item><b>Managing billing</b> is Polar's customer portal (<see cref="PolarOptions.PortalUrl"/>), where the buyer
/// signs in with their email.</item>
/// </list>
/// </summary>
public sealed class PolarPaymentProvider(HttpClient http, IOptions<PaymentOptions> options) : IPaymentProvider
{
    public const string ProviderName = "polar";

    public const string IdHeader = "webhook-id";
    public const string TimestampHeader = "webhook-timestamp";
    public const string SignatureHeader = "webhook-signature";

    /// <summary>
    /// The metadata key that carries the app's checkout session id.
    /// </summary>
    public const string SessionKey = ProviderWire.SessionKey;

    private PolarOptions Polar => options.Value.Polar;

    public string Name => ProviderName;

    public async Task<Uri> CreateCheckoutAsync(CheckoutSession session, string returnUrl, CancellationToken ct)
    {
        if (!Uri.TryCreate(returnUrl, UriKind.Absolute, out var back))
        {
            throw new InvalidOperationException("Payments:ReturnUrl must be an absolute address for Polar's checkout to come back to.");
        }
        var product = Polar.Products.For(session.Plan, session.Interval)
            ?? throw new InvalidOperationException($"Payments:Polar:Products has no product for {session.Plan} by the {session.Interval}.");
        using var response = await SendAsync(HttpMethod.Post, "v1/checkouts/", CheckoutBody(session, product, back), ct);
        using var json = JsonDocument.Parse(await response.Content.ReadAsStringAsync(ct));
        return new Uri(json.RootElement.GetProperty("url").GetString()!);
    }

    /// <summary>
    /// What a checkout is made with: the product for the plan and interval, at the session's own amount.
    /// </summary>
    internal static Dictionary<string, object> CheckoutBody(CheckoutSession session, string product, Uri back) => new()
    {
        ["products"] = new[] { product },
        ["prices"] = new Dictionary<string, object>
        {
            [product] = new[]
            {
                new Dictionary<string, object>
                {
                    ["amount_type"] = "fixed",
                    ["price_amount"] = MinorUnits(session.Amount, session.Currency),
                    ["price_currency"] = session.Currency.ToLowerInvariant()
                }
            }
        },
        ["success_url"] = AddQuery(back, "checkout=done"),
        ["return_url"] = back.ToString(),
        // Polar keeps one customer for each of the app's users, whatever email they pay with.
        ["external_customer_id"] = session.UserId,
        ["metadata"] = new Dictionary<string, string> { [SessionKey] = session.Id.ToString(), ["plan"] = session.Plan }
    };

    public async Task CancelAsync(Subscription subscription, bool now, CancellationToken ct)
    {
        if (now)
        {
            using var _ = await SendAsync(HttpMethod.Delete, Path(subscription), null, ct);
        }
        else
        {
            await SetCancelAtPeriodEndAsync(subscription, true, ct);
        }
    }

    public Task ResumeAsync(Subscription subscription, CancellationToken ct) => SetCancelAtPeriodEndAsync(subscription, false, ct);

    private async Task SetCancelAtPeriodEndAsync(Subscription subscription, bool cancel, CancellationToken ct)
    {
        using var _ = await SendAsync(HttpMethod.Patch, Path(subscription), new Dictionary<string, object> { ["cancel_at_period_end"] = cancel }, ct);
    }

    private static string Path(Subscription subscription) => $"v1/subscriptions/{Uri.EscapeDataString(subscription.ProviderSubscriptionId)}";

    public string? ManageUrl(Subscription subscription) => Polar.PortalUrl is { Length: > 0 } url ? url : null;

    public PaymentEvent? ReadWebhook(string body, IHeaderDictionary headers, DateTimeOffset now)
    {
        var id = headers[IdHeader].ToString();
        return Polar.WebhookSecret is { Length: > 0 } secret
            && Verify(body, id, headers[TimestampHeader].ToString(), headers[SignatureHeader].ToString(), secret, now)
            ? Read(id, body)
            : null;
    }

    /// <summary>
    /// Standard Webhooks' check: one of the header's <c>v1,{base64}</c> signatures is the HMAC-SHA256 of
    /// <c>{id}.{timestamp}.{body}</c>, and the timestamp is within <see cref="PaymentSignature.Tolerance"/> of now.
    /// <para>The key is tried both ways Polar has made secrets: the bytes that follow <c>whsec_</c>, base64-decoded (the
    /// standard, for secrets made since September 2026), and the secret's own text as bytes (Polar's earlier ones).</para>
    /// </summary>
    internal static bool Verify(string body, string id, string timestamp, string signatures, string secret, DateTimeOffset now)
    {
        if (id.Length == 0 || !PaymentSignature.Fresh(timestamp, now))
        {
            return false;
        }
        var given = signatures.Split(' ', StringSplitOptions.RemoveEmptyEntries).Select(Encoding.ASCII.GetBytes).ToList();
        return Keys(secret).Any(key =>
        {
            var expected = Encoding.ASCII.GetBytes(Signature(body, id, timestamp, key));
            return given.Any(g => CryptographicOperations.FixedTimeEquals(expected, g));
        });
    }

    internal static string Sign(string body, string id, DateTimeOffset at, byte[] key) =>
        Signature(body, id, at.ToUnixTimeSeconds().ToString(CultureInfo.InvariantCulture), key);

    /// <summary>
    /// One signature as the header carries it: <c>v1,</c> and the base64 HMAC-SHA256 of <c>{id}.{timestamp}.{body}</c>.
    /// </summary>
    private static string Signature(string body, string id, string timestamp, byte[] key) =>
        "v1," + Convert.ToBase64String(HMACSHA256.HashData(key, Encoding.UTF8.GetBytes($"{id}.{timestamp}.{body}")));

    private static IEnumerable<byte[]> Keys(string secret)
    {
        const string prefix = "whsec_";
        if (secret.StartsWith(prefix, StringComparison.Ordinal))
        {
            var decoded = new byte[secret.Length];
            if (Convert.TryFromBase64String(secret[prefix.Length..], decoded, out var written) && written > 0)
            {
                yield return decoded[..written];
            }
        }
        yield return Encoding.UTF8.GetBytes(secret);
    }

    /// <summary>
    /// A signed event's payload, read into what the app acts on: <see cref="PaymentEventKind.Ignored"/> for an event it
    /// doesn't (Polar must still get a 2xx, or it retries and then switches the endpoint off), null for one it can't read.
    /// </summary>
    internal static PaymentEvent? Read(string id, string body)
    {
        try
        {
            using var json = JsonDocument.Parse(body);
            var root = json.RootElement;
            var data = root.GetProperty("data");
            return root.GetProperty("type").GetString() switch
            {
                "order.paid" => Paid(id, data),
                "order.refunded" => Refunded(id, data),
                // A renewal's payment failed. Polar tries again and, if it gives up, sends "revoked", which ends it here.
                "subscription.past_due" => new PaymentEvent(id, PaymentEventKind.PaymentFailed, data.GetProperty("id").GetString()!,
                    OccurredAtUtc: Text(root, "timestamp") is { } at
                        && DateTimeOffset.TryParse(at, CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal, out var when) ? when.UtcDateTime : null),
                // Cancelled at the period's end, which is still to come. One ended on the spot is also "canceled", and
                // is followed by "revoked", which is what ends it here.
                "subscription.canceled" => data.TryGetProperty("cancel_at_period_end", out var atEnd) && atEnd.ValueKind == JsonValueKind.True
                        && Text(data, "status") is "active" or "trialing"
                    ? new PaymentEvent(id, PaymentEventKind.CancelScheduled, data.GetProperty("id").GetString()!)
                    : Ignored(id),
                "subscription.uncanceled" => new PaymentEvent(id, PaymentEventKind.Resumed, data.GetProperty("id").GetString()!),
                "subscription.revoked" => new PaymentEvent(id, PaymentEventKind.Ended, data.GetProperty("id").GetString()!),
                _ => Ignored(id)
            };
        }
        catch (Exception ex) when (ex is JsonException or KeyNotFoundException or InvalidOperationException or FormatException
            or ArgumentOutOfRangeException or OverflowException)
        {
            return null;
        }
    }

    /// <summary>
    /// A paid order. One that isn't for a subscription (none are sold here) is ignored.
    /// </summary>
    private static PaymentEvent Paid(string id, JsonElement order)
    {
        if (Text(order, "subscription_id") is not { } subscription)
        {
            return Ignored(id);
        }
        var of = order.TryGetProperty("subscription", out var s) && s.ValueKind == JsonValueKind.Object ? s : default;
        // The checkout's metadata is copied to the order and to the subscription; a renewal's order has the subscription's.
        var session = Guid.TryParse(Metadata(order) ?? Metadata(of), out var parsed) ? parsed : (Guid?)null;
        var currency = Text(order, "currency");
        // What the buyer paid, tax included, in the currency's smallest unit.
        decimal? amount = order.TryGetProperty("total_amount", out var total) && total.ValueKind == JsonValueKind.Number && currency is not null
            ? FromMinorUnits(total.GetInt64(), currency)
            : null;
        DateTime? periodEnd = Text(of, "current_period_end") is { } end
            && DateTimeOffset.TryParse(end, CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal, out var at)
            ? at.UtcDateTime
            : null;
        return new PaymentEvent(id, PaymentEventKind.Paid, subscription, session, Text(order, "id"), amount, currency?.ToUpperInvariant(), periodEnd);
    }

    /// <summary>
    /// A refunded order, in full or in part. Polar's page for the event doesn't publish the payload's fields, so this
    /// reads the order as "order.paid" has it and looks for how much went back (<c>refunded_amount</c>) and a status of
    /// <c>refunded</c>: without either it is taken as a refund in full, which is the commoner case and the safer one
    /// (the plan ends; a partial refund that was misread is put right by the member paying again or an admin's plan change).
    /// One that says it is partial but whose amount can't be read (no currency to count it in) carries no amount, and the
    /// ledger then changes nothing and logs it for someone to look at.
    /// </summary>
    private static PaymentEvent Refunded(string id, JsonElement order)
    {
        if (Text(order, "id") is not { } payment)
        {
            return Ignored(id);
        }
        var currency = Text(order, "currency");
        long? Units(string name) => order.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.Number ? value.GetInt64() : null;
        var (refunded, total) = (Units("refunded_amount"), Units("total_amount"));
        var full = Text(order, "status") == "refunded" || refunded is null || (total is { } paid && refunded >= paid);
        return new PaymentEvent(id, PaymentEventKind.Refunded, Text(order, "subscription_id") ?? "", PaymentId: payment,
            Amount: refunded is { } back && currency is not null ? FromMinorUnits(back, currency) : null,
            Currency: currency?.ToUpperInvariant(), FullRefund: full);
    }

    private static string? Metadata(JsonElement element) =>
        element.ValueKind == JsonValueKind.Object && element.TryGetProperty("metadata", out var metadata) ? Text(metadata, SessionKey) : null;

    private async Task<HttpResponseMessage> SendAsync(HttpMethod method, string path, object? body, CancellationToken ct)
    {
        using var request = new HttpRequestMessage(method, path) { Content = body is null ? null : JsonContent.Create(body) };
        return await ProviderWire.SendAsync(http, request, Polar.AccessToken, "Polar", "Payments:Polar:AccessToken", ct);
    }
}

/// <summary>
/// Polar's settings (<c>Payments:Polar:*</c>): the token and the webhook secret from secrets, the rest plain.
/// </summary>
public sealed class PolarOptions
{
    /// <summary>
    /// An organization access token (<c>polar_oat_…</c>) that may write checkouts and subscriptions. The sandbox has
    /// tokens of its own: one from production doesn't work there.
    /// </summary>
    public string? AccessToken { get; set; }

    /// <summary>
    /// The webhook endpoint's signing secret.
    /// </summary>
    public string? WebhookSecret { get; set; }

    /// <summary>
    /// The customer portal's address, shown as "manage billing".
    /// </summary>
    public string? PortalUrl { get; set; }

    /// <summary>
    /// The API's address: <c>https://sandbox-api.polar.sh/</c> to test against Polar's sandbox.
    /// </summary>
    public string ApiBase { get; set; } = "https://api.polar.sh/";

    public PolarProducts Products { get; set; } = new();
}

/// <summary>
/// The ids of the recurring products made at Polar, one for each plan and interval: the product is what says "monthly"
/// or "yearly" there, and carries the name the buyer sees. Their prices at Polar don't matter: every checkout sets its own.
/// </summary>
public sealed class PolarProducts
{
    public string? PlusMonth { get; set; }
    public string? PlusYear { get; set; }
    public string? FamilyMonth { get; set; }
    public string? FamilyYear { get; set; }

    public string? For(string plan, string interval) => (plan, interval) switch
    {
        (Plans.Plus, PlanPrices.Month) => Blank(PlusMonth),
        (Plans.Plus, PlanPrices.Year) => Blank(PlusYear),
        (Plans.Family, PlanPrices.Month) => Blank(FamilyMonth),
        (Plans.Family, PlanPrices.Year) => Blank(FamilyYear),
        _ => null
    };

    private static string? Blank(string? id) => string.IsNullOrWhiteSpace(id) ? null : id.Trim();
}
