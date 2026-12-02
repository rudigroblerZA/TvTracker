using Microsoft.EntityFrameworkCore;

namespace TvTracker.Persistence;

public enum EventState
{
    NotPublished = 0,
    Published = 1,
    PublishFailed = 2
}

/// <summary>
/// An outgoing event stored in the same transaction as the data change that raised it.
/// </summary>
public class IntegrationEventLogEntry
{
    public Guid EventId { get; set; }

    /// <summary>
    /// Assembly-qualified type name, used to deserialize the event for publishing.
    /// </summary>
    public required string EventTypeName { get; set; }

    public required string Content { get; set; }

    public DateTime CreatedAtUtc { get; set; }

    public EventState State { get; set; }

    public int TimesSent { get; set; }

    private static readonly System.Text.Json.JsonSerializerOptions JsonOptions = new(System.Text.Json.JsonSerializerDefaults.Web);

    /// <summary>
    /// The entry for an event, not yet published. <see cref="IntegrationEventOutbox{TContext}"/> adds these and publishes
    /// them after the save; a process with no event bus of its own (an API whose worker has the outbox) adds one to its
    /// context directly, in the same save as the change, and the worker's <see cref="OutboxPublisher"/> sends it within
    /// the minute.
    /// </summary>
    public static IntegrationEventLogEntry For(TvTracker.EventBus.IntegrationEvent @event, TimeProvider time)
    {
        var type = @event.GetType();
        return new IntegrationEventLogEntry
        {
            EventId = @event.Id,
            EventTypeName = type.AssemblyQualifiedName!,
            Content = System.Text.Json.JsonSerializer.Serialize(@event, type, JsonOptions),
            CreatedAtUtc = time.GetUtcNow().UtcDateTime,
            State = EventState.NotPublished
        };
    }
}

/// <summary>
/// Records that a handler has processed an incoming event, so redeliveries are ignored.
/// </summary>
public class ProcessedIntegrationEvent
{
    public Guid EventId { get; set; }

    public required string Handler { get; set; }

    public DateTime ProcessedAtUtc { get; set; }
}

/// <summary>
/// Implemented by each service's DbContext to get the outbox and inbox tables.
/// </summary>
public interface IIntegrationEventLogDbContext
{
    DbSet<IntegrationEventLogEntry> IntegrationEventLogs { get; }

    DbSet<ProcessedIntegrationEvent> ProcessedIntegrationEvents { get; }
}

public static class IntegrationEventLogModelBuilderExtensions
{
    /// <summary>
    /// Call from OnModelCreating to map the outbox and inbox tables, and the record of deleted members the inbox reads.
    /// </summary>
    public static ModelBuilder UseIntegrationEventLogs(this ModelBuilder modelBuilder)
    {
        modelBuilder.Entity<IntegrationEventLogEntry>(entity =>
        {
            entity.ToTable("integration_event_log");
            entity.HasKey(e => e.EventId);
            entity.Property(e => e.EventTypeName).HasMaxLength(512);
            entity.HasIndex(e => new { e.State, e.CreatedAtUtc });
        });

        modelBuilder.Entity<ProcessedIntegrationEvent>(entity =>
        {
            entity.ToTable("processed_integration_events");
            entity.HasKey(e => new { e.EventId, e.Handler });
            entity.Property(e => e.Handler).HasMaxLength(256);
        });

        modelBuilder.Entity<ErasedMember>(entity =>
        {
            entity.ToTable("erased_members");
            entity.HasKey(m => m.Key);
        });

        return modelBuilder;
    }
}
