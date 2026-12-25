using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Social.API.Notifications;
using Social.Data;
using TvTracker;
using TvTracker.Tests;

namespace Notifications.IntegrationTests;

/// <summary>
/// A test notification: sent on every channel that can take one, and an honest word about each that can't.
/// </summary>
public sealed class TestNotifierTests
{
    private static readonly DevicePlatform[] Both = [DevicePlatform.Android, DevicePlatform.Web];

    private readonly Sender push = new(DeliveryChannel.Push);
    private readonly Sender web = new(DeliveryChannel.WebPush);
    private readonly Sender email = new(DeliveryChannel.Email);

    private static NotificationPreferences Ann() => new() { UserId = "ann", PushEnabled = true, WebPushEnabled = true, EmailEnabled = true, Email = "ann@example.com" };

    private async Task<TestOutcome[]> TestAsync(NotificationPreferences prefs, params DevicePlatform[] devices)
    {
        var services = new ServiceCollection();
        foreach (var sender in new[] { push, web, email })
        {
            services.AddSingleton<IChannelSender>(sender);
        }
        await using var provider = services.BuildServiceProvider();
        var tests = new TestNotifier(provider.GetRequiredService<IServiceScopeFactory>(), new Branding(), TimeProvider.System, NullLogger<TestNotifier>.Instance)
        {
            Limit = TimeSpan.FromMilliseconds(200)
        };
        var results = await tests.SendAsync(prefs, devices, Ct);
        Assert.Equal([DeliveryChannel.Push, DeliveryChannel.WebPush, DeliveryChannel.Email], results.Select(r => r.Channel));
        return [.. results.Select(r => r.Outcome)];
    }

    [Fact]
    public async Task It_goes_out_every_way_alerts_do()
    {
        Assert.Equal([TestOutcome.Sent, TestOutcome.Sent, TestOutcome.Sent], await TestAsync(Ann(), Both));

        Assert.All(new[] { push, web, email }, s => Assert.Equal(("ann", "Test notification"), Assert.Single(s.Sent)));
    }

    [Fact]
    public async Task What_is_off_is_not_sent_but_email_is_while_the_digest_wants_it()
    {
        var prefs = Ann();
        (prefs.PushEnabled, prefs.WebPushEnabled, prefs.EmailEnabled) = (false, false, false);
        Assert.Equal([TestOutcome.Off, TestOutcome.Off, TestOutcome.Off], await TestAsync(prefs, Both));
        Assert.Empty(push.Sent.Concat(web.Sent).Concat(email.Sent));

        prefs.WeeklyDigest = true;
        Assert.Equal([TestOutcome.Off, TestOutcome.Off, TestOutcome.Sent], await TestAsync(prefs, Both));
    }

    [Fact]
    public async Task With_nowhere_to_send_it_says_what_is_missing()
    {
        var prefs = Ann();
        prefs.Email = null;

        Assert.Equal([TestOutcome.NoDevice, TestOutcome.NoDevice, TestOutcome.NoAddress], await TestAsync(prefs));
        Assert.Equal([TestOutcome.Sent, TestOutcome.NoDevice, TestOutcome.NoAddress], await TestAsync(prefs, DevicePlatform.iOS));
        Assert.Equal([TestOutcome.NoDevice, TestOutcome.Sent, TestOutcome.NoAddress], await TestAsync(prefs, DevicePlatform.Web));
    }

    [Fact]
    public async Task A_channel_with_nothing_to_send_with_is_not_called_sent()
    {
        push.IsConfigured = web.IsConfigured = email.IsConfigured = false;

        Assert.Equal([TestOutcome.NotSetUp, TestOutcome.NotSetUp, TestOutcome.NotSetUp], await TestAsync(Ann(), Both));
    }

    [Fact]
    public async Task One_that_is_refused_fails_or_never_answers_does_not_cost_the_others_theirs()
    {
        push.Answer = _ => throw new InvalidOperationException("The hub said no.");
        web.Answer = async ct =>
        {
            await Task.Delay(Timeout.Infinite, ct);
            return SendResult.Ok;
        };
        Assert.Equal([TestOutcome.Failed, TestOutcome.Failed, TestOutcome.Sent], await TestAsync(Ann(), Both));

        email.Answer = _ => Task.FromResult(new SendResult(false, "Refused."));
        Assert.Equal(TestOutcome.Failed, (await TestAsync(Ann(), Both))[2]);
    }

    private sealed class Sender(DeliveryChannel channel) : IChannelSender
    {
        public DeliveryChannel Channel => channel;

        public bool IsConfigured { get; set; } = true;

        public Func<CancellationToken, Task<SendResult>> Answer { get; set; } = _ => Task.FromResult(SendResult.Ok);

        public List<(string UserId, string Title)> Sent { get; } = [];

        public Task<SendResult> SendAsync(Delivery delivery, CancellationToken ct)
        {
            Sent.Add((delivery.UserId, delivery.InboxItem.Title));
            return Answer(ct);
        }
    }
}
