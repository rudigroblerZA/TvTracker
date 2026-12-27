using System.Net;
using System.Net.Http.Json;
using System.Text.Json.Nodes;
using Identity.API.Apis;
using Microsoft.EntityFrameworkCore;
using TvTracker;
using TvTracker.IntegrationEvents;

namespace Identity.IntegrationTests;

/// <summary>
/// Plans and the Family plan's members, asked over HTTP (<see cref="IdentityApp"/>): a member's own plan, an admin
/// setting one, and a family's invite link, joining, leaving and being removed, with what each does to the plan a
/// member has in effect. Each test makes members of its own.
/// </summary>
public sealed class PlansAndFamilyApiTests(IdentityApp app) : IClassFixture<IdentityApp>, IDisposable
{
    private readonly List<HttpClient> clients = [];
    private readonly string run = Guid.NewGuid().ToString("N")[..8];

    public void Dispose() => clients.ForEach(c => c.Dispose());

    [Fact]
    public async Task A_new_member_is_on_the_free_plan()
    {
        var (_, member) = await MemberAsync("Ines");

        var plan = await IdentityApp.GetAsync<PlanDto>(member, "/api/v1/me/plan");

        Assert.Equal(new PlanDto(Plans.Free, "Free", null, true, null, Plans.Free, false), plan);
    }

    [Fact]
    public async Task An_admin_sets_a_members_plan_and_the_other_services_hear_of_it()
    {
        var (id, member) = await MemberAsync("Kenji");
        var admin = Admin();

        using var set = await admin.PutAsJsonAsync($"/api/v1/admin/plans/users/{id}", new SetPlanRequest(Plans.Plus), Ct);
        using var same = await admin.PutAsJsonAsync($"/api/v1/admin/plans/users/{id}", new SetPlanRequest(Plans.Plus), Ct);

        Assert.Equal(new PlanUserDto(id, "Kenji", null, Plans.Plus, IdentityApp.Now.UtcDateTime), await set.Content.ReadFromJsonAsync<PlanUserDto>(Ct));
        Assert.Equal(HttpStatusCode.OK, same.StatusCode);
        var changed = Assert.Single(app.Bus.Of<UserPlanChangedIntegrationEvent>(), e => e.UserId == id);
        Assert.Equal((Plans.Plus, IdentityApp.Now), (changed.Plan, changed.ChangedAtUtc));
        var plan = await IdentityApp.GetAsync<PlanDto>(member, "/api/v1/me/plan");
        Assert.Equal((Plans.Plus, "Pro", Plans.Plus, true), (plan.Plan, plan.Name, plan.Purchased, plan.TrackServices));
    }

    [Fact]
    public async Task Setting_plans_is_hidden_from_anyone_who_isnt_an_admin()
    {
        var (id, member) = await MemberAsync("Robin");

        using var search = await member.GetAsync("/api/v1/admin/plans/users?q=Robin", Ct);
        using var set = await member.PutAsJsonAsync($"/api/v1/admin/plans/users/{id}", new SetPlanRequest(Plans.Family), Ct);
        using var accounts = await member.GetAsync("/api/v1/admin/accounts", Ct);

        Assert.Equal(HttpStatusCode.NotFound, search.StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, set.StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, accounts.StatusCode);
        Assert.Equal(Plans.Free, (await IdentityApp.GetAsync<PlanDto>(member, "/api/v1/me/plan")).Plan);
    }

    [Fact]
    public async Task A_plan_that_doesnt_exist_or_a_member_who_doesnt_is_refused()
    {
        var (id, _) = await MemberAsync("Noor");
        var admin = Admin();

        using var unknownPlan = await admin.PutAsJsonAsync($"/api/v1/admin/plans/users/{id}", new SetPlanRequest("platinum"), Ct);
        using var unknownMember = await admin.PutAsJsonAsync($"/api/v1/admin/plans/users/no-such-{run}", new SetPlanRequest(Plans.Plus), Ct);

        Assert.Equal(HttpStatusCode.BadRequest, unknownPlan.StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, unknownMember.StatusCode);
        Assert.DoesNotContain(app.Bus.Of<UserPlanChangedIntegrationEvent>(), e => e.UserId == id);
    }

    [Fact]
    public async Task An_admin_finds_members_by_part_of_a_name_or_email_and_without_a_term_sees_who_pays()
    {
        var (payer, _) = await MemberAsync($"Paying {run}", $"payer-{run}@example.test");
        var (free, _) = await MemberAsync($"Thrifty {run}");
        var admin = Admin();
        using var set = await admin.PutAsJsonAsync($"/api/v1/admin/plans/users/{payer}", new SetPlanRequest(Plans.Family), Ct);

        var byName = await IdentityApp.GetAsync<List<PlanUserDto>>(admin, $"/api/v1/admin/plans/users?q={run.ToUpperInvariant()}");
        var byEmail = await IdentityApp.GetAsync<List<PlanUserDto>>(admin, $"/api/v1/admin/plans/users?q=payer-{run}@");
        var paying = await IdentityApp.GetAsync<List<PlanUserDto>>(admin, "/api/v1/admin/plans/users");

        // Paying members first, then by name.
        Assert.Equal([payer, free], byName.Select(u => u.UserId));
        Assert.Equal([payer], byEmail.Select(u => u.UserId));
        Assert.Contains(paying, u => u.UserId == payer);
        Assert.DoesNotContain(paying, u => u.UserId == free);
        Assert.All(paying, u => Assert.NotEqual(Plans.Free, u.Plan));
    }

    [Fact]
    public async Task An_underscore_or_percent_sign_in_the_term_is_matched_as_written()
    {
        var (underscored, _) = await MemberAsync($"Sam {run}", $"a_b-{run}@example.test");
        await MemberAsync($"Alex {run}", $"aXb-{run}@example.test");
        var admin = Admin();

        var found = await IdentityApp.GetAsync<List<PlanUserDto>>(admin, $"/api/v1/admin/plans/users?q=a_b-{run}");
        var everyone = await IdentityApp.GetAsync<List<PlanUserDto>>(admin, "/api/v1/admin/plans/users?q=%25");

        Assert.Equal([underscored], found.Select(u => u.UserId));
        Assert.Empty(everyone);
    }

    [Fact]
    public async Task The_account_numbers_count_members_and_those_on_a_paid_plan()
    {
        var admin = Admin();
        var before = await IdentityApp.GetAsync<AccountsDto>(admin, "/api/v1/admin/accounts");
        var (payer, _) = await MemberAsync("Paying");
        await MemberAsync("Free");
        using var set = await admin.PutAsJsonAsync($"/api/v1/admin/plans/users/{payer}", new SetPlanRequest(Plans.Plus), Ct);

        var after = await IdentityApp.GetAsync<AccountsDto>(admin, "/api/v1/admin/accounts?days=1");

        // Other tests in the class add members too, so these are at-leasts.
        Assert.True(after.Accounts >= before.Accounts + 2);
        Assert.True(after.OnPaidPlan >= before.OnPaidPlan + 1);
        Assert.Equal(after.Accounts, after.NewAccounts.Count);
        Assert.All(after.NewAccounts, created => Assert.Equal(IdentityApp.Now.UtcDateTime, created));
    }

    [Fact]
    public async Task Someone_with_no_family_plan_has_no_family_and_cant_invite()
    {
        var (_, member) = await MemberAsync("Solo");

        var family = await IdentityApp.GetAsync<FamilyDto>(member, "/api/v1/me/family");
        using var invite = await member.PostAsync("/api/v1/me/family/invite", null, Ct);
        var problem = await invite.Content.ReadFromJsonAsync<JsonObject>(Ct);

        Assert.Equal(new FamilyDto("none", false, null, [], Plans.FamilyMembers, null), family, FamilyComparer.Instance);
        Assert.Equal(HttpStatusCode.Forbidden, invite.StatusCode);
        Assert.Equal(PlanRefusal.ProblemType, problem!["type"]!.GetValue<string>());
    }

    [Fact]
    public async Task A_family_owners_invite_link_stays_the_same_and_says_whose_it_is()
    {
        var (_, owner) = await OwnerAsync("Ada");
        var (_, guest) = await MemberAsync("Guest");

        var token = await InviteAsync(owner);
        var again = await InviteAsync(owner);
        var invite = await IdentityApp.GetAsync<FamilyInviteDto>(guest, $"/api/v1/family/invites/{token}");
        var family = await IdentityApp.GetAsync<FamilyDto>(owner, "/api/v1/me/family");

        Assert.Equal(token, again);
        Assert.Equal(new FamilyInviteDto("Ada", Plans.FamilyMembers, true), invite);
        Assert.Equal(("owner", true, "Ada", token), (family.Role, family.Active, family.OwnerName, family.InviteToken));
    }

    [Fact]
    public async Task Joining_a_family_gives_the_member_its_plan_without_having_bought_one()
    {
        var (ownerId, owner) = await OwnerAsync("Ada");
        var (memberId, member) = await MemberAsync("Sam");
        var token = await InviteAsync(owner);

        using var joined = await member.PostAsJsonAsync("/api/v1/family/join", new JoinFamilyRequest(token), Ct);
        using var again = await member.PostAsJsonAsync("/api/v1/family/join", new JoinFamilyRequest(token), Ct);
        var asMember = await joined.Content.ReadFromJsonAsync<FamilyDto>(Ct);
        var asOwner = await IdentityApp.GetAsync<FamilyDto>(owner, "/api/v1/me/family");
        var plan = await IdentityApp.GetAsync<PlanDto>(member, "/api/v1/me/plan");

        Assert.Equal(HttpStatusCode.OK, joined.StatusCode);
        Assert.Equal(HttpStatusCode.OK, again.StatusCode);
        // A member sees who else is in the family, but only the owner gets their ids and the invite link.
        Assert.Equal(("member", true, "Ada", null), (asMember!.Role, asMember.Active, asMember.OwnerName, asMember.InviteToken));
        Assert.Equal(new FamilyMemberDto(null, "Sam", IdentityApp.Now.UtcDateTime), Assert.Single(asMember.Members));
        Assert.Equal(new FamilyMemberDto(memberId, "Sam", IdentityApp.Now.UtcDateTime), Assert.Single(asOwner.Members));
        Assert.Equal((Plans.Family, Plans.Free), (plan.Plan, plan.Purchased));
        Assert.Equal(Plans.Family, Assert.Single(app.Bus.Of<UserPlanChangedIntegrationEvent>(), e => e.UserId == memberId).Plan);
        Assert.Equal(Plans.FamilyMembers - 1, (await IdentityApp.GetAsync<FamilyInviteDto>(member, $"/api/v1/family/invites/{token}")).SeatsLeft);
        Assert.NotEqual(ownerId, memberId);
    }

    [Fact]
    public async Task An_invite_that_doesnt_exist_is_not_found()
    {
        var (_, member) = await MemberAsync("Sam");

        using var read = await member.GetAsync("/api/v1/family/invites/no-such-token", Ct);
        using var join = await member.PostAsJsonAsync("/api/v1/family/join", new JoinFamilyRequest("no-such-token"), Ct);
        using var tooLong = await member.PostAsJsonAsync("/api/v1/family/join", new JoinFamilyRequest(new string('a', 33)), Ct);

        Assert.Equal(HttpStatusCode.NotFound, read.StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, join.StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, tooLong.StatusCode);
    }

    [Fact]
    public async Task Joining_is_refused_for_ones_own_family_and_for_someone_already_in_another()
    {
        var (_, ada) = await OwnerAsync("Ada");
        var (_, omar) = await OwnerAsync("Omar");
        var (_, sam) = await MemberAsync("Sam");
        var adas = await InviteAsync(ada);
        var omars = await InviteAsync(omar);
        using var first = await sam.PostAsJsonAsync("/api/v1/family/join", new JoinFamilyRequest(adas), Ct);

        using var own = await ada.PostAsJsonAsync("/api/v1/family/join", new JoinFamilyRequest(adas), Ct);
        using var second = await sam.PostAsJsonAsync("/api/v1/family/join", new JoinFamilyRequest(omars), Ct);
        // Ada has a member, so she runs a family and can't be in Omar's.
        using var ownerJoining = await ada.PostAsJsonAsync("/api/v1/family/join", new JoinFamilyRequest(omars), Ct);

        Assert.Equal(HttpStatusCode.Conflict, own.StatusCode);
        Assert.Contains("your own family", await own.Content.ReadAsStringAsync(Ct), StringComparison.Ordinal);
        Assert.Equal(HttpStatusCode.Conflict, second.StatusCode);
        Assert.Contains("already in another family", await second.Content.ReadAsStringAsync(Ct), StringComparison.Ordinal);
        Assert.Equal(HttpStatusCode.Conflict, ownerJoining.StatusCode);
        Assert.Contains("family of your own", await ownerJoining.Content.ReadAsStringAsync(Ct), StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_family_takes_five_members_and_refuses_the_sixth()
    {
        var (_, owner) = await OwnerAsync("Ada");
        var token = await InviteAsync(owner);
        for (var n = 1; n <= Plans.FamilyMembers; n++)
        {
            var (_, member) = await MemberAsync($"Member {n}");
            using var joined = await member.PostAsJsonAsync("/api/v1/family/join", new JoinFamilyRequest(token), Ct);
            Assert.Equal(HttpStatusCode.OK, joined.StatusCode);
        }
        var (lateId, late) = await MemberAsync("Late");

        using var refused = await late.PostAsJsonAsync("/api/v1/family/join", new JoinFamilyRequest(token), Ct);

        Assert.Equal(HttpStatusCode.Conflict, refused.StatusCode);
        Assert.Contains("This family is full", await refused.Content.ReadAsStringAsync(Ct), StringComparison.Ordinal);
        Assert.Equal(0, (await IdentityApp.GetAsync<FamilyInviteDto>(late, $"/api/v1/family/invites/{token}")).SeatsLeft);
        Assert.DoesNotContain(app.Bus.Of<UserPlanChangedIntegrationEvent>(), e => e.UserId == lateId);
    }

    [Fact]
    public async Task An_invite_from_someone_no_longer_on_the_family_plan_is_shown_as_lapsed_and_cant_be_joined()
    {
        var (ownerId, owner) = await OwnerAsync("Ada");
        var (_, member) = await MemberAsync("Sam");
        var token = await InviteAsync(owner);
        using var downgraded = await Admin().PutAsJsonAsync($"/api/v1/admin/plans/users/{ownerId}", new SetPlanRequest(Plans.Free), Ct);

        var invite = await IdentityApp.GetAsync<FamilyInviteDto>(member, $"/api/v1/family/invites/{token}");
        using var join = await member.PostAsJsonAsync("/api/v1/family/join", new JoinFamilyRequest(token), Ct);

        Assert.False(invite.Active);
        Assert.Equal(HttpStatusCode.Conflict, join.StatusCode);
        Assert.Contains("isn't on the Family plan any more", await join.Content.ReadAsStringAsync(Ct), StringComparison.Ordinal);
    }

    [Fact]
    public async Task When_the_owner_stops_paying_the_members_go_back_to_free_and_come_back_when_it_resumes()
    {
        var (ownerId, owner) = await OwnerAsync("Ada");
        var (memberId, member) = await MemberAsync("Sam");
        using var joined = await member.PostAsJsonAsync("/api/v1/family/join", new JoinFamilyRequest(await InviteAsync(owner)), Ct);
        var admin = Admin();

        using var stopped = await admin.PutAsJsonAsync($"/api/v1/admin/plans/users/{ownerId}", new SetPlanRequest(Plans.Free), Ct);
        var lapsed = await IdentityApp.GetAsync<PlanDto>(member, "/api/v1/me/plan");
        using var resumed = await admin.PutAsJsonAsync($"/api/v1/admin/plans/users/{ownerId}", new SetPlanRequest(Plans.Family), Ct);
        var back = await IdentityApp.GetAsync<PlanDto>(member, "/api/v1/me/plan");

        Assert.Equal((Plans.Free, Plans.Family), (lapsed.Plan, back.Plan));
        Assert.Equal([Plans.Family, Plans.Free, Plans.Family], app.Bus.Of<UserPlanChangedIntegrationEvent>().Where(e => e.UserId == memberId).Select(e => e.Plan));
    }

    [Fact]
    public async Task The_owner_can_remove_a_member_who_then_loses_the_plan_and_no_one_else_can()
    {
        var (_, owner) = await OwnerAsync("Ada");
        var (_, stranger) = await OwnerAsync("Omar");
        var (memberId, member) = await MemberAsync("Sam");
        using var joined = await member.PostAsJsonAsync("/api/v1/family/join", new JoinFamilyRequest(await InviteAsync(owner)), Ct);

        using var byStranger = await stranger.DeleteAsync($"/api/v1/me/family/members/{memberId}", Ct);
        var stillIn = await IdentityApp.GetAsync<PlanDto>(member, "/api/v1/me/plan");
        using var byOwner = await owner.DeleteAsync($"/api/v1/me/family/members/{memberId}", Ct);
        using var again = await owner.DeleteAsync($"/api/v1/me/family/members/{memberId}", Ct);

        Assert.Equal(HttpStatusCode.NotFound, byStranger.StatusCode);
        Assert.Equal(Plans.Family, stillIn.Plan);
        Assert.Equal(HttpStatusCode.NoContent, byOwner.StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, again.StatusCode);
        Assert.Equal(Plans.Free, (await IdentityApp.GetAsync<PlanDto>(member, "/api/v1/me/plan")).Plan);
        Assert.Equal("none", (await IdentityApp.GetAsync<FamilyDto>(member, "/api/v1/me/family")).Role);
        Assert.Empty((await IdentityApp.GetAsync<FamilyDto>(owner, "/api/v1/me/family")).Members);
    }

    [Fact]
    public async Task Removing_a_member_changes_the_invite_link_so_the_one_they_joined_by_doesnt_let_them_back_in()
    {
        var (_, owner) = await OwnerAsync("Ada");
        var (memberId, member) = await MemberAsync("Sam");
        var (_, friend) = await MemberAsync("Kit");
        var old = await InviteAsync(owner);
        using var joined = await member.PostAsJsonAsync("/api/v1/family/join", new JoinFamilyRequest(old), Ct);

        using var removed = await owner.DeleteAsync($"/api/v1/me/family/members/{memberId}", Ct);
        using var read = await member.GetAsync($"/api/v1/family/invites/{old}", Ct);
        using var back = await member.PostAsJsonAsync("/api/v1/family/join", new JoinFamilyRequest(old), Ct);
        // The owner's page reads the family again after removing someone, and shows the new link.
        var family = await IdentityApp.GetAsync<FamilyDto>(owner, "/api/v1/me/family");
        var next = await InviteAsync(owner);
        using var invited = await friend.PostAsJsonAsync("/api/v1/family/join", new JoinFamilyRequest(next), Ct);

        Assert.Equal(HttpStatusCode.OK, joined.StatusCode);
        Assert.Equal(HttpStatusCode.NoContent, removed.StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, read.StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, back.StatusCode);
        Assert.Equal(Plans.Free, (await IdentityApp.GetAsync<PlanDto>(member, "/api/v1/me/plan")).Plan);
        Assert.NotNull(family.InviteToken);
        Assert.NotEqual(old, family.InviteToken);
        Assert.Equal(family.InviteToken, next);
        Assert.Empty(family.Members);
        Assert.Equal(HttpStatusCode.OK, invited.StatusCode);
        Assert.Equal("Kit", Assert.Single((await IdentityApp.GetAsync<FamilyDto>(owner, "/api/v1/me/family")).Members).DisplayName);
    }

    [Fact]
    public async Task Removing_a_member_while_invites_are_off_leaves_them_off()
    {
        var (_, owner) = await OwnerAsync("Ada");
        var (memberId, member) = await MemberAsync("Sam");
        using var joined = await member.PostAsJsonAsync("/api/v1/family/join", new JoinFamilyRequest(await InviteAsync(owner)), Ct);
        using var off = await owner.DeleteAsync("/api/v1/me/family/invite", Ct);

        using var removed = await owner.DeleteAsync($"/api/v1/me/family/members/{memberId}", Ct);

        Assert.Equal(HttpStatusCode.NoContent, removed.StatusCode);
        Assert.Null((await IdentityApp.GetAsync<FamilyDto>(owner, "/api/v1/me/family")).InviteToken);
    }

    [Fact]
    public async Task A_member_can_leave_and_is_then_free_to_join_another_family()
    {
        var (_, ada) = await OwnerAsync("Ada");
        var (_, omar) = await OwnerAsync("Omar");
        var (memberId, member) = await MemberAsync("Sam");
        using var joined = await member.PostAsJsonAsync("/api/v1/family/join", new JoinFamilyRequest(await InviteAsync(ada)), Ct);

        using var left = await member.DeleteAsync("/api/v1/me/family/membership", Ct);
        using var again = await member.DeleteAsync("/api/v1/me/family/membership", Ct);
        var between = await IdentityApp.GetAsync<PlanDto>(member, "/api/v1/me/plan");
        using var rejoined = await member.PostAsJsonAsync("/api/v1/family/join", new JoinFamilyRequest(await InviteAsync(omar)), Ct);

        Assert.Equal(HttpStatusCode.NoContent, left.StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, again.StatusCode);
        Assert.Equal(Plans.Free, between.Plan);
        Assert.Equal("Omar", (await rejoined.Content.ReadFromJsonAsync<FamilyDto>(Ct))!.OwnerName);
        Assert.Equal([Plans.Family, Plans.Free, Plans.Family], app.Bus.Of<UserPlanChangedIntegrationEvent>().Where(e => e.UserId == memberId).Select(e => e.Plan));
    }

    [Fact]
    public async Task Taking_the_invite_link_away_stops_it_working_and_the_next_one_is_different()
    {
        var (_, owner) = await OwnerAsync("Ada");
        var (_, member) = await MemberAsync("Sam");
        var token = await InviteAsync(owner);

        using var removed = await owner.DeleteAsync("/api/v1/me/family/invite", Ct);
        using var join = await member.PostAsJsonAsync("/api/v1/family/join", new JoinFamilyRequest(token), Ct);
        var next = await InviteAsync(owner);

        Assert.Equal(HttpStatusCode.NoContent, removed.StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, join.StatusCode);
        Assert.NotEqual(token, next);
    }

    [Fact]
    public async Task Someone_in_another_family_cant_invite_to_their_own_until_they_leave()
    {
        var (_, ada) = await OwnerAsync("Ada");
        var (omarId, omar) = await MemberAsync("Omar");
        using var joined = await omar.PostAsJsonAsync("/api/v1/family/join", new JoinFamilyRequest(await InviteAsync(ada)), Ct);
        using var bought = await Admin().PutAsJsonAsync($"/api/v1/admin/plans/users/{omarId}", new SetPlanRequest(Plans.Family), Ct);

        using var invite = await omar.PostAsync("/api/v1/me/family/invite", null, Ct);

        Assert.Equal(HttpStatusCode.Conflict, invite.StatusCode);
        Assert.Contains("someone else's family", await invite.Content.ReadAsStringAsync(Ct), StringComparison.Ordinal);
    }

    [Fact]
    public async Task Deleting_the_owners_account_ends_the_family_and_its_members_plan()
    {
        var (ownerId, owner) = await OwnerAsync("Ada");
        var (memberId, member) = await MemberAsync("Sam");
        var token = await InviteAsync(owner);
        using var joined = await member.PostAsJsonAsync("/api/v1/family/join", new JoinFamilyRequest(token), Ct);

        using var deleted = await owner.DeleteAsync("/api/v1/account", Ct);

        Assert.Equal(HttpStatusCode.NoContent, deleted.StatusCode);
        Assert.Equal(Plans.Free, (await IdentityApp.GetAsync<PlanDto>(member, "/api/v1/me/plan")).Plan);
        Assert.Equal("none", (await IdentityApp.GetAsync<FamilyDto>(member, "/api/v1/me/family")).Role);
        using var invite = await member.GetAsync($"/api/v1/family/invites/{token}", Ct);
        Assert.Equal(HttpStatusCode.NotFound, invite.StatusCode);
        await using var db = app.Context();
        Assert.False(await db.Families.AnyAsync(f => f.OwnerUserId == ownerId, Ct));
        Assert.False(await db.FamilyMembers.AnyAsync(m => m.OwnerUserId == ownerId || m.UserId == memberId, Ct));
    }

    /// <summary>
    /// A member with a profile, and a client that is them.
    /// </summary>
    private async Task<(string Id, HttpClient Client)> MemberAsync(string name, string? email = null)
    {
        var id = $"{name.ToLowerInvariant().Replace(' ', '-')}-{Guid.NewGuid():N}";
        var client = app.ClientFor(id, name, email);
        clients.Add(client);
        await IdentityApp.GetAsync<ProfileDto>(client, "/api/v1/profile");
        return (id, client);
    }

    /// <summary>
    /// A member an admin has put on the Family plan.
    /// </summary>
    private async Task<(string Id, HttpClient Client)> OwnerAsync(string name)
    {
        var (id, client) = await MemberAsync(name);
        using var set = await Admin().PutAsJsonAsync($"/api/v1/admin/plans/users/{id}", new SetPlanRequest(Plans.Family), Ct);
        Assert.Equal(HttpStatusCode.OK, set.StatusCode);
        return (id, client);
    }

    private HttpClient Admin()
    {
        var admin = app.Admin();
        clients.Add(admin);
        return admin;
    }

    private static async Task<string> InviteAsync(HttpClient owner)
    {
        using var response = await owner.PostAsync("/api/v1/me/family/invite", null, Ct);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        return (await response.Content.ReadFromJsonAsync<FamilyInviteLinkDto>(Ct))!.Token;
    }

    private sealed class FamilyComparer : IEqualityComparer<FamilyDto>
    {
        public static readonly FamilyComparer Instance = new();

        public bool Equals(FamilyDto? x, FamilyDto? y) =>
            x is not null && y is not null && (x.Role, x.Active, x.OwnerName, x.Seats, x.InviteToken) == (y.Role, y.Active, y.OwnerName, y.Seats, y.InviteToken)
            && x.Members.SequenceEqual(y.Members);

        public int GetHashCode(FamilyDto obj) => obj.Role.GetHashCode(StringComparison.Ordinal);
    }
}
