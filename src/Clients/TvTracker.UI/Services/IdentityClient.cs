using TvTracker.UI.Models;

namespace TvTracker.UI.Services;

public sealed class IdentityClient(IHttpClientFactory f, IAccessTokenProvider t, IOfflineStore o, ConnectionState c, ClientInfo i) : ApiClientBase(f, t, o, c, i)
{
    private static readonly System.Text.Json.JsonSerializerOptions Indented = new() { WriteIndented = true };

    public Task<Profile?> GetProfileAsync(CancellationToken ct = default) =>
        GetAsync<Profile>(ApiClients.Identity, "api/v1/profile", ct, cacheForOffline: true);

    public Task<Profile?> UpdateProfileAsync(UpdateProfile update, CancellationToken ct = default) =>
        SendAsync<Profile>(ApiClients.Identity, HttpMethod.Put, "api/v1/profile", update, ct, onSent: ProfileIsNowAsync);

    /// <summary>
    /// Keeps a changed profile as the saved one: its region is how the phone finds the show pages it saved.
    /// </summary>
    private Task ProfileIsNowAsync(Profile? profile) =>
        profile is null ? Task.CompletedTask : ResaveAsync<Profile>(ApiClients.Identity, "api/v1/profile", _ => profile);

    /// <summary>
    /// Makes <paramref name="image"/> (a JPEG, PNG or WebP, already shrunk) the user's picture; returns their profile with it.
    /// </summary>
    public Task<Profile?> UploadAvatarAsync(byte[] image, CancellationToken ct = default) =>
        SendAsync<Profile>(ApiClients.Identity, HttpMethod.Put, "api/v1/me/avatar", new { image }, ct, onSent: ProfileIsNowAsync);

    public Task<Profile?> RemoveAvatarAsync(CancellationToken ct = default) =>
        SendAsync<Profile>(ApiClients.Identity, HttpMethod.Delete, "api/v1/me/avatar", null, ct, onSent: ProfileIsNowAsync);

    public Task DeleteAccountAsync(CancellationToken ct = default) =>
        SendAsync(ApiClients.Identity, HttpMethod.Delete, "api/v1/account", null, ct);

    /// <summary>
    /// The feature flags, for admins; null for anyone else.
    /// </summary>
    public Task<List<FeatureFlagSetting>?> GetFeatureFlagsAsync(CancellationToken ct = default) =>
        GetAsync<List<FeatureFlagSetting>>(ApiClients.Identity, "api/v1/admin/flags", ct);

    /// <summary>
    /// Turns a flag on or off for everyone, or (null) back to what flagd.json says.
    /// </summary>
    public Task<FeatureFlagSetting?> SetFeatureFlagAsync(string key, bool? on, IReadOnlyList<string>? plans = null, CancellationToken ct = default) =>
        SendAsync<FeatureFlagSetting>(ApiClients.Identity, HttpMethod.Put, $"api/v1/admin/flags/{Uri.EscapeDataString(key)}", new { On = on, Plans = plans }, ct);

    /// <summary>
    /// The caller's family; null while the family-plan flag is off.
    /// </summary>
    public Task<FamilyInfo?> GetFamilyAsync(CancellationToken ct = default) =>
        GetAsync<FamilyInfo>(ApiClients.Identity, "api/v1/me/family", ct);

    public Task<FamilyInviteLink?> CreateFamilyInviteAsync(CancellationToken ct = default) =>
        SendAsync<FamilyInviteLink>(ApiClients.Identity, HttpMethod.Post, "api/v1/me/family/invite", null, ct);

    public Task DeleteFamilyInviteAsync(CancellationToken ct = default) =>
        SendAsync(ApiClients.Identity, HttpMethod.Delete, "api/v1/me/family/invite", null, ct);

    public Task RemoveFamilyMemberAsync(string userId, CancellationToken ct = default) =>
        SendAsync(ApiClients.Identity, HttpMethod.Delete, $"api/v1/me/family/members/{Uri.EscapeDataString(userId)}", null, ct);

    public Task LeaveFamilyAsync(CancellationToken ct = default) =>
        SendAsync(ApiClients.Identity, HttpMethod.Delete, "api/v1/me/family/membership", null, ct);

    /// <summary>
    /// Who an invite link is from; null when it's turned off or wrong.
    /// </summary>
    public Task<FamilyInvite?> GetFamilyInviteAsync(string token, CancellationToken ct = default) =>
        GetAsync<FamilyInvite>(ApiClients.Identity, $"api/v1/family/invites/{Uri.EscapeDataString(token)}", ct);

    public Task<FamilyInfo?> JoinFamilyAsync(string token, CancellationToken ct = default) =>
        SendAsync<FamilyInfo>(ApiClients.Identity, HttpMethod.Post, "api/v1/family/join", new { token }, ct);

    /// <summary>
    /// The caller's plan; null while the plans flag is off.
    /// </summary>
    public Task<UserPlan?> GetMyPlanAsync(CancellationToken ct = default) =>
        GetAsync<UserPlan>(ApiClients.Identity, "api/v1/me/plan", ct);

    /// <summary>
    /// Users by name or email, for admins (Plus users with no term); null for anyone else.
    /// </summary>
    public Task<List<PlanUser>?> SearchPlanUsersAsync(string? term, CancellationToken ct = default) =>
        GetAsync<List<PlanUser>>(ApiClients.Identity, $"api/v1/admin/plans/users?q={Uri.EscapeDataString(term ?? "")}", ct);

    /// <summary>
    /// The app's name, accent colour and company details as set in Settings; readable signed out.
    /// </summary>
    public Task<BrandingSettings?> GetBrandingAsync(CancellationToken ct = default) =>
        GetAsync<BrandingSettings>(ApiClients.Identity, "api/v1/branding", ct);

    /// <summary>
    /// Saves them, for admins; null when it didn't happen (not an admin).
    /// </summary>
    public Task<BrandingSettings?> SaveBrandingAsync(BrandingSettings settings, CancellationToken ct = default) =>
        SendAsync<BrandingSettings>(ApiClients.Identity, HttpMethod.Put, "api/v1/admin/branding", settings, ct);

    public Task<PlanUser?> SetPlanAsync(string userId, string plan, CancellationToken ct = default) =>
        SendAsync<PlanUser>(ApiClients.Identity, HttpMethod.Put, $"api/v1/admin/plans/users/{Uri.EscapeDataString(userId)}", new { plan }, ct);

    public async Task<string> ExportAsync(CancellationToken ct = default)
    {
        var json = await GetAsync<System.Text.Json.JsonElement>(ApiClients.Identity, "api/v1/account/export", ct, slow: true);
        return System.Text.Json.JsonSerializer.Serialize(json, Indented);
    }
}
