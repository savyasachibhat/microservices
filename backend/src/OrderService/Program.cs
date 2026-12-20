using Microsoft.EntityFrameworkCore;
using OpenTelemetry.Resources;
using OpenTelemetry.Trace;
using OrderService.Data;
using OrderService.Messaging;
using OrderService.Middleware;
using OrderService.Services;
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
            });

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

        builder.Services.AddHttpContextAccessor();
        builder.Services.AddTransient<CorrelationIdDelegatingHandler>();

        var menuServiceUrl = builder.Configuration["Services:MenuServiceUrl"] ?? "http://localhost:5101";
        builder.Services.AddHttpClient<IMenuServiceClient, MenuServiceClient>(client =>
        {
            client.BaseAddress = new Uri(menuServiceUrl);
            client.Timeout = TimeSpan.FromSeconds(5);
        }).AddHttpMessageHandler<CorrelationIdDelegatingHandler>();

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
        }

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

        app.MapGet("/health", (IConfiguration config) => Results.Ok(new
        {
            service = serviceName,
            status = "Healthy",
            databaseProvider = config["Database:Provider"] ?? "InMemory",
            messagingProvider = config["Messaging:Provider"] ?? "RabbitMq",
            menuServiceUrl = config["Services:MenuServiceUrl"] ?? "http://localhost:5101"
        }));

        app.MapControllers();

        app.Run();
    }
}
