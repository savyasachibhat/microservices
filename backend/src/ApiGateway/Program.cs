using ApiGateway.HealthChecks;
using ApiGateway.Middleware;
using Microsoft.AspNetCore.Diagnostics.HealthChecks;
using OpenTelemetry.Metrics;
using OpenTelemetry.Resources;
using OpenTelemetry.Trace;
using Serilog;
using Serilog.Formatting.Compact;

namespace ApiGateway;

public class Program
{
    public static void Main(string[] args)
    {
        const string serviceName = "ApiGateway";

        var builder = WebApplication.CreateBuilder(args);

        builder.Host.UseSerilog((context, services, loggerConfig) =>
        {
            loggerConfig
                .ReadFrom.Configuration(context.Configuration)
                .Enrich.FromLogContext()
                .Enrich.WithProperty("ServiceName", serviceName)
                .MinimumLevel.Information()
                .MinimumLevel.Override("Microsoft.AspNetCore", Serilog.Events.LogEventLevel.Warning);

            if (context.Configuration.GetValue<bool>("Logging:UseJson"))
            {
                loggerConfig.WriteTo.Console(new CompactJsonFormatter());
            }
            else
            {
                loggerConfig.WriteTo.Console(
                    outputTemplate: "[{Timestamp:HH:mm:ss} {Level:u3}] [{ServiceName}] [Corr:{CorrelationId}] [Trace:{TraceId}] {Message:lj}{NewLine}{Exception}");
            }
        });

        var otlpEndpoint = builder.Configuration["OpenTelemetry:OtlpEndpoint"];
        var useConsoleExporter = builder.Configuration.GetValue<bool>("OpenTelemetry:UseConsoleExporter");
        builder.Services.AddOpenTelemetry()
            .ConfigureResource(r => r.AddService(serviceName))
            .WithTracing(tracing =>
            {
                tracing
                    .AddAspNetCoreInstrumentation()
                    .AddHttpClientInstrumentation();

                if (!string.IsNullOrWhiteSpace(otlpEndpoint))
                {
                    tracing.AddOtlpExporter(opt => opt.Endpoint = new Uri(otlpEndpoint));
                }

                if (useConsoleExporter)
                {
                    tracing.AddConsoleExporter();
                }
            })
            .WithMetrics(metrics =>
            {
                metrics
                    .AddAspNetCoreInstrumentation()
                    .AddHttpClientInstrumentation()
                    .AddRuntimeInstrumentation();

                if (!string.IsNullOrWhiteSpace(otlpEndpoint))
                {
                    metrics.AddOtlpExporter(opt => opt.Endpoint = new Uri(otlpEndpoint));
                }

                if (useConsoleExporter)
                {
                    metrics.AddConsoleExporter();
                }
            });

        builder.Services.AddHttpClient();

        var menuServiceUrl = builder.Configuration["ReverseProxy:Clusters:menu-cluster:Destinations:primary:Address"] ?? "http://localhost:5101";
        var orderServiceUrl = builder.Configuration["ReverseProxy:Clusters:orders-cluster:Destinations:primary:Address"] ?? "http://localhost:5102";
        var kitchenServiceUrl = builder.Configuration["ReverseProxy:Clusters:kitchen-cluster:Destinations:primary:Address"] ?? "http://localhost:5103";

        // Real health checks: pings each downstream service's own /health. This is separate
        // from (and a human-visible complement to) YARP's own active health checks below,
        // which only affect routing decisions and aren't otherwise visible via an endpoint.
        builder.Services.AddHealthChecks()
            .AddTypeActivatedCheck<DownstreamServiceHealthCheck>("menu-service", args: ["MenuService", menuServiceUrl])
            .AddTypeActivatedCheck<DownstreamServiceHealthCheck>("order-service", args: ["OrderService", orderServiceUrl])
            .AddTypeActivatedCheck<DownstreamServiceHealthCheck>("kitchen-service", args: ["KitchenService", kitchenServiceUrl]);

        var allowedOrigin = builder.Configuration["Cors:AllowedOrigin"] ?? "http://localhost:4200";
        builder.Services.AddCors(options =>
        {
            options.AddPolicy("Frontend", policy =>
                policy.WithOrigins(allowedOrigin)
                    .AllowAnyHeader()
                    .AllowAnyMethod()
                    .WithExposedHeaders(CorrelationIdMiddleware.HeaderName));
        });

        // Active health check monitoring (IActiveHealthCheckMonitor etc.) is registered
        // automatically by AddReverseProxy() itself in this version of YARP - there's no
        // public .AddActiveHealthChecks() builder method to opt in with (confirmed via
        // reflection: that method exists but on an internal class, so it isn't actually
        // callable from outside the YARP assembly despite some docs/examples showing it).
        // Each cluster's HealthCheck.Active config block in appsettings.json is what actually
        // turns probing on per-cluster.
        builder.Services.AddReverseProxy()
            .LoadFromConfig(builder.Configuration.GetSection("ReverseProxy"));

        var app = builder.Build();

        app.UseCors("Frontend");
        app.UseMiddleware<CorrelationIdMiddleware>();
        app.UseSerilogRequestLogging(options =>
        {
            options.MessageTemplate = "Proxied {RequestMethod} {RequestPath} -> {StatusCode} in {Elapsed:0.0} ms";
        });

        app.MapGet("/", () => Results.Ok(new
        {
            service = serviceName,
            message = "Tiffin Express API Gateway is running.",
            routes = new[] { "/api/menu", "/api/orders", "/api/kitchen", "/health" }
        }));

        app.MapHealthChecks("/health", new HealthCheckOptions { ResponseWriter = JsonHealthCheckWriter.WriteResponse });

        app.MapReverseProxy();

        app.Run();
    }
}
