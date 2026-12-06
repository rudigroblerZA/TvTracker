using Catalog.Data;
using Catalog.Search;
using Microsoft.AspNetCore.Http.HttpResults;
using Microsoft.EntityFrameworkCore;

namespace Catalog.API.Apis;

/// <summary>
/// The catalog's people: finding a cast member by name, and a person with their roles and what they made. Public,
/// like the rest of the catalog (<see cref="CatalogApi"/>).
/// </summary>
public static class PeopleApi
{
    public static void MapPeopleApi(this RouteGroupBuilder api)
    {
        // Not rate limited, like suggestions: the search page asks for people with every search, which would halve
        // what the search limit allows, and it reads the catalog only.
        api.MapGet("/people/search", SearchPeopleAsync);
        api.MapGet("/people/{id:guid}", GetPersonAsync);
    }

    /// <summary>
    /// Up to 6 cast members whose name contains the term (or, when none does, is spelled nearly like it), those in the most
    /// popular shows first, each with the shows they're best known for.
    /// </summary>
    private static async Task<List<PersonMatchDto>> SearchPeopleAsync(CatalogContext db, string? q, CancellationToken ct)
    {
        q = q?.Trim() ?? "";
        if (q.Length < 3)
        {
            return [];
        }

        // Cast members only, and decided on those: a creator's name containing the term mustn't stop a near-spelled
        // actor from being looked for.
        var cast = db.People.AsNoTracking().Where(p => db.Cast.Any(c => c.PersonId == p.Id));
        var found = await BestKnownAsync(TitleSearch.Matching(cast, q));
        if (found.Count == 0 && TitleSearch.AllowsNearSpelling(q))
        {
            found = await BestKnownAsync(TitleSearch.NearlySpelled(cast, q));
        }

        Task<List<(Guid Id, string Name, string? PhotoUrl)>> BestKnownAsync(IQueryable<Person> people) => people
            .Select(p => new
            {
                p.Id,
                p.Name,
                p.PhotoUrl,
                Top = db.Cast.Where(c => c.PersonId == p.Id).Join(db.Shows, c => c.ShowId, s => s.Id, (c, s) => (double?)s.Popularity).Max()
            })
            .OrderByDescending(p => p.Top)
            .ThenBy(p => p.Name)
            .Take(6)
            .Select(p => new ValueTuple<Guid, string, string?>(p.Id, p.Name, p.PhotoUrl))
            .ToListAsync(ct);

        var ids = found.Select(p => p.Id).ToList();
        var knownFor = (await db.Cast.AsNoTracking().Where(c => ids.Contains(c.PersonId))
                .Join(db.Shows, c => c.ShowId, s => s.Id, (c, s) => new { c.PersonId, s.Title, s.Popularity })
                .ToListAsync(ct))
            .ToLookup(x => x.PersonId);
        return found
            .Select(p => new PersonMatchDto(p.Id, p.Name, p.PhotoUrl,
                knownFor[p.Id].OrderByDescending(x => x.Popularity).Select(x => x.Title).Distinct().Take(3).ToList()))
            .ToList();
    }

    private static async Task<Results<Ok<PersonDetailDto>, NotFound>> GetPersonAsync(Guid id, CatalogContext db, CancellationToken ct)
    {
        var person = await db.People.AsNoTracking().SingleOrDefaultAsync(p => p.Id == id, ct);
        if (person is null)
        {
            return TypedResults.NotFound();
        }

        var credits = await db.Cast.AsNoTracking()
            .Where(c => c.PersonId == id)
            .Join(db.Shows.AsNoTracking(), c => c.ShowId, s => s.Id, (c, s) => new { Show = s, c.Character })
            .ToListAsync(ct);
        var made = await db.Creatives.AsNoTracking()
            .Where(c => c.PersonId == id)
            .Join(db.Shows.AsNoTracking(), c => c.ShowId, s => s.Id, (c, s) => new { Show = s, c.Roles })
            .ToListAsync(ct);

        return TypedResults.Ok(new PersonDetailDto(
            person.Id,
            person.Name,
            person.PhotoUrl,
            person.Birthday,
            person.Deathday,
            person.Gender,
            person.Country,
            credits
                .OrderByDescending(c => c.Show.FirstAirDate)
                .ThenBy(c => c.Show.Title)
                .Select(c => new PersonCreditDto(c.Show.ToSummary(), c.Character))
                .ToList(),
            CareerDto.For(person),
            made
                .OrderByDescending(m => m.Show.Popularity)
                .Select(m => new MadeCreditDto(m.Show.ToSummary(), m.Roles))
                .ToList()));
    }
}
