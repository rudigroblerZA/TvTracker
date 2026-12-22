using System.Collections.Concurrent;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using TvTracker.EventBus;
using TvTracker.EventBus.RabbitMQ;

namespace EventBus.IntegrationTests;

public sealed record ShowAired(string Title) : IntegrationEvent;

public sealed record ShowCancelled(string Title) : IntegrationEvent;

/// <summary>
/// What a stand-in service's handlers were given, and how they are to answer.
/// </summary>
public sealed class Heard
{
    private readonly ConcurrentQueue<IntegrationEvent> events = new();

    /// <summary>
    /// Run for each delivery, after it is recorded; throwing fails the handler.
    /// </summary>
    public Action<IntegrationEvent>? OnDelivery { get; set; }

    public IReadOnlyList<IntegrationEvent> Events => [.. events];

    public void Deliver(IntegrationEvent e)
    {
        events.Enqueue(e);
        OnDelivery?.Invoke(e);
    }
}

public sealed class ShowAiredHandler(Heard heard) : IIntegrationEventHandler<ShowAired>
{
    public Task HandleAsync(ShowAired e, CancellationToken ct = default)
    {
        heard.Deliver(e);
        return Task.CompletedTask;
    }
}

public sealed class ShowCancelledHandler(Heard heard) : IIntegrationEventHandler<ShowCancelled>
{
    public Task HandleAsync(ShowCancelled e, CancellationToken ct = default)
    {
        heard.Deliver(e);
        return Task.CompletedTask;
    }
}

/// <summary>
/// A service as far as the bus is concerned: a queue of its own name, its subscriptions and its connection, registered
/// and started as a real one is.
/// </summary>
public sealed class StandInService : IAsyncDisposable
{
    public static readonly TimeSpan[] RetryDelays = [TimeSpan.FromMilliseconds(150), TimeSpan.FromMilliseconds(300)];

    private readonly IHost host;

    private StandInService(IHost host) => this.host = host;

    public Heard Heard => host.Services.GetRequiredService<Heard>();

    public RabbitMQEventBus Bus => host.Services.GetRequiredService<RabbitMQEventBus>();

    public static async Task<StandInService> StartAsync(string connectionString, string name, Action<IEventBusBuilder>? subscribe = null, string[]? takesOver = null,
        Dictionary<string, string>? merged = null)
    {
        var builder = Host.CreateApplicationBuilder();
        builder.Configuration["ConnectionStrings:eventbus"] = connectionString;
        builder.Services.AddSingleton<Heard>();
        builder.Services.Configure<RabbitMQEventBusOptions>(options =>
        {
            options.SubscriptionClientName = name;
            options.RetryDelays = RetryDelays;
            // The services that became part of this one, and those that became part of another.
            options.MergedQueues = (takesOver ?? []).ToDictionary(q => q, _ => name);
            foreach (var (old, into) in merged ?? [])
            {
                options.MergedQueues[old] = into;
            }
        });
        var bus = builder.AddRabbitMQEventBus("eventbus");
        subscribe?.Invoke(bus);

        var service = new StandInService(builder.Build());
        await service.host.StartAsync(Ct);
        await Wait.UntilAsync(() => service.Bus.IsReady, $"{name} to be consuming");
        return service;
    }

    public async Task StopAsync()
    {
        await host.StopAsync(Ct);
    }

    public async ValueTask DisposeAsync()
    {
        await host.StopAsync(CancellationToken.None);
        host.Dispose();
    }
}

public static class Wait
{
    /// <summary>
    /// Waits for something the broker does in its own time; fails the test, saying what for, if it doesn't come.
    /// </summary>
    public static async Task UntilAsync(Func<bool> condition, string what)
    {
        var deadline = DateTime.UtcNow + TimeSpan.FromSeconds(20);
        while (!condition())
        {
            Assert.True(DateTime.UtcNow < deadline, $"Gave up waiting for {what}.");
            await Task.Delay(25, Ct);
        }
    }

    public static async Task UntilAsync(Func<Task<bool>> condition, string what)
    {
        var deadline = DateTime.UtcNow + TimeSpan.FromSeconds(20);
        while (!await condition())
        {
            Assert.True(DateTime.UtcNow < deadline, $"Gave up waiting for {what}.");
            await Task.Delay(25, Ct);
        }
    }

    /// <summary>
    /// Long enough for anything still on its way (a retry, a second copy) to have arrived.
    /// </summary>
    public static Task ForStragglersAsync() => Task.Delay(TimeSpan.FromSeconds(1), Ct);
}
