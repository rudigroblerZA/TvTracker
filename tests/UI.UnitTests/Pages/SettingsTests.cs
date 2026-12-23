using System.Net;
using Bunit;
using TvTracker;
using TvTracker.UI.Models;
using TvTracker.UI.Services;
using TvTracker.UI.Pages;

namespace UI.UnitTests.Pages;

/// <summary>
/// Settings: a member's profile and notification choices as the services hold them, saved back as changed; the
/// sections that flags and roles add; and the export and deletion of the account.
/// </summary>
public class SettingsTests : PageTests
{
    private const string ProfilePath = "identity/api/v1/profile";
    private const string PreferencesPath = "notifications/api/v1/preferences";
    private const string DevicesPath = "notifications/api/v1/devices";
    private const string AdminFlagsPath = "identity/api/v1/admin/flags";
    private const string ModerationPath = "ratings/api/v1/moderation";
    private const string SocialPath = "social/api/v1/me/social";

    private static readonly Profile Ann = new("ann", "Ann", "ann@example.com", null, "Africa/Johannesburg", "ZA", "en");

    private static readonly NotificationPreferences Preferences =
        new(NewEpisodes: true, NewSeasons: false, StatusChanges: true, PushEnabled: false, WebPushEnabled: false, EmailEnabled: true,
            "ann@example.com", null, null, "Africa/Johannesburg");

    /// <summary>
    /// Ann's settings, opened once her profile and notification choices are in.
    /// </summary>
    private IRenderedComponent<Settings> Open()
    {
        SignIn();
        Service.Get(ProfilePath, Ann);
        Service.Get(PreferencesPath, Preferences);
        var cut = Render<Settings>();
        cut.WaitForElement("#notifications form");
        return cut;
    }

    private static string[] Sections(IRenderedComponent<Settings> cut) => [.. cut.FindAll("section.panel").Select(s => s.Id!)];

    private static string[] Links(IRenderedComponent<Settings> cut, string section) =>
        [.. cut.FindAll($"#{section} a.settings-link").Select(a => a.GetAttribute("href")!)];

    [Fact]
    public void Signed_out_it_has_the_theme_a_way_to_sign_in_and_the_legal_links_only()
    {
        var cut = Render<Settings>();

        cut.WaitForAssertion(() => Assert.Equal(["theme", "legal"], Sections(cut)));
        Assert.DoesNotContain(Service.Calls, c => c.StartsWith("GET notifications/", StringComparison.Ordinal));
    }

    [Fact]
    public void Choosing_a_theme_keeps_it_on_the_device()
    {
        var cut = Render<Settings>();

        cut.FindAll("#theme [role=radio]").Single(b => b.TextContent == "Dark").Click();

        Assert.Equal("dark", Device.Preferences["theme"]);
        Assert.Equal("Dark", cut.Find("#theme [aria-checked=true]").TextContent);
    }

    [Fact]
    public void A_member_with_no_flags_and_no_role_has_the_sections_everyone_has_and_a_way_to_each()
    {
        var cut = Open();

        Assert.Equal(["theme", "profile", "notifications", "data", "legal"], Sections(cut));
        Assert.Equal(Sections(cut).Select(s => $"settings#{s}"), cut.FindAll(".settings-jump a").Select(a => a.GetAttribute("href")));
    }

    [Fact]
    public void The_profile_is_shown_as_saved_and_sent_back_as_changed()
    {
        var cut = Open();
        var fields = cut.FindAll("#profile form input:not([type=file])");
        Assert.Equal(["Ann", null, "Africa/Johannesburg", "ZA", "en"], fields.Select(f => f.GetAttribute("value")));
        Service.On(HttpMethod.Put, ProfilePath, _ => Service.Json(Ann with { DisplayName = "Ann B", Region = "GB" }));

        fields[0].Change("Ann B");
        cut.FindAll("#profile form input:not([type=file])")[3].Change("GB");
        cut.Find("#profile form").Submit();

        cut.WaitForAssertion(() => Assert.Equal("Profile saved.", cut.Find("[role=status]").TextContent));
        var sent = Assert.Single(Service.Sent(HttpMethod.Put, ProfilePath));
        Assert.Contains("\"displayName\":\"Ann B\"", sent);
        Assert.Contains("\"region\":\"GB\"", sent);
        Assert.Contains("\"timeZone\":\"Africa/Johannesburg\"", sent);
    }

    [Fact]
    public void A_profile_the_service_finds_wrong_says_what_to_check()
    {
        var cut = Open();
        Service.Fails(HttpMethod.Put, ProfilePath, HttpStatusCode.BadRequest);

        cut.Find("#profile form").Submit();

        cut.WaitForAssertion(() => Assert.Contains("Check the timezone", cut.Find("[role=alert]").TextContent));
        Assert.Empty(cut.FindAll("[role=status]"));
    }

    [Fact]
    public void Notification_choices_are_ticked_as_saved_and_sent_back_as_changed()
    {
        var cut = Open();
        var boxes = cut.FindAll("#notifications form input[type=checkbox]");
        Assert.Equal([true, false, true, false, false, true], boxes.Select(b => b.HasAttribute("checked")));
        Assert.Contains("(ann@example.com)", cut.Find("#notifications form").TextContent);

        boxes[1].Change(true);
        cut.Find("#notifications form").Submit();

        cut.WaitForAssertion(() => Assert.Equal("Notification settings saved.", cut.Find("[role=status]").TextContent));
        var sent = Assert.Single(Service.Sent(HttpMethod.Put, PreferencesPath));
        Assert.Contains("\"newEpisodes\":true", sent);
        Assert.Contains("\"newSeasons\":true", sent);
        Assert.Contains("\"pushEnabled\":false", sent);
    }

    [Fact]
    public void The_weekly_digest_is_offered_only_while_its_flag_is_on()
    {
        Assert.DoesNotContain("Weekly digest", Open().Find("#notifications").TextContent);
    }

    [Fact]
    public void With_its_flag_on_the_weekly_digest_can_be_previewed()
    {
        FlagsOn.Add(FeatureFlags.WeeklyDigest);
        Service.Get("notifications/api/v1/digest/preview", new { subject = "Your week in TV", sections = Array.Empty<object>() });
        var cut = Open();

        cut.FindAll("#notifications button").Single(b => b.TextContent == "Preview this week's digest").Click();

        cut.WaitForAssertion(() => Assert.Equal("Your week in TV", cut.Find(".digest-preview strong").TextContent));
        Assert.Contains("Nothing this week", cut.Find(".digest-preview").TextContent);
    }

    [Fact]
    public void Devices_receiving_notifications_are_listed_and_one_can_be_removed()
    {
        var phone = new RegisteredDevice(Guid.NewGuid(), DevicePlatform.Android, new DateTime(2026, 3, 9, 0, 0, 0, DateTimeKind.Utc));
        Service.Get(DevicesPath, new[] { phone });
        var cut = Open();
        Assert.Contains("Android · added 9 Mar 2026", cut.Find("ul.devices li").TextContent);
        Service.On(HttpMethod.Delete, $"{DevicesPath}/{phone.Id}", _ =>
        {
            Service.Get(DevicesPath, Array.Empty<RegisteredDevice>());
            return new HttpResponseMessage(HttpStatusCode.NoContent);
        });

        cut.Find("ul.devices button").Click();

        cut.WaitForAssertion(() => Assert.Empty(cut.FindAll("ul.devices")));
        Assert.Contains($"DELETE {DevicesPath}/{phone.Id}", Service.Calls);
    }

    [Fact]
    public void A_device_that_can_be_notified_offers_to_turn_it_on_and_says_when_it_wasnt()
    {
        Device.Push = new PushStatus(PushAccess.Available);
        var cut = Open();

        cut.FindAll("button").Single(b => b.TextContent == "Turn on notifications on this device").Click();

        cut.WaitForAssertion(() => Assert.Contains("Notifications weren't turned on.", cut.Find("[role=status]").TextContent));
    }

    [Fact]
    public void Sections_behind_flags_show_while_their_flags_are_on()
    {
        FlagsOn.UnionWith([FeatureFlags.Social, FeatureFlags.SpoilerShield, FeatureFlags.HistoryImport, FeatureFlags.Plans, FeatureFlags.FamilyPlan]);

        var cut = Open();

        Assert.Equal(["theme", "profile", "notifications", "social", "spoilers", "history", "plan", "data", "legal"], Sections(cut));
        Assert.Equal(["settings/plan", "settings/family"], Links(cut, "plan"));
        Assert.Equal(Sections(cut).Select(s => $"settings#{s}"), cut.FindAll(".settings-jump a").Select(a => a.GetAttribute("href")));
    }

    [Fact]
    public void Sharing_is_shown_as_social_holds_it_and_a_change_is_sent_alone()
    {
        FlagsOn.Add(FeatureFlags.Social);
        Service.Get(SocialPath, new MySocial("ann", "Ann", ShareActivity: true, 0, 0));
        Service.On(HttpMethod.Put, $"{SocialPath}/settings", _ => Service.Json(new SocialSettings(true, true)));
        var cut = Open();
        Assert.Equal([true, false], cut.FindAll("#social input").Select(b => b.HasAttribute("checked")));

        cut.FindAll("#social input")[1].Change(true);

        cut.WaitForAssertion(() => Assert.Equal([true, true], cut.FindAll("#social input").Select(b => b.HasAttribute("checked"))));
        var sent = Assert.Single(Service.Sent(HttpMethod.Put, $"{SocialPath}/settings"));
        Assert.Contains("\"private\":true", sent);
        Assert.Contains("\"shareActivity\":null", sent);
    }

    [Fact]
    public void Without_social_answering_its_choices_cant_be_changed()
    {
        FlagsOn.Add(FeatureFlags.Social);
        Service.Fails(HttpMethod.Get, SocialPath);

        var cut = Open();

        Assert.All(cut.FindAll("#social input"), box => Assert.True(box.HasAttribute("disabled")));
        Assert.Empty(cut.FindAll("[role=alert]"));
    }

    [Fact]
    public void The_spoiler_shield_is_kept_on_the_device()
    {
        FlagsOn.Add(FeatureFlags.SpoilerShield);
        var cut = Open();

        cut.Find("#spoilers input").Change(true);

        Assert.Equal("on", Device.Preferences["spoiler-shield"]);
    }

    [Fact]
    public void A_moderator_gets_the_way_to_moderation_and_none_of_the_admins()
    {
        Service.Get(ModerationPath, new { posts = Array.Empty<object>(), corrections = Array.Empty<object>(), accepted = Array.Empty<object>() });

        var cut = Open();

        Assert.Equal(["moderation"], Links(cut, "admin"));
        Assert.Contains(cut.FindAll(".settings-jump a"), a => a.GetAttribute("href") == "settings#admin");
    }

    [Fact]
    public void An_admin_gets_the_admin_pages_and_the_ops_dashboard_on_the_web_app()
    {
        Service.Get(AdminFlagsPath, Array.Empty<object>());

        var cut = Open();

        Assert.Equal(["settings/branding", "https://tv.example/ops", "settings/flags", "settings/revenue", "settings/financials"], Links(cut, "admin"));
    }

    [Fact]
    public void An_export_is_handed_to_the_device_as_a_dated_file()
    {
        Service.Get("identity/api/v1/account/export", new { profile = new { displayName = "Ann" } });
        var cut = Open();

        cut.FindAll("#data button").Single(b => b.TextContent == "Export my data").Click();

        cut.WaitForAssertion(() => Assert.Equal("Your data export is ready.", cut.Find("[role=status]").TextContent));
        var (name, content) = Assert.Single(Device.SavedFiles);
        Assert.Matches(@"^tvtracker-export-\d{8}\.json$", name);
        Assert.Contains("\"displayName\": \"Ann\"", content);
    }

    [Fact]
    public void Signing_out_is_left_to_the_host()
    {
        var cut = Open();

        cut.FindAll("#data button").Single(b => b.TextContent == "Sign out").Click();

        Assert.Equal(1, Account.SignedOut);
    }

    [Fact]
    public void An_account_is_deleted_only_once_DELETE_is_typed_and_then_signed_out()
    {
        var cut = Open();
        cut.FindAll("#data button").Single(b => b.TextContent == "Delete account…").Click();
        var delete = cut.FindAll("#data button").Single(b => b.TextContent == "Delete my account");
        Assert.True(delete.HasAttribute("disabled"));

        cut.Find("#data label input").Input("DELETE");
        cut.FindAll("#data button").Single(b => b.TextContent == "Delete my account").Click();

        cut.WaitForAssertion(() => Assert.Equal(1, Account.SignedOut));
        Assert.Contains("DELETE identity/api/v1/account", Service.Calls);
    }

    [Fact]
    public void Cancelling_the_deletion_puts_the_question_away_and_deletes_nothing()
    {
        var cut = Open();
        cut.FindAll("#data button").Single(b => b.TextContent == "Delete account…").Click();

        cut.FindAll("#data button").Single(b => b.TextContent == "Cancel").Click();

        Assert.Empty(cut.FindAll("#data label input"));
        Assert.DoesNotContain("DELETE identity/api/v1/account", Service.Calls);
    }

    [Fact]
    public void A_profile_that_cant_be_read_is_said()
    {
        SignIn();
        Service.Fails(HttpMethod.Get, ProfilePath);

        var cut = Render<Settings>();

        cut.WaitForElement("[role=alert]");
    }
}
