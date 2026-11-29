using System.Net;
using static BeyondTrust.Contract.Tests.BtClient;

namespace BeyondTrust.Contract.Tests;

/// <summary>The vault has state: whatever the application created is still there after the Lite restarts.</summary>
public sealed class PersistenceTests(LiteApplication lite) : IAsyncLifetime
{
    private static readonly Guid CiAlpha = Guid.Parse("11111111-1111-1111-1111-111111111111");

    private readonly LiteInstance _instance = lite.Persistent;
    private BtClient _bt = lite.Persistent.Connect();

    public async ValueTask InitializeAsync() => await _bt.ResetAsync();

    public ValueTask DisposeAsync() => ValueTask.CompletedTask;

    private Task<string> Login(string profile) => _bt.LoginAsync(profile);

    /// <summary>The application lost its own database, but the safe is still in the vault and can be reused.</summary>
    [Fact]
    public async Task Safe_created_before_the_restart_is_found_and_reused()
    {
        var token = await Login("provisioner");
        var safeId = await _bt.NewSafe(token, "integration-x");
        await StatusAsync(HttpStatusCode.NoContent, _bt.Grant(token, safeId, groupId: 30, "Read"));
        var grants = (await _bt.Grants(token, safeId)).GetRawText();

        await RestartAsync();
        token = await Login("provisioner");

        var list = await JsonAsync(await _bt.Get(token, SafesPath), HttpStatusCode.OK);
        var found = Assert.Single(list.EnumerateArray());
        Assert.Equal("integration-x", found.GetProperty("Name").GetString());
        Assert.Equal(safeId, found.GetProperty("Id").GetGuid());

        await StatusAsync(HttpStatusCode.OK, _bt.Get(token, $"{SafesPath}/{safeId}"));
        Assert.Equal(grants, (await _bt.Grants(token, safeId)).GetRawText());
        await StatusAsync(HttpStatusCode.Conflict, _bt.CreateSafe(token, "integration-x"));
        await StatusAsync(HttpStatusCode.Conflict, _bt.CreateSafe(token, "INTEGRATION-X"));
        await StatusAsync(HttpStatusCode.Conflict, _bt.CreateSafe(token, "restricted")); // Invisible, but taken.

        // Reuse: the same safe accepts new grants.
        await StatusAsync(HttpStatusCode.NoContent, _bt.Grant(token, safeId, groupId: 20, "Read"));
        await StatusAsync(HttpStatusCode.OK, _bt.Get(await Login("operator"), $"{SafesPath}/{safeId}"));
    }

    [Fact]
    public async Task Secret_survives_the_restart()
    {
        var token = await Login("operator");
        var created = await JsonAsync(
            await _bt.SendAsync(HttpMethod.Post, $"/secrets-safe/folders/{CiAlpha}/secrets/text", token, new { Title = "sample", Text = "content" }),
            HttpStatusCode.Created);

        await RestartAsync();

        var read = await JsonAsync(
            await _bt.SendAsync(HttpMethod.Get, $"/secrets-safe/secrets/{created.GetProperty("Id").GetGuid()}/text", await Login("operator")),
            HttpStatusCode.OK);
        Assert.Equal("content", read.GetProperty("Text").GetString());
        Assert.Equal(created.GetProperty("CreatedOn").GetDateTimeOffset(), read.GetProperty("CreatedOn").GetDateTimeOffset());
    }

    [Fact]
    public async Task Credential_recycled_before_the_restart_still_authenticates()
    {
        var token = await Login("provisioner");
        var (userId, clientId, original) = await _bt.NewMember(token, "app-x", 30);
        var recycled = (await JsonAsync(await _bt.Post(token, $"{UsersPath}/{userId}/RecycleClientSecret"), HttpStatusCode.Created)).GetString()!;

        await RestartAsync();

        await StatusAsync(HttpStatusCode.Unauthorized, _bt.RequestTokenAsync(clientId, original));
        var member = await _bt.TokenAsync(clientId, recycled);
        await StatusAsync(HttpStatusCode.OK, _bt.Get(member, $"{SafesPath}/{CiAlpha}"));
    }

    [Fact]
    public async Task Token_is_valid_after_the_restart_until_it_expires()
    {
        var token = await Login("operator");

        await RestartAsync();

        await StatusAsync(HttpStatusCode.OK, _bt.Get(token, SafesPath));
        var expiresOn = DateTimeOffset.UtcNow.AddSeconds(2);
        ExpireTokens(expiresOn);
        await RefusedOnceExpiredAsync(HttpStatusCode.Unauthorized, expiresOn, () => _bt.Get(token, SafesPath));
    }

    [Fact]
    public async Task Expired_token_leaves_the_database_on_the_next_issue()
    {
        await Login("operator");
        ExpireTokens(DateTimeOffset.UtcNow);
        await Login("operator");
        Assert.Equal(1L, _instance.Scalar("SELECT count(*) FROM Tokens"));
    }

    [Fact]
    public async Task Sign_in_is_403_when_the_only_group_became_inactive()
    {
        var token = await Login("operator");
        _instance.Scalar("UPDATE Groups SET IsActive = 0 WHERE Id = 20");
        await StatusAsync(HttpStatusCode.Forbidden, _bt.SendAsync(HttpMethod.Post, "/auth/signappin", token));
    }

    [Fact]
    public async Task Ids_are_not_reused_after_delete_and_restart()
    {
        var token = await Login("provisioner");
        var userId = (await _bt.NewUser(token, "app-1")).GetProperty("UserID").GetInt32();
        var groupId = await _bt.NewGroup(token, "group-1");
        Assert.Equal((1000, 1000), (userId, groupId));
        await StatusAsync(HttpStatusCode.OK, _bt.Delete(token, $"{UsersPath}/{userId}"));
        await StatusAsync(HttpStatusCode.OK, _bt.Delete(token, $"{GroupsPath}/{groupId}"));

        await RestartAsync();

        token = await Login("provisioner");
        Assert.Equal(1001, (await _bt.NewUser(token, "app-1")).GetProperty("UserID").GetInt32());
        Assert.Equal(1001, await _bt.NewGroup(token, "group-1"));
    }

    [Fact]
    public async Task Deleting_a_group_cascades_to_memberships_and_grants()
    {
        var token = await Login("provisioner");
        var safeId = await _bt.NewSafe(token, "cascade");
        var groupId = await _bt.NewGroup(token, "group");
        var (userId, _, _) = await _bt.NewMember(token, "app", groupId, groupId);
        await StatusAsync(HttpStatusCode.NoContent, _bt.Grant(token, safeId, groupId, "Read"));

        await StatusAsync(HttpStatusCode.OK, _bt.Delete(token, $"{GroupsPath}/{groupId}"));

        Assert.Equal(0L, _instance.Scalar($"SELECT count(*) FROM Memberships WHERE GroupId = {groupId}"));
        Assert.Equal(0L, _instance.Scalar($"SELECT count(*) FROM SafeGrants WHERE GroupId = {groupId}"));
        await StatusAsync(HttpStatusCode.OK, _bt.Get(token, $"{UsersPath}/{userId}"));
    }

    [Fact]
    public async Task Deleting_a_safe_deletes_its_content()
    {
        var token = await Login("provisioner");
        var safeId = await _bt.NewSafe(token, "cascade");
        var folder = await JsonAsync(
            await _bt.SendAsync(HttpMethod.Post, "/secrets-safe/folders", token, new { Name = "app", ParentId = safeId }), HttpStatusCode.Created);
        await StatusAsync(HttpStatusCode.Created, _bt.SendAsync(
            HttpMethod.Post, $"/secrets-safe/folders/{folder.GetProperty("Id").GetGuid()}/secrets/text", token, new { Title = "x", Text = "y" }));

        await StatusAsync(HttpStatusCode.NoContent, _bt.Delete(token, $"{SafesPath}/{safeId}"));

        Assert.Equal(0L, _instance.Scalar("SELECT count(*) FROM Folders"));
        Assert.Equal(1L, _instance.Scalar("SELECT count(*) FROM Secrets")); // Only the seed one.
        Assert.Equal(0L, _instance.Scalar("SELECT count(*) FROM SecretOwners"));
    }

    [Fact]
    public async Task Seed_is_not_reapplied_on_restart()
    {
        await StatusAsync(HttpStatusCode.OK, _bt.Delete(await Login("provisioner"), $"{UsersPath}/102"));

        await RestartAsync();

        await StatusAsync(HttpStatusCode.Unauthorized, _bt.RequestTokenAsync("lite-readonly", "lite-secret-readonly"));
        await StatusAsync(HttpStatusCode.NotFound, _bt.Get(await Login("provisioner"), $"{UsersPath}/102"));
    }

    [Fact]
    public async Task Reset_after_the_restart_goes_back_to_the_seed_and_the_initial_ids()
    {
        var token = await Login("provisioner");
        await _bt.NewSafe(token, "gone");
        await _bt.NewUser(token, "app-1");
        await StatusAsync(HttpStatusCode.OK, _bt.Delete(token, $"{UsersPath}/102"));

        await RestartAsync();
        await _bt.ResetAsync();

        await StatusAsync(HttpStatusCode.Unauthorized, _bt.Get(token, SafesPath));
        token = await Login("provisioner");
        Assert.Empty((await JsonAsync(await _bt.Get(token, SafesPath), HttpStatusCode.OK)).EnumerateArray());
        await StatusAsync(HttpStatusCode.OK, _bt.Get(token, $"{UsersPath}/102"));
        Assert.Equal(1000, (await _bt.NewUser(token, "app-1")).GetProperty("UserID").GetInt32());
    }

    private async Task RestartAsync() => _bt = await _instance.RestartAsync();

    private void ExpireTokens(DateTimeOffset expiresOn) => _instance.Scalar($"UPDATE Tokens SET ExpiresOn = {expiresOn.UtcTicks}");
}
