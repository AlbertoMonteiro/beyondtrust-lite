using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;

namespace BeyondTrust.Lite.State;

/// <summary>Creates, checks and resets the SQLite file. It never deletes an existing database by itself.</summary>
public static class LiteDatabase
{
    public const int SchemaVersion = 1;

    /// <summary>"BTLT" in ASCII; tells a Lite database from any other SQLite file.</summary>
    private const int ApplicationId = 0x42544C54;

    private const int FirstRuntimeId = 1000;

    private const int SqliteBusy = 5;
    private const int SqliteCorrupt = 11;
    private const int SqliteCannotOpen = 14;
    private const int SqliteNotADatabase = 26;

    public static string ConnectionString(string path) => new SqliteConnectionStringBuilder
    {
        DataSource = path,
        Mode = SqliteOpenMode.ReadWrite, // A file deleted while running must not come back empty.
        ForeignKeys = true,
        Pooling = false, // Does not keep the file open between operations.
        DefaultTimeout = 5, // Operations are serialized, so only another process can hold the file.
    }.ToString();

    /// <summary>
    /// New database: creates the schema and applies the seed in a single transaction. Existing database: only
    /// checks it, without reapplying the seed.
    /// </summary>
    /// <returns>True if the database was created now.</returns>
    public static bool EnsureReady(LiteDbContext db, SeedData seed, DateTimeOffset now)
    {
        var path = PathOf(db);
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            if (!File.Exists(path)) File.Create(path).Dispose(); // An empty file is a new database.
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            throw CannotOpen(path, error);
        }

        return Translate(path, () =>
        {
            using var transaction = db.Database.BeginTransaction();
            if (!IsNew(db))
            {
                Verify(db);
                return false;
            }

            db.Database.EnsureCreated();
            Seed(db, seed, now);
            db.Database.ExecuteSqlRaw($"PRAGMA application_id = {ApplicationId}; PRAGMA user_version = {SchemaVersion};");
            transaction.Commit();
            return true;
        });
    }

    /// <exception cref="LiteSetupException">The file is gone, is not a Lite database or has another schema.</exception>
    public static void Check(LiteDbContext db) => Translate(PathOf(db), () =>
    {
        Verify(db);
        return true;
    });

    public static void Reset(LiteDbContext db, SeedData seed, DateTimeOffset now)
    {
        using var transaction = db.Database.BeginTransaction();
        db.Safes.ExecuteDelete();
        db.Users.ExecuteDelete();
        db.Groups.ExecuteDelete();
        Seed(db, seed, now);
        transaction.Commit();
    }

    private static void Seed(LiteDbContext db, SeedData seed, DateTimeOffset now)
    {
        var groups = seed.Groups.ToDictionary(g => g.GroupID, g => new UserGroup
        {
            Id = g.GroupID,
            Name = g.Name,
            IsActive = g.IsActive,
            IsAdministrator = g.IsAdministrator,
            Permissions = [.. g.Permissions.Select(p => new GroupPermission { PermissionId = p.PermissionID, AccessLevelId = p.AccessLevelID })],
        });
        db.AddRange(groups.Values);

        db.AddRange(seed.Users.Select(u => new AppUser
        {
            Id = u.UserID,
            UserName = u.UserName,
            ClientId = u.ClientId,
            ClientSecret = u.ClientSecret,
            Groups = [.. u.Groups.Select(id => groups[id])],
        }));

        foreach (var safe in seed.Safes)
        {
            db.Add(new Safe
            {
                Id = safe.Id,
                Name = safe.Name,
                Description = safe.Description,
                Grants =
                [
                    .. safe.Grants.Select(g => new SafeGrant
                    {
                        Id = Guid.NewGuid(),
                        UserId = g.UserId,
                        GroupId = g.GroupId,
                        Flags = g.Flags.Aggregate(SafeFlags.None, (all, flag) => all | flag),
                    }),
                ],
            });
            db.AddRange(safe.Secrets.Select(s => new Secret
            {
                Id = s.Id,
                SafeId = safe.Id,
                FolderId = safe.Id,
                Kind = SecretKind.Text,
                Title = s.Title,
                Value = s.Text,
                CreatedBy = "seed",
                CreatedOn = now,
            }));
        }

        db.SaveChanges();

        // AUTOINCREMENT never reuses ids, not even after deletes or restarts. Runtime ids stay far from the seed ids.
        db.Database.ExecuteSqlRaw(
            $"""
            DELETE FROM sqlite_sequence;
            INSERT INTO sqlite_sequence (name, seq) SELECT 'Users', max({FirstRuntimeId - 1}, coalesce(max(Id), 0)) FROM Users;
            INSERT INTO sqlite_sequence (name, seq) SELECT 'Groups', max({FirstRuntimeId - 1}, coalesce(max(Id), 0)) FROM Groups;
            """);
    }

    private static string PathOf(LiteDbContext db) => db.Database.GetDbConnection().DataSource;

    private static bool IsNew(LiteDbContext db) =>
        TableCount(db) == 0 && ApplicationIdOf(db) == 0 && VersionOf(db) == 0;

    private static void Verify(LiteDbContext db)
    {
        var path = PathOf(db);
        if (ApplicationIdOf(db) != ApplicationId || TableCount(db) == 0)
            throw Unusable(path, "is not a BeyondTrust Lite database");
        if (VersionOf(db) is var version && version != SchemaVersion)
            throw Unusable(path, $"has schema version {version}, and this version expects {SchemaVersion}");
    }

    private static int TableCount(LiteDbContext db) => Scalar(db, "SELECT count(*) AS Value FROM sqlite_master");

    private static int ApplicationIdOf(LiteDbContext db) => Scalar(db, "SELECT application_id AS Value FROM pragma_application_id");

    private static int VersionOf(LiteDbContext db) => Scalar(db, "SELECT user_version AS Value FROM pragma_user_version");

    private static int Scalar(LiteDbContext db, string sql) => db.Database.SqlQueryRaw<int>(sql).AsEnumerable().Single();

    private static T Translate<T>(string path, Func<T> action)
    {
        try
        {
            return action();
        }
        catch (SqliteException error) when (error.SqliteErrorCode == SqliteNotADatabase)
        {
            throw Unusable(path, "is not a SQLite database", error);
        }
        catch (SqliteException error) when (error.SqliteErrorCode == SqliteCorrupt)
        {
            throw Unusable(path, "is corrupted", error);
        }
        catch (SqliteException error) when (error.SqliteErrorCode == SqliteBusy)
        {
            throw new LiteSetupException($"The file '{path}' is locked by another process. Close it and try again.", error);
        }
        catch (SqliteException error) when (error.SqliteErrorCode == SqliteCannotOpen)
        {
            throw CannotOpen(path, error);
        }
    }

    private static LiteSetupException CannotOpen(string path, Exception error) => new(
        $"The database file '{path}' could not be opened. Check that it exists, that it is a file and that it is writable.", error);

    private static LiteSetupException Unusable(string path, string reason, Exception? error = null) => new(
        $"The file '{path}' {reason}. The Lite does not change or delete it: delete the file to start from the seed, or point Lite__DatabasePath to another path.",
        error);
}
