using System.Collections.Concurrent;
using System.Text.Json;
using System.Text.Json.Nodes;
using Aspire.Hosting.Testing;
using BeyondTrust.Contract.Tests;
using Microsoft.Data.Sqlite;
using Microsoft.Extensions.DependencyInjection;

[assembly: AssemblyFixture(typeof(LiteApplication))]

namespace BeyondTrust.Contract.Tests;

/// <summary>
/// The Aspire application of the tests. Every instance of the Lite is a real process with its own database: two are
/// shared by the tests of a collection, and the others are started by a single test, with the settings it needs.
/// </summary>
public sealed class LiteApplication : IAsyncLifetime
{
    private const int Spares = 40;

    private readonly DirectoryInfo _root = Directory.CreateTempSubdirectory("beyondtrust-lite-");
    private readonly ConcurrentQueue<LiteInstance> _spares = [];
    private DistributedApplication? _app;
    private LiteInstance? _shared;
    private LiteInstance? _persistent;

    /// <summary>True if the target is a real tenant; nothing is started then.</summary>
    public static bool IsReal { get; } = Environment.GetEnvironmentVariable("BT_TARGET") == "real";

    /// <summary>Always running. The tests that use it are in the same collection and reset it before each one.</summary>
    public LiteInstance Shared => OnlyLite(_shared);

    /// <summary>The same, for the tests that also restart it.</summary>
    public LiteInstance Persistent => OnlyLite(_persistent);

    /// <summary>An instance that was never started, only for the calling test.</summary>
    public LiteInstance Rent()
    {
        if (OnlyLite(_spares).TryDequeue(out var spare)) return spare;
        throw new InvalidOperationException($"Increase {nameof(Spares)}.");
    }

    public async ValueTask InitializeAsync()
    {
        if (IsReal) return;

        var builder = DistributedApplicationTestingBuilder.Create(
            [
                // The fault tests need to see the errors as they are, without retries.
                "--ASPIRE_TESTING_DISABLE_HTTP_CLIENT=true",
                "--Logging:LogLevel:Default=Warning",
                "--Logging:LogLevel:Microsoft.Extensions.Diagnostics.HealthChecks=None",
            ],
            (options, _) => options.EnableResourceLogging = false);

        _shared = new LiteInstance(builder, "shared", _root);
        _persistent = new LiteInstance(builder, "persistent", _root);
        for (var i = 1; i <= Spares; i++) _spares.Enqueue(new LiteInstance(builder, $"spare-{i}", _root));

        using var deadline = LiteInstance.NewDeadline();
        _app = await builder.BuildAsync(deadline.Token);
        await _app.StartAsync(deadline.Token);
        foreach (var instance in (LiteInstance[])[_shared, _persistent, .. _spares]) instance.Attach(_app);
        await Task.WhenAll(_shared.StartAsync(), _persistent.StartAsync());

        File.Copy(_shared.DatabasePath, LiteInstance.PristineDatabase(_root));
    }

    public async ValueTask DisposeAsync()
    {
        if (_app is not null) await _app.DisposeAsync();
        _root.Delete(recursive: true);
    }

    private static T OnlyLite<T>(T? value)
    {
        Assert.SkipWhen(IsReal, "With BT_TARGET=real only ContractTests runs.");
        return value!;
    }
}

/// <summary>A Lite as a resource of the application, and its directory.</summary>
public sealed class LiteInstance
{
    private static readonly TimeSpan Deadline = TimeSpan.FromMinutes(2);

    private readonly IResource _resource;
    private readonly DirectoryInfo _root;
    private readonly string _defaultSeed;
    private IReadOnlyList<(string Key, string Value)> _settings = [];
    private DistributedApplication _app = null!;

    public LiteInstance(IDistributedApplicationTestingBuilder builder, string name, DirectoryInfo root)
    {
        _root = root;
        _defaultSeed = Path.Combine(builder.AppHostDirectory, "..", "BeyondTrust.Lite", "Seed", "seed.json");
        Directory = root.CreateSubdirectory(name).FullName;
        _resource = builder.AddDotnetProject(name, "../BeyondTrust.Lite/BeyondTrust.Lite.csproj", options => options.ExcludeLaunchProfile = true)
            .WithHttpEndpoint()
            .WithHttpHealthCheck("/_lite/health")
            .WithExplicitStart()
            .WithEnvironment(context =>
            {
                context.EnvironmentVariables["ASPNETCORE_ENVIRONMENT"] = "Development";
                context.EnvironmentVariables["ASPNETCORE_HTTP_PORTS"] = ""; // The .NET images set it, which causes a warning.
                context.EnvironmentVariables["LOGGING__CONSOLE__FORMATTERNAME"] = "json"; // Replaces the value Aspire sets; the case matters on Linux.
                context.EnvironmentVariables["Lite__AllowKubernetes"] = "true"; // The CI runner may be inside Kubernetes.
                context.EnvironmentVariables["Lite__DatabasePath"] = DatabasePath;
                foreach (var (key, value) in _settings) context.EnvironmentVariables[key] = value;
            })
            .Resource;
    }

    public string Directory { get; }

    public string DatabasePath => Path.Combine(Directory, "lite.db");

    public string SeedPath => Path.Combine(Directory, "seed.json");

    public static string PristineDatabase(DirectoryInfo root) => Path.Combine(root.FullName, "pristine.db");

    public void Attach(DistributedApplication app) => _app = app;

    public BtClient Connect() => new(new HttpClient { BaseAddress = _app.GetEndpoint(_resource.Name) });

    public async Task<BtClient> StartAsync(params (string Key, string Value)[] settings)
    {
        using var deadline = NewDeadline();
        await BeginAsync(settings, deadline.Token);
        try
        {
            await _app.ResourceNotifications.WaitForResourceHealthyAsync(
                _resource.Name, WaitBehavior.StopOnResourceUnavailable, deadline.Token);
        }
        catch (Exception error) when (error is OperationCanceledException or DistributedApplicationException)
        {
            throw new InvalidOperationException($"{_resource.Name} did not start:\n{string.Join('\n', await LogAsync())}", error);
        }

        return Connect();
    }

    /// <returns>The exception that stopped the startup.</returns>
    public async Task<string> RefuseAsync(params (string Key, string Value)[] settings)
    {
        using var deadline = NewDeadline();
        await BeginAsync(settings, deadline.Token);
        var exited = await WaitForExitAsync(deadline.Token);
        Assert.NotNull(exited.ExitCode);
        Assert.NotEqual(0, exited.ExitCode);

        const string prefix = "Unhandled exception. ";
        return (await LogLineAsync(prefix))[prefix.Length..];
    }

    public async Task StopAsync()
    {
        using var deadline = NewDeadline();
        await ExecuteAsync(KnownResourceCommands.StopCommand, deadline.Token);
        await WaitForExitAsync(deadline.Token);
    }

    public async Task<BtClient> RestartAsync(params (string Key, string Value)[] settings)
    {
        await StopAsync();
        return await StartAsync(settings);
    }

    /// <summary>First line of the log with the text. What the process writes takes a moment to get there.</summary>
    public async Task<string> LogLineAsync(string text)
    {
        using var deadline = NewDeadline();
        while (true)
        {
            var log = await LogAsync();
            if (log.Find(line => line.Contains(text)) is { } found) return found;
            Assert.False(deadline.IsCancellationRequested, $"'{text}' is not in the log of {_resource.Name}:\n{string.Join('\n', log)}");
            await Task.Delay(100, BtClient.Ct);
        }
    }

    /// <summary>Messages with at least the Warning level, once the startup is over.</summary>
    public async Task<IEnumerable<string?>> WarningsAsync()
    {
        await LogLineAsync("Application started");
        return from line in await LogAsync()
               where line.StartsWith('{')
               let entry = JsonElement.Parse(line)
               where entry.GetProperty("LogLevel").GetString() is "Warning" or "Error" or "Critical"
               select entry.GetProperty("Message").GetString();
    }

    public object? Scalar(string sql)
    {
        using var connection = Open();
        using var command = connection.CreateCommand();
        command.CommandText = sql;
        return command.ExecuteScalar();
    }

    public SqliteConnection Open()
    {
        var connection = new SqliteConnection(new SqliteConnectionStringBuilder
        {
            DataSource = DatabasePath,
            ForeignKeys = true,
            Pooling = false,
        }.ToString());
        connection.Open();
        return connection;
    }

    /// <summary>The database as it is right after it was created.</summary>
    public void CopyPristineDatabase() => File.Copy(PristineDatabase(_root), DatabasePath, overwrite: true);

    /// <summary>On Windows the file can't be replaced while the health check reads it.</summary>
    public async Task ChangeDatabaseFileAsync(Action<string> change)
    {
        using var deadline = NewDeadline();
        while (true)
        {
            try
            {
                change(DatabasePath);
                return;
            }
            catch (IOException)
            {
                await Task.Delay(100, deadline.Token);
            }
        }
    }

    /// <summary>Writes a changed copy of the default seed and returns the setting that uses it.</summary>
    public (string Key, string Value) WriteSeed(Action<JsonNode> change)
    {
        var seed = JsonNode.Parse(File.ReadAllText(_defaultSeed))!;
        change(seed);
        File.WriteAllText(SeedPath, seed.ToJsonString());
        return ("Lite__SeedPath", SeedPath);
    }

    public static CancellationTokenSource NewDeadline()
    {
        var source = CancellationTokenSource.CreateLinkedTokenSource(BtClient.Ct);
        source.CancelAfter(Deadline);
        return source;
    }

    private async Task BeginAsync((string Key, string Value)[] settings, CancellationToken cancellation)
    {
        _settings = settings;
        await ExecuteAsync(KnownResourceCommands.StartCommand, cancellation);
    }

    private async Task ExecuteAsync(string command, CancellationToken cancellation)
    {
        var result = await _app.ResourceCommands.ExecuteCommandAsync(_resource, command, cancellation);
        Assert.True(result.Success, result.Message);
    }

    private async Task<CustomResourceSnapshot> WaitForExitAsync(CancellationToken cancellation) =>
        (await _app.ResourceNotifications.WaitForResourceAsync(
            _resource.Name, e => KnownResourceStates.TerminalStates.Contains(e.Snapshot.State?.Text), cancellation)).Snapshot;

    /// <summary>The whole log of the current process.</summary>
    private async Task<List<string>> LogAsync()
    {
        var log = new List<string>();
        await foreach (var lines in _app.Services.GetRequiredService<ResourceLoggerService>().GetAllAsync(_resource))
            log.AddRange(lines.Select(line => line.Content[(line.Content.IndexOf(' ') + 1)..])); // Without the timestamp.
        return log;
    }
}
