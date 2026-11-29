namespace BeyondTrust.Lite.Faults;

/// <summary>Applies faults scheduled on <c>/_lite/faults</c> or requested by header. Runs before authentication.</summary>
public sealed class FaultMiddleware(RequestDelegate next, FaultRegistry faults, TimeProvider time, ILogger<FaultMiddleware> logger)
{
    public const string StatusHeader = "X-Lite-Fault";
    public const string DelayHeader = "X-Lite-Delay-Ms";

    public async Task InvokeAsync(HttpContext context)
    {
        var request = context.Request;
        if (!request.Path.StartsWithSegments(LiteApp.BasePath, out var relative))
        {
            await next(context);
            return;
        }

        if (!TryReadHeaders(request, out var fault))
        {
            context.Response.StatusCode = StatusCodes.Status400BadRequest;
            await context.Response.WriteAsJsonAsync($"{StatusHeader} (400-599) or {DelayHeader} is invalid");
            return;
        }

        fault ??= faults.Take(request.Method, relative.Value ?? "");
        if (fault is null)
        {
            await next(context);
            return;
        }

        logger.LogInformation("Fault injected in {Method} {Path}: {Fault}", request.Method, relative, fault);

        if (fault.AfterProcessing)
        {
            await ProcessThenFailAsync(context, fault);
            return;
        }

        if (!await DelayAsync(context, fault)) return;
        if (fault.Status is { } status) await FailAsync(context, status);
        else await next(context);
    }

    private async Task ProcessThenFailAsync(HttpContext context, FaultRule fault)
    {
        var body = context.Response.Body;
        using var buffer = new MemoryStream();
        context.Response.Body = buffer;
        try
        {
            await next(context);
        }
        finally
        {
            context.Response.Body = body;
        }

        if (!await DelayAsync(context, fault)) return;
        if (fault.Status is { } status)
        {
            context.Response.Clear();
            await FailAsync(context, status);
            return;
        }

        buffer.Position = 0;
        await buffer.CopyToAsync(body, context.RequestAborted);
    }

    /// <returns>False if the client gave up during the delay (timeout scenario).</returns>
    private async Task<bool> DelayAsync(HttpContext context, FaultRule fault)
    {
        try
        {
            await Task.Delay(TimeSpan.FromMilliseconds(fault.DelayMs), time, context.RequestAborted);
            return true;
        }
        catch (OperationCanceledException)
        {
            return false;
        }
    }

    private static Task FailAsync(HttpContext context, int status)
    {
        context.Response.StatusCode = status;
        if (status is StatusCodes.Status429TooManyRequests or StatusCodes.Status503ServiceUnavailable)
            context.Response.Headers.RetryAfter = "1";
        return context.Response.WriteAsJsonAsync("Fault injected by BeyondTrust Lite");
    }

    private static bool TryReadHeaders(HttpRequest request, out FaultRule? fault)
    {
        fault = null;
        string? status = request.Headers[StatusHeader];
        string? delay = request.Headers[DelayHeader];
        if (status is null && delay is null) return true;

        int parsedStatus = 0, parsedDelay = 0;
        if (status is not null && !int.TryParse(status, out parsedStatus)) return false;
        if (delay is not null && !int.TryParse(delay, out parsedDelay)) return false;

        fault = new FaultRule("*", status is null ? null : parsedStatus, parsedDelay);
        return fault.Validate() is null;
    }
}
