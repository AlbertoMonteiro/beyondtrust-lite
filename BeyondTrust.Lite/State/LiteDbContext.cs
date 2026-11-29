using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Storage.ValueConversion;

namespace BeyondTrust.Lite.State;

/// <remarks>When changing the model, increment <see cref="LiteDatabase.SchemaVersion"/>.</remarks>
public sealed class LiteDbContext(DbContextOptions<LiteDbContext> options) : DbContext(options)
{
    public DbSet<AppUser> Users => Set<AppUser>();
    public DbSet<UserGroup> Groups => Set<UserGroup>();
    public DbSet<Safe> Safes => Set<Safe>();
    public DbSet<SafeGrant> Grants => Set<SafeGrant>();
    public DbSet<Folder> Folders => Set<Folder>();
    public DbSet<Secret> Secrets => Set<Secret>();
    public DbSet<AccessToken> Tokens => Set<AccessToken>();

    protected override void ConfigureConventions(ModelConfigurationBuilder configuration) =>
        configuration.Properties<DateTimeOffset>().HaveConversion<UtcTicksConverter>();

    protected override void OnModelCreating(ModelBuilder model)
    {
        model.Entity<AppUser>(user =>
        {
            user.HasIndex(u => u.NormalizedUserName).IsUnique();
            user.HasIndex(u => u.ClientId).IsUnique();
            user.HasMany(u => u.Groups).WithMany().UsingEntity(
                "Memberships",
                right => right.HasOne(typeof(UserGroup)).WithMany().HasForeignKey("GroupId").OnDelete(DeleteBehavior.Cascade),
                left => left.HasOne(typeof(AppUser)).WithMany().HasForeignKey("UserId").OnDelete(DeleteBehavior.Cascade));
        });

        model.Entity<UserGroup>(group =>
        {
            group.HasIndex(g => g.NormalizedName).IsUnique();
            group.HasMany(g => g.Permissions).WithOne().HasForeignKey(p => p.GroupId).OnDelete(DeleteBehavior.Cascade);
        });

        model.Entity<GroupPermission>(permission =>
        {
            permission.ToTable("GroupPermissions");
            permission.HasKey(p => new { p.GroupId, p.PermissionId });
        });

        model.Entity<Safe>(safe =>
        {
            safe.Property(s => s.Id).ValueGeneratedNever();
            safe.HasIndex(s => s.NormalizedName).IsUnique();
            safe.HasMany(s => s.Grants).WithOne().HasForeignKey(g => g.SafeId).OnDelete(DeleteBehavior.Cascade);
        });

        model.Entity<SafeGrant>(grant =>
        {
            grant.ToTable("SafeGrants", table =>
                table.HasCheckConstraint("CK_SafeGrants_Principal", "(UserId IS NULL) <> (GroupId IS NULL)"));
            grant.Property(g => g.Id).ValueGeneratedNever();
            grant.HasIndex(g => new { g.SafeId, g.UserId }).IsUnique();
            grant.HasIndex(g => new { g.SafeId, g.GroupId }).IsUnique();
            grant.HasOne<AppUser>().WithMany().HasForeignKey(g => g.UserId).OnDelete(DeleteBehavior.Cascade);
            grant.HasOne<UserGroup>().WithMany().HasForeignKey(g => g.GroupId).OnDelete(DeleteBehavior.Cascade);
        });

        model.Entity<Folder>(folder =>
        {
            folder.Property(f => f.Id).ValueGeneratedNever();
            folder.HasIndex(f => new { f.ParentId, f.NormalizedName }).IsUnique();
            folder.HasOne<Safe>().WithMany().HasForeignKey(f => f.SafeId).OnDelete(DeleteBehavior.Cascade);
        });

        model.Entity<Secret>(secret =>
        {
            secret.Property(s => s.Id).ValueGeneratedNever();
            secret.HasIndex(s => new { s.FolderId, s.NormalizedTitle }).IsUnique();
            secret.HasOne<Safe>().WithMany().HasForeignKey(s => s.SafeId).OnDelete(DeleteBehavior.Cascade);
            secret.HasMany(s => s.Owners).WithOne().HasForeignKey(o => o.SecretId).OnDelete(DeleteBehavior.Cascade);
        });

        model.Entity<SecretOwner>().ToTable("SecretOwners");

        model.Entity<AccessToken>(token =>
        {
            token.HasKey(t => t.Token);
            token.HasOne<AppUser>().WithMany().HasForeignKey(t => t.UserId).OnDelete(DeleteBehavior.Cascade);
        });
    }

    /// <summary>SQLite does not compare DateTimeOffset; as UTC ticks it becomes an integer comparison.</summary>
    private sealed class UtcTicksConverter()
        : ValueConverter<DateTimeOffset, long>(value => value.UtcTicks, ticks => new DateTimeOffset(ticks, TimeSpan.Zero));
}
