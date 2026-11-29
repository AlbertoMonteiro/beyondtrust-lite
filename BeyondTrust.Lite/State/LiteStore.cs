using System.Security.Cryptography;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;

namespace BeyondTrust.Lite.State;

/// <summary>
/// Operations of the simulator over SQLite. A single lock serializes everything: each operation checks permissions
/// and writes in a single SaveChanges, without write contention.
/// </summary>
public sealed partial class LiteStore
{
    private readonly Lock _gate = new();
    private readonly IDbContextFactory<LiteDbContext> _contexts;
    private readonly TimeProvider _time;
    private readonly LiteOptions _options;
    private Catalog _catalog;

    public LiteStore(
        IDbContextFactory<LiteDbContext> contexts, IOptions<LiteOptions> options, TimeProvider time, ILogger<LiteStore> logger)
    {
        _contexts = contexts;
        _options = options.Value;
        _time = time;
        logger.LogInformation("Database: {Database}. Seed: {Seed}", _options.DatabasePath, _options.SeedPath);

        var seed = SeedData.Load(_options.SeedPath);
        _catalog = new Catalog(seed);
        using var db = Open();
        LiteDatabase.EnsureReady(db, seed, _time.GetUtcNow());
        WarnAboutUnknownIds(db, logger);
    }

    /// <summary>Reads the seed file again and goes back to it. Recreates the database if its file is gone or empty.</summary>
    public void Reset()
    {
        lock (_gate)
        {
            var seed = SeedData.Load(_options.SeedPath);
            using var db = Open();
            if (!LiteDatabase.EnsureReady(db, seed, _time.GetUtcNow())) LiteDatabase.Reset(db, seed, _time.GetUtcNow());
            _catalog = new Catalog(seed);
        }
    }

    /// <exception cref="LiteSetupException">The database cannot be used.</exception>
    public void CheckHealth()
    {
        lock (_gate)
        {
            using var db = Open();
            LiteDatabase.Check(db);
        }
    }

    /// <summary>The catalog changed but the stored permissions did not: without this, it would be just a lot of 403.</summary>
    private void WarnAboutUnknownIds(LiteDbContext db, ILogger logger)
    {
        var stored = db.Groups.SelectMany(g => g.Permissions).ToList();
        var permissionIds = stored.Select(p => p.PermissionId).Where(id => !_catalog.HasPermission(id)).Distinct().Order().ToList();
        var levelIds = stored.Select(p => p.AccessLevelId).Where(id => !_catalog.HasAccessLevel(id)).Distinct().Order().ToList();
        if (permissionIds.Count + levelIds.Count == 0) return;

        logger.LogWarning(
            "Groups have permissions outside the seed catalog, so they grant nothing: PermissionID [{PermissionIds}], AccessLevelID [{AccessLevelIds}]. If you changed the catalog, call POST /_lite/reset.",
            string.Join(", ", permissionIds), string.Join(", ", levelIds));
    }

    private LiteDbContext Open() => _contexts.CreateDbContext();

    // --- Authentication ---

    public Outcome<TokenResponse> IssueToken(string clientId, string clientSecret)
    {
        lock (_gate)
        {
            using var db = Open();
            var user = db.Users.FirstOrDefault(u => u.ClientId == clientId);
            if (user is null || user.ClientSecret != clientSecret)
                return new Unauthenticated("Authentication failed");
            if (ActiveGroups(db, user.Id).Count == 0)
                return new Unauthenticated("Authentication failed: user is not a member of an active group");

            var now = _time.GetUtcNow();
            var token = new AccessToken
            {
                Token = NewSecret(),
                UserId = user.Id,
                ExpiresOn = now.AddSeconds(_options.TokenLifetimeSeconds),
            };
            db.Tokens.RemoveRange(db.Tokens.Where(t => t.ExpiresOn <= now));
            db.Tokens.Add(token);
            db.SaveChanges();
            return Ok(new TokenResponse(token.Token, _options.TokenLifetimeSeconds, "Bearer", "publicapi"));
        }
    }

    /// <summary>Returns the user that owns the token, or the refusal if it does not exist or has expired.</summary>
    public Outcome<Caller> Authenticate(string token)
    {
        lock (_gate)
        {
            using var db = Open();
            if (db.Tokens.Find(token) is not { } issued) return new Unauthenticated("Not authenticated");
            if (_time.GetUtcNow() >= issued.ExpiresOn) return new Unauthenticated("Not authenticated: token expired");
            return Ok(new Caller(issued.UserId, token));
        }
    }

    public Outcome<SignedInUser> SignIn(Caller caller)
    {
        lock (_gate)
        {
            using var db = Open();
            if (db.Users.Find(caller.UserId) is not { } user)
                return new Unauthenticated("Not authenticated");
            if (ActiveGroups(db, user.Id).Count == 0)
                return new Forbidden("User is not a member of an active group");

            return Ok(new SignedInUser(user.Id, SID: null, EmailAddress: null, user.UserName, user.UserName));
        }
    }

    public void SignOut(Caller caller)
    {
        lock (_gate)
        {
            using var db = Open();
            db.Tokens.Where(t => t.Token == caller.Token).ExecuteDelete();
        }
    }

    // --- Authorization (always call it under the lock) ---

    private static List<UserGroup> ActiveGroups(LiteDbContext db, int userId) =>
        db.Users.Where(u => u.Id == userId).SelectMany(u => u.Groups).Where(g => g.IsActive).Include(g => g.Permissions).ToList();

    private static bool IsAdministrator(LiteDbContext db, Caller caller) =>
        ActiveGroups(db, caller.UserId).Any(g => g.IsAdministrator);

    private bool HasFeature(UserGroup group, Feature feature, AccessLevel level) =>
        group.Permissions.Any(p => _catalog.Grants(p, feature, level));

    private Forbidden? RequireFeature(LiteDbContext db, Caller caller, Feature feature, AccessLevel level) =>
        ActiveGroups(db, caller.UserId).Any(g => HasFeature(g, feature, level))
            ? null
            : new Forbidden($"Insufficient permissions - requires {feature} ({level})");

    /// <summary>Administrators have no shortcut here: access to a safe needs an explicit grant (24.3+).</summary>
    private Dictionary<Guid, SafeFlags> EffectiveFlags(LiteDbContext db, Caller caller)
    {
        var now = _time.GetUtcNow();
        var groupIds = ActiveGroups(db, caller.UserId).Select(g => (int?)g.Id).ToList();
        return db.Grants
            .Where(g => g.UserId == caller.UserId || groupIds.Contains(g.GroupId))
            .Where(g => g.ExpiresOn == null || g.ExpiresOn > now)
            .AsEnumerable()
            .GroupBy(g => g.SafeId)
            .ToDictionary(grants => grants.Key, grants => grants.Aggregate(SafeFlags.None, (flags, grant) => flags | grant.Flags));
    }

    private Forbidden? RequireSafe(LiteDbContext db, Caller caller, Guid safeId, SafeFlags required) =>
        EffectiveFlags(db, caller).GetValueOrDefault(safeId).HasFlag(required)
            ? null
            : new Forbidden($"Insufficient permissions on safe - requires {required}");

    private static Success<T> Ok<T>(T value) => new(value);

    private static string NewSecret() => Convert.ToHexStringLower(RandomNumberGenerator.GetBytes(32));

    // --- Diagnostics ---

    public object Snapshot()
    {
        lock (_gate)
        {
            using var db = Open();
            var now = _time.GetUtcNow();
            string Mask(string value) => _options.ExposeSecretsInState ? value : "***";

            return new
            {
                Users = db.Users.Include(u => u.Groups).OrderBy(u => u.Id).AsEnumerable()
                    .Select(u => new
                    {
                        u.Id, u.UserName, u.ClientId, ClientSecret = Mask(u.ClientSecret), u.AccessPolicyId,
                        Groups = u.Groups.Select(g => g.Id).Order().ToArray(),
                    })
                    .ToArray(),
                Groups = db.Groups.Include(g => g.Permissions).OrderBy(g => g.Id).AsEnumerable()
                    .Select(g => new { g.Id, g.Name, g.IsActive, g.IsAdministrator, Permissions = PermissionsOf(g) })
                    .ToArray(),
                Safes = db.Safes.Include(s => s.Grants).OrderBy(s => s.Name).AsEnumerable()
                    .Select(s => new { s.Id, s.Name, s.Description, Grants = GrantsOf(s) })
                    .ToArray(),
                Folders = db.Folders.OrderBy(f => f.Name).AsEnumerable()
                    .Select(f => new { f.Id, f.SafeId, f.ParentId, f.Name, f.Description })
                    .ToArray(),
                Secrets = db.Secrets.OrderBy(s => s.Title).AsEnumerable()
                    .Select(s => new { s.Id, s.Title, SecretType = s.Kind.ToString(), s.SafeId, s.FolderId, Value = Mask(s.Value) })
                    .ToArray(),
                ActiveTokens = db.Tokens.Count(t => t.ExpiresOn > now),
            };
        }
    }
}
