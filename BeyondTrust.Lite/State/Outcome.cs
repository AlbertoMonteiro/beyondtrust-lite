namespace BeyondTrust.Lite.State;

/// <summary>Reasons to refuse. The HTTP status is decided at the edge (see <c>HttpOutcome</c>).</summary>
public closed record class Refusal(string Message);
public sealed record class Invalid(string Message) : Refusal(Message);
public sealed record class Unauthenticated(string Message) : Refusal(Message);
public sealed record class Forbidden(string Message) : Refusal(Message);
public sealed record class NotFound(string Message) : Refusal(Message);
public sealed record class Conflict(string Message) : Refusal(Message);
public sealed record class NotSimulated(string Message) : Refusal(Message);

public sealed record class Success<T>(T Value);

/// <summary>Result of an operation without a response body.</summary>
public sealed record class Done
{
    public static readonly Done Instance = new();
}

public union Outcome<T>(Success<T>, Refusal);
