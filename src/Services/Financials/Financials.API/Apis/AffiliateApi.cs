using TvTracker;
using TvTracker.IntegrationEvents;

namespace Financials.API.Apis;

/// <summary>
/// Affiliate links, measured: where-to-watch clicks go through Catalog.API's <c>POST /outbound</c>, which answers with
/// where to send the viewer and reports the click, kept here; networks report sales to <c>/affiliates/postback/{program}</c>; admins read the report.
/// <list type="bullet">
/// <item><b>Only stored links:</b> the destination is the show's listed link for that provider (the same one the show page
/// shows), wrapped by its program, never an address from the request, so this can't be used as an open redirect.</item>
/// <item><b>Nothing about who:</b> a click keeps the show, service, link, region, surface and plan, no user id, address
/// or browser. Its id is the sub-id a network posts back with a sale; nothing else ties the two to a person.</item>
/// <item><b>Postbacks aren't behind the flag:</b> sales reported after the links are turned off still count.</item>
/// </list>
/// The routes are here; the programs admins set up are in AffiliateApi.Programs.cs, the networks' postback in
/// AffiliateApi.Postback.cs and the report and monthly commission in AffiliateApi.Report.cs.
/// </summary>
public static partial class AffiliateApi
{
    public static void MapAffiliateApi(this IEndpointRouteBuilder app)
    {
        var api = app.MapGroup("/api/v1");
        // The networks call this, with the program's key; not behind the flag, so a sale for a click sent before it was
        // switched off still counts.
        api.MapGet("/affiliates/postback/{program}", PostbackAsync);
        api.MapGet("/affiliates/report", ReportAsync).RequireAuthorization().RequireFeature(FeatureFlags.Affiliates).RequireAppAdmin();

        // Programs, set up by admins in Settings (404 for anyone else).
        var programs = api.MapGroup("/affiliates/programs").RequireAuthorization().RequireFeature(FeatureFlags.Affiliates)
            .RequireAppAdmin();
        programs.MapGet("/", GetProgramsAsync);
        programs.MapPut("/{name}", SaveProgramAsync);
        programs.MapDelete("/{name}", DeleteProgramAsync);
        programs.MapPost("/starters", AddStartersAsync);
    }

    internal static AffiliateProgramDto Describe(AffiliateProgram p) =>
        new(p.Name, p.Services, p.Regions, p.Currency.ToUpperInvariant(), AffiliateLinks.IsValid(p), p.Source, p.Test);
}
