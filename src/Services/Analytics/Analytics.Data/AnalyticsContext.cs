using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.ChangeTracking;
using TvTracker.Persistence;

namespace Analytics.Data;

public class AnalyticsContext(DbContextOptions<AnalyticsContext> options) : DbContext(options), IIntegrationEventLogDbContext, IUserPlanCopies
{
    public DbSet<ShowCopy> Shows => Set<ShowCopy>();
    public DbSet<EpisodeCopy> Episodes => Set<EpisodeCopy>();
    public DbSet<AnnouncedSeason> AnnouncedSeasons => Set<AnnouncedSeason>();
    public DbSet<CastCopy> Cast => Set<CastCopy>();
    public DbSet<CreativeCopy> Creatives => Set<CreativeCopy>();
    public DbSet<PersonCareerCopy> Careers => Set<PersonCareerCopy>();
    public DbSet<PersonCastCreditCopy> CastCredits => Set<PersonCastCreditCopy>();
    public DbSet<UserShowRating> ShowRatings => Set<UserShowRating>();
    public DbSet<UserEpisodeRating> EpisodeRatings => Set<UserEpisodeRating>();
    public DbSet<UserEpisodeWatch> Watches => Set<UserEpisodeWatch>();
    public DbSet<UserFollow> Follows => Set<UserFollow>();
    public DbSet<UserPlanCopy> Plans => Set<UserPlanCopy>();
    public DbSet<UserService> UserServices => Set<UserService>();
    public DbSet<SeasonCall> SeasonCalls => Set<SeasonCall>();
    public DbSet<TasteMatchRow> TasteMatches => Set<TasteMatchRow>();

    public DbSet<ShowNanogenres> Nanogenres => Set<ShowNanogenres>();
    public DbSet<ShowDnaRow> Dna => Set<ShowDnaRow>();
    public DbSet<RecommendationDismissal> Dismissals => Set<RecommendationDismissal>();
    public DbSet<UserRecommendation> UserRecommendations => Set<UserRecommendation>();
    public DbSet<RecommendationsDue> RecommendationsDue => Set<RecommendationsDue>();

    public DbSet<ShowInsightsRow> ShowInsights => Set<ShowInsightsRow>();
    public DbSet<PremiereRow> Premieres => Set<PremiereRow>();
    public DbSet<TopEpisodeRow> TopEpisodes => Set<TopEpisodeRow>();
    public DbSet<DiscoveryRow> Discovery => Set<DiscoveryRow>();
    public DbSet<PersonInsightsRow> PersonInsights => Set<PersonInsightsRow>();
    public DbSet<CreatorFingerprintRow> CreatorFingerprints => Set<CreatorFingerprintRow>();
    public DbSet<NetworkReportRow> NetworkReports => Set<NetworkReportRow>();

    public DbSet<IntegrationEventLogEntry> IntegrationEventLogs => Set<IntegrationEventLogEntry>();
    public DbSet<ProcessedIntegrationEvent> ProcessedIntegrationEvents => Set<ProcessedIntegrationEvent>();

    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        modelBuilder.Entity<ShowCopy>(entity =>
        {
            entity.ToTable("shows");
            entity.HasKey(s => s.ShowId);
            entity.Property(s => s.Title).HasMaxLength(256);
            entity.Property(s => s.Network).HasMaxLength(128);
        });

        modelBuilder.Entity<EpisodeCopy>(entity =>
        {
            entity.ToTable("episodes");
            entity.HasKey(e => e.EpisodeId);
            entity.HasIndex(e => e.ShowId);
            // The time machine's weeks are ranges of air time.
            entity.HasIndex(e => e.AirsAtUtc);
            entity.Property(e => e.Title).HasMaxLength(256);
        });

        modelBuilder.Entity<AnnouncedSeason>(entity =>
        {
            entity.ToTable("announced_seasons");
            entity.HasKey(s => new { s.ShowId, s.SeasonNumber });
        });

        modelBuilder.Entity<CreativeCopy>(entity =>
        {
            entity.ToTable("creatives");
            entity.HasKey(c => new { c.ShowId, c.PersonId });
            entity.Property(c => c.Name).HasMaxLength(256);
        });

        modelBuilder.Entity<PersonCastCreditCopy>(entity =>
        {
            entity.ToTable("person_cast_credits");
            entity.HasKey(c => new { c.PersonId, c.ShowExternalId });
            entity.Property(c => c.ShowExternalId).HasMaxLength(64);
            entity.Property(c => c.Title).HasMaxLength(256);
            entity.Property(c => c.Character).HasMaxLength(512);
        });

        modelBuilder.Entity<PersonCareerCopy>(entity =>
        {
            entity.ToTable("careers");
            entity.HasKey(c => c.PersonId);
            entity.Property(c => c.Name).HasMaxLength(256);
        });

        modelBuilder.Entity<CastCopy>(entity =>
        {
            entity.ToTable("cast_credits");
            entity.HasKey(c => new { c.ShowId, c.PersonName });
            // Known faces looks a viewer's actors up by id; nothing filters by name (the worker loads the table whole).
            entity.HasIndex(c => c.PersonId).HasFilter("\"PersonId\" IS NOT NULL");
            entity.Property(c => c.PersonName).HasMaxLength(256);
            entity.Property(c => c.Character).HasMaxLength(256);
        });

        modelBuilder.Entity<UserShowRating>(entity =>
        {
            entity.ToTable("user_show_ratings");
            entity.HasKey(r => new { r.UserId, r.ShowId });
            entity.HasIndex(r => r.ShowId);
            entity.Property(r => r.UserId).HasMaxLength(64);
        });

        modelBuilder.Entity<UserEpisodeRating>(entity =>
        {
            entity.ToTable("user_episode_ratings");
            entity.HasKey(r => new { r.UserId, r.EpisodeId });
            entity.HasIndex(r => r.ShowId);
            entity.Property(r => r.UserId).HasMaxLength(64);
        });

        modelBuilder.Entity<UserEpisodeWatch>(entity =>
        {
            entity.ToTable("user_episode_watches");
            entity.HasKey(w => new { w.UserId, w.EpisodeId });
            entity.HasIndex(w => w.ShowId);
            entity.Property(w => w.UserId).HasMaxLength(64);
        });

        modelBuilder.Entity<UserFollow>(entity =>
        {
            entity.ToTable("user_follows");
            entity.HasKey(f => new { f.UserId, f.ShowId });
            entity.HasIndex(f => f.ShowId);
            entity.Property(f => f.UserId).HasMaxLength(64);
        });

        modelBuilder.Entity<ShowInsightsRow>(entity =>
        {
            entity.ToTable("show_insights");
            entity.HasKey(i => i.ShowId);
            entity.Property(i => i.Document).HasColumnType("jsonb");
        });

        modelBuilder.Entity<PremiereRow>(entity =>
        {
            entity.ToTable("premieres");
            entity.HasKey(p => new { p.ShowId, p.SeasonNumber });
            entity.HasIndex(p => p.PremieresAtUtc);
            entity.Property(p => p.ShowTitle).HasMaxLength(256);
        });

        modelBuilder.Entity<TopEpisodeRow>(entity =>
        {
            entity.ToTable("top_episodes");
            entity.HasKey(t => new { t.Genre, t.Rank });
            entity.Property(t => t.Genre).HasMaxLength(64);
            entity.Property(t => t.ShowTitle).HasMaxLength(256);
            entity.Property(t => t.Title).HasMaxLength(256);
        });

        modelBuilder.Entity<DiscoveryRow>(entity =>
        {
            entity.ToTable("discovery");
            entity.HasKey(d => new { d.List, d.Genre, d.Rank });
            entity.Property(d => d.List).HasMaxLength(32);
            entity.Property(d => d.Genre).HasMaxLength(64);
            entity.Property(d => d.ShowTitle).HasMaxLength(256);
            entity.Property(d => d.EpisodeTitle).HasMaxLength(256);
        });

        modelBuilder.Entity<CreatorFingerprintRow>(entity =>
        {
            entity.ToTable("creator_fingerprints");
            entity.HasKey(p => p.PersonId);
            entity.Property(p => p.Document).HasColumnType("jsonb");
        });

        modelBuilder.AddUserPlanCopies();

        modelBuilder.Entity<UserService>(entity =>
        {
            entity.ToTable("user_services");
            entity.HasKey(s => new { s.UserId, s.ServiceKey });
            entity.Property(s => s.UserId).HasMaxLength(64);
            entity.Property(s => s.ServiceKey).HasMaxLength(32);
        });

        modelBuilder.Entity<SeasonCall>(entity =>
        {
            entity.ToTable("season_calls");
            entity.HasKey(c => new { c.UserId, c.ShowId, c.SeasonNumber });
            entity.Property(c => c.UserId).HasMaxLength(64);
            // The crowd's call per season, and the scorer's unscored calls.
            entity.HasIndex(c => new { c.ShowId, c.SeasonNumber });
            entity.HasIndex(c => c.ScoredAtUtc).HasFilter("\"ScoredAtUtc\" IS NULL");
        });

        modelBuilder.Entity<TasteMatchRow>(entity =>
        {
            entity.ToTable("taste_matches");
            entity.HasKey(m => m.Token);
            entity.Property(m => m.Token).HasMaxLength(32);
            entity.Property(m => m.InviterUserId).HasMaxLength(64);
            entity.Property(m => m.FriendUserId).HasMaxLength(64);
            entity.Property(m => m.InviterDisplayName).HasMaxLength(64);
            entity.Property(m => m.FriendDisplayName).HasMaxLength(64);
            entity.Property(m => m.GuestKey).HasMaxLength(32);
            entity.Property(m => m.Result).HasColumnType("jsonb");
            entity.Property(m => m.Version).IsRowVersion();
            // A member's matches, on either side; and the sweep of expired ones.
            entity.HasIndex(m => m.InviterUserId);
            entity.HasIndex(m => m.FriendUserId).HasFilter("\"FriendUserId\" IS NOT NULL");
            entity.HasIndex(m => m.ExpiresAtUtc);
        });

        modelBuilder.Entity<NetworkReportRow>(entity =>
        {
            entity.ToTable("network_reports");
            entity.HasKey(n => n.Network);
            entity.Property(n => n.Network).HasMaxLength(128);
            entity.Property(n => n.Document).HasColumnType("jsonb");
        });

        modelBuilder.Entity<PersonInsightsRow>(entity =>
        {
            entity.ToTable("person_insights");
            entity.HasKey(p => p.PersonId);
            entity.Property(p => p.Document).HasColumnType("jsonb");
        });

        modelBuilder.Entity<ShowNanogenres>(entity =>
        {
            entity.ToTable("show_nanogenres");
            entity.HasKey(n => n.ShowId);
            entity.Property(n => n.ShowId).ValueGeneratedNever();
        });

        modelBuilder.Entity<ShowDnaRow>(entity =>
        {
            entity.ToTable("show_dna");
            entity.HasKey(d => d.ShowId);
            entity.Property(d => d.ShowId).ValueGeneratedNever();
            // Read back with its keys in order: Postgres keeps jsonb keys in an order of its own, and the insights run
            // compares what it worked out with what is stored to see whether any show's DNA changed.
            entity.Property(d => d.Traits)
                .HasColumnType("jsonb")
                .HasConversion(
                    traits => JsonSerializer.Serialize(traits, (JsonSerializerOptions?)null),
                    json => (JsonSerializer.Deserialize<Dictionary<string, double>>(json, (JsonSerializerOptions?)null) ?? new())
                        .OrderBy(t => t.Key, StringComparer.Ordinal).ToDictionary(t => t.Key, t => t.Value),
                    new ValueComparer<Dictionary<string, double>>(
                        (a, b) => a!.Count == b!.Count && a.All(t => b.ContainsKey(t.Key) && b[t.Key] == t.Value),
                        traits => traits.Aggregate(0, (hash, t) => HashCode.Combine(hash, t.Key, t.Value)),
                        traits => new Dictionary<string, double>(traits)));
        });

        modelBuilder.Entity<RecommendationDismissal>(entity =>
        {
            entity.ToTable("recommendation_dismissals");
            entity.HasKey(d => new { d.UserId, d.ShowId });
            entity.Property(d => d.UserId).HasMaxLength(64);
        });

        modelBuilder.Entity<UserRecommendation>(entity =>
        {
            entity.ToTable("user_recommendations");
            entity.HasKey(r => new { r.UserId, r.ShowId });
            entity.HasIndex(r => new { r.UserId, r.Rank });
            entity.Property(r => r.UserId).HasMaxLength(64);
            entity.Property(r => r.Reason).HasMaxLength(256);
        });

        modelBuilder.Entity<RecommendationsDue>(entity =>
        {
            entity.ToTable("recommendations_due");
            entity.HasKey(d => d.UserId);
            entity.Property(d => d.UserId).HasMaxLength(64);
        });

        modelBuilder.UseIntegrationEventLogs().UseRemovals();
    }
}
