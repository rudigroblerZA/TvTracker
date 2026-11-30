namespace TvTracker.InsightsEngine;

/// <summary>
/// Insights for every actor with a catalog id (<see cref="PersonInsights"/>): their shows' ratings, the years those
/// shows span, the actors they share at least <see cref="MinSharedShows"/> shows with, and how many of our users
/// follow their shows.
/// </summary>
public static class PeopleInsights
{
    public const int CoStarsPerPerson = 6;

    /// <summary>
    /// A co-star is credited in at least this many of the same shows.
    /// </summary>
    public const int MinSharedShows = 2;

    /// <summary>
    /// Every actor's insights.
    /// </summary>
    /// <param name="shows">The catalog's shows; a credit on a show that isn't among them is left out.</param>
    /// <param name="cast">Every cast credit; those without a person id are left out.</param>
    /// <param name="followersByShow">Our users following each show.</param>
    /// <param name="runs">Each show's run, for the years it spans.</param>
    public static List<PersonInsights> Insights(IReadOnlyDictionary<Guid, ShowCopy> shows, IEnumerable<CastCopy> cast,
        ILookup<Guid, string> followersByShow, IReadOnlyDictionary<Guid, RunFacts> runs, DateTime computedAtUtc)
    {
        var credits = cast.Where(c => c.PersonId is not null && shows.ContainsKey(c.ShowId)).ToList();
        var castByShow = credits.ToLookup(c => c.ShowId);

        return credits
            .GroupBy(c => c.PersonId!.Value)
            .Select(person =>
            {
                var personShows = person
                    .DistinctBy(c => c.ShowId)
                    .Select(c => (Show: shows[c.ShowId], c.Character))
                    .OrderByDescending(x => x.Show.Popularity)
                    .Select(x => new PersonShow(x.Show.ShowId, x.Show.Title, x.Show.PosterUrl, x.Show.ExternalRating, x.Character))
                    .ToList();
                var rated = personShows.Where(s => s.Rating is not null).ToList();
                var showIds = personShows.Select(s => s.ShowId).ToHashSet();

                var coStars = personShows
                    .SelectMany(s => castByShow[s.ShowId].Where(c => c.PersonId != person.Key).Select(c => (Credit: c, Show: s)))
                    .GroupBy(x => x.Credit.PersonId!.Value)
                    .Where(g => g.Select(x => x.Show.ShowId).Distinct().Count() >= MinSharedShows)
                    .OrderByDescending(g => g.Select(x => x.Show.ShowId).Distinct().Count())
                    .ThenBy(g => g.Min(x => x.Credit.Order))
                    .Take(CoStarsPerPerson)
                    .Select(g => new CoStar(g.Key, g.First().Credit.PersonName,
                        g.DistinctBy(x => x.Show.ShowId).Select(x => x.Show with { Character = x.Credit.Character }).ToList()))
                    .ToList();

                var followers = showIds.SelectMany(id => followersByShow[id]).Distinct().Count();
                var years = showIds.Select(id => runs.GetValueOrDefault(id)).OfType<RunFacts>().ToList();

                return new PersonInsights(
                    person.Key,
                    person.First().PersonName,
                    computedAtUtc,
                    personShows.Count,
                    rated.Count > 0 ? InsightMath.Round(rated.Average(s => s.Rating!.Value)) : null,
                    rated.MaxBy(s => s.Rating),
                    years.Min(r => r.FirstAiredUtc)?.Year,
                    years.Max(r => r.LastAiredUtc)?.Year,
                    coStars,
                    followers >= InsightRules.MinUsersToShow ? followers : null);
            })
            .ToList();
    }
}
