using System.Net;
using System.Security.Cryptography;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging.Abstractions;
using Social.API.Notifications;
using Social.Data;
using TvTracker.Tests;

namespace Notifications.IntegrationTests;

/// <summary>
/// An alert sent to a member's browsers: signed with the server's key, and a browser that is gone or fails kept from
/// costing the others theirs.
/// </summary>
public sealed class WebPushSenderTests(PostgresServer server) : NotificationsDatabaseTests(server)
{
    private readonly string privateKey = Encode(RandomNumberGenerator.GetBytes(32));
    private readonly List<HttpRequestMessage> asked = [];
    private Action? onAsked;

    private static string Encode(byte[] bytes) => System.Buffers.Text.Base64Url.EncodeToString(bytes);

    /// <summary>
    /// A browser of Ann's, with keys as a browser makes them.
    /// </summary>
    private static Device Browser(string endpoint)
    {
        using var key = ECDiffieHellman.Create(ECCurve.NamedCurves.nistP256);
        var point = key.ExportParameters(false).Q;
        return new Device
        {
            Id = Guid.CreateVersion7(),
            UserId = "ann",
            Platform = DevicePlatform.Web,
            Token = endpoint,
            P256dh = Encode([4, .. point.X!, .. point.Y!]),
            Auth = Encode(RandomNumberGenerator.GetBytes(16)),
            CreatedAtUtc = Now.UtcDateTime
        };
    }

    private async Task<SendResult> SendAsync(CancellationToken? limit = null, SocialContext? db = null)
    {
        var item = new InboxItem { Id = Guid.CreateVersion7(), UserId = "ann", Kind = NotificationKind.NewEpisode, Title = "Harbor", Body = "S1E2 is out", Link = "/shows/1", SourceEventId = Guid.NewGuid(), CreatedAtUtc = Now.UtcDateTime };
        var delivery = NotificationFanOut.NewDelivery(item, DeliveryChannel.WebPush, Now.UtcDateTime);
        delivery.InboxItem = item;
        var configuration = new ConfigurationBuilder().AddInMemoryCollection([new("WebPush:PrivateKey", privateKey)]).Build();
        await using var own = Context();
        return await new WebPushSender(db ?? own, configuration, new PushServices(asked, () => onAsked?.Invoke()), NullLogger<WebPushSender>.Instance).SendAsync(delivery, limit ?? Ct);
    }

    [Fact]
    public async Task A_browser_that_is_gone_and_was_taken_off_meanwhile_costs_the_worker_nothing()
    {
        var browser = Browser("https://push.test/a-gone");
        await SaveAsync(browser);
        onAsked = () =>
        {
            // The member signs out while the alert is on its way: the subscription and the row go together.
            using var other = Context();
            other.Devices.Where(d => d.Id == browser.Id).ExecuteDelete();
        };
        await using var db = Context();

        Assert.False((await SendAsync(db: db)).Success);

        Assert.Empty(await LeftAsync());
        // The context is the delivery worker's, which saves what it sent with it.
        Assert.Empty(db.ChangeTracker.Entries());
    }

    private async Task<List<string>> LeftAsync()
    {
        await using var db = Context();
        return await db.Devices.OrderBy(d => d.Token).Select(d => d.Token).ToListAsync(Ct);
    }

    [Fact]
    public async Task A_browser_is_sent_the_alert_encrypted_and_signed_with_the_servers_key()
    {
        await SaveAsync(Browser("https://push.test/ok"));

        Assert.Equal(SendResult.Ok, await SendAsync());

        var sent = Assert.Single(asked);
        Assert.Equal("https://push.test/ok", sent.RequestUri!.ToString());
        var signed = sent.Headers.ToString() + sent.Content!.Headers;
        Assert.Contains(new WebPushOptions { PrivateKey = privateKey }.PublicKey()!, signed);
    }

    [Fact]
    public async Task Browsers_that_are_gone_or_fail_do_not_cost_the_others_the_alert()
    {
        // The last was registered before addresses were checked: nothing is sent there.
        await SaveAsync(Browser("https://push.test/a-gone"), Browser("https://push.test/b-unreachable"), Browser("https://push.test/c-refuses"),
            Browser("https://push.test/ok"), Browser("http://catalog-api/x"));

        Assert.Equal(SendResult.Ok, await SendAsync());

        Assert.Contains(asked, r => r.RequestUri!.AbsolutePath == "/ok");
        Assert.DoesNotContain(asked, r => r.RequestUri!.Host == "catalog-api");
        Assert.Equal(["https://push.test/b-unreachable", "https://push.test/c-refuses", "https://push.test/ok"], await LeftAsync());
    }

    [Fact]
    public async Task When_time_runs_out_on_a_browser_that_hangs_what_the_others_did_still_counts()
    {
        await SaveAsync(Browser("https://push.test/hangs"), Browser("https://push.test/a-gone"), Browser("https://push.test/ok"));
        using var limit = new CancellationTokenSource(TimeSpan.FromMilliseconds(500));

        Assert.Equal(SendResult.Ok, await SendAsync(limit.Token));

        Assert.Equal(["https://push.test/hangs", "https://push.test/ok"], await LeftAsync());
    }

    [Fact]
    public async Task An_answer_without_end_is_not_read_through_and_does_not_cost_the_others_the_alert()
    {
        await SaveAsync(Browser("https://push.test/d-floods"), Browser("https://push.test/ok"));

        Assert.Equal(SendResult.Ok, await SendAsync());

        // Read as it comes, the push service's own buffering allowed for: a small part of what was there to read.
        Assert.True(Flood.BytesRead < Flood.Size / 16, $"{Flood.BytesRead} bytes were read.");
        Assert.Equal(["https://push.test/d-floods", "https://push.test/ok"], await LeftAsync());
    }

    [Fact]
    public async Task An_alert_no_browser_took_is_to_be_tried_again()
    {
        await SaveAsync(Browser("https://push.test/b-unreachable"));

        Assert.False((await SendAsync()).Success);
    }

    [Theory]
    [InlineData("too-short")]
    [InlineData("not base64url!")]
    public void A_key_that_is_none_says_which_setting_is_wrong(string key)
    {
        var error = Assert.Throws<InvalidOperationException>(() => new WebPushOptions { PrivateKey = key }.PublicKey());

        Assert.StartsWith("WebPush:PrivateKey isn't a VAPID private key", error.Message, StringComparison.Ordinal);
    }

    /// <summary>
    /// The browsers' push services, answering by the address asked.
    /// </summary>
    private sealed class PushServices(List<HttpRequestMessage> asked, Action onAsked) : HttpMessageHandler, IHttpClientFactory
    {
        // Set up as the service's own is.
        public HttpClient CreateClient(string name)
        {
            var client = new HttpClient(this, disposeHandler: false);
            WebPushSender.Configure(client);
            return client;
        }

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            lock (asked)
            {
                asked.Add(request);
            }
            onAsked();
            return request.RequestUri!.AbsolutePath switch
            {
                "/a-gone" => Task.FromResult(new HttpResponseMessage(HttpStatusCode.Gone)),
                "/b-unreachable" => throw new HttpRequestException("No route to host."),
                "/hangs" => HangAsync(cancellationToken),
                "/c-refuses" => Task.FromResult(new HttpResponseMessage(HttpStatusCode.Forbidden)),
                "/d-floods" => Task.FromResult(new HttpResponseMessage(HttpStatusCode.Forbidden) { Content = new StreamContent(new Flood()) }),
                _ => Task.FromResult(new HttpResponseMessage(HttpStatusCode.Created))
            };
        }

        private static async Task<HttpResponseMessage> HangAsync(CancellationToken ct)
        {
            await Task.Delay(Timeout.Infinite, ct);
            throw new InvalidOperationException("Not reached.");
        }
    }

    /// <summary>
    /// An answer far longer than a push service's, of a length it doesn't say beforehand; it counts how much was read.
    /// </summary>
    private sealed class Flood : Stream
    {
        public const int Size = 64 * 1024 * 1024;

        private static long read;
        private long position;

        public static long BytesRead => Interlocked.Read(ref read);

        public override bool CanRead => true;
        public override bool CanSeek => false;
        public override bool CanWrite => false;
        public override long Length => throw new NotSupportedException();
        public override long Position { get => position; set => throw new NotSupportedException(); }

        public override int Read(byte[] buffer, int offset, int count)
        {
            var taken = (int)Math.Min(count, Size - position);
            Array.Clear(buffer, offset, taken);
            position += taken;
            Interlocked.Add(ref read, taken);
            return taken;
        }

        public override void Flush() { }
        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
        public override void SetLength(long value) => throw new NotSupportedException();
        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
    }
}
