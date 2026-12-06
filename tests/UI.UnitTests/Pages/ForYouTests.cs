using System.Net;
using Bunit;
using TvTracker.UI.Models;
using TvTracker.UI.Pages;

namespace UI.UnitTests.Pages;

/// <summary>
/// For you: a member's picks, and "Not interested", which takes a pick away at once and puts it back where it was
/// when the dismissal doesn't get through.
/// </summary>
public class ForYouTests : PageTests
{
    private const string PicksPath = "recommendations/api/v1/for-you";

    private static readonly Guid Severance = Guid.NewGuid(), Dark = Guid.NewGuid(), Andor = Guid.NewGuid();

    private static string DismissPath(Guid show) => $"recommendations/api/v1/dismissals/{show}";

    private IRenderedComponent<ForYou> Open()
    {
        SignIn();
        Service.Get(PicksPath, new[]
        {
            new RecommendedShow(Severance, "Severance", null, 0.9, "Because you follow Dark"),
            new RecommendedShow(Dark, "Dark", null, 0.8, "Popular with people like you"),
            new RecommendedShow(Andor, "Andor", null, 0.7, "Because you rated Rogue One"),
        });
        var cut = Render<ForYou>();
        cut.WaitForAssertion(() => Assert.Equal(3, cut.FindAll(".card-with-action").Count));
        return cut;
    }

    [Fact]
    public void Not_interested_takes_the_pick_away_and_tells_the_service()
    {
        Service.On(HttpMethod.Post, DismissPath(Dark), _ => new HttpResponseMessage(HttpStatusCode.NoContent));
        var cut = Open();

        cut.FindAll(".card-with-action button")[1].Click();

        cut.WaitForAssertion(() => Assert.Contains($"POST {DismissPath(Dark)}", Service.Calls));
        cut.WaitForAssertion(() => Assert.Equal(2, cut.FindAll(".card-with-action").Count));
        Assert.DoesNotContain("Popular with people like you", cut.Markup);
        Assert.Empty(cut.FindAll("[role=alert]"));
    }

    [Fact]
    public void A_dismissal_that_doesnt_get_through_puts_the_pick_back_where_it_was_and_says_why()
    {
        Service.Fails(HttpMethod.Post, DismissPath(Dark));
        var cut = Open();

        cut.FindAll(".card-with-action button")[1].Click();

        cut.WaitForElement("[role=alert]");
        var reasons = cut.FindAll(".card-with-action").Select(card => card.TextContent).ToList();
        Assert.Equal(3, reasons.Count);
        Assert.Contains("Because you follow Dark", reasons[0]);
        Assert.Contains("Popular with people like you", reasons[1]);
        Assert.Contains("Because you rated Rogue One", reasons[2]);
    }
}
