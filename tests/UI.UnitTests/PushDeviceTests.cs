using System.Net;
using System.Text.Json;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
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
    private readonly List<string> asked = [];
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
            .AddScoped(_ => new NotificationsClient(http, new Tokens(), new PhoneStorage(), new ConnectionState(), new ClientInfo()))
            .BuildServiceProvider();
        push = new PushDevice(tokens, memory, services.GetRequiredService<IServiceScopeFactory>(), DevicePlatform.Android, NullLogger<PushDevice>.Instance);
    }

    public void Dispose() => push.Dispose();

    private static HttpResponseMessage Registered() =>
        StandInHttp.Json(JsonSerializer.Serialize(new RegisteredDevice(Device, DevicePlatform.Android, DateTime.UnixEpoch), ApiClientBase.JsonOptions));

    private static string Registration(string token, Guid? replaces = null) =>
        $"POST /api/v1/devices {JsonSerializer.Serialize(new RegisterDevice(DevicePlatform.Android, token, null, null, replaces), ApiClientBase.JsonOptions)}";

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

        Assert.Equal([Registration("first")], asked);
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

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Signing_out_takes_the_device_off_gives_the_token_up_and_forgets_both_reached_or_not(bool reached)
    {
        await TurnedOnAsync();
        service = reached ? _ => new HttpResponseMessage(HttpStatusCode.NoContent) : null;

        await push.ForgetAsync();

        Assert.Equal([$"DELETE /api/v1/devices/{Device}"], asked);
        Assert.Equal(1, tokens.Forgotten);
        Assert.Equal((null, null), (memory.Read(PushDevice.RegisteredKey), memory.Read(PushDevice.DeviceKey)));

        // Signed out a second time, by a sign-out the app didn't choose: nothing left to do.
        asked.Clear();
        await push.ForgetAsync();
        Assert.Empty(asked);
        Assert.Equal(1, tokens.Forgotten);
    }

    private sealed class Memory : IPushMemory
    {
        private readonly Dictionary<string, string> kept = [];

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

        public Task ForgetTokenAsync()
        {
            Forgotten++;
            return Task.CompletedTask;
        }
    }
}
