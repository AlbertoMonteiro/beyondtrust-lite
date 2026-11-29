using System.Net;
using static BeyondTrust.Contract.Tests.BtClient;

namespace BeyondTrust.Contract.Tests;

/// <summary>Files the Lite can't use, and files that change while it runs. Each test has its own instance.</summary>
public sealed class DatabaseFileTests(LiteApplication lite)
{
    private readonly LiteInstance _instance = lite.Rent();

    [Fact]
    public async Task Database_deleted_while_running_is_unhealthy_until_reset()
    {
        var bt = await _instance.StartAsync();
        await Health(bt, HttpStatusCode.OK);
        await _instance.ChangeDatabaseFileAsync(File.Delete);

        await Health(bt, HttpStatusCode.ServiceUnavailable);
        Assert.False(File.Exists(_instance.DatabasePath));
        await bt.ResetAsync();

        await Health(bt, HttpStatusCode.OK);
        await bt.LoginAsync("provisioner");
    }

    [Fact]
    public async Task Database_emptied_while_running_is_unhealthy_until_reset()
    {
        var bt = await _instance.StartAsync();
        await _instance.ChangeDatabaseFileAsync(path => File.WriteAllBytes(path, []));
        await Health(bt, HttpStatusCode.ServiceUnavailable);
        await bt.ResetAsync();
        await Health(bt, HttpStatusCode.OK);
        await bt.LoginAsync("provisioner");
    }

    [Fact]
    public async Task Relative_path_is_resolved_against_the_content_root()
    {
        _instance.WriteSeed(_ => { });
        var bt = await _instance.StartAsync(
            ("ASPNETCORE_CONTENTROOT", _instance.Directory), ("Lite__DatabasePath", "sub/é/relative.db"), ("Lite__SeedPath", "seed.json"));
        await bt.LoginAsync("provisioner");

        Assert.True(File.Exists(Path.Combine(_instance.Directory, "sub", "é", "relative.db")));
    }

    [Theory]
    [InlineData("PRAGMA user_version = 999")]
    [InlineData("PRAGMA application_id = 1")]
    public async Task Incompatible_database_refuses_to_start_and_stays_intact(string sql)
    {
        _instance.CopyPristineDatabase();
        _instance.Scalar(sql);
        await AssertRefusedAndIntact();
    }

    [Theory]
    [InlineData("PRAGMA user_version = 7")]
    [InlineData("PRAGMA application_id = 99")]
    public async Task Foreign_file_without_tables_refuses_to_start_and_stays_intact(string sql)
    {
        _instance.Scalar(sql);
        await AssertRefusedAndIntact();
    }

    [Fact]
    public async Task File_that_is_not_sqlite_refuses_to_start_and_stays_intact()
    {
        File.WriteAllText(_instance.DatabasePath, "this is not a database, it is just any text file");
        await AssertRefusedAndIntact();
    }

    [Fact]
    public async Task Truncated_database_refuses_to_start_and_stays_intact()
    {
        _instance.CopyPristineDatabase();
        using (var file = File.OpenWrite(_instance.DatabasePath)) file.SetLength(file.Length / 2);
        await AssertRefusedAndIntact();
    }

    [Fact]
    public async Task Directory_as_database_is_explained_without_suggesting_to_delete()
    {
        var error = await RefuseAsync(("Lite__DatabasePath", _instance.Directory));
        Assert.Contains("could not be opened", error);
        Assert.Contains(_instance.Directory, error);
        Assert.DoesNotContain("delete", error);
    }

    [Fact]
    public async Task Locked_database_is_explained_without_suggesting_to_delete()
    {
        _instance.CopyPristineDatabase();
        using var connection = _instance.Open();
        using var transaction = connection.BeginTransaction();

        var error = await RefuseAsync();
        Assert.Contains("locked by another process", error);
        Assert.Contains(_instance.DatabasePath, error);
        Assert.DoesNotContain("delete", error);
    }

    [Fact]
    public async Task Empty_file_is_a_new_database()
    {
        File.WriteAllBytes(_instance.DatabasePath, []);
        var bt = await _instance.StartAsync();
        await bt.LoginAsync("provisioner");
        Assert.Equal(1L, _instance.Scalar("PRAGMA user_version"));
    }

    private async Task AssertRefusedAndIntact()
    {
        var before = File.ReadAllBytes(_instance.DatabasePath);
        var error = await RefuseAsync();
        Assert.Contains("delete the file", error);
        Assert.Contains(_instance.DatabasePath, error);
        Assert.Equal(before, File.ReadAllBytes(_instance.DatabasePath));
    }

    private async Task<string> RefuseAsync(params (string, string)[] settings)
    {
        var error = await _instance.RefuseAsync(settings);
        Assert.StartsWith("BeyondTrust.Lite.State.LiteSetupException: ", error);
        return error;
    }

    private static Task Health(BtClient bt, HttpStatusCode expected) => StatusAsync(expected, bt.Http.GetAsync("/_lite/health", Ct));
}
