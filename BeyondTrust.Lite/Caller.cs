namespace BeyondTrust.Lite;

/// <summary>Authenticated identity of the request, filled in by <c>BearerMiddleware</c>.</summary>
public sealed record class Caller(int UserId, string Token)
{
    public static ValueTask<Caller?> BindAsync(HttpContext context) => new(context.Items[typeof(Caller)] as Caller);
}
