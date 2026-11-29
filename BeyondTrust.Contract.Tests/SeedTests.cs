using System.Buffers.Binary;
using System.Net;
using System.Text.Json.Nodes;
using static BeyondTrust.Contract.Tests.BtClient;

namespace BeyondTrust.Contract.Tests;

/// <summary>Creation of the database, reset and custom seeds. Each test has its own instance.</summary>
public sealed class SeedTests(LiteApplication lite)
{
    private readonly LiteInstance _instance = lite.Rent();

    [Fact]
    public async Task Reset_reads_the_seed_and_its_catalog_again()
    {
        var bt = await _instance.StartAsync(_instance.WriteSeed(_ => { }));
        var before = await bt.LoginAsync("provisioner");
        await StatusAsync(HttpStatusCode.BadRequest, bt.SetGroupPermission(before, 30, 42, 1));

        _instance.WriteSeed(s =>
        {
            s["Safes"]![0]!["Name"] = "renamed";
            s["Permissions"]!.AsArray().Add(new JsonObject
            {
                ["PermissionID"] = 42, ["Name"] = "Extra", ["Feature"] = "SecretsSafe",
            });
        });
        await bt.ResetAsync();

        await StatusAsync(HttpStatusCode.NoContent, bt.SetGroupPermission(await bt.LoginAsync("provisioner"), 30, 42, 1));
        var safes = await JsonAsync(await bt.Get(await bt.LoginAsync("readonly"), SafesPath), HttpStatusCode.OK);
        Assert.Equal("renamed", Assert.Single(safes.EnumerateArray()).GetProperty("Name").GetString());
    }

    [Fact]
    public async Task Reset_with_an_invalid_seed_explains_and_changes_nothing()
    {
        var bt = await _instance.StartAsync(_instance.WriteSeed(_ => { }));
        var token = await bt.LoginAsync("provisioner");
        var safeId = await bt.NewSafe(token, "kept");
        _instance.WriteSeed(s => s["Safes"]![1]!["Name"] = "CI-ALPHA");

        Assert.Contains("duplicate safe name", await FailedReset(bt));
        await StatusAsync(HttpStatusCode.OK, bt.Get(token, $"{SafesPath}/{safeId}"));
    }

    [Fact]
    public async Task Reset_that_fails_midway_is_rolled_back()
    {
        var bt = await _instance.StartAsync();
        var token = await bt.LoginAsync("provisioner");
        var safeId = await bt.NewSafe(token, "kept");
        _instance.Scalar("CREATE TRIGGER fail BEFORE INSERT ON Safes BEGIN SELECT RAISE(ABORT, 'simulated'); END");

        Assert.Contains("simulated", await FailedReset(bt));

        await StatusAsync(HttpStatusCode.OK, bt.Get(token, $"{SafesPath}/{safeId}"));
    }

    [Fact]
    public async Task Creation_that_fails_midway_is_rolled_back_to_a_new_database()
    {
        var (position, page) = BreakFreePage();
        var seed = _instance.WriteSeed(s => s["Safes"]![0]!["Description"] = new string('x', 800_000)); // Needs more pages than the free ones.

        await _instance.RefuseAsync(seed);
        await _instance.LogLineAsync("database disk image is malformed");

        Assert.Equal(0L, _instance.Scalar("SELECT count(*) FROM sqlite_master"));
        Assert.Equal(0L, _instance.Scalar("PRAGMA user_version"));
        Assert.Equal(0L, _instance.Scalar("PRAGMA application_id"));

        WritePage(position, page);
        var bt = await _instance.StartAsync(seed);
        await bt.LoginAsync("provisioner");
    }

    [Theory]
    [InlineData("duplicate PermissionID", "Permissions", "PermissionID", 1, 1)]
    [InlineData("duplicate AccessLevelID", "AccessLevels", "AccessLevelID", 1, 0)]
    [InlineData("duplicate GroupID", "Groups", "GroupID", 1, 10)]
    [InlineData("duplicate group name", "Groups", "Name", 1, "LITE-PROVISIONERS")]
    [InlineData("duplicate UserID", "Users", "UserID", 1, 100)]
    [InlineData("duplicate user name", "Users", "UserName", 1, "LITE-PROVISIONER")]
    [InlineData("duplicate ClientId", "Users", "ClientId", 1, "lite-provisioner")]
    [InlineData("duplicate safe Id", "Safes", "Id", 1, "11111111-1111-1111-1111-111111111111")]
    [InlineData("duplicate safe name", "Safes", "Name", 1, "CI-ALPHA")]
    [InlineData("must be positive", "Users", "UserID", 3, 0)]
    [InlineData("unknown group 10", "Groups", "GroupID", 0, 11)]
    [InlineData("unknown PermissionID 2", "Permissions", "PermissionID", 1, 3)]
    [InlineData("unknown AccessLevelID 2", "AccessLevels", "AccessLevelID", 2, 3)]
    [InlineData("could not be read", "Users", "UserName", 0, null)]
    [InlineData("could not be read", "Permissions", "Feature", 0, "Unknown")]
    public async Task Invalid_seed_refuses_to_start_even_with_an_existing_database(
        string message, string list, string property, int index, object? value)
    {
        _instance.CopyPristineDatabase();
        var seed = _instance.WriteSeed(s => s[list]![index]![property] = JsonValue.Create(value));
        Assert.Contains(message, await RefuseAsync(seed));
    }

    [Fact]
    public async Task Missing_seed_refuses_to_start()
    {
        _instance.CopyPristineDatabase();
        var path = Path.Combine(_instance.Directory, "missing.json");
        Assert.Contains(path, await RefuseAsync(("Lite__SeedPath", path)));
    }

    [Fact]
    public async Task Changed_catalog_over_existing_data_is_warned()
    {
        await _instance.StartAsync();
        Assert.Empty(await _instance.WarningsAsync());

        var seed = _instance.WriteSeed(s =>
        {
            s["Permissions"]![1]!["PermissionID"] = 42;
            foreach (var group in s["Groups"]!.AsArray())
                foreach (var permission in group!["Permissions"]!.AsArray())
                    if (permission!["PermissionID"]!.GetValue<int>() == 2) permission["PermissionID"] = 42;
        });

        await _instance.RestartAsync(seed);

        Assert.Contains("PermissionID [2], AccessLevelID []", Assert.Single(await _instance.WarningsAsync()));
    }

    /// <summary>
    /// Writes a database that counts as new, but with a free page that does not exist. SQLite takes the closest pages
    /// first, so the creation only fails when the others are over: they are enough for the schema, but not for the seed.
    /// </summary>
    /// <returns>Where the number of the page is, and its value.</returns>
    private (int Position, uint Page) BreakFreePage()
    {
        _instance.Scalar("CREATE TABLE Filler (Value BLOB); INSERT INTO Filler VALUES (zeroblob(400000)); DROP TABLE Filler");

        // https://www.sqlite.org/fileformat.html#the_freelist
        var file = File.ReadAllBytes(_instance.DatabasePath);
        var pageSize = BinaryPrimitives.ReadUInt16BigEndian(file.AsSpan(16));
        var trunk = (int)(Number(32) - 1) * pageSize;
        var position = trunk + 8;
        var page = Number(position);
        WritePage(position, int.MaxValue);
        return (position, page);

        uint Number(int at) => BinaryPrimitives.ReadUInt32BigEndian(file.AsSpan(at));
    }

    private void WritePage(int position, uint page)
    {
        var bytes = new byte[sizeof(uint)];
        BinaryPrimitives.WriteUInt32BigEndian(bytes, page);
        using var file = File.OpenWrite(_instance.DatabasePath);
        file.Position = position;
        file.Write(bytes);
    }

    private async Task<string> RefuseAsync((string, string) setting)
    {
        var error = await _instance.RefuseAsync(setting);
        Assert.StartsWith("BeyondTrust.Lite.State.LiteSetupException: ", error);
        return error;
    }

    private static async Task<string> FailedReset(BtClient bt)
    {
        using var response = await bt.Http.PostAsync("/_lite/reset", null, Ct);
        Assert.Equal(HttpStatusCode.InternalServerError, response.StatusCode);
        return await response.Content.ReadAsStringAsync(Ct);
    }
}
