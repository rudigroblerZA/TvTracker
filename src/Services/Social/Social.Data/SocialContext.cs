using Microsoft.EntityFrameworkCore;
using TvTracker.Persistence;

namespace Social.Data;

public class SocialContext(DbContextOptions<SocialContext> options) : DbContext(options), IIntegrationEventLogDbContext, IUserPlanCopies
{
    public DbSet<Profile> Profiles => Set<Profile>();
    public DbSet<UserFollow> Follows => Set<UserFollow>();
    public DbSet<Activity> Activities => Set<Activity>();
    public DbSet<ShowCopy> Shows => Set<ShowCopy>();
    public DbSet<EpisodeCopy> Episodes => Set<EpisodeCopy>();
    public DbSet<UserBlock> Blocks => Set<UserBlock>();
    public DbSet<UserShow> UserShows => Set<UserShow>();
    public DbSet<UserWatch> Watches => Set<UserWatch>();
    public DbSet<SharedList> SharedLists => Set<SharedList>();

    public DbSet<WatchGroup> Groups => Set<WatchGroup>();
    public DbSet<WatchGroupMember> GroupMembers => Set<WatchGroupMember>();
    public DbSet<GroupInvite> GroupInvites => Set<GroupInvite>();
    public DbSet<PickRound> PickRounds => Set<PickRound>();
    public DbSet<PickSuggestion> PickSuggestions => Set<PickSuggestion>();
    public DbSet<PickVote> PickVotes => Set<PickVote>();
    public DbSet<PickPass> PickPasses => Set<PickPass>();

    public DbSet<PredictionLeague> PredictionLeagues => Set<PredictionLeague>();
    public DbSet<PredictionQuestion> PredictionQuestions => Set<PredictionQuestion>();
    public DbSet<PredictionPlayer> PredictionPlayers => Set<PredictionPlayer>();
    public DbSet<Prediction> Predictions => Set<Prediction>();
    public DbSet<AnswerVote> AnswerVotes => Set<AnswerVote>();

    public DbSet<UserPlanCopy> Plans => Set<UserPlanCopy>();

    // Alerts: Notifications was a service of its own (Notifications.cs).
    public DbSet<NotificationPreferences> NotificationPreferences => Set<NotificationPreferences>();
    public DbSet<ShowPreference> ShowPreferences => Set<ShowPreference>();
    public DbSet<Device> Devices => Set<Device>();
    public DbSet<InboxItem> Inbox => Set<InboxItem>();
    public DbSet<Delivery> Deliveries => Set<Delivery>();
    public DbSet<PendingAlert> PendingAlerts => Set<PendingAlert>();
    public DbSet<HubRemoval> HubRemovals => Set<HubRemoval>();

    public DbSet<MovedDatabase> MovedDatabases => Set<MovedDatabase>();

    public DbSet<IntegrationEventLogEntry> IntegrationEventLogs => Set<IntegrationEventLogEntry>();
    public DbSet<ProcessedIntegrationEvent> ProcessedIntegrationEvents => Set<ProcessedIntegrationEvent>();

    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        modelBuilder.AddUserPlanCopies();

        modelBuilder.Entity<Profile>(entity =>
        {
            entity.ToTable("profiles");
            entity.HasKey(p => p.UserId);
            entity.Property(p => p.UserId).HasMaxLength(64);
            entity.Property(p => p.DisplayName).HasMaxLength(128);
            entity.Property(p => p.Avatar).HasMaxLength(1024);
            entity.HasIndex(p => p.DisplayName);
        });

        modelBuilder.Entity<UserFollow>(entity =>
        {
            entity.ToTable("follows");
            entity.HasKey(f => new { f.FollowerId, f.FolloweeId });
            entity.HasIndex(f => f.FolloweeId);
            entity.Property(f => f.FollowerId).HasMaxLength(64);
            entity.Property(f => f.FolloweeId).HasMaxLength(64);
            entity.Property(f => f.Approved).HasDefaultValue(true);
        });

        modelBuilder.Entity<UserBlock>(entity =>
        {
            entity.ToTable("blocks");
            entity.HasKey(b => new { b.BlockerId, b.BlockedId });
            entity.HasIndex(b => b.BlockedId);
            entity.Property(b => b.BlockerId).HasMaxLength(64);
            entity.Property(b => b.BlockedId).HasMaxLength(64);
        });

        modelBuilder.Entity<UserShow>(entity =>
        {
            entity.ToTable("user_shows");
            entity.HasKey(s => new { s.UserId, s.ShowId });
            entity.HasIndex(s => s.ShowId);
            // Who follows a show, for the alerts' fan-out: answered from the index alone.
            entity.HasIndex(s => new { s.ShowId, s.UserId }).HasFilter("\"Followed\"");
            entity.Property(s => s.UserId).HasMaxLength(64);
        });

        modelBuilder.Entity<UserWatch>(entity =>
        {
            entity.ToTable("user_watches");
            entity.HasKey(w => new { w.UserId, w.EpisodeId });
            entity.HasIndex(w => new { w.ShowId, w.UserId });
            entity.Property(w => w.UserId).HasMaxLength(64);
        });

        modelBuilder.Entity<SharedList>(entity =>
        {
            entity.ToTable("shared_lists");
            entity.HasKey(l => l.ListId);
            entity.Property(l => l.ListId).ValueGeneratedNever();
            entity.HasIndex(l => l.UserId);
            entity.Property(l => l.UserId).HasMaxLength(64);
            entity.Property(l => l.Name).HasMaxLength(100);
            entity.Property(l => l.Description).HasMaxLength(1000);
        });

        modelBuilder.Entity<Activity>(entity =>
        {
            entity.ToTable("activities");
            entity.HasKey(a => a.Id);
            entity.Property(a => a.Id).ValueGeneratedNever();
            entity.Property(a => a.UserId).HasMaxLength(64);
            entity.Property(a => a.Kind).HasMaxLength(16);
            entity.HasIndex(a => new { a.UserId, a.OccurredAtUtc });
        });

        modelBuilder.Entity<ShowCopy>(entity =>
        {
            entity.ToTable("shows");
            entity.HasKey(s => s.ShowId);
            entity.Property(s => s.ShowId).ValueGeneratedNever();
            entity.Property(s => s.Title).HasMaxLength(256);
        });

        modelBuilder.Entity<EpisodeCopy>(entity =>
        {
            entity.ToTable("episodes");
            entity.HasKey(e => e.EpisodeId);
            entity.Property(e => e.EpisodeId).ValueGeneratedNever();
            entity.HasIndex(e => e.ShowId);
        });

        modelBuilder.Entity<WatchGroup>(entity =>
        {
            entity.ToTable("groups");
            entity.HasKey(g => g.Id);
            entity.Property(g => g.Id).ValueGeneratedNever();
            entity.Property(g => g.Name).HasMaxLength(60);
        });

        modelBuilder.Entity<WatchGroupMember>(entity =>
        {
            entity.ToTable("group_members");
            entity.HasKey(m => new { m.GroupId, m.UserId });
            entity.HasIndex(m => m.UserId);
            entity.Property(m => m.UserId).HasMaxLength(64);
        });

        modelBuilder.Entity<GroupInvite>(entity =>
        {
            entity.ToTable("group_invites");
            entity.HasKey(i => i.Code);
            entity.Property(i => i.Code).HasMaxLength(32);
            entity.Property(i => i.FromUserId).HasMaxLength(64);
            // Two people taking the last use at once: one save finds the count changed.
            entity.Property(i => i.UsesLeft).IsConcurrencyToken();
            entity.HasIndex(i => i.FromUserId);
        });

        modelBuilder.Entity<PickRound>(entity =>
        {
            entity.ToTable("pick_rounds");
            entity.HasKey(r => r.Id);
            entity.Property(r => r.Id).ValueGeneratedNever();
            entity.Property(r => r.OpenedByUserId).HasMaxLength(64);
            // Two people closing at once: one save finds it closed.
            entity.Property(r => r.ClosedAtUtc).IsConcurrencyToken();
            // A group's rounds, newest first: its page, and the shows it picked before.
            entity.HasIndex(r => new { r.GroupId, r.OpenedAtUtc });
            // One open round a group: two members opening at once leave one. Named, so it is an index of its own
            // beside the one above.
            entity.HasIndex(r => r.GroupId, "IX_pick_rounds_open").IsUnique().HasFilter("\"ClosedAtUtc\" IS NULL");
        });

        modelBuilder.Entity<PickSuggestion>(entity =>
        {
            entity.ToTable("pick_suggestions");
            entity.HasKey(s => new { s.RoundId, s.ShowId });
            entity.Property(s => s.SuggestedByUserId).HasMaxLength(64);
        });

        modelBuilder.Entity<PickVote>(entity =>
        {
            entity.ToTable("pick_votes");
            entity.HasKey(v => new { v.RoundId, v.ShowId, v.UserId });
            entity.Property(v => v.UserId).HasMaxLength(64);
            entity.HasIndex(v => v.UserId);
        });

        modelBuilder.Entity<PickPass>(entity =>
        {
            entity.ToTable("pick_passes");
            entity.HasKey(p => new { p.RoundId, p.UserId });
            entity.Property(p => p.UserId).HasMaxLength(64);
            entity.HasIndex(p => p.UserId);
        });

        modelBuilder.Entity<PredictionLeague>(entity =>
        {
            entity.ToTable("prediction_leagues");
            entity.HasKey(l => l.Id);
            entity.Property(l => l.Id).ValueGeneratedNever();
            entity.Property(l => l.OpenedByUserId).HasMaxLength(64);
            // One league an episode a group: two members opening at once leave one.
            entity.HasIndex(l => new { l.GroupId, l.EpisodeId }).IsUnique();
            entity.HasIndex(l => l.OpenedByUserId);
            // What the reminder looks through: leagues nobody has been reminded of yet.
            entity.HasIndex(l => l.EpisodeId).HasFilter("\"LocksSoonToldAtUtc\" IS NULL");
        });

        modelBuilder.Entity<PredictionQuestion>(entity =>
        {
            entity.ToTable("prediction_questions");
            entity.HasKey(q => q.Id);
            entity.Property(q => q.Id).ValueGeneratedNever();
            entity.Property(q => q.Text).HasMaxLength(200);
            entity.Property(q => q.Answer).HasMaxLength(60);
            entity.HasIndex(q => q.LeagueId);
            // What the settler looks for: proposed, not yet final.
            entity.HasIndex(q => q.ProposedAtUtc).HasFilter("\"SettledAtUtc\" IS NULL AND \"ProposedAtUtc\" IS NOT NULL");
        });

        modelBuilder.Entity<PredictionPlayer>(entity =>
        {
            entity.ToTable("prediction_players");
            entity.HasKey(p => new { p.LeagueId, p.UserId });
            entity.Property(p => p.UserId).HasMaxLength(64);
            entity.HasIndex(p => p.UserId);
        });

        modelBuilder.Entity<Prediction>(entity =>
        {
            entity.ToTable("predictions");
            entity.HasKey(p => new { p.QuestionId, p.UserId });
            entity.Property(p => p.UserId).HasMaxLength(64);
            entity.Property(p => p.Value).HasMaxLength(60);
            entity.HasIndex(p => p.LeagueId);
            entity.HasIndex(p => p.UserId);
        });

        modelBuilder.Entity<AnswerVote>(entity =>
        {
            entity.ToTable("prediction_answer_votes");
            entity.HasKey(v => new { v.QuestionId, v.UserId });
            entity.Property(v => v.UserId).HasMaxLength(64);
            entity.Property(v => v.Value).HasMaxLength(60);
            entity.HasIndex(v => v.LeagueId);
            entity.HasIndex(v => v.UserId);
        });

        modelBuilder.Entity<NotificationPreferences>(entity =>
        {
            entity.ToTable("notification_preferences");
            entity.HasKey(p => p.UserId);
            entity.Property(p => p.UserId).HasMaxLength(64);
            entity.Property(p => p.Email).HasMaxLength(256);
            entity.Property(p => p.TimeZone).HasMaxLength(64);
        });

        modelBuilder.Entity<ShowPreference>(entity =>
        {
            entity.ToTable("notification_show_preferences");
            entity.HasKey(p => new { p.UserId, p.ShowId });
            // Who muted a show, which every fan-out asks.
            entity.HasIndex(p => new { p.ShowId, p.UserId }).HasFilter("\"Muted\"");
            entity.Property(p => p.UserId).HasMaxLength(64);
        });

        modelBuilder.Entity<Device>(entity =>
        {
            entity.ToTable("notification_devices");
            entity.HasIndex(d => d.UserId);
            entity.HasIndex(d => d.Token).IsUnique();
            entity.Property(d => d.UserId).HasMaxLength(64);
            entity.Property(d => d.Token).HasMaxLength(1024);
            entity.Property(d => d.P256dh).HasMaxLength(256);
            entity.Property(d => d.Auth).HasMaxLength(256);
        });

        modelBuilder.Entity<InboxItem>(entity =>
        {
            entity.ToTable("notification_inbox");
            entity.HasIndex(i => new { i.UserId, i.CreatedAtUtc });
            // Source first: the fan-out's "already told" check looks up one event's recipients.
            entity.HasIndex(i => new { i.SourceEventId, i.UserId }).IsUnique();
            // For the retention's two rules (InboxRetention).
            entity.HasIndex(i => i.CreatedAtUtc);
            entity.HasIndex(i => i.ReadAtUtc).HasFilter("\"ReadAtUtc\" IS NOT NULL");
            entity.Property(i => i.UserId).HasMaxLength(64);
            entity.Property(i => i.Title).HasMaxLength(256);
            entity.Property(i => i.Body).HasMaxLength(1024);
            entity.Property(i => i.Link).HasMaxLength(256);
        });

        modelBuilder.Entity<Delivery>(entity =>
        {
            entity.ToTable("notification_deliveries");
            entity.HasIndex(d => new { d.Status, d.ScheduledForUtc });
            // For deleting a member's.
            entity.HasIndex(d => d.UserId);
            // For the retention's delete of finished deliveries by age (InboxRetention).
            entity.HasIndex(d => d.ScheduledForUtc).HasFilter($"\"Status\" <> {(int)DeliveryStatus.Pending}");
            entity.HasOne(d => d.InboxItem).WithMany().HasForeignKey(d => d.InboxItemId).OnDelete(DeleteBehavior.Cascade);
            entity.Property(d => d.UserId).HasMaxLength(64);
            entity.Property(d => d.LastError).HasMaxLength(1024);
        });

        modelBuilder.Entity<PendingAlert>(entity =>
        {
            entity.ToTable("notification_pending_alerts");
            entity.HasKey(a => a.EventId);
            entity.HasIndex(a => a.DueAtUtc);
            entity.Property(a => a.EventType).HasMaxLength(128);
        });

        modelBuilder.Entity<HubRemoval>(entity =>
        {
            entity.ToTable("notification_hub_removals");
            entity.HasKey(r => r.DeviceId);
        });

        modelBuilder.UseIntegrationEventLogs().UseRemovals().UseMovedDatabases();
    }
}
