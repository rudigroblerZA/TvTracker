using Bunit;
using TvTracker.UI.Models;
using TvTracker.UI.Pages;

namespace UI.UnitTests.Pages;

/// <summary>
/// "It's complicated": the member's status with TV, and their shows under each status.
/// </summary>
public class ItsComplicatedPageTests : PageTests
{
    private const string Path = "analytics/api/v1/me/relationships";

    private IRenderedComponent<ItsComplicatedPage> Open()
    {
        SignIn();
        var cut = Render<ItsComplicatedPage>();
        cut.WaitForAssertion(() => Assert.DoesNotContain("Loading…", cut.Markup));
        return cut;
    }

    private static RelationshipGroup Group(string key, string name, int count, params string[] titles) =>
        new(key, name, "What it means.", count, titles.Select(t => new RelationshipShow(Guid.NewGuid(), t, null, $"Why {t}.", 4, 10)).ToList());

    [Fact]
    public void The_status_leads_and_each_group_lists_its_shows_with_why()
    {
        Service.Get(Path, new Relationships(true, 14, new RelationshipStatus("complicated", "It's complicated", "2 ghosted, against 1 going well."), 0.4,
            new LongestRelationship(Guid.NewGuid(), "Harbour", null, 400),
            [Group("steady", "Going steady", 1, "Harbour"), Group("ghosted", "Ghosted", 13, "Ledger", "Quarry")]));

        var cut = Open();

        var summary = cut.Find("[aria-labelledby=status-title]").TextContent;
        Assert.Contains("It's complicated", summary);
        Assert.Contains("2 ghosted, against 1 going well.", summary);
        Assert.Contains("40%", summary);
        Assert.Contains("13 months", summary);
        var ghosted = cut.Find("[aria-labelledby=group-ghosted]");
        Assert.Equal(["Ledger", "Quarry"], ghosted.QuerySelectorAll("li a").Select(a => a.TextContent));
        Assert.Contains("Why Ledger.", ghosted.TextContent);
        Assert.Contains("And 11 more.", ghosted.TextContent);
        Assert.DoesNotContain("more.", cut.Find("[aria-labelledby=group-steady]").TextContent);
    }

    [Fact]
    public void With_too_few_shows_the_groups_show_without_a_status_and_with_none_it_says_so()
    {
        Service.Get(Path, new Relationships(false, 1, null, null, null, [Group("talking", "Talking stage", 1, "Orchard")]));
        var few = Open();
        Assert.Contains("Too early to say", few.Find("[aria-labelledby=status-title]").TextContent);
        Assert.Contains("Orchard", few.Find("[aria-labelledby=group-talking]").TextContent);

        Service.Get(Path, new Relationships(false, 0, null, null, null, []));
        var none = Open();
        Assert.Contains("You're not seeing anyone.", none.Markup);
    }
}
