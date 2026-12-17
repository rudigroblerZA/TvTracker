namespace TvTracker.UI.Models;

/// <param name="Provider">The provider selling plans now; null while they can't be bought.</param>
public record PlanPrices(string Currency, decimal PlusMonth, decimal PlusYear, decimal FamilyMonth, decimal FamilyYear, string? Provider,
    IReadOnlyList<string>? Stores = null, string? StoreAccount = null)
{
    public decimal For(string plan, string interval) => (plan, interval) switch
    {
        ("plus", "year") => PlusYear,
        ("plus", _) => PlusMonth,
        ("family", "year") => FamilyYear,
        _ => FamilyMonth
    };
}
