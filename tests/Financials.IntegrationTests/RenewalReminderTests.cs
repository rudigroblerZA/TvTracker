using Financials.API.Payments;
using Financials.API.Services;
using Financials.Data;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Microsoft.Extensions.Time.Testing;
using TvTracker.EventBus;
using TvTracker.IntegrationEvents;
using TvTracker.Persistence;
using TvTracker.Tests;

namespace Financials.IntegrationTests;

/// <summary>
/// The reminders the hourly pass sends (<see cref="SubscriptionLapse.RemindAsync"/>): twice before a yearly plan
/// renews, well ahead and then shortly before, and every six months on a monthly plan. What's asserted is what the
/// other services are told, and that a second pass tells them nothing new.
/// </summary>
public sealed class RenewalReminderTests(FinancialsDatabase database) : IClassFixture<FinancialsDatabase>
{
    private static readonly DateTimeOffset Start = new(2027, 3, 10, 9, 0, 0, TimeSpan.Zero);

    private readonly FakeTimeProvider time = new(Start);
    private readonly RecordingEventBus bus = new();
    private readonly string userId = $"user-{Guid.NewGuid():N}";

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task A_yearly_plan_is_announced_six_weeks_ahead_and_again_two_weeks_ahead_once_each()
    {
        var renews = Start.UtcDateTime.AddDays(40);
        await AddAsync(PlanPrices.Year, renews, created: renews.AddYears(-1), amount: 29.99m);

        await RemindAsync();
        await RemindAsync();

        var early = Assert.Single(Notices());
        Assert.Equal((BillingNotices.RenewsSoon, Plans.Plus, new DateTimeOffset(renews, TimeSpan.Zero), 29.99m, "USD"),
            (early.Kind, early.Plan, early.At!.Value, early.Amount!.Value, early.Currency));

        // Two weeks before, the second one; then nothing more for this renewal.
        time.Advance(TimeSpan.FromDays(27));
        await RemindAsync();
        await RemindAsync();

        Assert.Equal(2, Notices().Count);
        Assert.All(Notices(), n => Assert.Equal(BillingNotices.RenewsSoon, n.Kind));
    }

    [Fact]
    public async Task A_yearly_plan_first_seen_close_to_its_renewal_gets_the_one_reminder_not_two()
    {
        await AddAsync(PlanPrices.Year, Start.UtcDateTime.AddDays(5), created: Start.UtcDateTime.AddDays(-360));

        await RemindAsync();
        await RemindAsync();

        Assert.Single(Notices());
        await using var db = database.Context();
        var subscription = await db.Subscriptions.SingleAsync(s => s.UserId == userId, Ct);
        Assert.Equal((subscription.CurrentPeriodEndUtc, subscription.CurrentPeriodEndUtc), (subscription.RenewalRemindedForUtc!.Value, subscription.EarlyRenewalRemindedForUtc!.Value));
    }

    [Fact]
    public async Task A_monthly_plan_is_reminded_it_is_still_running_every_six_months()
    {
        var nextCharge = Start.UtcDateTime.AddDays(43);
        await AddAsync(PlanPrices.Month, Start.UtcDateTime.AddDays(12), created: Start.UtcDateTime.AddMonths(-5), amount: 4.99m);

        // Five months in: not yet.
        await RemindAsync();
        Assert.Empty(Notices());

        time.Advance(TimeSpan.FromDays(31));
        await RenewedUntilAsync(nextCharge);
        await RemindAsync();
        await RemindAsync();

        var still = Assert.Single(Notices());
        Assert.Equal((BillingNotices.StillSubscribed, Plans.Plus, new DateTimeOffset(nextCharge, TimeSpan.Zero), 4.99m),
            (still.Kind, still.Plan, still.At!.Value, still.Amount!.Value));

        // Not again until another six months have passed.
        time.Advance(TimeSpan.FromDays(150));
        await RenewedUntilAsync(time.GetUtcNow().UtcDateTime.AddDays(60));
        await RemindAsync();
        Assert.Single(Notices());
        time.Advance(TimeSpan.FromDays(40));
        await RemindAsync();
        Assert.Equal(2, Notices().Count);
    }

    [Fact]
    public async Task A_monthly_plan_whose_payment_is_overdue_is_reminded_only_once_it_has_renewed()
    {
        // The renewal failed two days ago; the plan runs on while the provider retries.
        await AddAsync(PlanPrices.Month, Start.UtcDateTime.AddDays(-2), created: Start.UtcDateTime.AddMonths(-7));

        await RemindAsync();
        Assert.Empty(Notices());

        var nextCharge = Start.UtcDateTime.AddDays(28);
        await RenewedUntilAsync(nextCharge);
        await RemindAsync();

        Assert.Equal(new DateTimeOffset(nextCharge, TimeSpan.Zero), Assert.Single(Notices()).At);
    }

    [Fact]
    public async Task A_cancelled_plan_gets_no_reminder_of_either_kind()
    {
        await AddAsync(PlanPrices.Month, Start.UtcDateTime.AddDays(12), created: Start.UtcDateTime.AddYears(-1), cancelled: true);

        await RemindAsync();

        Assert.Empty(Notices());
    }

    [Fact]
    public async Task With_the_reminders_turned_off_none_is_sent()
    {
        await AddAsync(PlanPrices.Month, Start.UtcDateTime.AddDays(12), created: Start.UtcDateTime.AddYears(-1));

        await RemindAsync(new PaymentOptions { RenewalReminderDays = 0, EarlyRenewalReminderDays = 0, ContinuingReminderMonths = 0 });

        Assert.Empty(Notices());
    }

    [Fact]
    public async Task With_the_yearly_reminder_turned_off_the_earlier_one_is_not_sent_either()
    {
        await AddAsync(PlanPrices.Year, Start.UtcDateTime.AddDays(30), created: Start.UtcDateTime.AddYears(-1));

        // Only the later reminder is set to 0: the early one keeps its default.
        await RemindAsync(new PaymentOptions { RenewalReminderDays = 0 });

        Assert.Empty(Notices());
    }

    private List<BillingNoticeIntegrationEvent> Notices() => bus.Of<BillingNoticeIntegrationEvent>().Where(n => n.UserId == userId).ToList();

    private async Task RenewedUntilAsync(DateTime periodEnd)
    {
        await using var db = database.Context();
        await db.Subscriptions.Where(s => s.UserId == userId).ExecuteUpdateAsync(s => s.SetProperty(x => x.CurrentPeriodEndUtc, periodEnd), Ct);
    }

    private async Task AddAsync(string interval, DateTime periodEnd, DateTime created, decimal amount = 4.99m, bool cancelled = false)
    {
        await using var db = database.Context();
        db.Subscriptions.Add(new Subscription
        {
            Id = Guid.NewGuid(),
            UserId = userId,
            Provider = "test",
            ProviderSubscriptionId = $"sub-{Guid.NewGuid():N}",
            Plan = Plans.Plus,
            Interval = interval,
            Amount = amount,
            Currency = "USD",
            Status = SubscriptionStatus.Active,
            CurrentPeriodEndUtc = periodEnd,
            CancelAtPeriodEnd = cancelled,
            CreatedAtUtc = created,
            UpdatedAtUtc = created,
        });
        await db.SaveChangesAsync(Ct);
    }

    /// <summary>
    /// One hourly pass, with a context and an outbox of its own as the job has.
    /// </summary>
    private async Task RemindAsync(PaymentOptions? options = null)
    {
        await using var services = new ServiceCollection()
            .AddScoped(_ => database.Context())
            .AddSingleton<TimeProvider>(time)
            .AddSingleton<IEventBus>(bus)
            .AddLogging()
            .AddScoped<IIntegrationEventOutbox, IntegrationEventOutbox<FinancialsContext>>()
            .BuildServiceProvider();
        using var job = new SubscriptionLapse(services.GetRequiredService<IServiceScopeFactory>(), time, Options.Create(options ?? new PaymentOptions()),
            NullLogger<SubscriptionLapse>.Instance);
        await job.RemindAsync(Ct);
    }
}
