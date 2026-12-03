using Identity.API.Services;
using Identity.Data;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;
using TvTracker.IntegrationEvents;
using TvTracker.Persistence;
using TvTracker.Tests;

namespace Identity.IntegrationTests;

/// <summary>
/// A member's effective plan: the one they pay for, or the family plan while they belong to a family whose owner pays
/// for it. Each change says what moved, once, for exactly the people whose plan moved.
/// </summary>
public sealed class PlanStateTests(IdentityDatabase database) : IClassFixture<IdentityDatabase>
{
    private static readonly DateTimeOffset At = new(2031, 5, 6, 7, 8, 9, TimeSpan.Zero);

    private readonly RecordingEventBus bus = new();
    private readonly string owner = $"owner-{Guid.NewGuid():N}";
    private readonly string member = $"member-{Guid.NewGuid():N}";

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static UserProfile Profile(string userId, string plan = Plans.Free) =>
        new() { UserId = userId, DisplayName = userId, Plan = plan, EffectivePlan = plan };

    private FamilyMember Membership() => new() { UserId = member, OwnerUserId = owner, JoinedAtUtc = At.UtcDateTime };

    private async Task SaveAsync(params object[] rows)
    {
        await using var db = database.Context();
        db.AddRange(rows);
        await db.SaveChangesAsync(Ct);
    }

    /// <summary>
    /// A change made as an endpoint makes it: on one context, saved once, its events published after.
    /// </summary>
    private async Task<T> ChangeAsync<T>(Func<IdentityContext, IIntegrationEventOutbox, Task<T>> change)
    {
        await using var db = database.Context();
        var outbox = new IntegrationEventOutbox<IdentityContext>(db, bus, TimeProvider.System, NullLogger<IntegrationEventOutbox<IdentityContext>>.Instance);
        var result = await change(db, outbox);
        await db.SaveChangesAsync(Ct);
        await outbox.PublishAddedAsync(Ct);
        return result;
    }

    private Task<bool> SetPlanAsync(string userId, string plan) => ChangeAsync(async (db, outbox) =>
        await PlanState.SetPaidPlanAsync(db, outbox, await db.Profiles.SingleAsync(p => p.UserId == userId, Ct), plan, At, Ct));

    private async Task<(string Paid, string Effective)> PlansOfAsync(string userId)
    {
        await using var db = database.Context();
        var profile = await db.Profiles.AsNoTracking().SingleAsync(p => p.UserId == userId, Ct);
        return (profile.Plan, profile.EffectivePlan);
    }

    private List<(string User, string Plan)> Changes() => bus.Of<UserPlanChangedIntegrationEvent>().Select(e => (e.UserId, e.Plan)).ToList();

    [Fact]
    public async Task Setting_a_plan_moves_it_and_says_so_once()
    {
        await SaveAsync(Profile(owner));

        Assert.True(await SetPlanAsync(owner, Plans.Plus));

        Assert.Equal((Plans.Plus, Plans.Plus), await PlansOfAsync(owner));
        Assert.Equal([(owner, Plans.Plus)], Changes());

        // The same plan again changes nothing and says nothing.
        bus.Clear();
        Assert.False(await SetPlanAsync(owner, Plans.Plus));
        Assert.Empty(Changes());
    }

    [Fact]
    public async Task An_owner_taking_the_family_plan_gives_it_to_the_members_who_pay_for_none()
    {
        var paying = $"paying-{Guid.NewGuid():N}";
        await SaveAsync(Profile(owner), Profile(member), Profile(paying, Plans.Plus), Membership(),
            new FamilyMember { UserId = paying, OwnerUserId = owner, JoinedAtUtc = At.UtcDateTime });

        await SetPlanAsync(owner, Plans.Family);

        Assert.Equal((Plans.Free, Plans.Family), await PlansOfAsync(member));
        // What a member pays for themselves stands.
        Assert.Equal((Plans.Plus, Plans.Plus), await PlansOfAsync(paying));
        Assert.Equal([(member, Plans.Family), (owner, Plans.Family)], Changes().Order());
    }

    [Fact]
    public async Task An_owner_dropping_the_family_plan_takes_it_back_from_the_members()
    {
        await SaveAsync(Profile(owner, Plans.Family), new UserProfile { UserId = member, DisplayName = member, Plan = Plans.Free, EffectivePlan = Plans.Family }, Membership());

        await SetPlanAsync(owner, Plans.Free);

        Assert.Equal((Plans.Free, Plans.Free), await PlansOfAsync(member));
        Assert.Equal([(member, Plans.Free), (owner, Plans.Free)], Changes().Order());
    }

    [Fact]
    public async Task An_owner_on_another_paid_plan_shares_nothing()
    {
        await SaveAsync(Profile(owner), Profile(member), Membership());

        await SetPlanAsync(owner, Plans.Plus);

        Assert.Equal((Plans.Free, Plans.Free), await PlansOfAsync(member));
        Assert.Equal([(owner, Plans.Plus)], Changes());
    }

    [Fact]
    public async Task Joining_and_leaving_a_family_count_from_the_save_that_makes_them()
    {
        await SaveAsync(Profile(owner, Plans.Family), Profile(member));

        // Joined and recomputed in one save: the membership isn't stored yet when the plan is worked out.
        await ChangeAsync(async (db, outbox) =>
        {
            db.FamilyMembers.Add(Membership());
            await PlanState.RecomputeAsync(db, outbox, At, [member], Ct);
            return true;
        });

        Assert.Equal((Plans.Free, Plans.Family), await PlansOfAsync(member));
        Assert.Equal([(member, Plans.Family)], Changes());

        bus.Clear();
        await ChangeAsync(async (db, outbox) =>
        {
            db.FamilyMembers.Remove(await db.FamilyMembers.SingleAsync(m => m.UserId == member, Ct));
            await PlanState.RecomputeAsync(db, outbox, At, [member], Ct);
            return true;
        });

        Assert.Equal((Plans.Free, Plans.Free), await PlansOfAsync(member));
        Assert.Equal([(member, Plans.Free)], Changes());
    }

    [Fact]
    public async Task An_owner_being_deleted_pays_for_nobody_from_that_save_on()
    {
        await SaveAsync(Profile(owner, Plans.Family), new UserProfile { UserId = member, DisplayName = member, Plan = Plans.Free, EffectivePlan = Plans.Family }, Membership());

        await ChangeAsync(async (db, outbox) =>
        {
            db.Profiles.Remove(await db.Profiles.SingleAsync(p => p.UserId == owner, Ct));
            await PlanState.RecomputeAsync(db, outbox, At, await PlanState.MembersOfAsync(db, owner, Ct), Ct);
            return true;
        });

        Assert.Equal((Plans.Free, Plans.Free), await PlansOfAsync(member));
        Assert.Equal([(member, Plans.Free)], Changes());
    }

    [Fact]
    public async Task Recomputing_someone_whose_plan_hasnt_moved_says_nothing()
    {
        await SaveAsync(Profile(owner, Plans.Family), new UserProfile { UserId = member, DisplayName = member, Plan = Plans.Free, EffectivePlan = Plans.Family }, Membership());

        await ChangeAsync(async (db, outbox) =>
        {
            await PlanState.RecomputeAsync(db, outbox, At, [owner, member], Ct);
            return true;
        });

        Assert.Empty(Changes());
    }
}
