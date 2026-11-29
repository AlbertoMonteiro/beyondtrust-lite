using Aspire.Hosting.Testing;

namespace BeyondTrust.Lite.Aspire.Hosting.Tests;

/// <summary>What the containers of the other tests can't show; nothing runs here.</summary>
public sealed class ModelTests
{
    private readonly IDistributedApplicationTestingBuilder _builder = DistributedApplicationTestingBuilder.Create();

    /// <summary>The other tests replace the image by the one they build.</summary>
    [Fact]
    public void Image_is_pinned_to_the_package_version()
    {
        var lite = _builder.AddBeyondTrustLite("lite");

        var image = Assert.Single(lite.Resource.Annotations.OfType<ContainerImageAnnotation>());
        Assert.Equal("ghcr.io", image.Registry);
        Assert.Equal("albertomonteiro/beyondtrust-lite", image.Image);
        Assert.Equal(BeyondTrustLiteContainerImageTags.Tag, image.Tag);
        Assert.Matches(@"^\d+\.\d+\.\d+(-[0-9A-Za-z.-]+)?$", image.Tag);
    }

    [Theory]
    [InlineData(null)]
    [InlineData(7080)]
    public void Http_endpoint_targets_the_container_port(int? port)
    {
        var endpoint = Assert.Single(_builder.AddBeyondTrustLite("lite", port).Resource.Annotations.OfType<EndpointAnnotation>());

        Assert.Equal("http", endpoint.UriScheme);
        Assert.Equal(8080, endpoint.TargetPort);
        Assert.Equal(port, endpoint.Port);
    }

    [Fact]
    public void Without_persistence_nothing_is_mounted() =>
        Assert.Empty(Mounts(_builder.AddBeyondTrustLite("lite")));

    /// <summary>Running it would leave the generated volume behind.</summary>
    [Fact]
    public void Data_volume_has_a_generated_name_by_default()
    {
        var mount = Assert.Single(Mounts(_builder.AddBeyondTrustLite("generated").WithDataVolume()));
        Assert.EndsWith("-generated-data", mount.Source);
        Assert.Equal(("/data", ContainerMountType.Volume, false), (mount.Target, mount.Type, mount.IsReadOnly));
    }

    /// <summary>Running it would leave a directory in the repository.</summary>
    [Fact]
    public void Relative_data_directory_is_resolved_against_the_apphost()
    {
        var mount = Assert.Single(Mounts(_builder.AddBeyondTrustLite("lite").WithDataBindMount("data")));
        Assert.Equal((Path.Combine(_builder.AppHostDirectory, "data"), "/data", ContainerMountType.BindMount, false),
            (mount.Source, mount.Target, mount.Type, mount.IsReadOnly));
    }

    [Fact]
    public void Seed_is_mounted_read_only()
    {
        var mount = Assert.Single(Mounts(_builder.AddBeyondTrustLite("lite").WithSeed("seed.json")));
        Assert.Equal(("/seed/seed.json", ContainerMountType.BindMount, true), (mount.Target, mount.Type, mount.IsReadOnly));
    }

    [Fact]
    public void Reset_command_asks_for_confirmation()
    {
        var command = ResetCommand(_builder.AddBeyondTrustLite("lite"));

        Assert.Equal("Reset to seed", command.DisplayName);
        Assert.False(string.IsNullOrEmpty(command.DisplayDescription));
        Assert.False(string.IsNullOrEmpty(command.IconName));
        foreach (var word in (string[])["permanently deletes", "safes", "secrets", "users", "groups", "tokens", "faults", "seed"])
            Assert.Contains(word, command.ConfirmationMessage);
    }

    /// <summary>Some of these states are too short to be seen at runtime.</summary>
    [Theory]
    [InlineData("Running", ResourceCommandState.Enabled)]
    [InlineData("Starting", ResourceCommandState.Disabled)]
    [InlineData("Exited", ResourceCommandState.Disabled)]
    [InlineData(null, ResourceCommandState.Disabled)]
    public void Reset_command_is_only_enabled_while_running(string? state, ResourceCommandState expected)
    {
        var lite = _builder.AddBeyondTrustLite("lite");
        using var app = _builder.Build();
        var context = new UpdateCommandStateContext
        {
            ResourceSnapshot = new CustomResourceSnapshot { ResourceType = "Container", Properties = [], State = state },
            Services = app.Services,
        };
        Assert.Equal(expected, ResetCommand(lite).UpdateState(context));
    }

    private static ResourceCommandAnnotation ResetCommand<T>(IResourceBuilder<T> builder) where T : IResource => Assert.Single(
        builder.Resource.Annotations.OfType<ResourceCommandAnnotation>(), c => c.Name == BeyondTrustLiteBuilderExtensions.ResetCommandName);

    private static IEnumerable<ContainerMountAnnotation> Mounts(IResourceBuilder<BeyondTrustLiteResource> lite) =>
        lite.Resource.Annotations.OfType<ContainerMountAnnotation>();
}
