using System.Security.Claims;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Financials.API.Payments;
using Financials.Data;
using Microsoft.AspNetCore.Http.HttpResults;
using Microsoft.Extensions.Options;
using TvTracker;
using TvTracker.IntegrationEvents;

namespace Financials.API.Apis;

/// <param name="Store">Which store sold it (<see cref="StoreProducts.Stores"/>).</param>
/// <param name="Token">What the store gave the app for the purchase: Google Play's purchase token.</param>
public record StorePurchaseRequest(string Store, string Token);

/// <summary>
/// Whether a store is set up to sell: its settings are there, it answers the service, and it has the app's products.
/// </summary>
/// <param name="Configured">The settings the service needs to ask the store are set.</param>
/// <param name="Ready">Every product is there and can be bought.</param>
/// <param name="Problem">What is in the way, in a sentence; null when ready.</param>
public record StoreCheckDto(bool Configured, bool Ready, string? Problem, IReadOnlyList<PlayProduct> Products);

// Plans bought in the phone app through its store. The app buys with the store's own billing, then presents the
// purchase here; nothing it says is believed until the store confirms it (GooglePlayPurchases).
public static partial class PaymentsApi
{
    /// <summary>
    /// The longest purchase token taken (and kept, as the subscription's id at its provider).
    /// </summary>
    public const int StoreTokenLength = FinancialsContext.ProviderSubscriptionIdLength;

    /// <summary>
    /// The stores whose purchases can be checked here, which is what lets the app sell through them: a store the
    /// service can't ask would take the money and move no plan.
    /// </summary>
    internal static IReadOnlyList<string> Stores(PaymentOptions options) => options.GooglePlay.Configured ? [StoreProducts.GooglePlay] : [];

    private static void MapStorePurchases(IEndpointRouteBuilder app, RouteGroupBuilder members)
    {
        members.MapPost("/me/store-purchases", ClaimStorePurchaseAsync);
        // Before the first sale: whether Play is set up as the app needs. For admins, and not behind the flags.
        app.MapGet("/api/v1/admin/payments/stores/googleplay/check", CheckGooglePlayAsync).RequireAuthorization().RequireAppAdmin();

        // Play's real-time developer notifications, pushed by Pub/Sub. Like the webhooks, not behind the flags.
        app.MapPost("/api/v1/payments/stores/googleplay/notifications", GooglePlayNotificationAsync).AllowAnonymous()
            .RequireRateLimiting(ClientRateLimiting.Webhook);
    }

    /// <summary>
    /// Asks Play for the app's subscription products as the service account, which tries the three things a sale
    /// depends on: the package and key are set, Google takes the key and lets the account see the app, and each of
    /// the four products is there with a base plan that can be bought.
    /// </summary>
    private static async Task<Ok<StoreCheckDto>> CheckGooglePlayAsync(GooglePlayClient play, IOptions<PaymentOptions> options, CancellationToken ct)
    {
        if (!options.Value.GooglePlay.Configured)
        {
            return TypedResults.Ok(new StoreCheckDto(false, false, "The app's package and a service account's key aren't both set.", []));
        }
        try
        {
            var products = await play.ProductsAsync(ct);
            var ready = products.All(p => p.State == PlayProduct.Ready);
            return TypedResults.Ok(new StoreCheckDto(true, ready,
                ready ? null : "Not every subscription is in the Play Console with an active base plan.", products));
        }
        catch (Exception ex) when (ProviderFailed(ex, ct))
        {
            // Google's own words (a key it doesn't know, an account not invited to the app) are what an admin needs here.
            return TypedResults.Ok(new StoreCheckDto(true, false, $"Google Play couldn't be asked: {ex.Message}", []));
        }
    }

    private static async Task<Results<Ok<SubscriptionDto>, Accepted, ValidationProblem, Conflict<string>, ProblemHttpResult>> ClaimStorePurchaseAsync(
        StorePurchaseRequest request, ClaimsPrincipal user, FinancialsContext db, PaymentProviders providers, GooglePlayPurchases play,
        IOptions<PaymentOptions> options, ILoggerFactory loggers, CancellationToken ct)
    {
        if (request.Token is not { Length: > 0 and <= StoreTokenLength })
        {
            return TypedResults.ValidationProblem(new Dictionary<string, string[]> { ["token"] = ["The purchase's token is missing."] });
        }
        if (!Stores(options.Value).Contains(request.Store))
        {
            return TypedResults.Problem("Purchases from that store can't be checked here yet.", statusCode: StatusCodes.Status404NotFound);
        }
        var userId = user.GetUserId();
        StoreClaim claim;
        try
        {
            claim = await play.ClaimAsync(userId, request.Token, ct);
        }
        catch (Exception ex) when (ProviderFailed(ex, ct))
        {
            StoreFailed(loggers.CreateLogger(typeof(PaymentsApi)), ex, request.Store);
            return TypedResults.Problem("The store didn't answer; your purchase is safe, and is picked up when you open this page again.",
                statusCode: StatusCodes.Status502BadGateway);
        }
        return claim switch
        {
            StoreClaim.Applied when await LatestAsync(db, userId, ct) is { } subscription => TypedResults.Ok(ToDto(subscription, providers)),
            StoreClaim.Pending => TypedResults.Accepted((string?)null),
            StoreClaim.NotFound => TypedResults.Problem("The store has no such purchase.", statusCode: StatusCodes.Status404NotFound),
            StoreClaim.UnknownProduct => TypedResults.ValidationProblem(new Dictionary<string, string[]> { ["token"] = ["That purchase isn't for a plan."] }),
            StoreClaim.NotActive => TypedResults.Conflict("That purchase has run out."),
            StoreClaim.SomeoneElses => TypedResults.Conflict("That purchase belongs to another account."),
            _ => TypedResults.Conflict("You already have a subscription. This purchase wasn't taken up, and the store refunds it within a few days.")
        };
    }

    /// <summary>
    /// A Pub/Sub push: <c>{"message":{"data":"base64 of a DeveloperNotification"}}</c>. It must carry the configured
    /// token, and even then only says which purchase to ask Play about. Answered 200 once dealt with (or not ours to
    /// deal with), and with an error when Play couldn't be asked, so Pub/Sub sends it again.
    /// </summary>
    private static async Task<Results<Ok, BadRequest, NotFound, StatusCodeHttpResult>> GooglePlayNotificationAsync(
        HttpRequest request, string? token, GooglePlayPurchases play, IOptions<PaymentOptions> options, ILoggerFactory loggers, CancellationToken ct)
    {
        var logger = loggers.CreateLogger(typeof(PaymentsApi));
        var settings = options.Value.GooglePlay;
        if (!settings.Configured || settings.NotificationToken is not { Length: > 0 } expected)
        {
            return TypedResults.NotFound();
        }
        if (token is null || !CryptographicOperations.FixedTimeEquals(Encoding.UTF8.GetBytes(token), Encoding.UTF8.GetBytes(expected)))
        {
            WebhookRefused(logger, StoreProducts.GooglePlay);
            return TypedResults.BadRequest();
        }
        if (await ReadWebhookBodyAsync(request, ct) is not { } body)
        {
            return TypedResults.StatusCode(StatusCodes.Status413PayloadTooLarge);
        }
        if (PlayNotification.Read(body, settings.PackageName!) is not { } notification)
        {
            return TypedResults.BadRequest();
        }
        try
        {
            if (notification.RefundedOrderId is { } order)
            {
                await play.RefundedAsync(notification.Token, order, notification.FullRefund, ct);
            }
            else if (notification.Token.Length > 0)
            {
                await play.SyncAsync(notification.Token, ct);
            }
        }
        catch (Exception ex) when (ProviderFailed(ex, ct))
        {
            StoreFailed(logger, ex, StoreProducts.GooglePlay);
            return TypedResults.StatusCode(StatusCodes.Status502BadGateway);
        }
        return TypedResults.Ok();
    }

    [LoggerMessage(Level = LogLevel.Error, Message = "A purchase couldn't be checked with {Store}")]
    private static partial void StoreFailed(ILogger logger, Exception exception, string store);
}

/// <summary>
/// What a Play notification asks for: a look at a subscription, or a refund to record. <see cref="Token"/> is empty for
/// one there is nothing to do about (Play's test message, a one-time product).
/// </summary>
public sealed record PlayNotification(string Token, string? RefundedOrderId = null, bool FullRefund = false)
{
    /// <summary>
    /// Null for a body that isn't a notification for <paramref name="packageName"/>.
    /// </summary>
    public static PlayNotification? Read(string body, string packageName)
    {
        try
        {
            using var push = JsonDocument.Parse(body);
            if (!push.RootElement.TryGetProperty("message", out var message) || ProviderWire.Text(message, "data") is not { } data)
            {
                return null;
            }
            using var notification = JsonDocument.Parse(Convert.FromBase64String(data));
            var root = notification.RootElement;
            if (ProviderWire.Text(root, "packageName") != packageName)
            {
                return null;
            }
            if (root.TryGetProperty("subscriptionNotification", out var subscription) && ProviderWire.Text(subscription, "purchaseToken") is { Length: > 0 and <= PaymentsApi.StoreTokenLength } token)
            {
                return new PlayNotification(token);
            }
            // productType 1 is a subscription; refundType 1 the whole payment.
            if (root.TryGetProperty("voidedPurchaseNotification", out var voided) && Number(voided, "productType") == 1
                && ProviderWire.Text(voided, "purchaseToken") is { Length: > 0 and <= PaymentsApi.StoreTokenLength } voidedToken
                && ProviderWire.Text(voided, "orderId") is { Length: > 0 } order)
            {
                return new PlayNotification(voidedToken, order, Number(voided, "refundType") == 1);
            }
            return new PlayNotification("");
        }
        catch (Exception ex) when (ex is JsonException or FormatException)
        {
            return null;
        }
    }

    private static int? Number(JsonElement element, string name) =>
        element.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.Number && value.TryGetInt32(out var number) ? number : null;
}
