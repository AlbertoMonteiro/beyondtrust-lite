using System.Diagnostics;
using System.Net;
using System.Net.Http.Json;
using System.Net.Sockets;
using System.Text.Json;
using Aspire.Hosting.Testing;
using Microsoft.Extensions.DependencyInjection;

namespace BeyondTrust.Lite.Aspire.Hosting.Tests;

/// <summary>
/// The integration as an AppHost uses it, except that the image is built from the Dockerfile of this repository. A
/// container runtime is required.
/// </summary>
public sealed class LiteContainers : IAsyncLifetime
{
    /// <summary>By default each build has another tag, and the images would pile up.</summary>
    public const string Tag = "tests";

    private readonly DirectoryInfo _root = Directory.CreateTempSubdirectory("beyondtrust-lite-");
    private readonly string _volume = $"beyondtrust-lite-tests-{Guid.NewGuid():N}";
    private DistributedApplication? _app;

    public static CancellationToken Ct => TestContext.Current.CancellationToken;

    public DistributedApplication App => _app!;

    /// <summary>Port given to <c>AddBeyondTrustLite</c> of the resource <c>volume</c>.</summary>
    public int Port { get; } = FreePort();

    /// <summary>Port given to <c>WithHostPort</c> of the resource <c>seeded</c>.</summary>
    public int HostPort { get; } = FreePort();

    /// <summary>Directory mounted as the data of the resource <c>bound</c>.</summary>
    public string DataDirectory => Path.Combine(_root.FullName, "data");

    /// <summary>Seed of the resource <c>seeded</c>, without the safe <c>ci-beta</c>.</summary>
    public string SeedPath => Path.Combine(_root.FullName, "seed.json");

    public async ValueTask InitializeAsync()
    {
        var builder = DistributedApplicationTestingBuilder.Create([.. Arguments, "--DcpPublisher:RandomizePorts=false"], Configure);

        // The container does not run as root.
        Directory.CreateDirectory(DataDirectory);
        if (!OperatingSystem.IsWindows()) File.SetUnixFileMode(DataDirectory, (UnixFileMode)0b111_111_111);
        var seed = File.ReadAllText(Path.Combine(builder.AppHostDirectory, "..", "BeyondTrust.Lite", "Seed", "seed.json"));
        File.WriteAllText(SeedPath, seed.Replace("ci-beta", "ci-custom"));

        var plain = AddLite(builder, "plain");
        AddLite(builder, "volume", Port).WithDataVolume(_volume);
        AddLite(builder, "bound").WithDataBindMount(DataDirectory);
        AddLite(builder, "seeded", FreePort()).WithHostPort(HostPort).WithSeed(SeedPath);

        builder.AddDockerfile("container-consumer", "..").WithImageTag(Tag).WithEntrypoint("env")
            .WithEnvironment(plain)
            .WithEnvironment(plain, BeyondTrustLiteClient.ReadOnly, "Vault:Server");
        var (command, arguments) = OperatingSystem.IsWindows() ? ("cmd", (string[])["/c", "set"]) : ("env", []);
        builder.AddExecutable("process-consumer", command, ".", arguments)
            .WithEnvironment(plain)
            .WithEnvironment(plain, BeyondTrustLiteClient.ReadOnly, "Vault:Server");

        using var deadline = Deadline();
        _app = await builder.BuildAsync(deadline.Token);
        await _app.StartAsync(deadline.Token);
        await Task.WhenAll(((string[])["plain", "volume", "bound", "seeded"]).Select(name => HealthyAsync(_app, name)));
    }

    public async ValueTask DisposeAsync()
    {
        if (_app is not null) await _app.DisposeAsync();
        await RemoveVolumeAsync(_volume);
        _root.Delete(recursive: true);
    }

    public static string[] Arguments { get; } =
    [
        // The failures of the commands must be seen as they are, without retries.
        "--ASPIRE_TESTING_DISABLE_HTTP_CLIENT=true",
        "--Logging:LogLevel:Default=Warning",
        "--Logging:LogLevel:Microsoft.Extensions.Diagnostics.HealthChecks=None",
    ];

    public static void Configure(DistributedApplicationOptions options, object _) => options.EnableResourceLogging = false;

    /// <summary>The first build of the image may have to download the SDK.</summary>
    public static CancellationTokenSource Deadline()
    {
        var source = CancellationTokenSource.CreateLinkedTokenSource(Ct);
        source.CancelAfter(TimeSpan.FromMinutes(10));
        return source;
    }

    public static async Task HealthyAsync(DistributedApplication app, string name)
    {
        using var deadline = Deadline();
        try
        {
            await app.ResourceNotifications.WaitForResourceHealthyAsync(name, WaitBehavior.StopOnResourceUnavailable, deadline.Token);
        }
        catch (Exception error) when (error is OperationCanceledException or DistributedApplicationException)
        {
            throw new InvalidOperationException($"'{name}' is not healthy: {error.Message}\n{string.Join('\n', await LogAsync(app, name))}", error);
        }
    }

    public static async Task<CustomResourceSnapshot> WaitAsync(DistributedApplication app, string name, Func<CustomResourceSnapshot, bool> condition)
    {
        using var deadline = Deadline();
        return (await app.ResourceNotifications.WaitForResourceAsync(name, e => condition(e.Snapshot), deadline.Token)).Snapshot;
    }

    /// <summary>The link Aspire publishes answers, and so does what its page loads.</summary>
    public static async Task AssertDocsLinkAsync(DistributedApplication app, string name)
    {
        static bool IsDocs(UrlSnapshot url) => url.DisplayProperties.DisplayName == "Docs";
        // The link of the endpoint is kept.
        var urls = (await WaitAsync(app, name, s => s.Urls.Any(url => url.Name == "http" && !IsDocs(url) && !url.IsInactive))).Urls;
        var link = new Uri(Assert.Single(urls, url => IsDocs(url) && !url.IsInactive).Url);
        Assert.Equal(new Uri(app.GetEndpoint(name, "http"), "/_lite/docs"), link);

        using var http = new HttpClient();
        foreach (var path in (string[])["/_lite/docs", "/_lite/docs/scalar.js", "/_lite/docs/scalar.aspnetcore.js", "/_lite/openapi.json"])
        {
            using var response = await http.GetAsync(new Uri(link, path), Ct);
            Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        }
    }

    public static async Task<List<string>> LogAsync(DistributedApplication app, string name)
    {
        var resource = app.Services.GetRequiredService<DistributedApplicationModel>().Resources.Single(r => r.Name == name);
        var lines = new List<string>();
        await foreach (var batch in app.Services.GetRequiredService<ResourceLoggerService>().GetAllAsync(resource))
            lines.AddRange(batch.Select(line => line.Content[(line.Content.IndexOf(' ') + 1)..])); // Without the timestamp.
        return lines;
    }

    public static HttpClient Connect(DistributedApplication app, string name) => new() { BaseAddress = app.GetEndpoint(name, "http") };

    public static async Task RemoveVolumeAsync(string name)
    {
        using var docker = Process.Start(new ProcessStartInfo("docker", ["volume", "rm", "--force", name]) { RedirectStandardOutput = true })!;
        await docker.WaitForExitAsync(CancellationToken.None);
    }

    private const string Base = "/BeyondTrust/api/public/v3";

    public static Task<HttpResponseMessage> RequestTokenAsync(HttpClient http, string clientId, string clientSecret) =>
        http.PostAsync($"{Base}/auth/connect/token", new FormUrlEncodedContent(new Dictionary<string, string>
        {
            ["grant_type"] = "client_credentials",
            ["client_id"] = clientId,
            ["client_secret"] = clientSecret,
        }), Ct);

    public static async Task<HttpStatusCode> CreateSafeAsync(HttpClient http, string name)
    {
        using var token = await RequestTokenAsync(http, "lite-provisioner", "lite-secret-provisioner");
        token.EnsureSuccessStatusCode();
        using var request = new HttpRequestMessage(HttpMethod.Post, $"{Base}/secrets-safe/safes") { Content = JsonContent.Create(new { Name = name }) };
        request.Headers.Authorization = new("Bearer", (await token.Content.ReadFromJsonAsync<JsonElement>(Ct)).GetProperty("access_token").GetString());
        using var response = await http.SendAsync(request, Ct);
        return response.StatusCode;
    }

    public static async Task<IEnumerable<string?>> SafesAsync(HttpClient http) =>
        (await http.GetFromJsonAsync<JsonElement>("/_lite/state", Ct)).GetProperty("Safes")
            .EnumerateArray().Select(s => s.GetProperty("Name").GetString());

    private static IResourceBuilder<BeyondTrustLiteResource> AddLite(IDistributedApplicationBuilder builder, string name, int? port = null) =>
        builder.AddBeyondTrustLite(name, port).WithDockerfile("..").WithImageTag(Tag);

    private static int FreePort()
    {
        using var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        return ((IPEndPoint)listener.LocalEndpoint).Port;
    }
}
