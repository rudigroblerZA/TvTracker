using System.Security.Cryptography;
using System.Text;

namespace Catalog.SyncWorker;

/// <summary>
/// What the Research service left in the catalog when it was removed: the values it saved on shows as overrides, which
/// nothing can take back now that it is gone. A moderator's correction has a random id from Ratings.API; Research's was
/// made from the show and the field, which is how its own are told apart.
/// </summary>
public static class RetiredResearch
{
    /// <summary>
    /// The id Research gave its override of one field of a show.
    /// </summary>
    public static Guid OverrideId(Guid showId, string field)
    {
        var bytes = SHA256.HashData(Encoding.UTF8.GetBytes($"research:{showId}:{field}"))[..16];
        bytes[7] = (byte)((bytes[7] & 0x0F) | 0x80);
        bytes[8] = (byte)((bytes[8] & 0x3F) | 0x80);
        return new Guid(bytes, bigEndian: true);
    }
}

/// <summary>
/// Once, when the worker starts: removes Research's overrides. A catalog that has none (every one after the first
/// start) costs one small query.
/// </summary>
public sealed partial class RetiredResearchCleanup(IServiceScopeFactory scopeFactory, ILogger<RetiredResearchCleanup> logger) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        try
        {
            await using var scope = scopeFactory.CreateAsyncScope();
            var removed = await scope.ServiceProvider.GetRequiredService<CatalogSynchronizer>().RemoveRetiredResearchOverridesAsync(stoppingToken);
            if (removed > 0)
            {
                Removed(logger, removed);
            }
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            Failed(logger, ex);
        }
    }

    [LoggerMessage(Level = LogLevel.Information, Message = "Removed {Count} overrides the retired Research service left on shows; their next refresh brings the provider's values back")]
    private static partial void Removed(ILogger logger, int count);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Couldn't remove the retired Research service's overrides; the next start tries again")]
    private static partial void Failed(ILogger logger, Exception exception);
}
