using System.Buffers.Text;
using System.Globalization;
using System.Net;
using System.Net.Http.Headers;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Microsoft.Extensions.Options;
using TvTracker.IntegrationEvents;

namespace Financials.API.Payments;

/// <summary>
/// Google Play's settings (<c>Payments:GooglePlay:*</c>): what Financials needs to check a subscription the phone app
/// sold through Play. Plans are taken from Play once the package and the key are set.
/// </summary>
public sealed class GooglePlayOptions
{
    /// <summary>
    /// The Android app's package (<c>com.tvtracker.mobile</c>), as Play knows it.
    /// </summary>
    public string? PackageName { get; set; }

    /// <summary>
    /// A service account's key file, whole, as Google Cloud gave it (JSON, or that JSON in base64, which fits on one
    /// line of a deployment's settings; from secrets): the account must be invited in the Play Console with leave to
    /// see financial data and manage orders and subscriptions.
    /// </summary>
    public string? ServiceAccountJson { get; set; }

    /// <summary>
    /// What Play's notifications must carry (<c>?token=</c> on the Pub/Sub push address). Unset, none are taken, and
    /// renewals and cancellations are found by asking Play when a period ends.
    /// </summary>
    public string? NotificationToken { get; set; }

    public string ApiBase { get; set; } = "https://androidpublisher.googleapis.com/";

    /// <summary>
    /// Where the service account's key is exchanged for an access token.
    /// </summary>
    public string TokenUri { get; set; } = "https://oauth2.googleapis.com/token";

    public bool Configured => !string.IsNullOrWhiteSpace(PackageName) && !string.IsNullOrWhiteSpace(ServiceAccountJson);
}

/// <summary>
/// A subscription purchase as Play describes it (<c>purchases.subscriptionsv2.get</c>), cut down to what the app acts on.
/// </summary>
/// <param name="State">Play's <c>subscriptionState</c>, as it names it.</param>
/// <param name="OrderId">The latest order that was paid; each renewal has its own.</param>
/// <param name="AutoRenew">False once cancelled (it runs to its expiry), and for a prepaid plan.</param>
/// <param name="AccountTag">What the app said when the purchase started (<c>StoreProducts.AccountTag</c>).</param>
/// <param name="LinkedToken">The purchase this one replaces (an upgrade, or bought again after lapsing).</param>
public sealed record PlayPurchase(string State, string? ProductId, DateTime ExpiryUtc, bool AutoRenew, string? OrderId, decimal? Amount,
    string? Currency, bool Acknowledged, string? AccountTag, string? LinkedToken)
{
    public const string Active = "SUBSCRIPTION_STATE_ACTIVE";
    public const string Cancelled = "SUBSCRIPTION_STATE_CANCELED";
    public const string InGracePeriod = "SUBSCRIPTION_STATE_IN_GRACE_PERIOD";
    public const string Pending = "SUBSCRIPTION_STATE_PENDING";

    /// <summary>
    /// Whether the buyer has what they paid for now: active, cancelled but not yet run out, or in Play's grace after a
    /// failed renewal. On hold, paused, expired and never-paid purchases don't.
    /// </summary>
    public bool Entitles => State is Active or Cancelled or InGracePeriod;

    /// <summary>
    /// Null for an answer that isn't a subscription purchase with a line item.
    /// </summary>
    public static PlayPurchase? Read(string json)
    {
        try
        {
            using var document = JsonDocument.Parse(json);
            var root = document.RootElement;
            if (ProviderWire.Text(root, "subscriptionState") is not { } state || !root.TryGetProperty("lineItems", out var lines)
                || lines.ValueKind != JsonValueKind.Array || lines.GetArrayLength() == 0)
            {
                return null;
            }
            var line = lines[0];
            var expiry = DateTimeOffset.TryParse(ProviderWire.Text(line, "expiryTime"), CultureInfo.InvariantCulture,
                DateTimeStyles.AssumeUniversal | DateTimeStyles.AdjustToUniversal, out var at) ? at.UtcDateTime : default;
            var renewing = line.TryGetProperty("autoRenewingPlan", out var plan) && plan.ValueKind == JsonValueKind.Object ? plan : (JsonElement?)null;
            var price = renewing is { } r && r.TryGetProperty("recurringPrice", out var money) && money.ValueKind == JsonValueKind.Object ? money : (JsonElement?)null;
            var accounts = root.TryGetProperty("externalAccountIdentifiers", out var ids) ? ids : default;
            return new PlayPurchase(state, ProviderWire.Text(line, "productId"), expiry,
                renewing is { } p && p.TryGetProperty("autoRenewEnabled", out var auto) && auto.ValueKind == JsonValueKind.True,
                ProviderWire.Text(line, "latestSuccessfulOrderId"),
                price is { } m ? Money(m) : null, price is { } c ? ProviderWire.Text(c, "currencyCode") : null,
                ProviderWire.Text(root, "acknowledgementState") == "ACKNOWLEDGEMENT_STATE_ACKNOWLEDGED",
                ProviderWire.Text(accounts, "obfuscatedExternalAccountId"), ProviderWire.Text(root, "linkedPurchaseToken"));
        }
        catch (JsonException)
        {
            return null;
        }
    }

    /// <summary>
    /// Google's Money: whole units (a string or a number) and billionths.
    /// </summary>
    private static decimal? Money(JsonElement money)
    {
        var units = money.TryGetProperty("units", out var u)
            ? u.ValueKind == JsonValueKind.Number ? u.GetInt64()
                : long.TryParse(u.GetString(), NumberStyles.Integer, CultureInfo.InvariantCulture, out var parsed) ? parsed : (long?)null
            : 0;
        var nanos = money.TryGetProperty("nanos", out var n) && n.ValueKind == JsonValueKind.Number ? n.GetInt32() : 0;
        return units is { } whole ? Math.Round(whole + (nanos / 1_000_000_000m), 2) : null;
    }
}

/// <summary>
/// The access token Google's API is called with, made from the service account's key (the OAuth JWT-bearer exchange)
/// and kept until shortly before it runs out. One for the service; made again when the key in the settings changes.
/// </summary>
public sealed class GooglePlayAccess(IHttpClientFactory clients, IOptions<PaymentOptions> options, TimeProvider time) : IDisposable
{
    public const string Client = "google-oauth";
    public const string Scope = "https://www.googleapis.com/auth/androidpublisher";

    private readonly SemaphoreSlim gate = new(1, 1);
    private (string Key, string Token, DateTimeOffset Until)? kept;

    public async Task<string> TokenAsync(CancellationToken ct)
    {
        var play = options.Value.GooglePlay;
        var key = play.ServiceAccountJson ?? throw new InvalidOperationException("Payments:GooglePlay:ServiceAccountJson isn't set.");
        await gate.WaitAsync(ct);
        try
        {
            var now = time.GetUtcNow();
            if (kept is { } have && have.Key == key && have.Until > now)
            {
                return have.Token;
            }
            using var request = new HttpRequestMessage(HttpMethod.Post, play.TokenUri)
            {
                Content = new FormUrlEncodedContent(new Dictionary<string, string>
                {
                    ["grant_type"] = "urn:ietf:params:oauth:grant-type:jwt-bearer",
                    ["assertion"] = Assertion(key, play.TokenUri, now)
                })
            };
            using var response = await clients.CreateClient(Client).SendAsync(request, ct);
            var body = await response.Content.ReadAsStringAsync(ct);
            if (!response.IsSuccessStatusCode)
            {
                throw new HttpRequestException($"Google answered {(int)response.StatusCode} to the service account's sign-in: {body}", null, response.StatusCode);
            }
            using var document = JsonDocument.Parse(body);
            var token = ProviderWire.Text(document.RootElement, "access_token") ?? throw new HttpRequestException("Google's sign-in answer has no access token.");
            var seconds = document.RootElement.TryGetProperty("expires_in", out var e) && e.TryGetInt32(out var s) ? s : 3600;
            // A minute short, so a token isn't sent as it runs out.
            kept = (key, token, now.AddSeconds(Math.Max(seconds - 60, 0)));
            return token;
        }
        finally
        {
            gate.Release();
        }
    }

    /// <summary>
    /// The signed statement Google exchanges for a token: who (the key's <c>client_email</c>), for what
    /// (<see cref="Scope"/>), good for an hour, signed with the key's private key (RS256).
    /// </summary>
    internal static string Assertion(string serviceAccountJson, string audience, DateTimeOffset now)
    {
        string? email, pem;
        try
        {
            using var document = JsonDocument.Parse(serviceAccountJson.TrimStart().StartsWith('{')
                ? serviceAccountJson
                : Encoding.UTF8.GetString(Convert.FromBase64String(serviceAccountJson.Trim())));
            (email, pem) = (ProviderWire.Text(document.RootElement, "client_email"), ProviderWire.Text(document.RootElement, "private_key"));
        }
        catch (Exception ex) when (ex is JsonException or FormatException)
        {
            (email, pem) = (null, null);
        }
        if (email is null || pem is null)
        {
            throw new InvalidOperationException("Payments:GooglePlay:ServiceAccountJson isn't a service account's key file (no client_email or private_key).");
        }
        var header = Base64Url.EncodeToString("""{"alg":"RS256","typ":"JWT"}"""u8);
        var claims = Base64Url.EncodeToString(JsonSerializer.SerializeToUtf8Bytes(new Dictionary<string, object>
        {
            ["iss"] = email,
            ["scope"] = Scope,
            ["aud"] = audience,
            ["iat"] = now.ToUnixTimeSeconds(),
            ["exp"] = now.AddHours(1).ToUnixTimeSeconds()
        }));
        using var rsa = RSA.Create();
        try
        {
            rsa.ImportFromPem(pem);
        }
        catch (Exception ex) when (ex is ArgumentException or CryptographicException)
        {
            throw new InvalidOperationException("Payments:GooglePlay:ServiceAccountJson has a private key that can't be read.", ex);
        }
        var signature = rsa.SignData(Encoding.ASCII.GetBytes($"{header}.{claims}"), HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);
        return $"{header}.{claims}.{Base64Url.EncodeToString(signature)}";
    }


    public void Dispose() => gate.Dispose();
}

/// <summary>
/// One of the app's products as the Play Console has it, for <see cref="GooglePlayClient.ProductsAsync"/>.
/// </summary>
/// <param name="State"><see cref="PlayProduct.Ready"/>, <see cref="PlayProduct.NoActiveBasePlan"/> (made, but nothing
/// of it can be bought yet) or <see cref="PlayProduct.Missing"/>.</param>
public sealed record PlayProduct(string Id, string State)
{
    public const string Ready = "ready";
    public const string NoActiveBasePlan = "no-active-base-plan";
    public const string Missing = "missing";

    /// <summary>
    /// Each of <see cref="StoreProducts.All"/> against Play's list of the app's subscriptions
    /// (<c>monetization.subscriptions.list</c>): there with a base plan that is active, there without one, or not there.
    /// </summary>
    public static List<PlayProduct> Read(string json)
    {
        using var document = JsonDocument.Parse(json);
        var active = new Dictionary<string, bool>(StringComparer.Ordinal);
        if (document.RootElement.TryGetProperty("subscriptions", out var subscriptions) && subscriptions.ValueKind == JsonValueKind.Array)
        {
            foreach (var subscription in subscriptions.EnumerateArray())
            {
                if (subscription.TryGetProperty("productId", out var id) && id.GetString() is { } product)
                {
                    active[product] = subscription.TryGetProperty("basePlans", out var plans) && plans.ValueKind == JsonValueKind.Array
                        && plans.EnumerateArray().Any(p => p.TryGetProperty("state", out var state) && state.GetString() == "ACTIVE");
                }
            }
        }
        return [.. StoreProducts.All.Select(id => new PlayProduct(id, !active.TryGetValue(id, out var sells) ? Missing : sells ? Ready : NoActiveBasePlan))];
    }
}

/// <summary>
/// The calls made to Play's developer API: read a subscription purchase, acknowledge it (Play refunds one that isn't
/// acknowledged within three days), stop it, and list the app's subscription products (to check the setup).
/// </summary>
public sealed class GooglePlayClient(HttpClient http, GooglePlayAccess access, IOptions<PaymentOptions> options)
{
    private GooglePlayOptions Play => options.Value.GooglePlay;

    private string Purchases =>
        $"androidpublisher/v3/applications/{Uri.EscapeDataString(Play.PackageName ?? throw new InvalidOperationException("Payments:GooglePlay:PackageName isn't set."))}/purchases";

    /// <summary>
    /// The purchase a token names; null when Play has none by it (never made, or gone: Play forgets one some weeks
    /// after it expires).
    /// </summary>
    public async Task<PlayPurchase?> GetAsync(string token, CancellationToken ct)
    {
        using var request = new HttpRequestMessage(HttpMethod.Get, new Uri(http.BaseAddress!, $"{Purchases}/subscriptionsv2/tokens/{Uri.EscapeDataString(token)}"));
        try
        {
            using var response = await SendAsync(request, ct);
            return PlayPurchase.Read(await response.Content.ReadAsStringAsync(ct))
                ?? throw new HttpRequestException("Google Play's answer isn't a subscription purchase.");
        }
        catch (HttpRequestException ex) when (ex.StatusCode is HttpStatusCode.NotFound or HttpStatusCode.Gone)
        {
            return null;
        }
    }

    /// <summary>
    /// The app's four products as the Play Console has them. Getting an answer at all says the service account's key
    /// is good and the account may see the app. The first page of Play's list is read, which is far more than four.
    /// </summary>
    public async Task<List<PlayProduct>> ProductsAsync(CancellationToken ct)
    {
        var package = Uri.EscapeDataString(Play.PackageName ?? throw new InvalidOperationException("Payments:GooglePlay:PackageName isn't set."));
        using var request = new HttpRequestMessage(HttpMethod.Get, new Uri(http.BaseAddress!, $"androidpublisher/v3/applications/{package}/subscriptions"));
        using var response = await SendAsync(request, ct);
        return PlayProduct.Read(await response.Content.ReadAsStringAsync(ct));
    }

    public async Task AcknowledgeAsync(string productId, string token, CancellationToken ct)
    {
        using var request = new HttpRequestMessage(HttpMethod.Post,
            new Uri(http.BaseAddress!, $"{Purchases}/subscriptions/{Uri.EscapeDataString(productId)}/tokens/{Uri.EscapeDataString(token)}:acknowledge"))
        {
            Content = JsonContent.Create(new { })
        };
        using var response = await SendAsync(request, ct);
    }

    /// <summary>
    /// Stops renewal. <paramref name="forGood"/> is the app's own stop, which the buyer can't take back in Play;
    /// otherwise it is as if they had cancelled there, and they may resubscribe before it runs out.
    /// </summary>
    public async Task CancelAsync(string token, bool forGood, CancellationToken ct)
    {
        using var request = new HttpRequestMessage(HttpMethod.Post, new Uri(http.BaseAddress!, $"{Purchases}/subscriptionsv2/tokens/{Uri.EscapeDataString(token)}:cancel"))
        {
            Content = JsonContent.Create(new
            {
                cancellationContext = new { cancellationType = forGood ? "DEVELOPER_REQUESTED_STOP_PAYMENTS" : "USER_REQUESTED_STOP_RENEWALS" }
            })
        };
        using var response = await SendAsync(request, ct);
    }

    private async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
    {
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", await access.TokenAsync(ct));
        var response = await http.SendAsync(request, ct);
        if (!response.IsSuccessStatusCode)
        {
            var error = await response.Content.ReadAsStringAsync(ct);
            response.Dispose();
            // The address holds the purchase token, so it stays out of the message (and the log it ends up in).
            throw new HttpRequestException($"Google Play answered {(int)response.StatusCode} to {request.Method} {request.RequestUri!.AbsolutePath.Split('/')[^1].Split(':')[^1]}: {error}",
                null, response.StatusCode);
        }
        return response;
    }
}

/// <summary>
/// Google Play as a provider: it sells nothing on the web (the phone app buys in Play, and <see cref="GooglePlayPurchases"/>
/// records it), so there is no checkout and no signed webhook; what it does here is stop a subscription the app ended.
/// </summary>
public sealed class GooglePlayPaymentProvider(GooglePlayClient play, IOptions<PaymentOptions> options) : IPaymentProvider
{
    public const string ProviderName = TvTracker.IntegrationEvents.StoreProducts.GooglePlay;

    public string Name => ProviderName;

    public bool SellsOnTheWeb => false;

    public Task<Uri> CreateCheckoutAsync(Financials.Data.CheckoutSession session, string returnUrl, CancellationToken ct) =>
        throw new NotSupportedException("Google Play subscriptions are bought in the Android app.");

    /// <summary>
    /// Nothing to do for one Play no longer renews (cancelled there, expired, revoked after a refund, or gone).
    /// </summary>
    public async Task CancelAsync(Financials.Data.Subscription subscription, bool now, CancellationToken ct)
    {
        if (await play.GetAsync(subscription.ProviderSubscriptionId, ct) is { Entitles: true, AutoRenew: true })
        {
            await play.CancelAsync(subscription.ProviderSubscriptionId, forGood: now, ct);
        }
    }

    public Task ResumeAsync(Financials.Data.Subscription subscription, CancellationToken ct) =>
        throw new NotSupportedException("A subscription cancelled in Google Play is resumed there.");

    public PaymentEvent? ReadWebhook(string body, IHeaderDictionary headers, DateTimeOffset now) => null;

    public string? ManageUrl(Financials.Data.Subscription subscription) => options.Value.GooglePlay.PackageName is { Length: > 0 } package
        ? $"https://play.google.com/store/account/subscriptions?package={Uri.EscapeDataString(package)}"
        : null;
}
