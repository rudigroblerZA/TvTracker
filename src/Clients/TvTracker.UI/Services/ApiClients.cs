namespace TvTracker.UI.Services;

/// <summary>
/// Names of the HttpClients the shared UI uses. Each host registers them with its own base address:
/// the web app points straight at each client's service (<see cref="ServiceOf"/>, by Aspire service discovery),
/// the mobile app points at the Mobile BFF with a path prefix per client.
/// Base addresses end with "/" and calls use relative paths such as "api/v1/status".
/// Tracking and Ratings are Catalog.API's since those services became part of it, and Notifications is Social.API's;
/// they keep their names here, which a phone's saved answers and queued changes go by.
/// </summary>
public static class ApiClients
{
    public const string Identity = "identity";
    public const string Catalog = "catalog";
    public const string Tracking = "tracking";
    public const string Ratings = "ratings";
    public const string Notifications = "notifications";
    public const string Analytics = "analytics";
    public const string Social = "social";
    public const string Financials = "financials";

    public static readonly IReadOnlyList<string> All =
        [Identity, Catalog, Tracking, Ratings, Notifications, Analytics, Social, Financials];

    /// <summary>
    /// The service that answers the client named <paramref name="name"/>: its own, unless that became part of another.
    /// </summary>
    public static string ServiceOf(string name) => name switch
    {
        Tracking or Ratings => Catalog,
        Notifications => Social,
        _ => name
    };

    /// <summary>
    /// The client to send a change through that was queued, while offline, under <paramref name="name"/>: its own,
    /// unless the service it named has since been merged into another (Recommendations, now part of Analytics).
    /// </summary>
    public static string For(string name) => name == "recommendations" ? Analytics : name;
}
