using System.Net;
using TvTracker.IntegrationEvents;
using TvTracker;
using TvTracker.Tests;
using TvTracker.UI.Services;

namespace UI.UnitTests;

/// <summary>
/// The app's answer to "is this feature on for this person": asked of the flag server with the person's plan, as the
/// services ask it, so the app hides exactly what a service would refuse, and names the plan that would unlock it.
/// </summary>
public class FeatureFlagStoreTests
{
    private const string Flag = "deep-cuts";

    private static HttpResponseMessage PlanOf(string plan) => StandInHttp.Json($$"""{"plan":"{{plan}}","name":"{{plan}}","shareLists":false}""");

    /// <summary>
    /// A backend whose members are on <paramref name="plan"/> and whose flag is part of <paramref name="plans"/> only.
    /// </summary>
    private static Backend Selling(string plan, params string[] plans)
    {
        var backend = new Backend(_ => PlanOf(plan));
        backend.Flagd.IsOn = (flag, asPlan) => flag != Flag || asPlan is null || plans.Contains(asPlan);
        return backend;
    }

    [Fact]
    public async Task While_plans_are_off_nobody_is_asked_for_a_plan_and_nothing_is_limited()
    {
        var backend = Selling(Plans.Free, Plans.Plus);
        backend.Flagd.IsOn = (flag, plan) => flag != FeatureFlags.Plans;
        backend.Auth.Be("ann");
        var flags = await backend.FlagsAsync();

        Assert.True(await flags.IsEnabledAsync(Flag));
        Assert.Null(await flags.UnlockedByAsync(Flag));
        Assert.Empty(backend.Http.Requests);
        Assert.Contains((Flag, null), backend.Flagd.Asked);
    }

    [Fact]
    public async Task A_visitor_is_on_the_free_plan_without_asking_identity()
    {
        var backend = Selling(Plans.Free, Plans.Plus);
        var flags = await backend.FlagsAsync();

        Assert.False(await flags.IsEnabledAsync(Flag));
        Assert.Equal(Plans.Plus, await flags.UnlockedByAsync(Flag));
        Assert.Empty(backend.Http.Requests);
    }

    [Fact]
    public async Task A_member_is_asked_about_with_their_own_plan()
    {
        var free = Selling(Plans.Free, Plans.Plus, Plans.Family);
        free.Auth.Be("ann");
        var plus = Selling(Plans.Plus, Plans.Plus, Plans.Family);
        plus.Auth.Be("ben");

        Assert.False(await (await free.FlagsAsync()).IsEnabledAsync(Flag));
        Assert.True(await (await plus.FlagsAsync()).IsEnabledAsync(Flag));
        Assert.Equal(["api/v1/me/plan"], free.Paths);
    }

    [Fact]
    public async Task A_locked_feature_names_the_cheapest_plan_that_has_it_and_none_when_no_upgrade_would_help()
    {
        async Task<string?> UnlockedByAsync(string plan, params string[] plans)
        {
            var backend = Selling(plan, plans);
            backend.Auth.Be("ann");
            return await (await backend.FlagsAsync()).UnlockedByAsync(Flag);
        }

        Assert.Equal(Plans.Plus, await UnlockedByAsync(Plans.Free, Plans.Plus, Plans.Family));
        Assert.Equal(Plans.Family, await UnlockedByAsync(Plans.Free, Plans.Family));
        Assert.Equal(Plans.Family, await UnlockedByAsync(Plans.Plus, Plans.Family));
        // On already.
        Assert.Null(await UnlockedByAsync(Plans.Plus, Plans.Plus));
        // Off for everyone: not something to sell.
        Assert.Null(await UnlockedByAsync(Plans.Free));
    }

    [Theory]
    [InlineData(HttpStatusCode.ServiceUnavailable)]
    [InlineData(HttpStatusCode.Unauthorized)]
    [InlineData(HttpStatusCode.NotFound)]
    public async Task A_member_whose_plan_cant_be_found_is_let_in_as_the_services_let_them(HttpStatusCode status)
    {
        var backend = new Backend(_ => new HttpResponseMessage(status));
        backend.Flagd.IsOn = (flag, plan) => flag != Flag || plan is null;
        backend.Auth.Be("ann");
        var flags = await backend.FlagsAsync();

        Assert.True(await flags.IsEnabledAsync(Flag));
        Assert.Null(await flags.UnlockedByAsync(Flag));
    }

    [Fact]
    public async Task Answers_are_kept_so_a_page_full_of_gated_parts_asks_once_until_they_are_cleared()
    {
        var backend = Selling(Plans.Free, Plans.Plus);
        backend.Auth.Be("ann");
        var flags = await backend.FlagsAsync();

        for (var i = 0; i < 5; i++)
        {
            Assert.False(await flags.IsEnabledAsync(Flag));
        }
        Assert.Single(backend.Http.Requests);
        Assert.Single(backend.Flagd.Asked, a => a.Flag == Flag);

        // They upgrade; the plan page clears what was kept.
        backend.Flagd.IsOn = (_, _) => true;
        Assert.False(await flags.IsEnabledAsync(Flag));
        flags.Clear();
        Assert.True(await flags.IsEnabledAsync(Flag));
        Assert.Equal(2, backend.Http.Requests.Count);
    }

    [Fact]
    public async Task One_persons_answer_isnt_given_to_the_next_to_sign_in()
    {
        var plans = new Dictionary<string, string> { ["ann"] = Plans.Free, ["ben"] = Plans.Plus };
        var who = "ann";
        var backend = new Backend(_ => PlanOf(plans[who]));
        backend.Flagd.IsOn = (flag, plan) => flag != Flag || plan == Plans.Plus;
        var flags = await backend.FlagsAsync();

        backend.Auth.Be("ann");
        Assert.False(await flags.IsEnabledAsync(Flag));

        who = "ben";
        backend.Auth.Be("ben");
        Assert.True(await flags.IsEnabledAsync(Flag));
    }

    [Fact]
    public async Task A_gated_sections_data_isnt_fetched_while_its_flag_is_off()
    {
        var backend = new Backend(_ => PlanOf(Plans.Free));
        backend.Flagd.IsOn = (flag, _) => flag != Flag;
        var flags = await backend.FlagsAsync();
        var loads = 0;
        Task<string?> LoadAsync()
        {
            loads++;
            return Task.FromResult<string?>("data");
        }

        Assert.Null(await flags.IfEnabledAsync(Flag, LoadAsync));
        Assert.Equal(0, loads);
        Assert.Equal("data", await flags.IfEnabledAsync("another", LoadAsync));
    }
}
