using Microsoft.EntityFrameworkCore;
using TvTracker.Persistence;

namespace Catalog.Data;

public class CatalogContext(DbContextOptions<CatalogContext> options) : DbContext(options), IIntegrationEventLogDbContext, IUserPlanCopies
{
    public DbSet<Show> Shows => Set<Show>();
    public DbSet<Season> Seasons => Set<Season>();
    public DbSet<Episode> Episodes => Set<Episode>();
    public DbSet<Person> People => Set<Person>();
    public DbSet<CastMember> Cast => Set<CastMember>();
    public DbSet<ShowCreative> Creatives => Set<ShowCreative>();
    public DbSet<PersonCastCredit> CastCredits => Set<PersonCastCredit>();
    public DbSet<Nanogenre> Nanogenres => Set<Nanogenre>();
    public DbSet<CatalogOverride> Overrides => Set<CatalogOverride>();
    public DbSet<WatchProvider> WatchProviders => Set<WatchProvider>();
    public DbSet<JustWatchListing> JustWatchListings => Set<JustWatchListing>();
    public DbSet<ShowEmbedding> ShowEmbeddings => Set<ShowEmbedding>();
    public DbSet<ShowQuoteSource> QuoteSources => Set<ShowQuoteSource>();
    public DbSet<Quote> Quotes => Set<Quote>();
    public DbSet<ShowSetting> Settings => Set<ShowSetting>();
    public DbSet<ShowSettingLookup> SettingLookups => Set<ShowSettingLookup>();
    public DbSet<ShowSupplement> Supplements => Set<ShowSupplement>();
    public DbSet<ShowNamesake> Namesakes => Set<ShowNamesake>();
    public DbSet<ShowNamesakeLookup> NamesakeLookups => Set<ShowNamesakeLookup>();
    public DbSet<PersonMadeShow> MadeShows => Set<PersonMadeShow>();

    public DbSet<AffiliateProgramsCopy> AffiliatePrograms => Set<AffiliateProgramsCopy>();

    public DbSet<Follow> Follows => Set<Follow>();
    public DbSet<WatchedEpisode> WatchedEpisodes => Set<WatchedEpisode>();
    public DbSet<UserList> Lists => Set<UserList>();
    public DbSet<UserListItem> ListItems => Set<UserListItem>();
    public DbSet<UserPlanCopy> Plans => Set<UserPlanCopy>();

    public DbSet<ShowRating> ShowRatings => Set<ShowRating>();
    public DbSet<EpisodeRating> EpisodeRatings => Set<EpisodeRating>();
    public DbSet<Comment> Comments => Set<Comment>();
    public DbSet<Reaction> Reactions => Set<Reaction>();
    public DbSet<CharacterVote> CharacterVotes => Set<CharacterVote>();
    public DbSet<EpisodeDuel> Duels => Set<EpisodeDuel>();
    public DbSet<ContentFlag> Flags => Set<ContentFlag>();
    public DbSet<CommunityInsight> Insights => Set<CommunityInsight>();
    public DbSet<InsightVote> InsightVotes => Set<InsightVote>();
    public DbSet<Correction> Corrections => Set<Correction>();
    public DbSet<ModerationAction> ModerationActions => Set<ModerationAction>();

    public DbSet<MovedDatabase> MovedDatabases => Set<MovedDatabase>();

    public DbSet<IntegrationEventLogEntry> IntegrationEventLogs => Set<IntegrationEventLogEntry>();
    public DbSet<ProcessedIntegrationEvent> ProcessedIntegrationEvents => Set<ProcessedIntegrationEvent>();

    /// <summary>
    /// How alike the term and the closest stretch of a name must be for search to call it near-spelled (trigram word
    /// similarity, 0 to 1). Measured on the catalog: "breakng bad" against "Breaking Bad" scores 0.64, "severence"
    /// against "Severance" 0.54, and the look-alikes to keep out sit at 0.50 ("pokemon" against "Poker Face").
    /// </summary>
    public const double NearSpellingThreshold = 0.52;

    /// <summary>
    /// A name as search compares it: lower case with accents removed (the database's <c>search_text</c> function).
    /// Only for use in queries.
    /// </summary>
    public static string SearchText(string text) => throw new NotSupportedException("Only translated to SQL, in a query.");

    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        // Ids are set by the app (Guid.CreateVersion7) before saving. Without ValueGeneratedNever, EF takes an entity
        // with a set id that it finds in a navigation (a new episode added to show.Episodes on refresh) for an existing
        // row, and the UPDATE it sends affects nothing.
        modelBuilder.Entity<Show>(entity =>
        {
            entity.Property(s => s.Id).ValueGeneratedNever();
            entity.ToTable("shows");
            entity.HasIndex(s => new { s.Source, s.ExternalId }).IsUnique();
            entity.HasIndex(s => s.Title);
            entity.HasIndex(s => s.Popularity);
            entity.HasIndex(s => s.NextRefreshAtUtc);
            // The TMDB job's "which shows are due" (TmdbRatingsService), asked every minute: once most shows have an
            // answer, the due ones are few and found here rather than by walking every show in order of popularity.
            entity.HasIndex(s => s.TmdbCheckedAtUtc).HasFilter("\"ImdbId\" IS NOT NULL AND \"ImdbId\" <> ''");
            entity.Property(s => s.Source).HasMaxLength(32);
            entity.Property(s => s.ExternalId).HasMaxLength(64);
            entity.Property(s => s.Title).HasMaxLength(256);
            entity.Property(s => s.Network).HasMaxLength(128);
            entity.Property(s => s.ImdbId).HasMaxLength(16);
            entity.Property(s => s.Tags).HasDefaultValueSql("'{}'");
            entity.HasIndex(s => s.Tags).HasMethod("gin");
            entity.Property(s => s.Nanogenres).HasDefaultValueSql("'{}'");
            entity.HasIndex(s => s.Nanogenres).HasMethod("gin");

            entity.HasMany(s => s.Seasons).WithOne().HasForeignKey(s => s.ShowId).OnDelete(DeleteBehavior.Cascade);
            entity.HasMany(s => s.Episodes).WithOne().HasForeignKey(e => e.ShowId).OnDelete(DeleteBehavior.Cascade);
            entity.HasMany(s => s.Cast).WithOne().HasForeignKey(c => c.ShowId).OnDelete(DeleteBehavior.Cascade);
            entity.HasMany(s => s.Creatives).WithOne().HasForeignKey(c => c.ShowId).OnDelete(DeleteBehavior.Cascade);
            entity.HasMany(s => s.WatchProviders).WithOne().HasForeignKey(w => w.ShowId).OnDelete(DeleteBehavior.Cascade);
        });

        modelBuilder.Entity<Season>(entity =>
        {
            entity.Property(s => s.Id).ValueGeneratedNever();
            entity.ToTable("seasons");
            entity.HasIndex(s => new { s.ShowId, s.Number }).IsUnique();
            entity.Property(s => s.Name).HasMaxLength(256);
        });

        modelBuilder.Entity<Episode>(entity =>
        {
            entity.Property(e => e.Id).ValueGeneratedNever();
            entity.ToTable("episodes");
            entity.HasIndex(e => new { e.ShowId, e.SeasonNumber, e.EpisodeNumber });
            entity.HasIndex(e => new { e.ShowId, e.ExternalId }).IsUnique();
            entity.HasIndex(e => new { e.AiredPublished, e.AirsAtUtc });
            entity.Property(e => e.ExternalId).HasMaxLength(64);
            entity.Property(e => e.Title).HasMaxLength(256);
        });

        modelBuilder.Entity<Person>(entity =>
        {
            entity.Property(p => p.Id).ValueGeneratedNever();
            entity.ToTable("people");
            // Not unique: different actors can share a name. The provider's id tells them apart.
            entity.HasIndex(p => p.Name);
            entity.HasIndex(p => p.ExternalId).IsUnique().HasFilter("\"ExternalId\" IS NOT NULL");
            entity.Property(p => p.Name).HasMaxLength(256);
            entity.Property(p => p.ExternalId).HasMaxLength(64);
            entity.Property(p => p.Gender).HasMaxLength(32);
            entity.Property(p => p.Country).HasMaxLength(128);
            entity.Property(p => p.CareerNotableShows).HasDefaultValueSql("'{}'");
        });

        modelBuilder.Entity<ShowCreative>(entity =>
        {
            entity.ToTable("show_creatives");
            entity.HasKey(c => new { c.ShowId, c.PersonId });
            entity.HasIndex(c => c.PersonId);
            entity.HasOne(c => c.Person).WithMany().HasForeignKey(c => c.PersonId);
        });

        modelBuilder.Entity<CatalogOverride>(entity =>
        {
            entity.ToTable("catalog_overrides");
            entity.Property(o => o.Id).ValueGeneratedNever();
            entity.HasIndex(o => o.ShowId);
            entity.Property(o => o.Field).HasMaxLength(32);
            entity.Property(o => o.Value).HasMaxLength(4000);
        });

        modelBuilder.Entity<Nanogenre>(entity =>
        {
            entity.ToTable("nanogenres");
            entity.HasKey(n => n.Slug);
            entity.Property(n => n.Slug).HasMaxLength(96);
            entity.Property(n => n.Name).HasMaxLength(96);
            entity.Property(n => n.Source).HasMaxLength(16);
        });

        modelBuilder.Entity<PersonCastCredit>(entity =>
        {
            entity.ToTable("person_cast_credits");
            entity.HasKey(c => new { c.PersonId, c.ShowExternalId });
            entity.HasOne<Person>().WithMany().HasForeignKey(c => c.PersonId).OnDelete(DeleteBehavior.Cascade);
            entity.Property(c => c.ShowExternalId).HasMaxLength(64);
            entity.Property(c => c.Title).HasMaxLength(256);
            entity.Property(c => c.Character).HasMaxLength(512);
        });

        modelBuilder.Entity<ShowQuoteSource>(entity =>
        {
            entity.ToTable("show_quote_sources");
            entity.HasKey(q => q.ShowId);
            entity.HasOne<Show>().WithOne().HasForeignKey<ShowQuoteSource>(q => q.ShowId).OnDelete(DeleteBehavior.Cascade);
            entity.Property(q => q.Page).HasMaxLength(256);
        });

        modelBuilder.Entity<Quote>(entity =>
        {
            entity.ToTable("quotes");
            entity.Property(q => q.Id).ValueGeneratedNever();
            entity.HasOne<Show>().WithMany().HasForeignKey(q => q.ShowId).OnDelete(DeleteBehavior.Cascade);
            entity.HasIndex(q => new { q.ShowId, q.SeasonNumber, q.EpisodeNumber });
        });

        modelBuilder.Entity<ShowSetting>(entity =>
        {
            entity.ToTable("show_settings");
            entity.HasKey(s => new { s.ShowId, s.PlaceId, s.Kind });
            entity.Property(s => s.Kind).HasMaxLength(8).HasDefaultValue(ShowSettingKinds.Set);
            entity.HasOne<Show>().WithMany().HasForeignKey(s => s.ShowId).OnDelete(DeleteBehavior.Cascade);
            entity.Property(s => s.PlaceId).HasMaxLength(32);
            entity.Property(s => s.Name).HasMaxLength(256);
            entity.Property(s => s.Country).HasMaxLength(128);
            entity.HasIndex(s => s.PlaceId);
        });

        modelBuilder.Entity<ShowSupplement>(entity =>
        {
            entity.ToTable("show_supplements");
            entity.HasKey(s => s.ShowId);
            entity.Property(s => s.Item).HasMaxLength(16);
            entity.Property(s => s.Network).HasMaxLength(128);
            entity.HasOne<Show>().WithOne().HasForeignKey<ShowSupplement>(s => s.ShowId).OnDelete(DeleteBehavior.Cascade);
        });

        modelBuilder.Entity<ShowSettingLookup>(entity =>
        {
            entity.ToTable("show_setting_lookups");
            entity.HasKey(s => s.ShowId);
            entity.HasOne<Show>().WithOne().HasForeignKey<ShowSettingLookup>(s => s.ShowId).OnDelete(DeleteBehavior.Cascade);
        });

        modelBuilder.Entity<ShowNamesake>(entity =>
        {
            entity.ToTable("show_namesakes");
            entity.HasKey(n => new { n.ShowId, n.ExternalId });
            entity.HasOne<Show>().WithMany().HasForeignKey(n => n.ShowId).OnDelete(DeleteBehavior.Cascade);
            entity.Property(n => n.ExternalId).HasMaxLength(64);
            entity.Property(n => n.Title).HasMaxLength(256);
            entity.Property(n => n.Network).HasMaxLength(128);
            entity.Property(n => n.Country).HasMaxLength(8);
            entity.Property(n => n.Language).HasMaxLength(64);
            entity.Property(n => n.Kind).HasMaxLength(32);
        });

        modelBuilder.Entity<ShowNamesakeLookup>(entity =>
        {
            entity.ToTable("show_namesake_lookups");
            entity.HasKey(n => n.ShowId);
            entity.Property(n => n.Country).HasMaxLength(8);
            entity.HasOne<Show>().WithOne().HasForeignKey<ShowNamesakeLookup>(n => n.ShowId).OnDelete(DeleteBehavior.Cascade);
        });

        modelBuilder.Entity<CastMember>(entity =>
        {
            entity.ToTable("cast_members");
            entity.HasKey(c => new { c.ShowId, c.PersonId });
            entity.HasOne(c => c.Person).WithMany().HasForeignKey(c => c.PersonId);
            entity.Property(c => c.Character).HasMaxLength(256);
            entity.Property(c => c.CharacterExternalIds).HasDefaultValueSql("'{}'");
        });

        modelBuilder.Entity<WatchProvider>(entity =>
        {
            entity.Property(w => w.Id).ValueGeneratedNever();
            entity.ToTable("watch_providers");
            entity.HasIndex(w => new { w.ShowId, w.Region });
            entity.Property(w => w.Region).HasMaxLength(2);
            entity.Property(w => w.ProviderName).HasMaxLength(128);
        });

        modelBuilder.Entity<JustWatchListing>(entity =>
        {
            entity.ToTable("justwatch_listings");
            entity.HasKey(l => new { l.ShowId, l.Region });
            entity.HasOne<Show>().WithMany().HasForeignKey(l => l.ShowId).OnDelete(DeleteBehavior.Cascade);
            entity.Property(l => l.Region).HasMaxLength(2);
            entity.Property(l => l.Path).HasMaxLength(512);
            entity.HasIndex(l => l.CheckedAtUtc);
        });

        modelBuilder.Entity<PersonMadeShow>(entity =>
        {
            entity.ToTable("person_made_shows");
            entity.HasKey(m => new { m.PersonId, m.ShowExternalId });
            entity.HasOne<Person>().WithMany().HasForeignKey(m => m.PersonId).OnDelete(DeleteBehavior.Cascade);
            entity.HasIndex(m => m.ShowExternalId);
            entity.Property(m => m.ShowExternalId).HasMaxLength(64);
            entity.Property(m => m.Title).HasMaxLength(256);
            entity.Property(m => m.PosterUrl).HasMaxLength(512);
            entity.Property(m => m.Kind).HasMaxLength(32);
        });

        modelBuilder.Entity<AffiliateProgramsCopy>(entity =>
        {
            entity.ToTable("affiliate_programs_copy");
            entity.Property(c => c.Id).ValueGeneratedNever();
            entity.Property(c => c.Programs).HasColumnType("jsonb");
        });

        modelBuilder.HasPostgresExtension("vector");
        modelBuilder.HasPostgresExtension("pg_trgm");
        modelBuilder.HasPostgresExtension("unaccent");
        // search_text and the trigram indexes on it (shows' titles, people's names) are created by the SearchText
        // migration in SQL: EF can't model an index on an expression.
        modelBuilder.HasDbFunction(typeof(CatalogContext).GetMethod(nameof(SearchText), [typeof(string)])!).HasName("search_text");
        modelBuilder.Entity<ShowEmbedding>(entity =>
        {
            entity.ToTable("show_embeddings");
            entity.HasKey(e => e.ShowId);
            entity.HasOne<Show>().WithOne().HasForeignKey<ShowEmbedding>(e => e.ShowId).OnDelete(DeleteBehavior.Cascade);
            entity.Property(e => e.Model).HasMaxLength(64);
            entity.Property(e => e.SourceHash).HasMaxLength(64);
            entity.Property(e => e.Embedding).HasColumnType($"vector({ShowEmbedding.Dimensions})");
            // Approximate nearest-neighbour index for cosine distance (the vectors are normalized).
            entity.HasIndex(e => e.Embedding).HasMethod("hnsw").HasOperators("vector_cosine_ops");
        });

        // What members follow, watch and keep in lists. No foreign keys to shows or episodes: a show the catalog
        // drops leaves what members did with it.
        modelBuilder.Entity<Follow>(entity =>
        {
            entity.ToTable("follows");
            entity.HasKey(f => new { f.UserId, f.ShowId });
            entity.HasIndex(f => f.ShowId);
            entity.Property(f => f.UserId).HasMaxLength(64);
        });

        modelBuilder.Entity<WatchedEpisode>(entity =>
        {
            entity.ToTable("watched_episodes");
            entity.HasKey(w => new { w.UserId, w.EpisodeId });
            entity.HasIndex(w => new { w.UserId, w.ShowId });
            entity.Property(w => w.UserId).HasMaxLength(64);
        });

        modelBuilder.Entity<UserList>(entity =>
        {
            entity.ToTable("lists");
            entity.HasIndex(l => l.UserId);
            entity.Property(l => l.UserId).HasMaxLength(64);
            entity.Property(l => l.Name).HasMaxLength(100);
            entity.Property(l => l.Description).HasMaxLength(1000);
            entity.Property(l => l.LinkToken).HasMaxLength(32);
            entity.HasIndex(l => l.LinkToken).IsUnique().HasFilter("\"LinkToken\" IS NOT NULL");
            entity.HasMany(l => l.Items).WithOne().HasForeignKey(i => i.ListId).OnDelete(DeleteBehavior.Cascade);
        });

        modelBuilder.Entity<UserListItem>(entity =>
        {
            entity.ToTable("list_items");
            entity.HasKey(i => new { i.ListId, i.ShowId });
        });

        modelBuilder.AddUserPlanCopies();

        // Ratings, comments and the rest of what members say about shows and episodes.
        modelBuilder.Entity<ShowRating>(entity =>
        {
            entity.ToTable("show_ratings");
            entity.HasKey(r => new { r.UserId, r.ShowId });
            entity.HasIndex(r => r.ShowId);
            entity.Property(r => r.UserId).HasMaxLength(64);
        });

        modelBuilder.Entity<EpisodeRating>(entity =>
        {
            entity.ToTable("episode_ratings");
            entity.HasKey(r => new { r.UserId, r.EpisodeId });
            entity.HasIndex(r => r.EpisodeId);
            entity.Property(r => r.UserId).HasMaxLength(64);
        });

        modelBuilder.Entity<Comment>(entity =>
        {
            entity.ToTable("comments");
            entity.HasIndex(c => new { c.EpisodeId, c.CreatedAtUtc });
            entity.HasIndex(c => c.UserId);
            entity.Property(c => c.UserId).HasMaxLength(64);
            entity.Property(c => c.DisplayName).HasMaxLength(100);
            entity.Property(c => c.Text).HasMaxLength(Comment.MaxLength);
            entity.Property(c => c.GifId).HasMaxLength(64);
            entity.Property(c => c.HiddenReason).HasMaxLength(16);
        });

        modelBuilder.Entity<ContentFlag>(entity =>
        {
            entity.ToTable("content_flags");
            entity.HasIndex(f => new { f.TargetKind, f.TargetId, f.UserId }).IsUnique();
            entity.HasIndex(f => f.Resolved);
            entity.HasIndex(f => new { f.UserId, f.CreatedAtUtc });
            entity.Property(f => f.TargetKind).HasMaxLength(16);
            entity.Property(f => f.UserId).HasMaxLength(64);
            entity.Property(f => f.Reason).HasMaxLength(16);
            entity.Property(f => f.Note).HasMaxLength(500);
        });

        modelBuilder.Entity<CommunityInsight>(entity =>
        {
            entity.ToTable("community_insights");
            entity.HasIndex(i => new { i.ShowId, i.EpisodeId });
            entity.HasIndex(i => new { i.UserId, i.CreatedAtUtc });
            entity.Property(i => i.UserId).HasMaxLength(64);
            entity.Property(i => i.DisplayName).HasMaxLength(100);
            entity.Property(i => i.Text).HasMaxLength(1000);
            entity.Property(i => i.HiddenReason).HasMaxLength(16);
        });

        modelBuilder.Entity<InsightVote>(entity =>
        {
            entity.ToTable("insight_votes");
            entity.HasKey(v => new { v.InsightId, v.UserId });
            entity.HasIndex(v => v.UserId);
            entity.Property(v => v.UserId).HasMaxLength(64);
        });

        modelBuilder.Entity<Correction>(entity =>
        {
            entity.ToTable("corrections");
            entity.HasIndex(c => new { c.Status, c.CreatedAtUtc });
            entity.HasIndex(c => new { c.UserId, c.CreatedAtUtc });
            entity.Property(c => c.Field).HasMaxLength(32);
            entity.Property(c => c.CurrentValue).HasMaxLength(4000);
            entity.Property(c => c.SuggestedValue).HasMaxLength(4000);
            entity.Property(c => c.Note).HasMaxLength(1000);
            entity.Property(c => c.Context).HasMaxLength(300);
            entity.Property(c => c.UserId).HasMaxLength(64);
            entity.Property(c => c.DisplayName).HasMaxLength(100);
            entity.Property(c => c.Status).HasMaxLength(16);
            entity.Property(c => c.ReviewedBy).HasMaxLength(100);
        });

        modelBuilder.Entity<ModerationAction>(entity =>
        {
            entity.ToTable("moderation_actions");
            entity.HasIndex(a => a.AtUtc);
            // For the deletion handler and the export, which ask for one moderator's actions.
            entity.HasIndex(a => a.ModeratorId);
            entity.Property(a => a.ModeratorId).HasMaxLength(64);
            entity.Property(a => a.ModeratorName).HasMaxLength(100);
            entity.Property(a => a.Action).HasMaxLength(16);
            entity.Property(a => a.TargetKind).HasMaxLength(16);
            entity.Property(a => a.Summary).HasMaxLength(300);
        });

        modelBuilder.Entity<CharacterVote>(entity =>
        {
            entity.ToTable("character_votes");
            entity.HasKey(v => new { v.UserId, v.EpisodeId });
            // A vote needs the watch and goes with it, however the watch goes: the database refuses a vote without
            // one and removes the vote when the watch is removed, so nothing that removes watches has to remember to.
            entity.HasOne<WatchedEpisode>().WithMany().HasForeignKey(v => new { v.UserId, v.EpisodeId }).OnDelete(DeleteBehavior.Cascade);
            // The counts are per person within an episode or a show: with the person in the index, they are read from it alone.
            entity.HasIndex(v => new { v.EpisodeId, v.PersonId });
            entity.HasIndex(v => new { v.ShowId, v.PersonId });
            entity.Property(v => v.UserId).HasMaxLength(64);
        });

        modelBuilder.Entity<Reaction>(entity =>
        {
            entity.ToTable("reactions");
            entity.HasKey(r => new { r.UserId, r.EpisodeId });
            entity.HasIndex(r => r.EpisodeId);
            entity.Property(r => r.UserId).HasMaxLength(64);
            entity.Property(r => r.Emoji).HasMaxLength(16);
        });

        modelBuilder.Entity<EpisodeDuel>(entity =>
        {
            entity.ToTable("episode_duels");
            entity.HasKey(d => d.Id);
            entity.Property(d => d.Id).ValueGeneratedNever();
            entity.HasIndex(d => new { d.UserId, d.ShowId });
            entity.Property(d => d.UserId).HasMaxLength(64);
        });

        modelBuilder.Entity<MovedDatabase>(entity =>
        {
            entity.ToTable("moved_databases");
            entity.HasKey(m => m.Name);
            entity.Property(m => m.Name).HasMaxLength(63);
        });

        modelBuilder.UseIntegrationEventLogs();
    }
}
