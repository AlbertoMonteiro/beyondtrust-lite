using Microsoft.Extensions.Configuration;

var builder = DistributedApplication.CreateBuilder(args);

if (builder.Configuration.GetValue<bool>("UseContainer"))
{
    // The integration as a consumer sees it, but with the image built from this repository.
    builder.AddBeyondTrustLite("beyondtrust-lite", port: 7080)
           .WithDockerfile("..")
           .WithDataVolume();
}
else
{
    builder.AddDotnetProject("beyondtrust-lite", "../BeyondTrust.Lite/BeyondTrust.Lite.csproj")
           .WithHttpHealthCheck("/_lite/health")
           .WithResetCommand()
           .WithDocsLink();
}

await builder.Build().RunAsync();
