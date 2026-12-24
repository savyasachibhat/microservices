using KitchenService.Data;
using KitchenService.HealthChecks;
using KitchenService.Messaging;
using KitchenService.Middleware;
using Microsoft.AspNetCore.Diagnostics.HealthChecks;
using Microsoft.EntityFrameworkCore;
using OpenTelemetry.Metrics;
using OpenTelemetry.Resources;
using OpenTelemetry.Trace;
using Serilog;
using Serilog.Formatting.Compact;

namespace KitchenService;

public class Program
{
    public static void Main(string[] args)
    {
        const string serviceName = "KitchenService";

        var builder = WebApplication.CreateBuilder(args);

        builder.Host.UseSerilog((context, services, loggerConfig) =>
        {
            loggerConfig
                .ReadFrom.Configuration(context.Configuration)
                .Enrich.FromLogContext()
                .Enrich.WithProperty("ServiceName", serviceName)
                .MinimumLevel.Information()
                .MinimumLevel.Override("Microsoft.AspNetCore", Serilog.Events.LogEventLevel.Warning)
                .MinimumLevel.Override("Microsoft.EntityFrameworkCore", Serilog.Events.LogEventLevel.Warning);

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
                    .AddHttpClientInstrumentation()
                    .AddSource("KitchenService.Messaging");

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

        builder.Services.AddDbContext<KitchenDbContext>(options =>
        {
            var provider = builder.Configuration["Database:Provider"] ?? "InMemory";
            if (string.Equals(provider, "SqlServer", StringComparison.OrdinalIgnoreCase))
            {
                options.UseSqlServer(builder.Configuration.GetConnectionString("DefaultConnection"));
            }
            else
            {
                var dbName = builder.Configuration["Database:InMemoryName"] ?? "TiffinKitchenDb";
                options.UseInMemoryDatabase(dbName);
            }
        });

        var healthChecksBuilder = builder.Services.AddHealthChecks()
            .AddDbContextCheck<KitchenDbContext>("database");

        var messagingProvider = builder.Configuration["Messaging:Provider"] ?? "RabbitMq";
        if (string.Equals(messagingProvider, "InMemory", StringComparison.OrdinalIgnoreCase))
        {
            builder.Services.AddSingleton<InMemoryKitchenEventBus>();
            builder.Services.AddSingleton<IKitchenEventPublisher>(sp => sp.GetRequiredService<InMemoryKitchenEventBus>());
        }
        else
        {
            builder.Services.AddSingleton<IKitchenEventPublisher, RabbitMqKitchenEventPublisher>();
            builder.Services.AddHostedService<OrderPlacedConsumer>();
            healthChecksBuilder.AddCheck<RabbitMqHealthCheck>("rabbitmq");
        }

        builder.Services.AddControllers();
        builder.Services.AddEndpointsApiExplorer();
        builder.Services.AddSwaggerGen();

        var app = builder.Build();

        using (var scope = app.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<KitchenDbContext>();
            db.Database.EnsureCreated();
            KitchenDbSeeder.Seed(db);
        }

        app.UseMiddleware<CorrelationIdMiddleware>();
        app.UseSerilogRequestLogging();

        if (app.Environment.IsDevelopment())
        {
            app.UseSwagger();
            app.UseSwaggerUI();
        }

        app.MapHealthChecks("/health", new HealthCheckOptions { ResponseWriter = JsonHealthCheckWriter.WriteResponse });

        app.MapControllers();

        app.Run();
    }
}
