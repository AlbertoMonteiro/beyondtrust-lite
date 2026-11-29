using System.Text.Json.Serialization;
using BeyondTrust.Lite.State;

namespace BeyondTrust.Lite;

// Names follow the casing of the public API v3 (serialized without a naming policy).

public sealed record class TokenResponse(
    [property: JsonPropertyName("access_token")] string AccessToken,
    [property: JsonPropertyName("expires_in")] int ExpiresIn,
    [property: JsonPropertyName("token_type")] string TokenType,
    [property: JsonPropertyName("scope")] string Scope);

public sealed record class SignedInUser(int UserId, string? SID, string? EmailAddress, string UserName, string Name);

public sealed record class CreateUserRequest(string? UserType, string? UserName, int? AccessPolicyID);

public sealed record class UserResponse
{
    public required int UserID { get; init; }
    public required string UserName { get; init; }
    public string UserType { get; } = "Application";
    public required string ClientID { get; init; }

    /// <summary>Only filled in on creation; reads return null.</summary>
    public string? ClientSecret { get; init; }
    public required int AccessPolicyID { get; init; }
    public string? DomainName { get; init; }
    public string? DistinguishedName { get; init; }
    public string? FirstName { get; init; }
    public string? LastName { get; init; }
    public string? EmailAddress { get; init; }
    public bool IsActive { get; init; } = true;
    public bool IsQuarantined { get; init; }
    public DateTimeOffset? LastLoginDate { get; init; }
}

public sealed record class CreateGroupRequest
{
    public string? GroupName { get; init; }
    public string? GroupType { get; init; }
    public string? Description { get; init; }
    public bool? IsActive { get; init; }
    public IReadOnlyList<PermissionGrant>? Permissions { get; init; }
}

public sealed record class GroupResponse
{
    public required int GroupID { get; init; }
    public required string Name { get; init; }
    public string GroupType { get; } = "BeyondInsight";
    public string? Description { get; init; }
    public string? DistinguishedName { get; init; }
    public string? BaseDistinguishedName { get; init; }
    public string? AccountAttribute { get; init; }
    public string? MembershipAttribute { get; init; }
    public bool ExcludedFromGlobalSync { get; init; }
    public bool OverrideGlobalSyncSettings { get; init; }
    public required bool IsActive { get; init; }
}

public sealed record class CreateSafeRequest(string? Name, string? Description);

public sealed record class SafeResponse(Guid Id, string Name, string? Description, bool IsFavorite);

public sealed record class CreatedSafeResponse(
    Guid Id, string Name, string? Description, bool IsFavorite, IReadOnlyList<string> PermissionFlags);

public sealed record class AssignSafePermissionRequest
{
    public int? PrincipalType { get; init; }
    public int? PrincipalID { get; init; }
    public IReadOnlyList<string>? PermissionFlags { get; init; }
    public DateTimeOffset? ExpiresOn { get; init; }
}

/// <remarks>In the real API, <c>FolderId</c> carries the safe id.</remarks>
public sealed record class SafePermissionResponse(
    Guid Id, Guid FolderId, int? GroupId, int? UserId, IReadOnlyList<string> PermissionFlags, DateTimeOffset? ExpiresOn);

public sealed record class CreateFolderRequest(string? Name, string? Description, Guid? ParentId);

public sealed record class FolderResponse(Guid Id, string Name, string? Description, Guid ParentId, bool IsFavorite);

public sealed record class OwnerModel(int? UserId, int? GroupId);

/// <summary>Combines the creation bodies of credential and text secrets.</summary>
public sealed record class CreateSecretRequest
{
    public string? Title { get; init; }
    public string? Description { get; init; }
    public string? Notes { get; init; }
    public string? Username { get; init; }
    public string? Password { get; init; }
    public int? PasswordRuleID { get; init; }
    public string? Text { get; init; }
    public IReadOnlyList<OwnerModel>? Owners { get; init; }
}

public sealed record class SecretResponse
{
    public required Guid Id { get; init; }
    public required string Title { get; init; }
    public required string SecretType { get; init; }
    public required Guid FolderId { get; init; }
    public required string Folder { get; init; }
    public required string FolderPath { get; init; }
    public string? Username { get; init; }
    public string? Description { get; init; }
    public string? Notes { get; init; }
    public required IReadOnlyList<OwnerModel> Owners { get; init; }
    public required string CreatedBy { get; init; }
    public required DateTimeOffset CreatedOn { get; init; }
    public required string ModifiedBy { get; init; }
    public required DateTimeOffset ModifiedOn { get; init; }
    public bool IsFavorite { get; init; }

    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? Password { get; init; }

    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? Text { get; init; }
}

public sealed record class SecretQuery(string? Path, string? Title, char Separator, int Limit, int Offset, bool Decrypt);
