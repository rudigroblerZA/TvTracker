using System.Globalization;
using System.Net;
using System.Text.Json.Serialization;
using System.Text.RegularExpressions;
using Catalog.Data;
using Microsoft.Extensions.Options;
using TvTracker.IntegrationEvents;

namespace Catalog.SyncWorker.Providers;

public sealed partial class TvMazeCatalogProvider
{
    private ProviderShow Map(TvMazeShow s)
    {
        var embedded = s.Embedded ?? new TvMazeEmbedded();

        var episodes = embedded.Episodes
            .Where(e => e.Season is not null && e.Number is not null)
            .Select(e => new ProviderEpisode(
                ExternalId: e.Id.ToString(CultureInfo.InvariantCulture),
                SeasonNumber: e.Season!.Value,
                EpisodeNumber: e.Number!.Value,
                Title: Truncate(string.IsNullOrWhiteSpace(e.Name) ? $"Episode {e.Number}" : e.Name, 256),
                Overview: StripHtml(e.Summary),
                AirsAtUtc: e.Airstamp?.ToUniversalTime(),
                RuntimeMinutes: e.Runtime,
                Rating: e.Rating?.Average))
            .ToList();

        var seasons = embedded.Seasons
            .Select(season => new ProviderSeason(
                season.Number,
                Truncate(string.IsNullOrWhiteSpace(season.Name) ? $"Season {season.Number}" : season.Name, 256),
                StripHtml(season.Summary),
                // Seasons only have a premiere date; the first episode's airstamp has the time as well.
                episodes.Where(e => e.SeasonNumber == season.Number && e.AirsAtUtc is not null).Min(e => e.AirsAtUtc)
                    ?? (season.PremiereDate is { } date ? new DateTimeOffset(date.ToDateTime(TimeOnly.MinValue), TimeSpan.Zero) : null)))
            .ToList();

        // The same actor can play several characters; the catalog keys cast by person name.
        var cast = embedded.Cast
            .Where(c => !string.IsNullOrWhiteSpace(c.Person?.Name))
            .GroupBy(c => c.Person!.Name!)
            .Take(_options.MaxCastMembers)
            .Select(g => new ProviderCastMember(
                Truncate(g.Key, 256),
                Truncate(string.Join(" / ", g.Select(c => c.Character?.Name).OfType<string>().Distinct()), 256) is { Length: > 0 } character ? character : null,
                g.First().Person!.Image?.Medium,
                g.Select(c => c.Character?.Id).OfType<int>().Distinct().Select(id => id.ToString(CultureInfo.InvariantCulture)).ToList(),
                g.First().Person is { Id: { } personId } p
                    ? new ProviderPerson(personId.ToString(CultureInfo.InvariantCulture), p.Birthday, p.Deathday, p.Gender, p.Country?.Name)
                    : null))
            .ToList();

        string? Image(string type) => embedded.Images
            .Where(i => i.Type == type)
            .OrderByDescending(i => i.Main)
            .Select(i => i.Resolutions?.Original?.Url)
            .FirstOrDefault(url => url is not null);
        var backdrop = Image("background");

        return new ProviderShow(
            ExternalId: s.Id.ToString(CultureInfo.InvariantCulture),
            Title: Truncate(s.Name ?? $"Show {s.Id}", 256),
            Overview: StripHtml(s.Summary),
            PosterUrl: s.Image?.Original ?? s.Image?.Medium,
            BackdropUrl: backdrop,
            FirstAirDate: s.Premiered,
            Status: MapStatus(s),
            Network: s.Network?.Name ?? s.WebChannel?.Name,
            Genres: s.Genres,
            // TVmaze has no keywords; its show type ("Scripted", "Animation", "Reality", ...) and language are the closest signal.
            Keywords: new[] { s.Type, s.Language }.OfType<string>().Select(k => k.ToLowerInvariant()).ToList(),
            Popularity: s.Weight,
            Seasons: seasons,
            Episodes: episodes,
            Cast: cast,
            WatchOptions: WatchOptions(s),
            SimilarExternalIds: [],
            Rating: s.Rating?.Average,
            CastMissing: embedded.CastMissing,
            ImagesMissing: embedded.ImagesMissing,
            ImdbId: s.Externals?.Imdb is { Length: > 2 and <= 16 } imdb && imdb.StartsWith("tt", StringComparison.Ordinal) ? imdb : null,
            BannerUrl: Image("banner"));
    }

    /// <summary>
    /// TVmaze statuses are Running, Ended, To Be Determined and In Development. It doesn't distinguish
    /// cancelled from ended, or say when a show is renewed, so those catalog statuses are never used.
    /// </summary>
    private ShowStatus MapStatus(TvMazeShow s) => s.Status switch
    {
        "Ended" => ShowStatus.Ended,
        "In Development" => ShowStatus.Upcoming,
        _ when s.Premiered is null || s.Premiered > DateOnly.FromDateTime(time.GetUtcNow().UtcDateTime) => ShowStatus.Upcoming,
        // Running, or To Be Determined (between seasons with no decision yet).
        _ => ShowStatus.Airing
    };

    /// <summary>
    /// Only streaming services count as "where to watch"; a broadcast network is shown as the show's network. The link
    /// is the show's own page on the service when its official site is one (see <see cref="StreamingServices"/>), else
    /// the service's site; never a site that isn't the service's. A network show whose official site is a known
    /// service's show page (House of the Dragon on hbomax.com) is listed under that service; a network's own site or
    /// channel page isn't a show page, so it adds nothing.
    /// </summary>
    private List<ProviderWatchOption> WatchOptions(TvMazeShow s)
    {
        var site = s.OfficialSite;
        string name;
        string? url;
        TvMazeCountry? country;
        if (s.WebChannel?.Name is { } channel)
        {
            var home = s.WebChannel.OfficialSite;
            // Without the channel's own site, the page's service must be the channel by name ("Max" and "HBO Max").
            var titlePage = StreamingServices.IsTitlePage(site)
                && (home is null ? SameName(channel, StreamingServices.For(site)!.Name) : StreamingServices.SameService(site, home));
            (name, url, country) = (channel, titlePage ? site : home, s.WebChannel.Country);
        }
        else if (StreamingServices.For(site) is { } service && StreamingServices.IsTitlePage(site))
        {
            (name, url, country) = (service.Name, site, s.Network?.Country);
        }
        else
        {
            return [];
        }

        // Distinct: configuration binding appends to the default list rather than replacing it.
        var regions = country?.Code is { Length: 2 } code ? [code.ToUpperInvariant()] : _options.WatchRegions;
        return regions
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .Select(region => new ProviderWatchOption(region, Truncate(name, 128), WatchProviderType.Stream, url))
            .ToList();
    }

    /// <summary>
    /// Whether one name contains the other, ignoring case and punctuation ("Max" and "HBO Max", "Apple TV+").
    /// </summary>
    private static bool SameName(string a, string b)
    {
        static string Letters(string name) => new(name.Where(char.IsLetterOrDigit).Select(char.ToLowerInvariant).ToArray());
        var (x, y) = (Letters(a), Letters(b));
        return x.Length > 0 && y.Length > 0 && (x.Contains(y) || y.Contains(x));
    }

    /// <summary>
    /// Creators and developers first, then executive producers, one entry per person.
    /// </summary>
    private static List<ProviderCreative> Creatives(List<TvMazeCrewCredit> crew) => crew
        .Where(c => c.Person?.Name is not null && c.Type is not null && CreativeRoles.Contains(c.Type))
        .GroupBy(c => c.Person!.Id?.ToString(CultureInfo.InvariantCulture) ?? c.Person.Name!)
        .Select(g => new ProviderCreative(
            Truncate(g.First().Person!.Name!, 256),
            g.First().Person!.Image?.Medium,
            g.Select(c => c.Type!).Distinct().OrderBy(t => Array.IndexOf(CreativeRoles, t)).ToList(),
            g.First().Person is { Id: { } personId } p
                ? new ProviderPerson(personId.ToString(CultureInfo.InvariantCulture), p.Birthday, p.Deathday, p.Gender, p.Country?.Name)
                : null))
        .OrderBy(c => c.Roles.Contains("Executive Producer") && c.Roles.Count == 1)
        .ToList();

    internal static string? StripHtml(string? html)
    {
        if (string.IsNullOrWhiteSpace(html))
        {
            return null;
        }

        // Some summaries are escaped twice ("&amp;amp;"), so decode until nothing changes.
        var text = HtmlTag().Replace(html, " ");
        for (var i = 0; i < 3 && WebUtility.HtmlDecode(text) is var decoded && decoded != text; i++)
        {
            text = decoded;
        }
        text = Whitespace().Replace(text, " ").Trim();
        return text.Length == 0 ? null : text;
    }

    private static string Truncate(string value, int maxLength) => value.Length <= maxLength ? value : value[..maxLength];

    [GeneratedRegex("<[^>]+>")]
    private static partial Regex HtmlTag();

    [GeneratedRegex(@"\s+")]
    private static partial Regex Whitespace();
}
