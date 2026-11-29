using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using static BeyondTrust.Contract.Tests.BtClient;

namespace BeyondTrust.Contract.Tests;

/// <summary>Behavior that depends on the seed or only exists in the Lite.</summary>
[Collection(nameof(LiteApplication.Shared))]
public sealed class LiteTests(LiteApplication lite) : IAsyncLifetime
{
    private static readonly Guid CiAlpha = Guid.Parse("11111111-1111-1111-1111-111111111111");
    private static readonly Guid CiBeta = Guid.Parse("22222222-2222-2222-2222-222222222222");
    private static readonly Guid Restricted = Guid.Parse("33333333-3333-3333-3333-333333333333");
    private const string SeedSecret = "/secrets-safe/secrets/aaaaaaaa-0000-0000-0000-000000000001/text";
    private const int Readers = 30;

    private readonly BtClient _bt = lite.Shared.Connect();

    public async ValueTask InitializeAsync() => await _bt.ResetAsync();

    public ValueTask DisposeAsync() => ValueTask.CompletedTask;

    private Task<string> Login(string profile) => _bt.LoginAsync(profile);

    // --- Profiles ---

    [Fact]
    public Task Client_without_group_does_not_authenticate() =>
        StatusAsync(HttpStatusCode.Unauthorized, _bt.RequestTokenAsync("lite-no-group", "lite-secret-no-group"));

    [Fact]
    public async Task Operator_only_sees_ci_safes_and_does_not_manage_users()
    {
        var token = await Login("operator");
        var safes = await JsonAsync(await _bt.Get(token, SafesPath), HttpStatusCode.OK);
        Assert.Equal(["ci-alpha", "ci-beta"], safes.EnumerateArray().Select(s => s.GetProperty("Name").GetString()));

        await StatusAsync(HttpStatusCode.Forbidden, _bt.Get(token, $"{SafesPath}/{Restricted}"));
        await StatusAsync(HttpStatusCode.Forbidden, _bt.Get(token, $"{UsersPath}/100"));
        await StatusAsync(HttpStatusCode.Forbidden, _bt.Delete(token, $"{SafesPath}/{CiAlpha}"));
        await StatusAsync(HttpStatusCode.Forbidden, _bt.Grant(token, CiAlpha, Readers, "Read"));
    }

    [Fact]
    public async Task Readonly_reads_but_does_not_write()
    {
        var token = await Login("readonly");
        await StatusAsync(HttpStatusCode.OK, _bt.SendAsync(HttpMethod.Get, SeedSecret, token));
        await StatusAsync(HttpStatusCode.Forbidden, NewSecret(token, CiAlpha, "x"));
        await StatusAsync(HttpStatusCode.Forbidden, NewFolder(token, CiAlpha, "x"));
        await StatusAsync(HttpStatusCode.Forbidden, _bt.CreateSafe(token, "new"));
    }

    [Fact]
    public async Task Administrator_has_no_access_to_a_safe_without_an_explicit_grant()
    {
        var token = await Login("provisioner");
        await StatusAsync(HttpStatusCode.Forbidden, _bt.Get(token, $"{SafesPath}/{Restricted}"));
        await StatusAsync(HttpStatusCode.Forbidden, _bt.Get(token, $"{SafesPath}/{CiAlpha}/safe-permissions"));
        await StatusAsync(HttpStatusCode.Forbidden, _bt.SendAsync(HttpMethod.Get, SeedSecret, token));
    }

    /// <summary>Safe names are unique across the whole vault, including the safes the caller cannot list.</summary>
    [Fact]
    public async Task Creating_a_safe_with_the_name_of_an_invisible_one_is_409()
    {
        var token = await Login("provisioner");
        var safes = await JsonAsync(await _bt.Get(token, SafesPath), HttpStatusCode.OK);
        Assert.Empty(safes.EnumerateArray());
        await StatusAsync(HttpStatusCode.Conflict, _bt.CreateSafe(token, "restricted"));
    }

    [Fact]
    public async Task Names_conflict_regardless_of_case_even_outside_ascii()
    {
        var token = await Login("provisioner");
        var safeId = await _bt.NewSafe(token, "café");
        await StatusAsync(HttpStatusCode.Conflict, _bt.CreateSafe(token, "CAFÉ"));

        await StatusAsync(HttpStatusCode.Created, NewFolder(token, safeId, "é"));
        await StatusAsync(HttpStatusCode.BadRequest, NewFolder(token, safeId, "É"));
        await StatusAsync(HttpStatusCode.Created, NewSecret(token, safeId, "é"));
        await StatusAsync(HttpStatusCode.Conflict, NewSecret(token, safeId, "É"));
    }

    [Fact]
    public async Task Folders_and_secrets_of_invisible_safes_are_not_listed()
    {
        var owner = await Login("operator");
        await StatusAsync(HttpStatusCode.Created, NewFolder(owner, CiAlpha, "visible"));
        await StatusAsync(HttpStatusCode.Created, NewFolder(owner, CiBeta, "invisible"));
        await StatusAsync(HttpStatusCode.Created, NewSecret(owner, CiBeta, "invisible"));

        var reader = await Login("readonly");
        Assert.Equal(["visible"], await Values("/secrets-safe/folders", reader, "Name"));
        Assert.Equal(["demo-text"], await Values("/secrets-safe/secrets", reader, "Title"));
        Assert.Equal(["demo-text", "invisible"], await Values("/secrets-safe/secrets", owner, "Title"));
    }

    [Fact]
    public async Task Secret_path_follows_nested_folders()
    {
        var token = await Login("operator");
        var parent = await JsonAsync(await NewFolder(token, CiAlpha, "a"), HttpStatusCode.Created);
        var child = await JsonAsync(await NewFolder(token, parent.GetProperty("Id").GetGuid(), "b"), HttpStatusCode.Created);

        var secret = await JsonAsync(await NewSecret(token, child.GetProperty("Id").GetGuid(), "deep"), HttpStatusCode.Created);

        Assert.Equal("ci-alpha/a/b", secret.GetProperty("FolderPath").GetString());
        Assert.Equal("b", secret.GetProperty("Folder").GetString());
        Assert.Equal(["deep"], await Values("/secrets-safe/secrets?Path=CI-ALPHA\\a\\b&Separator=\\", token, "Title"));
        Assert.Equal(["demo-text"], await Values("/secrets-safe/secrets?Path=ci-alpha", token, "Title"));
    }

    [Fact]
    public async Task Secret_keeps_its_owners()
    {
        var token = await Login("operator");
        var own = await JsonAsync(await NewSecret(token, CiAlpha, "own"), HttpStatusCode.Created);
        Assert.Equal(101, Assert.Single(own.GetProperty("Owners").EnumerateArray()).GetProperty("UserId").GetInt32());

        var shared = await JsonAsync(await NewSecret(token, CiAlpha, "shared", new { GroupId = Readers }), HttpStatusCode.Created);
        Assert.Equal(Readers, Assert.Single(shared.GetProperty("Owners").EnumerateArray()).GetProperty("GroupId").GetInt32());
    }

    [Fact]
    public async Task Null_owner_is_400() =>
        await ErrorAsync(HttpStatusCode.BadRequest, NewSecret(await Login("operator"), CiAlpha, "x", owner: null, withOwners: true));

    // --- Groups ---

    [Fact]
    public async Task Inactive_group_neither_authenticates_nor_grants_features()
    {
        var token = await Login("provisioner");
        var inactive = await _bt.NewGroup(token, "inactive", isActive: false);
        await StatusAsync(HttpStatusCode.NoContent, _bt.SetGroupPermission(token, inactive, permissionId: 1, levelId: 2));

        var only = await _bt.NewMember(token, "only-inactive", inactive);
        await StatusAsync(HttpStatusCode.Unauthorized, _bt.RequestTokenAsync(only.ClientId, only.ClientSecret));

        var both = await _bt.NewMember(token, "both", inactive, Readers);
        var member = await _bt.TokenAsync(both.ClientId, both.ClientSecret);
        await StatusAsync(HttpStatusCode.Forbidden, _bt.Get(member, $"{UsersPath}/100"));
    }

    [Fact]
    public async Task Inactive_group_does_not_grant_access_to_a_safe()
    {
        var token = await Login("provisioner");
        var safeId = await _bt.NewSafe(token, "new");
        var inactive = await _bt.NewGroup(token, "inactive", isActive: false);
        await StatusAsync(HttpStatusCode.NoContent, _bt.Grant(token, safeId, inactive, "Read"));
        var both = await _bt.NewMember(token, "both", inactive, Readers);

        var member = await _bt.TokenAsync(both.ClientId, both.ClientSecret);
        await StatusAsync(HttpStatusCode.Forbidden, _bt.Get(member, $"{SafesPath}/{safeId}"));
    }

    [Fact]
    public async Task Groups_with_secrets_safe_require_an_administrator()
    {
        var token = await Login("provisioner");
        var managers = await _bt.NewGroup(token, "managers");
        await StatusAsync(HttpStatusCode.NoContent, _bt.SetGroupPermission(token, managers, permissionId: 1, levelId: 2));
        var (_, clientId, clientSecret) = await _bt.NewMember(token, "manager", managers);
        var manager = await _bt.TokenAsync(clientId, clientSecret);

        var withSecretsSafe = new
        {
            groupName = "readers-2",
            groupType = "BeyondInsight",
            Permissions = new[] { new { PermissionID = 2, AccessLevelID = 1 } },
        };
        await StatusAsync(HttpStatusCode.Forbidden, _bt.Post(manager, GroupsPath, withSecretsSafe));
        await StatusAsync(HttpStatusCode.Forbidden, _bt.Delete(manager, $"{GroupsPath}/{Readers}"));
        await StatusAsync(HttpStatusCode.OK, _bt.Delete(manager, $"{GroupsPath}/{await _bt.NewGroup(manager, "plain")}"));

        await StatusAsync(HttpStatusCode.Created, _bt.Post(token, GroupsPath, withSecretsSafe));
        await StatusAsync(HttpStatusCode.OK, _bt.Delete(token, $"{GroupsPath}/{Readers}"));
    }

    [Fact]
    public async Task Group_that_owns_secrets_is_not_deleted()
    {
        var token = await Login("provisioner");
        var groupId = await _bt.NewGroup(token, "owners");
        await StatusAsync(HttpStatusCode.Created, NewSecret(await Login("operator"), CiAlpha, "owned", new { GroupId = groupId }));

        await ErrorAsync(HttpStatusCode.BadRequest, _bt.Delete(token, $"{GroupsPath}/{groupId}"));
        await StatusAsync(HttpStatusCode.OK, _bt.Get(token, $"{GroupsPath}/{groupId}"));
    }

    [Fact]
    public async Task Group_permission_can_be_changed()
    {
        var token = await Login("provisioner");
        await StatusAsync(HttpStatusCode.NoContent, _bt.SetGroupPermission(token, Readers, permissionId: 2, levelId: 2));
        var permission = Assert.Single(
            (await JsonAsync(await _bt.Get(token, $"{GroupsPath}/{Readers}/permissions"), HttpStatusCode.OK)).EnumerateArray());
        Assert.Equal(2, permission.GetProperty("AccessLevelID").GetInt32());
    }

    [Fact]
    public async Task Permission_outside_the_catalog_is_400()
    {
        var token = await Login("provisioner");
        Assert.Contains("999", await ErrorAsync(HttpStatusCode.BadRequest, _bt.SetGroupPermission(token, Readers, 999, 1)));
        Assert.Contains("998", await ErrorAsync(HttpStatusCode.BadRequest, _bt.SetGroupPermission(token, Readers, 1, 998)));
    }

    // --- Safe permissions ---

    [Theory]
    [InlineData(HttpStatusCode.NoContent, "Read")]
    [InlineData(HttpStatusCode.NoContent, "Read, Create")]
    [InlineData(HttpStatusCode.NoContent, "Read,Create,Edit,Delete,Share,Manage")]
    [InlineData(HttpStatusCode.NoContent, "None")]
    [InlineData(HttpStatusCode.BadRequest, "Create")]
    [InlineData(HttpStatusCode.BadRequest, "Read,Manage")]
    [InlineData(HttpStatusCode.BadRequest, "Invented")]
    [InlineData(HttpStatusCode.BadRequest, "All")]
    public async Task Flags_follow_the_documented_combinations(HttpStatusCode expected, string flags)
    {
        var token = await Login("provisioner");
        await StatusAsync(expected, _bt.Grant(token, await _bt.NewSafe(token, "new"), Readers, flags));
    }

    [Fact]
    public async Task Assigning_again_replaces_the_grant_and_none_removes_it()
    {
        var token = await Login("provisioner");
        var safeId = await _bt.NewSafe(token, "new");
        var expiresOn = DateTimeOffset.UtcNow.AddMinutes(5);

        await StatusAsync(HttpStatusCode.NoContent, _bt.Grant(token, safeId, Readers, "Read"));
        var first = await GrantOfReaders(token, safeId);
        await StatusAsync(HttpStatusCode.NoContent, _bt.Grant(token, safeId, Readers, "Read,Create", expiresOn));
        var second = await GrantOfReaders(token, safeId);

        Assert.Equal(JsonValueKind.Null, first!.Value.GetProperty("ExpiresOn").ValueKind);
        Assert.Equal(first.Value.GetProperty("Id").GetGuid(), second!.Value.GetProperty("Id").GetGuid());
        Assert.Equal(["Read", "Create"], second.Value.GetProperty("PermissionFlags").EnumerateArray().Select(f => f.GetString()));
        Assert.Equal(expiresOn, second.Value.GetProperty("ExpiresOn").GetDateTimeOffset());

        await StatusAsync(HttpStatusCode.NoContent, _bt.Grant(token, safeId, Readers, "None"));
        Assert.Null(await GrantOfReaders(token, safeId));
        await StatusAsync(HttpStatusCode.Forbidden, _bt.Get(await Login("readonly"), $"{SafesPath}/{safeId}"));
    }

    [Fact]
    public async Task Expired_grant_is_no_longer_valid()
    {
        var token = await Login("provisioner");
        var safeId = await _bt.NewSafe(token, "new");
        var reader = await Login("readonly");
        await StatusAsync(HttpStatusCode.NoContent, _bt.Grant(token, safeId, Readers, "Read", DateTimeOffset.UtcNow.AddMinutes(5)));
        await StatusAsync(HttpStatusCode.OK, _bt.Get(reader, $"{SafesPath}/{safeId}"));

        var expiresOn = DateTimeOffset.UtcNow.AddSeconds(2);
        await StatusAsync(HttpStatusCode.NoContent, _bt.Grant(token, safeId, Readers, "Read", expiresOn));
        await RefusedOnceExpiredAsync(HttpStatusCode.Forbidden, expiresOn, () => _bt.Get(reader, $"{SafesPath}/{safeId}"));
    }

    // --- Session ---

    [Fact]
    public async Task Token_expires()
    {
        var bt = await lite.Rent().StartAsync(("Lite__TokenLifetimeSeconds", "2"));
        var requestedOn = DateTimeOffset.UtcNow;
        var token = await bt.LoginAsync("operator");
        await RefusedOnceExpiredAsync(HttpStatusCode.Unauthorized, requestedOn.AddSeconds(2), () => bt.Get(token, SafesPath));
    }

    [Fact]
    public async Task Token_lasts_an_hour_by_default()
    {
        var requestedOn = DateTimeOffset.UtcNow;
        var json = await JsonAsync(await _bt.RequestTokenAsync("lite-operator", "lite-secret-operator"), HttpStatusCode.OK);
        Assert.Equal(3600, json.GetProperty("expires_in").GetInt32());

        var expiresOn = new DateTimeOffset((long)lite.Shared.Scalar("SELECT ExpiresOn FROM Tokens")!, TimeSpan.Zero);
        Assert.InRange(expiresOn, requestedOn.AddHours(1), DateTimeOffset.UtcNow.AddHours(1));
    }

    [Fact]
    public async Task Signout_invalidates_the_token()
    {
        var token = await Login("operator");
        var me = await JsonAsync(await _bt.SendAsync(HttpMethod.Post, "/Auth/SignAppin", token), HttpStatusCode.OK);
        Assert.Equal(101, me.GetProperty("UserId").GetInt32());

        await StatusAsync(HttpStatusCode.OK, _bt.SendAsync(HttpMethod.Post, "/Auth/Signout", token));
        await StatusAsync(HttpStatusCode.Unauthorized, _bt.Get(token, SafesPath));
    }

    [Fact]
    public async Task Malformed_multipart_on_token_is_400()
    {
        var content = new ByteArrayContent([1, 2, 3]);
        content.Headers.ContentType = MediaTypeHeaderValue.Parse("multipart/form-data");
        await ErrorAsync(HttpStatusCode.BadRequest, _bt.Http.PostAsync($"{Base}/auth/connect/token", content, Ct));
    }

    // --- Framework errors ---

    [Fact]
    public Task Without_token_it_is_401_even_with_an_invalid_body() =>
        StatusAsync(HttpStatusCode.Unauthorized, _bt.Http.PostAsync($"{Base}/users", Json("{"), Ct));

    [Fact]
    public async Task Body_that_is_not_json_is_415_and_not_501() =>
        await ErrorAsync(HttpStatusCode.UnsupportedMediaType, _bt.Post(await Login("provisioner"), SafesPath, new StringContent("x")));

    [Theory]
    [InlineData("{")]
    [InlineData("null")]
    public async Task Invalid_body_is_400_with_a_json_string(string body) =>
        await ErrorAsync(HttpStatusCode.BadRequest, _bt.Post(await Login("provisioner"), SafesPath, Json(body)));

    [Fact]
    public async Task Invalid_parameter_is_400_with_a_json_string() =>
        await ErrorAsync(HttpStatusCode.BadRequest, _bt.SendAsync(HttpMethod.Get, "/secrets-safe/secrets?limit=abc", await Login("operator")));

    // --- Outside the contract ---

    [Theory]
    [InlineData("PUT", "/users/100")]
    [InlineData("GET", "/users")]
    [InlineData("GET", "/secrets-safe/safes/safe-permissions")]
    [InlineData("GET", "/ManagedAccounts")]
    public async Task Unmapped_call_is_501(string method, string path)
    {
        var token = await Login("provisioner");
        await ErrorAsync(HttpStatusCode.NotImplemented, _bt.SendAsync(new HttpMethod(method), path, token));
        var line = await lite.Shared.LogLineAsync($"Call not simulated: {method} {Base}{path}.");
        Assert.Contains("\"LogLevel\":\"Warning\"", line);
    }

    [Fact]
    public async Task Filter_not_simulated_is_501() => await ErrorAsync(
        HttpStatusCode.NotImplemented,
        _bt.SendAsync(HttpMethod.Get, "/secrets-safe/secrets?AfterDate=2026-01-01", await Login("operator")));

    // --- Faults ---

    [Theory]
    [InlineData(401)]
    [InlineData(403)]
    [InlineData(429)]
    [InlineData(500)]
    [InlineData(503)]
    public async Task Scheduled_fault_only_hits_the_requested_count(int status)
    {
        var token = await Login("operator");
        await AddFault(new { path = "/Secrets-Safe/*", status, count = 2 });

        await StatusAsync((HttpStatusCode)status, _bt.Get(token, SafesPath));
        await StatusAsync((HttpStatusCode)status, _bt.Get(token, SafesPath));
        await StatusAsync(HttpStatusCode.OK, _bt.Get(token, SafesPath));
    }

    [Fact]
    public async Task Fault_by_header()
    {
        var token = await Login("operator");
        await StatusAsync(HttpStatusCode.ServiceUnavailable,
            _bt.SendAsync(HttpMethod.Get, "/secrets-safe/safes", token, headers: ("X-Lite-Fault", "503")));
        await StatusAsync(HttpStatusCode.BadRequest,
            _bt.SendAsync(HttpMethod.Get, "/secrets-safe/safes", token, headers: ("X-Lite-Fault", "abc")));
    }

    [Fact]
    public async Task Delay_causes_a_client_timeout()
    {
        await AddFault(new { path = "/Auth/connect/token", delayMs = 30_000 });
        var impatient = lite.Shared.Connect();
        impatient.Http.Timeout = TimeSpan.FromMilliseconds(300);
        await Assert.ThrowsAsync<TaskCanceledException>(() => impatient.RequestTokenAsync("lite-operator", "lite-secret-operator"));
    }

    /// <summary>The write is applied, but the client gets an error.</summary>
    [Fact]
    public async Task Fault_after_processing_keeps_the_write()
    {
        var token = await Login("provisioner");
        await AddFault(new { path = "/secrets-safe/safes", method = "POST", status = 503, afterProcessing = true });

        await StatusAsync(HttpStatusCode.ServiceUnavailable, _bt.CreateSafe(token, "lost-answer"));
        Assert.Equal(["lost-answer"], await Values("/secrets-safe/safes", token, "Name"));
    }

    [Fact]
    public async Task Delay_after_processing_keeps_the_response()
    {
        var token = await Login("provisioner");
        await AddFault(new { path = "/secrets-safe/safes", method = "POST", delayMs = 1, count = 2, afterProcessing = true });

        var safe = await JsonAsync(await _bt.CreateSafe(token, "slow"), HttpStatusCode.Created);
        Assert.Equal("slow", safe.GetProperty("Name").GetString());

        // A refused request keeps its single error body too.
        Assert.Contains("Name is required", await ErrorAsync(HttpStatusCode.BadRequest, _bt.CreateSafe(token, "")));
    }

    [Fact]
    public Task Invalid_fault_is_refused() =>
        StatusAsync(HttpStatusCode.BadRequest, _bt.Http.PostAsJsonAsync("/_lite/faults", new { path = "*", status = 200 }, Ct));

    // --- Administration ---

    [Fact]
    public async Task Reset_goes_back_to_the_seed_and_clears_faults_and_tokens()
    {
        var token = await Login("provisioner");
        await _bt.NewSafe(token, "new");
        await AddFault(new { path = "*", status = 500, count = 10 });

        await StatusAsync(HttpStatusCode.NoContent, _bt.Http.PostAsync("/_lite/reset", null, Ct));

        await StatusAsync(HttpStatusCode.Unauthorized, _bt.Get(token, SafesPath));
        Assert.Equal(3, (await State()).GetProperty("Safes").GetArrayLength());
    }

    [Fact]
    public async Task State_masks_secrets_by_default()
    {
        var text = (await State()).GetRawText();
        Assert.DoesNotContain("lite-secret-", text);
        Assert.DoesNotContain("lite-synthetic-value", text);
    }

    // --- Safety guard ---

    [Fact]
    public async Task Does_not_start_in_production_even_with_the_flag() => Assert.Contains(
        "does not start in Production",
        await lite.Rent().RefuseAsync(("ASPNETCORE_ENVIRONMENT", "Production"), ("Lite__AllowKubernetes", "true")));

    [Fact]
    public async Task Kubernetes_requires_the_flag()
    {
        var instance = lite.Rent();
        (string, string) kubernetes = ("KUBERNETES_SERVICE_HOST", "10.0.0.1");
        Assert.Contains("detected Kubernetes", await instance.RefuseAsync(kubernetes, ("Lite__AllowKubernetes", "false")));
        await instance.StartAsync(kubernetes, ("Lite__AllowKubernetes", "true"));
    }

    private static StringContent Json(string text) => new(text, Encoding.UTF8, "application/json");

    private Task<HttpResponseMessage> NewFolder(string token, Guid parentId, string name) =>
        _bt.SendAsync(HttpMethod.Post, "/secrets-safe/folders", token, new { Name = name, ParentId = parentId });

    private Task<HttpResponseMessage> NewSecret(string token, Guid folderId, string title, object? owner = null, bool withOwners = false) =>
        _bt.SendAsync(HttpMethod.Post, $"/secrets-safe/folders/{folderId}/secrets/text", token,
            new { Title = title, Text = "content", Owners = owner is null && !withOwners ? null : new[] { owner } });

    private async Task<IEnumerable<string?>> Values(string path, string token, string property) =>
        (await JsonAsync(await _bt.SendAsync(HttpMethod.Get, path, token), HttpStatusCode.OK))
            .EnumerateArray().Select(e => e.GetProperty(property).GetString());

    private async Task<JsonElement?> GrantOfReaders(string token, Guid safeId) => (await _bt.Grants(token, safeId)).EnumerateArray()
        .Where(g => g.GetProperty("GroupId") is { ValueKind: JsonValueKind.Number } id && id.GetInt32() == Readers)
        .Select(g => (JsonElement?)g).SingleOrDefault();

    private Task AddFault(object fault) => StatusAsync(HttpStatusCode.NoContent, _bt.Http.PostAsJsonAsync("/_lite/faults", fault, Ct));

    private async Task<JsonElement> State() => await JsonAsync(await _bt.Http.GetAsync("/_lite/state", Ct), HttpStatusCode.OK);
}
