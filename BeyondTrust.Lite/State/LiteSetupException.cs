namespace BeyondTrust.Lite.State;

/// <summary>The seed or the database file cannot be used. The message tells the user what to do.</summary>
public sealed class LiteSetupException(string message, Exception? inner = null) : Exception(message, inner);
