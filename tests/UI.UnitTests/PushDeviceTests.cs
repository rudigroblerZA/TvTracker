using System.Net;
using System.Text.Json;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Time.Testing;
using TvTracker.Tests;
using TvTracker.UI.Models;
using TvTracker.UI.Services;

namespace UI.UnitTests;

/// <summary>
/// A phone keeping Social.API told of its push token (<see cref="PushDevice"/>): turning push on, the push service
/// naming a new token, the member removing the device, and signing out.
/// </summary>
public sealed class PushDeviceTests : IDisposable
{
    private static readonly Guid Device = Guid.NewGuid();

    private readonly Memory memory = new();
    private readonly PushTokens tokens = new();
    private readonly Access access = new();
    private readonly List<string> asked = [];
    private readonly FakeTimeProvider time = new(new DateTimeOffset(2026, 5, 1, 9, 0, 0, TimeSpan.Zero));
    private readonly PushDevice push;

    /// <summary>
    /// What Social.API answers; null for a phone with no connection.
    /// </summary>
    private Func<StandInHttp.Asked, HttpResponseMessage>? service = _ => Registered();

    public PushDeviceTests()
    {
        var http = new StandInHttp(request =>
        {
            asked.Add($"{request.Method} {request.Url.AbsolutePath} {request.Body}".TrimEnd());
            return service?.Invoke(request) ?? throw new HttpRequestException("No route to host.");
        });
        var services = new ServiceCollection()
            .AddScoped(_ => new NotificationsClient(http, access, new PhoneStorage(), new ConnectionState(), new ClientInfo()))
            .BuildServiceProvider();
        push = new PushDevice(tokens, memory, services.GetRequiredService<IServiceScopeFactory>(), DevicePlatform.Android, time, NullLogger<PushDevice>.Instance)
        {
            SignOutLimit = TimeSpan.FromMilliseconds(300)
        };
    }

    public void Dispose() => push.Dispose();

    private static HttpResponseMessage Registered() =>
        StandInHttp.Json(JsonSerializer.Serialize(new RegisteredDevice(Device, DevicePlatform.Android, DateTime.UnixEpoch), ApiClientBase.JsonOptions));

    private static string Registration(string token, Guid? replaces = null, bool turnOn = false) =>
        $"POST /api/v1/devices {JsonSerializer.Serialize(new RegisterDevice(DevicePlatform.Android, token, null, null, replaces, turnOn), ApiClientBase.JsonOptions)}";

    private async Task TurnedOnAsync(string token = "first")
    {
        tokens.Token = token;
        Assert.True(await push.EnableAsync());
        asked.Clear();
    }

    [Fact]
    public async Task Turning_push_on_registers_the_token_and_remembers_it_and_its_device()
    {
        tokens.Token = "first";

        Assert.True(await push.EnableAsync());

        Assert.Equal([Registration("first", turnOn: true)], asked);
        Assert.Equal(("first", Device.ToString()), (memory.Read(PushDevice.RegisteredKey), memory.Read(PushDevice.DeviceKey)));
    }

    [Fact]
    public async Task Without_a_token_or_an_answer_push_is_not_on()
    {
        tokens.Token = null;
        Assert.False(await push.EnableAsync());
        Assert.Empty(asked);

        tokens.Token = "first";
        service = _ => new HttpResponseMessage(HttpStatusCode.NotFound);
        Assert.False(await push.EnableAsync());

        Assert.Null(memory.Read(PushDevice.RegisteredKey));
    }

    [Fact]
    public async Task A_start_with_the_same_token_or_with_push_never_turned_on_asks_nothing()
    {
        tokens.Token = "first";
        await push.RefreshAsync();
        Assert.Empty(asked);

        await TurnedOnAsync();
        await push.RefreshAsync();
        await push.RefreshAsync("first");

        Assert.Empty(asked);
    }

    [Fact]
    public async Task A_phone_in_use_registers_its_token_again_once_a_day()
    {
        // So Social.API doesn't take it for the one longest unseen when another device needs its place.
        await TurnedOnAsync();
        time.Advance(PushDevice.SeenEvery - TimeSpan.FromMinutes(1));
        await push.RefreshAsync();
        Assert.Empty(asked);

        time.Advance(TimeSpan.FromMinutes(1));
        await push.RefreshAsync();
        await push.RefreshAsync();

        Assert.Equal([Registration("first", Device)], asked);
    }

    [Fact]
    public async Task A_phone_from_before_that_was_kept_says_it_is_in_use_only_when_it_can_name_its_device()
    {
        await TurnedOnAsync();
        memory.Forget(PushDevice.SeenKey);
        await push.RefreshAsync();
        Assert.Equal([Registration("first", Device)], asked);
        asked.Clear();

        // With none to name, one the member took off would come back.
        memory.Forget(PushDevice.SeenKey);
        memory.Forget(PushDevice.DeviceKey);
        await push.RefreshAsync();
        Assert.Empty(asked);
    }

    [Fact]
    public async Task A_phone_taken_off_the_account_finds_out_with_the_token_it_had()
    {
        await TurnedOnAsync();
        service = _ => new HttpResponseMessage(HttpStatusCode.Gone);
        time.Advance(PushDevice.SeenEvery);

        await push.RefreshAsync();

        Assert.Empty(memory.Kept);
    }

    [Fact]
    public async Task A_new_token_is_registered_in_one_call_as_the_device_it_replaces()
    {
        await TurnedOnAsync();

        await push.RefreshAsync("second");

        Assert.Equal([Registration("second", Device)], asked);
        Assert.Equal(("second", Device.ToString()), (memory.Read(PushDevice.RegisteredKey), memory.Read(PushDevice.DeviceKey)));
    }

    [Fact]
    public async Task A_new_token_named_twice_at_once_is_registered_once()
    {
        await TurnedOnAsync();
        tokens.Token = "second";

        // The start-up's look and the push service's own word, together.
        await Task.WhenAll(push.RefreshAsync(), push.RefreshAsync("second"));

        Assert.Equal([Registration("second", Device)], asked);
    }

    [Fact]
    public async Task A_new_token_for_a_device_the_member_removed_is_not_registered_and_push_is_off_here()
    {
        await TurnedOnAsync();
        service = _ => new HttpResponseMessage(HttpStatusCode.Gone);

        await push.RefreshAsync("second");

        Assert.Equal((null, null), (memory.Read(PushDevice.RegisteredKey), memory.Read(PushDevice.DeviceKey)));
        // Off until they turn it on again: a later token asks nothing.
        asked.Clear();
        await push.RefreshAsync("third");
        Assert.Empty(asked);
    }

    [Fact]
    public async Task A_new_token_that_couldnt_be_registered_is_tried_again_at_the_next_start()
    {
        await TurnedOnAsync();
        service = null;
        tokens.Token = "second";

        await push.RefreshAsync();

        Assert.Equal("first", memory.Read(PushDevice.RegisteredKey));
        service = _ => Registered();
        asked.Clear();

        await push.RefreshAsync();

        Assert.Equal([Registration("second", Device)], asked);
        Assert.Equal("second", memory.Read(PushDevice.RegisteredKey));
    }

    [Fact]
    public async Task A_phone_that_registered_before_its_device_was_kept_registers_the_new_token_on_its_own()
    {
        await TurnedOnAsync();
        memory.Forget(PushDevice.DeviceKey);

        await push.RefreshAsync("second");

        Assert.Equal([Registration("second")], asked);
        Assert.Equal(Device.ToString(), memory.Read(PushDevice.DeviceKey));
    }

    [Fact]
    public async Task Signing_out_takes_the_device_off_gives_the_token_up_and_forgets_both()
    {
        await TurnedOnAsync();
        service = _ => new HttpResponseMessage(HttpStatusCode.NoContent);

        await push.ForgetAsync();

        Assert.Equal([$"DELETE /api/v1/devices/{Device}"], asked);
        Assert.Equal(1, tokens.Forgotten);
        Assert.Empty(memory.Kept);

        // Signed out a second time, by a sign-out the app didn't choose: nothing left to do.
        asked.Clear();
        await push.ForgetAsync();
        Assert.Empty(asked);
        Assert.Equal(1, tokens.Forgotten);
    }

    [Fact]
    public async Task Signing_out_goes_on_whatever_the_client_throws()
    {
        await TurnedOnAsync();
        service = _ => throw new TimeoutException("The circuit is open.");

        await push.ForgetAsync();

        Assert.Equal(1, tokens.Forgotten);
        Assert.Empty(memory.Kept);
    }

    [Fact]
    public async Task Signed_out_without_a_connection_the_token_is_given_up_when_there_is_one()
    {
        await TurnedOnAsync();
        (service, tokens.Offline) = (null, true);

        await push.ForgetAsync();

        Assert.Equal([PushDevice.GiveUpKey], memory.Kept);
        // Still none at the next start.
        await push.RefreshAsync();
        Assert.Equal([PushDevice.GiveUpKey], memory.Kept);

        tokens.Offline = false;
        asked.Clear();
        await push.RefreshAsync();

        Assert.Equal(1, tokens.Forgotten);
        Assert.Empty(memory.Kept);
        // Nobody is signed in: the new token isn't registered for anyone.
        Assert.Empty(asked);
    }

    [Fact]
    public async Task The_next_member_doesnt_turn_push_on_with_a_token_the_last_one_still_has()
    {
        await TurnedOnAsync();
        (service, tokens.Offline) = (null, true);
        await push.ForgetAsync();
        service = _ => Registered();
        asked.Clear();

        Assert.False(await push.EnableAsync());
        Assert.Empty(asked);

        (tokens.Offline, tokens.Token) = (false, "theirs");
        Assert.True(await push.EnableAsync());
        Assert.Equal(1, tokens.Forgotten);
        Assert.Equal([Registration("theirs", turnOn: true)], asked);
        Assert.Null(memory.Read(PushDevice.GiveUpKey));
    }

    [Fact]
    public async Task Signing_out_cuts_a_registration_short_and_it_leaves_nothing_behind()
    {
        await TurnedOnAsync();
        var renewing = new TaskCompletionSource<string?>();
        access.Answer = renewing.Task;
        var refresh = push.RefreshAsync("second");
        Assert.False(refresh.IsCompleted);

        access.Answer = Task.FromResult<string?>("token");
        await push.ForgetAsync();
        await refresh;
        // The call that was cut short goes through after all.
        renewing.SetResult("token");
        await Task.Yield();

        Assert.Empty(memory.Kept);
        Assert.Equal(1, tokens.Forgotten);
        Assert.Contains($"DELETE /api/v1/devices/{Device}", asked);
    }

    [Fact]
    public async Task Signing_out_while_push_is_being_turned_on_gives_the_token_up_though_nothing_was_remembered()
    {
        tokens.Token = "first";
        access.Answer = new TaskCompletionSource<string?>().Task;
        var enabling = push.EnableAsync();

        await push.ForgetAsync();

        Assert.False(await enabling);
        Assert.Equal(1, tokens.Forgotten);
        Assert.Empty(memory.Kept);
    }

    [Fact]
    public async Task A_registration_the_app_was_closed_in_the_middle_of_is_given_up_at_the_next_sign_out()
    {
        memory.Keep(PushDevice.RegisteringKey, "yes");

        await push.ForgetAsync();

        Assert.Equal(1, tokens.Forgotten);
        Assert.Empty(memory.Kept);
    }

    [Fact]
    public async Task Signing_out_doesnt_wait_on_a_network_that_never_answers()
    {
        await TurnedOnAsync();
        access.Answer = new TaskCompletionSource<string?>().Task;
        tokens.Hangs = true;

        await push.ForgetAsync().WaitAsync(TimeSpan.FromSeconds(10), Ct);

        Assert.Equal([PushDevice.GiveUpKey], memory.Kept);
    }

    private sealed class Memory : IPushMemory
    {
        private readonly Dictionary<string, string> kept = [];

        public IEnumerable<string> Kept => kept.Keys;

        public string? Read(string key) => kept.GetValueOrDefault(key);

        public void Keep(string key, string value) => kept[key] = value;

        public void Forget(string key) => kept.Remove(key);
    }

    private sealed class PushTokens : IPushTokenProvider
    {
        public string? Token { get; set; }

        public int Forgotten { get; private set; }

        public bool IsConfigured => true;

        public Task<string?> GetTokenAsync() => Task.FromResult(Token);

        public bool Offline { get; set; }

        public bool Hangs { get; set; }

        public Task<bool> ForgetTokenAsync()
        {
            if (Hangs)
            {
                return new TaskCompletionSource<bool>().Task;
            }
            Forgotten += Offline ? 0 : 1;
            return Task.FromResult(!Offline);
        }
    }

    /// <summary>
    /// The member's sign-in, which can be kept waiting: as slow as the network it is renewed over.
    /// </summary>
    private sealed class Access : IAccessTokenProvider
    {
        public Task<string?> Answer { get; set; } = Task.FromResult<string?>("token");

        public Task<string?> GetAccessTokenAsync(CancellationToken cancellationToken = default) => Answer.WaitAsync(cancellationToken);
    }
}
