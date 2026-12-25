using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Social.API.Notifications;
using Social.Data;
using TvTracker.Tests;

namespace Notifications.IntegrationTests;

/// <summary>
/// Sending what is queued: only what is due, a failure tried again later and later, and given up on in the end.
/// </summary>
public sealed class DeliveryWorkerTests(PostgresServer server) : NotificationsDatabaseTests(server)
{
    /// <summary>
    /// A channel's sender that answers as told and keeps what it was asked to send.
    /// </summary>
    private sealed class Sender(DeliveryChannel channel, Func<Delivery, SendResult> answer) : IChannelSender
    {
        public List<string> Sent { get; } = [];

        public DeliveryChannel Channel => channel;

        public bool IsConfigured => true;

        public Task<SendResult> SendAsync(Delivery delivery, CancellationToken ct)
        {
            // The worker loads the item with the delivery: a sender reads its title and body from there.
            Sent.Add(delivery.InboxItem.Title);
            return Task.FromResult(answer(delivery));
        }
    }

    private async Task<Delivery> QueueAsync(string title, DeliveryChannel channel = DeliveryChannel.Push, TimeSpan? dueIn = null)
    {
        var item = new InboxItem { Id = Guid.CreateVersion7(), UserId = "ann", Kind = NotificationKind.NewEpisode, Title = title, Body = "Body", SourceEventId = Guid.NewGuid(), CreatedAtUtc = Now.UtcDateTime };
        var delivery = NotificationFanOut.NewDelivery(item, channel, Now.UtcDateTime + (dueIn ?? TimeSpan.Zero));
        await SaveAsync(item, delivery);
        return delivery;
    }

    private Task<int> RunAsync(params IChannelSender[] senders) => RunAsync(Ct, senders);

    private async Task<int> RunAsync(CancellationToken ct, params IChannelSender[] senders)
    {
        var services = new ServiceCollection();
        services.AddDbContext<SocialContext>(options => options.UseNpgsql(ConnectionString));
        foreach (var sender in senders)
        {
            services.AddSingleton(sender);
        }
        await using var provider = services.BuildServiceProvider();
        using var worker = new DeliveryWorker(provider.GetRequiredService<IServiceScopeFactory>(), Time, NullLogger<DeliveryWorker>.Instance);
        return await worker.ProcessBatchAsync(ct);
    }

    private async Task<Delivery> ReadAsync(Delivery delivery)
    {
        await using var db = Context();
        return await db.Deliveries.AsNoTracking().SingleAsync(d => d.Id == delivery.Id, Ct);
    }

    [Fact]
    public async Task What_is_due_is_sent_oldest_first_and_what_isnt_yet_waits()
    {
        var second = await QueueAsync("Second", dueIn: TimeSpan.FromMinutes(-1));
        var first = await QueueAsync("First", dueIn: TimeSpan.FromMinutes(-5));
        var later = await QueueAsync("Later", dueIn: TimeSpan.FromMinutes(5));
        var push = new Sender(DeliveryChannel.Push, _ => SendResult.Ok);

        Assert.Equal(2, await RunAsync(push));

        Assert.Equal(["First", "Second"], push.Sent);
        Assert.All(new[] { await ReadAsync(first), await ReadAsync(second) }, d =>
            Assert.Equal((DeliveryStatus.Sent, Now.UtcDateTime, 1, null), (d.Status, d.SentAtUtc, d.Attempts, d.LastError)));
        Assert.Equal((DeliveryStatus.Pending, 0), ((await ReadAsync(later)).Status, (await ReadAsync(later)).Attempts));

        // Nothing is sent twice.
        Assert.Equal(0, await RunAsync(push));
    }

    [Fact]
    public async Task Each_delivery_goes_to_its_channels_sender_and_one_without_a_sender_is_skipped()
    {
        var byPush = await QueueAsync("By push");
        var byEmail = await QueueAsync("By email", DeliveryChannel.Email);
        var push = new Sender(DeliveryChannel.Push, _ => SendResult.Ok);

        await RunAsync(push);

        Assert.Equal(["By push"], push.Sent);
        Assert.Equal(DeliveryStatus.Sent, (await ReadAsync(byPush)).Status);
        var skipped = await ReadAsync(byEmail);
        Assert.Equal((DeliveryStatus.Skipped, "No sender for this channel."), (skipped.Status, skipped.LastError));
    }

    [Fact]
    public async Task One_whose_channel_is_not_set_up_is_skipped_and_not_tried_again()
    {
        var delivery = await QueueAsync("Nowhere to go");
        var push = new Sender(DeliveryChannel.Push, _ => SendResult.NotSetUp);

        await RunAsync(push);
        Time.Advance(TimeSpan.FromHours(1));
        Assert.Equal(0, await RunAsync(push));

        var skipped = await ReadAsync(delivery);
        Assert.Equal((DeliveryStatus.Skipped, null, "This channel isn't set up."), (skipped.Status, skipped.SentAtUtc, skipped.LastError));
    }

    [Fact]
    public async Task A_failure_is_tried_again_after_1_then_4_then_9_minutes_and_then_given_up_on()
    {
        var delivery = await QueueAsync("Stubborn");
        var push = new Sender(DeliveryChannel.Push, _ => new SendResult(false, "The gateway timed out."));

        foreach (var minutes in new[] { 1, 4, 9 })
        {
            Assert.Equal(1, await RunAsync(push));
            var waiting = await ReadAsync(delivery);
            Assert.Equal((DeliveryStatus.Pending, Time.GetUtcNow().UtcDateTime.AddMinutes(minutes), "The gateway timed out."),
                (waiting.Status, waiting.ScheduledForUtc, waiting.LastError));

            // Not before its time.
            Time.Advance(TimeSpan.FromMinutes(minutes) - TimeSpan.FromSeconds(1));
            Assert.Equal(0, await RunAsync(push));
            Time.Advance(TimeSpan.FromSeconds(1));
        }

        Assert.Equal(1, await RunAsync(push));

        var failed = await ReadAsync(delivery);
        Assert.Equal((DeliveryStatus.Failed, 4, null), (failed.Status, failed.Attempts, failed.SentAtUtc));
        Assert.Equal(0, await RunAsync(push));
        Assert.Equal(4, push.Sent.Count);
    }

    [Fact]
    public async Task A_delivery_that_goes_through_on_a_later_try_is_sent_and_its_error_cleared()
    {
        var delivery = await QueueAsync("Second time lucky");
        var tries = 0;
        var push = new Sender(DeliveryChannel.Push, _ => ++tries == 1 ? new SendResult(false, "Busy.") : SendResult.Ok);

        await RunAsync(push);
        Time.Advance(TimeSpan.FromMinutes(1));
        await RunAsync(push);

        var sent = await ReadAsync(delivery);
        Assert.Equal((DeliveryStatus.Sent, 2, null, Time.GetUtcNow().UtcDateTime), (sent.Status, sent.Attempts, sent.LastError, sent.SentAtUtc));
    }

    [Fact]
    public async Task What_was_sent_is_kept_as_sent_when_the_batch_does_not_finish()
    {
        var sent = await QueueAsync("Sent", dueIn: TimeSpan.FromMinutes(-2));
        var stopped = await QueueAsync("Stopped");
        using var stopping = new CancellationTokenSource();
        var push = new Sender(DeliveryChannel.Push, d =>
        {
            if (d.Id == stopped.Id)
            {
                stopping.Cancel();
                stopping.Token.ThrowIfCancellationRequested();
            }
            return SendResult.Ok;
        });

        await Assert.ThrowsAsync<OperationCanceledException>(() => RunAsync(stopping.Token, push));

        Assert.Equal(DeliveryStatus.Sent, (await ReadAsync(sent)).Status);
        Assert.Equal(DeliveryStatus.Pending, (await ReadAsync(stopped)).Status);
    }

    [Fact]
    public async Task A_member_deleted_while_their_alert_is_sent_does_not_cost_the_rest_of_the_batch()
    {
        var deleted = await QueueAsync("Deleted", dueIn: TimeSpan.FromMinutes(-2));
        var fine = await QueueAsync("Fine");
        var push = new Sender(DeliveryChannel.Push, d =>
        {
            if (d.Id == deleted.Id)
            {
                using var db = Context();
                db.Deliveries.Where(x => x.Id == deleted.Id).ExecuteDelete();
            }
            return SendResult.Ok;
        });

        Assert.Equal(2, await RunAsync(push));

        Assert.Equal(DeliveryStatus.Sent, (await ReadAsync(fine)).Status);
    }

    [Fact]
    public async Task A_sender_that_times_out_counts_as_a_failure()
    {
        var slow = await QueueAsync("Slow");

        await RunAsync(new Sender(DeliveryChannel.Push, _ => throw new TaskCanceledException("The hub took too long.")));

        var waiting = await ReadAsync(slow);
        Assert.Equal((DeliveryStatus.Pending, "The hub took too long."), (waiting.Status, waiting.LastError));
    }

    [Fact]
    public async Task A_sender_that_throws_counts_as_a_failure_and_the_rest_of_the_batch_still_goes()
    {
        var broken = await QueueAsync("Broken", dueIn: TimeSpan.FromMinutes(-2));
        var fine = await QueueAsync("Fine");
        var push = new Sender(DeliveryChannel.Push, d => d.Id == broken.Id ? throw new InvalidOperationException(new string('x', 1500)) : SendResult.Ok);

        await RunAsync(push);

        var failed = await ReadAsync(broken);
        Assert.Equal(DeliveryStatus.Pending, failed.Status);
        // Kept short enough to store.
        Assert.Equal(1000, failed.LastError!.Length);
        Assert.Equal(DeliveryStatus.Sent, (await ReadAsync(fine)).Status);
    }
}
