using System.Reflection;

namespace BeyondTrust.Lite.Aspire.Hosting;

/// <summary>Container image used by the integration.</summary>
public static class BeyondTrustLiteContainerImageTags
{
    /// <summary>Registry of the image.</summary>
    public const string Registry = "ghcr.io";

    /// <summary>Name of the image.</summary>
    public const string Image = "albertomonteiro/beyondtrust-lite";

    /// <summary>
    /// The version of this package. Image and package are released together, so a package always runs the image it
    /// was tested with and an existing data volume never meets another schema by surprise.
    /// </summary>
    public static string Tag { get; } = typeof(BeyondTrustLiteContainerImageTags).Assembly
        .GetCustomAttribute<AssemblyInformationalVersionAttribute>()!.InformationalVersion.Split('+')[0];
}
