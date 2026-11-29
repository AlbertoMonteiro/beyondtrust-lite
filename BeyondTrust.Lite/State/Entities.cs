namespace BeyondTrust.Lite.State;

public enum Feature { UserAccountsManagement, SecretsSafe }

public enum AccessLevel { None, Read, Full }

[Flags]
public enum SafeFlags
{
    None = 0,
    Read = 1,
    Create = 2,
    Edit = 4,
    Delete = 8,
    Share = 16,
    Manage = 32,
    All = Read | Create | Edit | Delete | Share | Manage,
}

public enum SecretKind { Credential, Text }

public readonly record struct PermissionGrant(int PermissionID, int AccessLevelID);

/// <summary>
/// Names are unique regardless of case. SQLite's NOCASE only covers ASCII, so the normalized form has its own
/// column.
/// </summary>
public static class Names
{
    public static string Normalize(string name) => name.ToUpperInvariant();
}

public sealed class AppUser
{
    public int Id { get; init; }

    public required string UserName
    {
        get;
        init
        {
            field = value;
            NormalizedUserName = Names.Normalize(value);
        }
    }

    public string NormalizedUserName { get; private set; } = "";
    public required string ClientId { get; init; }
    public required string ClientSecret { get; set; }
    public int AccessPolicyId { get; init; } = 1;
    public List<UserGroup> Groups { get; init; } = [];
}

public sealed class UserGroup
{
    public int Id { get; init; }

    public required string Name
    {
        get;
        init
        {
            field = value;
            NormalizedName = Names.Normalize(value);
        }
    }

    public string NormalizedName { get; private set; } = "";
    public string? Description { get; init; }
    public bool IsActive { get; init; } = true;
    public bool IsAdministrator { get; init; }
    public List<GroupPermission> Permissions { get; init; } = [];
}

public sealed class GroupPermission
{
    public int GroupId { get; init; }
    public required int PermissionId { get; init; }
    public required int AccessLevelId { get; set; }
}

public sealed class Safe
{
    public required Guid Id { get; init; }

    public required string Name
    {
        get;
        init
        {
            field = value;
            NormalizedName = Names.Normalize(value);
        }
    }

    public string NormalizedName { get; private set; } = "";
    public string? Description { get; init; }
    public List<SafeGrant> Grants { get; init; } = [];
}

/// <summary>Permission of a user or a group (never both) on a safe.</summary>
public sealed class SafeGrant
{
    public required Guid Id { get; init; }
    public Guid SafeId { get; init; }
    public int? UserId { get; init; }
    public int? GroupId { get; init; }
    public required SafeFlags Flags { get; set; }
    public DateTimeOffset? ExpiresOn { get; set; }
}

/// <summary>Folder inside a safe. The safe itself is the root, so <c>ParentId</c> may be the safe id.</summary>
public sealed class Folder
{
    public required Guid Id { get; init; }
    public required Guid SafeId { get; init; }
    public required Guid ParentId { get; init; }

    public required string Name
    {
        get;
        init
        {
            field = value;
            NormalizedName = Names.Normalize(value);
        }
    }

    public string NormalizedName { get; private set; } = "";
    public string? Description { get; init; }
}

/// <summary><c>FolderId</c> may be the safe id, which is the root folder.</summary>
public sealed class Secret
{
    public required Guid Id { get; init; }
    public required Guid SafeId { get; init; }
    public required Guid FolderId { get; init; }
    public required SecretKind Kind { get; init; }

    public required string Title
    {
        get;
        init
        {
            field = value;
            NormalizedTitle = Names.Normalize(value);
        }
    }

    public string NormalizedTitle { get; private set; } = "";
    public required string Value { get; init; }
    public string? Username { get; init; }
    public string? Description { get; init; }
    public string? Notes { get; init; }
    public required string CreatedBy { get; init; }
    public required DateTimeOffset CreatedOn { get; init; }
    public List<SecretOwner> Owners { get; init; } = [];
}

/// <summary>The API accepts owners that do not exist, so the ids are not foreign keys.</summary>
public sealed class SecretOwner
{
    public int Id { get; init; }
    public Guid SecretId { get; init; }
    public int? UserId { get; init; }
    public int? GroupId { get; init; }
}

public sealed class AccessToken
{
    public required string Token { get; init; }
    public required int UserId { get; init; }
    public required DateTimeOffset ExpiresOn { get; init; }
}
