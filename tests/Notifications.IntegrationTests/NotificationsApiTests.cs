using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using TvTracker.Tests;
using Social.API.Notifications;
using Social.Data;

namespace Notifications.IntegrationTests;

/// <summary>
/// Notifications.API's endpoints, asked over HTTP (<see cref="NotificationsApp"/>): a member's preferences, the shows
/// they muted, their devices, their inbox, the export of all of it and the digest preview. Each test has members of
/// its own, so what one stores is never in another's answer. A test that moves the clock moves it by minutes, and the
/// others read it rather than assume where it stands.
/// </summary>
public sealed class NotificationsApiTests(NotificationsApp app) : IClassFixture<NotificationsApp>
{
    private static readonly UpdatePreferencesRequest Quiet = new(
        NewEpisodes: false, NewSeasons: true, StatusChanges: false, PushEnabled: false, WebPushEnabled: true, EmailEnabled: true,
        QuietHoursStart: new TimeOnly(22, 0), QuietHoursEnd: new TimeOnly(7, 30),
        WeeklyDigest: true, DigestDay: DayOfWeek.Friday, DigestHour: 18, SeasonVerdicts: false);

    private static readonly string[] ExportLists = ["mutedShows", "showPreferences", "devices", "inbox"];

    private DateTime UtcNow => app.Time.GetUtcNow().UtcDateTime;

    private static string Member() => $"member-{Guid.NewGuid():N}";

    // Sign-in

    [Theory]
    [InlineData("GET", "/api/v1/preferences")]
    [InlineData("PUT", "/api/v1/preferences")]
    [InlineData("GET", "/api/v1/shows/7f1f2c0e-5a51-4b0c-9a55-0d5a3a3a3a01/preferences")]
    [InlineData("PUT", "/api/v1/shows/7f1f2c0e-5a51-4b0c-9a55-0d5a3a3a3a01/preferences")]
    [InlineData("GET", "/api/v1/devices")]
    [InlineData("POST", "/api/v1/devices")]
    [InlineData("DELETE", "/api/v1/devices/7f1f2c0e-5a51-4b0c-9a55-0d5a3a3a3a01")]
    [InlineData("GET", "/api/v1/inbox")]
    [InlineData("POST", "/api/v1/inbox/7f1f2c0e-5a51-4b0c-9a55-0d5a3a3a3a01/read")]
    [InlineData("POST", "/api/v1/inbox/read-all")]
    [InlineData("GET", "/api/v1/me/export")]
    [InlineData("GET", "/api/v1/digest/preview")]
    public async Task A_visitor_is_asked_to_sign_in(string method, string url)
    {
        using var request = new HttpRequestMessage(new HttpMethod(method), url);
        if (method is "PUT" or "POST")
        {
            request.Content = JsonContent.Create(new { });
        }

        using var response = await app.Visitor.SendAsync(request, Ct);

        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
    }

    // Preferences

    [Fact]
    public async Task Preferences_start_at_the_defaults_with_the_email_the_member_signed_in_with()
    {
        var member = Member();
        using var client = app.ClientFor(member, "ana@example.test");

        var prefs = await NotificationsApp.GetAsync<PreferencesDto>(client, "/api/v1/preferences");

        Assert.Equal(
            new PreferencesDto(NewEpisodes: true, NewSeasons: true, StatusChanges: true, PushEnabled: true, WebPushEnabled: true, EmailEnabled: false,
                Email: "ana@example.test", QuietHoursStart: null, QuietHoursEnd: null, TimeZone: "UTC", WeeklyDigest: false,
                DigestDay: DayOfWeek.Sunday, DigestHour: 9, SeasonVerdicts: true),
            prefs);
        await using var db = app.Context();
        var stored = await db.NotificationPreferences.SingleAsync(p => p.UserId == member, Ct);
        Assert.Equal("ana@example.test", stored.Email);
    }

    [Fact]
    public async Task Updated_preferences_are_answered_stored_and_read_back()
    {
        var member = Member();
        using var client = app.ClientFor(member, "ben@example.test");
        var expected = new PreferencesDto(NewEpisodes: false, NewSeasons: true, StatusChanges: false, PushEnabled: false, WebPushEnabled: true,
            EmailEnabled: true, Email: "ben@example.test", QuietHoursStart: new TimeOnly(22, 0), QuietHoursEnd: new TimeOnly(7, 30), TimeZone: "UTC",
            WeeklyDigest: true, DigestDay: DayOfWeek.Friday, DigestHour: 18, SeasonVerdicts: false);

        using var response = await client.PutAsJsonAsync("/api/v1/preferences", Quiet, Ct);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal(expected, await response.Content.ReadFromJsonAsync<PreferencesDto>(Ct));
        Assert.Equal(expected, await NotificationsApp.GetAsync<PreferencesDto>(client, "/api/v1/preferences"));
        await using var db = app.Context();
        var stored = await db.NotificationPreferences.SingleAsync(p => p.UserId == member, Ct);
        Assert.Equal(new TimeOnly(22, 0), stored.QuietHoursStart);
        Assert.True(stored.WeeklyDigest);
    }

    [Fact]
    public async Task An_update_without_the_digest_fields_keeps_them_and_the_season_verdicts_as_they_were()
    {
        using var client = app.ClientFor(Member());
        using var first = await client.PutAsJsonAsync("/api/v1/preferences", Quiet, Ct);
        Assert.Equal(HttpStatusCode.OK, first.StatusCode);

        // As an older client sends it: none of the four later fields.
        using var response = await client.PutAsJsonAsync("/api/v1/preferences", new
        {
            newEpisodes = true,
            newSeasons = false,
            statusChanges = true,
            pushEnabled = true,
            webPushEnabled = false,
            emailEnabled = false,
        }, Ct);

        var prefs = await response.Content.ReadFromJsonAsync<PreferencesDto>(Ct);
        Assert.NotNull(prefs);
        Assert.True(prefs.NewEpisodes);
        Assert.False(prefs.NewSeasons);
        Assert.False(prefs.WebPushEnabled);
        Assert.Null(prefs.QuietHoursStart);
        Assert.Null(prefs.QuietHoursEnd);
        Assert.True(prefs.WeeklyDigest);
        Assert.Equal(DayOfWeek.Friday, prefs.DigestDay);
        Assert.Equal(18, prefs.DigestHour);
        Assert.False(prefs.SeasonVerdicts);
    }

    [Theory]
    [InlineData(99, 23)]
    [InlineData(-4, 0)]
    [InlineData(23, 23)]
    public async Task A_digest_hour_is_kept_within_the_day(int asked, int stored)
    {
        using var client = app.ClientFor(Member());

        using var response = await client.PutAsJsonAsync("/api/v1/preferences", Quiet with { DigestHour = asked }, Ct);

        Assert.Equal(stored, (await response.Content.ReadFromJsonAsync<PreferencesDto>(Ct))!.DigestHour);
    }

    [Fact]
    public async Task An_update_takes_the_email_of_the_sign_in_and_keeps_the_last_one_when_there_is_none()
    {
        var member = Member();
        using var old = app.ClientFor(member, "old@example.test");
        using var renamed = app.ClientFor(member, "new@example.test");
        using var without = app.ClientFor(member);
        await NotificationsApp.GetAsync<PreferencesDto>(old, "/api/v1/preferences");

        using var changed = await renamed.PutAsJsonAsync("/api/v1/preferences", Quiet, Ct);
        using var kept = await without.PutAsJsonAsync("/api/v1/preferences", Quiet, Ct);

        Assert.Equal("new@example.test", (await changed.Content.ReadFromJsonAsync<PreferencesDto>(Ct))!.Email);
        Assert.Equal("new@example.test", (await kept.Content.ReadFromJsonAsync<PreferencesDto>(Ct))!.Email);
    }

    [Fact]
    public async Task An_address_still_to_be_confirmed_gets_no_alerts()
    {
        var member = Member();
        using var unconfirmed = app.ClientFor(member, "somebody@example.test");
        unconfirmed.DefaultRequestHeaders.Add(TestSignIn.EmailVerifiedHeader, "false");

        var first = await NotificationsApp.GetAsync<PreferencesDto>(unconfirmed, "/api/v1/preferences");
        using var changed = await unconfirmed.PutAsJsonAsync("/api/v1/preferences", Quiet, Ct);

        Assert.Null(first!.Email);
        Assert.Null((await changed.Content.ReadFromJsonAsync<PreferencesDto>(Ct))!.Email);
    }

    [Fact]
    public async Task An_update_is_stamped_with_the_clocks_time()
    {
        var member = Member();
        using var client = app.ClientFor(member);
        await NotificationsApp.GetAsync<PreferencesDto>(client, "/api/v1/preferences");
        app.Time.Advance(TimeSpan.FromMinutes(3));
        var now = UtcNow;

        using var response = await client.PutAsJsonAsync("/api/v1/preferences", Quiet, Ct);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        await using var db = app.Context();
        Assert.Equal(now, (await db.NotificationPreferences.SingleAsync(p => p.UserId == member, Ct)).UpdatedAtUtc);
    }

    [Fact]
    public async Task One_members_preferences_are_not_anothers()
    {
        using var one = app.ClientFor(Member());
        using var other = app.ClientFor(Member());
        using var response = await one.PutAsJsonAsync("/api/v1/preferences", Quiet, Ct);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);

        var prefs = await NotificationsApp.GetAsync<PreferencesDto>(other, "/api/v1/preferences");

        Assert.True(prefs.NewEpisodes);
        Assert.False(prefs.WeeklyDigest);
        Assert.Null(prefs.QuietHoursStart);
    }

    // Muted shows

    [Fact]
    public async Task A_show_is_not_muted_until_its_member_mutes_it_and_can_be_unmuted()
    {
        var member = Member();
        var show = Guid.NewGuid();
        using var client = app.ClientFor(member);

        var before = await NotificationsApp.GetAsync<ShowPreferenceDto>(client, $"/api/v1/shows/{show}/preferences");
        using var mute = await client.PutAsJsonAsync($"/api/v1/shows/{show}/preferences", new UpdateShowPreferenceRequest(true), Ct);
        var muted = await NotificationsApp.GetAsync<ShowPreferenceDto>(client, $"/api/v1/shows/{show}/preferences");
        using var unmute = await client.PutAsJsonAsync($"/api/v1/shows/{show}/preferences", new UpdateShowPreferenceRequest(false), Ct);
        var after = await NotificationsApp.GetAsync<ShowPreferenceDto>(client, $"/api/v1/shows/{show}/preferences");

        Assert.Equal(new ShowPreferenceDto(show, false), before);
        Assert.Equal(new ShowPreferenceDto(show, true), await mute.Content.ReadFromJsonAsync<ShowPreferenceDto>(Ct));
        Assert.Equal(new ShowPreferenceDto(show, true), muted);
        Assert.Equal(new ShowPreferenceDto(show, false), await unmute.Content.ReadFromJsonAsync<ShowPreferenceDto>(Ct));
        Assert.Equal(new ShowPreferenceDto(show, false), after);
        await using var db = app.Context();
        Assert.False((await db.ShowPreferences.SingleAsync(p => p.UserId == member, Ct)).Muted);
    }

    [Fact]
    public async Task A_show_one_member_muted_is_not_muted_for_another()
    {
        var show = Guid.NewGuid();
        using var one = app.ClientFor(Member());
        using var other = app.ClientFor(Member());
        using var mute = await one.PutAsJsonAsync($"/api/v1/shows/{show}/preferences", new UpdateShowPreferenceRequest(true), Ct);
        Assert.Equal(HttpStatusCode.OK, mute.StatusCode);

        var theirs = await NotificationsApp.GetAsync<ShowPreferenceDto>(other, $"/api/v1/shows/{show}/preferences");

        Assert.False(theirs.Muted);
    }

    [Fact]
    public async Task A_show_address_that_is_not_an_id_is_not_found()
    {
        using var client = app.ClientFor(Member());

        using var response = await client.GetAsync("/api/v1/shows/not-an-id/preferences", Ct);

        Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
    }

    // Devices

    [Fact]
    public async Task A_registered_device_is_listed_for_its_member_and_nobody_else()
    {
        var member = Member();
        var token = $"token-{Guid.NewGuid():N}";
        using var client = app.ClientFor(member);
        using var other = app.ClientFor(Member());
        var now = UtcNow;

        using var response = await client.PostAsJsonAsync("/api/v1/devices", new RegisterDeviceRequest(DevicePlatform.Android, token, null, null), Ct);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var device = await response.Content.ReadFromJsonAsync<DeviceDto>(Ct);
        Assert.NotNull(device);
        Assert.Equal(DevicePlatform.Android, device.Platform);
        Assert.Equal(now, device.CreatedAtUtc);
        Assert.Equal([device], await NotificationsApp.GetAsync<List<DeviceDto>>(client, "/api/v1/devices"));
        Assert.Empty(await NotificationsApp.GetAsync<List<DeviceDto>>(other, "/api/v1/devices"));
        await using var db = app.Context();
        var stored = await db.Devices.SingleAsync(d => d.Token == token, Ct);
        Assert.Equal((device.Id, member, now), (stored.Id, stored.UserId, stored.LastSeenAtUtc));
    }

    [Fact]
    public async Task Registering_a_token_again_keeps_the_one_device_and_its_first_date_and_notes_it_was_seen()
    {
        var member = Member();
        var token = $"token-{Guid.NewGuid():N}";
        using var client = app.ClientFor(member);
        using var first = await client.PostAsJsonAsync("/api/v1/devices", new RegisterDeviceRequest(DevicePlatform.Android, token, null, null), Ct);
        var registered = await first.Content.ReadFromJsonAsync<DeviceDto>(Ct);
        app.Time.Advance(TimeSpan.FromMinutes(5));
        var later = UtcNow;

        using var second = await client.PostAsJsonAsync("/api/v1/devices", new RegisterDeviceRequest(DevicePlatform.iOS, token, null, null), Ct);

        var again = await second.Content.ReadFromJsonAsync<DeviceDto>(Ct);
        Assert.NotNull(registered);
        Assert.NotNull(again);
        Assert.Equal(registered with { Platform = DevicePlatform.iOS }, again);
        Assert.Equal([again], await NotificationsApp.GetAsync<List<DeviceDto>>(client, "/api/v1/devices"));
        await using var db = app.Context();
        var stored = await db.Devices.SingleAsync(d => d.Token == token, Ct);
        Assert.Equal(later, stored.LastSeenAtUtc);
        Assert.Equal(later.AddMinutes(-5), stored.CreatedAtUtc);
    }

    private static async Task<DeviceDto> RegisteredAsync(HttpClient client, string token, Guid? replaces = null)
    {
        using var response = await client.PostAsJsonAsync("/api/v1/devices", new RegisterDeviceRequest(DevicePlatform.Android, token, null, null, replaces), Ct);
        response.EnsureSuccessStatusCode();
        return (await response.Content.ReadFromJsonAsync<DeviceDto>(Ct))!;
    }

    [Fact]
    public async Task A_new_token_that_replaces_a_device_is_that_device_under_the_new_token()
    {
        var member = Member();
        var (old, renewed) = ($"token-{Guid.NewGuid():N}", $"token-{Guid.NewGuid():N}");
        using var client = app.ClientFor(member);
        var registered = await RegisteredAsync(client, old);

        var second = await RegisteredAsync(client, renewed, registered.Id);
        // Sent again, as a phone that never got the answer would: the same device.
        var third = await RegisteredAsync(client, renewed, registered.Id);

        Assert.Equal(registered, second);
        Assert.Equal(registered, third);
        await using var db = app.Context();
        Assert.Equal([renewed], await db.Devices.Where(d => d.UserId == member).Select(d => d.Token).ToListAsync(Ct));
    }

    [Fact]
    public async Task A_new_token_takes_over_from_a_device_already_holding_it()
    {
        var member = Member();
        var (old, renewed) = ($"token-{Guid.NewGuid():N}", $"token-{Guid.NewGuid():N}");
        using var client = app.ClientFor(member);
        var registered = await RegisteredAsync(client, old);
        // An older app registered the new token as a device of its own before this one named what it replaces.
        await RegisteredAsync(client, renewed);

        var second = await RegisteredAsync(client, renewed, registered.Id);

        Assert.Equal(registered, second);
        Assert.Equal([registered], await NotificationsApp.GetAsync<List<DeviceDto>>(client, "/api/v1/devices"));
    }

    [Fact]
    public async Task A_new_token_for_a_device_the_member_removed_or_never_had_is_not_registered()
    {
        var member = Member();
        using var client = app.ClientFor(member);
        using var other = app.ClientFor(Member());
        var removed = await RegisteredAsync(client, $"token-{Guid.NewGuid():N}");
        var notMine = await RegisteredAsync(other, $"token-{Guid.NewGuid():N}");
        using var gone = await client.DeleteAsync($"/api/v1/devices/{removed.Id}", Ct);
        gone.EnsureSuccessStatusCode();

        foreach (var replaces in new[] { removed.Id, notMine.Id })
        {
            using var response = await client.PostAsJsonAsync("/api/v1/devices",
                new RegisterDeviceRequest(DevicePlatform.Android, $"token-{Guid.NewGuid():N}", null, null, replaces), Ct);

            Assert.Equal(HttpStatusCode.Gone, response.StatusCode);
        }
        Assert.Empty(await NotificationsApp.GetAsync<List<DeviceDto>>(client, "/api/v1/devices"));
        Assert.Equal([notMine], await NotificationsApp.GetAsync<List<DeviceDto>>(other, "/api/v1/devices"));
    }

    [Fact]
    public async Task A_token_another_member_registered_goes_to_whoever_registers_it_next()
    {
        var token = $"token-{Guid.NewGuid():N}";
        using var seller = app.ClientFor(Member());
        using var buyer = app.ClientFor(Member());
        using var first = await seller.PostAsJsonAsync("/api/v1/devices", new RegisterDeviceRequest(DevicePlatform.iOS, token, null, null), Ct);
        var theirs = await first.Content.ReadFromJsonAsync<DeviceDto>(Ct);

        using var second = await buyer.PostAsJsonAsync("/api/v1/devices", new RegisterDeviceRequest(DevicePlatform.iOS, token, null, null), Ct);

        var mine = await second.Content.ReadFromJsonAsync<DeviceDto>(Ct);
        Assert.NotNull(mine);
        Assert.Equal(theirs, mine);
        Assert.Empty(await NotificationsApp.GetAsync<List<DeviceDto>>(seller, "/api/v1/devices"));
        Assert.Equal([mine], await NotificationsApp.GetAsync<List<DeviceDto>>(buyer, "/api/v1/devices"));
    }

    /// <summary>
    /// A member with as many devices as a member may have, each seen a minute after the one before: a phone first, then browsers.
    /// </summary>
    private async Task<List<Device>> WithEveryPlaceTakenAsync(string member)
    {
        var devices = Enumerable.Range(0, NotificationsApi.MaxDevices).Select(i => new Device
        {
            Id = Guid.CreateVersion7(),
            UserId = member,
            Platform = i == 0 ? DevicePlatform.Android : DevicePlatform.Web,
            Token = i == 0 ? $"token-{Guid.NewGuid():N}" : $"https://push.example.test/{Guid.NewGuid():N}",
            CreatedAtUtc = UtcNow.AddDays(-1),
            LastSeenAtUtc = UtcNow.AddDays(-1).AddMinutes(i)
        }).ToList();
        await using var db = app.Context();
        db.Devices.AddRange(devices);
        await db.SaveChangesAsync(Ct);
        return devices;
    }

    [Fact]
    public async Task One_device_more_than_a_member_may_have_takes_the_place_of_the_one_longest_unseen()
    {
        var member = Member();
        using var client = app.ClientFor(member);
        var had = await WithEveryPlaceTakenAsync(member);

        var phone = await RegisteredAsync(client, $"token-{Guid.NewGuid():N}");
        var another = await RegisteredAsync(client, $"token-{Guid.NewGuid():N}");

        await using var db = app.Context();
        var left = await db.Devices.Where(d => d.UserId == member).Select(d => d.Id).ToListAsync(Ct);
        Assert.Equal(NotificationsApi.MaxDevices, left.Count);
        Assert.Equal(had.Skip(2).Select(d => d.Id).Append(phone.Id).Append(another.Id).Order().ToList(), left.Order().ToList());
        // The phone that made way is taken off the push service as a removed one is; a browser has nothing to be taken off.
        Guid[] gone = [had[0].Id, had[1].Id];
        Assert.Equal([had[0].Id], await db.HubRemovals.Where(r => gone.Contains(r.DeviceId)).Select(r => r.DeviceId).ToListAsync(Ct));
    }

    [Fact]
    public async Task A_member_with_every_place_taken_registers_a_device_they_have_again_and_loses_none()
    {
        var member = Member();
        using var client = app.ClientFor(member);
        var had = await WithEveryPlaceTakenAsync(member);

        var again = await RegisteredAsync(client, had[0].Token);

        Assert.Equal(had[0].Id, again.Id);
        await using var db = app.Context();
        Assert.Equal(had.Select(d => d.Id).Order().ToList(), (await db.Devices.Where(d => d.UserId == member).Select(d => d.Id).ToListAsync(Ct)).Order().ToList());
    }

    [Fact]
    public async Task A_phone_that_says_it_is_in_use_keeps_its_place_when_another_device_needs_one()
    {
        var member = Member();
        using var client = app.ClientFor(member);
        var had = await WithEveryPlaceTakenAsync(member);

        // The phone, the one longest unseen, as it does once a day: its own token, for the device it has.
        using var again = await client.PostAsJsonAsync("/api/v1/devices", new RegisterDeviceRequest(had[0].Platform, had[0].Token, null, null, had[0].Id), Ct);
        Assert.Equal(HttpStatusCode.OK, again.StatusCode);
        await RegisteredAsync(client, $"token-{Guid.NewGuid():N}");

        await using var db = app.Context();
        var left = await db.Devices.Where(d => d.UserId == member).Select(d => d.Id).ToListAsync(Ct);
        Assert.Contains(had[0].Id, left);
        Assert.DoesNotContain(had[1].Id, left);
    }

    [Fact]
    public async Task Devices_registered_all_at_once_are_no_more_than_a_member_may_have()
    {
        var member = Member();
        using var client = app.ClientFor(member);
        await WithEveryPlaceTakenAsync(member);

        await Task.WhenAll(Enumerable.Range(0, 8).Select(_ => RegisteredAsync(client, $"token-{Guid.NewGuid():N}")));

        await using var db = app.Context();
        Assert.Equal(NotificationsApi.MaxDevices, await db.Devices.CountAsync(d => d.UserId == member, Ct));
    }

    [Theory]
    [InlineData(0)]
    [InlineData(1025)]
    public async Task A_device_with_no_token_or_one_too_long_is_refused(int length)
    {
        var member = Member();
        using var client = app.ClientFor(member);

        using var response = await client.PostAsJsonAsync("/api/v1/devices",
            new RegisterDeviceRequest(DevicePlatform.Android, length == 0 ? "   " : new string('t', length), null, null), Ct);

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        var problem = await response.Content.ReadFromJsonAsync<JsonElement>(Ct);
        Assert.Equal("A device token is required.", problem.GetProperty("errors").GetProperty("token")[0].GetString());
        await using var db = app.Context();
        Assert.False(await db.Devices.AnyAsync(d => d.UserId == member, Ct));
    }

    [Fact]
    public async Task A_token_of_1024_characters_is_taken()
    {
        using var client = app.ClientFor(Member());
        var token = $"{Guid.NewGuid():N}".PadRight(1024, 't');

        using var response = await client.PostAsJsonAsync("/api/v1/devices", new RegisterDeviceRequest(DevicePlatform.Android, token, null, null), Ct);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
    }

    [Theory]
    [InlineData(null, "auth")]
    [InlineData("p256dh", null)]
    [InlineData(" ", "auth")]
    public async Task A_web_push_subscription_without_both_its_keys_is_refused(string? p256dh, string? auth)
    {
        var member = Member();
        using var client = app.ClientFor(member);

        using var response = await client.PostAsJsonAsync("/api/v1/devices",
            new RegisterDeviceRequest(DevicePlatform.Web, $"https://push.example.test/{Guid.NewGuid():N}", p256dh, auth), Ct);

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        var problem = await response.Content.ReadFromJsonAsync<JsonElement>(Ct);
        Assert.Equal("Web push subscriptions need p256dh and auth keys.", problem.GetProperty("errors").GetProperty("p256dh")[0].GetString());
        await using var db = app.Context();
        Assert.False(await db.Devices.AnyAsync(d => d.UserId == member, Ct));
    }

    [Theory]
    [InlineData("http://push.example.test/1")]
    [InlineData("https://catalog-api/1")]
    [InlineData("https://localhost/1")]
    [InlineData("https://10.0.0.5/1")]
    [InlineData("https://[::1]/1")]
    [InlineData("https://push.example.test:8443/1")]
    [InlineData("https://me@push.example.test/1")]
    [InlineData("not an address")]
    public async Task A_web_push_subscription_to_an_address_that_can_not_be_a_push_services_is_refused(string address)
    {
        var member = Member();
        using var client = app.ClientFor(member);

        using var response = await client.PostAsJsonAsync("/api/v1/devices", new RegisterDeviceRequest(DevicePlatform.Web, address, "the-key", "the-auth"), Ct);

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        await using var db = app.Context();
        Assert.False(await db.Devices.AnyAsync(d => d.UserId == member, Ct));
    }

    [Fact]
    public async Task A_web_push_subscription_is_stored_with_its_keys()
    {
        var endpoint = $"https://push.example.test/{Guid.NewGuid():N}";
        using var client = app.ClientFor(Member());

        using var response = await client.PostAsJsonAsync("/api/v1/devices", new RegisterDeviceRequest(DevicePlatform.Web, endpoint, "the-key", "the-auth"), Ct);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal(DevicePlatform.Web, (await response.Content.ReadFromJsonAsync<DeviceDto>(Ct))!.Platform);
        await using var db = app.Context();
        var stored = await db.Devices.SingleAsync(d => d.Token == endpoint, Ct);
        Assert.Equal(("the-key", "the-auth"), (stored.P256dh, stored.Auth));
    }

    [Fact]
    public async Task A_removed_device_is_gone()
    {
        var token = $"token-{Guid.NewGuid():N}";
        using var client = app.ClientFor(Member());
        using var registered = await client.PostAsJsonAsync("/api/v1/devices", new RegisterDeviceRequest(DevicePlatform.Android, token, null, null), Ct);
        var device = await registered.Content.ReadFromJsonAsync<DeviceDto>(Ct);

        using var removed = await client.DeleteAsync($"/api/v1/devices/{device!.Id}", Ct);
        using var again = await client.DeleteAsync($"/api/v1/devices/{device.Id}", Ct);

        Assert.Equal(HttpStatusCode.NoContent, removed.StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, again.StatusCode);
        Assert.Empty(await NotificationsApp.GetAsync<List<DeviceDto>>(client, "/api/v1/devices"));
        await using var db = app.Context();
        Assert.False(await db.Devices.AnyAsync(d => d.Token == token, Ct));
    }

    [Fact]
    public async Task Removing_a_phone_wakes_the_worker_that_takes_it_off_the_hub()
    {
        using var client = app.ClientFor(Member());
        var phone = await RegisteredAsync(client, $"token-{Guid.NewGuid():N}");
        // One raised by another test, if any.
        await app.PhoneRemoved.WaitAsync(TimeSpan.Zero, Ct);
        var woken = app.PhoneRemoved.WaitAsync(Timeout.InfiniteTimeSpan, Ct);
        Assert.False(woken.IsCompleted);

        using var removed = await client.DeleteAsync($"/api/v1/devices/{phone.Id}", Ct);

        Assert.Equal(HttpStatusCode.NoContent, removed.StatusCode);
        await woken.WaitAsync(TimeSpan.FromSeconds(20), Ct);
    }

    [Fact]
    public async Task A_phone_is_removed_with_the_hub_out_of_reach_and_set_down_to_be_taken_off_it()
    {
        var member = Member();
        using var client = app.ClientFor(member);
        var (phone, other) = (await RegisteredAsync(client, $"token-{Guid.NewGuid():N}"), await RegisteredAsync(client, $"token-{Guid.NewGuid():N}"));
        var browser = new Device { Id = Guid.CreateVersion7(), UserId = member, Platform = DevicePlatform.Web, Token = $"https://push.example.test/{Guid.NewGuid():N}" };
        await using var db = app.Context();
        db.Devices.Add(browser);
        await db.SaveChangesAsync(Ct);
        // Any use of the hub throws.
        app.Configuration["NotificationHubs:ConnectionString"] = "not a connection string";
        try
        {
            foreach (var id in new[] { phone.Id, browser.Id })
            {
                using var removed = await client.DeleteAsync($"/api/v1/devices/{id}", Ct);
                Assert.Equal(HttpStatusCode.NoContent, removed.StatusCode);
            }
        }
        finally
        {
            app.Configuration["NotificationHubs:ConnectionString"] = null;
        }

        Guid[] all = [phone.Id, other.Id, browser.Id];
        Assert.Equal([phone.Id], await db.HubRemovals.Where(r => all.Contains(r.DeviceId)).Select(r => r.DeviceId).ToListAsync(Ct));
        Assert.Equal([other.Id], await db.Devices.Where(d => d.UserId == member).Select(d => d.Id).ToListAsync(Ct));
    }

    [Theory]
    [InlineData(DevicePlatform.Android)]
    [InlineData(DevicePlatform.Web)]
    public async Task Turning_alerts_on_for_a_device_turns_on_the_way_they_go_to_it_and_registering_again_does_not(DevicePlatform platform)
    {
        var member = Member();
        using var client = app.ClientFor(member);
        await using (var db = app.Context())
        {
            db.NotificationPreferences.Add(new NotificationPreferences { UserId = member, PushEnabled = false, WebPushEnabled = false, NewSeasons = false });
            await db.SaveChangesAsync(Ct);
        }
        var request = new RegisterDeviceRequest(platform, $"https://push.example.test/{Guid.NewGuid():N}", "p", "a");
        async Task<PreferencesDto> AfterAsync(bool turnOn)
        {
            using var response = await client.PostAsJsonAsync("/api/v1/devices", request with { TurnOn = turnOn }, Ct);
            response.EnsureSuccessStatusCode();
            return await NotificationsApp.GetAsync<PreferencesDto>(client, "/api/v1/preferences");
        }

        var again = await AfterAsync(turnOn: false);
        var on = await AfterAsync(turnOn: true);

        Assert.Equal((false, false), (again.PushEnabled, again.WebPushEnabled));
        Assert.Equal((platform == DevicePlatform.Android, platform == DevicePlatform.Web, false), (on.PushEnabled, on.WebPushEnabled, on.NewSeasons));
    }

    [Fact]
    public async Task Another_members_device_cannot_be_removed()
    {
        var token = $"token-{Guid.NewGuid():N}";
        using var owner = app.ClientFor(Member());
        using var other = app.ClientFor(Member());
        using var registered = await owner.PostAsJsonAsync("/api/v1/devices", new RegisterDeviceRequest(DevicePlatform.Android, token, null, null), Ct);
        var device = await registered.Content.ReadFromJsonAsync<DeviceDto>(Ct);

        using var response = await other.DeleteAsync($"/api/v1/devices/{device!.Id}", Ct);

        Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
        Assert.Equal([device], await NotificationsApp.GetAsync<List<DeviceDto>>(owner, "/api/v1/devices"));
    }

    // Inbox

    [Fact]
    public async Task The_inbox_is_the_members_own_newest_first_with_how_many_are_unread()
    {
        var member = Member();
        var show = Guid.NewGuid();
        var episode = Guid.NewGuid();
        var now = UtcNow;
        var oldest = await AddItemAsync(member, "Oldest", now.AddDays(-3), readAtUtc: now.AddDays(-2));
        var newest = await AddItemAsync(member, "Newest", now.AddHours(-1), NotificationKind.NewSeason, show, episode, "/shows/x");
        var middle = await AddItemAsync(member, "Middle", now.AddDays(-1));
        await AddItemAsync(Member(), "Somebody else's", now);
        using var client = app.ClientFor(member);

        var inbox = await NotificationsApp.GetAsync<InboxPageDto>(client, "/api/v1/inbox");

        Assert.Equal([newest, middle, oldest], inbox.Items.Select(i => i.Id));
        Assert.Equal(2, inbox.UnreadCount);
        Assert.Equal(
            new InboxItemDto(newest, NotificationKind.NewSeason, "Newest", "Body of Newest", "/shows/x", show, episode, now.AddHours(-1), IsRead: false),
            inbox.Items[0]);
        Assert.True(inbox.Items[2].IsRead);
    }

    [Fact]
    public async Task Unread_only_leaves_out_what_was_read_and_still_counts_the_unread()
    {
        var member = Member();
        var now = UtcNow;
        await AddItemAsync(member, "Read", now.AddHours(-1), readAtUtc: now);
        var unread = await AddItemAsync(member, "Unread", now.AddHours(-2));
        using var client = app.ClientFor(member);

        var inbox = await NotificationsApp.GetAsync<InboxPageDto>(client, "/api/v1/inbox?unreadOnly=true");

        Assert.Equal([unread], inbox.Items.Select(i => i.Id));
        Assert.Equal(1, inbox.UnreadCount);
    }

    [Fact]
    public async Task The_inbox_comes_in_pages_and_the_unread_count_is_of_all_of_them()
    {
        var member = Member();
        var now = UtcNow;
        var ids = new List<Guid>();
        for (var i = 0; i < 5; i++)
        {
            ids.Add(await AddItemAsync(member, $"Item {i}", now.AddMinutes(-i)));
        }
        using var client = app.ClientFor(member);

        var second = await NotificationsApp.GetAsync<InboxPageDto>(client, "/api/v1/inbox?page=2&pageSize=2");
        var last = await NotificationsApp.GetAsync<InboxPageDto>(client, "/api/v1/inbox?page=3&pageSize=2");
        var beyond = await NotificationsApp.GetAsync<InboxPageDto>(client, "/api/v1/inbox?page=4&pageSize=2");
        // A page before the first is the first, and a page of nothing is a page of one.
        var clamped = await NotificationsApp.GetAsync<InboxPageDto>(client, "/api/v1/inbox?page=0&pageSize=0");

        Assert.Equal(ids[2..4], second.Items.Select(i => i.Id));
        Assert.Equal(5, second.UnreadCount);
        Assert.Equal(ids[4..], last.Items.Select(i => i.Id));
        Assert.Empty(beyond.Items);
        Assert.Equal(5, beyond.UnreadCount);
        Assert.Equal(ids[..1], clamped.Items.Select(i => i.Id));
    }

    [Fact]
    public async Task A_page_is_never_more_than_a_hundred_items()
    {
        var member = Member();
        var now = UtcNow;
        await using (var db = app.Context())
        {
            db.Inbox.AddRange(Enumerable.Range(0, 101).Select(i => Item(member, $"Item {i}", now.AddSeconds(-i))));
            await db.SaveChangesAsync(Ct);
        }
        using var client = app.ClientFor(member);

        var inbox = await NotificationsApp.GetAsync<InboxPageDto>(client, "/api/v1/inbox?pageSize=5000");

        Assert.Equal(100, inbox.Items.Count);
        Assert.Equal(101, inbox.UnreadCount);
    }

    [Fact]
    public async Task An_item_marked_read_is_stamped_once_and_marking_it_again_changes_nothing()
    {
        var member = Member();
        var id = await AddItemAsync(member, "New episode", UtcNow.AddHours(-1));
        using var client = app.ClientFor(member);
        var readAt = UtcNow;

        using var first = await client.PostAsync($"/api/v1/inbox/{id}/read", null, Ct);
        app.Time.Advance(TimeSpan.FromMinutes(4));
        using var second = await client.PostAsync($"/api/v1/inbox/{id}/read", null, Ct);

        Assert.Equal(HttpStatusCode.NoContent, first.StatusCode);
        Assert.Equal(HttpStatusCode.NoContent, second.StatusCode);
        var inbox = await NotificationsApp.GetAsync<InboxPageDto>(client, "/api/v1/inbox");
        Assert.True(inbox.Items.Single().IsRead);
        Assert.Equal(0, inbox.UnreadCount);
        await using var db = app.Context();
        Assert.Equal(readAt, (await db.Inbox.SingleAsync(i => i.Id == id, Ct)).ReadAtUtc);
    }

    [Fact]
    public async Task Another_members_item_or_one_that_is_not_there_cannot_be_marked_read()
    {
        var id = await AddItemAsync(Member(), "Theirs", UtcNow.AddHours(-1));
        using var other = app.ClientFor(Member());

        using var theirs = await other.PostAsync($"/api/v1/inbox/{id}/read", null, Ct);
        using var missing = await other.PostAsync($"/api/v1/inbox/{Guid.NewGuid()}/read", null, Ct);

        Assert.Equal(HttpStatusCode.NotFound, theirs.StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, missing.StatusCode);
        await using var db = app.Context();
        Assert.Null((await db.Inbox.SingleAsync(i => i.Id == id, Ct)).ReadAtUtc);
    }

    [Fact]
    public async Task Read_all_marks_the_members_unread_items_and_leaves_the_rest_as_they_were()
    {
        var member = Member();
        var neighbour = Member();
        var now = UtcNow;
        var readBefore = await AddItemAsync(member, "Read yesterday", now.AddDays(-2), readAtUtc: now.AddDays(-1));
        var one = await AddItemAsync(member, "One", now.AddHours(-2));
        var two = await AddItemAsync(member, "Two", now.AddHours(-1));
        var theirs = await AddItemAsync(neighbour, "Theirs", now.AddHours(-1));
        using var client = app.ClientFor(member);

        using var response = await client.PostAsync("/api/v1/inbox/read-all", null, Ct);

        Assert.Equal(HttpStatusCode.NoContent, response.StatusCode);
        Assert.Equal(0, (await NotificationsApp.GetAsync<InboxPageDto>(client, "/api/v1/inbox")).UnreadCount);
        await using var db = app.Context();
        var read = await db.Inbox.Where(i => i.UserId == member || i.UserId == neighbour).ToDictionaryAsync(i => i.Id, i => i.ReadAtUtc, Ct);
        Assert.Equal(now.AddDays(-1), read[readBefore]);
        Assert.Equal(now, read[one]);
        Assert.Equal(now, read[two]);
        Assert.Null(read[theirs]);
    }

    // Export

    [Fact]
    public async Task The_export_holds_what_the_service_keeps_about_the_member_and_nothing_of_anyone_elses()
    {
        var member = Member();
        var neighbour = Member();
        var muted = Guid.NewGuid();
        var unmuted = Guid.NewGuid();
        var now = UtcNow;
        using var client = app.ClientFor(member, "cy@example.test");
        using var other = app.ClientFor(neighbour, "neighbour@example.test");
        using var prefs = await client.PutAsJsonAsync("/api/v1/preferences", Quiet, Ct);
        using var mute = await client.PutAsJsonAsync($"/api/v1/shows/{muted}/preferences", new UpdateShowPreferenceRequest(true), Ct);
        using var unmute = await client.PutAsJsonAsync($"/api/v1/shows/{unmuted}/preferences", new UpdateShowPreferenceRequest(false), Ct);
        using var device = await client.PostAsJsonAsync("/api/v1/devices", new RegisterDeviceRequest(DevicePlatform.iOS, $"token-{Guid.NewGuid():N}", null, null), Ct);
        await AddItemAsync(member, "Later", now.AddHours(-1));
        await AddItemAsync(member, "Earlier", now.AddHours(-5), readAtUtc: now.AddHours(-4));
        using var theirPrefs = await other.PutAsJsonAsync("/api/v1/preferences", Quiet, Ct);
        using var theirMute = await other.PutAsJsonAsync($"/api/v1/shows/{Guid.NewGuid()}/preferences", new UpdateShowPreferenceRequest(true), Ct);
        using var theirDevice = await other.PostAsJsonAsync("/api/v1/devices", new RegisterDeviceRequest(DevicePlatform.Android, $"token-{Guid.NewGuid():N}", null, null), Ct);
        await AddItemAsync(neighbour, "Somebody else's", now);

        var export = (await NotificationsApp.GetAsync<JsonElement>(client, "/api/v1/me/export")).GetProperty("notifications");

        Assert.Equal("cy@example.test", export.GetProperty("preferences").GetProperty("email").GetString());
        Assert.Equal("22:00:00", export.GetProperty("preferences").GetProperty("quietHoursStart").GetString());
        Assert.Equal([muted], export.GetProperty("mutedShows").EnumerateArray().Select(s => s.GetGuid()));
        Assert.Equal(
            new[] { (muted, true), (unmuted, false) }.OrderBy(p => p.Item1),
            export.GetProperty("showPreferences").EnumerateArray().Select(p => (p.GetProperty("showId").GetGuid(), p.GetProperty("muted").GetBoolean())).OrderBy(p => p.Item1));
        var exportedDevice = Assert.Single(export.GetProperty("devices").EnumerateArray());
        Assert.Equal((int)DevicePlatform.iOS, exportedDevice.GetProperty("platform").GetInt32());
        Assert.Equal(now, exportedDevice.GetProperty("createdAtUtc").GetDateTime());
        // Oldest first.
        Assert.Equal(["Earlier", "Later"], export.GetProperty("inbox").EnumerateArray().Select(i => i.GetProperty("title").GetString()));
        Assert.Equal(now.AddHours(-4), export.GetProperty("inbox")[0].GetProperty("readAtUtc").GetDateTime());
        Assert.Equal(JsonValueKind.Null, export.GetProperty("inbox")[1].GetProperty("readAtUtc").ValueKind);
        Assert.DoesNotContain("neighbour@example.test", export.GetRawText(), StringComparison.Ordinal);
        Assert.DoesNotContain("Somebody else", export.GetRawText(), StringComparison.Ordinal);
    }

    [Fact]
    public async Task The_export_of_a_member_the_service_knows_nothing_of_is_empty_and_stores_nothing()
    {
        var member = Member();
        using var client = app.ClientFor(member, "dee@example.test");

        var export = (await NotificationsApp.GetAsync<JsonElement>(client, "/api/v1/me/export")).GetProperty("notifications");

        Assert.Equal(JsonValueKind.Null, export.GetProperty("preferences").ValueKind);
        Assert.All(ExportLists, list => Assert.Equal(0, export.GetProperty(list).GetArrayLength()));
        await using var db = app.Context();
        Assert.False(await db.NotificationPreferences.AnyAsync(p => p.UserId == member, Ct));
    }

    // Web push key

    // A pair made with openssl for this test and used nowhere else.
    private const string PrivateKey = "sONynMFKYZp7tFltRmWZfEpiyXh8DcGN6cBTxdTsq34";
    private const string PublicKey = "BDEaVPKFkDe_0Q3VXTcZqW8mpS_KXnoKWQmWy07CezWnLN6G4ZYcGUBMsDRrQdxGZ1_3XjSaH353My7ZRU4OFQY";

    [Fact]
    public async Task The_web_push_key_is_a_visitors_to_read_once_one_is_configured()
    {
        using var without = await app.Visitor.GetAsync("/api/v1/webpush/public-key", Ct);
        app.Configuration["WebPush:PrivateKey"] = PrivateKey;
        try
        {
            var with = await NotificationsApp.GetAsync<JsonElement>(app.Visitor, "/api/v1/webpush/public-key");

            Assert.Equal(HttpStatusCode.NotFound, without.StatusCode);
            Assert.Equal(PublicKey, with.GetProperty("publicKey").GetString());
        }
        finally
        {
            app.Configuration["WebPush:PrivateKey"] = null;
        }
    }

    // Test notification

    [Fact]
    public async Task A_test_says_what_became_of_it_each_way_leaves_nothing_behind_and_is_limited()
    {
        var member = Member();
        using var client = app.ClientFor(member, "ann@example.com");

        for (var i = 0; i < NotificationsApp.TestsPerHour; i++)
        {
            using var response = await client.PostAsync("/api/v1/test", null, Ct);

            Assert.Equal(HttpStatusCode.OK, response.StatusCode);
            // Nothing is configured to send push here, and email is off until a member turns it on.
            Assert.Equal([new(DeliveryChannel.Push, TestOutcome.NotSetUp), new(DeliveryChannel.WebPush, TestOutcome.NotSetUp), new(DeliveryChannel.Email, TestOutcome.Off)],
                (await response.Content.ReadFromJsonAsync<TestResultDto[]>(Ct))!);
        }
        using var refused = await client.PostAsync("/api/v1/test", null, Ct);
        using var another = app.ClientFor(Member());
        using var theirs = await another.PostAsync("/api/v1/test", null, Ct);
        using var visitors = await app.Visitor.PostAsync("/api/v1/test", null, Ct);

        Assert.Equal((HttpStatusCode.TooManyRequests, HttpStatusCode.OK, HttpStatusCode.Unauthorized), (refused.StatusCode, theirs.StatusCode, visitors.StatusCode));
        await using var db = app.Context();
        Assert.False(await db.Inbox.AnyAsync(i => i.UserId == member, Ct) || await db.Deliveries.AnyAsync(d => d.UserId == member, Ct));
    }

    [Fact]
    public async Task A_test_goes_to_the_members_own_devices()
    {
        var member = Member();
        using var client = app.ClientFor(member);
        // Not a push service's address, so nothing leaves the test: the sender takes such a browser off.
        Device Web(string userId) => new() { Id = Guid.CreateVersion7(), UserId = userId, Platform = DevicePlatform.Web, Token = $"http://localhost/{Guid.NewGuid():N}", P256dh = "p", Auth = "a" };
        async Task<TestOutcome> BrowserAsync()
        {
            using var response = await client.PostAsync("/api/v1/test", null, Ct);
            return (await response.Content.ReadFromJsonAsync<TestResultDto[]>(Ct))!.Single(r => r.Channel == DeliveryChannel.WebPush).Outcome;
        }
        await using var db = app.Context();
        db.Devices.Add(Web(Member()));
        await db.SaveChangesAsync(Ct);
        app.Configuration["WebPush:PrivateKey"] = PrivateKey;
        try
        {
            Assert.Equal(TestOutcome.NoDevice, await BrowserAsync());

            db.Devices.Add(Web(member));
            await db.SaveChangesAsync(Ct);
            Assert.Equal(TestOutcome.Failed, await BrowserAsync());
            Assert.False(await db.Devices.AnyAsync(d => d.UserId == member, Ct));
        }
        finally
        {
            app.Configuration["WebPush:PrivateKey"] = null;
        }
    }

    // Digest preview

    [Fact]
    public async Task The_digest_preview_lists_the_week_ahead_for_the_shows_followed_and_not_muted_and_what_the_inbox_took_in_this_week()
    {
        var member = Member();
        var harbor = Guid.NewGuid();
        var mutedShow = Guid.NewGuid();
        // Minutes past the fixture's start at most, so the dates below are the ones the lines name.
        var now = app.Time.GetUtcNow();
        Assert.Equal(new DateOnly(2031, 5, 7), DateOnly.FromDateTime(now.UtcDateTime));
        await using (var db = app.Context())
        {
            db.UserShows.AddRange(
                new UserShow { Followed = true, UserId = member, ShowId = harbor, FollowedAtUtc = now.UtcDateTime },
                new UserShow { Followed = true, UserId = member, ShowId = mutedShow, FollowedAtUtc = now.UtcDateTime });
            db.ShowPreferences.Add(new ShowPreference { UserId = member, ShowId = mutedShow, Muted = true });
            db.Inbox.AddRange(
                Item(member, "Harbor", now.UtcDateTime.AddDays(-1), NotificationKind.NewEpisode, harbor),
                Item(member, "Harbor", now.UtcDateTime.AddDays(-2), NotificationKind.NewEpisode, harbor),
                Item(member, "Harbor", now.UtcDateTime.AddDays(-8), NotificationKind.NewEpisode, harbor),
                Item(member, "Night Shift", now.UtcDateTime.AddDays(-3), NotificationKind.StatusChange, Guid.NewGuid(), link: "/shows/night-shift"),
                Item(Member(), "Somebody else's", now.UtcDateTime.AddDays(-1), NotificationKind.StatusChange, Guid.NewGuid()));
            await db.SaveChangesAsync(Ct);
        }
        Uri? asked = null;
        app.Schedule = request =>
        {
            asked = request.RequestUri;
            return new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = JsonContent.Create(new[]
                {
                    new ScheduledEpisode(harbor, "Harbor", new ScheduleEpisode(2, 3, "Low Tide", now.AddDays(5))),
                    new ScheduledEpisode(harbor, "Harbor", new ScheduleEpisode(3, 1, "New Docks", now.AddDays(2))),
                    new ScheduledEpisode(harbor, "Harbor", new ScheduleEpisode(3, 2, "No Date Yet", null)),
                }),
            };
        };
        using var client = app.ClientFor(member);

        DigestDto digest;
        try
        {
            digest = await NotificationsApp.GetAsync<DigestDto>(client, "/api/v1/digest/preview");
        }
        finally
        {
            app.Schedule = null;
        }

        Assert.NotNull(asked);
        Assert.Contains($"showIds={harbor}", asked.Query, StringComparison.Ordinal);
        Assert.DoesNotContain(mutedShow.ToString(), asked.Query, StringComparison.Ordinal);
        Assert.Equal("TV Tracker: your week, 2 episodes coming up", digest.Subject);
        Assert.Equal(["Coming up this week", "News about your shows", "Out since last week"], digest.Sections.Select(s => s.Heading));
        Assert.Equal(
            [
                new DigestLine("Fri 9 May · Harbor S03E01 \"New Docks\" · season premiere", $"/shows/{harbor}"),
                new DigestLine("Mon 12 May · Harbor S02E03 \"Low Tide\"", $"/shows/{harbor}"),
            ],
            digest.Sections[0].Lines);
        Assert.Equal([new DigestLine("Night Shift: Body of Night Shift", "/shows/night-shift")], digest.Sections[1].Lines);
        Assert.Equal([new DigestLine("Harbor: 2 new episodes", $"/shows/{harbor}")], digest.Sections[2].Lines);
    }

    [Fact]
    public async Task The_digest_preview_of_a_member_who_follows_nothing_has_no_sections_and_does_not_ask_the_catalog()
    {
        var member = Member();
        using var client = app.ClientFor(member);

        // The catalog can't be reached here: a preview that asked it would fail.
        var digest = await NotificationsApp.GetAsync<DigestDto>(client, "/api/v1/digest/preview");

        Assert.Equal("TV Tracker: your week", digest.Subject);
        Assert.Empty(digest.Sections);
        await using var db = app.Context();
        Assert.True(await db.NotificationPreferences.AnyAsync(p => p.UserId == member, Ct));
    }

    [Fact]
    public async Task With_the_catalog_down_the_digest_preview_says_so_rather_than_fail()
    {
        var member = Member();
        await using (var db = app.Context())
        {
            db.UserShows.Add(new UserShow { Followed = true, UserId = member, ShowId = Guid.NewGuid(), FollowedAtUtc = app.Time.GetUtcNow().UtcDateTime });
            await db.SaveChangesAsync(Ct);
        }
        using var client = app.ClientFor(member);

        using var response = await client.GetAsync("/api/v1/digest/preview", Ct);

        Assert.Equal(HttpStatusCode.ServiceUnavailable, response.StatusCode);
        Assert.Contains("The catalog can't be reached right now", await response.Content.ReadAsStringAsync(Ct), StringComparison.Ordinal);
    }

    private async Task<Guid> AddItemAsync(string userId, string title, DateTime createdAtUtc, NotificationKind kind = NotificationKind.NewEpisode,
        Guid? showId = null, Guid? episodeId = null, string? link = null, DateTime? readAtUtc = null)
    {
        var item = Item(userId, title, createdAtUtc, kind, showId, episodeId, link, readAtUtc);
        await using var db = app.Context();
        db.Inbox.Add(item);
        await db.SaveChangesAsync(Ct);
        return item.Id;
    }

    private static InboxItem Item(string userId, string title, DateTime createdAtUtc, NotificationKind kind = NotificationKind.NewEpisode,
        Guid? showId = null, Guid? episodeId = null, string? link = null, DateTime? readAtUtc = null) => new()
        {
            Id = Guid.NewGuid(),
            UserId = userId,
            Kind = kind,
            Title = title,
            Body = $"Body of {title}",
            Link = link,
            ShowId = showId ?? Guid.NewGuid(),
            EpisodeId = episodeId,
            SourceEventId = Guid.NewGuid(),
            CreatedAtUtc = createdAtUtc,
            ReadAtUtc = readAtUtc,
        };
}
