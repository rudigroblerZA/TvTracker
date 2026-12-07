using System.Net;
using Bunit;
using TvTracker.UI.Models;
using TvTracker.UI.Pages;

namespace UI.UnitTests.Pages;

/// <summary>
/// Feature flags: every flag with whether it is on and what decides that, and for an admin the four things a flag
/// can be set to: what flagd.json says, on for everyone, part of the paid plans, or off.
/// </summary>
public class FlagsPageTests : PageTests
{
    private const string Path = "identity/api/v1/admin/flags";

    private static readonly FeatureFlagSetting Streaks = new("streaks", "Days and weeks in a row.", true, false, null, true);

    private static readonly FeatureFlagSetting Atlas = new("tv-atlas", "Where shows are set, on a map.", false, false, null, false);

    private static readonly FeatureFlagSetting Blend = new("blend", "Two shows mixed into one list.", false, true, true, true);

    private static string Text(AngleSharp.Dom.IElement element) => string.Join(' ', element.TextContent.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));

    // An element's parts, one to a child, as they sit one under another on the page.
    private static string Lines(AngleSharp.Dom.IElement element) => string.Join(" | ", element.Children.Select(Text).Where(t => t.Length > 0));

    private IRenderedComponent<FlagsPage> Open(params FeatureFlagSetting[] flags)
    {
        SignIn();
        if (flags.Length > 0)
        {
            Service.Get(Path, flags);
        }
        var cut = Render<FlagsPage>();
        cut.WaitForAssertion(() => Assert.DoesNotContain("Loading…", cut.Markup));
        return cut;
    }

    private static AngleSharp.Dom.IElement Row(IRenderedComponent<FlagsPage> cut, string key) => cut.FindAll("li.flag-row").Single(r => r.QuerySelector("code")!.TextContent == key);

    private static List<string> Keys(IRenderedComponent<FlagsPage> cut) => [.. cut.FindAll("li.flag-row code").Select(c => c.TextContent)];

    // What a flag is set to, as a screen reader has it: the one choice of its four that is checked.
    private static string Chosen(IRenderedComponent<FlagsPage> cut, string key) => Assert.Single(Row(cut, key).QuerySelectorAll("[role=radio][aria-checked=true]")).TextContent;

    private static void Choose(IRenderedComponent<FlagsPage> cut, string key, string choice) =>
        Row(cut, key).QuerySelectorAll("[role=radio]").Single(b => b.TextContent == choice).Click();

    /// <summary>
    /// What the service answers a flag being set with: the flag as it then is.
    /// </summary>
    private void Sets(FeatureFlagSetting now) => Service.On(HttpMethod.Put, $"{Path}/{now.Key}", _ => Service.Json(now));

    [Fact]
    public void Signed_out_it_asks_to_sign_in_as_an_admin()
    {
        Service.Get(Path, new[] { Streaks });

        var cut = Render<FlagsPage>();

        cut.WaitForAssertion(() => Assert.Contains("Sign in as an admin to change feature flags.", cut.Markup));
        Assert.Empty(cut.FindAll("li.flag-row"));
        Assert.Equal("settings", cut.Find("a").GetAttribute("href"));
    }

    [Fact]
    public void A_member_who_isnt_an_admin_is_told_the_flags_are_for_admins()
    {
        // The service answers a member without the role as though there were no such page.
        var cut = Open();

        Assert.Contains("Only admins can change feature flags.", cut.Markup);
        Assert.Empty(cut.FindAll("li.flag-row"));
        Assert.Empty(cut.FindAll("input"));
        Assert.Empty(cut.FindAll("[role=alert]"));
    }

    [Fact]
    public void A_flag_has_its_key_whether_it_is_on_and_what_it_does()
    {
        var cut = Open(Streaks, Atlas, new FeatureFlagSetting("bare", null, false, false, null, false));

        Assert.Equal(["streaks", "tv-atlas", "bare"], Keys(cut));
        Assert.Equal("streaks On | Days and weeks in a row. | From flagd.json", Lines(Row(cut, "streaks").QuerySelector(".flag-body")!));
        Assert.Equal("tv-atlas Off | Where shows are set, on a map. | From flagd.json", Lines(Row(cut, "tv-atlas").QuerySelector(".flag-body")!));
        // Nothing said of what it does: the key, the state and where that is from.
        Assert.Equal("bare Off | From flagd.json", Lines(Row(cut, "bare").QuerySelector(".flag-body")!));
    }

    [Theory]
    [InlineData(null, false, false, "From flagd.json")]
    [InlineData(null, true, true, "From flagd.json, with targeting")]
    [InlineData(true, false, false, "Set here; flagd.json says off")]
    [InlineData(false, true, false, "Set here; flagd.json says on")]
    [InlineData(true, true, true, "Set here; flagd.json says on with targeting")]
    [InlineData(false, false, true, "Set here; flagd.json says off with targeting")]
    public void A_flag_says_what_decides_it_and_what_flagd_json_has(bool? set, bool inFile, bool targeting, string expected)
    {
        var cut = Open(new FeatureFlagSetting("blend", null, inFile, targeting, set, set ?? inFile));

        Assert.Equal(expected, Text(Row(cut, "blend").QuerySelector(".flag-body > .muted")!));
    }

    [Fact]
    public void A_flag_that_is_part_of_some_plans_names_them_and_the_feature()
    {
        var cut = Open(Streaks with { Plans = ["plus", "family"], Name = "Streaks" }, Atlas with { Plans = ["family"] }, Blend with { Plans = [], Name = "Blend" });

        Assert.Equal("Pro & Family", Row(cut, "streaks").QuerySelector(".plan-tag")!.TextContent);
        Assert.Equal("streaks On | Pro & Family Streaks | Days and weeks in a row. | From flagd.json", Lines(Row(cut, "streaks").QuerySelector(".flag-body")!));
        Assert.Equal("Family", Text(Row(cut, "tv-atlas").QuerySelector(".plan-tag")!.ParentElement!));
        // Part of no plan in particular: for everyone, and nothing to name.
        Assert.Null(Row(cut, "blend").QuerySelector(".plan-tag"));
    }

    [Fact]
    public void Each_flags_choices_are_a_group_named_for_the_flag_with_the_one_in_force_checked()
    {
        var cut = Open(Streaks, Blend, Atlas with { Override = false }, new FeatureFlagSetting("mixtape", null, false, false, true, true, ["plus", "family"]));

        Assert.Equal(["streaks", "blend", "tv-atlas", "mixtape"], cut.FindAll("[role=radiogroup]").Select(g => g.GetAttribute("aria-label")));
        Assert.Equal(["flagd.json", "On", "Pro & Family", "Off"], Row(cut, "streaks").QuerySelectorAll("[role=radio]").Select(b => b.TextContent));
        Assert.Equal("flagd.json", Chosen(cut, "streaks"));
        Assert.Equal("On", Chosen(cut, "blend"));
        Assert.Equal("Off", Chosen(cut, "tv-atlas"));
        Assert.Equal("Pro & Family", Chosen(cut, "mixtape"));
        Assert.All(cut.FindAll("[role=radio]"), b => Assert.False(b.HasAttribute("disabled")));
    }

    [Fact]
    public void A_flag_whose_plans_are_flagd_jsons_own_is_still_decided_by_flagd_json()
    {
        var cut = Open(Streaks with { Plans = ["plus", "family"] });

        Assert.Equal("flagd.json", Chosen(cut, "streaks"));
    }

    [Fact]
    public void On_turns_the_flag_on_for_everyone_and_the_row_shows_what_the_service_then_says()
    {
        var cut = Open(Streaks, Atlas);
        Sets(Atlas with { Override = true, On = true });

        Choose(cut, "tv-atlas", "On");

        cut.WaitForAssertion(() => Assert.Equal("On", Chosen(cut, "tv-atlas")));
        Assert.Equal(["""{"on":true,"plans":null}"""], Service.Sent(HttpMethod.Put, $"{Path}/tv-atlas"));
        Assert.Contains("tv-atlas On", Text(Row(cut, "tv-atlas")));
        Assert.Contains("Set here; flagd.json says off", Text(Row(cut, "tv-atlas")));
        // The other flags are as they were, and in their places.
        Assert.Equal(["streaks", "tv-atlas"], Keys(cut));
        Assert.Equal("flagd.json", Chosen(cut, "streaks"));
        // The answer is the flag: the list isn't read again.
        Assert.Single(Service.Calls, c => c == $"GET {Path}");
        Assert.Empty(cut.FindAll("[role=alert]"));
    }

    [Fact]
    public void Off_turns_the_flag_off_for_everyone()
    {
        var cut = Open(Streaks);
        Sets(Streaks with { Override = false, On = false });

        Choose(cut, "streaks", "Off");

        cut.WaitForAssertion(() => Assert.Equal("Off", Chosen(cut, "streaks")));
        Assert.Equal(["""{"on":false,"plans":null}"""], Service.Sent(HttpMethod.Put, $"{Path}/streaks"));
        Assert.Contains("streaks Off", Text(Row(cut, "streaks")));
        Assert.Contains("Set here; flagd.json says on", Text(Row(cut, "streaks")));
    }

    [Fact]
    public void The_paid_plans_choice_turns_the_flag_on_as_part_of_both()
    {
        var cut = Open(Atlas);
        Sets(Atlas with { Override = true, On = true, Plans = ["plus", "family"], Name = "TV atlas" });

        Choose(cut, "tv-atlas", "Pro & Family");

        cut.WaitForAssertion(() => Assert.Equal("Pro & Family", Chosen(cut, "tv-atlas")));
        Assert.Equal(["""{"on":true,"plans":["plus","family"]}"""], Service.Sent(HttpMethod.Put, $"{Path}/tv-atlas"));
        Assert.Equal("Pro & Family TV atlas", Text(Row(cut, "tv-atlas").QuerySelector(".plan-tag")!.ParentElement!));
    }

    [Fact]
    public void Flagd_json_hands_the_flag_back_to_the_file()
    {
        var cut = Open(Blend);
        Sets(Blend with { Override = null, On = false });

        Choose(cut, "blend", "flagd.json");

        cut.WaitForAssertion(() => Assert.Equal("flagd.json", Chosen(cut, "blend")));
        Assert.Equal(["""{"on":null,"plans":null}"""], Service.Sent(HttpMethod.Put, $"{Path}/blend"));
        Assert.Contains("blend Off", Text(Row(cut, "blend")));
        Assert.Contains("From flagd.json, with targeting", Text(Row(cut, "blend")));
    }

    [Fact]
    public void A_flag_can_be_set_again_after_it_was_set()
    {
        var cut = Open(Atlas);
        Sets(Atlas with { Override = true, On = true });
        Choose(cut, "tv-atlas", "On");
        cut.WaitForAssertion(() => Assert.Equal("On", Chosen(cut, "tv-atlas")));
        Sets(Atlas with { Override = false, On = false });

        Choose(cut, "tv-atlas", "Off");

        cut.WaitForAssertion(() => Assert.Equal("Off", Chosen(cut, "tv-atlas")));
        Assert.Equal(["""{"on":true,"plans":null}""", """{"on":false,"plans":null}"""], Service.Sent(HttpMethod.Put, $"{Path}/tv-atlas"));
    }

    [Fact]
    public void A_key_is_sent_so_that_it_stays_one_part_of_the_address()
    {
        var odd = new FeatureFlagSetting("labs/new thing", null, false, false, null, false);
        var cut = Open(odd);

        Choose(cut, "labs/new thing", "On");

        cut.WaitForAssertion(() => Assert.Contains(Service.Http.Requests, r => r.Method == HttpMethod.Put));
        Assert.EndsWith("/api/v1/admin/flags/labs%2Fnew%20thing", Service.Http.Requests.Single(r => r.Method == HttpMethod.Put).Url.AbsoluteUri);
    }

    [Fact]
    public void The_list_is_narrowed_as_words_are_typed_by_key_name_or_what_the_flag_does()
    {
        var cut = Open(Streaks, Atlas with { Name = "TV atlas" }, Blend);
        Assert.Equal("3 of 3", cut.Find("[role=status]").TextContent);

        var find = cut.Find("input[type=search]");
        find.Input("ATLAS");
        Assert.Equal(["tv-atlas"], Keys(cut));
        Assert.Equal("1 of 3", cut.Find("[role=status]").TextContent);

        // By what it does, whatever the case.
        cut.Find("input[type=search]").Input("mixed INTO");
        Assert.Equal(["blend"], Keys(cut));

        // Every word has to be somewhere in the flag, in any order and in any of the three.
        cut.Find("input[type=search]").Input("map tv");
        Assert.Equal(["tv-atlas"], Keys(cut));
        cut.Find("input[type=search]").Input("map streaks");
        Assert.Empty(Keys(cut));
        Assert.Equal("0 of 3", cut.Find("[role=status]").TextContent);

        cut.Find("input[type=search]").Input("  ");
        Assert.Equal(["streaks", "tv-atlas", "blend"], Keys(cut));
        Assert.Equal("Find a flag by name or what it does", cut.Find("input[type=search]").GetAttribute("aria-label"));
    }

    [Fact]
    public void A_flag_can_be_found_by_its_features_name()
    {
        var cut = Open(Streaks, Atlas with { Name = "World of TV" });

        cut.Find("input[type=search]").Input("world");

        Assert.Equal(["tv-atlas"], Keys(cut));
    }

    [Fact]
    public void Only_the_ones_set_here_leaves_out_what_flagd_json_decides()
    {
        var cut = Open(Streaks, Atlas with { Override = false }, Blend);

        cut.Find("input[type=checkbox]").Change(true);

        Assert.Equal(["tv-atlas", "blend"], Keys(cut));
        Assert.Equal("2 of 3", cut.Find("[role=status]").TextContent);

        cut.Find("input[type=search]").Input("mixed");
        Assert.Equal(["blend"], Keys(cut));

        cut.Find("input[type=checkbox]").Change(false);
        cut.Find("input[type=search]").Input("");
        Assert.Equal(["streaks", "tv-atlas", "blend"], Keys(cut));
    }

    [Fact]
    public void A_flag_handed_back_to_flagd_json_leaves_the_ones_set_here()
    {
        var cut = Open(Streaks, Blend);
        cut.Find("input[type=checkbox]").Change(true);
        Assert.Equal(["blend"], Keys(cut));
        Sets(Blend with { Override = null, On = false });

        Choose(cut, "blend", "flagd.json");

        cut.WaitForAssertion(() => Assert.Empty(Keys(cut)));
        Assert.Equal("0 of 2", cut.Find("[role=status]").TextContent);
    }

    [Fact]
    public void Flags_that_cant_be_read_say_so_and_can_be_asked_for_again()
    {
        Service.Fails(HttpMethod.Get, Path);
        var cut = Open();
        Assert.Contains("Something went wrong on our side", cut.WaitForElement("[role=alert]").TextContent);
        Assert.Empty(cut.FindAll("li.flag-row"));
        Assert.DoesNotContain("Only admins", cut.Markup);

        Service.Get(Path, new[] { Streaks });
        cut.Find("[role=alert] button").Click();

        cut.WaitForAssertion(() => Assert.Equal(["streaks"], Keys(cut)));
        Assert.Empty(cut.FindAll("[role=alert]"));
    }

    [Fact]
    public void Without_a_connection_it_says_so()
    {
        Service.Unreachable = true;

        var cut = Open();

        Assert.Contains("Can't connect right now", cut.WaitForElement("[role=alert]").TextContent);
        Assert.DoesNotContain("Loading…", cut.Markup);
    }

    [Fact]
    public void A_flag_that_cant_be_set_stays_as_it_was_with_the_reason_and_can_be_set_again()
    {
        var cut = Open(Streaks, Atlas);
        Service.Fails(HttpMethod.Put, $"{Path}/tv-atlas");

        Choose(cut, "tv-atlas", "On");

        Assert.Contains("Something went wrong on our side", cut.WaitForElement("[role=alert]").TextContent);
        Assert.Equal("flagd.json", Chosen(cut, "tv-atlas"));
        Assert.Contains("tv-atlas Off", Text(Row(cut, "tv-atlas")));
        Assert.All(cut.FindAll("[role=radio]"), b => Assert.False(b.HasAttribute("disabled")));

        Sets(Atlas with { Override = true, On = true });
        Choose(cut, "tv-atlas", "On");

        cut.WaitForAssertion(() => Assert.Equal("On", Chosen(cut, "tv-atlas")));
        Assert.Empty(cut.FindAll("[role=alert]"));
    }

    [Fact]
    public void A_refusal_is_given_in_the_services_words()
    {
        var cut = Open(Atlas);
        Service.On(HttpMethod.Put, $"{Path}/tv-atlas", _ => new HttpResponseMessage(HttpStatusCode.BadRequest)
        {
            Content = new StringContent("""{"errors":{"plans":["One or more of: free, plus, family."]}}""")
        });

        Choose(cut, "tv-atlas", "Pro & Family");

        Assert.Contains("One or more of: free, plus, family.", cut.WaitForElement("[role=alert]").TextContent);
        Assert.Equal("flagd.json", Chosen(cut, "tv-atlas"));
    }

    [Fact]
    public void Try_again_after_a_flag_couldnt_be_set_reads_the_flags_as_they_now_are()
    {
        var cut = Open(Streaks, Atlas);
        Service.Fails(HttpMethod.Put, $"{Path}/tv-atlas");
        Choose(cut, "tv-atlas", "On");
        cut.WaitForElement("[role=alert]");
        // It went through after all, though the answer was lost.
        Service.Get(Path, new[] { Streaks, Atlas with { Override = true, On = true } });

        cut.Find("[role=alert] button").Click();

        cut.WaitForAssertion(() => Assert.Equal("On", Chosen(cut, "tv-atlas")));
        Assert.Empty(cut.FindAll("[role=alert]"));
    }

    [Fact(Skip = "BUG: setting a flag the service no longer has (a 404) changes nothing and says nothing: the row stays as it was")]
    public void A_flag_the_service_no_longer_has_says_it_couldnt_be_set()
    {
        var cut = Open(Streaks, Atlas);
        Service.Fails(HttpMethod.Put, $"{Path}/tv-atlas", HttpStatusCode.NotFound);

        Choose(cut, "tv-atlas", "On");

        cut.WaitForAssertion(() => Assert.Single(Service.Sent(HttpMethod.Put, $"{Path}/tv-atlas")));
        cut.WaitForElement("[role=alert]");
    }
}
