using System.Net;
using System.Net.Http.Headers;
using System.Text.Json.Serialization;
using Microsoft.Extensions.Options;

namespace Catalog.SyncWorker.Tmdb;

/// <summary>
/// TMDB's API (<c>Tmdb</c>), asked for one thing: what its users rate a show. The token is the "API Read Access
/// Token" of a TMDB account's API settings; without one the whole feature is off.
/// </summary>
public sealed class TmdbOptions
{
    /// <summary>
    /// The API read access token (a bearer token). Empty turns TMDB off.
    /// </summary>
    public string? Token { get; set; }

    public string BaseUrl { get; set; } = "https://api.themoviedb.org/3/";

    /// <summary>
    /// How long an answer is kept before the show is asked about again.
    /// </summary>
    public int RefreshDays { get; set; } = 7;

    /// <summary>
    /// Requests a minute, at most: well under what TMDB allows.
    /// </summary>
    public int RequestsPerMinute { get; set; } = 120;
}

/// <summary>
/// TMDB refused the token (401 or 403): nothing will work until it's put right.
/// </summary>
public sealed class TmdbRefusedException(HttpStatusCode status) : Exception($"TMDB refused the API token ({(int)status}).");

/// <summary>
/// The one call this app makes of TMDB: a show by its IMDb id (<c>find/{id}?external_source=imdb_id</c>). The token
/// goes in the Authorization header.
/// </summary>
public sealed class TmdbClient(HttpClient http, IOptions<TmdbOptions> options)
{
    public const string HttpClientName = "tmdb";

    /// <summary>
    /// The show TMDB has under this IMDb id; null when it has none. An id TMDB has only as a film is not a show.
    /// </summary>
    public async Task<TmdbShow?> ShowByImdbAsync(string imdbId, CancellationToken ct)
    {
        using var request = new HttpRequestMessage(HttpMethod.Get, $"find/{Uri.EscapeDataString(imdbId)}?external_source=imdb_id");
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", options.Value.Token);
        using var response = await http.SendAsync(request, ct);
        if (response.StatusCode is HttpStatusCode.NotFound)
        {
            return null;
        }
        if (response.StatusCode is HttpStatusCode.Unauthorized or HttpStatusCode.Forbidden)
        {
            throw new TmdbRefusedException(response.StatusCode);
        }
        response.EnsureSuccessStatusCode();
        return (await response.Content.ReadFromJsonAsync<TmdbFound>(ct))?.TvResults?.FirstOrDefault();
    }
}

public sealed record TmdbFound([property: JsonPropertyName("tv_results")] List<TmdbShow>? TvResults);

/// <param name="VoteAverage">0 to 10; 0 when nobody has voted.</param>
public sealed record TmdbShow(
    [property: JsonPropertyName("id")] int Id,
    [property: JsonPropertyName("vote_average")] double VoteAverage,
    [property: JsonPropertyName("vote_count")] int VoteCount);
