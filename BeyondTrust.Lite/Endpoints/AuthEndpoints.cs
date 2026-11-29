using BeyondTrust.Lite.Auth;
using BeyondTrust.Lite.State;

namespace BeyondTrust.Lite.Endpoints;

public static class AuthEndpoints
{
    public static void MapAuth(this IEndpointRouteBuilder api)
    {
        api.MapPost("/auth/connect/token", IssueToken).WithTags("Auth")
            .Describe<TokenResponse>("Issues a token", 200, 400, 401).WithTokenForm();

        var session = api.MapGroup("/auth").WithMetadata(new RequiresBearer()).WithTags("Auth");
        session.MapPost("/signappin", (Caller caller, LiteStore store) => store.SignIn(caller).ToOk())
            .Describe<SignedInUser>("Signs in with the token", 200, 403);
        session.MapPost("/signout", (Caller caller, LiteStore store) =>
        {
            store.SignOut(caller);
            return Results.Ok();
        }).Describe("Invalidates the token", 200);
    }

    private static async Task<IResult> IssueToken(HttpContext context, LiteStore store)
    {
        if (!context.Request.HasFormContentType) return new Invalid("Invalid token request: form body expected").ToResult();

        IFormCollection form;
        try
        {
            form = await context.Request.ReadFormAsync(context.RequestAborted);
        }
        catch (InvalidDataException)
        {
            return new Invalid("Invalid token request: malformed form body").ToResult();
        }

        if (form["grant_type"] != "client_credentials") return new Invalid("Invalid token request: unsupported grant_type").ToResult();

        return store.IssueToken(form["client_id"].ToString(), form["client_secret"].ToString()).ToOk();
    }
}
