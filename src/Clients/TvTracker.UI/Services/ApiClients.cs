namespace TvTracker.UI.Services;

/// <summary>
/// Names of the HttpClients the shared UI uses. Each host registers them with its own base address:
/// the web app points straight at each service (Aspire service discovery),
/// the mobile app points at the Mobile BFF with a path prefix per service.
/// Base addresses end with "/" and calls use relative paths such as "api/v1/status".
/// </summary>
public static class ApiClients
{
    public const string Identity = "identity";
    public const string Catalog = "catalog";
    public const string Tracking = "tracking";
    public const string Ratings = "ratings";
    public const string Recommendations = "recommendations";
    public const string Notifications = "notifications";
    public const string Analytics = "analytics";
    public const string Social = "social";
    public const string Research = "research";
    public const string Financials = "financials";

    public static readonly IReadOnlyList<string> All =
        [Identity, Catalog, Tracking, Ratings, Recommendations, Notifications, Analytics, Social, Research, Financials];
}
