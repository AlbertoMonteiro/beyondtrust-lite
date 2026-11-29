using System.Text.Json;
using System.Text.Json.Serialization;

namespace BeyondTrust.Lite.State;

public sealed record class SeedData
{
    private static readonly JsonSerializerOptions Json = new()
    {
        PropertyNameCaseInsensitive = true,
        UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow,
        RespectNullableAnnotations = true,
        RespectRequiredConstructorParameters = true,
        Converters = { new JsonStringEnumConverter(namingPolicy: null, allowIntegerValues: false) },
    };

    public required IReadOnlyList<SeedPermission> Permissions { get; init; }
    public required IReadOnlyList<SeedAccessLevel> AccessLevels { get; init; }
    public IReadOnlyList<SeedGroup> Groups { get; init; } = [];
    public IReadOnlyList<SeedUser> Users { get; init; } = [];
    public IReadOnlyList<SeedSafe> Safes { get; init; } = [];

    /// <exception cref="LiteSetupException">The file is missing, malformed or inconsistent.</exception>
    public static SeedData Load(string path)
    {
        SeedData seed;
        try
        {
            using var stream = File.OpenRead(path);
            seed = JsonSerializer.Deserialize<SeedData>(stream, Json) ?? throw new JsonException("The file is empty.");
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or JsonException)
        {
            throw new LiteSetupException($"The seed file '{path}' could not be read: {error.Message}", error);
        }

        return seed.Problems().FirstOrDefault() is { } problem
            ? throw new LiteSetupException($"The seed file '{path}' is invalid: {problem}")
            : seed;
    }

    /// <summary>Whatever the database would only reject later, or would accept without making sense.</summary>
    private IEnumerable<string> Problems()
    {
        var groupIds = Groups.Select(g => g.GroupID).ToHashSet();
        var userIds = Users.Select(u => u.UserID).ToHashSet();
        var permissionIds = Permissions.Select(p => p.PermissionID).ToHashSet();
        var levelIds = AccessLevels.Select(l => l.AccessLevelID).ToHashSet();

        return
        [
            .. Duplicates("PermissionID", Permissions.Select(p => p.PermissionID)),
            .. Duplicates("AccessLevelID", AccessLevels.Select(l => l.AccessLevelID)),
            .. Duplicates("GroupID", Groups.Select(g => g.GroupID)),
            .. Duplicates("group name", Groups.Select(g => Names.Normalize(g.Name))),
            .. Duplicates("UserID", Users.Select(u => u.UserID)),
            .. Duplicates("user name", Users.Select(u => Names.Normalize(u.UserName))),
            .. Duplicates("ClientId", Users.Select(u => u.ClientId)),
            .. Duplicates("safe Id", Safes.Select(s => s.Id)),
            .. Duplicates("safe name", Safes.Select(s => Names.Normalize(s.Name))),
            .. Duplicates("secret Id", Safes.SelectMany(s => s.Secrets).Select(s => s.Id)),
            .. groupIds.Where(id => id <= 0).Select(id => $"GroupID {id} must be positive"),
            .. userIds.Where(id => id <= 0).Select(id => $"UserID {id} must be positive"),
            .. Groups.SelectMany(g => GroupProblems(g, permissionIds, levelIds)),
            .. Users.SelectMany(u => Duplicates($"group of user '{u.UserName}'", u.Groups)),
            .. Users.SelectMany(u => u.Groups.Where(id => !groupIds.Contains(id)).Select(id => $"user '{u.UserName}' references unknown group {id}")),
            .. Safes.SelectMany(s => SafeProblems(s, userIds, groupIds)),
        ];
    }

    private static IEnumerable<string> GroupProblems(SeedGroup group, HashSet<int> permissionIds, HashSet<int> levelIds) =>
    [
        .. Duplicates($"PermissionID of group '{group.Name}'", group.Permissions.Select(p => p.PermissionID)),
        .. group.Permissions.Where(p => !permissionIds.Contains(p.PermissionID))
            .Select(p => $"group '{group.Name}' references unknown PermissionID {p.PermissionID}"),
        .. group.Permissions.Where(p => !levelIds.Contains(p.AccessLevelID))
            .Select(p => $"group '{group.Name}' references unknown AccessLevelID {p.AccessLevelID}"),
    ];

    private static IEnumerable<string> SafeProblems(SeedSafe safe, HashSet<int> userIds, HashSet<int> groupIds) =>
    [
        .. Duplicates($"secret title in safe '{safe.Name}'", safe.Secrets.Select(s => Names.Normalize(s.Title))),
        .. Duplicates($"grant in safe '{safe.Name}'", safe.Grants.Select(g => (g.UserId, g.GroupId))),
        .. safe.Grants.Where(g => g.UserId is null == g.GroupId is null)
            .Select(_ => $"each grant of safe '{safe.Name}' needs either UserId or GroupId"),
        .. safe.Grants.Where(g => g.UserId is { } id && !userIds.Contains(id))
            .Select(g => $"safe '{safe.Name}' references unknown user {g.UserId}"),
        .. safe.Grants.Where(g => g.GroupId is { } id && !groupIds.Contains(id))
            .Select(g => $"safe '{safe.Name}' references unknown group {g.GroupId}"),
    ];

    private static IEnumerable<string> Duplicates<T>(string what, IEnumerable<T> values) =>
        values.GroupBy(v => v).Where(g => g.Count() > 1).Select(g => $"duplicate {what}: {g.Key}");
}

public sealed record class SeedPermission(int PermissionID, string Name, Feature Feature);

public sealed record class SeedAccessLevel(int AccessLevelID, string Name, AccessLevel Level);

public sealed record class SeedGroup
{
    public required int GroupID { get; init; }
    public required string Name { get; init; }
    public bool IsActive { get; init; } = true;
    public bool IsAdministrator { get; init; }
    public IReadOnlyList<PermissionGrant> Permissions { get; init; } = [];
}

public sealed record class SeedUser
{
    public required int UserID { get; init; }
    public required string UserName { get; init; }
    public required string ClientId { get; init; }
    public required string ClientSecret { get; init; }
    public IReadOnlyList<int> Groups { get; init; } = [];
}

public sealed record class SeedSafe
{
    public required Guid Id { get; init; }
    public required string Name { get; init; }
    public string? Description { get; init; }
    public IReadOnlyList<SeedGrant> Grants { get; init; } = [];
    public IReadOnlyList<SeedSecret> Secrets { get; init; } = [];
}

public sealed record class SeedGrant
{
    public int? GroupId { get; init; }
    public int? UserId { get; init; }
    public required IReadOnlyList<SafeFlags> Flags { get; init; }
}

public sealed record class SeedSecret(Guid Id, string Title, string Text);
