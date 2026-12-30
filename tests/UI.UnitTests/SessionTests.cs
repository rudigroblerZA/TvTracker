using System.Net;
using TvTracker;
using TvTracker.Tests;
using TvTracker.UI.Services;

namespace UI.UnitTests;

/// <summary>
/// What lives for a session: whose profile it is and the time zone air times are shown in (<see cref="UserSession"/>),
/// the tags on show cards (<see cref="ShowTagStore"/>) and the device's spoiler shield (<see cref="SpoilerShield"/>).
/// </summary>
public class SessionTests
{
    private static HttpResponseMessage ProfileOf(string id, string timeZone = "Africa/Johannesburg", string region = "ZA") =>
        StandInHttp.Json($$"""{"userId":"{{id}}","displayName":"{{id}}","timeZone":"{{timeZone}}","region":"{{region}}","language":"en"}""");

    [Fact]
    public async Task A_visitor_gets_utc_and_the_us_without_a_request()
    {
        var backend = new Backend(_ => ProfileOf("nobody"));
        using var session = new UserSession(backend.Identity, backend.Auth);

        await session.EnsureLoadedAsync();

        Assert.False(session.IsSignedIn);
        Assert.Equal((TimeZoneInfo.Utc, "US", null), (session.TimeZone, session.Region, session.Profile));
        Assert.False(await session.IsSignedInAsync());
        Assert.Empty(backend.Http.Requests);
    }

    [Fact]
    public async Task A_members_profile_is_loaded_once_and_times_are_shown_in_their_zone()
    {
        var backend = new Backend(_ => ProfileOf("ann"));
        backend.Auth.Be("ann");
        using var session = new UserSession(backend.Identity, backend.Auth);

        await session.EnsureLoadedAsync();
        await session.EnsureLoadedAsync();

        Assert.True(session.IsSignedIn);
        Assert.Equal("ZA", session.Region);
        Assert.Equal(new DateTimeOffset(2026, 3, 1, 22, 0, 0, TimeSpan.FromHours(2)), session.ToLocal(new DateTimeOffset(2026, 3, 1, 20, 0, 0, TimeSpan.Zero)));
        Assert.Equal(TimeSpan.FromHours(2), session.ToLocal(new DateTimeOffset(2026, 3, 1, 20, 0, 0, TimeSpan.Zero)).Offset);
        Assert.Single(backend.Http.Requests);
    }

    [Fact]
    public async Task A_zone_the_device_doesnt_know_or_a_profile_that_cant_be_fetched_leaves_utc()
    {
        var odd = new Backend(_ => ProfileOf("ann", timeZone: "Mars/Olympus_Mons"));
        odd.Auth.Be("ann");
        using var withOddZone = new UserSession(odd.Identity, odd.Auth);
        await withOddZone.EnsureLoadedAsync();
        Assert.Equal((TimeZoneInfo.Utc, "ZA"), (withOddZone.TimeZone, withOddZone.Region));

        var down = new Backend(_ => new HttpResponseMessage(HttpStatusCode.ServiceUnavailable));
        down.Auth.Be("ann");
        using var withoutProfile = new UserSession(down.Identity, down.Auth);
        await withoutProfile.EnsureLoadedAsync();
        // Still signed in: only the profile is missing.
        Assert.True(withoutProfile.IsSignedIn);
        Assert.Equal((TimeZoneInfo.Utc, "US"), (withoutProfile.TimeZone, withoutProfile.Region));
    }

    [Fact]
    public async Task It_follows_a_sign_in_and_a_sign_out_but_not_a_change_that_names_the_same_person()
    {
        var who = "ann";
        var backend = new Backend(_ => ProfileOf(who, region: who == "ann" ? "ZA" : "GB"));
        backend.Auth.Be("ann");
        using var session = new UserSession(backend.Identity, backend.Auth);
        var changes = 0;
        session.Changed += () => changes++;
        await session.EnsureLoadedAsync();
        // Loading set the profile, which says so once.
        Assert.Equal(1, changes);

        // The server says "changed" when a circuit starts, with the same person.
        backend.Auth.Be("ann");
        await session.EnsureLoadedAsync();
        Assert.Single(backend.Http.Requests);
        Assert.Equal(1, changes);

        who = "ben";
        backend.Auth.Be("ben");
        await session.EnsureLoadedAsync();
        Assert.Equal("GB", session.Region);
        Assert.Equal(2, backend.Http.Requests.Count);

        backend.Auth.Be(null);
        await session.EnsureLoadedAsync();
        Assert.False(session.IsSignedIn);
        Assert.Equal((null, "US", TimeZoneInfo.Utc), (session.Profile, session.Region, session.TimeZone));
    }

    [Fact]
    public async Task A_sign_in_found_to_have_ended_while_the_profile_loads_leaves_nobody_signed_in()
    {
        Backend? backend = null;
        backend = new Backend(_ =>
        {
            // As the web app does on finding the sign-in's tokens gone.
            backend!.Auth.Be(null);
            return new HttpResponseMessage(HttpStatusCode.Unauthorized);
        });
        backend.Auth.Be("ann");
        using var session = new UserSession(backend.Identity, backend.Auth);

        await session.EnsureLoadedAsync();

        Assert.False(session.IsSignedIn);
        Assert.Null(session.Profile);
    }

    private static readonly Guid Friends = Guid.NewGuid(), Lost = Guid.NewGuid();

    private static string Tags(params (Guid Show, string[] Keys)[] shows) =>
        "{" + string.Join(",", shows.Select(s => $"\"{s.Show}\":[{string.Join(",", s.Keys.Select(k => $$"""{"key":"{{k}}","label":"{{k}}","detail":""}"""))}]")) + "}";

    private static async Task<ShowTagStore> TagsLoadedAsync(Backend backend, params Guid[] shows)
    {
        backend.Auth.Be("ann");
        var store = new ShowTagStore(backend.Analytics, new UserSession(backend.Identity, backend.Auth));
        var arrived = new TaskCompletionSource();
        store.Changed += () => arrived.TrySetResult();
        foreach (var show in shows)
        {
            store.Request(show);
        }
        await arrived.Task.WaitAsync(TimeSpan.FromSeconds(10), Ct);
        return store;
    }

    private static HttpResponseMessage ProfileOrTags(StandInHttp.Asked asked, string tags) =>
        asked.Url.AbsolutePath.EndsWith("/profile", StringComparison.Ordinal) ? ProfileOf("ann") : StandInHttp.Json(tags);

    [Fact]
    public async Task The_cards_of_a_page_ask_for_their_tags_in_one_request_and_a_show_is_asked_about_once()
    {
        var backend = new Backend(asked => ProfileOrTags(asked, Tags((Friends, ["bingeable"]), (Lost, []))));

        var store = await TagsLoadedAsync(backend, Friends, Lost, Friends);

        var request = Assert.Single(backend.Paths, p => p.Contains("tags"));
        Assert.Equal($"api/v1/insights/tags?ids={Friends},{Lost}", request);
        Assert.Equal(["bingeable"], store.ForCard(Friends).Select(t => t.Key));
        Assert.Empty(store.ForCard(Lost));
        // Not known yet: nothing, not an error.
        Assert.Empty(store.ForCard(Guid.NewGuid()));

        store.Request(Friends);
        await Task.Delay(150, Ct);
        Assert.Single(backend.Paths, p => p.Contains("tags"));
    }

    [Fact]
    public async Task A_card_shows_two_tags_at_most_the_more_telling_first_and_the_one_searched_for_before_any()
    {
        var backend = new Backend(asked => ProfileOrTags(asked,
            Tags((Friends, ["quick-episodes", "long-running", "fan-favorite", "ends-well"]), (Lost, ["bingeable", "weekend-binge", "ends-well"]))));

        var store = await TagsLoadedAsync(backend, Friends, Lost);

        Assert.Equal(["fan-favorite", "long-running"], store.ForCard(Friends).Select(t => t.Key));
        // A tag that isn't for cards shows only when it is what the search was for.
        Assert.Equal(["ends-well", "fan-favorite"], store.ForCard(Friends, preferred: "ends-well").Select(t => t.Key));
        // A weekend binge is bingeable too: the more specific one, unless bingeable was asked for.
        Assert.Equal(["weekend-binge"], store.ForCard(Lost).Select(t => t.Key));
        Assert.Equal(["bingeable", "weekend-binge"], store.ForCard(Lost, preferred: "bingeable").Select(t => t.Key));
    }

    [Fact]
    public async Task A_visitor_has_no_tags_and_none_are_asked_for()
    {
        var backend = new Backend(asked => ProfileOrTags(asked, Tags((Friends, ["bingeable"]))));
        var store = new ShowTagStore(backend.Analytics, new UserSession(backend.Identity, backend.Auth));

        store.Request(Friends);
        await Task.Delay(200, Ct);

        Assert.Empty(backend.Http.Requests);
        Assert.Empty(store.ForCard(Friends));
    }

    [Fact]
    public async Task Tags_that_couldnt_be_fetched_are_asked_for_again_by_a_later_page()
    {
        var down = true;
        var backend = new Backend(asked => down && asked.Url.AbsolutePath.Contains("tags")
            ? new HttpResponseMessage(HttpStatusCode.ServiceUnavailable)
            : ProfileOrTags(asked, Tags((Friends, ["bingeable"]))));
        backend.Auth.Be("ann");
        var store = new ShowTagStore(backend.Analytics, new UserSession(backend.Identity, backend.Auth));
        var arrived = new TaskCompletionSource();
        store.Changed += () => arrived.TrySetResult();

        store.Request(Friends);
        await Task.Delay(200, Ct);
        Assert.Empty(store.ForCard(Friends));

        down = false;
        store.Request(Friends);
        await arrived.Task.WaitAsync(TimeSpan.FromSeconds(10), Ct);

        Assert.Equal(["bingeable"], store.ForCard(Friends).Select(t => t.Key));
    }

    private static async Task<(SpoilerShield Shield, Device Device, Backend Backend)> ShieldAsync(bool flagOn = true)
    {
        var backend = new Backend(_ => new HttpResponseMessage(HttpStatusCode.NotFound));
        backend.Flagd.IsOn = (flag, _) => flag == FeatureFlags.SpoilerShield ? flagOn : flag != FeatureFlags.Plans;
        var device = new Device();
        return (new SpoilerShield(device, await backend.FlagsAsync()), device, backend);
    }

    [Fact]
    public async Task The_shield_is_off_until_set_and_is_kept_on_the_device()
    {
        var (shield, device, _) = await ShieldAsync();
        var changes = 0;
        shield.Changed += () => changes++;
        Assert.False(await shield.IsOnAsync());

        await shield.SetAsync(true);

        Assert.True(await shield.IsOnAsync());
        Assert.Equal("on", device.Preferences["spoiler-shield"]);
        Assert.Equal(1, changes);

        await shield.SetAsync(false);

        Assert.False(await shield.IsOnAsync());
        // Removed, not stored as "off".
        Assert.Empty(device.Preferences);
        Assert.Equal(2, changes);
    }

    [Fact]
    public async Task A_shield_set_earlier_on_this_device_is_on_at_the_next_visit_unless_the_feature_is_off()
    {
        var (shield, device, _) = await ShieldAsync();
        device.Preferences["spoiler-shield"] = "on";
        Assert.True(await shield.IsOnAsync());

        var (withoutFeature, deviceWithout, _) = await ShieldAsync(flagOn: false);
        deviceWithout.Preferences["spoiler-shield"] = "on";
        Assert.False(await withoutFeature.IsOnAsync());
        await withoutFeature.SetAsync(true);
        Assert.False(await withoutFeature.IsOnAsync());
    }

    [Fact]
    public async Task Storage_that_cant_be_reached_means_off_for_now_and_is_read_again_later()
    {
        var (shield, device, _) = await ShieldAsync();
        device.Preferences["spoiler-shield"] = "on";
        device.StorageFails = new InvalidOperationException("JavaScript interop calls cannot be issued at this time.");

        // Twice: a failed read isn't kept as the answer.
        Assert.False(await shield.IsOnAsync());
        Assert.False(await shield.IsOnAsync());

        device.StorageFails = null;
        Assert.True(await shield.IsOnAsync());
    }
}
