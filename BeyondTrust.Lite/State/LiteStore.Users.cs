using Microsoft.EntityFrameworkCore;

namespace BeyondTrust.Lite.State;

public sealed partial class LiteStore
{
    public Outcome<UserResponse> CreateUser(Caller caller, CreateUserRequest request)
    {
        lock (_gate)
        {
            using var db = Open();
            if (RequireFeature(db, caller, Feature.UserAccountsManagement, AccessLevel.Full) is { } refusal) return refusal;
            if (request.UserType != "Application")
                return new NotSimulated($"UserType '{request.UserType}' is not simulated; only Application is");
            if (string.IsNullOrWhiteSpace(request.UserName) || request.UserName.Length > 128)
                return new Invalid("UserName is required (max 128)");
            if (request.AccessPolicyID is not > 0)
                return new Invalid("AccessPolicyID is required for application users");

            var user = new AppUser
            {
                UserName = request.UserName,
                ClientId = Guid.NewGuid().ToString("N"),
                ClientSecret = NewSecret(),
                AccessPolicyId = request.AccessPolicyID.Value,
            };
            if (db.Users.Any(u => u.NormalizedUserName == user.NormalizedUserName))
                return new Conflict("Username already exists");

            db.Users.Add(user);
            db.SaveChanges();
            return Ok(ToResponse(user) with { ClientSecret = user.ClientSecret });
        }
    }

    public Outcome<UserResponse> GetUser(Caller caller, int userId)
    {
        lock (_gate)
        {
            using var db = Open();
            if (RequireFeature(db, caller, Feature.UserAccountsManagement, AccessLevel.Read) is { } refusal) return refusal;
            return db.Users.Find(userId) is { } user ? Ok(ToResponse(user)) : new NotFound("User not found");
        }
    }

    /// <summary>The user's tokens, memberships and grants are removed in cascade.</summary>
    public Outcome<Done> DeleteUser(Caller caller, int userId)
    {
        lock (_gate)
        {
            using var db = Open();
            if (RequireFeature(db, caller, Feature.UserAccountsManagement, AccessLevel.Full) is { } refusal) return refusal;
            if (db.Users.Find(userId) is not { } user) return new NotFound("User not found");

            db.Users.Remove(user);
            db.SaveChanges();
            return Ok(Done.Instance);
        }
    }

    /// <summary>Replaces the secret at once. Tokens already issued stay valid until they expire.</summary>
    public Outcome<string> RecycleClientSecret(Caller caller, int userId)
    {
        lock (_gate)
        {
            using var db = Open();
            if (RequireFeature(db, caller, Feature.UserAccountsManagement, AccessLevel.Full) is { } refusal) return refusal;
            if (db.Users.Find(userId) is not { } user) return new NotFound("User not found");

            user.ClientSecret = NewSecret();
            db.SaveChanges();
            return Ok(user.ClientSecret);
        }
    }

    public Outcome<IReadOnlyList<GroupResponse>> GetUserGroups(Caller caller, int userId)
    {
        lock (_gate)
        {
            using var db = Open();
            if (RequireFeature(db, caller, Feature.UserAccountsManagement, AccessLevel.Read) is { } refusal) return refusal;
            if (db.Users.Include(u => u.Groups).FirstOrDefault(u => u.Id == userId) is not { } user)
                return new NotFound("User not found");

            IReadOnlyList<GroupResponse> groups = [.. user.Groups.OrderBy(g => g.Id).Select(ToResponse)];
            return Ok(groups);
        }
    }

    public Outcome<GroupResponse> AddUserToGroup(Caller caller, int userId, int groupId)
    {
        lock (_gate)
        {
            using var db = Open();
            if (RequireFeature(db, caller, Feature.UserAccountsManagement, AccessLevel.Full) is { } refusal) return refusal;
            if (db.Users.Include(u => u.Groups).FirstOrDefault(u => u.Id == userId) is not { } user)
                return new NotFound("User not found");
            if (db.Groups.Find(groupId) is not { } group) return new NotFound("User group not found");

            if (!user.Groups.Contains(group)) user.Groups.Add(group);
            db.SaveChanges();
            return Ok(ToResponse(group));
        }
    }

    public Outcome<GroupResponse> CreateGroup(Caller caller, CreateGroupRequest request)
    {
        lock (_gate)
        {
            using var db = Open();
            if (RequireFeature(db, caller, Feature.UserAccountsManagement, AccessLevel.Full) is { } refusal) return refusal;
            if (request.GroupType != "BeyondInsight")
                return new NotSimulated($"GroupType '{request.GroupType}' is not simulated; only BeyondInsight is");
            if (string.IsNullOrWhiteSpace(request.GroupName) || request.GroupName.Length > 200)
                return new Invalid("groupName is required (max 200)");

            var group = new UserGroup
            {
                Name = request.GroupName,
                Description = request.Description,
                IsActive = request.IsActive ?? true,
            };
            if (db.Groups.Any(g => g.NormalizedName == group.NormalizedName))
                return new Conflict("User group name already exists");

            var permissions = request.Permissions ?? [];
            if (ValidatePermissions(permissions) is { } invalid) return invalid;

            Apply(group, permissions);
            if (HasFeature(group, Feature.SecretsSafe, AccessLevel.Read) && !IsAdministrator(db, caller))
                return new Forbidden("Creating a group with Secrets Safe enabled requires an administrator");

            db.Groups.Add(group);
            db.SaveChanges();
            return Ok(ToResponse(group));
        }
    }

    public Outcome<GroupResponse> GetGroup(Caller caller, int groupId)
    {
        lock (_gate)
        {
            using var db = Open();
            if (RequireFeature(db, caller, Feature.UserAccountsManagement, AccessLevel.Read) is { } refusal) return refusal;
            return db.Groups.Find(groupId) is { } group ? Ok(ToResponse(group)) : new NotFound("User group not found");
        }
    }

    /// <summary>The group's memberships, permissions and grants are removed in cascade.</summary>
    public Outcome<Done> DeleteGroup(Caller caller, int groupId)
    {
        lock (_gate)
        {
            using var db = Open();
            if (RequireFeature(db, caller, Feature.UserAccountsManagement, AccessLevel.Full) is { } refusal) return refusal;
            if (FindGroup(db, groupId) is not { } group) return new NotFound("User group not found");
            if (HasFeature(group, Feature.SecretsSafe, AccessLevel.Read) && !IsAdministrator(db, caller))
                return new Forbidden("Deleting a group with Secrets Safe enabled requires an administrator");
            if (db.Secrets.Any(s => s.Owners.Any(o => o.GroupId == groupId)))
                return new Invalid("User group has associated secrets");

            db.Groups.Remove(group);
            db.SaveChanges();
            return Ok(Done.Instance);
        }
    }

    public Outcome<IReadOnlyList<PermissionGrant>> GetGroupPermissions(Caller caller, int groupId)
    {
        lock (_gate)
        {
            using var db = Open();
            if (RequireFeature(db, caller, Feature.UserAccountsManagement, AccessLevel.Read) is { } refusal) return refusal;
            return FindGroup(db, groupId) is { } group ? Ok(PermissionsOf(group)) : new NotFound("User group not found");
        }
    }

    public Outcome<Done> SetGroupPermissions(Caller caller, int groupId, IReadOnlyList<PermissionGrant> permissions)
    {
        lock (_gate)
        {
            using var db = Open();
            if (RequireFeature(db, caller, Feature.UserAccountsManagement, AccessLevel.Full) is { } refusal) return refusal;
            if (FindGroup(db, groupId) is not { } group) return new NotFound("User group not found");
            if (ValidatePermissions(permissions) is { } invalid) return invalid;

            Apply(group, permissions);
            db.SaveChanges();
            return Ok(Done.Instance);
        }
    }

    private static UserGroup? FindGroup(LiteDbContext db, int groupId) =>
        db.Groups.Include(g => g.Permissions).FirstOrDefault(g => g.Id == groupId);

    private Invalid? ValidatePermissions(IReadOnlyList<PermissionGrant> permissions)
    {
        foreach (var (permissionId, levelId) in permissions)
        {
            if (!_catalog.HasPermission(permissionId))
                return new Invalid($"Invalid permission configuration: PermissionID {permissionId} is not in the seed catalog");
            if (!_catalog.HasAccessLevel(levelId))
                return new Invalid($"Invalid permission configuration: AccessLevelID {levelId} is not in the seed catalog");
        }

        return null;
    }

    private static void Apply(UserGroup group, IReadOnlyList<PermissionGrant> permissions)
    {
        foreach (var (permissionId, levelId) in permissions)
        {
            if (group.Permissions.Find(p => p.PermissionId == permissionId) is { } current) current.AccessLevelId = levelId;
            else group.Permissions.Add(new GroupPermission { PermissionId = permissionId, AccessLevelId = levelId });
        }
    }

    private static IReadOnlyList<PermissionGrant> PermissionsOf(UserGroup group) =>
        [.. group.Permissions.OrderBy(p => p.PermissionId).Select(p => new PermissionGrant(p.PermissionId, p.AccessLevelId))];

    private static UserResponse ToResponse(AppUser user) => new()
    {
        UserID = user.Id,
        UserName = user.UserName,
        ClientID = user.ClientId,
        AccessPolicyID = user.AccessPolicyId,
    };

    private static GroupResponse ToResponse(UserGroup group) => new()
    {
        GroupID = group.Id,
        Name = group.Name,
        Description = group.Description,
        IsActive = group.IsActive,
    };
}
