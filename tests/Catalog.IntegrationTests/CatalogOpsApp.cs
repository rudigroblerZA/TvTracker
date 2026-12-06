using System.Net.Http.Json;
using Catalog.API.Apis;
using Catalog.API.Services;
using Catalog.Data;
using Catalog.Embeddings;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.TestHost;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Time.Testing;
using OpenFeature;
using OpenFeature.Hosting.Providers.Memory;
using RabbitMQ.Client;
using Testcontainers.RabbitMq;
using TvTracker;
using TvTracker.EventBus.RabbitMQ;
using TvTracker.Tests;

namespace Catalog.IntegrationTests;

/// <summary>
/// Catalog.API's ops endpoints on an in-memory server, for one test class: the admins' page, figures and dead-letter
/// replay (<see cref="OpsApi.MapAdminOpsApi"/>, <see cref="OpsApi.MapDeadLettersApi"/>) and the unsigned ones the
/// service maps in Development only (<see cref="OpsApi.MapOpsApi"/>), over a real catalog database of the class's own.
/// Apart from <see cref="CatalogApp"/>, whose routes are the catalog's own and need none of this. What stands in for
/// the rest of the service's surroundings:
/// <list type="bullet">
/// <item><b>Sign-in:</b> <see cref="TestSignIn"/>; the one admin is whoever signs in as <see cref="AdminUsername"/>.</item>
/// <item><b>Flags:</b> every flag is on.</item>
/// <item><b>The clock:</b> <see cref="Time"/>, which stays at <see cref="Now"/>.</item>
/// <item><b>The other services</b> (Analytics, Research, the sync worker): each can't be reached unless a test gives
/// <see cref="Services"/> an answer under its client's name.</item>
/// <item><b>The event bus:</b> the real one, on a RabbitMQ of the class's own in a container, since the dead letters
/// are queues only a broker has.</item>
/// </list>
/// </summary>
public class CatalogOpsApp(PostgresServer server) : IAsyncLifetime
{
    public const string AdminUsername = "site-admin";

    public static readonly DateTimeOffset Now = new(2026, 6, 15, 12, 0, 0, TimeSpan.Zero);

    private readonly RabbitMqContainer broker = new RabbitMqBuilder("rabbitmq:4.3-management").Build();
    private string connectionString = "";
    private string brokerAddress = "";
    private WebApplication? app;

    public FakeTimeProvider Time { get; } = new(Now);

    /// <summary>
    /// What each of the other services answers a request with, by the name of the client that asks it ("analytics",
    /// "research", "catalog-sync"). A service with no entry, as all start, can't be reached.
    /// </summary>
    public Dictionary<string, Func<HttpRequestMessage, HttpResponseMessage>> Services { get; } = [];

    /// <summary>
    /// A visitor's client.
    /// </summary>
    public HttpClient Visitor { get; private set; } = null!;

    public async ValueTask InitializeAsync()
    {
        connectionString = await server.CreateDatabaseAsync();
        await using (var db = Context())
        {
            await db.Database.MigrateAsync();
        }
        brokerAddress = await StartBrokerAsync();

        var builder = WebApplication.CreateBuilder();
        builder.WebHost.UseTestServer();
        builder.Logging.ClearProviders();
        builder.Configuration["Admin:Users:0"] = AdminUsername;
        builder.Configuration["ConnectionStrings:eventbus"] = brokerAddress;

        builder.Services.AddDbContext<CatalogContext>(options => options.UseNpgsql(connectionString, npgsql => npgsql.UseVector()));
        builder.Services.AddHybridCache();
        builder.Services.AddMemoryCache();
        builder.Services.AddSingleton<TimeProvider>(Time);
        // The bus itself, to count and replay dead letters with; not started, since the catalog subscribes to nothing here.
        builder.Services.AddSingleton<RabbitMQEventBus>();

        builder.Services.AddOpenFeature(openFeature => openFeature.AddInMemoryProvider(_ => TestApi.AllFlagsOn()));
        builder.Services.AddTestSignIn();

        foreach (var name in new[] { "analytics", "research", "catalog-sync" })
        {
            builder.Services.AddHttpClient(name, http => http.BaseAddress = new Uri($"http://{name}.invalid/"))
                .ConfigurePrimaryHttpMessageHandler(() => new ServiceStandIn(this, name));
        }
        builder.Services.AddSingleton(new EmbeddingModel { Id = "test-model", MaxDistance = 0.5 });
        builder.Services.AddSingleton<Universes>();
        builder.Services.AddSingleton(new Branding());
        builder.Services.AddProblemDetails();

        app = builder.Build();
        app.UseAuthentication();
        app.UseAuthorization();
        app.MapOpsApi();
        app.MapAdminOpsApi();
        app.MapDeadLettersApi();
        await app.StartAsync();
        Visitor = app.GetTestClient();
    }

    public async ValueTask DisposeAsync()
    {
        Visitor?.Dispose();
        if (app is not null)
        {
            await app.DisposeAsync();
        }
        await broker.DisposeAsync();
        GC.SuppressFinalize(this);
    }

    /// <summary>
    /// Starts the broker and gives its address.
    /// </summary>
    protected virtual async Task<string> StartBrokerAsync()
    {
        await broker.StartAsync();
        return broker.GetConnectionString();
    }

    /// <summary>
    /// A context of its own, for a test to fill the catalog with or read it back.
    /// </summary>
    public CatalogContext Context() =>
        new(new DbContextOptionsBuilder<CatalogContext>().UseNpgsql(connectionString, npgsql => npgsql.UseVector()).Options);

    /// <summary>
    /// An app admin's client.
    /// </summary>
    public HttpClient Admin(string username = AdminUsername) => app!.GetTestClient().SignedInAs("admin-user", "The Admin", username);

    /// <summary>
    /// A client whose requests are a member's who is no admin.
    /// </summary>
    public HttpClient Member(string? username = "some-member") => app!.GetTestClient().SignedInAs("member-1", "A Member", username);

    /// <summary>
    /// The broker itself, for what no service does: putting a dead letter there by hand and counting a queue.
    /// </summary>
    public async Task<T> BrokerAsync<T>(Func<IChannel, Task<T>> use)
    {
        var ct = TestContext.Current.CancellationToken;
        await using var connection = await new ConnectionFactory { Uri = new Uri(brokerAddress) }.CreateConnectionAsync(ct);
        await using var channel = await connection.CreateChannelAsync(cancellationToken: ct);
        return await use(channel);
    }

    /// <summary>
    /// The broker itself, for something done to it that answers nothing.
    /// </summary>
    public Task BrokerAsync(Func<IChannel, Task> use) => BrokerAsync(async channel =>
    {
        await use(channel);
        return true;
    });

    /// <summary>
    /// What a GET answers the client, read as <typeparamref name="T"/>; fails the test unless the answer is a success.
    /// </summary>
    public static async Task<T> GetAsync<T>(HttpClient client, string url)
    {
        using var response = await client.GetAsync(url, TestContext.Current.CancellationToken);
        Assert.True(response.IsSuccessStatusCode, $"GET {url} answered {(int)response.StatusCode}: {await response.Content.ReadAsStringAsync(TestContext.Current.CancellationToken)}");
        return (await response.Content.ReadFromJsonAsync<T>(TestContext.Current.CancellationToken))!;
    }

    private sealed class ServiceStandIn(CatalogOpsApp app, string name) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) =>
            app.Services.TryGetValue(name, out var answer) ? Task.FromResult(answer(request)) : throw new HttpRequestException($"{name} can't be reached.");
    }
}

/// <summary>
/// <see cref="CatalogOpsApp"/> with no broker to connect to: its address is a port nothing listens on.
/// </summary>
public sealed class CatalogOpsAppWithoutBroker(PostgresServer server) : CatalogOpsApp(server)
{
    protected override Task<string> StartBrokerAsync() => Task.FromResult("amqp://guest:guest@127.0.0.1:1/");
}
