using ApiGateway.Middleware;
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
            });

        var allowedOrigin = builder.Configuration["Cors:AllowedOrigin"] ?? "http://localhost:4200";
        builder.Services.AddCors(options =>
        {
            options.AddPolicy("Frontend", policy =>
                policy.WithOrigins(allowedOrigin)
                    .AllowAnyHeader()
                    .AllowAnyMethod()
                    .WithExposedHeaders(CorrelationIdMiddleware.HeaderName));
        });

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

        app.MapGet("/health", (IConfiguration config) => Results.Ok(new
        {
            service = serviceName,
            status = "Healthy",
            upstreams = new
            {
                menu = config["ReverseProxy:Clusters:menu-cluster:Destinations:primary:Address"],
                orders = config["ReverseProxy:Clusters:orders-cluster:Destinations:primary:Address"],
                kitchen = config["ReverseProxy:Clusters:kitchen-cluster:Destinations:primary:Address"]
            }
        }));

        app.MapReverseProxy();

        app.Run();
    }
}
