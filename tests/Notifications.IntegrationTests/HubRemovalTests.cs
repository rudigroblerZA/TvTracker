using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Social.API.IntegrationEvents;
using Social.API.Notifications;
using Social.Data;
using TvTracker.IntegrationEvents;
using TvTracker.Tests;

namespace Notifications.IntegrationTests;

/// <summary>
/// A deleted member's phones are taken off Notification Hubs, however long the hub is out of reach.
/// </summary>
public sealed class HubRemovalTests(PostgresServer server) : NotificationsDatabaseTests(server)
{
    private static Device Of(string user, DevicePlatform platform) =>
        new() { Id = Guid.CreateVersion7(), UserId = user, Platform = platform, Token = $"token-{Guid.NewGuid():N}", CreatedAtUtc = Now.UtcDateTime };

    private async Task<bool> LookAsync(string? hub)
    {
        var services = new ServiceCollection();
        services.AddLogging();
        services.AddDbContext<SocialContext>(options => options.UseNpgsql(ConnectionString));
        services.AddSingleton<IConfiguration>(new ConfigurationBuilder().AddInMemoryCollection([new("NotificationHubs:ConnectionString", hub)]).Build());
        services.AddScoped<NotificationHubPush>();
        await using var provider = services.BuildServiceProvider();
        using var signal = new HubRemovalSignal();
        using var worker = new HubRemovalWorker(provider.GetRequiredService<IServiceScopeFactory>(), signal, Time, NullLogger<HubRemovalWorker>.Instance);
        return await worker.RemoveNextAsync(Ct);
    }

    private async Task<List<HubRemoval>> LeftAsync()
    {
        await using var db = Context();
        return await db.HubRemovals.AsNoTracking().ToListAsync(Ct);
    }

    [Fact]
    public async Task Deleting_a_member_sets_their_phones_down_and_the_worker_tries_until_the_hub_takes_them_off()
    {
        var phone = Of("ann", DevicePlatform.Android);
        await SaveAsync(phone, Of("ann", DevicePlatform.Web), Of("ben", DevicePlatform.iOS));
        await using (var db = Context())
        {
            await new ProfileEventHandlers(db, Time).HandleAsync(new UserDeletedIntegrationEvent("ann"), Ct);
        }

        // A browser isn't at the hub, and Ben stays.
        Assert.Equal((phone.Id, 0), Assert.Single((await LeftAsync()).Select(r => (r.DeviceId, r.Attempts))));

        // The hub fails: kept, and left alone until it is due.
        Assert.False(await LookAsync(hub: "not a connection string"));
        var waiting = Assert.Single(await LeftAsync());
        Assert.Equal((1, Now.UtcDateTime.AddMinutes(1)), (waiting.Attempts, waiting.DueAtUtc));
        Assert.False(await LookAsync(hub: null));
        Assert.Single(await LeftAsync());

        Time.Advance(TimeSpan.FromMinutes(1));
        Assert.True(await LookAsync(hub: null));
        Assert.Empty(await LeftAsync());
        Assert.False(await LookAsync(hub: null));
    }

    [Fact]
    public void The_wait_grows_to_a_day()
    {
        Assert.Equal(TimeSpan.FromMinutes(1), HubRemovalWorker.RetryAfter(1));
        Assert.Equal(TimeSpan.FromMinutes(8), HubRemovalWorker.RetryAfter(4));
        Assert.Equal(TimeSpan.FromDays(1), HubRemovalWorker.RetryAfter(5000));
    }
}
