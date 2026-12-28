using System.Net;
using System.Text.Json;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Time.Testing;
using Microsoft.JSInterop;
using TvTracker.Tests;
using TvTracker.UI.Models;
using TvTracker.UI.Services;

namespace UI.UnitTests;

/// <summary>
/// Push in a browser (<see cref="BrowserPush"/>): whether it can be turned on, turning it on, and signing out. The
/// browser's own side of it is tested in tests/BrowserPush.
/// </summary>
public sealed class BrowserPushTests
{
    private static readonly Guid Device = Guid.NewGuid();

    private readonly Page page = new();
    private readonly FakeTimeProvider time = new(new DateTimeOffset(2026, 12, 28, 9, 0, 0, TimeSpan.Zero));
    private readonly List<string> asked = [];
    private readonly List<string> sent = [];
    private readonly BrowserPush push;

    private Func<StandInHttp.Asked, HttpResponseMessage> service;

    /// <summary>The member's devices, as the server lists them.</summary>
    private RegisteredDevice[] devices = [new(Device, DevicePlatform.Web, DateTime.UnixEpoch)];

    private HttpResponseMessage Answer(StandInHttp.Asked request) => request.Url.AbsolutePath switch
    {
        "/api/v1/webpush/public-key" => StandInHttp.Json("""{"publicKey":"the-key"}"""),
        "/api/v1/devices" when request.Method == HttpMethod.Get => StandInHttp.Json(JsonSerializer.Serialize(devices, ApiClientBase.JsonOptions)),
        "/api/v1/devices" => StandInHttp.Json(JsonSerializer.Serialize(new RegisteredDevice(Device, DevicePlatform.Web, DateTime.UnixEpoch), ApiClientBase.JsonOptions)),
        _ => new HttpResponseMessage(HttpStatusCode.NoContent)
    };

    public BrowserPushTests()
    {
        service = Answer;
        var http = new StandInHttp(request =>
        {
            asked.Add($"{request.Method} {request.Url.AbsolutePath}");
            sent.Add(request.Body);
            return service(request);
        });
        var client = new NotificationsClient(http, new Tokens { Token = "a-token" }, new PhoneStorage(), new ConnectionState(), new ClientInfo());
        push = new BrowserPush(page, client, new Branding("Couch Club"), time, NullLogger<BrowserPush>.Instance)
        {
            SignOutLimit = TimeSpan.FromMilliseconds(300)
        };
    }

    [Theory]
    [InlineData("off", PushAccess.Available)]
    [InlineData("install", PushAccess.NeedsInstall)]
    [InlineData("blocked", PushAccess.Blocked)]
    [InlineData("unavailable", PushAccess.Unavailable)]
    public async Task Push_is_as_the_browser_says_and_names_no_device_while_it_is_off(string browser, PushAccess access)
    {
        page.Status = browser;
        page.Kept = Device.ToString();

        Assert.Equal(new PushStatus(access), await push.GetStatusAsync());
    }

    [Fact]
    public async Task On_it_names_the_device_it_was_registered_as()
    {
        page.Status = "on";
        page.Kept = Device.ToString();

        Assert.Equal(new PushStatus(PushAccess.Available, Device), await push.GetStatusAsync());
    }

    [Theory]
    [InlineData(HttpStatusCode.NotFound)]
    [InlineData(HttpStatusCode.InternalServerError)]
    public async Task A_server_with_no_key_or_no_answer_offers_no_push(HttpStatusCode answer)
    {
        service = _ => new HttpResponseMessage(answer);

        Assert.Equal(new PushStatus(PushAccess.Unavailable), await push.GetStatusAsync());
        Assert.Empty(page.Called);
    }

    [Fact]
    public async Task Turning_it_on_registers_the_subscription_and_keeps_its_device()
    {
        Assert.True(await push.EnableAsync());

        Assert.Equal(["GET /api/v1/webpush/public-key", "POST /api/v1/devices"], asked);
        Assert.Contains("tvtracker.subscribePush the-key Couch Club", page.Called);
        Assert.Equal(Device.ToString(), page.Kept);
    }

    [Fact]
    public async Task Turning_it_on_goes_straight_to_the_browsers_question_when_the_key_is_known()
    {
        await push.GetStatusAsync();
        asked.Clear();

        await push.EnableAsync();

        Assert.Equal(["POST /api/v1/devices"], asked);
    }

    [Fact]
    public async Task Turned_on_with_a_new_subscription_the_device_it_was_before_is_taken_off()
    {
        var before = Guid.NewGuid();
        page.Kept = before.ToString();

        Assert.True(await push.EnableAsync());

        Assert.Equal($"DELETE /api/v1/devices/{before}", asked[^1]);
        Assert.Equal(Device.ToString(), page.Kept);
    }

    [Fact]
    public async Task A_browser_that_refuses_registers_nothing()
    {
        page.Refuses = true;

        Assert.False(await push.EnableAsync());

        Assert.DoesNotContain("POST /api/v1/devices", asked);
        Assert.Null(page.Kept);
    }

    [Fact]
    public async Task A_browser_in_use_says_so_once_a_day()
    {
        page.Kept = Device.ToString();

        // One that turned push on before this was kept has never said so.
        await push.RefreshAsync();
        Assert.Equal("POST /api/v1/devices", asked[^1]);
        Assert.Contains($"\"replaces\":\"{Device}\"", sent[^1]);
        Assert.DoesNotContain("\"turnOn\":true", sent[^1]);
        Assert.DoesNotContain(page.Called, c => c.StartsWith("tvtracker.subscribePush", StringComparison.Ordinal));

        asked.Clear();
        time.Advance(TimeSpan.FromHours(23));
        await push.RefreshAsync();
        Assert.Empty(asked);

        time.Advance(TimeSpan.FromHours(2));
        await push.RefreshAsync();
        Assert.Equal("POST /api/v1/devices", asked[^1]);
    }

    [Fact]
    public async Task A_browser_that_just_turned_push_on_has_said_so()
    {
        await push.EnableAsync();
        asked.Clear();

        await push.RefreshAsync();

        Assert.Empty(asked);
    }

    [Fact]
    public async Task Where_push_was_never_turned_on_nothing_is_asked()
    {
        await push.RefreshAsync();

        Assert.Empty(asked);
    }

    [Fact]
    public async Task A_device_taken_off_or_another_members_is_not_registered_again()
    {
        page.Kept = Device.ToString();
        devices = [];

        await push.RefreshAsync();

        Assert.Equal(["GET /api/v1/devices"], asked);
    }

    [Fact]
    public async Task Without_an_answer_the_next_visit_says_so_again()
    {
        page.Kept = Device.ToString();
        service = _ => throw new HttpRequestException("No route to host.");
        await push.RefreshAsync();
        service = Answer;

        await push.RefreshAsync();

        Assert.Equal("POST /api/v1/devices", asked[^1]);
    }

    [Fact]
    public async Task Signing_out_ends_the_subscription_and_takes_the_device_off()
    {
        page.Kept = Device.ToString();

        await push.ForgetAsync();

        Assert.Contains("tvtracker.unsubscribePush", page.Called);
        Assert.Equal([$"DELETE /api/v1/devices/{Device}"], asked);
        Assert.Null(page.Kept);
    }

    [Fact]
    public async Task Signing_out_ends_the_subscription_when_the_server_can_not_be_reached()
    {
        page.Kept = Device.ToString();
        service = _ => throw new HttpRequestException("No route to host.");

        await push.ForgetAsync();

        Assert.Contains("tvtracker.unsubscribePush", page.Called);
        Assert.Null(page.Kept);
    }

    [Fact]
    public async Task Signing_out_goes_on_whatever_the_client_throws()
    {
        page.Kept = Device.ToString();
        // The web app's resilience handler has exceptions of its own, which are none of those HttpClient throws.
        service = _ => throw new TimeoutException("The circuit is open.");

        await push.ForgetAsync();

        Assert.Contains("tvtracker.unsubscribePush", page.Called);
        Assert.Equal(PushAccess.Unavailable, (await push.GetStatusAsync()).Access);
    }

    [Fact]
    public async Task Signing_out_takes_the_device_off_and_goes_on_when_the_browser_does_not_answer()
    {
        page.Kept = Device.ToString();
        page.Hangs = true;

        await push.ForgetAsync().WaitAsync(TimeSpan.FromSeconds(10), TestContext.Current.CancellationToken);

        Assert.Equal([$"DELETE /api/v1/devices/{Device}"], asked);
    }

    /// <summary>
    /// The page's script: answers as told, and keeps the one setting push has.
    /// </summary>
    private sealed class Page : IJSRuntime
    {
        public string Status { get; set; } = "off";
        public string? Kept { get; set; }
        public string? SeenAt { get; private set; }
        public bool Refuses { get; set; }

        /// <summary>Ending the subscription never finishes.</summary>
        public bool Hangs { get; set; }

        public List<string> Called { get; } = [];

        public ValueTask<TValue> InvokeAsync<TValue>(string identifier, object?[]? args) => InvokeAsync<TValue>(identifier, CancellationToken.None, args);

        public async ValueTask<TValue> InvokeAsync<TValue>(string identifier, CancellationToken cancellationToken, object?[]? args)
        {
            cancellationToken.ThrowIfCancellationRequested();
            Called.Add($"{identifier} {string.Join(' ', args ?? [])}".TrimEnd());
            switch (identifier)
            {
                case "tvtracker.pushStatus":
                    return (TValue)(object)Status;
                case "tvtracker.getPreference":
                    return (TValue)(object)(args![0] is BrowserPush.SeenKey ? SeenAt : Kept)!;
                case "tvtracker.setPreference" when args![0] is BrowserPush.SeenKey:
                    SeenAt = (string?)args[1];
                    return default!;
                case "tvtracker.setPreference":
                    Kept = (string?)args![1];
                    return default!;
                case "tvtracker.unsubscribePush" when Hangs:
                    await Task.Delay(Timeout.Infinite, cancellationToken);
                    return default!;
                case "tvtracker.pushSubscription":
                case "tvtracker.subscribePush" when !Refuses:
                    return JsonSerializer.Deserialize<TValue>("""{"endpoint":"https://push.example.test/1","p256dh":"p","auth":"a"}""", JsonSerializerOptions.Web)!;
                default:
                    return default!;
            }
        }
    }
}
