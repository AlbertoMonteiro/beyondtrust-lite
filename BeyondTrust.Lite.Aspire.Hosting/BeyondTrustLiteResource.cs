using Aspire.Hosting.ApplicationModel;

namespace Aspire.Hosting;

/// <summary>A container running BeyondTrust Lite, an unofficial simulator of the BeyondTrust Secrets Safe API.</summary>
/// <param name="name">The name of the resource.</param>
public sealed class BeyondTrustLiteResource(string name) : ContainerResource(name)
{
    /// <summary>The name of the HTTP endpoint.</summary>
    public const string HttpEndpointName = "http";

    /// <summary>The HTTP endpoint. Its URL is the base URL, without the API base path.</summary>
    public EndpointReference HttpEndpoint => field ??= new(this, HttpEndpointName);
}
