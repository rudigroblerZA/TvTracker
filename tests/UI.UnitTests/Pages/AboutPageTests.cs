using Bunit;
using Microsoft.Extensions.DependencyInjection;
using TvTracker.UI.Models;
using TvTracker.UI.Pages;
using TvTracker.UI.Services;

namespace UI.UnitTests.Pages;

/// <summary>
/// The About page: the app's name, the build, and under a name of its own a credit to the software it runs on.
/// The tests' app is called Couch Club.
/// </summary>
public class AboutPageTests : PageTests
{
    private Branding Brand => Services.GetRequiredService<Branding>();

    private void Built(string version, string? build) => Services.AddSingleton(new BuildInfo(version, build));

    [Fact]
    public void It_names_the_app_and_its_version_and_build()
    {
        Built("1.4", "417");

        var cut = Render<AboutPage>();

        Assert.Equal("Couch Club", cut.Find("h1").TextContent);
        Assert.Equal("1.4", cut.Find("#about-version").TextContent);
        Assert.Equal("417", cut.Find("#about-build").TextContent);
    }

    [Fact]
    public void A_build_that_doesnt_say_which_it_is_shows_the_version_alone()
    {
        Built("1.0.0", null);

        var cut = Render<AboutPage>();

        Assert.Equal("1.0.0", cut.Find("#about-version").TextContent);
        Assert.Empty(cut.FindAll("#about-build"));
    }

    [Fact]
    public void Under_a_name_of_its_own_it_says_what_it_runs_on()
    {
        var cut = Render<AboutPage>();

        Assert.Equal("Powered by TV Tracker", cut.Find("#powered-by").TextContent);
    }

    [Theory]
    [InlineData("TV Tracker")]
    [InlineData("TvTracker")]
    public void Under_the_products_own_name_there_is_nothing_to_credit(string name)
    {
        Brand.Apply(new BrandingSettings(AppName: name), DateTimeOffset.UnixEpoch);

        var cut = Render<AboutPage>();

        Assert.Equal(name, cut.Find("h1").TextContent);
        Assert.Empty(cut.FindAll("#powered-by"));
    }

    [Fact]
    public void It_says_who_runs_the_app_when_that_is_someone_elses_name()
    {
        Brand.Apply(new BrandingSettings(Operator: "Example Media"), DateTimeOffset.UnixEpoch);

        var cut = Render<AboutPage>();

        Assert.Contains("Run by Example Media", cut.Markup, StringComparison.Ordinal);
    }

    [Fact]
    public void It_links_the_privacy_policy_and_the_terms() =>
        Assert.Equal(["privacy", "terms"], Render<AboutPage>().FindAll(".legal-links a").Select(a => a.GetAttribute("href")));

    [Fact]
    public void The_headers_mark_is_the_TV_in_its_own_colours_until_an_accent_colour_is_set()
    {
        Assert.DoesNotContain("brand-tinted", Layout().Find(".app-header a.brand").ClassName);

        // As just loaded, so the layout doesn't ask Identity for the settings again.
        Brand.Apply(new BrandingSettings(AccentColor: "#0f766e"), Services.GetRequiredService<TimeProvider>().GetUtcNow());

        // Then it is the TV's outline in that colour (app.css), so it doesn't sit orange beside teal links.
        Assert.Contains("brand-tinted", Layout().Find(".app-header a.brand").ClassName);
    }
}
