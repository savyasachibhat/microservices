using System.Text.Json;
using Microsoft.Extensions.Diagnostics.HealthChecks;

namespace KitchenService.HealthChecks;

/// <summary>
/// The ASP.NET Core health-check middleware's default response is just the word "Healthy" or
/// "Unhealthy" as plain text - this writes a real JSON body with the status of every
/// individual check, so a caller (or a human) can see exactly *what* is unhealthy, not just
/// that something is.
/// </summary>
public static class JsonHealthCheckWriter
{
    public static Task WriteResponse(HttpContext context, HealthReport report)
    {
        context.Response.ContentType = "application/json";

        var payload = new
        {
            status = report.Status.ToString(),
            totalDurationMs = report.TotalDuration.TotalMilliseconds,
            checks = report.Entries.Select(e => new
            {
                name = e.Key,
                status = e.Value.Status.ToString(),
                description = e.Value.Description,
                durationMs = e.Value.Duration.TotalMilliseconds,
            }),
        };

        return context.Response.WriteAsync(JsonSerializer.Serialize(payload));
    }
}
