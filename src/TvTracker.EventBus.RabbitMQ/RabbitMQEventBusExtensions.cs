using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using TvTracker.EventBus;
using TvTracker.EventBus.RabbitMQ;

namespace Microsoft.Extensions.Hosting;

public static class RabbitMQEventBusExtensions
{
    /// <summary>
    /// Registers the RabbitMQ event bus. The queue name defaults to the application name, so each service
    /// gets its own queue. Add subscriptions with <c>.AddSubscription&lt;TEvent, THandler&gt;()</c>.
    /// Tracing for the bus ("TvTracker.EventBus") is enabled in ServiceDefaults.
    /// </summary>
    /// <param name="mergedQueues">The queues of services that became part of another, each with the queue that took it
    /// over (<see cref="RabbitMQEventBusOptions.MergedQueues"/>). Asked of every caller, so that no service is without
    /// it: one that left it out would replay an old queue's dead letters to a queue nobody reads.</param>
    public static IEventBusBuilder AddRabbitMQEventBus(this IHostApplicationBuilder builder, string connectionName, IReadOnlyDictionary<string, string> mergedQueues)
    {
        builder.Services.Configure<RabbitMQEventBusOptions>(options =>
        {
            options.ConnectionName = connectionName;
            options.MergedQueues = mergedQueues;
            if (string.IsNullOrWhiteSpace(options.SubscriptionClientName))
            {
                options.SubscriptionClientName = builder.Environment.ApplicationName;
            }
        });

        builder.Services.TryAddSingleton<RabbitMQEventBus>();
        builder.Services.TryAddSingleton<IEventBus>(sp => sp.GetRequiredService<RabbitMQEventBus>());
        builder.Services.TryAddSingleton<IDeadLetters>(sp => sp.GetRequiredService<RabbitMQEventBus>());
        builder.Services.AddHostedService(sp => sp.GetRequiredService<RabbitMQEventBus>());

        builder.Services.AddHealthChecks()
            .AddCheck<RabbitMQEventBusHealthCheck>("eventbus");

        return new EventBusBuilder(builder.Services);
    }
}
