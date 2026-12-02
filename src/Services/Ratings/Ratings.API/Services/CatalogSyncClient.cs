using System.Net;

namespace Ratings.API.Services;

public enum OverrideOutcome { Applied, NotInCatalog, Invalid, Unavailable }

/// <summary>
/// The catalog sync worker's overrides API, which applies accepted corrections to the catalog.
/// </summary>
public sealed partial class CatalogSyncClient(HttpClient http, ILogger<CatalogSyncClient> logger)
{
    public async Task<(OverrideOutcome Outcome, string? Detail)> ApplyAsync(Guid id, Guid showId, Guid? episodeId, string field, string value,
        CancellationToken ct)
    {
        try
        {
            using var response = await http.PostAsJsonAsync("api/v1/overrides", new { id, showId, episodeId, field, value }, ct);
            return response.StatusCode switch
            {
                _ when response.IsSuccessStatusCode => (OverrideOutcome.Applied, null),
                HttpStatusCode.NotFound => (OverrideOutcome.NotInCatalog, null),
                HttpStatusCode.BadRequest => (OverrideOutcome.Invalid, await response.Content.ReadAsStringAsync(ct)),
                _ => (OverrideOutcome.Unavailable, $"{(int)response.StatusCode}")
            };
        }
        catch (HttpRequestException ex)
        {
            ApplyCorrectionFailed(logger, ex, id);
            return (OverrideOutcome.Unavailable, null);
        }
    }

    /// <summary>
    /// True when the override is gone (or never existed).
    /// </summary>
    public async Task<bool> RemoveAsync(Guid id, CancellationToken ct)
    {
        try
        {
            using var response = await http.DeleteAsync($"api/v1/overrides/{id}", ct);
            return response.IsSuccessStatusCode || response.StatusCode == HttpStatusCode.NotFound;
        }
        catch (HttpRequestException ex)
        {
            RevertCorrectionFailed(logger, ex, id);
            return false;
        }
    }

    [LoggerMessage(Level = LogLevel.Warning, Message = "Couldn't reach the catalog sync worker to apply correction {Id}")]
    private static partial void ApplyCorrectionFailed(ILogger logger, Exception exception, Guid id);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Couldn't reach the catalog sync worker to revert correction {Id}")]
    private static partial void RevertCorrectionFailed(ILogger logger, Exception exception, Guid id);
}
