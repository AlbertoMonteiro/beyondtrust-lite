using Aspire.Hosting.ApplicationModel;
using BeyondTrust.Lite.Aspire.Hosting;

namespace Aspire.Hosting;

/// <summary>Extension methods that add BeyondTrust Lite to an application model.</summary>
public static class BeyondTrustLiteBuilderExtensions
{
    /// <summary>The name of the command that restores the seed.</summary>
    public const string ResetCommandName = "reset-to-seed";

    private const int ContainerPort = 8080;
    private const string DataPath = "/data";
    private const string SeedPath = "/seed/seed.json";

    /// <summary>
    /// Adds a BeyondTrust Lite container to the application model. Its state is lost with the container unless
    /// <see cref="WithDataVolume"/> or <see cref="WithDataBindMount"/> is used.
    /// </summary>
    /// <param name="builder">The <see cref="IDistributedApplicationBuilder"/>.</param>
    /// <param name="name">The name of the resource.</param>
    /// <param name="port">The host port. If <see langword="null"/>, a random port is assigned.</param>
    /// <returns>A reference to the <see cref="IResourceBuilder{T}"/>.</returns>
    public static IResourceBuilder<BeyondTrustLiteResource> AddBeyondTrustLite(
        this IDistributedApplicationBuilder builder, [ResourceName] string name, int? port = null)
    {
        ArgumentNullException.ThrowIfNull(builder);

        return builder.AddResource(new BeyondTrustLiteResource(name))
                      .WithImage(BeyondTrustLiteContainerImageTags.Image, BeyondTrustLiteContainerImageTags.Tag)
                      .WithImageRegistry(BeyondTrustLiteContainerImageTags.Registry)
                      .WithHttpEndpoint(port: port, targetPort: ContainerPort, name: BeyondTrustLiteResource.HttpEndpointName)
                      .WithHttpHealthCheck("/_lite/health", endpointName: BeyondTrustLiteResource.HttpEndpointName)
                      .WithResetCommand()
                      .WithDocsLink();
    }

    /// <summary>Configures the host port of the simulator.</summary>
    /// <param name="builder">The resource builder.</param>
    /// <param name="port">The host port. If <see langword="null"/>, a random port is assigned.</param>
    /// <returns>A reference to the <see cref="IResourceBuilder{T}"/>.</returns>
    public static IResourceBuilder<BeyondTrustLiteResource> WithHostPort(
        this IResourceBuilder<BeyondTrustLiteResource> builder, int? port) =>
        builder.WithEndpoint(BeyondTrustLiteResource.HttpEndpointName, endpoint => endpoint.Port = port);

    /// <summary>Keeps the state in a named volume, so that it survives the container.</summary>
    /// <param name="builder">The resource builder.</param>
    /// <param name="name">The name of the volume. If <see langword="null"/>, one is generated from the application and resource names.</param>
    /// <returns>A reference to the <see cref="IResourceBuilder{T}"/>.</returns>
    public static IResourceBuilder<BeyondTrustLiteResource> WithDataVolume(
        this IResourceBuilder<BeyondTrustLiteResource> builder, string? name = null) =>
        builder.WithVolume(name ?? VolumeNameGenerator.Generate(builder, "data"), DataPath);

    /// <summary>
    /// Keeps the state in a host directory. The container does not run as root, so on Linux the directory must be
    /// writable by its user.
    /// </summary>
    /// <param name="builder">The resource builder.</param>
    /// <param name="source">The host directory; relative paths are resolved against the AppHost directory.</param>
    /// <returns>A reference to the <see cref="IResourceBuilder{T}"/>.</returns>
    public static IResourceBuilder<BeyondTrustLiteResource> WithDataBindMount(
        this IResourceBuilder<BeyondTrustLiteResource> builder, string source) =>
        builder.WithBindMount(source, DataPath);

    /// <summary>
    /// Replaces the default seed. The seed is applied when the database is created; to apply it to existing data,
    /// call <c>POST /_lite/reset</c>.
    /// </summary>
    /// <param name="builder">The resource builder.</param>
    /// <param name="source">The seed file; relative paths are resolved against the AppHost directory.</param>
    /// <returns>A reference to the <see cref="IResourceBuilder{T}"/>.</returns>
    public static IResourceBuilder<BeyondTrustLiteResource> WithSeed(
        this IResourceBuilder<BeyondTrustLiteResource> builder, string source) =>
        builder.WithBindMount(source, SeedPath, isReadOnly: true)
               .WithEnvironment("Lite__SeedPath", SeedPath);

    /// <summary>
    /// Adds a dashboard command that restores the seed. <see cref="AddBeyondTrustLite"/> already adds it; use this
    /// only when running BeyondTrust Lite as something else, such as a project.
    /// </summary>
    /// <typeparam name="T">The type of the resource that runs BeyondTrust Lite.</typeparam>
    /// <param name="builder">The resource builder.</param>
    /// <returns>A reference to the <see cref="IResourceBuilder{T}"/>.</returns>
    public static IResourceBuilder<T> WithResetCommand<T>(this IResourceBuilder<T> builder)
        where T : IResourceWithEndpoints =>
        builder.WithHttpCommand("/_lite/reset", "Reset to seed", commandName: ResetCommandName, commandOptions: new HttpCommandOptions
        {
            Method = HttpMethod.Post,
            Description = "Deletes the whole state of the simulator and restores the seed.",
            ConfirmationMessage =
                "This permanently deletes all safes, secrets, users, groups, tokens and scheduled faults, and restores the seed. Continue?",
            IconName = "ArrowReset",
            // Running is enough: the reset also repairs a deleted database, which makes the resource unhealthy.
            UpdateState = context => context.ResourceSnapshot.State?.Text == KnownResourceStates.Running
                ? ResourceCommandState.Enabled
                : ResourceCommandState.Disabled,
            GetCommandResult = async context => context.Response.IsSuccessStatusCode
                ? CommandResults.Success("The seed was restored.")
                : CommandResults.Failure(
                    $"HTTP {(int)context.Response.StatusCode}: {await context.Response.Content.ReadAsStringAsync(context.CancellationToken).ConfigureAwait(false)}"),
        });

    /// <summary>
    /// Adds a dashboard link to the API documentation. <see cref="AddBeyondTrustLite"/> already adds it; use this only
    /// when running BeyondTrust Lite as something else, such as a project.
    /// </summary>
    /// <typeparam name="T">The type of the resource that runs BeyondTrust Lite.</typeparam>
    /// <param name="builder">The resource builder. It must have an endpoint named <c>http</c>.</param>
    /// <returns>A reference to the <see cref="IResourceBuilder{T}"/>.</returns>
    public static IResourceBuilder<T> WithDocsLink<T>(this IResourceBuilder<T> builder)
        where T : IResourceWithEndpoints =>
        builder.WithUrlForEndpoint(
            BeyondTrustLiteResource.HttpEndpointName, _ => new ResourceUrlAnnotation { Url = "/_lite/docs", DisplayText = "Docs" });

    /// <summary>
    /// Points a resource to the simulator through the environment variables <c>{section}__BaseUrl</c>,
    /// <c>{section}__ClientId</c> and <c>{section}__ClientSecret</c>.
    /// </summary>
    /// <typeparam name="T">The type of the resource to configure.</typeparam>
    /// <param name="builder">The builder of the resource to configure.</param>
    /// <param name="lite">The simulator.</param>
    /// <param name="client">The credential to use. Defaults to <see cref="BeyondTrustLiteClient.Provisioner"/>.</param>
    /// <param name="configurationSection">The configuration section the application reads.</param>
    /// <returns>A reference to the <see cref="IResourceBuilder{T}"/>.</returns>
    public static IResourceBuilder<T> WithEnvironment<T>(
        this IResourceBuilder<T> builder,
        IResourceBuilder<BeyondTrustLiteResource> lite,
        BeyondTrustLiteClient? client = null,
        string configurationSection = "BeyondTrust")
        where T : IResourceWithEnvironment
    {
        ArgumentNullException.ThrowIfNull(lite);

        client ??= BeyondTrustLiteClient.Provisioner;
        var prefix = configurationSection.Replace(":", "__");
        return builder.WithEnvironment($"{prefix}__BaseUrl", lite.Resource.HttpEndpoint)
                      .WithEnvironment($"{prefix}__ClientId", client.ClientId)
                      .WithEnvironment($"{prefix}__ClientSecret", client.ClientSecret);
    }
}
