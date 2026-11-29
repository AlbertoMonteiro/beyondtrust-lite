using BeyondTrust.Lite.State;

namespace BeyondTrust.Lite.Endpoints;

/// <summary>The only translation from domain result to HTTP. Errors are JSON strings, as in the real API.</summary>
public static class HttpOutcome
{
    public static IResult ToResult<T>(this Outcome<T> outcome, Func<T, IResult> onSuccess) => outcome switch
    {
        Success<T> success => onSuccess(success.Value),
        Refusal refusal => refusal.ToResult(),
        null => throw new InvalidOperationException("Outcome without a value."),
    };

    public static IResult ToOk<T>(this Outcome<T> outcome) => outcome.ToResult(value => Results.Json(value));

    public static IResult ToCreated<T>(this Outcome<T> outcome) =>
        outcome.ToResult(value => Results.Json(value, statusCode: StatusCodes.Status201Created));

    public static IResult ToNoContent(this Outcome<Done> outcome) => outcome.ToResult(_ => Results.NoContent());

    public static IResult ToEmptyOk(this Outcome<Done> outcome) => outcome.ToResult(_ => Results.Ok());

    public static IResult ToResult(this Refusal refusal)
    {
        var status = refusal switch
        {
            Invalid => StatusCodes.Status400BadRequest,
            Unauthenticated => StatusCodes.Status401Unauthorized,
            Forbidden => StatusCodes.Status403Forbidden,
            NotFound => StatusCodes.Status404NotFound,
            Conflict => StatusCodes.Status409Conflict,
            NotSimulated => StatusCodes.Status501NotImplemented,
        };
        return Results.Json(refusal.Message, statusCode: status);
    }
}
