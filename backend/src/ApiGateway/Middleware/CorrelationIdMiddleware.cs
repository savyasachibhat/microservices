using Serilog.Context;

namespace ApiGateway.Middleware;

// Every request entering the gateway gets one Correlation ID.
// If the caller already sent X-Correlation-Id, we keep it; otherwise we generate a short readable one.
// We attach it to both the forwarded request headers and the response headers so every service
// downstream logs the exact same ID and the frontend can display it.
public sealed class CorrelationIdMiddleware(RequestDelegate next)
{
    public const string HeaderName = "X-Correlation-Id";

    public async Task InvokeAsync(HttpContext context)
    {
        var correlationId = context.Request.Headers[HeaderName].FirstOrDefault();
        if (string.IsNullOrWhiteSpace(correlationId))
        {
            correlationId = $"req-{Guid.NewGuid():N}"[..16];
            context.Request.Headers[HeaderName] = correlationId;
        }

        context.Items[HeaderName] = correlationId;
        context.Response.OnStarting(() =>
        {
            context.Response.Headers[HeaderName] = correlationId;
            return Task.CompletedTask;
        });

        using (LogContext.PushProperty("CorrelationId", correlationId))
        using (LogContext.PushProperty("TraceId", System.Diagnostics.Activity.Current?.TraceId.ToString() ?? "none"))
        {
            await next(context);
        }
    }
}
