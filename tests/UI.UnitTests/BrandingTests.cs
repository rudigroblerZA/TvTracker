using TvTracker.UI.Models;
using TvTracker.UI.Services;

namespace UI.UnitTests;

/// <summary>
/// What the pages show for the app's name and the company: Settings' values over the ones the app was started with.
/// </summary>
public class BrandingTests
{
    private static readonly DateTimeOffset Now = new(2026, 11, 14, 9, 0, 0, TimeSpan.Zero);

    [Fact]
    public void With_nothing_in_Settings_the_configured_values_show()
    {
        var brand = new Branding("Couch Club", "Example Media", "hello@example.org", governingLaw: "South Africa");

        Assert.Equal(("Couch Club", "Example Media", "hello@example.org", "South Africa"),
            (brand.AppName, brand.Operator, brand.ContactEmail, brand.GoverningLaw));
        Assert.Null(brand.AccentColor);
        Assert.Null(brand.LoadedAt);
    }

    [Fact]
    public void Settings_win_field_by_field_and_an_empty_one_keeps_the_configured_value()
    {
        var brand = new Branding("Couch Club", "Example Media", "hello@example.org");
        var changes = 0;
        brand.Changed += () => changes++;

        brand.Apply(new BrandingSettings(AppName: "Sofa Society", AccentColor: "#0f766e", ContactEmail: "  "), Now);

        Assert.Equal(("Sofa Society", "#0f766e", "Example Media", "hello@example.org"),
            (brand.AppName, brand.AccentColor, brand.Operator, brand.ContactEmail));
        Assert.Equal(Now, brand.LoadedAt);
        Assert.Equal(1, changes);

        // The same values again change nothing, so nothing is told to redraw.
        brand.Apply(new BrandingSettings(AppName: "Sofa Society", AccentColor: "#0f766e", ContactEmail: "  "), Now.AddMinutes(1));
        Assert.Equal(1, changes);
    }

    [Fact]
    public void Clearing_Settings_goes_back_to_what_the_app_was_started_with()
    {
        var brand = new Branding("Couch Club");
        brand.Apply(new BrandingSettings(AppName: "Sofa Society", Operator: "Example Media"), Now);

        brand.Apply(null, Now.AddMinutes(2));

        // With no operator anywhere, the app's own name stands in.
        Assert.Equal(("Couch Club", "Couch Club"), (brand.AppName, brand.Operator));
    }

    [Theory]
    [InlineData(null, false)]
    [InlineData("TV Tracker", false)]
    [InlineData("TvTracker", false)]
    [InlineData(" tv-tracker ", false)]
    [InlineData("Couch Club", true)]
    [InlineData("TV Tracker Pro", true)]
    public void A_name_other_than_the_products_is_a_white_label(string? name, bool whiteLabel) =>
        Assert.Equal(whiteLabel, new Branding(name).IsWhiteLabel);

    [Fact]
    public void A_name_set_in_Settings_makes_it_a_white_label_and_taking_it_away_undoes_that()
    {
        var brand = new Branding();

        brand.Apply(new BrandingSettings(AppName: "Sofa Society"), Now);
        Assert.True(brand.IsWhiteLabel);

        brand.Apply(null, Now);
        Assert.False(brand.IsWhiteLabel);
    }

    [Theory]
    // As the SDK writes it in a checkout: the commit, cut to the seven git shows.
    [InlineData("1.0.0+68d07348fa67b140e7909ba32e96158cc34448dc", "1.0.0", "68d0734")]
    [InlineData("2.3.1-beta.2+ABCDEF0123", "2.3.1-beta.2", "ABCDEF0")]
    // A build number someone passed, kept whole.
    [InlineData("1.2+build.417", "1.2", "build.417")]
    [InlineData("1.2+417", "1.2", "417")]
    // Built outside a checkout: no build to name.
    [InlineData("1.0.0", "1.0.0", null)]
    [InlineData("1.0.0+", "1.0.0", null)]
    [InlineData("  ", "0.0", null)]
    [InlineData(null, "0.0", null)]
    public void The_build_is_read_from_the_assemblys_version(string? informational, string version, string? build) =>
        Assert.Equal(new BuildInfo(version, build), BuildInfo.Parse(informational));

    [Fact]
    public void With_no_assembly_to_ask_the_build_is_unknown() => Assert.Equal(new BuildInfo("0.0", null), BuildInfo.Of(null));
}
