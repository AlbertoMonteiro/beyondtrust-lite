using BeyondTrust.Lite.State;

namespace BeyondTrust.Lite.Endpoints;

public static class SecretsSafeEndpoints
{
    public static void MapSecretsSafe(this IEndpointRouteBuilder api)
    {
        var safes = api.MapGroup("/secrets-safe/safes").WithTags("Safes");
        safes.MapGet("", (Caller caller, LiteStore store) => store.ListSafes(caller).ToOk())
            .Describe<IReadOnlyList<SafeResponse>>("Lists the safes the caller can read", 200, 403);
        safes.MapPost("", (CreateSafeRequest body, Caller caller, LiteStore store) => store.CreateSafe(caller, body).ToCreated())
            .Describe<CreatedSafeResponse>("Creates a safe", 201, 400, 403, 409)
            .WithBodyExample("""{ "Name": "my-safe", "Description": "My safe" }""");
        safes.MapGet("/{safeId:guid}", (Guid safeId, Caller caller, LiteStore store) => store.GetSafe(caller, safeId).ToOk())
            .Describe<SafeResponse>("Gets a safe", 200, 403, 404);
        safes.MapDelete("/{safeId:guid}", (Guid safeId, Caller caller, LiteStore store) => store.DeleteSafe(caller, safeId).ToNoContent())
            .Describe("Deletes a safe and its content", 204, 403, 404);
        safes.MapGet("/{safeId:guid}/safe-permissions",
            (Guid safeId, Caller caller, LiteStore store) => store.GetSafePermissions(caller, safeId).ToOk())
            .Describe<IReadOnlyList<SafePermissionResponse>>("Lists the grants of a safe", 200, 403, 404);
        safes.MapPut("/{safeId:guid}/safe-permissions",
            (Guid safeId, AssignSafePermissionRequest body, Caller caller, LiteStore store) =>
                store.AssignSafePermission(caller, safeId, body).ToNoContent())
            .Describe("Grants a safe to a user (PrincipalType 0) or a group (1)", 204, 400, 403, 404)
            .WithBodyExample("""{ "PrincipalType": 1, "PrincipalID": 30, "PermissionFlags": ["Read"] }""");

        var folders = api.MapGroup("/secrets-safe/folders").WithTags("Folders and secrets");
        folders.MapGet("", (HttpRequest request, Caller caller, LiteStore store) =>
            UnsupportedQuery(request) ?? store.ListFolders(caller).ToOk())
            .Describe<IReadOnlyList<FolderResponse>>("Lists the folders the caller can read", 200, 403, 501);
        folders.MapPost("", (CreateFolderRequest body, Caller caller, LiteStore store) => store.CreateFolder(caller, body).ToCreated())
            .Describe<FolderResponse>("Creates a folder in a safe or in another folder", 201, 400, 403, 404, 501)
            .WithBodyExample("""{ "Name": "my-folder", "ParentId": "11111111-1111-1111-1111-111111111111" }""");
        folders.MapPost("/{folderId:guid}/secrets",
            (Guid folderId, CreateSecretRequest body, Caller caller, LiteStore store) =>
                store.CreateSecret(caller, folderId, SecretKind.Credential, body).ToCreated())
            .Describe<SecretResponse>("Creates a credential secret", 201, 400, 403, 404, 409, 501)
            .WithBodyExample("""{ "Title": "my-credential", "Username": "app", "Password": "synthetic" }""");
        folders.MapPost("/{folderId:guid}/secrets/text",
            (Guid folderId, CreateSecretRequest body, Caller caller, LiteStore store) =>
                store.CreateSecret(caller, folderId, SecretKind.Text, body).ToCreated())
            .Describe<SecretResponse>("Creates a text secret", 201, 400, 403, 404, 409, 501)
            .WithBodyExample("""{ "Title": "my-text", "Text": "synthetic" }""");

        var secrets = api.MapGroup("/secrets-safe/secrets").WithTags("Folders and secrets");
        secrets.MapGet("", FindSecrets)
            .Describe<IReadOnlyList<SecretResponse>>("Finds secrets", 200, 400, 403, 501).WithPascalCaseQuery();
        secrets.MapGet("/{secretId:guid}",
            (Guid secretId, Caller caller, LiteStore store) => store.GetSecret(caller, secretId, requiredKind: null).ToOk())
            .Describe<SecretResponse>("Gets a secret", 200, 403, 404);
        secrets.MapGet("/{secretId:guid}/text",
            (Guid secretId, Caller caller, LiteStore store) => store.GetSecret(caller, secretId, SecretKind.Text).ToOk())
            .Describe<SecretResponse>("Gets a text secret", 200, 403, 404);
    }

    private static IResult FindSecrets(
        HttpRequest request, Caller caller, LiteStore store,
        string? path, string? title, string? separator, int? limit, int? offset, bool? decrypt)
    {
        if (UnsupportedQuery(request, "path", "title", "separator", "limit", "offset", "decrypt") is { } unsupported)
            return unsupported;
        if (separator is not (null or { Length: 1 }) || limit < 0 || offset < 0)
            return new Invalid("Invalid query parameters").ToResult();

        var query = new SecretQuery(path, title, separator?[0] ?? '/', limit ?? 1000, offset ?? 0, decrypt ?? false);
        return store.FindSecrets(caller, query).ToOk();
    }

    /// <summary>Silently ignoring a filter would return wrong data; better to point out what is not simulated.</summary>
    private static IResult? UnsupportedQuery(HttpRequest request, params ReadOnlySpan<string> supported)
    {
        foreach (var name in request.Query.Keys)
        {
            if (!supported.Contains(name, StringComparer.OrdinalIgnoreCase) && !name.Equals("version", StringComparison.OrdinalIgnoreCase))
                return new NotSimulated($"Query string '{name}' is not simulated on {request.Path}").ToResult();
        }

        return null;
    }
}
