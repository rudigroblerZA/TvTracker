using System.Security.Claims;
using Microsoft.AspNetCore.Components.Authorization;
using OpenFeature;
using OpenFeature.Model;
using TvTracker;
using TvTracker.Tests;
using TvTracker.UI.Services;

namespace UI.UnitTests;

/// <summary>
/// What a host gives the shared UI, stood in for: who is signed in, their token, the device's storage and the flags.
/// </summary>
public sealed class Tokens : IAccessTokenProvider
{
    public string? Token { get; set; }

    public Task<string?> GetAccessTokenAsync(CancellationToken cancellationToken = default) => Task.FromResult(Token);
}

/// <summary>
/// The phone's offline store, in memory.
/// </summary>
public sealed class PhoneStorage : IOfflineStore
{
    public bool IsEnabled => true;

    public Dictionary<string, string> Responses { get; } = [];

    private readonly List<QueuedChange> changes = [];

    public IReadOnlyList<PendingRequest> Queue => [.. changes.Select(c => c.Request)];

    public Task StoreResponseAsync(string key, string json)
    {
        Responses[key] = json;
        return Task.CompletedTask;
    }

    public Task<string?> GetResponseAsync(string key) => Task.FromResult(Responses.GetValueOrDefault(key));

    public Task EnqueueAsync(PendingRequest request)
    {
        changes.Add(new QueuedChange(changes.Count == 0 ? 1 : changes[^1].Id + 1, request));
        return Task.CompletedTask;
    }

    public Task<IReadOnlyList<QueuedChange>> GetQueueAsync() => Task.FromResult<IReadOnlyList<QueuedChange>>([.. changes]);

    public Task RemoveAsync(QueuedChange change)
    {
        changes.Remove(change);
        return Task.CompletedTask;
    }
}

public sealed class SignedIn : AuthenticationStateProvider
{
    private ClaimsPrincipal user = new(new ClaimsIdentity());

    public override Task<AuthenticationState> GetAuthenticationStateAsync() => Task.FromResult(new AuthenticationState(user));

    /// <summary>
    /// Signs someone in (or, with null, out) and tells whoever listens, as a host does.
    /// </summary>
    public void Be(string? userId)
    {
        user = new(userId is null ? new ClaimsIdentity() : new ClaimsIdentity([new Claim("sub", userId)], "test"));
        NotifyAuthenticationStateChanged(GetAuthenticationStateAsync());
    }
}

/// <summary>
/// The flag server: answers from <see cref="IsOn"/>, given the flag and the plan in the context (null for none), and
/// keeps what it was asked.
/// </summary>
public sealed class Flagd : FeatureProvider
{
    public Func<string, string?, bool> IsOn { get; set; } = (_, _) => true;

    public List<(string Flag, string? Plan)> Asked { get; } = [];

    /// <summary>
    /// A client of this provider, under a name of its own: OpenFeature's providers are process-wide.
    /// </summary>
    public async Task<IFeatureClient> ClientAsync()
    {
        var domain = Guid.NewGuid().ToString("N");
        await Api.Instance.SetProviderAsync(domain, this);
        return Api.Instance.GetClient(domain);
    }

    public override Metadata GetMetadata() => new("stand-in");

    public override Task<ResolutionDetails<bool>> ResolveBooleanValueAsync(string flagKey, bool defaultValue, EvaluationContext? context = null,
        CancellationToken cancellationToken = default)
    {
        var plan = context?.ContainsKey(FeatureFlags.PlanAttribute) == true ? context.GetValue(FeatureFlags.PlanAttribute).AsString : null;
        lock (Asked)
        {
            Asked.Add((flagKey, plan));
        }
        return Task.FromResult(new ResolutionDetails<bool>(flagKey, IsOn(flagKey, plan)));
    }

    public override Task<ResolutionDetails<string>> ResolveStringValueAsync(string flagKey, string defaultValue, EvaluationContext? context = null,
        CancellationToken cancellationToken = default) => Task.FromResult(new ResolutionDetails<string>(flagKey, defaultValue));

    public override Task<ResolutionDetails<int>> ResolveIntegerValueAsync(string flagKey, int defaultValue, EvaluationContext? context = null,
        CancellationToken cancellationToken = default) => Task.FromResult(new ResolutionDetails<int>(flagKey, defaultValue));

    public override Task<ResolutionDetails<double>> ResolveDoubleValueAsync(string flagKey, double defaultValue, EvaluationContext? context = null,
        CancellationToken cancellationToken = default) => Task.FromResult(new ResolutionDetails<double>(flagKey, defaultValue));

    public override Task<ResolutionDetails<Value>> ResolveStructureValueAsync(string flagKey, Value defaultValue, EvaluationContext? context = null,
        CancellationToken cancellationToken = default) => Task.FromResult(new ResolutionDetails<Value>(flagKey, defaultValue));
}

/// <summary>
/// The device: its preferences in memory, the rest of what a host offers left out.
/// </summary>
public sealed class Device : IPlatformServices
{
    public Dictionary<string, string> Preferences { get; } = [];

    /// <summary>
    /// Thrown by the next read of a preference, as storage that can't be reached does.
    /// </summary>
    public Exception? StorageFails { get; set; }

    public Task<string?> GetPreferenceAsync(string key) =>
        StorageFails is { } failure ? Task.FromException<string?>(failure) : Task.FromResult(Preferences.GetValueOrDefault(key));

    public Task SetPreferenceAsync(string key, string? value)
    {
        if (value is null)
        {
            Preferences.Remove(key);
        }
        else
        {
            Preferences[key] = value;
        }
        return Task.CompletedTask;
    }

    /// <summary>
    /// What was half written as a session ended, as the browser's tab keeps it.
    /// </summary>
    public Dictionary<string, string> Drafts { get; } = [];

    public Task KeepDraftAsync(string key, string draft)
    {
        Drafts[key] = draft;
        return Task.CompletedTask;
    }

    /// <summary>
    /// What the browser waits for before it answers with a draft.
    /// </summary>
    public Task DraftsReady { get; set; } = Task.CompletedTask;

    public async Task<string?> TakeDraftAsync(string key)
    {
        await DraftsReady;
        return Drafts.Remove(key, out var draft) ? draft : null;
    }

    public bool BottomBar { get; set; }
    public bool BottomBarWhenNarrow { get; set; }
    public bool Tv { get; set; }

    /// <summary>
    /// What the device says of push: that it has none, unless the test says so.
    /// </summary>
    public PushStatus Push { get; set; } = new(PushAccess.Unavailable);

    /// <summary>
    /// The files the page handed over to be saved, by name.
    /// </summary>
    public Dictionary<string, string> SavedFiles { get; } = [];

    public string PublicWebAddress => "https://tv.example/";
    public Task<string?> GetDeviceTimeZoneAsync() => Task.FromResult<string?>(null);
    public Task<PushStatus> GetPushStatusAsync() => Task.FromResult(Push);

    /// <summary>
    /// Turning push on, as the device does it; refused unless the test says otherwise.
    /// </summary>
    public Func<bool> EnablesPush { get; set; } = () => false;

    /// <summary>
    /// What turning push on waits for first, as a browser signing up with its push service does.
    /// </summary>
    public Task SigningUp { get; set; } = Task.CompletedTask;

    public async Task<bool> EnablePushAsync()
    {
        await SigningUp;
        return EnablesPush();
    }

    public Task SaveTextFileAsync(string fileName, string content)
    {
        SavedFiles[fileName] = content;
        return Task.CompletedTask;
    }

    /// <summary>
    /// Whether the device can share a link; it can't unless the test says so.
    /// </summary>
    public bool Shares { get; set; }

    /// <summary>
    /// The links the page shared, in order.
    /// </summary>
    public List<(string Title, string Url)> Shared { get; } = [];

    public Task<bool> ShareLinkAsync(string title, string url)
    {
        if (Shares)
        {
            Shared.Add((title, url));
        }
        return Task.FromResult(Shares);
    }

    /// <summary>
    /// False in an app whose store doesn't let it sell plans itself.
    /// </summary>
    public bool SellsPlans { get; set; } = true;
}

/// <summary>
/// The app store the app came from, as the test has it: none (the web) until <see cref="Store"/> is named.
/// </summary>
public sealed class AppStore : IBillingService
{
    public string? Store { get; set; }

    public bool IsInitialized { get; private set; }

    /// <summary>
    /// False for a store that can't be reached.
    /// </summary>
    public bool Reachable { get; set; } = true;

    public List<BillingProduct> Sells { get; } = [];

    /// <summary>
    /// What this store account owns.
    /// </summary>
    public List<BillingPurchase> Owns { get; } = [];

    /// <summary>
    /// How the next purchase goes; one that is bought is then owned.
    /// </summary>
    public Func<string, BillingResult> Buys { get; set; } = product => new BillingResult(new BillingPurchase(product, $"token-for-{product}"));

    /// <summary>
    /// Each purchase started, with the account tag it carried.
    /// </summary>
    public List<(string Product, string? Account)> Asked { get; } = [];

    public Task<bool> InitializeAsync() => Task.FromResult(IsInitialized = Reachable);

    public Task<IReadOnlyList<BillingProduct>> GetProductsAsync() => Task.FromResult<IReadOnlyList<BillingProduct>>([.. Sells]);

    public Task<BillingResult> PurchaseAsync(string productId, string? accountTag)
    {
        Asked.Add((productId, accountTag));
        var result = Buys(productId);
        if (result.Purchase is { } bought)
        {
            Owns.Add(bought);
        }
        return Task.FromResult(result);
    }

    public Task<IReadOnlyList<BillingPurchase>> RestorePurchasesAsync() => Task.FromResult<IReadOnlyList<BillingPurchase>>([.. Owns]);
}

/// <summary>
/// The services, answered by the test, and the UI's clients of them, signed in or out as <see cref="Auth"/> says.
/// </summary>
public sealed class Backend
{
    public Backend(Func<StandInHttp.Asked, HttpResponseMessage> answer)
    {
        Http = new StandInHttp(answer);
        Identity = new IdentityClient(Http, Tokens, Offline, Connection, Client);
        Analytics = new AnalyticsClient(Http, Tokens, Offline, Connection, Client);
    }

    public StandInHttp Http { get; }
    public Tokens Tokens { get; } = new();
    public IOfflineStore Offline { get; } = new OnlineOnly();
    public ConnectionState Connection { get; } = new();
    public ClientInfo Client { get; } = new();
    public SignedIn Auth { get; } = new();
    public Flagd Flagd { get; } = new();
    public IdentityClient Identity { get; }
    public AnalyticsClient Analytics { get; }

    public async Task<FeatureFlagStore> FlagsAsync() => new(await Flagd.ClientAsync(), Auth, Identity);

    public IEnumerable<string> Paths => Http.Requests.Select(r => r.Url.PathAndQuery.TrimStart('/'));
}
