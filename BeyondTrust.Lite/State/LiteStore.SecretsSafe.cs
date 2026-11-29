using Microsoft.EntityFrameworkCore;

namespace BeyondTrust.Lite.State;

public sealed partial class LiteStore
{
    private const int MaxNameLength = 256;

    // --- Safes ---

    public Outcome<IReadOnlyList<SafeResponse>> ListSafes(Caller caller)
    {
        lock (_gate)
        {
            using var db = Open();
            if (RequireFeature(db, caller, Feature.SecretsSafe, AccessLevel.Read) is { } refusal) return refusal;
            var visible = VisibleSafes(db, caller);
            IReadOnlyList<SafeResponse> safes =
                [.. db.Safes.Where(s => visible.Contains(s.Id)).AsEnumerable().OrderBy(s => s.Name).Select(ToResponse)];
            return Ok(safes);
        }
    }

    public Outcome<CreatedSafeResponse> CreateSafe(Caller caller, CreateSafeRequest request)
    {
        lock (_gate)
        {
            using var db = Open();
            if (RequireFeature(db, caller, Feature.SecretsSafe, AccessLevel.Full) is { } refusal) return refusal;
            if (ValidateName(request.Name, request.Description) is { } invalid) return invalid;

            var safe = new Safe
            {
                Id = Guid.NewGuid(),
                Name = request.Name!,
                Description = request.Description,
                Grants = [new SafeGrant { Id = Guid.NewGuid(), UserId = caller.UserId, Flags = SafeFlags.All }],
            };
            if (db.Safes.Any(s => s.NormalizedName == safe.NormalizedName))
                return new Conflict("Name already exists");

            db.Safes.Add(safe);
            db.SaveChanges();
            return Ok(new CreatedSafeResponse(safe.Id, safe.Name, safe.Description, IsFavorite: false, FlagNames(SafeFlags.All)));
        }
    }

    public Outcome<SafeResponse> GetSafe(Caller caller, Guid safeId)
    {
        lock (_gate)
        {
            using var db = Open();
            return FindSafe(db, caller, safeId, AccessLevel.Read, SafeFlags.Read) switch
            {
                Success<Safe> found => Ok(ToResponse(found.Value)),
                Refusal refusal => refusal,
                null => throw new InvalidOperationException(),
            };
        }
    }

    /// <summary>Deletes the safe; folders, secrets and grants are removed in cascade.</summary>
    public Outcome<Done> DeleteSafe(Caller caller, Guid safeId)
    {
        lock (_gate)
        {
            using var db = Open();
            switch (FindSafe(db, caller, safeId, AccessLevel.Full, SafeFlags.Manage))
            {
                case Refusal refusal:
                    return refusal;
                case Success<Safe> { Value: var safe }:
                    db.Safes.Remove(safe);
                    db.SaveChanges();
                    return Ok(Done.Instance);
                default:
                    throw new InvalidOperationException();
            }
        }
    }

    public Outcome<IReadOnlyList<SafePermissionResponse>> GetSafePermissions(Caller caller, Guid safeId)
    {
        lock (_gate)
        {
            using var db = Open();
            switch (FindSafe(db, caller, safeId, AccessLevel.Read, SafeFlags.Read))
            {
                case Refusal refusal:
                    return refusal;
                case Success<Safe> { Value: var safe }:
                    db.Entry(safe).Collection(s => s.Grants).Load();
                    return Ok(GrantsOf(safe));
                default:
                    throw new InvalidOperationException();
            }
        }
    }

    public Outcome<Done> AssignSafePermission(Caller caller, Guid safeId, AssignSafePermissionRequest request)
    {
        lock (_gate)
        {
            using var db = Open();
            if (FindSafe(db, caller, safeId, AccessLevel.Read, SafeFlags.Manage) is Refusal refusal) return refusal;

            if (request.PrincipalID is not { } principalId)
                return new Invalid("PrincipalID is required");
            if (request.PrincipalType is not (0 or 1))
                return new Invalid("PrincipalType is required: 0 for user, 1 for group");
            if (ParseFlags(request.PermissionFlags) is not { } flags)
                return new Invalid("PermissionFlags is not one of the documented combinations");

            int? userId = request.PrincipalType == 0 ? principalId : null;
            int? groupId = request.PrincipalType == 1 ? principalId : null;
            if (!db.Users.Any(u => u.Id == userId) && !db.Groups.Any(g => g.Id == groupId))
                return new NotFound("Principal not found");

            var grant = db.Grants.FirstOrDefault(g => g.SafeId == safeId && g.UserId == userId && g.GroupId == groupId);
            switch (grant, flags)
            {
                case (null, SafeFlags.None):
                    break;
                case (null, _):
                    db.Grants.Add(new SafeGrant
                    {
                        Id = Guid.NewGuid(),
                        SafeId = safeId,
                        UserId = userId,
                        GroupId = groupId,
                        Flags = flags,
                        ExpiresOn = request.ExpiresOn,
                    });
                    break;
                case (_, SafeFlags.None):
                    db.Grants.Remove(grant);
                    break;
                default:
                    grant.Flags = flags;
                    grant.ExpiresOn = request.ExpiresOn;
                    break;
            }

            db.SaveChanges();
            return Ok(Done.Instance);
        }
    }

    // --- Folders and secrets ---

    public Outcome<IReadOnlyList<FolderResponse>> ListFolders(Caller caller)
    {
        lock (_gate)
        {
            using var db = Open();
            if (RequireFeature(db, caller, Feature.SecretsSafe, AccessLevel.Read) is { } refusal) return refusal;
            var visible = VisibleSafes(db, caller);
            IReadOnlyList<FolderResponse> folders =
                [.. db.Folders.Where(f => visible.Contains(f.SafeId)).AsEnumerable().OrderBy(f => f.Name).Select(ToResponse)];
            return Ok(folders);
        }
    }

    public Outcome<FolderResponse> CreateFolder(Caller caller, CreateFolderRequest request)
    {
        lock (_gate)
        {
            using var db = Open();
            if (RequireFeature(db, caller, Feature.SecretsSafe, AccessLevel.Read) is { } refusal) return refusal;
            if (ValidateName(request.Name, request.Description) is { } invalid) return invalid;
            if (request.ParentId is not { } parentId)
                return new NotSimulated("A folder without ParentId (personal folder) is not simulated");
            if (SafeIdOf(db, parentId) is not { } safeId) return new NotFound("Parent folder not found");
            if (RequireSafe(db, caller, safeId, SafeFlags.Create) is { } forbidden) return forbidden;

            var folder = new Folder
            {
                Id = Guid.NewGuid(),
                SafeId = safeId,
                ParentId = parentId,
                Name = request.Name!,
                Description = request.Description,
            };
            if (db.Folders.Any(f => f.ParentId == parentId && f.NormalizedName == folder.NormalizedName))
                return new Invalid("Duplicate folder name");

            db.Folders.Add(folder);
            db.SaveChanges();
            return Ok(ToResponse(folder));
        }
    }

    public Outcome<SecretResponse> CreateSecret(Caller caller, Guid folderId, SecretKind kind, CreateSecretRequest request)
    {
        lock (_gate)
        {
            using var db = Open();
            if (RequireFeature(db, caller, Feature.SecretsSafe, AccessLevel.Read) is { } refusal) return refusal;
            if (SafeIdOf(db, folderId) is not { } safeId) return new NotFound("Folder not found");
            if (RequireSafe(db, caller, safeId, SafeFlags.Create) is { } forbidden) return forbidden;
            if (ValidateSecret(kind, request) is { } invalid) return invalid;

            var secret = new Secret
            {
                Id = Guid.NewGuid(),
                SafeId = safeId,
                FolderId = folderId,
                Kind = kind,
                Title = request.Title!,
                Value = (kind == SecretKind.Text ? request.Text : request.Password)!,
                Username = request.Username,
                Description = request.Description,
                Notes = request.Notes,
                CreatedBy = db.Users.Find(caller.UserId)!.UserName,
                CreatedOn = _time.GetUtcNow(),
                Owners = request.Owners is { Count: > 0 } owners
                    ? [.. owners.Select(o => new SecretOwner { UserId = o.UserId, GroupId = o.GroupId })]
                    : [new SecretOwner { UserId = caller.UserId }],
            };
            if (db.Secrets.Any(s => s.FolderId == folderId && s.NormalizedTitle == secret.NormalizedTitle))
                return new Conflict("Title already exists in this folder");

            db.Secrets.Add(secret);
            db.SaveChanges();

            // Creation returns the text, but not the password of a credential.
            return Ok(ToResponse(secret, FolderTree.Load(db, [safeId]), decrypt: kind == SecretKind.Text));
        }
    }

    public Outcome<IReadOnlyList<SecretResponse>> FindSecrets(Caller caller, SecretQuery query)
    {
        lock (_gate)
        {
            using var db = Open();
            if (RequireFeature(db, caller, Feature.SecretsSafe, AccessLevel.Read) is { } refusal) return refusal;

            var visible = VisibleSafes(db, caller);
            var title = query.Title is null ? null : Names.Normalize(query.Title);
            var path = query.Path is null ? null : Names.Normalize(query.Path.Trim(query.Separator).Replace(query.Separator, '/'));
            var folders = FolderTree.Load(db, visible);
            var found = db.Secrets.Include(s => s.Owners)
                .Where(s => visible.Contains(s.SafeId) && (title == null || s.NormalizedTitle == title))
                .ToList();
            IReadOnlyList<SecretResponse> secrets =
            [
                .. found
                    .Where(s => path is null || Names.Normalize(folders.PathOf(s.FolderId)) == path)
                    .OrderBy(s => s.Title)
                    .Skip(query.Offset)
                    .Take(query.Limit)
                    .Select(s => ToResponse(s, folders, query.Decrypt)),
            ];
            return Ok(secrets);
        }
    }

    /// <param name="requiredKind">Restricts to the kind; null accepts any.</param>
    public Outcome<SecretResponse> GetSecret(Caller caller, Guid secretId, SecretKind? requiredKind)
    {
        lock (_gate)
        {
            using var db = Open();
            if (RequireFeature(db, caller, Feature.SecretsSafe, AccessLevel.Read) is { } refusal) return refusal;
            var secret = db.Secrets.Include(s => s.Owners).FirstOrDefault(s => s.Id == secretId);
            if (secret is null || (requiredKind is { } kind && secret.Kind != kind))
                return new NotFound("Secret not found");
            if (RequireSafe(db, caller, secret.SafeId, SafeFlags.Read) is { } forbidden) return forbidden;

            // GET secrets/{id} is documented for credentials; the text only comes out through /text.
            var decrypt = secret.Kind == SecretKind.Credential || requiredKind == SecretKind.Text;
            return Ok(ToResponse(secret, FolderTree.Load(db, [secret.SafeId]), decrypt));
        }
    }

    // --- Support ---

    private List<Guid> VisibleSafes(LiteDbContext db, Caller caller) =>
        [.. EffectiveFlags(db, caller).Where(s => s.Value.HasFlag(SafeFlags.Read)).Select(s => s.Key)];

    private Outcome<Safe> FindSafe(LiteDbContext db, Caller caller, Guid safeId, AccessLevel level, SafeFlags flags)
    {
        if (RequireFeature(db, caller, Feature.SecretsSafe, level) is { } refusal) return refusal;
        if (db.Safes.Find(safeId) is not { } safe) return new NotFound("Safe not found");
        if (RequireSafe(db, caller, safeId, flags) is { } forbidden) return forbidden;
        return Ok(safe);
    }

    /// <summary>Safe that owns the folder; the id of the safe itself also works as the root folder.</summary>
    private static Guid? SafeIdOf(LiteDbContext db, Guid folderId) =>
        db.Safes.Any(s => s.Id == folderId) ? folderId : db.Folders.Find(folderId)?.SafeId;

    /// <summary>Safes and folders loaded once, to name the place of many secrets without a query for each.</summary>
    private sealed class FolderTree(Dictionary<Guid, string> safes, Dictionary<Guid, Folder> folders)
    {
        public static FolderTree Load(LiteDbContext db, List<Guid> safeIds) => new(
            db.Safes.Where(s => safeIds.Contains(s.Id)).ToDictionary(s => s.Id, s => s.Name),
            db.Folders.Where(f => safeIds.Contains(f.SafeId)).ToDictionary(f => f.Id));

        public string NameOf(Guid folderId) => folders.GetValueOrDefault(folderId)?.Name ?? safes[folderId];

        public string PathOf(Guid folderId) =>
            folders.TryGetValue(folderId, out var folder) ? $"{PathOf(folder.ParentId)}/{folder.Name}" : safes[folderId];
    }

    private static Invalid? ValidateName(string? name, string? description)
    {
        if (string.IsNullOrWhiteSpace(name) || name.Length > MaxNameLength) return new Invalid("Name is required (max 256)");
        if (description?.Length > MaxNameLength) return new Invalid("Description max length is 256");
        return null;
    }

    private static Refusal? ValidateSecret(SecretKind kind, CreateSecretRequest request)
    {
        if (string.IsNullOrWhiteSpace(request.Title) || request.Title.Length > MaxNameLength)
            return new Invalid("Title is required (max 256)");
        if (request.Description?.Length > MaxNameLength) return new Invalid("Description max length is 256");
        if (request.Notes?.Length > 4000) return new Invalid("Notes max length is 4000");
        if (request.Owners?.Any(o => o is null) == true) return new Invalid("Owners must not contain null");

        if (kind == SecretKind.Text)
        {
            return string.IsNullOrEmpty(request.Text) || request.Text.Length > 4096
                ? new Invalid("Text is required (max 4096)")
                : null;
        }

        if (string.IsNullOrWhiteSpace(request.Username) || request.Username.Length > MaxNameLength)
            return new Invalid("Username is required (max 256)");
        if (request.PasswordRuleID is not null) return new NotSimulated("PasswordRuleID is not simulated; send Password");
        return string.IsNullOrEmpty(request.Password) || request.Password.Length > 256
            ? new Invalid("Password is required (max 256)")
            : null;
    }

    /// <summary>
    /// Accepts <c>["Read", "Create"]</c> and <c>["Read, Create"]</c>. Only the documented combinations are valid:
    /// everything requires Read, and Manage requires all the others.
    /// </summary>
    private static SafeFlags? ParseFlags(IReadOnlyList<string>? names)
    {
        if (names is null) return null;

        var flags = SafeFlags.None;
        foreach (var name in names.SelectMany(n => (n ?? "").Split(',', StringSplitOptions.TrimEntries)))
        {
            if (!SafeFlagNames.TryGetValue(name, out var flag)) return null;
            flags |= flag;
        }

        if (flags.HasFlag(SafeFlags.Manage)) return flags == SafeFlags.All ? flags : null;
        return flags == SafeFlags.None || flags.HasFlag(SafeFlags.Read) ? flags : null;
    }

    private static readonly Dictionary<string, SafeFlags> SafeFlagNames =
        Enum.GetValues<SafeFlags>().Where(f => f != SafeFlags.All).ToDictionary(f => f.ToString(), StringComparer.OrdinalIgnoreCase);

    private static IReadOnlyList<string> FlagNames(SafeFlags flags) =>
        [.. SafeFlagNames.Where(f => f.Value != SafeFlags.None && flags.HasFlag(f.Value)).OrderBy(f => f.Value).Select(f => f.Key)];

    private static SafeResponse ToResponse(Safe safe) => new(safe.Id, safe.Name, safe.Description, IsFavorite: false);

    private static FolderResponse ToResponse(Folder folder) =>
        new(folder.Id, folder.Name, folder.Description, folder.ParentId, IsFavorite: false);

    private static IReadOnlyList<SafePermissionResponse> GrantsOf(Safe safe) =>
    [
        .. safe.Grants
            .OrderBy(g => g.GroupId)
            .ThenBy(g => g.UserId)
            .Select(g => new SafePermissionResponse(g.Id, safe.Id, g.GroupId, g.UserId, FlagNames(g.Flags), g.ExpiresOn)),
    ];

    private static SecretResponse ToResponse(Secret secret, FolderTree folders, bool decrypt) => new()
    {
        Id = secret.Id,
        Title = secret.Title,
        SecretType = secret.Kind.ToString(),
        FolderId = secret.FolderId,
        Folder = folders.NameOf(secret.FolderId),
        FolderPath = folders.PathOf(secret.FolderId),
        Username = secret.Username,
        Description = secret.Description,
        Notes = secret.Notes,
        Owners = [.. secret.Owners.OrderBy(o => o.Id).Select(o => new OwnerModel(o.UserId, o.GroupId))],
        CreatedBy = secret.CreatedBy,
        CreatedOn = secret.CreatedOn,
        ModifiedBy = secret.CreatedBy,
        ModifiedOn = secret.CreatedOn,
        Password = decrypt && secret.Kind == SecretKind.Credential ? secret.Value : null,
        Text = decrypt && secret.Kind == SecretKind.Text ? secret.Value : null,
    };
}
