using System.Net;
using AngleSharp.Dom;
using Bunit;
using TvTracker;
using TvTracker.UI.Components;
using TvTracker.UI.Models;
using TvTracker.UI.Services;
using UI.UnitTests.Pages;

namespace UI.UnitTests.Components;

/// <summary>
/// Settings' notifications: what a member is told about and how, the weekly digest and its preview, quiet hours,
/// and the devices that receive them. What became of a change is said through the status the Settings page gives
/// its sections, which is what these read.
/// </summary>
public class NotificationSettingsTests : PageTests
{
    private const string PreferencesPath = "notifications/api/v1/preferences";
    private const string DevicesPath = "notifications/api/v1/devices";
    private const string TestPath = "notifications/api/v1/test";
    private const string PreviewPath = "notifications/api/v1/digest/preview";
    private const string Failed = "Something went wrong on our side. Please try again.";
    private const string Unread = "Your notification settings couldn't be read just now. Try again";

    private static readonly NotificationPreferences Saved =
        new(NewEpisodes: true, NewSeasons: false, StatusChanges: true, PushEnabled: false, WebPushEnabled: true, EmailEnabled: true,
            "ann@example.com", null, null, "Africa/Johannesburg");

    private static readonly RegisteredDevice Handset = new(Guid.Parse("d0000000-0000-0000-0000-000000000001"), DevicePlatform.Android, new DateTime(2026, 3, 9, 0, 0, 0, DateTimeKind.Utc));
    private static readonly RegisteredDevice Browser = new(Guid.Parse("d0000000-0000-0000-0000-000000000002"), DevicePlatform.Web, new DateTime(2026, 11, 21, 0, 0, 0, DateTimeKind.Utc));

    /// <summary>
    /// What the Settings page would say at its top.
    /// </summary>
    private readonly SettingsStatus status = new();

    private IRenderedComponent<NotificationSettings> Show() => Render<NotificationSettings>(p => p.AddCascadingValue(status));

    /// <summary>
    /// The section for a member whose choices are <paramref name="preferences"/>, once they are in.
    /// </summary>
    private IRenderedComponent<NotificationSettings> Open(NotificationPreferences? preferences = null)
    {
        Service.Get(PreferencesPath, preferences ?? Saved);
        var cut = Show();
        cut.WaitForElement("form");
        return cut;
    }

    /// <summary>
    /// The box or list a label is for, found by how the label starts.
    /// </summary>
    private static IElement Field(IRenderedComponent<NotificationSettings> cut, string label) =>
        cut.FindAll("label").Single(l => Text(l).StartsWith(label, StringComparison.Ordinal)).QuerySelector("input, select")!;

    private static bool Ticked(IRenderedComponent<NotificationSettings> cut, string label) => Field(cut, label).HasAttribute("checked");

    private static IElement Button(IRenderedComponent<NotificationSettings> cut, string says) =>
        cut.FindAll("button").Single(b => Text(b) == says);

    private string SentAfterSaving(IRenderedComponent<NotificationSettings> cut)
    {
        cut.Find("form").Submit();
        cut.WaitForAssertion(() => Assert.Equal("Notification settings saved.", status.Saved));
        return Service.Sent(HttpMethod.Put, PreferencesPath)[^1];
    }

    [Fact]
    public void The_choices_are_ticked_as_the_service_holds_them()
    {
        var cut = Open();

        Assert.True(Ticked(cut, "New episodes of shows I follow"));
        Assert.False(Ticked(cut, "New seasons"));
        Assert.True(Ticked(cut, "Renewals, cancellations and endings"));
        Assert.False(Ticked(cut, "Phone notifications"));
        Assert.True(Ticked(cut, "Browser notifications"));
        Assert.True(Ticked(cut, "Email"));
        Assert.Equal(["Tell me about", "Send them by", "Quiet hours"], Texts(cut, "legend"));
        Assert.Null(status.Error);
    }

    [Fact]
    public void Email_names_the_address_it_goes_to_when_the_account_has_one()
    {
        var cut = Open();

        Assert.Contains("Email (ann@example.com)", Texts(cut, "label"));
    }

    [Fact]
    public void Email_without_an_address_on_the_account_names_none()
    {
        var cut = Open(Saved with { Email = null });

        Assert.Contains("Email", Texts(cut, "label"));
    }

    [Fact]
    public void Saving_sends_every_choice_as_it_stands_and_says_it_is_saved()
    {
        var cut = Open();
        Field(cut, "New seasons").Change(true);
        Field(cut, "Email").Change(false);

        var sent = SentAfterSaving(cut);

        Assert.Equal("""{"newEpisodes":true,"newSeasons":true,"statusChanges":true,"pushEnabled":false,"webPushEnabled":true,"emailEnabled":false,"quietHoursStart":null,"quietHoursEnd":null,"weeklyDigest":false,"digestDay":0,"digestHour":9,"seasonVerdicts":true}""", sent);
        Assert.Null(status.Error);
        Assert.True(Ticked(cut, "New seasons"));
    }

    [Fact]
    public void A_save_the_service_fails_says_so_and_can_be_made_again()
    {
        Service.Fails(HttpMethod.Put, PreferencesPath);
        var cut = Open();
        Field(cut, "New seasons").Change(true);

        cut.Find("form").Submit();

        cut.WaitForAssertion(() => Assert.Equal(Failed, status.Error));
        Assert.Null(status.Saved);
        // What was chosen is still chosen.
        Assert.True(Ticked(cut, "New seasons"));

        Service.On(HttpMethod.Put, PreferencesPath, _ => Service.Json(Saved with { NewSeasons = true }));
        cut.Find("form").Submit();

        cut.WaitForAssertion(() => Assert.Equal("Notification settings saved.", status.Saved));
        Assert.Null(status.Error);
        Assert.Equal(2, Service.Sent(HttpMethod.Put, PreferencesPath).Count);
    }

    [Fact]
    public void A_save_after_the_session_ended_says_to_sign_in_again()
    {
        Service.Fails(HttpMethod.Put, PreferencesPath, HttpStatusCode.Unauthorized);
        var cut = Open();

        cut.Find("form").Submit();

        cut.WaitForAssertion(() => Assert.Equal("Your session has ended. Please sign in again.", status.Error));
    }

    [Fact]
    public void Quiet_hours_are_shown_as_saved_and_sent_as_changed()
    {
        var cut = Open(Saved with { QuietHoursStart = new TimeOnly(22, 0), QuietHoursEnd = new TimeOnly(7, 30) });
        Assert.Equal("22:00:00", Field(cut, "From").GetAttribute("value"));
        Assert.Equal("07:30:00", Field(cut, "to").GetAttribute("value"));

        Field(cut, "From").Change("23:15:00");
        var sent = SentAfterSaving(cut);

        Assert.Contains("\"quietHoursStart\":\"23:15:00\",\"quietHoursEnd\":\"07:30:00\"", sent, StringComparison.Ordinal);
    }

    [Fact]
    public void Quiet_hours_left_empty_are_sent_as_off()
    {
        var cut = Open(Saved with { QuietHoursStart = new TimeOnly(22, 0), QuietHoursEnd = new TimeOnly(7, 30) });

        Field(cut, "From").Change("");
        Field(cut, "to").Change("");
        var sent = SentAfterSaving(cut);

        Assert.Contains("\"quietHoursStart\":null,\"quietHoursEnd\":null", sent, StringComparison.Ordinal);
    }

    [Fact]
    public void How_a_season_did_is_a_choice_only_while_season_verdicts_are_on()
    {
        Assert.DoesNotContain("How a season did, once it ends", Texts(Open(), "label"));
    }

    [Fact]
    public void With_season_verdicts_on_the_choice_is_shown_as_saved_and_sent_as_changed()
    {
        FlagsOn.Add(FeatureFlags.SeasonVerdict);
        var cut = Open(Saved with { SeasonVerdicts = false });
        cut.WaitForAssertion(() => Assert.False(Ticked(cut, "How a season did, once it ends")));

        Field(cut, "How a season did, once it ends").Change(true);
        var sent = SentAfterSaving(cut);

        Assert.Contains("\"seasonVerdicts\":true", sent, StringComparison.Ordinal);
    }

    [Fact]
    public void The_weekly_digest_is_offered_only_while_it_is_on()
    {
        var cut = Open();

        Assert.DoesNotContain("Weekly digest", Texts(cut, "legend"));
        Assert.DoesNotContain("Preview this week's digest", Texts(cut, "button"));
    }

    [Fact]
    public void The_digest_is_shown_as_saved_and_its_day_and_hour_sent_as_changed()
    {
        FlagsOn.Add(FeatureFlags.WeeklyDigest);
        var cut = Open(Saved with { WeeklyDigest = true, DigestDay = DayOfWeek.Friday, DigestHour = 18 });
        cut.WaitForAssertion(() => Assert.Contains("Weekly digest", Texts(cut, "legend")));
        Assert.True(Ticked(cut, "One email a week"));
        Assert.Equal("Friday", Field(cut, "On ").GetAttribute("value"));
        Assert.Equal("18", Field(cut, "from ").GetAttribute("value"));
        Assert.Equal(["Sunday", "Monday", "Tuesday", "Wednesday", "Thursday", "Friday", "Saturday"], Field(cut, "On ").QuerySelectorAll("option").Select(Text));
        Assert.Equal(24, Field(cut, "from ").QuerySelectorAll("option").Length);
        Assert.Equal("07:00", Text(Field(cut, "from ").QuerySelectorAll("option")[7]));

        Field(cut, "On ").Change("Monday");
        Field(cut, "from ").Change("7");
        Field(cut, "One email a week").Change(false);
        var sent = SentAfterSaving(cut);

        Assert.Contains("\"weeklyDigest\":false,\"digestDay\":1,\"digestHour\":7", sent, StringComparison.Ordinal);
    }

    [Fact]
    public void A_digest_needs_an_email_address_and_says_so_when_the_account_has_none()
    {
        FlagsOn.Add(FeatureFlags.WeeklyDigest);

        var cut = Open(Saved with { Email = null });

        cut.WaitForAssertion(() => Assert.True(Field(cut, "One email a week").HasAttribute("disabled")));
        Assert.Contains("It needs an email address on your account.", Texts(cut, "span.muted"));
    }

    [Fact]
    public void With_an_email_address_the_digest_can_be_chosen_and_nothing_says_it_needs_one()
    {
        FlagsOn.Add(FeatureFlags.WeeklyDigest);

        var cut = Open();

        cut.WaitForAssertion(() => Assert.False(Field(cut, "One email a week").HasAttribute("disabled")));
        Assert.DoesNotContain("It needs an email address on your account.", Texts(cut, "span.muted"));
    }

    [Fact]
    public void The_preview_shows_this_weeks_digest_with_a_link_where_a_line_has_one()
    {
        FlagsOn.Add(FeatureFlags.WeeklyDigest);
        Service.Get(PreviewPath, new DigestPreview("Your week in TV", [
            new("Coming up", [new("Severance S02E05, Friday", "/shows/abc"), new("Slow Horses returns", null)]),
            new("Since last week", [new("Andor was renewed", "shows/def")])]));
        var cut = Open();
        cut.WaitForAssertion(() => Assert.Contains("Preview this week's digest", Texts(cut, "button")));
        Assert.Empty(cut.FindAll(".digest-preview"));

        Button(cut, "Preview this week's digest").Click();

        cut.WaitForAssertion(() => Assert.Equal("Your week in TV", Text(cut.Find(".digest-preview strong"))));
        Assert.Equal(["Coming up", "Since last week"], Texts(cut, ".digest-preview h3"));
        Assert.Equal(["Severance S02E05, Friday", "Slow Horses returns", "Andor was renewed"], Texts(cut, ".digest-preview li"));
        // A link is from where the app is, wherever it is served from.
        Assert.Equal(["shows/abc", "shows/def"], cut.FindAll(".digest-preview a").Select(a => a.GetAttribute("href")));
        Assert.DoesNotContain("Nothing this week, so nothing would be sent.", Texts(cut, ".digest-preview p"));
        Assert.Null(status.Error);
    }

    [Fact]
    public void A_preview_with_nothing_in_it_says_nothing_would_be_sent()
    {
        FlagsOn.Add(FeatureFlags.WeeklyDigest);
        Service.Get(PreviewPath, new DigestPreview("Your week in TV", []));
        var cut = Open();
        cut.WaitForAssertion(() => Assert.Contains("Preview this week's digest", Texts(cut, "button")));

        Button(cut, "Preview this week's digest").Click();

        cut.WaitForAssertion(() => Assert.Equal(["Nothing this week, so nothing would be sent."], Texts(cut, ".digest-preview p")));
    }

    [Fact]
    public void A_preview_that_can_not_be_made_says_so_and_can_be_asked_for_again()
    {
        FlagsOn.Add(FeatureFlags.WeeklyDigest);
        Service.Fails(HttpMethod.Get, PreviewPath);
        var cut = Open();
        cut.WaitForAssertion(() => Assert.Contains("Preview this week's digest", Texts(cut, "button")));

        Button(cut, "Preview this week's digest").Click();

        cut.WaitForAssertion(() => Assert.Equal(Failed, status.Error));
        Assert.Empty(cut.FindAll(".digest-preview"));

        Service.Get(PreviewPath, new DigestPreview("Your week in TV", []));
        Button(cut, "Preview this week's digest").Click();

        cut.WaitForElement(".digest-preview");
        Assert.Null(status.Error);
    }

    [Fact]
    public void With_no_device_registered_there_is_no_list_of_them()
    {
        var cut = Open();

        Assert.Empty(cut.FindAll("h3"));
        Assert.Empty(cut.FindAll("ul.devices"));
    }

    [Fact]
    public void Devices_are_listed_by_kind_and_the_day_they_were_added()
    {
        Service.Get(DevicesPath, new[] { Handset, Browser });

        var cut = Open();

        cut.WaitForAssertion(() => Assert.Equal(["Android · added 9 Mar 2026 Remove", "Web · added 21 Nov 2026 Remove"], Texts(cut, "ul.devices li")));
        Assert.Equal("Devices receiving notifications", Text(cut.Find("h3")));
    }

    [Fact]
    public void Removing_a_device_takes_it_off_the_list()
    {
        Service.Get(DevicesPath, new[] { Handset, Browser });
        Service.On(HttpMethod.Delete, $"{DevicesPath}/{Browser.Id}", _ =>
        {
            Service.Get(DevicesPath, new[] { Handset });
            return new HttpResponseMessage(HttpStatusCode.NoContent);
        });
        var cut = Open();
        cut.WaitForAssertion(() => Assert.Equal(2, cut.FindAll("ul.devices li").Count));

        cut.FindAll("ul.devices button")[1].Click();

        cut.WaitForAssertion(() => Assert.Equal(["Android · added 9 Mar 2026 Remove"], Texts(cut, "ul.devices li")));
        Assert.Contains($"DELETE {DevicesPath}/{Browser.Id}", Service.Calls);
        Assert.Null(status.Error);
    }

    [Fact]
    public void A_device_that_can_not_be_removed_says_so_and_stays_listed()
    {
        Service.Get(DevicesPath, new[] { Handset });
        Service.Fails(HttpMethod.Delete, $"{DevicesPath}/{Handset.Id}");
        var cut = Open();
        cut.WaitForElement("ul.devices");

        cut.Find("ul.devices button").Click();

        cut.WaitForAssertion(() => Assert.Equal(Failed, status.Error));
        Assert.Single(cut.FindAll("ul.devices li"));
    }

    [Fact]
    public void A_device_that_can_not_be_notified_has_no_button_to_turn_it_on()
    {
        var cut = Open();

        Assert.DoesNotContain("Turn on notifications on this device", Texts(cut, "button"));
    }

    [Fact]
    public void Turning_notifications_on_where_the_device_refuses_says_where_to_look_and_reads_the_devices_again()
    {
        Device.Push = new PushStatus(PushAccess.Available);
        var cut = Open();
        var asked = Service.Calls.Count(c => c == $"GET {DevicesPath}");

        Button(cut, "Turn on notifications on this device").Click();

        cut.WaitForAssertion(() => Assert.Equal("Notifications weren't turned on. Check your browser or phone settings.", status.Saved));
        cut.WaitForAssertion(() => Assert.Equal(asked + 1, Service.Calls.Count(c => c == $"GET {DevicesPath}")));
    }

    [Fact]
    public void Once_on_here_the_device_is_marked_and_the_button_goes_until_it_is_removed()
    {
        Service.Get(DevicesPath, new[] { Handset });
        Device.Push = new PushStatus(PushAccess.Available);
        Device.EnablesPush = () =>
        {
            Service.Get(DevicesPath, new[] { Handset, Browser });
            Device.Push = new PushStatus(PushAccess.Available, Browser.Id);
            return true;
        };
        var cut = Open();

        Button(cut, "Turn on notifications on this device").Click();

        cut.WaitForAssertion(() => Assert.Equal("Notifications are on for this device.", status.Saved));
        cut.WaitForAssertion(() => Assert.Equal(
            ["Android · added 9 Mar 2026 Remove", "Web (this device) · added 21 Nov 2026 Remove"], Texts(cut, "ul.devices li")));
        Assert.DoesNotContain("Turn on notifications on this device", Texts(cut, "button"));

        // Taken off the account, it can be turned on again.
        Service.Get(DevicesPath, new[] { Handset });
        cut.FindAll("ul.devices button")[1].Click();

        cut.WaitForAssertion(() => Assert.Contains("Turn on notifications on this device", Texts(cut, "button")));
    }

    [Fact]
    public void An_iPhone_is_told_to_put_the_site_on_its_home_screen_first()
    {
        Device.Push = new PushStatus(PushAccess.NeedsInstall);

        var cut = Open();

        Assert.Contains("On an iPhone or iPad, notifications need Couch Club on your Home Screen: tap Share, then \"Add to Home Screen\", and open it from there.",
            Texts(cut, "p.muted"));
        Assert.DoesNotContain("Turn on notifications on this device", Texts(cut, "button"));
    }

    [Fact]
    public void A_test_says_what_became_of_it_each_way_and_reads_the_devices_again()
    {
        Service.Get(DevicesPath, new[] { Browser });
        Service.On(HttpMethod.Post, TestPath, _ => Pages.Service.Json(new[]
        {
            new TestNotification(NotificationChannel.Phone, TestOutcome.NoDevice),
            new TestNotification(NotificationChannel.Browser, TestOutcome.Failed),
            new TestNotification(NotificationChannel.Email, TestOutcome.Sent)
        }));
        var cut = Open();
        // Social.API found the browser gone when it sent to it.
        Service.Get(DevicesPath, Array.Empty<RegisteredDevice>());

        Button(cut, "Send me a test notification").Click();

        cut.WaitForAssertion(() => Assert.Equal("Test sent. It should arrive within a minute.", status.Saved));
        Assert.Equal([
            "Phone: no phone has notifications on. Turn them on in the app, on the phone.",
            "Browser: your browser no longer takes them, so it's off the list. Turn notifications on in it again.",
            "Email: sent to ann@example.com."
        ], Texts(cut, "ul.tested li"));
        cut.WaitForAssertion(() => Assert.Empty(cut.FindAll("ul.devices li")));
        Assert.False(Button(cut, "Send me a test notification").HasAttribute("disabled"));
    }

    [Fact]
    public void A_test_that_went_nowhere_does_not_say_it_was_sent()
    {
        Service.On(HttpMethod.Post, TestPath, _ => Pages.Service.Json(new[]
        {
            new TestNotification(NotificationChannel.Phone, TestOutcome.NotSetUp),
            new TestNotification(NotificationChannel.Browser, TestOutcome.Off),
            new TestNotification(NotificationChannel.Email, TestOutcome.NoAddress)
        }));
        var cut = Open();

        Button(cut, "Send me a test notification").Click();

        cut.WaitForAssertion(() => Assert.Equal("No test was sent. See why under Notifications.", status.Saved));
        Assert.Equal(["Phone: Couch Club isn't set up to send these yet.", "Browser: off. Tick it under \"Send them by\" and save.", "Email: your account has no email address."],
            Texts(cut, "ul.tested li"));
    }

    [Fact]
    public void A_browser_that_is_still_listed_but_could_not_be_sent_to_can_be_tried_again()
    {
        Service.Get(DevicesPath, new[] { Browser });
        Service.On(HttpMethod.Post, TestPath, _ => Pages.Service.Json(new[] { new TestNotification(NotificationChannel.Browser, TestOutcome.Failed) }));
        var cut = Open();

        Button(cut, "Send me a test notification").Click();

        cut.WaitForAssertion(() => Assert.Equal(
            ["Browser: couldn't be sent. Try again; if it keeps failing, remove the browser above and turn notifications on in it again."], Texts(cut, "ul.tested li")));
    }

    [Fact]
    public void Past_the_hours_tests_it_says_to_wait_minutes()
    {
        Service.Fails(HttpMethod.Post, TestPath, HttpStatusCode.TooManyRequests);
        var cut = Open();

        Button(cut, "Send me a test notification").Click();

        cut.WaitForAssertion(() => Assert.Equal("You've sent a lot of tests in the last hour. Try again in a few minutes.", status.Error));
        Assert.Null(status.Saved);
    }

    [Fact]
    public void A_test_that_could_not_be_asked_for_says_so_and_can_be_asked_for_again()
    {
        Service.Fails(HttpMethod.Post, TestPath);
        var cut = Open();

        Button(cut, "Send me a test notification").Click();

        cut.WaitForAssertion(() => Assert.Equal(Failed, status.Error));
        Assert.Empty(cut.FindAll("ul.tested"));
        cut.WaitForAssertion(() => Assert.False(Button(cut, "Send me a test notification").HasAttribute("disabled")));
    }

    [Fact]
    public void Turned_on_here_the_way_it_is_sent_is_ticked_and_the_forms_other_changes_stay_unsaved()
    {
        Service.Get(DevicesPath, new[] { Browser });
        Device.Push = new PushStatus(PushAccess.Available);
        Device.EnablesPush = () =>
        {
            Device.Push = new PushStatus(PushAccess.Available, Browser.Id);
            return true;
        };
        var cut = Open(Saved with { WebPushEnabled = false });
        Field(cut, "New seasons").Change(true);

        Button(cut, "Turn on notifications on this device").Click();

        cut.WaitForAssertion(() => Assert.Equal("Notifications are on for this device.", status.Saved));
        Assert.Empty(Service.Sent(HttpMethod.Put, PreferencesPath));
        Assert.True(Ticked(cut, "Browser notifications"));
        Assert.True(Ticked(cut, "New seasons"));
        Assert.False(Ticked(cut, "Phone notifications"));
    }

    [Fact]
    public void While_it_is_being_turned_on_the_button_says_so_and_can_not_be_pressed_again()
    {
        Device.Push = new PushStatus(PushAccess.Available);
        var signingUp = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        Device.SigningUp = signingUp.Task;
        var cut = Open();

        Button(cut, "Turn on notifications on this device").Click();
        Assert.True(Button(cut, "Turning on notifications…").HasAttribute("disabled"));

        // Refused in the end: it is there to try again.
        signingUp.SetResult();
        cut.WaitForAssertion(() => Assert.False(Button(cut, "Turn on notifications on this device").HasAttribute("disabled")));
    }

    [Fact]
    public void A_browser_that_blocks_notifications_says_where_to_allow_them_instead_of_a_button()
    {
        Device.Push = new PushStatus(PushAccess.Blocked);

        var cut = Open();

        Assert.Contains(Texts(cut, "p.muted"), t => t.StartsWith("Your browser is blocking notifications from this site.", StringComparison.Ordinal));
        Assert.DoesNotContain("Turn on notifications on this device", Texts(cut, "button"));
    }

    [Fact]
    public void Choices_that_can_not_be_read_say_so_and_do_not_leave_it_loading()
    {
        Service.Fails(HttpMethod.Get, PreferencesPath);

        var cut = Show();

        cut.WaitForAssertion(() => Assert.Equal(Failed, status.Error));
        cut.WaitForAssertion(() => Assert.Equal(Unread, Text(cut.Find("p.muted"))));
        Assert.Empty(cut.FindAll("form"));
    }

    [Fact]
    public void Choices_that_could_not_be_read_are_read_when_asked_for_again()
    {
        Service.Fails(HttpMethod.Get, PreferencesPath);
        var cut = Show();
        cut.WaitForAssertion(() => Assert.Equal(Unread, Text(cut.Find("p.muted"))));
        Service.Get(PreferencesPath, Saved);
        Service.Get(DevicesPath, new[] { Handset });

        Button(cut, "Try again").Click();

        cut.WaitForElement("form");
        Assert.True(Ticked(cut, "New episodes of shows I follow"));
        Assert.Single(cut.FindAll("ul.devices li"));
        // And the page no longer says they couldn't be.
        Assert.Null(status.Error);
    }

    [Fact]
    public void A_service_with_no_choices_for_the_member_does_not_leave_it_loading()
    {
        var cut = Show();

        cut.WaitForAssertion(() => Assert.Equal(Unread, Text(cut.Find("p.muted"))));
    }

    [Fact]
    public void Without_a_connection_it_says_so_and_does_not_leave_it_loading()
    {
        Service.Unreachable = true;

        var cut = Show();

        cut.WaitForAssertion(() => Assert.Equal("Can't connect right now. Check your connection, or try again in a moment.", status.Error));
        cut.WaitForAssertion(() => Assert.Equal(Unread, Text(cut.Find("p.muted"))));
    }

    [Fact]
    public void Devices_that_can_not_be_read_leave_the_choices_to_be_changed()
    {
        Service.Fails(HttpMethod.Get, DevicesPath);

        var cut = Open();

        cut.WaitForAssertion(() => Assert.Equal(Failed, status.Error));
        Assert.True(Ticked(cut, "New episodes of shows I follow"));
        Assert.Empty(cut.FindAll("ul.devices"));
    }
}
