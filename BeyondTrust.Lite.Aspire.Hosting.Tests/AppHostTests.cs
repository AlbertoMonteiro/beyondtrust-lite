using System.Net;
using Aspire.Hosting.Testing;
using static BeyondTrust.Lite.Aspire.Hosting.Tests.LiteContainers;

namespace BeyondTrust.Lite.Aspire.Hosting.Tests;

/// <summary>The sample AppHost, without touching the data and the ports it uses on a developer machine.</summary>
public sealed class AppHostTests
{
    private const string Lite = "beyondtrust-lite";

    [Fact]
    public async Task Runs_the_project()
    {
        var root = Directory.CreateTempSubdirectory("beyondtrust-lite-");
        try
        {
            await using var builder = await CreateAsync();
            var project = (IResourceWithEnvironment)Resource(builder);
            builder.CreateResourceBuilder(project).WithEnvironment("Lite__DatabasePath", Path.Combine(root.FullName, "lite.db"));
            project.Annotations.OfType<EndpointAnnotation>().Single(e => e.UriScheme == "https").UriScheme = "http"; // There may be no certificate.

            await AssertWorksAsync(builder);
            Assert.True(File.Exists(Path.Combine(root.FullName, "lite.db")));
        }
        finally
        {
            root.Delete(recursive: true);
        }
    }

    [Fact]
    public async Task Runs_the_container()
    {
        var volume = $"beyondtrust-lite-tests-{Guid.NewGuid():N}";
        try
        {
            await using var builder = await CreateAsync("--UseContainer=true");
            var container = Assert.IsType<BeyondTrustLiteResource>(Resource(builder));
            var mount = Assert.Single(container.Annotations.OfType<ContainerMountAnnotation>());
            Assert.EndsWith($"-{Lite}-data", mount.Source);
            container.Annotations.Remove(mount);
            builder.CreateResourceBuilder(container).WithDataVolume(volume).WithImageTag(Tag);

            await AssertWorksAsync(builder);
        }
        finally
        {
            await RemoveVolumeAsync(volume);
        }
    }

    private static Task<IDistributedApplicationTestingBuilder> CreateAsync(params string[] arguments) =>
        DistributedApplicationTestingBuilder.CreateAsync<Projects.BeyondTrust_Lite_AppHost>([.. Arguments, .. arguments], Configure, Ct);

    private static IResource Resource(IDistributedApplicationTestingBuilder builder) => builder.Resources.Single(r => r.Name == Lite);

    private static async Task AssertWorksAsync(IDistributedApplicationTestingBuilder builder)
    {
        using var deadline = Deadline();
        await using var app = await builder.BuildAsync(deadline.Token);
        await app.StartAsync(deadline.Token);
        await HealthyAsync(app, Lite);
        await AssertDocsLinkAsync(app, Lite);

        using var http = Connect(app, Lite);
        Assert.Equal(HttpStatusCode.Created, await CreateSafeAsync(http, "discarded"));
        var result = await app.ResourceCommands.ExecuteCommandAsync(Lite, BeyondTrustLiteBuilderExtensions.ResetCommandName, Ct);

        Assert.True(result.Success, result.Message);
        Assert.DoesNotContain("discarded", await SafesAsync(http));
    }
}
