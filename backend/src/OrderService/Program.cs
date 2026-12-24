using System.Net.Sockets;
using Microsoft.AspNetCore.Diagnostics.HealthChecks;
using Microsoft.Extensions.Http.Resilience;
using Microsoft.EntityFrameworkCore;
using OpenTelemetry.Metrics;
using OpenTelemetry.Resources;
using OpenTelemetry.Trace;
using OrderService.Data;
using OrderService.HealthChecks;
using OrderService.Messaging;
using OrderService.Middleware;
using OrderService.Observability;
using OrderService.Services;
using Polly;
using Polly.CircuitBreaker;
using Polly.Retry;
using Polly.Timeout;
using Serilog;
using Serilog.Formatting.Compact;

namespace OrderService;

public class Program
{
    public static void Main(string[] args)
    {
        const string serviceName = "OrderService";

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
        builder.Services.AddMetrics();
        builder.Services.AddSingleton<OrderMetrics>();
        builder.Services.AddOpenTelemetry()
            .ConfigureResource(r => r.AddService(serviceName))
            .WithTracing(tracing =>
            {
                tracing
                    .AddAspNetCoreInstrumentation()
                    .AddHttpClientInstrumentation()
                    .AddSource("OrderService.Messaging");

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
                    .AddRuntimeInstrumentation()
                    .AddMeter(OrderMetrics.MeterName);

                if (!string.IsNullOrWhiteSpace(otlpEndpoint))
                {
                    metrics.AddOtlpExporter(opt => opt.Endpoint = new Uri(otlpEndpoint));
                }

                if (useConsoleExporter)
                {
                    metrics.AddConsoleExporter();
                }
            });

        // CQRS (MediatR): controllers dispatch commands/queries instead of containing business
        // logic directly - see Orders/PlaceOrderCommand.cs, Orders/GetOrderByIdQuery.cs,
        // Orders/GetAllOrdersQuery.cs.
        builder.Services.AddMediatR(cfg => cfg.RegisterServicesFromAssemblyContaining<Program>());

        builder.Services.AddDbContext<OrderDbContext>(options =>
        {
            var provider = builder.Configuration["Database:Provider"] ?? "InMemory";
            if (string.Equals(provider, "SqlServer", StringComparison.OrdinalIgnoreCase))
            {
                options.UseSqlServer(builder.Configuration.GetConnectionString("DefaultConnection"));
            }
            else
            {
                var dbName = builder.Configuration["Database:InMemoryName"] ?? "TiffinOrderDb";
                options.UseInMemoryDatabase(dbName);
            }
        });

        var healthChecksBuilder = builder.Services.AddHealthChecks()
            .AddDbContextCheck<OrderDbContext>("database")
            .AddCheck<MenuServiceHealthCheck>("menu-service");

        builder.Services.AddHttpContextAccessor();
        builder.Services.AddTransient<CorrelationIdDelegatingHandler>();

        // Resilience (Polly, via Microsoft.Extensions.Http.Resilience): fixes the documented
        // "MenuService down -> every order fails immediately with 503" behavior. Composed
        // explicitly (retry, then circuit breaker, then a per-attempt timeout) rather than the
        // one-line AddStandardResilienceHandler() default, so each piece's purpose is visible:
        //   - Retry: a single blip (one dropped connection) self-heals without the caller
        //     ever seeing an error.
        //   - Circuit breaker: once MenuService is genuinely down, stop hammering it with
        //     retries on every request - fail fast instead, and give it time to recover.
        //   - Per-attempt timeout: bounds how long a single attempt can hang, so a MenuService
        //     that accepts the connection but never responds doesn't tie up a thread for the
        //     outer HttpClient.Timeout's full duration on every retry attempt.
        var menuServiceUrl = builder.Configuration["Services:MenuServiceUrl"] ?? "http://localhost:5101";
        builder.Services.AddHttpClient<IMenuServiceClient, MenuServiceClient>(client =>
        {
            client.BaseAddress = new Uri(menuServiceUrl);
            // Outer backstop only - the resilience pipeline's own timeout (below) is what
            // normally governs a single attempt; this just bounds the worst case across all
            // retries combined.
            client.Timeout = TimeSpan.FromSeconds(15);
        })
        .AddHttpMessageHandler<CorrelationIdDelegatingHandler>()
        .AddResilienceHandler("menu-service-pipeline", pipelineBuilder =>
        {
            pipelineBuilder.AddRetry(new HttpRetryStrategyOptions
            {
                MaxRetryAttempts = 3,
                BackoffType = DelayBackoffType.Exponential,
                UseJitter = true,
                Delay = TimeSpan.FromMilliseconds(200),
                ShouldHandle = new PredicateBuilder<HttpResponseMessage>()
                    .Handle<HttpRequestException>()
                    .Handle<SocketException>()
                    .Handle<TimeoutRejectedException>(),
            });

            pipelineBuilder.AddCircuitBreaker(new HttpCircuitBreakerStrategyOptions
            {
                FailureRatio = 0.5,
                MinimumThroughput = 4,
                SamplingDuration = TimeSpan.FromSeconds(10),
                BreakDuration = TimeSpan.FromSeconds(15),
                ShouldHandle = new PredicateBuilder<HttpResponseMessage>()
                    .Handle<HttpRequestException>()
                    .Handle<SocketException>()
                    .Handle<TimeoutRejectedException>(),
            });

            pipelineBuilder.AddTimeout(TimeSpan.FromSeconds(2));
        });

        var messagingProvider = builder.Configuration["Messaging:Provider"] ?? "RabbitMq";
        if (string.Equals(messagingProvider, "InMemory", StringComparison.OrdinalIgnoreCase))
        {
            builder.Services.AddSingleton<InMemoryOrderEventBus>();
            builder.Services.AddSingleton<IOrderEventPublisher>(sp => sp.GetRequiredService<InMemoryOrderEventBus>());
        }
        else
        {
            builder.Services.AddSingleton<IOrderEventPublisher, RabbitMqOrderEventPublisher>();
            builder.Services.AddHostedService<KitchenStatusConsumer>();
            healthChecksBuilder.AddCheck<RabbitMqHealthCheck>("rabbitmq");
        }

        // Outbox pattern (see OutboxDispatcher) - needed regardless of which IOrderEventPublisher
        // is in play, since OrdersController no longer publishes directly; it only writes the
        // OutboxMessage row atomically alongside the Order.
        builder.Services.AddHostedService<OutboxDispatcher>();

        builder.Services.AddControllers();
        builder.Services.AddEndpointsApiExplorer();
        builder.Services.AddSwaggerGen();

        var app = builder.Build();

        using (var scope = app.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<OrderDbContext>();
            db.Database.EnsureCreated();
            OrderDbSeeder.Seed(db);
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
