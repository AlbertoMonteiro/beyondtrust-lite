namespace BeyondTrust.Lite;

public sealed class LiteOptions
{
    public const string Section = "Lite";

    public int TokenLifetimeSeconds { get; set; } = 3600;

    /// <summary>Shows client secrets and secret values in clear in the <c>/_lite/state</c> dump.</summary>
    public bool ExposeSecretsInState { get; set; }

    /// <summary>Explicit flag for CI runners inside Kubernetes. It does not allow the Production environment.</summary>
    public bool AllowKubernetes { get; set; }

    /// <summary>Seed file; relative to the content root. Read at startup and on every reset.</summary>
    public string SeedPath { get; set; } = "Seed/seed.json";

    /// <summary>SQLite file; relative to the content root, so that it survives clean and rebuild.</summary>
    public string DatabasePath { get; set; } = ".data/beyondtrust-lite.db";
}
