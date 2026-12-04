using Testcontainers.RabbitMq;

[assembly: AssemblyFixture(typeof(EventBus.IntegrationTests.RabbitMqServer))]

namespace EventBus.IntegrationTests;

/// <summary>
/// One real RabbitMQ for a test run, in a container. Each test asks it for a virtual host of its own, so the dead
/// letters, which every service shares, are that test's alone.
/// </summary>
public sealed class RabbitMqServer : IAsyncLifetime
{
    private const string User = "rabbitmq";

    private readonly RabbitMqContainer container = new RabbitMqBuilder("rabbitmq:4.3-management").WithUsername(User).WithPassword(User).Build();

    public async ValueTask InitializeAsync() => await container.StartAsync();

    public async ValueTask DisposeAsync() => await container.DisposeAsync();

    /// <summary>
    /// A new, empty virtual host, and the connection string for it.
    /// </summary>
    public async Task<string> CreateVirtualHostAsync()
    {
        var name = $"test_{Guid.NewGuid():N}";
        foreach (var command in new[] { new[] { "rabbitmqctl", "add_vhost", name }, ["rabbitmqctl", "set_permissions", "-p", name, User, ".*", ".*", ".*"] })
        {
            var result = await container.ExecAsync(command);
            if (result.ExitCode != 0)
            {
                throw new InvalidOperationException($"{string.Join(' ', command)} failed: {result.Stderr}");
            }
        }
        return new UriBuilder(container.GetConnectionString()) { Path = name }.Uri.ToString();
    }
}
