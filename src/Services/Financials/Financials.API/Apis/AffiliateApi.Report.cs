using System.Security.Claims;
using Financials.API.Services;
using Financials.Data;
using Microsoft.AspNetCore.Http.HttpResults;
using Microsoft.EntityFrameworkCore;
using TvTracker;

namespace Financials.API.Apis;

// What the links earned: the admins' report, and commission by month for the financial statement.
public static partial class AffiliateApi
{
    private const int MaxReportDays = 365;

    /// <summary>
    /// Commission since <paramref name="start"/> by month and currency, counted in the month the network reported the sale; off
    /// when affiliate links are. For the financial statement, whose endpoint is the one that checks for an admin: this
    /// doesn't.
    /// </summary>
    internal static async Task<AffiliateIncome> MonthlyAsync(ClaimsPrincipal user, FinancialsContext db, CachedFlags flags, DateTime start,
        CancellationToken ct)
    {
        if (!await flags.IsEnabledAsync(FeatureFlags.Affiliates, FeatureFlags.ContextFor(user), ct))
        {
            return AffiliateIncome.Off;
        }

        var sales = await db.AffiliateConversions.AsNoTracking().Where(c => c.ReceivedAtUtc >= start)
            .Select(c => new { c.ReceivedAtUtc, c.Currency, c.Amount })
            .ToListAsync(ct);
        return AffiliateIncome.On(sales
            .GroupBy(c => (Month: new DateOnly(c.ReceivedAtUtc.Year, c.ReceivedAtUtc.Month, 1), Currency: c.Currency.ToUpperInvariant()))
            .Select(g => new CommissionMonth(g.Key.Month, g.Key.Currency, g.Sum(c => c.Amount)))
            .OrderByDescending(m => m.Month).ThenBy(m => m.Currency, StringComparer.Ordinal)
            .ToList());
    }

    private static async Task<Ok<AffiliateReportDto>> ReportAsync(FinancialsContext db, AffiliatePrograms programs, TimeProvider time,
        int days = 30, CancellationToken ct = default)
    {
        var to = DateOnly.FromDateTime(time.GetUtcNow().UtcDateTime);
        var from = to.AddDays(-(Math.Clamp(days, 1, MaxReportDays) - 1));
        var start = from.ToDateTime(TimeOnly.MinValue, DateTimeKind.Utc);

        var clicks = await db.OutboundClicks.AsNoTracking()
                .Where(c => c.ClickedAtUtc >= start)
                .GroupBy(c => new { c.ClickedAtUtc.Date, c.ShowId, c.Service, c.Program, c.Surface, c.Plan })
                .Select(g => new { g.Key.Date, g.Key.ShowId, g.Key.Service, g.Key.Program, g.Key.Surface, g.Key.Plan, Count = g.Count(), Title = g.Max(c => c.ShowTitle) })
            .ToListAsync(ct);
        var titles = clicks.GroupBy(g => g.ShowId).ToDictionary(g => g.Key, g => g.Max(c => c.Title)!);
        var groups = clicks.Select(g => new ClickGroup(DateOnly.FromDateTime(g.Date), g.ShowId, g.Service, g.Program, g.Surface, g.Plan, g.Count)).ToList();
        var conversions = (await db.AffiliateConversions.AsNoTracking()
                .Where(c => c.ReceivedAtUtc >= start)
                .Join(db.OutboundClicks, c => c.ClickId, k => k.Id, (c, k) => new
                {
                    c.ReceivedAtUtc,
                    k.ShowId,
                    k.Service,
                    k.Surface,
                    k.Plan,
                    c.Program,
                    c.Amount,
                    c.Currency
                })
                .ToListAsync(ct))
            .Select(c => new ConversionRow(DateOnly.FromDateTime(c.ReceivedAtUtc), c.ShowId, c.Service, c.Surface, c.Plan, c.Program, c.Amount,
                c.Currency))
            .ToList();
        return TypedResults.Ok(AffiliateReport.Build(from, to, groups, conversions, titles, (await programs.AllAsync(ct)).Where(p => p.Enabled).ToList()));
    }
}
