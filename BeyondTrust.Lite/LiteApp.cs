using BeyondTrust.Lite.Auth;
using BeyondTrust.Lite.Endpoints;
using BeyondTrust.Lite.Faults;

namespace BeyondTrust.Lite;

public static class LiteApp
{
    public const string BasePath = "/BeyondTrust/api/public/v3";

    public static void MapLite(this WebApplication app)
    {
        app.UseMiddleware<FaultMiddleware>();
        app.UseMiddleware<BearerMiddleware>();
        app.Use(DescribeFrameworkErrors);

        var api = app.MapGroup(BasePath);
        api.MapAuth();

        var secured = api.MapGroup("").WithMetadata(new RequiresBearer());
        secured.MapUsers();
        secured.MapSecretsSafe();

        app.MapLiteAdmin();
        app.MapLiteDocs();
    }

    /// <summary>
    /// Answers 501 to whatever routing did not match, and gives a body to the empty 400 and 415 of the framework.
    /// It is not a catch-all route because that would also capture mapped calls with a wrong Content-Type, hiding
    /// the 415.
    /// </summary>
    private static async Task DescribeFrameworkErrors(HttpContext context, RequestDelegate next)
    {
        var matched = context.GetEndpoint() is RouteEndpoint;
        await next(context);

        var (request, response) = (context.Request, context.Response);
        switch (response.StatusCode)
        {
            case StatusCodes.Status404NotFound or StatusCodes.Status405MethodNotAllowed when !matched:
                context.RequestServices.GetRequiredService<ILogger<NotMappedLog>>().LogWarning(
                    "Call not simulated: {Method} {Path}. If the application uses this endpoint, implement it and add it to ENDPOINTS.md.",
                    request.Method, request.Path);
                response.Clear();
                response.StatusCode = StatusCodes.Status501NotImplemented;
                await response.WriteAsJsonAsync($"BeyondTrust Lite does not simulate {request.Method} {request.Path}");
                break;
            case StatusCodes.Status400BadRequest when response.ContentType is null:
                await response.WriteAsJsonAsync("Invalid request: malformed body or parameters");
                break;
            case StatusCodes.Status415UnsupportedMediaType when response.ContentType is null:
                await response.WriteAsJsonAsync("Unsupported media type: application/json expected");
                break;
        }
    }

    /// <summary>Log category of the calls outside the contract.</summary>
    private sealed class NotMappedLog;
}
