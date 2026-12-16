using Microsoft.AspNetCore.DataProtection.EntityFrameworkCore;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Identity.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore;

namespace Northstar.Api.Data;

public class NorthstarDbContext(DbContextOptions<NorthstarDbContext> options)
    : IdentityDbContext<ApplicationUser>(options), IDataProtectionKeyContext
{
    public const int MaxDisplayNameLength = 80;

    /// <summary>Shared DataProtection key ring so auth cookies/tokens survive restarts and work across instances.</summary>
    public DbSet<DataProtectionKey> DataProtectionKeys => Set<DataProtectionKey>();

    public DbSet<Feed> Feeds => Set<Feed>();
    public DbSet<Article> Articles => Set<Article>();
    public DbSet<HeadlineRevision> HeadlineRevisions => Set<HeadlineRevision>();
    public DbSet<Story> Stories => Set<Story>();
    public DbSet<StoryArticle> StoryArticles => Set<StoryArticle>();
    public DbSet<StoryPlace> StoryPlaces => Set<StoryPlace>();
    public DbSet<GeoArea> GeoAreas => Set<GeoArea>();
    public DbSet<ImageCacheEntry> ImageCache => Set<ImageCacheEntry>();
    public DbSet<AiOverview> AiOverviews => Set<AiOverview>();
    public DbSet<AiCall> AiCalls => Set<AiCall>();
    public DbSet<SavedStory> SavedStories => Set<SavedStory>();
    public DbSet<FollowedPlace> FollowedPlaces => Set<FollowedPlace>();

    protected override void OnModelCreating(ModelBuilder b)
    {
        base.OnModelCreating(b);

        b.Entity<ApplicationUser>().ToTable("users");
        b.Entity<IdentityRole>().ToTable("roles");
        b.Entity<IdentityUserRole<string>>().ToTable("user_roles");
        b.Entity<IdentityUserClaim<string>>().ToTable("user_claims");
        b.Entity<IdentityUserLogin<string>>().ToTable("user_logins");
        b.Entity<IdentityUserToken<string>>().ToTable("user_tokens");
        b.Entity<IdentityRoleClaim<string>>().ToTable("role_claims");

        b.Entity<ApplicationUser>(e =>
        {
            e.Property(u => u.DisplayName).HasMaxLength(MaxDisplayNameLength);
        });

        b.Entity<Feed>(e =>
        {
            e.ToTable("feeds");
            e.HasIndex(f => f.Name).IsUnique();
            e.Property(f => f.Lean).HasConversion(l => LeanText.Format(l!.Value), t => LeanText.Parse(t));
        });

        b.Entity<Article>(e =>
        {
            e.ToTable("articles");
            e.HasIndex(a => a.Url).IsUnique();
            e.HasIndex(a => a.PublishedAt);
            e.HasIndex(a => a.RetrievedAt);
            e.HasOne(a => a.Feed).WithMany().HasForeignKey(a => a.FeedId).OnDelete(DeleteBehavior.Restrict);
        });

        b.Entity<HeadlineRevision>(e =>
        {
            e.ToTable("headline_revisions");
            e.HasOne(r => r.Article).WithMany(a => a.Revisions).HasForeignKey(r => r.ArticleId).OnDelete(DeleteBehavior.Cascade);
            e.HasIndex(r => r.ArticleId);
        });

        b.Entity<Story>(e =>
        {
            e.ToTable("stories");
            e.Property(s => s.Id).HasMaxLength(12);
            e.HasIndex(s => s.LastAt);
            e.HasIndex(s => s.Rank);
            e.HasIndex(s => new { s.PublisherCount, s.LastAt, s.Rank }).IsDescending(true, true, false);
            e.HasOne(s => s.LeadArticle).WithMany().HasForeignKey(s => s.LeadArticleId).OnDelete(DeleteBehavior.SetNull);
            e.Property(s => s.ImageQueryHash).HasColumnType("char(64)");
            e.HasOne(s => s.Image).WithMany().HasForeignKey(s => s.ImageQueryHash).OnDelete(DeleteBehavior.SetNull);
        });

        b.Entity<StoryArticle>(e =>
        {
            e.ToTable("story_articles");
            e.HasKey(x => new { x.StoryId, x.ArticleId });
            e.Property(x => x.StoryId).HasMaxLength(12);
            e.HasOne(x => x.Story).WithMany(s => s.Articles).HasForeignKey(x => x.StoryId).OnDelete(DeleteBehavior.Cascade);
            e.HasOne(x => x.Article).WithMany().HasForeignKey(x => x.ArticleId).OnDelete(DeleteBehavior.Cascade);
            e.HasIndex(x => x.ArticleId);
        });

        b.Entity<StoryPlace>(e =>
        {
            e.ToTable("story_places");
            e.HasKey(x => new { x.StoryId, x.M49Code });
            e.Property(x => x.StoryId).HasMaxLength(12);
            e.Property(x => x.M49Code).HasColumnName("m49_code");
            e.Property(x => x.Confidence).HasMaxLength(20);
            e.HasOne(x => x.Story).WithMany(s => s.Places).HasForeignKey(x => x.StoryId).OnDelete(DeleteBehavior.Cascade);
            e.HasOne(x => x.Area).WithMany().HasForeignKey(x => x.M49Code).OnDelete(DeleteBehavior.Restrict);
            e.HasIndex(x => x.M49Code);
        });

        b.Entity<GeoArea>(e =>
        {
            e.ToTable("geo_areas");
            e.HasKey(g => g.Code);
            e.Property(g => g.Code).ValueGeneratedNever();
            e.Property(g => g.LoadOrder).HasColumnName("load_order");
            e.Property(g => g.Aliases).HasColumnType("text[]");
            e.HasOne(g => g.Parent).WithMany().HasForeignKey(g => g.ParentCode).OnDelete(DeleteBehavior.Restrict);
            e.HasIndex(g => g.ParentCode);
        });

        b.Entity<ImageCacheEntry>(e =>
        {
            e.ToTable("image_cache");
            e.HasKey(i => i.QueryHash);
            e.Property(i => i.QueryHash).HasColumnType("char(64)");
        });

        b.Entity<AiOverview>(e =>
        {
            e.ToTable("ai_overviews");
            e.HasKey(o => new { o.StoryId, o.ItemCount });
            e.Property(o => o.StoryId).HasMaxLength(12);
            e.Property(o => o.Points).HasColumnType("jsonb");
            e.Property(o => o.ItemsHash).HasColumnType("char(64)");
        });

        b.Entity<AiCall>(e =>
        {
            e.ToTable("ai_calls");
            e.HasIndex(c => c.At);
        });

        b.Entity<SavedStory>(e =>
        {
            e.ToTable("saved_stories");
            e.HasKey(s => new { s.UserId, s.StoryId });
            e.Property(s => s.StoryId).HasMaxLength(12);
            e.HasOne(s => s.User).WithMany().HasForeignKey(s => s.UserId).OnDelete(DeleteBehavior.Cascade);
        });

        b.Entity<FollowedPlace>(e =>
        {
            e.ToTable("followed_places");
            e.HasKey(f => new { f.UserId, f.M49Code });
            e.Property(f => f.M49Code).HasColumnName("m49_code");
            e.HasOne(f => f.User).WithMany().HasForeignKey(f => f.UserId).OnDelete(DeleteBehavior.Cascade);
            e.HasOne(f => f.Area).WithMany().HasForeignKey(f => f.M49Code).OnDelete(DeleteBehavior.Restrict);
        });
    }
}
