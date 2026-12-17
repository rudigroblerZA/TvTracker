namespace TvTracker.IntegrationEvents;

// Shared by Identity (which owns each user's plan), the services that enforce a plan's limits (Tracking, Analytics) and
// the UI (which links this file), so a limit is defined once and every side says the same.

/// <summary>
/// What a user pays for. Identity owns the plan and sends each user's effective plan (their own, or the family plan they
/// belong to) as <see cref="UserPlanChangedIntegrationEvent"/> and in the daily profile snapshot; a service that
/// enforces a limit keeps a copy.
/// </summary>
public static class Plans
{
    public const string Free = "free";
    public const string Plus = "plus";

    /// <summary>
    /// Pro's features for the owner and up to <see cref="FamilyMembers"/> people they invite, on one subscription:
    /// the same features as Pro, for more people.
    /// </summary>
    public const string Family = "family";

    public static readonly IReadOnlyList<string> All = [Free, Plus, Family];

    /// <summary>
    /// People a family plan's owner can invite, besides themselves.
    /// </summary>
    public const int FamilyMembers = 5;

    // No list limit on Free: a cap on lists is a cap on tracking, which stays free (Plus sells insight). MaxLists stays,
    // as ShareLists does, so a plan can get a limit back by changing one value.
    private static readonly PlanLimits FreeLimits = new(MaxLists: null, ShareLists: true, TrackServices: false);
    private static readonly PlanLimits PlusLimits = new(MaxLists: null, ShareLists: true, TrackServices: true);

    /// <summary>
    /// The plan's limits; an unknown plan (or none yet) is free. Family has Plus's.
    /// </summary>
    public static PlanLimits Limits(string? plan) => plan is Plus or Family ? PlusLimits : FreeLimits;

    /// <summary>
    /// "Free", "Pro" or "Family", as the UI and error messages name the plan. The paid plan's key stays "plus"
    /// (<see cref="Plus"/>): stored plans, events and the payment provider's records carry it.
    /// </summary>
    /// <summary>
    /// What a plan starts from, before the insights its flags add: Free's own basics, and for a paid plan the plan
    /// below it. The plan page and the landing page say it in these words.
    /// </summary>
    public static string Includes(string? plan) => plan switch
    {
        Plus => $"Everything in {Name(Free)}",
        Family => $"Everything in {Name(Plus)}",
        _ => FreeIncludes
    };

    /// <summary>
    /// What a free account has.
    /// </summary>
    public const string FreeIncludes = "Tracking, ratings, lists and the basic insights";

    public static string Name(string? plan) => plan switch
    {
        Plus => "Pro",
        Family => "Family",
        _ => "Free"
    };
}

/// <summary>
/// What the app stores sell: one subscription for each paid plan and interval, under the same id in every store, so the
/// phone app asks its store for these and Financials reads a purchase back to its plan. A product by another id isn't
/// one of the app's.
/// </summary>
public static class StoreProducts
{
    public const string GooglePlay = "googleplay";
    public const string AppStore = "appstore";
    public const string MicrosoftStore = "microsoftstore";

    public static readonly string[] Stores = [GooglePlay, AppStore, MicrosoftStore];

    /// <summary>
    /// A store as a sentence names it: "in Google Play", "in the App Store".
    /// </summary>
    public static string StoreName(string? store) => store switch
    {
        GooglePlay => "Google Play",
        AppStore => "the App Store",
        MicrosoftStore => "the Microsoft Store",
        _ => "the store"
    };

    public const string Month = "month";
    public const string Year = "year";

    /// <summary>
    /// Every product, as <c>plus_month</c>, <c>plus_year</c>, <c>family_month</c>, <c>family_year</c>.
    /// </summary>
    public static readonly string[] All = [Id(Plans.Plus, Month), Id(Plans.Plus, Year), Id(Plans.Family, Month), Id(Plans.Family, Year)];

    public static string Id(string plan, string interval) => $"{plan}_{interval}";

    /// <summary>
    /// The plan and interval a product is for; null for one that isn't the app's.
    /// </summary>
    public static (string Plan, string Interval)? Parse(string? productId) =>
        productId is not null && Array.IndexOf(All, productId) >= 0 && productId.Split('_') is [var plan, var interval] ? (plan, interval) : null;

    /// <summary>
    /// What a purchase carries to say whose it is without naming them to the store: a hash of the member's id. The app
    /// gives it when it starts a purchase, and Financials refuses a purchase that carries another account's.
    /// </summary>
    public static string AccountTag(string userId) =>
        Convert.ToHexStringLower(System.Security.Cryptography.SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(userId)));
}

/// <param name="MaxLists">How many custom lists the user may have; null for no plan limit (the service's own cap still applies).</param>
/// <param name="ShareLists">
/// Whether they may share a list, on their profile or by link. Every plan may now (sharing brings people in); the
/// limit stays so a plan can take it away again without new plumbing.
/// </param>
/// <param name="TrackServices">Whether they may keep the services they pay for, and see what each costs per hour watched.</param>
public record PlanLimits(int? MaxLists, bool ShareLists, bool TrackServices = false);
