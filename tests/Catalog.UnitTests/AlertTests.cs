using System.Diagnostics.Metrics;
using Catalog.API.Alerts;
using Catalog.SyncWorker.Alerts;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using TvTracker;
using TvTracker.Persistence;

namespace Catalog.UnitTests;

/// <summary>
/// The alerts' rules, and the monitor's: an alert is said once when it starts and once
/// when it stops, and a check that can't look leaves the alert as it was.
/// </summary>
public class AlertTests
{
    private static readonly DateTime Now = new(2026, 11, 8, 12, 0, 0, DateTimeKind.Utc);

    [Fact]
    public void An_outbox_fires_once_its_oldest_unpublished_event_is_five_minutes_old()
    {
        Assert.False(OutboxBacklog.Evaluate(0, null, Now).Firing);
        Assert.False(OutboxBacklog.Evaluate(40, Now.AddMinutes(-4), Now).Firing);
        var stuck = OutboxBacklog.Evaluate(3, Now.AddMinutes(-12), Now);
        Assert.True(stuck.Firing);
        Assert.Equal("3 events unpublished, the oldest 12 min old", stuck.Detail);
    }

    [Fact]
    public void One_dead_letter_is_enough()
    {
        Assert.False(DeadLettersAlert.Evaluate(0).Firing);
        Assert.True(DeadLettersAlert.Evaluate(1).Firing);
    }

    [Fact]
    public void TVmaze_errors_fire_at_a_tenth_of_twenty_or_more_calls()
    {
        Assert.False(TvMazeErrorsAlert.Evaluate(calls: 10, errors: 10).Firing);
        Assert.False(TvMazeErrorsAlert.Evaluate(calls: 200, errors: 19).Firing);
        Assert.True(TvMazeErrorsAlert.Evaluate(calls: 200, errors: 20).Firing);
        Assert.True(TvMazeErrorsAlert.Evaluate(calls: 20, errors: 20).Firing);
    }

    [Fact]
    public async Task The_monitor_keeps_the_last_state_when_a_check_throws_and_resolves_when_it_clears()
    {
        var check = new ScriptedCheck();
        var monitor = Monitor(check);

        check.Next = new AlertState(true, "stuck");
        await monitor.CheckAllAsync(CancellationToken.None);
        Assert.Equal("stuck", monitor.Firing["scripted"]);

        check.Next = null;
        await monitor.CheckAllAsync(CancellationToken.None);
        Assert.True(monitor.Firing.ContainsKey("scripted"));

        check.Next = new AlertState(false, "clear");
        await monitor.CheckAllAsync(CancellationToken.None);
        Assert.Empty(monitor.Firing);
    }

    [Fact]
    public async Task The_monitor_logs_transitions_and_failures_with_structured_details()
    {
        var check = new ScriptedCheck();
        var logger = new RecordingLogger();
        var monitor = Monitor(check, logger);

        check.Next = new AlertState(true, "stuck");
        await monitor.CheckAllAsync(CancellationToken.None);
        await monitor.CheckAllAsync(CancellationToken.None);
        check.Next = null;
        await monitor.CheckAllAsync(CancellationToken.None);
        check.Next = new AlertState(false, "clear");
        await monitor.CheckAllAsync(CancellationToken.None);

        Assert.Equal(3, logger.Entries.Count);
        Assert.Equal(3, logger.Entries.Select(entry => entry.EventId.Id).Distinct().Count());
        Assert.Equal(LogLevel.Error, logger.Entries[0].Level);
        Assert.Equal("Alert scripted firing: stuck", logger.Entries[0].Message);
        Assert.Equal("scripted", logger.Entries[0].Values["Alert"]);
        Assert.Equal("stuck", logger.Entries[0].Values["Detail"]);
        Assert.Equal("Alert {Alert} firing: {Detail}", logger.Entries[0].Values["{OriginalFormat}"]);
        Assert.Equal(LogLevel.Warning, logger.Entries[1].Level);
        Assert.IsType<InvalidOperationException>(logger.Entries[1].Exception);
        Assert.Equal("scripted", logger.Entries[1].Values["Alert"]);
        Assert.Equal(LogLevel.Information, logger.Entries[2].Level);
        Assert.Equal("Alert scripted resolved: clear", logger.Entries[2].Message);
    }

    [Fact]
    public async Task The_monitor_lists_every_alert_with_what_it_last_found_firing_or_not()
    {
        var check = new ScriptedCheck();
        var monitor = Monitor(check);
        Assert.Equal([KeyValuePair.Create("scripted", (AlertState?)null)], monitor.States);

        check.Next = new AlertState(false, "Every event is published");
        await monitor.CheckAllAsync(CancellationToken.None);

        Assert.Equal([KeyValuePair.Create("scripted", (AlertState?)new AlertState(false, "Every event is published"))], monitor.States);
    }

    private static AlertMonitor Monitor(IAlertCheck check, ILogger<AlertMonitor>? logger = null)
    {
        var services = new ServiceCollection().AddMetrics().BuildServiceProvider();
        return new AlertMonitor([check], services.GetRequiredService<IMeterFactory>(), new ConfigurationBuilder().Build(),
            TimeProvider.System, logger ?? NullLogger<AlertMonitor>.Instance);
    }

    private sealed class RecordingLogger : ILogger<AlertMonitor>
    {
        public List<(LogLevel Level, EventId EventId, string Message, Exception? Exception, Dictionary<string, object?> Values)> Entries { get; } = [];

        public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;

        public bool IsEnabled(LogLevel logLevel) => true;

        public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception,
            Func<TState, Exception?, string> formatter)
        {
            var values = ((IEnumerable<KeyValuePair<string, object?>>)state!).ToDictionary(pair => pair.Key, pair => pair.Value);
            Entries.Add((logLevel, eventId, formatter(state, exception), exception, values));
        }
    }

    /// <summary>
    /// Returns <see cref="Next"/>, or throws when it's null, as a check whose database is down does.
    /// </summary>
    private sealed class ScriptedCheck : IAlertCheck
    {
        public AlertState? Next { get; set; }
        public string Name => "scripted";

        public Task<AlertState> CheckAsync(CancellationToken ct) =>
            Next is { } state ? Task.FromResult(state) : throw new InvalidOperationException("can't look");
    }
}
