using Financials.API.Services;
using TvTracker.IntegrationEvents;

namespace Financials.API.Apis;

internal sealed record ClickGroup(DateOnly Day, Guid ShowId, string Service, string? Program, string Surface, string Plan, int Clicks);

internal sealed record ConversionRow(DateOnly Day, Guid ShowId, string Service, string Surface, string Plan, string Program, decimal Amount, string Currency);

/// <summary>
/// The affiliate report from grouped clicks and the window's conversions. Conversions count in the window they were
/// reported in (when the money was earned), against the service, surface, plan and show of the click they came from.
/// </summary>
internal static class AffiliateReport
{
    private const int TopShows = 10;

    public static AffiliateReportDto Build(DateOnly from, DateOnly to, IReadOnlyList<ClickGroup> clicks, IReadOnlyList<ConversionRow> conversions,
        IReadOnlyDictionary<Guid, string> titles, IReadOnlyList<AffiliateProgram> programs)
    {
        // Two programs can go by one name (the test network's beside a configured one, or names apart only by case):
        // the first is the one links are made with, so it is the one whose currency counts.
        var currencies = programs.GroupBy(p => p.Name, StringComparer.OrdinalIgnoreCase)
            .ToDictionary(g => g.Key, g => g.First().Currency.ToUpperInvariant(), StringComparer.OrdinalIgnoreCase);

        var services = clicks.Select(c => (c.Service, c.Program)).Concat(conversions.Select(c => (Service: c.Service, Program: (string?)c.Program))).Distinct()
            .Select(key =>
            {
                var clicked = clicks.Where(c => c.Service == key.Service && c.Program == key.Program).Sum(c => c.Clicks);
                var sold = conversions.Where(c => c.Service == key.Service && c.Program == key.Program).ToList();
                var currency = sold.Select(c => c.Currency).FirstOrDefault() ?? (key.Program is { } p ? currencies.GetValueOrDefault(p) : null);
                var revenue = sold.Sum(c => c.Amount);
                return new AffiliateServiceRowDto(key.Service, key.Program, clicked, sold.Count, revenue, currency,
                    key.Program is null || clicked == 0 ? null : Math.Round(revenue / clicked, 4),
                    key.Program is null || clicked == 0 ? null : Math.Round((double)sold.Count / clicked, 4));
            })
            .OrderByDescending(r => r.Revenue).ThenByDescending(r => r.Clicks).ThenBy(r => r.Service, StringComparer.Ordinal)
            .ToList();

        List<AffiliateBreakdownDto> By(Func<ClickGroup, string> clickKey, Func<ConversionRow, string> conversionKey) =>
            clicks.Select(clickKey).Concat(conversions.Select(conversionKey)).Distinct()
                .Select(k => new AffiliateBreakdownDto(k, clicks.Where(c => clickKey(c) == k).Sum(c => c.Clicks), conversions.Count(c => conversionKey(c) == k)))
                .OrderByDescending(b => b.Clicks).ThenBy(b => b.Key, StringComparer.Ordinal)
                .ToList();

        var days = Enumerable.Range(0, to.DayNumber - from.DayNumber + 1).Select(from.AddDays)
            .Select(d => new AffiliateDayDto(d, clicks.Where(c => c.Day == d).Sum(c => c.Clicks), conversions.Count(c => c.Day == d)))
            .ToList();

        var shows = clicks.GroupBy(c => c.ShowId)
            .Select(g => new AffiliateShowRowDto(g.Key, titles.GetValueOrDefault(g.Key) ?? "(removed show)", g.Sum(c => c.Clicks),
                conversions.Count(c => c.ShowId == g.Key)))
            .OrderByDescending(s => s.Clicks).ThenByDescending(s => s.Conversions).ThenBy(s => s.Title, StringComparer.Ordinal)
            .Take(TopShows)
            .ToList();

        return new AffiliateReportDto(from, to, clicks.Sum(c => c.Clicks), clicks.Where(c => c.Program is not null).Sum(c => c.Clicks),
            conversions.Count,
            conversions.GroupBy(c => c.Currency).Select(g => new Money(g.Key, g.Sum(c => c.Amount))).OrderBy(m => m.Currency, StringComparer.Ordinal).ToList(),
            services, By(c => c.Surface, c => c.Surface), By(c => c.Plan, c => c.Plan), days, shows,
            programs.Select(AffiliateApi.Describe).ToList());
    }
}
