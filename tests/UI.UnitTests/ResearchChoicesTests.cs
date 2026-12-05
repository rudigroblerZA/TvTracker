using TvTracker.UI.Models;
using TvTracker.UI.Services;

namespace UI.UnitTests;

/// <summary>
/// What is chosen for each fact of a show being researched: where each starts, what survives the facts being read
/// again, and what is sent on save.
/// </summary>
public class ResearchChoicesTests
{
    private static readonly Guid Wikipedia = Guid.NewGuid();

    private static ResearchFactOption Option(string value, string origin, Guid? source = null) => new(value, origin, source, source is null ? null : "Wikipedia");

    private static ResearchFact Fact(string key, string? catalogField, params ResearchFactOption[] options) => new(key, key, "text", catalogField, null, null, options);

    private static ResearchChoices Taken(params ResearchFact[] facts)
    {
        var choices = new ResearchChoices();
        choices.Take(facts, reset: true);
        return choices;
    }

    [Fact]
    public void A_fact_starts_at_its_saved_value_else_the_first_sources()
    {
        var saved = Fact("creator", null, Option("A source's", "source", Wikipedia), Option("The saved one", "saved"));
        var unsaved = Fact("awards", null, Option("A source's", "source", Wikipedia), Option("Another's", "source"));

        var choices = Taken(saved, unsaved);

        Assert.Equal(("option", "The saved one"), (choices["creator"].Mode, choices["creator"].Value));
        Assert.Equal(("option", "A source's"), (choices["awards"].Mode, choices["awards"].Value));
    }

    [Fact]
    public void A_fact_that_would_override_the_catalog_starts_left_out_unless_one_was_saved()
    {
        var network = Fact("network", "Network", Option("HBO", "source", Wikipedia), Option("Max", "catalog"));
        var premiere = Fact("premiere", "Premiered", Option("2019", "saved"), Option("2020", "catalog"));

        var choices = Taken(network, premiere);

        Assert.Equal("none", choices["network"].Mode);
        Assert.Equal("2019", choices["premiere"].Value);
        Assert.Equal(["premiere"], choices.Picked([network, premiere]).Select(f => f.Key));
    }

    [Fact]
    public void A_pick_is_kept_by_its_value_when_the_options_change_and_falls_back_when_it_is_gone()
    {
        var fact = Fact("creator", null, Option("First", "source"), Option("Second", "source"));
        var choices = Taken(fact);
        choices.Choose(fact, "option", 1);

        choices.Take([Fact("creator", null, Option("New", "source"), Option("First", "source"), Option("Second", "source"))], reset: false);
        Assert.Equal((2, "Second"), (choices["creator"].Option, choices["creator"].Value));

        choices.Take([Fact("creator", null, Option("New", "source"))], reset: false);
        Assert.Equal((0, "New", false), (choices["creator"].Option, choices["creator"].Value, choices["creator"].Chosen));
    }

    [Fact]
    public void A_default_isnt_kept_and_a_reset_forgets_every_pick()
    {
        var fact = Fact("creator", null, Option("First", "source"), Option("Second", "source"));
        var choices = Taken(fact);

        choices.Take([Fact("creator", null, Option("Second", "source"), Option("First", "source"))], reset: false);
        Assert.Equal("Second", choices["creator"].Value);

        choices.Choose(fact, "none", 0);
        choices.Take([fact], reset: true);
        Assert.Equal(("option", "First"), (choices["creator"].Mode, choices["creator"].Value));
    }

    [Fact]
    public void Typing_starts_from_the_first_value_and_is_sent_trimmed_without_a_source_and_not_at_all_when_empty()
    {
        var creator = Fact("creator", null, Option("Taylor Sheridan", "source", Wikipedia));
        var awards = Fact("awards", null);
        var choices = Taken(creator, awards);

        choices.Choose(creator, "custom", 0);
        Assert.Equal("Taylor Sheridan", choices["creator"].Custom);
        choices["creator"].Custom = "  Taylor Sheridan and Christian Wallace ";
        choices.Choose(awards, "custom", 0);

        Assert.Equal([new ResearchFactChoice("creator", "Taylor Sheridan and Christian Wallace", null)], choices.Picked([creator, awards]));
    }

    [Fact]
    public void A_picked_value_is_sent_with_the_source_it_came_from()
    {
        var creator = Fact("creator", null, Option("Taylor Sheridan", "source", Wikipedia));

        Assert.Equal([new ResearchFactChoice("creator", "Taylor Sheridan", Wikipedia)], Taken(creator).Picked([creator]));
    }
}
