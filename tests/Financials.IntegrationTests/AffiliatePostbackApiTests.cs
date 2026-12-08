using System.Net;
using System.Net.Http.Json;
using Financials.API.Apis;
using Financials.Data;
using Microsoft.EntityFrameworkCore;
using TvTracker;

namespace Financials.IntegrationTests;

/// <summary>
/// A network reporting a sale to <c>/affiliates/postback/{program}</c>, asked over HTTP (<see cref="FinancialsApp"/>)
/// by someone who isn't signed in, as a network isn't: what makes a sale count, what is answered as if nothing were
/// there, what is refused, and that a sale is counted once. Each test has a program and clicks of its own.
/// </summary>
public sealed class AffiliatePostbackApiTests : IClassFixture<FinancialsApp>, IAsyncLifetime
{
    private const string Key = "a-key-the-network-sends";

    private readonly FinancialsApp app;
    private readonly HttpClient admin;
    private readonly string program = $"prog-{Guid.NewGuid():N}"[..24];

    public AffiliatePostbackApiTests(FinancialsApp app)
    {
        this.app = app;
        admin = app.Admin();
    }

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    public async ValueTask InitializeAsync() => await ProgramAsync(program);

    public ValueTask DisposeAsync()
    {
        admin.Dispose();
        return ValueTask.CompletedTask;
    }

    private async Task ProgramAsync(string name, string currency = "USD", bool enabled = true)
    {
        using var saved = await admin.PutAsJsonAsync($"/api/v1/affiliates/programs/{name}",
            new SaveAffiliateProgramRequest(["Netflix"], [], "https://net.example/c?u={url}&sub={click}", Key, currency, Test: false, Enabled: enabled), Ct);
        Assert.Equal(HttpStatusCode.OK, saved.StatusCode);
    }

    private Task<HttpResponseMessage> PostbackAsync(string query, string? to = null) =>
        app.Visitor.GetAsync($"/api/v1/affiliates/postback/{to ?? program}?{query}", Ct);

    private async Task<List<AffiliateConversion>> SalesAsync(string? of = null)
    {
        await using var db = app.Context();
        return await db.AffiliateConversions.AsNoTracking().Where(c => c.Program == (of ?? program)).ToListAsync(Ct);
    }

    // --- A sale that counts -------------------------------------------------------------------------------------------

    [Fact]
    public async Task A_sale_for_a_click_that_went_through_the_program_is_kept_in_the_programs_currency()
    {
        var click = await app.ClickAsync(program);
        var now = app.Time.GetUtcNow().UtcDateTime;

        using var answer = await PostbackAsync($"click={click}&transaction=tx-1&amount=12.349&key={Key}");

        Assert.Equal("ok", await FinancialsApp.ReadAsync<string>(answer));
        var sale = Assert.Single(await SalesAsync());
        Assert.Equal((click, "tx-1", 12.35m, "USD", now), (sale.ClickId, sale.TransactionId, sale.Amount, sale.Currency, sale.ReceivedAtUtc));
    }

    [Fact]
    public async Task The_click_id_is_read_as_the_link_carried_it_and_the_programs_name_in_any_case()
    {
        var click = await app.ClickAsync(program);

        using var answer = await PostbackAsync($"click={click:N}&transaction=tx-1&amount=1&currency=usd&key={Key}", to: program.ToUpperInvariant());

        Assert.Equal(HttpStatusCode.OK, answer.StatusCode);
        Assert.Equal(click, Assert.Single(await SalesAsync()).ClickId);
    }

    [Fact]
    public async Task A_sale_reported_without_an_amount_counts_as_a_sale_worth_nothing()
    {
        var click = await app.ClickAsync(program);

        using var answer = await PostbackAsync($"click={click}&transaction=tx-1&key={Key}");

        Assert.Equal(HttpStatusCode.OK, answer.StatusCode);
        Assert.Equal(0m, Assert.Single(await SalesAsync()).Amount);
    }

    [Fact]
    public async Task The_same_transaction_reported_again_is_counted_once()
    {
        var click = await app.ClickAsync(program);

        using var first = await PostbackAsync($"click={click}&transaction=tx-1&amount=5&key={Key}");
        using var again = await PostbackAsync($"click={click}&transaction=tx-1&amount=7&key={Key}");
        using var another = await PostbackAsync($"click={click}&transaction=tx-2&amount=2&key={Key}");

        Assert.Equal("ok", await FinancialsApp.ReadAsync<string>(first));
        Assert.Equal("already counted", await FinancialsApp.ReadAsync<string>(again));
        Assert.Equal("ok", await FinancialsApp.ReadAsync<string>(another));
        Assert.Equal([2m, 5m], (await SalesAsync()).Select(s => s.Amount).Order());
    }

    [Fact]
    public async Task A_network_that_sends_no_transaction_id_gets_one_sale_for_each_click()
    {
        var click = await app.ClickAsync(program);

        using var first = await PostbackAsync($"click={click}&amount=5&key={Key}");
        using var again = await PostbackAsync($"click={click}&amount=5&key={Key}");

        Assert.Equal("ok", await FinancialsApp.ReadAsync<string>(first));
        Assert.Equal("already counted", await FinancialsApp.ReadAsync<string>(again));
        Assert.Equal(click.ToString("N"), Assert.Single(await SalesAsync()).TransactionId);
    }

    [Fact]
    public async Task Two_programs_may_use_the_same_transaction_id()
    {
        var other = $"prog-{Guid.NewGuid():N}"[..24];
        await ProgramAsync(other, currency: "eur");
        var (mine, theirs) = (await app.ClickAsync(program), await app.ClickAsync(other));

        using var first = await PostbackAsync($"click={mine}&transaction=tx-1&amount=5&key={Key}");
        using var second = await PostbackAsync($"click={theirs}&transaction=tx-1&amount=6&key={Key}", to: other);

        Assert.Equal("ok", await FinancialsApp.ReadAsync<string>(first));
        Assert.Equal("ok", await FinancialsApp.ReadAsync<string>(second));
        Assert.Equal((6m, "EUR"), Assert.Single((await SalesAsync(other)).Select(s => (s.Amount, s.Currency))));
    }

    [Fact]
    public async Task A_program_switched_off_since_the_click_still_takes_its_sale()
    {
        var click = await app.ClickAsync(program);
        await ProgramAsync(program, enabled: false);

        using var answer = await PostbackAsync($"click={click}&transaction=tx-1&amount=3&key={Key}");

        Assert.Equal(HttpStatusCode.OK, answer.StatusCode);
        Assert.Single(await SalesAsync());
    }

    [Fact]
    public async Task A_sale_still_counts_while_affiliate_links_are_switched_off()
    {
        var click = await app.ClickAsync(program);
        app.Off.Add(FeatureFlags.Affiliates);
        try
        {
            using var answer = await PostbackAsync($"click={click}&transaction=tx-1&amount=3&key={Key}");

            Assert.Equal(HttpStatusCode.OK, answer.StatusCode);
            Assert.Single(await SalesAsync());
        }
        finally
        {
            app.Off.Remove(FeatureFlags.Affiliates);
        }
    }

    [Fact]
    public async Task A_program_from_configuration_takes_sales_with_its_own_key()
    {
        var click = await app.ClickAsync("configured-prime", service: "Prime Video");
        var transaction = $"tx-{Guid.NewGuid():N}";

        using var wrongKey = await PostbackAsync($"click={click}&transaction={transaction}&amount=3&key={Key}", to: "configured-prime");
        using var answer = await PostbackAsync($"click={click}&transaction={transaction}&amount=3&key=the-configured-programs-key", to: "configured-prime");

        Assert.Equal(HttpStatusCode.NotFound, wrongKey.StatusCode);
        Assert.Equal(HttpStatusCode.OK, answer.StatusCode);
        Assert.Equal("GBP", Assert.Single(await SalesAsync("configured-prime"), s => s.TransactionId == transaction).Currency);
    }

    // --- Nothing there ------------------------------------------------------------------------------------------------

    [Fact]
    public async Task An_unknown_program_a_wrong_key_or_a_click_that_isnt_the_programs_is_answered_as_if_nothing_were_there()
    {
        var other = $"prog-{Guid.NewGuid():N}"[..24];
        await ProgramAsync(other);
        var mine = await app.ClickAsync(program);
        var theirs = await app.ClickAsync(other);
        var plain = await app.ClickAsync(null);
        string[] postbacks =
        [
            $"no-such-program?click={mine}&amount=1&key={Key}",
            $"{program}?click={mine}&amount=1&key=not-the-programs-key",
            $"{program}?click={mine}&amount=1&key={Key.ToUpperInvariant()}",
            $"{program}?click={mine}&amount=1",
            $"{program}?click={mine}&amount=1&key=",
            $"{program}?amount=1&key={Key}",
            $"{program}?click=not-a-click&amount=1&key={Key}",
            $"{program}?click={Guid.NewGuid()}&amount=1&key={Key}",
            $"{program}?click={theirs}&amount=1&key={Key}",
            $"{program}?click={plain}&amount=1&key={Key}",
        ];

        foreach (var postback in postbacks)
        {
            using var answer = await app.Visitor.GetAsync($"/api/v1/affiliates/postback/{postback}", Ct);

            Assert.Equal((postback, HttpStatusCode.NotFound), (postback, answer.StatusCode));
        }
        Assert.Empty(await SalesAsync());
        Assert.Empty(await SalesAsync(other));
    }

    [Fact]
    public async Task A_click_dated_ahead_of_now_or_long_ago_isnt_waited_for()
    {
        var ahead = Guid.CreateVersion7(app.Time.GetUtcNow().AddHours(1));
        var old = Guid.CreateVersion7(app.Time.GetUtcNow().AddMinutes(-1));

        // The clock stands still in these tests, so a wait would never end.
        using var first = await PostbackAsync($"click={ahead}&amount=1&key={Key}");
        using var second = await PostbackAsync($"click={old}&amount=1&key={Key}");

        Assert.Equal(HttpStatusCode.NotFound, first.StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, second.StatusCode);
    }

    // --- A click still on its way --------------------------------------------------------------------------------------

    [Fact]
    public async Task A_sale_reported_a_beat_ahead_of_its_click_waits_for_it()
    {
        var click = Guid.CreateVersion7(app.Time.GetUtcNow());

        var postback = PostbackAsync($"click={click}&transaction=tx-1&amount=4&key={Key}");
        await Task.Delay(TimeSpan.FromMilliseconds(300), Ct);
        Assert.False(postback.IsCompleted);
        await app.DeliverAsync(new TvTracker.IntegrationEvents.OutboundClickedIntegrationEvent(click, Guid.NewGuid(), "Harbour Lights", "Netflix", "stream",
            "show", "US", TvTracker.IntegrationEvents.OutboundSurfaces.WatchNow, "free", program, app.Time.GetUtcNow()));
        using var answer = await WhileTimePassesAsync(postback);

        Assert.Equal("ok", await FinancialsApp.ReadAsync<string>(answer));
        Assert.Single(await SalesAsync());
    }

    [Fact]
    public async Task A_click_that_never_arrives_is_given_up_on_after_a_few_seconds()
    {
        var click = Guid.CreateVersion7(app.Time.GetUtcNow());
        var before = app.Time.GetUtcNow();

        using var answer = await WhileTimePassesAsync(PostbackAsync($"click={click}&transaction=tx-1&amount=4&key={Key}"));

        Assert.Equal(HttpStatusCode.NotFound, answer.StatusCode);
        Assert.InRange(app.Time.GetUtcNow() - before, TimeSpan.FromSeconds(3), TimeSpan.FromSeconds(10));
        Assert.Empty(await SalesAsync());
    }

    /// <summary>
    /// Moves the clock on half a second at a time, as the wait for a click counts it, until the request is answered.
    /// </summary>
    private async Task<HttpResponseMessage> WhileTimePassesAsync(Task<HttpResponseMessage> request)
    {
        for (var step = 0; step < 200 && !request.IsCompleted; step++)
        {
            await Task.WhenAny(request, Task.Delay(TimeSpan.FromMilliseconds(150), Ct));
            if (!request.IsCompleted)
            {
                app.Time.Advance(TimeSpan.FromMilliseconds(500));
            }
        }
        return await request;
    }

    // --- Refused ------------------------------------------------------------------------------------------------------

    [Theory]
    [InlineData("amount=-1", "amount is a commission of 0 to 100000, with a dot for decimals.")]
    [InlineData("amount=100000.01", "amount is a commission of 0 to 100000, with a dot for decimals.")]
    [InlineData("amount=twelve", "amount is a commission of 0 to 100000, with a dot for decimals.")]
    [InlineData("amount=", "amount is a commission of 0 to 100000, with a dot for decimals.")]
    [InlineData("amount=1e3", "amount is a commission of 0 to 100000, with a dot for decimals.")]
    [InlineData("amount=5&currency=EUR", "This program is paid in USD.")]
    [InlineData("amount=5&transaction=" + LongTransaction, "transaction is at most 128 characters.")]
    public async Task A_sale_that_cant_be_right_is_refused_and_says_why(string query, string expected)
    {
        var click = await app.ClickAsync(program);

        using var refused = await PostbackAsync($"click={click}&key={Key}&{query}");

        Assert.Equal(expected, await FinancialsApp.ProblemAsync(refused, "postback"));
        Assert.Empty(await SalesAsync());
    }

    private const string LongTransaction = "t23456789-t23456789-t23456789-t23456789-t23456789-t23456789-t23456789-t23456789-t23456789-t23456789-t23456789-t23456789-t23456789";

    [Theory]
    [InlineData("12,50")]
    [InlineData("1,5")]
    [InlineData("1.234,56")]
    public async Task An_amount_with_a_comma_for_decimals_is_refused_not_taken_for_a_larger_one(string amount)
    {
        var click = await app.ClickAsync(program);

        using var refused = await PostbackAsync($"click={click}&transaction=tx-1&key={Key}&amount={amount}");

        Assert.Equal("amount is a commission of 0 to 100000, with a dot for decimals.", await FinancialsApp.ProblemAsync(refused, "postback"));
        Assert.Empty(await SalesAsync());
    }

    [Fact]
    public async Task The_largest_commission_and_the_longest_transaction_id_are_kept()
    {
        var click = await app.ClickAsync(program);
        var transaction = LongTransaction[..128];

        using var answer = await PostbackAsync($"click={click}&transaction={transaction}&amount=100000&key={Key}");

        Assert.Equal(HttpStatusCode.OK, answer.StatusCode);
        Assert.Equal((transaction, 100000m), Assert.Single((await SalesAsync()).Select(s => (s.TransactionId, s.Amount))));
    }
}
