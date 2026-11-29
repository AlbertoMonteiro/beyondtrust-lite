using System.Net;
using System.Text.Json;
using static BeyondTrust.Contract.Tests.BtClient;

namespace BeyondTrust.Contract.Tests;

/// <summary>
/// Written once, they run against both targets: <c>BT_TARGET=lite</c> (default) or <c>BT_TARGET=real</c>.
/// If a test passes on the Lite and fails on the real target, the Lite is wrong.
/// </summary>
[Collection(nameof(LiteApplication.Shared))]
public sealed class ContractTests : IAsyncLifetime
{
    private readonly bool _real = LiteApplication.IsReal;
    private readonly BtClient _bt;
    private readonly string _clientId = "lite-provisioner";
    private readonly string _clientSecret = "lite-secret-provisioner";
    private readonly string _suffix = Guid.NewGuid().ToString("N")[..8];
    private readonly Stack<Func<Task<HttpResponseMessage>>> _cleanup = [];
    private string _token = "";

    public ContractTests(LiteApplication lite)
    {
        if (_real)
        {
            _clientId = Required("BT_CLIENT_ID");
            _clientSecret = Required("BT_CLIENT_SECRET");
            _bt = new BtClient(new HttpClient { BaseAddress = new Uri(Required("BT_BASE_URL")) });
        }
        else
        {
            _bt = lite.Shared.Connect();
        }
    }

    public async ValueTask InitializeAsync()
    {
        if (!_real) await _bt.ResetAsync();
        _token = await _bt.TokenAsync(_clientId, _clientSecret);
    }

    public async ValueTask DisposeAsync()
    {
        while (_cleanup.TryPop(out var undo)) (await undo()).Dispose();
    }

    [Fact]
    public async Task Token_has_the_oauth_format()
    {
        using var response = await _bt.RequestTokenAsync(_clientId, _clientSecret);
        var json = await JsonAsync(response, HttpStatusCode.OK);

        Assert.Equal("Bearer", json.GetProperty("token_type").GetString());
        Assert.True(json.GetProperty("expires_in").GetInt32() > 0);
    }

    [Fact]
    public Task Invalid_token_is_401() =>
        StatusAsync(HttpStatusCode.Unauthorized, _bt.Get("invalid-token", SafesPath));

    [Fact]
    public Task Invalid_credential_is_401() =>
        StatusAsync(HttpStatusCode.Unauthorized, _bt.RequestTokenAsync(_clientId, "wrong"));

    [Fact]
    public async Task Created_safe_is_in_the_complete_list_and_can_be_read()
    {
        var (id, name) = await CreateSafeAsync();

        var list = await JsonAsync(await _bt.Get(_token, SafesPath), HttpStatusCode.OK);
        Assert.Contains(list.EnumerateArray(), s => s.GetProperty("Id").GetGuid() == id && s.GetProperty("Name").GetString() == name);

        var safe = await JsonAsync(await _bt.Get(_token, $"{SafesPath}/{id}"), HttpStatusCode.OK);
        Assert.Equal(name, safe.GetProperty("Name").GetString());
    }

    [Fact]
    public async Task Duplicate_safe_is_409()
    {
        var (_, name) = await CreateSafeAsync();
        await StatusAsync(HttpStatusCode.Conflict, _bt.CreateSafe(_token, name));
    }

    [Fact]
    public Task Safe_with_a_long_description_is_400() => StatusAsync(
        HttpStatusCode.BadRequest,
        _bt.Post(_token, SafesPath, new { Name = $"ci-{_suffix}", Description = new string('x', 257) }));

    [Fact]
    public Task Unknown_safe_is_404() => StatusAsync(HttpStatusCode.NotFound, _bt.Get(_token, $"{SafesPath}/{Guid.NewGuid()}"));

    [Fact]
    public async Task Deleted_safe_no_longer_exists()
    {
        var (id, _) = await CreateSafeAsync();
        await StatusAsync(HttpStatusCode.NoContent, _bt.Delete(_token, $"{SafesPath}/{id}"));
        await StatusAsync(HttpStatusCode.NotFound, _bt.Get(_token, $"{SafesPath}/{id}"));
    }

    [Fact]
    public async Task Text_secret_is_created_and_read()
    {
        var (safeId, safeName) = await CreateSafeAsync();
        var folder = await JsonAsync(
            await _bt.SendAsync(HttpMethod.Post, "/secrets-safe/folders", _token, new { Name = "app", ParentId = safeId }),
            HttpStatusCode.Created);
        var folderId = folder.GetProperty("Id").GetGuid();

        var created = await JsonAsync(
            await _bt.SendAsync(HttpMethod.Post, $"/secrets-safe/folders/{folderId}/secrets/text", _token, new { Title = "sample", Text = "content" }),
            HttpStatusCode.Created);
        var secretId = created.GetProperty("Id").GetGuid();

        var read = await JsonAsync(await _bt.SendAsync(HttpMethod.Get, $"/secrets-safe/secrets/{secretId}/text", _token), HttpStatusCode.OK);
        Assert.Equal("content", read.GetProperty("Text").GetString());

        var found = await JsonAsync(
            await _bt.SendAsync(HttpMethod.Get, $"/secrets-safe/secrets?Path={safeName}/app&Title=sample", _token), HttpStatusCode.OK);
        Assert.Equal(secretId, Assert.Single(found.EnumerateArray()).GetProperty("Id").GetGuid());
    }

    [Fact]
    public async Task Credential_secret_returns_the_password_only_when_read()
    {
        var (safeId, _) = await CreateSafeAsync();
        var created = await JsonAsync(
            await _bt.SendAsync(HttpMethod.Post, $"/secrets-safe/folders/{safeId}/secrets", _token,
                new { Title = "login", Username = "svc", Password = "lite-synthetic-value" }),
            HttpStatusCode.Created);
        Assert.False(created.TryGetProperty("Password", out _));

        var read = await JsonAsync(
            await _bt.SendAsync(HttpMethod.Get, $"/secrets-safe/secrets/{created.GetProperty("Id").GetGuid()}", _token), HttpStatusCode.OK);
        Assert.Equal("lite-synthetic-value", read.GetProperty("Password").GetString());
    }

    /// <summary>From an empty group to a working credential that only reads one safe.</summary>
    [Fact]
    public async Task New_credential_works_and_is_limited_to_its_grants()
    {
        // Changes users and groups: on the real target only with explicit permission, never on a production tenant.
        Assert.SkipWhen(
            _real && Environment.GetEnvironmentVariable("BT_ALLOW_PROVISIONING") != "true",
            "BT_ALLOW_PROVISIONING=true is required to create users and groups on the real target.");
        var permissionId = _real ? int.Parse(Required("BT_SECRETS_SAFE_PERMISSION_ID")) : 2;
        var readLevelId = _real ? int.Parse(Required("BT_READ_ACCESS_LEVEL_ID")) : 1;
        var accessPolicyId = _real ? int.Parse(Required("BT_ACCESS_POLICY_ID")) : 1;

        var (safeId, _) = await CreateSafeAsync();

        var groupId = await _bt.NewGroup(_token, $"ci-grp-{_suffix}");
        _cleanup.Push(() => _bt.CleanUp(_token, $"{GroupsPath}/{groupId}"));
        await StatusAsync(HttpStatusCode.OK, _bt.Get(_token, $"{GroupsPath}/{groupId}"));

        await StatusAsync(HttpStatusCode.NoContent, _bt.SetGroupPermission(_token, groupId, permissionId, readLevelId));
        var grants = await JsonAsync(await _bt.Get(_token, $"{GroupsPath}/{groupId}/permissions"), HttpStatusCode.OK);
        Assert.Contains(grants.EnumerateArray(), g =>
            g.GetProperty("PermissionID").GetInt32() == permissionId && g.GetProperty("AccessLevelID").GetInt32() == readLevelId);

        var userBody = new { UserType = "Application", UserName = $"ci-app-{_suffix}", AccessPolicyID = accessPolicyId };
        var user = await JsonAsync(await _bt.Post(_token, UsersPath, userBody), HttpStatusCode.Created);
        var userId = user.GetProperty("UserID").GetInt32();
        _cleanup.Push(() => _bt.CleanUp(_token, $"{UsersPath}/{userId}"));
        await StatusAsync(HttpStatusCode.Conflict, _bt.Post(_token, UsersPath, userBody));

        var metadata = await JsonAsync(await _bt.Get(_token, $"{UsersPath}/{userId}"), HttpStatusCode.OK);
        var clientId = metadata.GetProperty("ClientID").GetString()!;

        var secret = (await JsonAsync(await _bt.Post(_token, $"{UsersPath}/{userId}/RecycleClientSecret"), HttpStatusCode.Created)).GetString()!;
        await StatusAsync(HttpStatusCode.Unauthorized, _bt.RequestTokenAsync(clientId, secret)); // Still without a group.

        await StatusAsync(HttpStatusCode.Created, _bt.Post(_token, $"{UsersPath}/{userId}/usergroups/{groupId}"));
        var memberships = await JsonAsync(await _bt.Get(_token, $"{UsersPath}/{userId}/usergroups"), HttpStatusCode.OK);
        Assert.Equal(groupId, Assert.Single(memberships.EnumerateArray()).GetProperty("GroupID").GetInt32());

        await StatusAsync(HttpStatusCode.NoContent, _bt.Grant(_token, safeId, groupId, "Read"));
        var grant = Assert.Single((await _bt.Grants(_token, safeId)).EnumerateArray(), g => IsGroup(g, groupId));
        Assert.Equal("Read", Assert.Single(grant.GetProperty("PermissionFlags").EnumerateArray()).GetString());

        var member = await _bt.TokenAsync(clientId, secret);
        await StatusAsync(HttpStatusCode.OK, _bt.Get(member, $"{SafesPath}/{safeId}"));
        await StatusAsync(HttpStatusCode.Forbidden, _bt.Delete(member, $"{SafesPath}/{safeId}"));
        await StatusAsync(HttpStatusCode.Forbidden, _bt.CreateSafe(member, $"ci-x-{_suffix}"));
        await StatusAsync(HttpStatusCode.Forbidden, _bt.Get(member, $"{UsersPath}/{userId}"));
        await StatusAsync(HttpStatusCode.Forbidden, _bt.Post(member, $"{UsersPath}/{userId}/RecycleClientSecret"));

        // Recycled secret: the previous one stops working at once.
        var recycled = (await JsonAsync(await _bt.Post(_token, $"{UsersPath}/{userId}/RecycleClientSecret"), HttpStatusCode.Created)).GetString()!;
        await StatusAsync(HttpStatusCode.Unauthorized, _bt.RequestTokenAsync(clientId, secret));
        await StatusAsync(HttpStatusCode.OK, _bt.RequestTokenAsync(clientId, recycled));

        await StatusAsync(HttpStatusCode.OK, _bt.Delete(_token, $"{UsersPath}/{userId}"));
        await StatusAsync(HttpStatusCode.NotFound, _bt.Get(_token, $"{UsersPath}/{userId}"));
        await StatusAsync(HttpStatusCode.Unauthorized, _bt.RequestTokenAsync(clientId, recycled));
        await StatusAsync(HttpStatusCode.OK, _bt.Delete(_token, $"{GroupsPath}/{groupId}"));
        await StatusAsync(HttpStatusCode.NotFound, _bt.Get(_token, $"{GroupsPath}/{groupId}"));
    }

    private static bool IsGroup(JsonElement grant, int groupId) =>
        grant.GetProperty("GroupId") is { ValueKind: JsonValueKind.Number } id && id.GetInt32() == groupId;

    private async Task<(Guid Id, string Name)> CreateSafeAsync()
    {
        var name = $"ci-contract-{_suffix}";
        var id = await _bt.NewSafe(_token, name);
        _cleanup.Push(() => _bt.CleanUp(_token, $"{SafesPath}/{id}"));
        return (id, name);
    }

    private static string Required(string name) =>
        Environment.GetEnvironmentVariable(name) is { Length: > 0 } value
            ? value
            : throw new InvalidOperationException($"BT_TARGET=real requires the variable {name}.");
}
