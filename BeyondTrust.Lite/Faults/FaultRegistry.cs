using System.IO.Enumeration;

namespace BeyondTrust.Lite.Faults;

/// <param name="Path">Glob over the path relative to the base path; <c>*</c> also crosses slashes.</param>
/// <param name="Status">Status returned. Without it, the fault is only the delay.</param>
/// <param name="Count">How many requests are affected.</param>
/// <param name="Method">Restricts to an HTTP method; null means all.</param>
/// <param name="AfterProcessing">
/// Really processes the request and only then fails: the write happens, but the client does not know it.
/// </param>
public sealed record class FaultRule(
    string? Path, int? Status = null, int DelayMs = 0, int Count = 1, string? Method = null, bool AfterProcessing = false)
{
    public const int MaxDelayMs = 600_000;

    public string? Validate() => this switch
    {
        { Path: null or "" } => "path is required",
        { Status: < 400 or > 599 } => "status must be between 400 and 599",
        { DelayMs: < 0 or > MaxDelayMs } => $"delayMs must be between 0 and {MaxDelayMs}",
        { Count: < 1 } => "count must be greater than zero",
        { Status: null, DelayMs: 0 } => "provide status, delayMs or both",
        _ => null,
    };

    public bool Matches(string method, string path) =>
        (Method is null || string.Equals(Method, method, StringComparison.OrdinalIgnoreCase))
        && FileSystemName.MatchesSimpleExpression(Path, path, ignoreCase: true);
}

public sealed class FaultRegistry
{
    private readonly Lock _gate = new();
    private readonly List<FaultRule> _rules = [];

    public void Add(FaultRule rule)
    {
        lock (_gate) _rules.Add(rule);
    }

    public void Clear()
    {
        lock (_gate) _rules.Clear();
    }

    public IReadOnlyList<FaultRule> Pending()
    {
        lock (_gate) return [.. _rules];
    }

    /// <summary>Consumes one occurrence of the first matching rule.</summary>
    public FaultRule? Take(string method, string path)
    {
        lock (_gate)
        {
            var index = _rules.FindIndex(r => r.Matches(method, path));
            if (index < 0) return null;

            var rule = _rules[index];
            if (rule.Count == 1) _rules.RemoveAt(index);
            else _rules[index] = rule with { Count = rule.Count - 1 };
            return rule;
        }
    }
}
