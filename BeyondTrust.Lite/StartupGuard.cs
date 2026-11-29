namespace BeyondTrust.Lite;

/// <summary>Keeps the simulator from starting outside development and CI.</summary>
public static class StartupGuard
{
    public static void EnsureAllowed(IHostEnvironment environment, IConfiguration configuration)
    {
        if (environment.IsProduction())
        {
            throw new InvalidOperationException(
                "BeyondTrust Lite is a simulator and does not start in Production. Set ASPNETCORE_ENVIRONMENT=Development for local use or CI.");
        }

        var inKubernetes = !string.IsNullOrEmpty(configuration["KUBERNETES_SERVICE_HOST"]);
        if (inKubernetes && !configuration.GetValue<bool>("Lite:AllowKubernetes"))
        {
            throw new InvalidOperationException(
                "BeyondTrust Lite detected Kubernetes and will not start. On a CI runner, set Lite__AllowKubernetes=true.");
        }
    }
}
