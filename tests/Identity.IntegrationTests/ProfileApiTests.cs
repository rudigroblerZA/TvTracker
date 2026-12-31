using System.Net;
using System.Net.Http.Json;
using System.Text.Json.Nodes;
using Identity.API.Apis;
using Identity.Data;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using TvTracker.IntegrationEvents;
using TvTracker.Tests;

namespace Identity.IntegrationTests;

/// <summary>
/// A member's profile, picture, data export and the deleting of their account, asked over HTTP
/// (<see cref="IdentityApp"/>). Each test is a member of its own.
/// </summary>
public sealed class ProfileApiTests(IdentityApp app) : IClassFixture<IdentityApp>, IDisposable
{
    // The smallest thing that reads as a PNG: its eight-byte signature and a little after it.
    private static readonly byte[] Png = [0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A, 1, 2, 3, 4];

    private readonly string userId = $"member-{Guid.NewGuid():N}";
    private HttpClient? signedIn;

    private HttpClient Member => signedIn ??= app.ClientFor(userId, "Ines Castro", "ines@example.test");

    // Where this test's member keeps a picture elsewhere on the web.
    private string Elsewhere => $"https://img.test/{userId}.png";

    private string Kept => $"avatars/{userId}?v={IdentityApp.Now.ToUnixTimeMilliseconds()}";

    public void Dispose() => signedIn?.Dispose();

    [Fact]
    public async Task A_profile_is_for_its_member()
    {
        foreach (var url in new[] { "/api/v1/profile", "/api/v1/account/export", "/api/v1/me/plan", "/api/v1/me/family", "/api/v1/admin/flags" })
        {
            using var response = await app.Visitor.GetAsync(url, Ct);
            Assert.True(response.StatusCode == HttpStatusCode.Unauthorized, $"{url} answered {(int)response.StatusCode}");
        }
        using var delete = await app.Visitor.DeleteAsync("/api/v1/account", Ct);
        using var branding = await app.Visitor.PutAsJsonAsync("/api/v1/admin/branding", new { appName = "Mine" }, Ct);
        Assert.Equal(HttpStatusCode.Unauthorized, delete.StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, branding.StatusCode);
    }

    [Fact]
    public async Task The_first_read_makes_the_profile_from_the_sign_in_and_tells_the_other_services_once()
    {
        var profile = await IdentityApp.GetAsync<ProfileDto>(Member, "/api/v1/profile");
        var again = await IdentityApp.GetAsync<ProfileDto>(Member, "/api/v1/profile");

        Assert.Equal(new ProfileDto(userId, "Ines Castro", "ines@example.test", null, "UTC", "US", "en"), profile);
        Assert.Equal(profile, again);
        var registered = Assert.Single(app.Bus.Of<UserRegisteredIntegrationEvent>(), e => e.UserId == userId);
        Assert.Equal(("Ines Castro", "ines@example.test"), (registered.DisplayName, registered.Email));
    }

    [Fact]
    public async Task An_address_changed_at_sign_in_reaches_the_profile_and_the_other_services_once()
    {
        await IdentityApp.GetAsync<ProfileDto>(Member, "/api/v1/profile");
        using var moved = app.ClientFor(userId, "Ines Castro", "new@example.test");

        var profile = await IdentityApp.GetAsync<ProfileDto>(moved, "/api/v1/profile");
        await IdentityApp.GetAsync<ProfileDto>(moved, "/api/v1/profile");

        Assert.Equal("new@example.test", profile!.Email);
        Assert.Equal("new@example.test", Assert.Single(app.Bus.Of<UserProfileUpdatedIntegrationEvent>(), e => e.UserId == userId).Email);
    }

    [Fact]
    public async Task An_address_still_to_be_confirmed_isnt_taken_over_until_it_is()
    {
        await IdentityApp.GetAsync<ProfileDto>(Member, "/api/v1/profile");
        using var unconfirmed = app.ClientFor(userId, "Ines Castro", "somebody@example.test");
        unconfirmed.DefaultRequestHeaders.Add(TestSignIn.EmailVerifiedHeader, "false");
        using var confirmed = app.ClientFor(userId, "Ines Castro", "somebody@example.test");
        confirmed.DefaultRequestHeaders.Add(TestSignIn.EmailVerifiedHeader, "true");

        Assert.Equal("ines@example.test", (await IdentityApp.GetAsync<ProfileDto>(unconfirmed, "/api/v1/profile"))!.Email);
        Assert.DoesNotContain(app.Bus.Of<UserProfileUpdatedIntegrationEvent>(), e => e.UserId == userId);
        Assert.Equal("somebody@example.test", (await IdentityApp.GetAsync<ProfileDto>(confirmed, "/api/v1/profile"))!.Email);
    }

    [Fact]
    public async Task An_address_still_to_be_confirmed_is_neither_a_new_profiles_nor_taken_by_saving_one()
    {
        var id = $"unconfirmed-{Guid.NewGuid():N}";
        using var unconfirmed = app.ClientFor(id, "Ines Castro", "somebody@example.test");
        unconfirmed.DefaultRequestHeaders.Add(TestSignIn.EmailVerifiedHeader, "false");

        Assert.Null((await IdentityApp.GetAsync<ProfileDto>(unconfirmed, "/api/v1/profile"))!.Email);
        using var saved = await unconfirmed.PutAsJsonAsync("/api/v1/profile", new UpdateProfileRequest("Ines", null, "UTC", "ZA", "en"),
            TestContext.Current.CancellationToken);

        Assert.Equal(HttpStatusCode.OK, saved.StatusCode);
        Assert.Null((await IdentityApp.GetAsync<ProfileDto>(unconfirmed, "/api/v1/profile"))!.Email);
        Assert.Null(Assert.Single(app.Bus.Of<UserRegisteredIntegrationEvent>(), e => e.UserId == id).Email);
        Assert.Null(Assert.Single(app.Bus.Of<UserProfileUpdatedIntegrationEvent>(), e => e.UserId == id).Email);

        using var confirmed = app.ClientFor(id, "Ines Castro", "somebody@example.test");
        confirmed.DefaultRequestHeaders.Add(TestSignIn.EmailVerifiedHeader, "true");
        Assert.Equal("somebody@example.test", (await IdentityApp.GetAsync<ProfileDto>(confirmed, "/api/v1/profile"))!.Email);
    }

    [Fact]
    public async Task A_member_whose_sign_in_carries_no_name_is_a_new_user()
    {
        using var nameless = app.ClientFor($"nameless-{Guid.NewGuid():N}");

        var profile = await IdentityApp.GetAsync<ProfileDto>(nameless, "/api/v1/profile");

        Assert.Equal(("New user", (string?)null), (profile.DisplayName, profile.Email));
    }

    [Fact]
    public async Task Saving_a_profile_tidies_it_and_tells_the_other_services()
    {
        app.Outside.Serve(Elsewhere, Png);

        using var saved = await Member.PutAsJsonAsync("/api/v1/profile",
            new UpdateProfileRequest("  Ines C.  ", $" {Elsewhere} ", "Europe/Lisbon", "pt", "pt-PT"), Ct);
        var profile = await saved.Content.ReadFromJsonAsync<ProfileDto>(Ct);

        Assert.Equal(HttpStatusCode.OK, saved.StatusCode);
        Assert.Equal(new ProfileDto(userId, "Ines C.", "ines@example.test", Elsewhere, "Europe/Lisbon", "PT", "pt-PT", Kept, true), profile);
        Assert.Equal(profile, await IdentityApp.GetAsync<ProfileDto>(Member, "/api/v1/profile"));
        var updated = Assert.Single(app.Bus.Of<UserProfileUpdatedIntegrationEvent>(), e => e.UserId == userId);
        Assert.Equal(("Ines C.", "Europe/Lisbon", "PT", "pt-PT", Kept), (updated.DisplayName, updated.TimeZone, updated.Region, updated.Language, updated.Avatar));
    }

    [Fact]
    public async Task A_picture_elsewhere_is_fetched_once_and_kept_and_nobody_else_is_sent_to_where_it_came_from()
    {
        app.Outside.Serve(Elsewhere, Png);

        using var saved = await Member.PutAsJsonAsync("/api/v1/profile", new UpdateProfileRequest("Ines", Elsewhere, "UTC", "US", "en"), Ct);
        using var again = await Member.PutAsJsonAsync("/api/v1/profile", new UpdateProfileRequest("Ines C.", Elsewhere, "UTC", "US", "en"), Ct);
        using var picture = await app.Visitor.GetAsync($"/api/v1/avatars/{userId}", Ct);

        Assert.Equal(HttpStatusCode.OK, saved.StatusCode);
        Assert.Equal(HttpStatusCode.OK, again.StatusCode);
        // Asked for when the address was given, not on every save, and never by whoever looks at the member.
        Assert.Single(app.Outside.Asked, r => r.Url.AbsoluteUri == Elsewhere);
        Assert.Equal("image/png", picture.Content.Headers.ContentType?.MediaType);
        Assert.Equal(Png, await picture.Content.ReadAsByteArrayAsync(Ct));
        // What the other services hear, and so what other members are sent, is the kept picture's path alone.
        var told = app.Bus.Of<UserProfileUpdatedIntegrationEvent>().Where(e => e.UserId == userId).ToList();
        Assert.Equal(2, told.Count);
        Assert.All(told, e => Assert.Equal(Kept, e.Avatar));
    }

    [Theory]
    [InlineData("https://127.0.0.1/a.png")]
    [InlineData("https://[::1]/a.png")]
    [InlineData("https://10.0.0.8/a.png")]
    [InlineData("https://192.168.1.1/a.png")]
    [InlineData("https://169.254.169.254/latest/meta-data/")]
    [InlineData("https://someone:secret@img.test/a.png")]
    public async Task A_picture_address_inside_the_network_is_refused_without_being_asked(string address)
    {
        using var refused = await Member.PutAsJsonAsync("/api/v1/profile", new UpdateProfileRequest("Ines", address, "UTC", "US", "en"), Ct);
        var problem = await refused.Content.ReadFromJsonAsync<JsonObject>(Ct);

        Assert.Equal(HttpStatusCode.BadRequest, refused.StatusCode);
        Assert.Equal(["avatarUrl"], problem!["errors"]!.AsObject().Select(e => e.Key).Order());
        Assert.DoesNotContain(app.Outside.Asked, r => r.Url.Host == new Uri(address).Host && r.Url.AbsolutePath == new Uri(address).AbsolutePath);
        Assert.DoesNotContain(app.Bus.Of<UserProfileUpdatedIntegrationEvent>(), e => e.UserId == userId);
        var profile = await IdentityApp.GetAsync<ProfileDto>(Member, "/api/v1/profile");
        Assert.Equal(((string?)null, (string?)null), (profile.AvatarUrl, profile.Avatar));
    }

    [Fact]
    public async Task A_picture_address_that_sends_the_fetch_inside_or_isnt_a_small_picture_is_refused()
    {
        var inside = $"https://img.test/{userId}/inside";
        var script = $"https://img.test/{userId}/script.png";
        var page = $"https://img.test/{userId}/page";
        var huge = $"https://img.test/{userId}/huge.png";
        var gone = $"https://img.test/{userId}/gone.png";
        app.Outside.Pictures[inside] = () => new HttpResponseMessage(HttpStatusCode.Found) { Headers = { Location = new Uri("https://169.254.169.254/latest/meta-data/") } };
        app.Outside.Serve(script, "<svg xmlns=\"http://www.w3.org/2000/svg\" onload=\"alert(1)\"/>"u8.ToArray());
        app.Outside.Serve(page, Png, "text/html");
        var tooBig = new byte[Identity.API.Services.AvatarFetcher.MaxBytes + 1];
        Png.CopyTo(tooBig, 0);
        app.Outside.Serve(huge, tooBig);
        app.Outside.Pictures[gone] = () => new HttpResponseMessage(HttpStatusCode.NotFound);

        foreach (var address in new[] { inside, script, page, huge, gone })
        {
            using var refused = await Member.PutAsJsonAsync("/api/v1/profile", new UpdateProfileRequest("Ines", address, "UTC", "US", "en"), Ct);
            Assert.True(refused.StatusCode == HttpStatusCode.BadRequest, $"{address} answered {(int)refused.StatusCode}");
        }

        Assert.DoesNotContain(app.Outside.Asked, r => r.Url.Host == "169.254.169.254");
        using var picture = await app.Visitor.GetAsync($"/api/v1/avatars/{userId}", Ct);
        Assert.Equal(HttpStatusCode.NotFound, picture.StatusCode);
        Assert.DoesNotContain(app.Bus.Of<UserProfileUpdatedIntegrationEvent>(), e => e.UserId == userId);
    }

    [Fact]
    public async Task A_profile_that_doesnt_make_sense_is_refused_and_names_each_problem()
    {
        using var refused = await Member.PutAsJsonAsync("/api/v1/profile",
            new UpdateProfileRequest("   ", "http://img.test/not-secure.jpg", "Mars/Olympus", "USA", ""), Ct);
        var problem = await refused.Content.ReadFromJsonAsync<JsonObject>(Ct);

        Assert.Equal(HttpStatusCode.BadRequest, refused.StatusCode);
        Assert.Equal(["avatarUrl", "displayName", "language", "region", "timeZone"], problem!["errors"]!.AsObject().Select(e => e.Key).Order());
        Assert.DoesNotContain(app.Bus.Of<UserProfileUpdatedIntegrationEvent>(), e => e.UserId == userId);
    }

    [Fact]
    public async Task An_uploaded_picture_becomes_the_avatar_and_anyone_can_fetch_it()
    {
        using var uploaded = await Member.PutAsJsonAsync("/api/v1/me/avatar", new UploadAvatarRequest(Png), Ct);
        var profile = await uploaded.Content.ReadFromJsonAsync<ProfileDto>(Ct);
        using var picture = await app.Visitor.GetAsync($"/api/v1/avatars/{userId}", Ct);

        Assert.True(profile!.AvatarUploaded);
        Assert.Equal($"avatars/{userId}?v={IdentityApp.Now.ToUnixTimeMilliseconds()}", profile.Avatar);
        Assert.Equal(HttpStatusCode.OK, picture.StatusCode);
        Assert.Equal("image/png", picture.Content.Headers.ContentType?.MediaType);
        Assert.Equal(Png, await picture.Content.ReadAsByteArrayAsync(Ct));
        // Served as a picture and nothing else, whatever the bytes turn out to hold.
        Assert.Equal("nosniff", picture.Headers.GetValues("X-Content-Type-Options").Single());
        Assert.Equal(profile.Avatar, app.Bus.Of<UserProfileUpdatedIntegrationEvent>().Last(e => e.UserId == userId).Avatar);
    }

    [Fact]
    public async Task What_isnt_a_picture_or_is_too_big_is_refused()
    {
        var tooBig = new byte[ProfileAvatar.MaxBytes + 1];
        Png.CopyTo(tooBig, 0);

        using var notAPicture = await Member.PutAsJsonAsync("/api/v1/me/avatar", new UploadAvatarRequest("<svg onload=alert(1)>"u8.ToArray()), Ct);
        using var nothing = await Member.PutAsJsonAsync("/api/v1/me/avatar", new UploadAvatarRequest(null), Ct);
        using var big = await Member.PutAsJsonAsync("/api/v1/me/avatar", new UploadAvatarRequest(tooBig), Ct);
        using var picture = await app.Visitor.GetAsync($"/api/v1/avatars/{userId}", Ct);

        Assert.Equal(HttpStatusCode.BadRequest, notAPicture.StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, nothing.StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, big.StatusCode);
        Assert.Contains("too big", await big.Content.ReadAsStringAsync(Ct), StringComparison.Ordinal);
        Assert.Equal(HttpStatusCode.NotFound, picture.StatusCode);
    }

    [Fact]
    public async Task An_upload_takes_the_place_of_a_fetched_picture_and_removing_it_leaves_none()
    {
        app.Outside.Serve(Elsewhere, Png);
        using var linked = await Member.PutAsJsonAsync("/api/v1/profile", new UpdateProfileRequest("Ines", Elsewhere, "UTC", "US", "en"), Ct);
        using var uploaded = await Member.PutAsJsonAsync("/api/v1/me/avatar", new UploadAvatarRequest(Png), Ct);
        var replaced = await uploaded.Content.ReadFromJsonAsync<ProfileDto>(Ct);

        using var removed = await Member.DeleteAsync("/api/v1/me/avatar", Ct);
        var profile = await removed.Content.ReadFromJsonAsync<ProfileDto>(Ct);
        using var picture = await app.Visitor.GetAsync($"/api/v1/avatars/{userId}", Ct);

        // The address goes with the picture fetched from it, so nothing brings it back unasked.
        Assert.Equal((true, (string?)null), (replaced!.AvatarUploaded, replaced.AvatarUrl));
        Assert.Equal((false, (string?)null, (string?)null), (profile!.AvatarUploaded, profile.AvatarUrl, profile.Avatar));
        Assert.Equal(HttpStatusCode.NotFound, picture.StatusCode);
    }

    [Fact]
    public async Task Taking_the_address_away_keeps_the_picture()
    {
        app.Outside.Serve(Elsewhere, Png);
        using var linked = await Member.PutAsJsonAsync("/api/v1/profile", new UpdateProfileRequest("Ines", Elsewhere, "UTC", "US", "en"), Ct);

        using var cleared = await Member.PutAsJsonAsync("/api/v1/profile", new UpdateProfileRequest("Ines", null, "UTC", "US", "en"), Ct);
        var profile = await cleared.Content.ReadFromJsonAsync<ProfileDto>(Ct);

        Assert.Equal((true, (string?)null, Kept), (profile!.AvatarUploaded, profile.AvatarUrl, profile.Avatar));
    }

    [Fact]
    public async Task An_address_saved_before_pictures_were_fetched_shows_nothing_until_the_profile_is_saved_again()
    {
        await IdentityApp.GetAsync<ProfileDto>(Member, "/api/v1/profile");
        await using (var db = app.Context())
        {
            await db.Profiles.Where(p => p.UserId == userId).ExecuteUpdateAsync(p => p.SetProperty(x => x.AvatarUrl, Elsewhere), Ct);
        }
        app.Outside.Serve(Elsewhere, Png);

        var before = await IdentityApp.GetAsync<ProfileDto>(Member, "/api/v1/profile");
        using var saved = await Member.PutAsJsonAsync("/api/v1/profile", new UpdateProfileRequest("Ines", Elsewhere, "UTC", "US", "en"), Ct);
        var after = await saved.Content.ReadFromJsonAsync<ProfileDto>(Ct);

        Assert.Equal((Elsewhere, (string?)null), (before.AvatarUrl, before.Avatar));
        Assert.Equal((Elsewhere, Kept), (after!.AvatarUrl, after.Avatar));
    }

    [Fact]
    public async Task An_address_saved_before_pictures_were_fetched_that_cant_be_fetched_is_forgotten_and_the_rest_is_saved()
    {
        await IdentityApp.GetAsync<ProfileDto>(Member, "/api/v1/profile");
        await using (var db = app.Context())
        {
            await db.Profiles.Where(p => p.UserId == userId).ExecuteUpdateAsync(p => p.SetProperty(x => x.AvatarUrl, Elsewhere), Ct);
        }
        app.Outside.Pictures[Elsewhere] = () => new HttpResponseMessage(HttpStatusCode.NotFound);

        // As the settings page sends it: the address it was given, with what the member changed.
        using var saved = await Member.PutAsJsonAsync("/api/v1/profile", new UpdateProfileRequest("Ines C.", Elsewhere, "Europe/Lisbon", "PT", "pt-PT"), Ct);
        var after = await saved.Content.ReadFromJsonAsync<ProfileDto>(Ct);
        // Given anew, it is refused like any other that can't be fetched.
        using var again = await Member.PutAsJsonAsync("/api/v1/profile", new UpdateProfileRequest("Ines C.", Elsewhere, "Europe/Lisbon", "PT", "pt-PT"), Ct);

        Assert.Equal(HttpStatusCode.OK, saved.StatusCode);
        Assert.Equal(("Ines C.", "Europe/Lisbon", "PT", "pt-PT"), (after!.DisplayName, after.TimeZone, after.Region, after.Language));
        Assert.Equal(((string?)null, (string?)null, false), (after.AvatarUrl, after.Avatar, after.AvatarUploaded));
        Assert.Equal(HttpStatusCode.BadRequest, again.StatusCode);
    }

    private Task BackfillAsync() => new Identity.API.Services.AvatarBackfill(app.Services.GetRequiredService<IServiceScopeFactory>(), app.Time,
        NullLogger<Identity.API.Services.AvatarBackfill>.Instance).RunAsync(Ct);

    private async Task GiveAddressAsync()
    {
        await IdentityApp.GetAsync<ProfileDto>(Member, "/api/v1/profile");
        await using var db = app.Context();
        await db.Profiles.Where(p => p.UserId == userId).ExecuteUpdateAsync(p => p.SetProperty(x => x.AvatarUrl, Elsewhere), Ct);
    }

    [Fact]
    public async Task A_picture_whose_address_was_given_before_pictures_were_fetched_is_fetched_once_and_the_other_services_told()
    {
        await GiveAddressAsync();
        app.Outside.Serve(Elsewhere, Png);

        await BackfillAsync();
        await BackfillAsync();

        var profile = await IdentityApp.GetAsync<ProfileDto>(Member, "/api/v1/profile");
        Assert.Equal((Elsewhere, Kept), (profile.AvatarUrl, profile.Avatar));
        Assert.Equal(Png, await app.Visitor.GetByteArrayAsync($"/api/v1/avatars/{userId}", Ct));
        Assert.Equal(Kept, Assert.Single(app.Bus.Of<UserProfileUpdatedIntegrationEvent>(), e => e.UserId == userId).Avatar);
        Assert.Single(app.Outside.Asked, r => r.Url.AbsoluteUri == Elsewhere);
    }

    [Fact]
    public async Task A_picture_that_cant_be_fetched_now_keeps_its_address_and_is_tried_again()
    {
        await GiveAddressAsync();
        app.Outside.Pictures[Elsewhere] = () => new HttpResponseMessage(HttpStatusCode.ServiceUnavailable);
        await BackfillAsync();
        var down = await IdentityApp.GetAsync<ProfileDto>(Member, "/api/v1/profile");

        app.Outside.Serve(Elsewhere, Png);
        await BackfillAsync();
        var up = await IdentityApp.GetAsync<ProfileDto>(Member, "/api/v1/profile");

        Assert.Equal((Elsewhere, (string?)null), (down.AvatarUrl, down.Avatar));
        Assert.Equal((Elsewhere, Kept), (up.AvatarUrl, up.Avatar));
    }

    [Fact]
    public async Task A_picture_uploaded_while_the_old_one_was_being_fetched_is_the_one_kept()
    {
        await GiveAddressAsync();
        byte[] mine = [.. Png, 9];
        app.Outside.Pictures[Elsewhere] = () =>
        {
            using var uploaded = Task.Run(() => Member.PutAsJsonAsync("/api/v1/me/avatar", new UploadAvatarRequest(mine), Ct)).GetAwaiter().GetResult();
            Assert.Equal(HttpStatusCode.OK, uploaded.StatusCode);
            return new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new ByteArrayContent(Png) { Headers = { ContentType = new System.Net.Http.Headers.MediaTypeHeaderValue("image/png") } }
            };
        };

        await BackfillAsync();

        Assert.Equal(mine, await app.Visitor.GetByteArrayAsync($"/api/v1/avatars/{userId}", Ct));
        Assert.Null((await IdentityApp.GetAsync<ProfileDto>(Member, "/api/v1/profile")).AvatarUrl);
    }

    [Fact]
    public async Task Deleting_the_account_removes_the_profile_and_picture_asks_keycloak_to_and_tells_the_other_services()
    {
        using var uploaded = await Member.PutAsJsonAsync("/api/v1/me/avatar", new UploadAvatarRequest(Png), Ct);

        using var deleted = await Member.DeleteAsync("/api/v1/account", Ct);

        Assert.Equal(HttpStatusCode.NoContent, deleted.StatusCode);
        await using var db = app.Context();
        Assert.False(await db.Profiles.AnyAsync(p => p.UserId == userId, Ct));
        Assert.False(await db.Avatars.AnyAsync(a => a.UserId == userId, Ct));
        Assert.Single(app.Bus.Of<UserDeletedIntegrationEvent>(), e => e.UserId == userId);
        Assert.Contains(app.Outside.Asked, r => r.Method == HttpMethod.Delete && r.Url.AbsolutePath.EndsWith($"/users/{userId}", StringComparison.Ordinal));
    }

    [Fact]
    public async Task An_admin_cant_delete_their_account()
    {
        var adminId = $"admin-{Guid.NewGuid():N}";
        using var admin = app.Admin(adminId);
        await IdentityApp.GetAsync<ProfileDto>(admin, "/api/v1/profile");

        using var refused = await admin.DeleteAsync("/api/v1/account", Ct);

        Assert.Equal(HttpStatusCode.Conflict, refused.StatusCode);
        var problem = await refused.Content.ReadFromJsonAsync<JsonObject>(Ct);
        Assert.Contains("admin account can't be deleted from the app", problem!["detail"]!.GetValue<string>(), StringComparison.Ordinal);
        await using var db = app.Context();
        Assert.True(await db.Profiles.AnyAsync(p => p.UserId == adminId, Ct));
        Assert.DoesNotContain(app.Bus.Of<UserDeletedIntegrationEvent>(), e => e.UserId == adminId);
        Assert.DoesNotContain(app.Outside.Asked, r => r.Method == HttpMethod.Delete && r.Url.AbsolutePath.EndsWith($"/users/{adminId}", StringComparison.Ordinal));
    }

    [Fact]
    public async Task A_deleted_members_other_devices_are_turned_away_and_dont_make_the_profile_again()
    {
        using var phone = app.ClientFor(userId, "Ines Castro", "ines@example.test");
        using var someoneElse = app.ClientFor($"other-{Guid.NewGuid():N}");
        await IdentityApp.GetAsync<ProfileDto>(phone, "/api/v1/profile");
        using var deleted = await Member.DeleteAsync("/api/v1/account", Ct);

        using var profile = await phone.GetAsync("/api/v1/profile", Ct);

        Assert.Equal(HttpStatusCode.Unauthorized, profile.StatusCode);
        await using var db = app.Context();
        Assert.False(await db.Profiles.AnyAsync(p => p.UserId == userId, Ct));
        await IdentityApp.GetAsync<ProfileDto>(someoneElse, "/api/v1/profile");
    }

    [Fact]
    public async Task A_member_whose_login_couldnt_be_deleted_can_ask_again()
    {
        await IdentityApp.GetAsync<ProfileDto>(Member, "/api/v1/profile");
        app.Outside.Down.Add("keycloak");
        try
        {
            await Assert.ThrowsAnyAsync<HttpRequestException>(() => Member.DeleteAsync("/api/v1/account", Ct));
        }
        finally
        {
            app.Outside.Down.Remove("keycloak");
        }

        using var again = await Member.DeleteAsync("/api/v1/account", Ct);

        Assert.Equal(HttpStatusCode.NoContent, again.StatusCode);
    }

    [Fact]
    public async Task The_export_gathers_the_profile_the_plan_and_what_each_service_holds()
    {
        var export = JsonNode.Parse(await Member.GetStringAsync("/api/v1/account/export", Ct))!;

        Assert.Equal((userId, "Ines Castro"), (export["profile"]!["userId"]!.GetValue<string>(), export["profile"]!["displayName"]!.GetValue<string>()));
        Assert.Equal(Plans.Free, export["plan"]!["plan"]!.GetValue<string>());
        Assert.Equal(IdentityApp.Now.UtcDateTime, export["exportedAtUtc"]!.GetValue<DateTime>());
        Assert.All(ProfileApi.ExportSources, source => Assert.Equal(source, export[source]!["from"]!.GetValue<string>()));
    }

    [Fact]
    public async Task A_service_that_cant_answer_is_marked_in_the_export_and_the_rest_still_comes()
    {
        app.Outside.Down.Add("social");
        try
        {
            var export = JsonNode.Parse(await Member.GetStringAsync("/api/v1/account/export", Ct))!;

            Assert.Equal("This service's data could not be exported right now.", export["social"]!["error"]!.GetValue<string>());
            Assert.Equal("catalog", export["catalog"]!["from"]!.GetValue<string>());
        }
        finally
        {
            app.Outside.Down.Remove("social");
        }
    }

    [Fact]
    public async Task A_member_can_export_three_times_an_hour()
    {
        var answers = new List<HttpStatusCode>();
        for (var i = 0; i < 4; i++)
        {
            using var response = await Member.GetAsync("/api/v1/account/export", Ct);
            answers.Add(response.StatusCode);
        }

        Assert.Equal([HttpStatusCode.OK, HttpStatusCode.OK, HttpStatusCode.OK, HttpStatusCode.TooManyRequests], answers);
    }
}
