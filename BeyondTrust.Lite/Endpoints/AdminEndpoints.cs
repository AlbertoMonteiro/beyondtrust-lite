using BeyondTrust.Lite.Faults;
using BeyondTrust.Lite.State;

namespace BeyondTrust.Lite.Endpoints;

/// <summary>They only exist in the Lite, outside the base path of the real API.</summary>
public static class AdminEndpoints
{
    public static void MapLiteAdmin(this IEndpointRouteBuilder app)
    {
        var admin = app.MapGroup("/_lite").WithTags("Lite admin");
        admin.MapGet("/health", (LiteStore store) => Guard(() =>
        {
            store.CheckHealth();
            return Results.Ok();
        }, StatusCodes.Status503ServiceUnavailable)).Describe("Checks the database", 200, 503);
        admin.MapGet("/state", (LiteStore store) => Results.Json(store.Snapshot())).Describe<object>("Dumps the state", 200);
        admin.MapPost("/reset", (LiteStore store, FaultRegistry faults) => Guard(() =>
        {
            store.Reset();
            faults.Clear();
            return Results.NoContent();
        }, StatusCodes.Status500InternalServerError)).Describe("Goes back to the seed and clears tokens and faults", 204, 500);

        admin.MapGet("/faults", (FaultRegistry faults) => Results.Json(faults.Pending()))
            .Describe<IReadOnlyList<FaultRule>>("Lists the scheduled faults", 200);
        admin.MapPost("/faults", (FaultRule rule, FaultRegistry faults) =>
        {
            if (rule.Validate() is { } error) return Results.Json(error, statusCode: StatusCodes.Status400BadRequest);
            faults.Add(rule);
            return Results.NoContent();
        }).Describe("Schedules a fault", 204, 400)
          .WithBodyExample("""{ "Path": "/Secrets-Safe/*", "Status": 429, "Count": 2 }""");
        admin.MapDelete("/faults", (FaultRegistry faults) =>
        {
            faults.Clear();
            return Results.NoContent();
        }).Describe("Clears the scheduled faults", 204);
    }

    private static IResult Guard(Func<IResult> action, int failureStatus)
    {
        try
        {
            return action();
        }
        catch (LiteSetupException error)
        {
            return Results.Json(error.Message, statusCode: failureStatus);
        }
    }
}
