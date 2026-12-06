using System.Globalization;
using Bunit;
using TvTracker.UI.Models;
using TvTracker.UI.Pages;

namespace UI.UnitTests.Pages;

/// <summary>
/// Birthdays: the actors born on a day, and the member's own birthday twins, whose day is kept on the device.
/// </summary>
public class BirthdaysPageTests : PageTests
{
    private const string Path = "catalog/api/v1/birthdays";

    private static readonly DateOnly Today = DateOnly.FromDateTime(DateTime.UtcNow);

    private static readonly Guid Show = Guid.NewGuid();

    private static Birthday Person(string name, int born, int turns, bool round = false, int? died = null, string? character = "Beth", int shows = 1) =>
        new(Guid.NewGuid(), name, null, new DateOnly(born, Today.Month, 1), died is { } year ? new DateOnly(year, 1, 1) : null, turns, round,
            new BirthdayRole(Show, "Yellowstone", null, character), shows);

    private IRenderedComponent<BirthdaysPage> Open()
    {
        var cut = Render<BirthdaysPage>();
        cut.WaitForAssertion(() => Assert.Contains($"GET {Path}", Service.Calls));
        return cut;
    }

    [Fact]
    public void Todays_birthdays_say_what_each_turns_and_what_they_are_known_for()
    {
        Service.Get(Path, new Birthdays(Today, [Person("Kelly Reilly", 1986, 40, round: true, shows: 3), Person("Dabney Coleman", 1932, 94, died: 2024, character: null)]));

        var cut = Open();

        Assert.Equal("Born today", cut.WaitForElement("#day-title").TextContent);
        var people = cut.FindAll(".name-list li");
        Assert.Contains("turns 40, a round one · born 1986", people[0].TextContent);
        Assert.Contains("Beth in Yellowstone and 2 more", people[0].TextContent.ReplaceLineEndings(" "));
        Assert.Contains("born 1932, died 2024; would have turned 94", people[1].TextContent);
        Assert.DoesNotContain(" in Yellowstone", people[1].TextContent);
        Assert.Equal($"date={Today:yyyy-MM-dd}", Service.Queries(Path).Single());
    }

    [Fact]
    public void A_day_nobody_was_born_on_says_so()
    {
        Service.Get(Path, new Birthdays(Today, []));

        var cut = Open();

        Assert.Contains("Nobody in the catalog was born on that day.", cut.WaitForElement("section").TextContent);
    }

    [Fact]
    public void Another_day_is_asked_for_by_its_date_and_offers_the_way_back_to_today()
    {
        // The day before, or after on 1 January, so it is a day of this year either way.
        var other = Today.DayOfYear > 1 ? Today.AddDays(-1) : Today.AddDays(1);
        Service.Get(Path, new Birthdays(Today, []));
        var cut = Open();
        Assert.DoesNotContain("Today", cut.Find("form").TextContent);

        Service.Get(Path, new Birthdays(other, [Person("Kelly Reilly", 1986, 40)]));
        cut.Find("#day").Change(other.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture));
        cut.Find("form").Submit();

        cut.WaitForAssertion(() => Assert.Equal($"Born on {other:d MMMM}", cut.Find("#day-title").TextContent));
        Assert.Contains(other < Today ? "turned 40" : "turns 40", cut.Find(".name-list").TextContent);
        Assert.Equal($"date={other:yyyy-MM-dd}", Service.Queries(Path)[^1]);
        Assert.Contains("Today", cut.Find("form").TextContent);
    }

    [Fact]
    public void A_birthday_given_is_kept_on_the_device_and_finds_who_shares_it()
    {
        Service.Get(Path, new Birthdays(Today, []));
        var cut = Open();
        Assert.True(cut.Find("#twins-title ~ .chips button").HasAttribute("disabled"));

        Service.Get(Path, new Birthdays(new DateOnly(Today.Year, 3, 9), [Person("Oscar Isaac", 1979, 47)]));
        cut.Find("select[aria-label=Month]").Change("3");
        cut.Find("select[aria-label=Day]").Change("9");
        cut.Find("#twins-title ~ .chips button").Click();

        cut.WaitForAssertion(() => Assert.Contains("Oscar Isaac", cut.Markup));
        Assert.Equal("03-09", Device.Preferences["birthdays:mine"]);
        Assert.Equal($"date={Today.Year}-03-09", Service.Queries(Path)[^1]);

        cut.Find("button.btn-quiet").Click();

        Assert.DoesNotContain("Oscar Isaac", cut.Markup);
        Assert.False(Device.Preferences.ContainsKey("birthdays:mine"));
    }

    [Fact]
    public void A_birthday_kept_earlier_shows_its_twins_without_asking_again()
    {
        Device.Preferences["birthdays:mine"] = "03-09";
        Service.Get(Path, new Birthdays(Today, [Person("Oscar Isaac", 1979, 47)]));

        var cut = Open();

        cut.WaitForAssertion(() => Assert.Equal(2, Service.Queries(Path).Count));
        Assert.Equal($"date={Today.Year}-03-09", Service.Queries(Path)[1]);
        Assert.Equal("3", cut.Find("select[aria-label=Month]").GetAttribute("value"));
    }

    [Fact]
    public void A_day_the_month_doesnt_have_is_refused_and_nothing_is_kept()
    {
        Service.Get(Path, new Birthdays(Today, []));
        var cut = Open();

        cut.Find("select[aria-label=Month]").Change("2");
        cut.Find("select[aria-label=Day]").Change("30");
        cut.Find("#twins-title ~ .chips button").Click();

        Assert.Contains("That day doesn't exist in that month.", cut.Markup);
        Assert.Empty(Device.Preferences);
    }

    [Fact]
    public void Birthdays_that_cant_be_read_say_so()
    {
        Service.Fails(HttpMethod.Get, Path);

        var cut = Open();

        cut.WaitForElement("[role=alert]");
        Assert.Empty(cut.FindAll("#day-title"));
    }
}
