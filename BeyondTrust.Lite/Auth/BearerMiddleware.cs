using System.Net.Http.Headers;
using BeyondTrust.Lite.Endpoints;
using BeyondTrust.Lite.State;

namespace BeyondTrust.Lite.Auth;

/// <summary>Metadata of the endpoints that require <c>Authorization: Bearer</c>.</summary>
public sealed class RequiresBearer;

/// <remarks>
/// It is a middleware, not an endpoint filter, so that the 401 comes before the body validation.
/// </remarks>
public sealed class BearerMiddleware(RequestDelegate next, LiteStore store)
{
    public async Task InvokeAsync(HttpContext context)
    {
        if (context.GetEndpoint()?.Metadata.GetMetadata<RequiresBearer>() is null)
        {
            await next(context);
            return;
        }

        switch (store.Authenticate(ReadToken(context.Request)))
        {
            case Success<Caller> { Value: var caller }:
                context.Items[typeof(Caller)] = caller;
                await next(context);
                break;
            case Refusal refusal:
                context.Response.Headers.WWWAuthenticate = "Bearer";
                await refusal.ToResult().ExecuteAsync(context);
                break;
            default:
                throw new InvalidOperationException();
        }
    }

    private static string ReadToken(HttpRequest request) =>
        AuthenticationHeaderValue.TryParse(request.Headers.Authorization, out var header)
            && string.Equals(header.Scheme, "Bearer", StringComparison.OrdinalIgnoreCase)
            ? header.Parameter ?? ""
            : "";
}
