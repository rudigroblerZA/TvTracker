using System.Net;
using System.Net.Http.Json;
using Catalog.API.Apis;
using Catalog.Data;
using Microsoft.EntityFrameworkCore;
using TvTracker.IntegrationEvents;

namespace Catalog.IntegrationTests;

/// <summary>
/// The endpoints that follow the cast from show to show, asked over HTTP (<see cref="CatalogApp"/>): what a cast did
/// afterwards, a character's trail, six degrees, universes with their watch order and crossovers, and the facts
/// Research asks for. A police drama that ended, its spin-off (two characters carried over), a hospital show one
/// officer moved to, with a two-part crossover a few days off; and two shows nobody else is in.
/// </summary>
public sealed class CastConnectionsApiTests(CatalogApp app) : IClassFixture<CatalogApp>, IAsyncLifetime
{
    private static readonly Guid Precinct = Guid.NewGuid(), Harbor = Guid.NewGuid(), NightShift = Guid.NewGuid(), FarAway = Guid.NewGuid(), Island = Guid.NewGuid();
    private static readonly Guid Ana = Guid.NewGuid(), Ben = Guid.NewGuid(), Cy = Guid.NewGuid(), Dee = Guid.NewGuid(), Eli = Guid.NewGuid(), Gus = Guid.NewGuid();
    private static readonly Guid BlackoutOne = Guid.NewGuid(), BlackoutTwo = Guid.NewGuid();
    private static readonly string[] EitherCarriedOver = ["Ana Ruiz", "Ben Okoye"];

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    public async ValueTask InitializeAsync()
    {
        await using var db = app.Context();
        if (await db.Shows.AnyAsync(Ct))
        {
            return;
        }

        var now = CatalogApp.Now;
        var refreshed = now.UtcDateTime.AddDays(-1);
        var ana = new Person { Id = Ana, Name = "Ana Ruiz", CastCreditsRefreshedAtUtc = refreshed };
        var ben = new Person { Id = Ben, Name = "Ben Okoye", CastCreditsRefreshedAtUtc = refreshed };
        var cy = new Person { Id = Cy, Name = "Cy Tran" };
        var dee = new Person { Id = Dee, Name = "Dee Marsh" };
        var eli = new Person { Id = Eli, Name = "Eli Stone" };
        var gus = new Person { Id = Gus, Name = "Gus Hale" };

        db.Shows.AddRange(
            new Show
            {
                Id = Precinct,
                Source = "test",
                ExternalId = "p1",
                Title = "Precinct",
                Popularity = 96,
                Status = ShowStatus.Ended,
                Keywords = ["scripted"],
                FirstAirDate = new DateOnly(2005, 9, 1),
                Network = "NBC",
                Episodes =
                [
                    Episode(Guid.NewGuid(), 1, 1, "Roll Call", new DateTimeOffset(2005, 9, 1, 20, 0, 0, TimeSpan.Zero)),
                    Episode(Guid.NewGuid(), 1, 2, "Last Watch", new DateTimeOffset(2010, 5, 20, 20, 0, 0, TimeSpan.Zero)),
                ],
                Cast =
                [
                    new CastMember { Person = ana, Character = "Det. Lena Cole", Order = 0 },
                    new CastMember { Person = ben, Character = "Captain Frank Dunn", Order = 1 },
                    new CastMember { Person = cy, Character = "Himself", Order = 2 },
                ],
            },
            new Show
            {
                Id = Harbor,
                Source = "test",
                ExternalId = "p2",
                Title = "Precinct: Harbor",
                Popularity = 90,
                Status = ShowStatus.Airing,
                Keywords = ["scripted"],
                FirstAirDate = new DateOnly(2012, 1, 10),
                Episodes =
                [
                    Episode(Guid.NewGuid(), 1, 1, "New Docks", new DateTimeOffset(2012, 1, 10, 20, 0, 0, TimeSpan.Zero)),
                    Episode(BlackoutOne, 9, 5, "Blackout (Part 1)", now.AddDays(5)),
                ],
                Cast =
                [
                    new CastMember { Person = ana, Character = "Lena Cole", Order = 0 },
                    new CastMember { Person = ben, Character = "Frank Dunn", Order = 1 },
                    new CastMember { Person = dee, Character = "Officer Joy Park", Order = 2 },
                ],
            },
            new Show
            {
                Id = NightShift,
                Source = "test",
                ExternalId = "n1",
                Title = "Night Shift",
                Popularity = 95,
                Status = ShowStatus.Airing,
                Keywords = ["scripted"],
                FirstAirDate = new DateOnly(2020, 3, 1),
                Episodes =
                [
                    Episode(Guid.NewGuid(), 1, 1, "First Night", new DateTimeOffset(2020, 3, 1, 20, 0, 0, TimeSpan.Zero)),
                    Episode(BlackoutTwo, 3, 6, "Blackout, Part 2", now.AddDays(6)),
                    Episode(Guid.NewGuid(), 3, 7, "Unscheduled", null),
                ],
                Cast =
                [
                    new CastMember { Person = dee, Character = "Joy Park", Order = 0 },
                    new CastMember { Person = eli, Character = "Dr. Max Reed", Order = 1 },
                ],
            },
            new Show
            {
                Id = FarAway,
                Source = "test",
                ExternalId = "f1",
                Title = "Far Away",
                Popularity = 20,
                Keywords = ["scripted"],
                Cast = [new CastMember { Person = gus, Character = "Tom", Order = 0 }],
            },
            new Show
            {
                Id = Island,
                Source = "test",
                ExternalId = "i1",
                Title = "Island",
                Popularity = 10,
                Cast = [new CastMember { Person = new Person { Id = Guid.NewGuid(), Name = "Hal Byrne" }, Character = "Finn", Order = 0 }],
            });

        db.CastCredits.AddRange(
            // Ana: a voice part as the same character years before, the spin-off, and a hit afterwards.
            Credit(Ana, "old1", "Precinct Tales", new DateOnly(2001, 4, 1), "Lena Cole", popularity: 5, voice: true),
            Credit(Ana, "p2", "Precinct: Harbor", new DateOnly(2012, 1, 10), "Lena Cole", popularity: 90, showId: Harbor),
            Credit(Ana, "big1", "Big Hit", new DateOnly(2015, 6, 1), "Mayor Quinn", popularity: 99, rating: 8.8),
            // Ben only ever appeared as himself afterwards.
            Credit(Ben, "talk1", "Late Chat", new DateOnly(2016, 1, 1), "Himself", popularity: 70),
            // A show outside the catalog that joins the hospital show to Far Away.
            Credit(Eli, "x9", "Outside Show", new DateOnly(2018, 1, 1), "Sam", popularity: 40),
            Credit(Gus, "x9", "Outside Show", new DateOnly(2018, 1, 1), "Lou", popularity: 40));
        await db.SaveChangesAsync(Ct);
    }

    public ValueTask DisposeAsync() => ValueTask.CompletedTask;

    [Fact]
    public async Task What_a_cast_did_after_an_ended_show_counts_from_its_last_episode_and_leaves_out_playing_themselves()
    {
        var afterwards = await app.GetAsync<ShowAfterwardsDto>($"/api/v1/shows/{Precinct}/afterwards");

        Assert.Equal((true, new DateOnly(2010, 5, 20), 3, 1, 1), (afterwards.Ended, afterwards.Since, afterwards.CastCount, afterwards.WentOn, afterwards.CreditsPending));
        Assert.Equal(["Ana Ruiz", "Ben Okoye", "Cy Tran"], afterwards.Cast.Select(c => c.Name));
        // Her 2001 part came before; the two since come oldest first.
        Assert.Equal([("Precinct: Harbor", 2012, (Guid?)Harbor), ("Big Hit", 2015, null)], afterwards.Cast[0].Roles.Select(r => (r.Title, r.Year!.Value, r.ShowId)));
        Assert.Empty(afterwards.Cast[1].Roles);
        Assert.False(afterwards.Cast[2].CreditsFetched);
        Assert.Equal(("Ana Ruiz", "Big Hit", 8.8), (afterwards.Biggest!.Name, afterwards.Biggest.Role.Title, afterwards.Biggest.Role.Rating!.Value));
    }

    [Fact]
    public async Task For_a_show_still_running_afterwards_counts_from_its_premiere()
    {
        var afterwards = await app.GetAsync<ShowAfterwardsDto>($"/api/v1/shows/{Harbor}/afterwards");

        Assert.Equal((false, new DateOnly(2012, 1, 10)), (afterwards.Ended, afterwards.Since));
        // The show itself isn't something she went on to.
        Assert.Equal(["Big Hit"], afterwards.Cast[0].Roles.Select(r => r.Title));
    }

    [Fact]
    public async Task A_characters_trail_follows_them_through_every_show_in_and_out_of_the_catalog_oldest_first()
    {
        var trail = await app.GetAsync<CharacterTrailDto>($"/api/v1/people/{Ana}/characters/{Precinct}");

        Assert.Equal(("Ana Ruiz", "Det. Lena Cole"), (trail.PersonName, trail.Character));
        Assert.Equal(["Precinct Tales", "Precinct", "Precinct: Harbor"], trail.Shows.Select(s => s.Title));
        var (tales, precinct, harbor) = (trail.Shows[0], trail.Shows[1], trail.Shows[2]);
        Assert.Equal((null, "old1", true, 2001, null), (tales.ShowId, tales.ExternalId, tales.Voice, tales.Year, tales.Episodes));
        Assert.Equal(((Guid?)Precinct, 2, new DateTimeOffset(2010, 5, 20, 20, 0, 0, TimeSpan.Zero)), (precinct.ShowId, precinct.Episodes, precinct.LastAiredUtc));
        // The spin-off's upcoming episode isn't counted.
        Assert.Equal(((Guid?)Harbor, 1, "Lena Cole"), (harbor.ShowId, harbor.Episodes, harbor.Character));
    }

    [Fact]
    public async Task There_is_no_trail_for_someone_playing_themselves_or_not_in_the_show()
    {
        using var himself = await app.Client.GetAsync($"/api/v1/people/{Cy}/characters/{Precinct}", Ct);
        using var notInIt = await app.Client.GetAsync($"/api/v1/people/{Gus}/characters/{Precinct}", Ct);

        Assert.Equal(HttpStatusCode.NotFound, himself.StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, notInIt.StatusCode);
    }

    [Fact]
    public async Task Six_degrees_joins_two_shows_through_shared_cast_passing_outside_the_catalog_when_it_must()
    {
        var degrees = await app.GetAsync<DegreesDto>($"/api/v1/degrees?from={Precinct}&to={FarAway}");

        Assert.Equal(("Precinct", "Far Away", 4, 1), (degrees.From.Title, degrees.To.Title, degrees.Degrees, degrees.OutsideCatalog));
        Assert.Equal(["Precinct", "Precinct: Harbor", "Night Shift", "Outside Show"], degrees.Links.Select(l => l.From.Title));
        Assert.Contains(degrees.Links[0].Name, EitherCarriedOver);
        Assert.Equal(["Dee Marsh", "Eli Stone", "Gus Hale"], degrees.Links.Skip(1).Select(l => l.Name));
        Assert.Equal(("Officer Joy Park", "Joy Park"), (degrees.Links[1].CharacterInFrom, degrees.Links[1].CharacterInTo));
        Assert.Null(degrees.Links[2].To.ShowId);
    }

    [Fact]
    public async Task Six_degrees_says_when_no_chain_joins_two_shows_and_doesnt_know_a_show_outside_the_catalog()
    {
        using var noChain = await app.Client.GetAsync($"/api/v1/degrees?from={Precinct}&to={Island}", Ct);
        using var unknown = await app.Client.GetAsync($"/api/v1/degrees?from={Precinct}&to={Guid.NewGuid()}", Ct);

        Assert.Equal(HttpStatusCode.NoContent, noChain.StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, unknown.StatusCode);
    }

    [Fact]
    public async Task The_degrees_challenge_is_two_popular_shows_at_least_two_steps_apart()
    {
        var challenge = await app.GetAsync<DegreesChallengeDto>("/api/v1/degrees/challenge");

        // Only Precinct and Night Shift are popular enough, and the spin-off sits between them.
        Assert.Equal(["Night Shift", "Precinct"], new[] { challenge.From.Title, challenge.To.Title }.Order());
        Assert.Equal(2, challenge.Degrees);
    }

    [Fact]
    public async Task Universes_are_shows_joined_by_shared_characters_named_after_the_show_the_others_are_named_for()
    {
        var universes = await app.GetAsync<List<UniverseSummaryDto>>("/api/v1/universes");

        var precinct = Assert.Single(universes);
        Assert.Equal((Precinct, "Precinct", 3, 3, 2005), (precinct.Id, precinct.Name, precinct.ShowCount, precinct.CharacterCount, precinct.FromYear!.Value));
        // Still going: two of its shows are airing.
        Assert.Null(precinct.ToYear);
        Assert.Equal([Precinct, NightShift, Harbor], precinct.Posters.Select(s => s.Id));
        Assert.Empty(await app.GetAsync<List<UniverseSummaryDto>>("/api/v1/universes?minShows=4"));
    }

    [Fact]
    public async Task A_shows_universe_lists_its_shows_oldest_first_and_says_how_each_pair_is_joined()
    {
        var universe = await app.GetAsync<UniverseDto>($"/api/v1/shows/{NightShift}/universe");

        Assert.Equal((Precinct, "Precinct"), (universe.Id, universe.Name));
        Assert.Equal([(Precinct, 2), (Harbor, 3), (NightShift, 1)], universe.Shows.Select(s => (s.Show.Id, s.Characters)));
        Assert.Equal([(Precinct, Harbor, "continuation", 2), (Harbor, NightShift, "crossover", 1)], universe.Links.Select(l => (l.A, l.B, l.Kind, l.Characters.Count)));
        Assert.Equal("Joy Park", universe.Links[1].Characters[0].Character);
        // A season that hasn't aired is on the timeline; an undated episode isn't in it.
        Assert.Equal([(1, 1, 1), (3, 1, 0)], universe.Shows[2].Seasons!.Select(s => (s.Number, s.Episodes, s.Aired)));
    }

    [Fact]
    public async Task A_universes_watch_order_is_every_dated_episode_by_air_date_with_crossover_parts_named()
    {
        var order = await app.GetAsync<WatchOrderDto>($"/api/v1/shows/{Precinct}/universe/watch-order");

        Assert.Equal(["Roll Call", "Last Watch", "New Docks", "First Night", "Blackout (Part 1)", "Blackout, Part 2"], order.Episodes.Select(e => e.Title));
        Assert.Equal([null, null, null, null, "Blackout", "Blackout"], order.Episodes.Select(e => e.Crossover));
        Assert.Equal(1, order.Undated);
        Assert.Equal([Precinct, Harbor, NightShift], order.Shows.Select(s => s.Id));
    }

    [Fact]
    public async Task A_show_in_no_universe_has_none()
    {
        using var universe = await app.Client.GetAsync($"/api/v1/shows/{Island}/universe", Ct);
        using var order = await app.Client.GetAsync($"/api/v1/shows/{Island}/universe/watch-order", Ct);

        Assert.Equal(HttpStatusCode.NotFound, universe.StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, order.StatusCode);
    }

    [Fact]
    public async Task An_upcoming_crossover_is_episodes_of_two_shows_in_a_universe_sharing_a_title_within_a_week()
    {
        var crossovers = await app.GetAsync<List<CrossoverDto>>("/api/v1/crossovers");

        var blackout = Assert.Single(crossovers);
        Assert.Equal(("Blackout", Precinct, "Precinct", CatalogApp.Now.AddDays(5)), (blackout.Name, blackout.UniverseId, blackout.UniverseName, blackout.StartsAtUtc));
        Assert.Equal([(Harbor, BlackoutOne, 9, 5), (NightShift, BlackoutTwo, 3, 6)], blackout.Parts.Select(p => (p.ShowId, p.EpisodeId, p.SeasonNumber, p.EpisodeNumber)));
    }

    [Fact]
    public async Task Crossovers_can_be_asked_for_a_members_shows_only()
    {
        using var theirs = await app.Client.PostAsJsonAsync("/api/v1/crossovers", new CrossoverShowsRequest([NightShift, Island]), Ct);
        using var others = await app.Client.PostAsJsonAsync("/api/v1/crossovers", new CrossoverShowsRequest([Precinct, FarAway]), Ct);

        Assert.Equal("Blackout", Assert.Single((await theirs.Content.ReadFromJsonAsync<List<CrossoverDto>>(Ct))!).Name);
        Assert.Empty((await others.Content.ReadFromJsonAsync<List<CrossoverDto>>(Ct))!);
    }

    [Fact]
    public async Task Show_facts_are_the_most_popular_shows_with_how_many_episodes_have_aired()
    {
        var facts = await app.GetAsync<List<ShowFactsDto>>("/api/v1/shows/facts?limit=3");

        Assert.Equal([("Precinct", 2, "p1"), ("Night Shift", 1, "n1"), ("Precinct: Harbor", 1, "p2")], facts.Select(f => (f.Title, f.AiredEpisodes, f.ExternalId)));
        Assert.Equal(("test", "NBC", new DateOnly(2005, 9, 1), ShowStatus.Ended, 96d), (facts[0].Source, facts[0].Network, facts[0].FirstAirDate!.Value, facts[0].Status, facts[0].Popularity));
    }

    private static Episode Episode(Guid id, int season, int number, string title, DateTimeOffset? airs) =>
        new() { Id = id, ExternalId = id.ToString("N"), SeasonNumber = season, EpisodeNumber = number, Title = title, AirsAtUtc = airs, RuntimeMinutes = 45 };

    private static PersonCastCredit Credit(Guid person, string externalId, string title, DateOnly premiered, string character, double popularity,
        double? rating = null, Guid? showId = null, bool voice = false) => new()
        {
            PersonId = person,
            ShowExternalId = externalId,
            ShowId = showId,
            Title = title,
            Premiered = premiered,
            Character = character,
            Popularity = popularity,
            Rating = rating,
            Voice = voice,
        };
}
