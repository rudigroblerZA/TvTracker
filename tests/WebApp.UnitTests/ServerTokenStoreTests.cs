using System.Net;
using System.Security.Claims;
using Microsoft.AspNetCore.Components.Authorization;
using Microsoft.AspNetCore.Components.Server;
using Microsoft.Extensions.Caching.Distributed;
using Microsoft.Extensions.Caching.Memory;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using TvTracker.Tests;
using TvTracker.UI.Services;
using WebApp.Services;

namespace WebApp.UnitTests;

/// <summary>
/// The tokens the web app keeps for whoever is signed in: a set for each sign-in, not one for the member.
/// </summary>
public sealed class ServerTokenStoreTests
{
    private readonly HeldCache cache = new();
    private readonly StandInHttp keycloak;
    private readonly ServerTokenStore store;

    private Func<StandInHttp.Asked, HttpResponseMessage> refresh = _ => new HttpResponseMessage(HttpStatusCode.BadRequest);

    public ServerTokenStoreTests()
    {
        keycloak = new StandInHttp(asked => refresh(asked));
        var configuration = new ConfigurationBuilder().AddInMemoryCollection([new("Identity:Url", "https://keycloak.test")]).Build();
        store = new ServerTokenStore(cache, keycloak, configuration, NullLogger<ServerTokenStore>.Instance);
    }

    private static ClaimsPrincipal Person(string id) => new(new ClaimsIdentity([new Claim("sub", id)], "test"));

    private static StoredTokens Tokens(string name, int minutes = 5) => new(name, $"{name}-refresh", $"{name}-id", DateTimeOffset.UtcNow.AddMinutes(minutes));

    private async Task<ClaimsPrincipal> SignedInAsync(string id, StoredTokens tokens)
    {
        var user = Person(id);
        await store.BeginAsync(user, tokens, Ct);
        return user;
    }

    [Fact]
    public async Task Signing_out_of_one_browser_leaves_the_members_others_signed_in()
    {
        var laptop = await SignedInAsync("ann", Tokens("laptop"));
        var desktop = await SignedInAsync("ann", Tokens("desktop"));
        Assert.Equal("laptop", await store.GetValidAccessTokenAsync(laptop, Ct));

        var ended = await store.EndAsync(laptop, Ct);

        // Keycloak is told of the sign-in that ended, not the latest one.
        Assert.Equal("laptop-id", ended?.IdToken);
        Assert.Null(await store.GetValidAccessTokenAsync(laptop, Ct));
        Assert.Equal("desktop", await store.GetValidAccessTokenAsync(desktop, Ct));
    }

    [Fact]
    public async Task A_refresh_that_is_refused_ends_that_sign_in_alone()
    {
        var laptop = await SignedInAsync("ann", Tokens("laptop", minutes: 0));
        var desktop = await SignedInAsync("ann", Tokens("desktop"));

        Assert.Null(await store.GetValidAccessTokenAsync(laptop, Ct));

        Assert.Contains("refresh_token=laptop-refresh", Assert.Single(keycloak.Requests).Body, StringComparison.Ordinal);
        Assert.Equal("desktop", await store.GetValidAccessTokenAsync(desktop, Ct));
    }

    [Fact]
    public async Task Tokens_about_to_expire_are_refreshed_once_and_kept()
    {
        refresh = _ => StandInHttp.Json("""{"access_token":"renewed","refresh_token":"next","expires_in":300}""");
        var laptop = await SignedInAsync("ann", Tokens("laptop", minutes: 0));

        Assert.Equal(["renewed", "renewed"], await Task.WhenAll(store.GetValidAccessTokenAsync(laptop, Ct), store.GetValidAccessTokenAsync(laptop, Ct)));

        Assert.Single(keycloak.Requests);
        // The id token, which signing out needs, is kept when the answer has none.
        Assert.Equal(("renewed", "next", "laptop-id"), await store.EndAsync(laptop, Ct) is { } t ? (t.AccessToken, t.RefreshToken, t.IdToken) : default);
    }

    [Fact]
    public async Task A_cookie_from_before_each_sign_in_had_its_own_tokens_still_finds_the_members()
    {
        await cache.SetStringAsync("webapp:tokens:ann", System.Text.Json.JsonSerializer.Serialize(Tokens("old")), Ct);
        var before = Person("ann");
        Assert.Equal("old", await store.GetValidAccessTokenAsync(before, Ct));

        var after = await SignedInAsync("ann", Tokens("new"));

        Assert.Equal("old", await store.GetValidAccessTokenAsync(before, Ct));
        Assert.Equal("new", await store.GetValidAccessTokenAsync(after, Ct));
    }

    [Fact]
    public async Task Keycloak_being_down_ends_nobodys_sign_in()
    {
        refresh = _ => new HttpResponseMessage(HttpStatusCode.ServiceUnavailable);
        var laptop = await SignedInAsync("ann", Tokens("laptop", minutes: 0));
        var (provider, state, connection) = Page(laptop);

        await Assert.ThrowsAsync<HttpRequestException>(() => provider.GetAccessTokenAsync(Ct));

        Assert.True((await state.GetAuthenticationStateAsync()).User.Identity!.IsAuthenticated);
        Assert.False(connection.SessionEnded);
        refresh = _ => StandInHttp.Json("""{"access_token":"renewed","expires_in":300}""");
        Assert.Equal("renewed", await provider.GetAccessTokenAsync(Ct));
    }

    [Fact]
    public async Task Everyone_waiting_for_a_refresh_hears_that_keycloak_is_down_from_the_one()
    {
        refresh = _ => new HttpResponseMessage(HttpStatusCode.ServiceUnavailable);
        var laptop = await SignedInAsync("ann", Tokens("laptop", minutes: 0));
        using var leaving = new CancellationTokenSource();

        // The first has read the tokens and started the refresh, which waits to read them again.
        cache.HoldRead(2);
        var first = store.GetValidAccessTokenAsync(laptop, leaving.Token);
        Task[] others = [store.GetValidAccessTokenAsync(laptop, Ct), store.GetValidAccessTokenAsync(laptop, Ct)];
        await leaving.CancelAsync();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => first);
        cache.Release();

        foreach (var other in others)
        {
            await Assert.ThrowsAsync<HttpRequestException>(() => other);
        }
        Assert.Single(keycloak.Requests);
    }

    [Fact]
    public async Task A_page_whose_sign_in_has_ended_is_told_so_and_shown_as_signed_out()
    {
        var (provider, state, connection) = Page(await SignedInAsync("ann", Tokens("laptop", minutes: 0)));
        var changes = 0;
        state.AuthenticationStateChanged += _ => changes++;

        Assert.Null(await provider.GetAccessTokenAsync(Ct));
        Assert.Null(await provider.GetAccessTokenAsync(Ct));

        Assert.False((await state.GetAuthenticationStateAsync()).User.Identity!.IsAuthenticated);
        Assert.True(connection.SessionEnded);
        Assert.Equal(1, changes);
    }

    [Fact]
    public async Task A_visitor_who_never_signed_in_isnt_told_a_session_ended()
    {
        var (provider, _, connection) = Page(new ClaimsPrincipal(new ClaimsIdentity()));

        Assert.Null(await provider.GetAccessTokenAsync(Ct));

        Assert.False(connection.SessionEnded);
    }

    private (WebAccessTokenProvider Provider, ServerAuthenticationStateProvider State, ConnectionState Connection) Page(ClaimsPrincipal user)
    {
        var state = new ServerAuthenticationStateProvider();
        state.SetAuthenticationState(Task.FromResult(new AuthenticationState(user)));
        var connection = new ConnectionState();
        return (new WebAccessTokenProvider(state, store, connection), state, connection);
    }

    [Fact]
    public async Task Nobody_signed_in_has_no_tokens()
    {
        var nobody = new ClaimsPrincipal(new ClaimsIdentity());
        await store.BeginAsync(nobody, Tokens("x"), Ct);

        Assert.Null(await store.GetValidAccessTokenAsync(nobody, Ct));
        Assert.Null(await store.EndAsync(nobody, Ct));
    }

    /// <summary>
    /// A cache in memory, one of whose reads can be made to wait.
    /// </summary>
    private sealed class HeldCache : IDistributedCache
    {
        private readonly MemoryDistributedCache memory = new(Options.Create(new MemoryDistributedCacheOptions()));
        private readonly TaskCompletionSource released = new(TaskCreationOptions.RunContinuationsAsynchronously);
        private int readsToHeld;

        /// <param name="read">Which read from now on waits for <see cref="Release"/>, counted from 1.</param>
        public void HoldRead(int read) => readsToHeld = read;

        public void Release() => released.SetResult();

        public async Task<byte[]?> GetAsync(string key, CancellationToken token = default)
        {
            if (Interlocked.Decrement(ref readsToHeld) == 0)
            {
                await released.Task.WaitAsync(token);
            }
            return memory.Get(key);
        }

        public byte[]? Get(string key) => memory.Get(key);
        public void Set(string key, byte[] value, DistributedCacheEntryOptions options) => memory.Set(key, value, options);
        public Task SetAsync(string key, byte[] value, DistributedCacheEntryOptions options, CancellationToken token = default) => memory.SetAsync(key, value, options, token);
        public void Refresh(string key) => memory.Refresh(key);
        public Task RefreshAsync(string key, CancellationToken token = default) => memory.RefreshAsync(key, token);
        public void Remove(string key) => memory.Remove(key);
        public Task RemoveAsync(string key, CancellationToken token = default) => memory.RemoveAsync(key, token);
    }
}
