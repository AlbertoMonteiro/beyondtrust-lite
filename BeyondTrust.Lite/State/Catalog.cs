namespace BeyondTrust.Lite.State;

/// <summary>Meaning of the PermissionIDs and AccessLevelIDs, always taken from the current seed file.</summary>
public sealed class Catalog(SeedData seed)
{
    private readonly Dictionary<int, Feature> _features = seed.Permissions.ToDictionary(p => p.PermissionID, p => p.Feature);
    private readonly Dictionary<int, AccessLevel> _levels = seed.AccessLevels.ToDictionary(l => l.AccessLevelID, l => l.Level);

    public bool HasPermission(int permissionId) => _features.ContainsKey(permissionId);

    public bool HasAccessLevel(int accessLevelId) => _levels.ContainsKey(accessLevelId);

    public bool Grants(GroupPermission permission, Feature feature, AccessLevel level) =>
        _features.TryGetValue(permission.PermissionId, out var granted) && granted == feature
        && _levels.GetValueOrDefault(permission.AccessLevelId) >= level;
}
