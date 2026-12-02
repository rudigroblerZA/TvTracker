using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Caching.Memory;
using Microsoft.Extensions.Logging.Abstractions;
using Notifications.API.Services;
using Notifications.Data;
using OpenFeature;
using OpenFeature.Model;
using OpenFeature.Providers.Memory;
using TvTracker;
using TvTracker.EventBus;
using TvTracker.IntegrationEvents;
using TvTracker.Persistence;
using TvTracker.Tests;

namespace Notifications.IntegrationTests;

/// <summary>
/// One alert about a show becoming an inbox item for each follower who wants it, and a queued delivery for each channel
/// they can be reached on.
/// </summary>
public sealed class FanOutTests(PostgresServer server) : NotificationsDatabaseTests(server)
{
    private const string Handler = "A handler";
    private const string Flag = "season-verdicts";

    private readonly Guid show = Guid.NewGuid();

    private NotificationContent Content(NotificationKind kind = NotificationKind.NewEpisode, string? flag = null) =>
        new(kind, show, null, "Friends", "A new episode airs tonight.", $"/shows/{show}", flag);

    private Follower Follows(string user) => new() { UserId = user, ShowId = show, FollowedAtUtc = Now.UtcDateTime };

    private static Device Device(string user, DevicePlatform platform) =>
        new() { Id = Guid.NewGuid(), UserId = user, Platform = platform, Token = $"{user}-{platform}" };

    /// <summary>
    /// Flags answered from memory: <see cref="Flag"/> is on for everyone but those in <paramref name="offFor"/>.
    /// </summary>
    private static async Task<CachedFlags> FlagsAsync(params string[] offFor)
    {
        var provider = new InMemoryProvider(new Dictionary<string, Flag>
        {
            [Flag] = new Flag<bool>(new Dictionary<string, bool> { ["on"] = true, ["off"] = false }, "on",
                context => offFor.Contains(context.TargetingKey) ? "off" : "on")
        });
        var domain = Guid.NewGuid().ToString();
        await Api.Instance.SetProviderAsync(domain, provider);
        return new CachedFlags(Api.Instance.GetClient(domain), new MemoryCache(new MemoryCacheOptions()));
    }

    private async Task NotifyAsync(IntegrationEvent e, NotificationContent content, CachedFlags? flags = null)
    {
        await using var db = Context();
        var fanOut = new NotificationFanOut(db, flags ?? await FlagsAsync(), Time, NullLogger<NotificationFanOut>.Instance);
        await fanOut.NotifyOnceAsync(e, Handler, [content], Ct);
    }

    private async Task<List<InboxItem>> InboxAsync()
    {
        await using var db = Context();
        return await db.Inbox.AsNoTracking().OrderBy(i => i.UserId).ToListAsync(Ct);
    }

    private async Task<List<(string User, DeliveryChannel Channel, DateTime At)>> DeliveriesAsync()
    {
        await using var db = Context();
        return (await db.Deliveries.AsNoTracking().OrderBy(d => d.UserId).ThenBy(d => d.Channel).ToListAsync(Ct))
            .Select(d => (d.UserId, d.Channel, d.ScheduledForUtc)).ToList();
    }

    [Fact]
    public async Task Followers_get_an_inbox_item_and_those_who_muted_the_show_or_follow_another_dont()
    {
        await SaveAsync(Follows("ann"), Follows("ben"), Follows("muted"),
            new ShowPreference { UserId = "muted", ShowId = show, Muted = true },
            new Follower { UserId = "elsewhere", ShowId = Guid.NewGuid(), FollowedAtUtc = Now.UtcDateTime });
        var e = new UserDeletedIntegrationEvent("unused");

        await NotifyAsync(e, Content());

        var inbox = await InboxAsync();
        Assert.Equal(["ann", "ben"], inbox.Select(i => i.UserId));
        Assert.All(inbox, i => Assert.Equal(
            (NotificationKind.NewEpisode, "Friends", "A new episode airs tonight.", show, e.Id, Now.UtcDateTime),
            (i.Kind, i.Title, i.Body, i.ShowId, i.SourceEventId, i.CreatedAtUtc)));
    }

    [Theory]
    [InlineData(NotificationKind.NewEpisode, "episodes")]
    [InlineData(NotificationKind.Crossover, "episodes")]
    [InlineData(NotificationKind.NewSeason, "seasons")]
    [InlineData(NotificationKind.SeasonVerdict, "verdicts")]
    [InlineData(NotificationKind.StatusChange, "status")]
    public async Task Someone_who_turned_a_kind_of_alert_off_isnt_told(NotificationKind kind, string turnedOff)
    {
        await SaveAsync(Follows("ann"), Follows("off"), new NotificationPreferences
        {
            UserId = "off",
            NewEpisodes = turnedOff != "episodes",
            NewSeasons = turnedOff != "seasons",
            SeasonVerdicts = turnedOff != "verdicts",
            StatusChanges = turnedOff != "status"
        });

        await NotifyAsync(new UserDeletedIntegrationEvent("unused"), Content(kind));

        Assert.Equal(["ann"], (await InboxAsync()).Select(i => i.UserId));
    }

    [Fact]
    public async Task A_delivery_is_queued_for_each_channel_the_follower_can_be_reached_on()
    {
        await SaveAsync(
            // No device and no preferences: the inbox item only.
            Follows("inbox-only"),
            Follows("phone"), Device("phone", DevicePlatform.Android),
            Follows("browser"), Device("browser", DevicePlatform.Web),
            Follows("everything"), Device("everything", DevicePlatform.iOS), Device("everything", DevicePlatform.Web),
            new NotificationPreferences { UserId = "everything", EmailEnabled = true, Email = "e@example.org" },
            // Has the devices, turned the channels off.
            Follows("declined"), Device("declined", DevicePlatform.Android), Device("declined", DevicePlatform.Web),
            new NotificationPreferences { UserId = "declined", PushEnabled = false, WebPushEnabled = false },
            // Email on without an address, and email kept for the weekly digest.
            Follows("no-address"), new NotificationPreferences { UserId = "no-address", EmailEnabled = true },
            Follows("digest"), new NotificationPreferences { UserId = "digest", EmailEnabled = true, Email = "d@example.org", WeeklyDigest = true });

        await NotifyAsync(new UserDeletedIntegrationEvent("unused"), Content());

        Assert.Equal(7, (await InboxAsync()).Count);
        Assert.Equal(
            [
                ("browser", DeliveryChannel.WebPush), ("everything", DeliveryChannel.Push), ("everything", DeliveryChannel.WebPush),
                ("everything", DeliveryChannel.Email), ("phone", DeliveryChannel.Push)
            ],
            (await DeliveriesAsync()).Select(d => (d.User, d.Channel)).OrderBy(d => d.User).ThenBy(d => d.Channel));
    }

    [Fact]
    public async Task During_quiet_hours_the_delivery_waits_for_their_morning_and_the_inbox_item_doesnt()
    {
        await SaveAsync(
            Follows("awake"), Device("awake", DevicePlatform.Android),
            Follows("asleep"), Device("asleep", DevicePlatform.Android),
            new NotificationPreferences { UserId = "asleep", QuietHoursStart = new TimeOnly(19, 0), QuietHoursEnd = new TimeOnly(7, 0) });

        await NotifyAsync(new UserDeletedIntegrationEvent("unused"), Content());

        Assert.Equal(2, (await InboxAsync()).Count);
        Assert.Equal(
            [("asleep", DeliveryChannel.Push, Now.UtcDateTime.Date.AddDays(1).AddHours(7)), ("awake", DeliveryChannel.Push, Now.UtcDateTime)],
            await DeliveriesAsync());
    }

    [Fact]
    public async Task An_event_heard_again_tells_nobody_twice()
    {
        await SaveAsync(Follows("ann"));
        var e = new UserDeletedIntegrationEvent("unused");

        await NotifyAsync(e, Content());
        await NotifyAsync(e, Content());

        Assert.Single(await InboxAsync());
    }

    [Fact]
    public async Task While_a_flag_holds_someone_back_the_event_stays_open_and_reaches_them_once_its_on()
    {
        await SaveAsync(Follows("ann"), Follows("held"));
        var e = new UserDeletedIntegrationEvent("unused");

        await NotifyAsync(e, Content(flag: Flag), await FlagsAsync(offFor: "held"));

        Assert.Equal(["ann"], (await InboxAsync()).Select(i => i.UserId));
        await using (var db = Context())
        {
            Assert.False(await db.HasProcessedAsync(e, Handler, Ct));
        }

        // Heard again with the flag on for everyone: the one held back is told, the other not again.
        await NotifyAsync(e, Content(flag: Flag), await FlagsAsync());

        Assert.Equal(["ann", "held"], (await InboxAsync()).Select(i => i.UserId));
        await using var read = Context();
        Assert.True(await read.HasProcessedAsync(e, Handler, Ct));
    }
}
