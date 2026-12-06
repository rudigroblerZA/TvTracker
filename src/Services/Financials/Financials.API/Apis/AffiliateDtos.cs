using Financials.API.Services;
using TvTracker.IntegrationEvents;

namespace Financials.API.Apis;

/// <param name="Program">Null for clicks on a service with no program: the traffic it would be worth.</param>
/// <param name="EarningsPerClick">Revenue over clicks, in <paramref name="Currency"/>.</param>
public record AffiliateServiceRowDto(string Service, string? Program, int Clicks, int Conversions, decimal Revenue, string? Currency,
    decimal? EarningsPerClick, double? ConversionRate);

public record AffiliateBreakdownDto(string Key, int Clicks, int Conversions);

public record AffiliateDayDto(DateOnly Day, int Clicks, int Conversions);

public record AffiliateShowRowDto(Guid ShowId, string Title, int Clicks, int Conversions);

/// <summary>
/// A configured program as the report shows it: never its template or key.
/// </summary>
/// <param name="Source">"settings", "configuration" or "test-network" (<see cref="AffiliateSources"/>).</param>
/// <param name="Test">A stand-in that goes through the test network.</param>
public record AffiliateProgramDto(string Name, IReadOnlyList<string> Services, IReadOnlyList<string> Regions, string Currency, bool Valid,
    string Source = AffiliateSources.Configuration, bool Test = false);

/// <summary>
/// A program as Settings edits it. The postback key is never sent back: <paramref name="HasPostbackKey"/> says one is set.
/// </summary>
/// <param name="Usable">In force: switched on and valid (a test program is only usable where the test network runs).</param>
public record AffiliateProgramSettingsDto(string Name, IReadOnlyList<string> Services, IReadOnlyList<string> Regions, string Template, bool HasPostbackKey,
    string Currency, bool Test, bool Enabled, bool Usable);

/// <param name="Programs">The programs set up in Settings.</param>
/// <param name="Others">Programs from configuration and the test network's catch-all, which Settings can't change.</param>
/// <param name="TestNetwork">Whether the test network is running here, so test programs work.</param>
/// <param name="PostbackUrl">What a network calls to report a sale, with {name} for the program's.</param>
public record AffiliateProgramsDto(IReadOnlyList<AffiliateProgramSettingsDto> Programs, IReadOnlyList<AffiliateProgramDto> Others, bool TestNetwork,
    string PostbackUrl);

/// <summary>
/// A program to save. <paramref name="PostbackKey"/> null keeps the one it has; for a test program the template and
/// key are the test network's, and what's given is ignored.
/// </summary>
public record SaveAffiliateProgramRequest(IReadOnlyList<string>? Services, IReadOnlyList<string>? Regions, string? Template, string? PostbackKey,
    string? Currency, bool Test, bool Enabled = true, bool New = false);

/// <param name="Revenue">Commission reported in the window, per currency.</param>
public record AffiliateReportDto(DateOnly From, DateOnly To, int Clicks, int AffiliatedClicks, int Conversions, IReadOnlyList<Money> Revenue,
    IReadOnlyList<AffiliateServiceRowDto> Services, IReadOnlyList<AffiliateBreakdownDto> Surfaces, IReadOnlyList<AffiliateBreakdownDto> Plans,
    IReadOnlyList<AffiliateDayDto> Days, IReadOnlyList<AffiliateShowRowDto> Shows, IReadOnlyList<AffiliateProgramDto> Programs);
