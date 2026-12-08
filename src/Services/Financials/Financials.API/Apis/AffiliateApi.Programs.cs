using Financials.API.Services;
using Financials.Data;
using Microsoft.AspNetCore.Http.HttpResults;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using TvTracker.IntegrationEvents;

namespace Financials.API.Apis;

// The programs admins set up in Settings: reading, saving and deleting them, and adding the starter test programs.
public static partial class AffiliateApi
{
    private const string PostbackPath = "/financials/api/v1/affiliates/postback/{name}?click={click}&transaction={id}&amount={commission}&key={key}";

    private static async Task<Ok<AffiliateProgramsDto>> GetProgramsAsync(IConfiguration config, FinancialsContext db,
        IOptionsMonitor<AffiliateOptions> options, CancellationToken ct)
    {
        // Read fresh, not from the click path's cache: an admin sees their change at once.
        var records = await db.AffiliatePrograms.AsNoTracking().OrderBy(p => p.Name).ToListAsync(ct);
        var inForce = AffiliatePrograms.Merge(records, options.CurrentValue.Programs, AffiliateNetworks.TestNetwork(config));
        var usable = inForce.Where(p => p.Source == AffiliateSources.Settings && p.Enabled && AffiliateLinks.IsValid(p)).Select(p => p.Name)
            .ToHashSet(StringComparer.OrdinalIgnoreCase);
        return TypedResults.Ok(new AffiliateProgramsDto(
            records.Select(r => new AffiliateProgramSettingsDto(r.Name, r.Services, r.Regions, r.Test ? "" : r.Template, r.PostbackKey is { Length: > 0 },
                r.Currency, r.Test, r.Enabled, usable.Contains(r.Name))).ToList(),
            inForce.Where(p => p.Source != AffiliateSources.Settings).Select(Describe).ToList(),
            AffiliateNetworks.TestNetwork(config) is not null,
            PostbackPath));
    }

    private static async Task<Results<Ok<string>, ValidationProblem>> SaveProgramAsync(string name, SaveAffiliateProgramRequest request,
        FinancialsContext db, AffiliatePrograms programs, TimeProvider time, CancellationToken ct)
    {
        name = name.Trim().ToLowerInvariant();
        var services = (request.Services ?? []).Select(s => s.Trim()).Where(s => s.Length > 0).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
        var regions = (request.Regions ?? []).Select(r => r.Trim().ToUpperInvariant()).Where(r => r.Length > 0).Distinct().ToList();
        var currency = (request.Currency ?? "USD").Trim().ToUpperInvariant();
        var existing = await db.AffiliatePrograms.FirstOrDefaultAsync(p => p.Name == name, ct);
        var key = request.Test ? null : request.PostbackKey?.Trim() is { Length: > 0 } given ? given : existing?.PostbackKey;
        var template = request.Test ? "" : (request.Template ?? "").Trim();

        var problem = !ProgramName().IsMatch(name) ? "A name is 1 to 64 lower-case letters, digits and hyphens: it's what the network's postback names."
            : name == AffiliateNetworks.TestNetworkName ? "That name is the test network's own."
            : request.New && existing is not null ? $"There's a program named {name} already: edit that one, or pick another name."
            : services.Count == 0 || services.Any(s => s.Length > 128) ? "Give at least one service, as where-to-watch names it (or * for all)."
            : regions.Any(r => r.Length != 2 || !r.All(char.IsAsciiLetterUpper)) ? "A region is a two-letter country code."
            : currency.Length != 3 || !currency.All(char.IsAsciiLetterUpper) ? "A currency is three letters, like USD."
            : request.Test ? null
            : template.Length > 1024 ? "The link is at most 1,024 characters."
            : !AffiliateLinks.IsValid(new AffiliateProgram { Name = name, Services = services, Template = template, Currency = currency })
                ? "The link must be an https address, with {url} where the service's link goes and {click} for the click id."
            : !template.Contains("{url}") ? "The link needs {url}, where the service's own link goes."
            : !template.Contains("{click}") ? "The link needs {click}, the click id the network sends back with a sale: without it no sale can be matched."
            : key is null ? "Give a postback key: the secret the network sends with each sale."
            : key.Length is < 16 or > 256 ? "A postback key is 16 to 256 characters."
            : null;
        if (problem is not null)
        {
            return TypedResults.ValidationProblem(new Dictionary<string, string[]> { ["program"] = [problem] });
        }

        var now = time.GetUtcNow().UtcDateTime;
        if (existing is null)
        {
            existing = new AffiliateProgramRecord { Name = name, CreatedAtUtc = now };
            db.AffiliatePrograms.Add(existing);
        }
        (existing.Services, existing.Regions, existing.Template, existing.PostbackKey, existing.Currency, existing.Test, existing.Enabled,
            existing.UpdatedAtUtc) = (services, regions, template, key, currency, request.Test, request.Enabled, now);
        await db.SaveChangesAsync(ct);
        await programs.ChangedAsync(ct);
        return TypedResults.Ok(name);
    }

    private static async Task<Results<Ok<string>, NotFound>> DeleteProgramAsync(string name, FinancialsContext db, AffiliatePrograms programs,
        CancellationToken ct)
    {
        name = name.Trim().ToLowerInvariant();
        if (await db.AffiliatePrograms.Where(p => p.Name == name).ExecuteDeleteAsync(ct) == 0)
        {
            return TypedResults.NotFound();
        }
        await programs.ChangedAsync(ct);
        return TypedResults.Ok(name);
    }

    /// <summary>
    /// Adds a test program for each main streaming service that has none (<see cref="StarterPrograms"/>), where the
    /// test network runs: anywhere else they'd never be used.
    /// </summary>
    private static async Task<Results<Ok<int>, ValidationProblem>> AddStartersAsync(IConfiguration config, FinancialsContext db,
        AffiliatePrograms programs, TimeProvider time, CancellationToken ct)
    {
        if (AffiliateNetworks.TestNetwork(config) is null)
        {
            return TypedResults.ValidationProblem(new Dictionary<string, string[]>
            {
                ["program"] = ["The test network isn't running here, so test programs wouldn't be used."]
            });
        }
        var missing = StarterPrograms.Missing(await db.AffiliatePrograms.AsNoTracking().ToListAsync(ct), time.GetUtcNow().UtcDateTime);
        db.AffiliatePrograms.AddRange(missing);
        try
        {
            await db.SaveChangesAsync(ct);
        }
        catch (DbUpdateException)
        {
            // Someone else (or the seeder) added them at the same moment: they're there, and none are from this call.
            db.ChangeTracker.Clear();
            missing = [];
        }
        await programs.ChangedAsync(ct);
        return TypedResults.Ok(missing.Count);
    }

    [System.Text.RegularExpressions.GeneratedRegex("^[a-z0-9][a-z0-9-]{0,63}$")]
    private static partial System.Text.RegularExpressions.Regex ProgramName();
}
