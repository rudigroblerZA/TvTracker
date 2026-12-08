using System.Net;
using AngleSharp.Dom;
using Bunit;
using TvTracker.UI.Components;
using TvTracker.UI.Models;
using UI.UnitTests.Pages;

namespace UI.UnitTests.Components;

/// <summary>
/// Favourite character on an episode's page: locked until the episode is watched, then one vote for the cast member
/// who stood out, the counts so far, and the vote changed or taken back.
/// </summary>
public class CharacterVoteSectionTests : PageTests
{
    private static readonly Guid Episode = Guid.Parse("e0000000-0000-0000-0000-000000000001");
    private static readonly Guid Another = Guid.Parse("e0000000-0000-0000-0000-000000000002");
    private static readonly string VotesPath = $"ratings/api/v1/episodes/{Episode}/character-votes";
    private static readonly string VotePath = $"ratings/api/v1/episodes/{Episode}/character-vote";

    private static readonly CastMember Mark = Person(1, "Adam Scott", "Mark Scout");
    private static readonly CastMember Helly = Person(2, "Britt Lower", "Helly R.");
    private static readonly CastMember Narrator = Person(3, "Ricken Hale", null);
    private static readonly CastMember[] Three = [Mark, Helly, Narrator];

    private static Guid IdOf(int n) => Guid.Parse($"a0000000-0000-0000-0000-{n:000000000000}");

    private static CastMember Person(int n, string name, string? character) => new(name, character, null, IdOf(n));

    /// <summary>
    /// Ten of a cast, the first eight of them the ones listed before "Show all".
    /// </summary>
    private static CastMember[] Ten => [.. Enumerable.Range(1, 10).Select(n => Person(n, $"Actor {n}", $"Role {n}"))];

    private static EpisodeCharacterVotes Open(Guid? mine = null, params (CastMember Member, int Votes)[] counts) =>
        new(Locked: false, counts.Sum(c => c.Votes), [.. counts.Select(c => new CharacterVoteCount(c.Member.PersonId, c.Votes))], mine);

    private static readonly EpisodeCharacterVotes Locked = new(Locked: true, 0, [], null);

    private IRenderedComponent<CharacterVoteSection> Show(IReadOnlyList<CastMember> cast, bool watched = true, Guid? episode = null) =>
        Render<CharacterVoteSection>(p => p
            .Add(x => x.EpisodeId, episode ?? Episode)
            .Add(x => x.Cast, cast)
            .Add(x => x.Watched, watched));

    /// <summary>
    /// The section for a watched episode whose votes are <paramref name="votes"/>, once the cast is listed.
    /// </summary>
    private IRenderedComponent<CharacterVoteSection> ShowOpen(EpisodeCharacterVotes votes, IReadOnlyList<CastMember>? cast = null)
    {
        Service.Get(VotesPath, votes);
        var cut = Show(cast ?? Three);
        cut.WaitForElement(".character-votes");
        return cut;
    }

    /// <summary>
    /// The choices as listed: each button's words, the share and count with them when it has votes.
    /// </summary>
    private static List<string> Choices(IRenderedComponent<CharacterVoteSection> cut) => [.. cut.FindAll(".character-votes button").Select(Says)];

    /// <summary>
    /// A choice's words apart, as its styles set them apart: the character, who plays them, the share and the count.
    /// </summary>
    private static string Says(IElement choice) => string.Join(' ', choice.QuerySelectorAll(".who strong, .who > .muted, .count").Select(Text));

    private static IElement Choice(IRenderedComponent<CharacterVoteSection> cut, string startsWith) =>
        cut.FindAll(".character-votes button").Single(b => Says(b).StartsWith(startsWith, StringComparison.Ordinal));

    [Fact]
    public void A_choice_read_out_keeps_the_character_the_actor_and_the_votes_apart()
    {
        var cut = ShowOpen(Open(null, (Mark, 1)));

        var first = cut.FindAll(".character-votes button")[0];

        Assert.Equal(Says(first), Text(first));
    }

    [Fact]
    public void A_cast_the_catalog_knows_nobody_of_has_no_vote_and_asks_for_nothing()
    {
        var cut = Show([new CastMember("Adam Scott", "Mark Scout", null, Guid.Empty)]);

        Assert.Equal("", cut.Markup.Trim());
        Assert.Empty(Service.Calls);
    }

    [Fact]
    public void An_episode_not_watched_is_locked_without_the_service_being_asked()
    {
        var cut = Show(Three, watched: false);

        Assert.Equal("Favourite character", Text(cut.Find("h2")));
        Assert.Equal("Watch the episode to vote for who stood out, and to see who everyone else picked.", Text(cut.Find("p.muted")));
        Assert.Empty(cut.FindAll("button"));
        Assert.Empty(Service.Calls);
    }

    [Fact]
    public void A_watch_the_service_has_not_heard_of_yet_says_voting_opens_in_a_moment()
    {
        Service.Get(VotesPath, Locked);

        var cut = Show(Three);

        cut.WaitForAssertion(() => Assert.Equal("Voting opens a moment after you mark the episode watched.", Text(cut.Find("p.muted"))));
        Assert.Empty(cut.FindAll("button"));
    }

    [Fact]
    public void It_opens_by_itself_once_the_service_has_heard_of_the_watch()
    {
        Service.Get(VotesPath, Locked);
        var cut = Show(Three);
        cut.WaitForElement("p.muted");

        // It asks again in a second.
        Service.Get(VotesPath, Open());

        cut.WaitForAssertion(() => Assert.Equal(3, Choices(cut).Count), TimeSpan.FromSeconds(10));
    }

    [Fact]
    public void With_no_votes_yet_it_asks_for_the_first_and_lists_the_cast_as_billed()
    {
        var cut = ShowOpen(Open());

        Assert.Equal("Who stood out in this one? Yours is the first vote.", Text(cut.Find("p.muted")));
        // The character, with who plays them; the actor alone where the catalog has no character.
        Assert.Equal(["Mark Scout Adam Scott", "Helly R. Britt Lower", "Ricken Hale"], Choices(cut));
        Assert.All(cut.FindAll(".character-votes button"), b => Assert.Equal("false", b.GetAttribute("aria-pressed")));
        Assert.DoesNotContain("Pick someone else to change your vote, or yours again to take it back.", Texts(cut, "p"));
    }

    [Fact]
    public void One_vote_is_not_counted_as_several()
    {
        var cut = ShowOpen(Open(null, (Helly, 1)));

        Assert.Equal("Who stood out in this one? 1 vote so far.", Text(cut.Find("p.muted")));
    }

    [Fact]
    public void Votes_put_the_most_voted_first_with_each_ones_share_and_count()
    {
        var cut = ShowOpen(Open(null, (Helly, 2), (Narrator, 1)));

        Assert.Equal("Who stood out in this one? 3 votes so far.", Text(cut.Find("p.muted")));
        Assert.Equal(["Helly R. Britt Lower 67% · 2", "Ricken Hale 33% · 1", "Mark Scout Adam Scott"], Choices(cut));
    }

    [Fact]
    public void Someone_twice_in_the_cast_is_listed_once()
    {
        var cut = ShowOpen(Open(), [Mark, Helly, Mark with { Character = "Mark S." }]);

        Assert.Equal(["Mark Scout Adam Scott", "Helly R. Britt Lower"], Choices(cut));
    }

    [Fact]
    public void A_long_cast_lists_the_first_eight_until_all_are_asked_for()
    {
        var cut = ShowOpen(Open(), Ten);
        Assert.Equal(8, Choices(cut).Count);
        Assert.DoesNotContain("Role 9 Actor 9", Choices(cut));

        cut.FindAll("button").Single(b => Text(b) == "Show all 10").Click();

        Assert.Equal(10, Choices(cut).Count);

        cut.FindAll("button").Single(b => Text(b) == "Show fewer").Click();

        Assert.Equal(8, Choices(cut).Count);
    }

    [Fact]
    public void Someone_further_down_the_cast_who_has_votes_is_listed_with_the_first_eight()
    {
        var ten = Ten;

        var cut = ShowOpen(Open(null, (ten[9], 2)), ten);

        Assert.Equal(9, Choices(cut).Count);
        Assert.Equal("Role 10 Actor 10 100% · 2", Choices(cut)[0]);
    }

    [Fact]
    public void A_cast_of_eight_or_fewer_has_no_show_all()
    {
        var cut = ShowOpen(Open());

        Assert.DoesNotContain(Texts(cut, "button"), t => t.StartsWith("Show all", StringComparison.Ordinal));
    }

    [Fact]
    public void A_vote_is_sent_for_the_person_and_shows_as_the_readers_own()
    {
        Service.On(HttpMethod.Put, VotePath, _ => Service.Json(Open(Helly.PersonId, (Helly, 1))));
        var cut = ShowOpen(Open());

        Choice(cut, "Helly R.").Click();

        cut.WaitForAssertion(() => Assert.Equal("true", Choice(cut, "Helly R.").GetAttribute("aria-pressed")));
        Assert.Equal([$$"""{"personId":"{{Helly.PersonId}}"}"""], Service.Sent(HttpMethod.Put, VotePath));
        Assert.Equal("Helly R. Britt Lower 100% · 1", Choices(cut)[0]);
        Assert.Equal("Who stood out in this one? 1 vote so far.", Text(cut.Find("p.muted")));
        Assert.Contains("Pick someone else to change your vote, or yours again to take it back.", Texts(cut, "p"));
        Assert.Equal(2, cut.FindAll(".character-votes button[aria-pressed=false]").Count);
    }

    [Fact]
    public void Picking_someone_else_moves_the_vote()
    {
        Service.On(HttpMethod.Put, VotePath, _ => Service.Json(Open(Mark.PersonId, (Mark, 1))));
        var cut = ShowOpen(Open(Helly.PersonId, (Helly, 1)));

        Choice(cut, "Mark Scout").Click();

        cut.WaitForAssertion(() => Assert.Equal("true", Choice(cut, "Mark Scout").GetAttribute("aria-pressed")));
        Assert.Equal([$$"""{"personId":"{{Mark.PersonId}}"}"""], Service.Sent(HttpMethod.Put, VotePath));
        Assert.Equal("false", Choice(cut, "Helly R.").GetAttribute("aria-pressed"));
        Assert.DoesNotContain($"DELETE {VotePath}", Service.Calls);
    }

    [Fact]
    public void Picking_the_readers_own_again_takes_the_vote_back()
    {
        Service.On(HttpMethod.Delete, VotePath, _ => Service.Json(Open()));
        var cut = ShowOpen(Open(Helly.PersonId, (Helly, 1)));

        Choice(cut, "Helly R.").Click();

        cut.WaitForAssertion(() => Assert.Equal("Who stood out in this one? Yours is the first vote.", Text(cut.Find("p.muted"))));
        Assert.Contains($"DELETE {VotePath}", Service.Calls);
        Assert.Empty(Service.Sent(HttpMethod.Put, VotePath));
        Assert.Empty(cut.FindAll(".character-votes button[aria-pressed=true]"));
        Assert.DoesNotContain("Pick someone else to change your vote, or yours again to take it back.", Texts(cut, "p"));
    }

    [Fact]
    public void A_vote_the_service_fails_says_so_leaves_the_counts_and_can_be_cast_again()
    {
        Service.Fails(HttpMethod.Put, VotePath);
        var cut = ShowOpen(Open(null, (Mark, 1)));

        Choice(cut, "Helly R.").Click();

        cut.WaitForAssertion(() => Assert.Equal(["Something went wrong on our side. Please try again."], Alerts(cut)));
        Assert.Equal("Mark Scout Adam Scott 100% · 1", Choices(cut)[0]);
        Assert.Empty(cut.FindAll(".character-votes button[aria-pressed=true]"));
        Assert.All(cut.FindAll(".character-votes button"), b => Assert.False(b.HasAttribute("disabled")));

        Service.On(HttpMethod.Put, VotePath, _ => Service.Json(Open(Helly.PersonId, (Mark, 1), (Helly, 1))));
        Choice(cut, "Helly R.").Click();

        cut.WaitForAssertion(() => Assert.Equal("true", Choice(cut, "Helly R.").GetAttribute("aria-pressed")));
        Assert.Empty(Alerts(cut));
    }

    [Fact]
    public void A_vote_refused_for_an_episode_not_watched_says_what_the_service_said()
    {
        Service.On(HttpMethod.Put, VotePath, _ => new HttpResponseMessage(HttpStatusCode.Conflict)
        {
            Content = new StringContent("""{"detail":"Watch the episode before voting."}""")
        });
        var cut = ShowOpen(Open());

        Choice(cut, "Helly R.").Click();

        cut.WaitForAssertion(() => Assert.Equal(["Watch the episode before voting."], Alerts(cut)));
    }

    [Fact]
    public void A_vote_cast_after_voting_was_switched_off_says_it_is_not_available()
    {
        Service.Fails(HttpMethod.Put, VotePath, HttpStatusCode.NotFound);
        var cut = ShowOpen(Open());

        Choice(cut, "Helly R.").Click();

        cut.WaitForAssertion(() => Assert.Equal(["Voting isn't available right now."], Alerts(cut)));
        Assert.Equal(3, Choices(cut).Count);
    }

    [Fact]
    public void A_vote_cast_after_the_session_ended_says_to_sign_in_again()
    {
        Service.Fails(HttpMethod.Put, VotePath, HttpStatusCode.Unauthorized);
        var cut = ShowOpen(Open());

        Choice(cut, "Helly R.").Click();

        cut.WaitForAssertion(() => Assert.Equal(["Your session has ended. Please sign in again."], Alerts(cut)));
    }

    [Fact]
    public void Where_voting_is_off_there_is_no_section_and_it_is_asked_about_once()
    {
        var cut = Show(Three);

        cut.WaitForAssertion(() => Assert.Equal([$"GET {VotesPath}"], Service.Calls));
        Assert.Equal("", cut.Markup.Trim());
    }

    [Fact]
    public void Votes_that_can_not_be_read_leave_the_section_out_and_are_asked_for_again()
    {
        Service.Fails(HttpMethod.Get, VotesPath);
        var cut = Show(Three);
        cut.WaitForAssertion(() => Assert.Single(Service.Calls));
        Assert.Equal("", cut.Markup.Trim());

        // It asks again in a second.
        Service.Get(VotesPath, Open(null, (Helly, 1)));

        cut.WaitForAssertion(() => Assert.Equal(3, Choices(cut).Count), TimeSpan.FromSeconds(10));
    }

    [Fact]
    public void An_episode_unmarked_while_the_page_is_open_locks_again_and_hides_the_counts()
    {
        var cut = ShowOpen(Open(Helly.PersonId, (Helly, 1)));

        cut.Render(p => p.Add(x => x.Watched, false));

        Assert.Equal("Watch the episode to vote for who stood out, and to see who everyone else picked.", Text(cut.Find("p.muted")));
        Assert.Empty(cut.FindAll(".character-votes"));
    }

    [Fact]
    public void An_episode_marked_watched_while_the_page_is_open_has_its_votes_asked_for()
    {
        Service.Get(VotesPath, Open(null, (Helly, 1)));
        var cut = Show(Three, watched: false);
        Assert.Empty(Service.Calls);

        cut.Render(p => p.Add(x => x.Watched, true));

        cut.WaitForAssertion(() => Assert.Equal("Helly R. Britt Lower 100% · 1", Choices(cut)[0]));
    }

    [Fact]
    public void Another_episode_in_the_same_place_shows_nothing_of_the_last_ones_votes()
    {
        var cut = ShowOpen(Open(Helly.PersonId, (Helly, 1)));
        Service.Get($"ratings/api/v1/episodes/{Another}/character-votes", Open());

        cut.Render(p => p.Add(x => x.EpisodeId, Another));

        cut.WaitForAssertion(() => Assert.Equal("Who stood out in this one? Yours is the first vote.", Text(cut.Find("p.muted"))));
        Assert.Equal(["Mark Scout Adam Scott", "Helly R. Britt Lower", "Ricken Hale"], Choices(cut));
        Assert.Empty(cut.FindAll(".character-votes button[aria-pressed=true]"));
    }
}
