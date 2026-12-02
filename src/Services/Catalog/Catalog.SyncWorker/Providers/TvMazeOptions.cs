namespace Catalog.SyncWorker.Providers;

public sealed class TvMazeOptions
{
    public string BaseUrl { get; set; } = "https://api.tvmaze.com/";

    /// <summary>
    /// Countries whose broadcast schedule for today supplies featured shows, alongside the streaming schedule.
    /// </summary>
    public List<string> FeaturedCountries { get; set; } = ["US", "GB"];

    /// <summary>
    /// How many of today's most popular airing shows to import each sync.
    /// </summary>
    public int FeaturedCount { get; set; } = 40;

    /// <summary>
    /// Show types left out of the featured list (TVmaze's "type" field).
    /// </summary>
    public List<string> ExcludedFeaturedTypes { get; set; } = ["News", "Talk Show", "Sports", "Award Show", "Panel Show"];

    /// <summary>
    /// Leaves shows that air at least this many days a week (soaps, daily game shows) out of the featured list.
    /// They can have thousands of episodes, and importing one publishes an event per episode. 0 keeps them.
    /// </summary>
    public int ExcludeFeaturedAiringDaysPerWeek { get; set; } = 4;

    /// <summary>
    /// Regions a streaming service with no country (available worldwide, e.g. Netflix) is listed under.
    /// TVmaze has no per-region availability, so this is approximate.
    /// </summary>
    public List<string> WatchRegions { get; set; } = ["US", "GB", "ZA"];

    public int MaxCastMembers { get; set; } = 20;
}
