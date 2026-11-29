using System.Net;
using Aspire.Hosting.Testing;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Diagnostics.HealthChecks;
using static BeyondTrust.Lite.Aspire.Hosting.Tests.LiteContainers;

namespace BeyondTrust.Lite.Aspire.Hosting.Tests;

public sealed class LiteContainersTests(LiteContainers containers) : IClassFixture<LiteContainers>
{
    private const string Reset = BeyondTrustLiteBuilderExtensions.ResetCommandName;

    private readonly DistributedApplication _app = containers.App;

    public static TheoryData<BeyondTrustLiteClient, HttpStatusCode> Clients => new()
    {
        { BeyondTrustLiteClient.Provisioner, HttpStatusCode.OK },
        { BeyondTrustLiteClient.Operator, HttpStatusCode.OK },
        { BeyondTrustLiteClient.ReadOnly, HttpStatusCode.OK },
        { BeyondTrustLiteClient.NoGroup, HttpStatusCode.Unauthorized },
    };

    [Theory]
    [MemberData(nameof(Clients))]
    public async Task Predefined_clients_exist_in_the_default_seed(BeyondTrustLiteClient client, HttpStatusCode expected)
    {
        using var http = Connect(_app, "plain");
        using var response = await RequestTokenAsync(http, client.ClientId, client.ClientSecret);
        Assert.Equal(expected, response.StatusCode);
    }

    [Fact]
    public async Task Host_port_is_random_by_default()
    {
        var port = _app.GetEndpoint("plain", "http").Port;
        Assert.DoesNotContain(port, (int[])[7080, 8080, containers.Port, containers.HostPort]);
        using var http = Connect(_app, "plain");
        using var response = await http.GetAsync("/_lite/health", Ct);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
    }

    [Fact]
    public async Task Host_port_can_be_chosen()
    {
        using var http = new HttpClient { BaseAddress = new($"http://localhost:{containers.Port}") };
        Assert.Contains("restricted", await SafesAsync(http));
    }

    [Fact]
    public async Task Host_port_can_be_replaced()
    {
        using var http = new HttpClient { BaseAddress = new($"http://localhost:{containers.HostPort}") };
        Assert.Contains("ci-custom", await SafesAsync(http));
    }

    [Fact]
    public async Task Health_check_fails_without_the_database_and_the_reset_repairs_it()
    {
        Assert.Equal(HealthStatus.Healthy, await HealthOfBoundAsync());
        File.Delete(Path.Combine(containers.DataDirectory, "beyondtrust-lite.db"));

        Assert.Equal(HealthStatus.Unhealthy, await HealthOfBoundAsync());
        Assert.Equal(ResourceCommandState.Enabled, await ResetStateAsync("bound"));
        var result = await _app.ResourceCommands.ExecuteCommandAsync("bound", Reset, Ct);

        Assert.True(result.Success, result.Message);
        Assert.Equal(HealthStatus.Healthy, await HealthOfBoundAsync());
    }

    [Fact]
    public Task Docs_link_is_added_by_default() => AssertDocsLinkAsync(_app, "plain");

    // --- Data ---

    [Fact]
    public async Task Without_persistence_the_state_is_lost_with_the_container()
    {
        using (var http = Connect(_app, "plain")) Assert.Equal(HttpStatusCode.Created, await CreateSafeAsync(http, "lost"));
        await RecreateAsync("plain");
        using (var http = Connect(_app, "plain")) Assert.DoesNotContain("lost", await SafesAsync(http));
    }

    [Fact]
    public async Task Data_volume_survives_the_container()
    {
        using (var http = Connect(_app, "volume")) Assert.Equal(HttpStatusCode.Created, await CreateSafeAsync(http, "kept"));
        await RecreateAsync("volume");
        using (var http = Connect(_app, "volume")) Assert.Contains("kept", await SafesAsync(http));
    }

    [Fact]
    public async Task Data_directory_survives_the_container()
    {
        using (var http = Connect(_app, "bound")) Assert.Equal(HttpStatusCode.Created, await CreateSafeAsync(http, "kept"));
        Assert.True(File.Exists(Path.Combine(containers.DataDirectory, "beyondtrust-lite.db")));
        await RecreateAsync("bound");
        using (var http = Connect(_app, "bound")) Assert.Contains("kept", await SafesAsync(http));
    }

    [Fact]
    public async Task Seed_replaces_the_default_one()
    {
        using var http = Connect(_app, "seeded");
        Assert.Equal(["ci-alpha", "ci-custom", "restricted"], await SafesAsync(http));
    }

    // --- Consumers ---

    [Fact]
    public async Task Process_gets_url_and_client_that_work()
    {
        var variables = await EnvironmentAsync("process-consumer");
        Assert.Equal(_app.GetEndpoint("plain", "http"), new Uri(variables["BeyondTrust__BaseUrl"]));
        Assert.Equal("lite-provisioner", variables["BeyondTrust__ClientId"]);
        Assert.Equal("lite-secret-provisioner", variables["BeyondTrust__ClientSecret"]);

        using var http = new HttpClient { BaseAddress = new(variables["BeyondTrust__BaseUrl"]) };
        using var response = await RequestTokenAsync(http, variables["BeyondTrust__ClientId"], variables["BeyondTrust__ClientSecret"]);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
    }

    [Fact]
    public async Task Container_gets_the_url_of_its_network()
    {
        var variables = await EnvironmentAsync("container-consumer");
        var url = new Uri(variables["BeyondTrust__BaseUrl"]);
        Assert.Equal(("http", 8080, "/"), (url.Scheme, url.Port, url.PathAndQuery));
        Assert.StartsWith("plain", url.Host);
        Assert.Equal("lite-provisioner", variables["BeyondTrust__ClientId"]);
        Assert.Equal("lite-secret-provisioner", variables["BeyondTrust__ClientSecret"]);
    }

    [Theory]
    [InlineData("process-consumer")]
    [InlineData("container-consumer")]
    public async Task Consumer_can_choose_client_and_section(string consumer)
    {
        var variables = await EnvironmentAsync(consumer);
        Assert.Equal(variables["BeyondTrust__BaseUrl"], variables["Vault__Server__BaseUrl"]);
        Assert.Equal("lite-readonly", variables["Vault__Server__ClientId"]);
        Assert.Equal("lite-secret-readonly", variables["Vault__Server__ClientSecret"]);
    }

    // --- Reset command ---

    [Fact]
    public async Task Reset_command_restores_the_seed()
    {
        using var http = Connect(_app, "plain");
        Assert.Equal(HttpStatusCode.Created, await CreateSafeAsync(http, "discarded"));

        var result = await _app.ResourceCommands.ExecuteCommandAsync("plain", Reset, Ct);

        Assert.True(result.Success, result.Message);
        Assert.Equal("The seed was restored.", result.Message);
        Assert.Equal(["ci-alpha", "ci-beta", "restricted"], await SafesAsync(http));
    }

    [Fact]
    public async Task Reset_command_reports_the_failure()
    {
        var seed = File.ReadAllText(containers.SeedPath);
        File.WriteAllText(containers.SeedPath, "{");
        try
        {
            var result = await _app.ResourceCommands.ExecuteCommandAsync("seeded", Reset, Ct);

            Assert.False(result.Success);
            Assert.StartsWith("HTTP 500: ", result.Message);
            Assert.Contains("/seed/seed.json", result.Message);
        }
        finally
        {
            File.WriteAllText(containers.SeedPath, seed);
        }
    }

    [Fact]
    public async Task Reset_command_is_only_enabled_while_running()
    {
        Assert.Equal(ResourceCommandState.Enabled, await ResetStateAsync("seeded"));
        await StopAsync("seeded");
        Assert.Equal(ResourceCommandState.Disabled, await ResetStateAsync("seeded"));
        await StartAsync("seeded");
        Assert.Equal(ResourceCommandState.Enabled, await ResetStateAsync("seeded"));
    }

    private async Task<HealthStatus> HealthOfBoundAsync()
    {
        var resource = _app.Services.GetRequiredService<DistributedApplicationModel>().Resources.Single(r => r.Name == "bound");
        var check = Assert.Single(resource.Annotations.OfType<HealthCheckAnnotation>());
        return (await _app.Services.GetRequiredService<HealthCheckService>().CheckHealthAsync(c => c.Name == check.Key, Ct)).Status;
    }

    private async Task<ResourceCommandState> ResetStateAsync(string name) =>
        Assert.Single((await WaitAsync(_app, name, _ => true)).Commands, c => c.Name == Reset).State;

    private async Task<Dictionary<string, string>> EnvironmentAsync(string consumer)
    {
        await WaitAsync(_app, consumer, s => KnownResourceStates.TerminalStates.Contains(s.State?.Text));
        using var deadline = Deadline();
        deadline.CancelAfter(TimeSpan.FromMinutes(1));
        while (true)
        {
            // The log may arrive after the exit.
            var variables = (await LogAsync(_app, consumer)).Select(line => line.Split('=', 2)).Where(pair => pair.Length == 2)
                .DistinctBy(pair => pair[0]).ToDictionary(pair => pair[0], pair => pair[1]);
            if (variables.ContainsKey("Vault__Server__ClientSecret")) return variables;
            await Task.Delay(100, deadline.Token);
        }
    }

    /// <summary>Stops and starts the resource, in another container.</summary>
    private async Task RecreateAsync(string name)
    {
        var before = await ContainerIdAsync(name);
        await StopAsync(name);
        await StartAsync(name);
        Assert.NotEqual(before, await ContainerIdAsync(name));
    }

    private async Task StopAsync(string name)
    {
        var result = await _app.ResourceCommands.ExecuteCommandAsync(name, KnownResourceCommands.StopCommand, Ct);
        Assert.True(result.Success, result.Message);
        await WaitAsync(_app, name, s => KnownResourceStates.TerminalStates.Contains(s.State?.Text));
    }

    private async Task StartAsync(string name)
    {
        var result = await _app.ResourceCommands.ExecuteCommandAsync(name, KnownResourceCommands.StartCommand, Ct);
        Assert.True(result.Success, result.Message);
        await HealthyAsync(_app, name);
    }

    private async Task<string> ContainerIdAsync(string name) =>
        (string)Assert.Single((await WaitAsync(_app, name, _ => true)).Properties, p => p.Name == "container.id").Value!;
}
