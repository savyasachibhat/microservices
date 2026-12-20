# Project 10 — Tiffin Express (Microservices & System Design)

A simple Indian tiffin ordering system built as **3 independent .NET microservices**, **1 YARP API Gateway**, **RabbitMQ**, and a **live Angular dashboard**. This is project 10 of the [backend portfolio](../ROADMAP.md).

The goal is to show how microservices actually talk to each other in production—without over-engineering the business logic:

1. **API Gateway (`YARP`)** — one entry point (`http://localhost:5100`) that routes browser requests to the right service.
2. **Service-to-service communication (sync + async)** — `OrderService` calls `MenuService` over **HTTP** to check stock and real prices, and talks to `KitchenService` over **RabbitMQ events** so neither service blocks or knows the other's database.
3. **Distributed logging & tracing (`Serilog` + `OpenTelemetry`)** — every request gets one `X-Correlation-Id` (plus W3C `traceparent`) that travels through the gateway, HTTP calls, and RabbitMQ message headers, so you can follow a single order across all 4 services' logs.

## How a single order flows

```
Angular UI (:4200)
   │  POST /api/orders
   ▼
ApiGateway (:5100)  [YARP]  ── assigns X-Correlation-Id, logs request
   │
   ▼
OrderService (:5102)
   ├── 1. Sync HTTP GET /api/menu/{id} ──► MenuService (:5101)  [checks availability & real price]
   ├── 2. Saves order in its own DB (OrderDbContext)
   └── 3. Publishes OrderPlacedEvent ──► RabbitMQ (exchange: tiffin.events, key: order.placed)
                                               │
                                               ▼
                                         KitchenService (:5103)
                                           ├── Creates KitchenTicket in its own DB
                                           └── On "Advance Status": publishes KitchenStatusChangedEvent
                                                       │
                                                       ▼
                                                 OrderService updates order status automatically
```

Notice the **database-per-service** design: `MenuService`, `OrderService`, and `KitchenService` each own their own `DbContext` and never read each other's tables.

## Why these specific tools were chosen

- **YARP (`Yarp.ReverseProxy`) instead of Ocelot** — YARP is Microsoft's official, actively maintained reverse proxy for modern .NET. Routes and upstream addresses live cleanly in `appsettings.json` (and can be overridden with environment variables in Docker).
- **Serilog + OpenTelemetry** — the standard modern .NET observability pairing. Serilog writes structured logs (readable text in dev, compact JSON when `Logging:UseJson=true` for log tools in production), and every log line includes `ServiceName`, `CorrelationId`, and `TraceId`. OpenTelemetry creates W3C traces across ASP.NET Core, `HttpClient`, and RabbitMQ publish/consume spans—and stays ready to export to Jaeger, Grafana Tempo, or the .NET Aspire Dashboard by setting `OpenTelemetry:OtlpEndpoint`.
- **Both sync HTTP and async RabbitMQ** — HTTP is used when `OrderService` needs an immediate answer ("is this dish available and what does it cost?"). RabbitMQ events are used when notifying the kitchen doesn't need to block the customer's checkout—and when the kitchen advances a ticket back to `OrderService`.

## No real database required yet (ready to connect)

Each service defaults to `Database:Provider = "InMemory"` so you can run all 4 services immediately without SQL Server setup. When you're ready to connect a real database, change `Database:Provider` to `"SqlServer"` and update `ConnectionStrings:DefaultConnection` in each service's `appsettings.json` (LocalDB connection strings are already included).

Automated tests (`dotnet test`) also swap RabbitMQ for in-memory event buses (`InMemoryOrderEventBus`, `InMemoryKitchenEventBus`), so tests never need SQL Server or a live broker.

## Running locally

**1. Make sure RabbitMQ is running** on `localhost:5672` (Management UI at `http://localhost:15672`, login `guest`/`guest`). See [Project 6](../06-order-events/backend/README.md) if you need setup instructions (native Windows install or Docker `rabbitmq:4-management`).

**2. Start the 4 backend services** (in 4 terminals from `backend/`):
```bash
dotnet run --project src/MenuService
dotnet run --project src/OrderService
dotnet run --project src/KitchenService
dotnet run --project src/ApiGateway
```
Watch the console logs across all 4 windows when you place an order—you'll see the exact same `[Corr:req-...]` ID jump from `ApiGateway` → `OrderService` → `MenuService` → `KitchenService`.

| Service | URL | Swagger |
|---|---|---|
| `ApiGateway` | `http://localhost:5100` | *(gateway `/health`)* |
| `MenuService` | `http://localhost:5101` | `http://localhost:5101/swagger` |
| `OrderService` | `http://localhost:5102` | `http://localhost:5102/swagger` |
| `KitchenService` | `http://localhost:5103` | `http://localhost:5103/swagger` |

**3. Start the Angular dashboard** (in a 5th terminal):
```bash
cd frontend
npm install
npm start
```
Open `http://localhost:4200`. Every browser call goes strictly to `http://localhost:5100` (`ApiGateway`). Place an order, then click **Advance Status →** in the Kitchen board and watch the matching order update automatically via RabbitMQ. Click any order/ticket (or the top **Last X-Correlation-Id** pill) to highlight matching entries across both services.

## Tests & build

```bash
# Backend (no SQL Server or RabbitMQ needed)
cd backend
dotnet test

# Frontend build
cd frontend
npm run build
```

14 automated backend tests covering:
- `ApiGateway`: `/health`, generating `X-Correlation-Id` when missing, preserving caller-supplied IDs.
- `MenuService`: seeded Indian tiffin menu, `404` for unknown item, toggling availability via `PATCH`.
- `OrderService`: server-side price lookup via `IMenuServiceClient`, preserving `X-Correlation-Id`, publishing `OrderPlacedEvent`, `409` on sold-out items, `404` on unknown items, `503` when `MenuService` is down.
- `KitchenService`: status workflow rules, advancing a ticket and publishing `KitchenStatusChangedEvent` with the original `CorrelationId`, `409` on already-delivered orders, `404` on unknown orders.
- Correlation propagation: `CorrelationIdDelegatingHandler` copies `X-Correlation-Id` onto outgoing `HttpClient` requests.

## Tools, packages & software

**Software & runtime**

| Item | Version | Why it's used |
|---|---|---|
| .NET SDK / ASP.NET Core | `net10.0` | Builds and runs the API Gateway and all 3 microservices |
| Node.js / npm | `v22.12+` / `10` | Installs dependencies and runs the Angular 20 dashboard (Angular CLI 20 requires Node `>=20.19` or `>=22.12`) |
| Erlang/OTP + RabbitMQ Server | `29.2` + `4.4.2` (or Docker `rabbitmq:4-management`) | Message broker carrying `order.placed` and `kitchen.status` events (`5672` AMQP, `15672` UI) |
| SQL Server LocalDB *(optional later)* | Ready to connect | Configured in `appsettings.json` when switching `Database:Provider` from `InMemory` to `SqlServer` |
| OTLP Trace Collector *(optional)* | Ready to connect | Plug in Jaeger, Tempo, or .NET Aspire Dashboard by setting `OpenTelemetry:OtlpEndpoint` |

**Backend packages**

| Package | Version | Used by | Why it's used |
|---|---|---|---|
| `Yarp.ReverseProxy` | `2.3.0` | `ApiGateway` | Microsoft's official .NET reverse proxy for routing requests and forwarding headers |
| `Serilog.AspNetCore` | `11.0.1` | All 4 | Structured logging enriched with `ServiceName`, `CorrelationId`, and `TraceId` |
| `Serilog.Formatting.Compact` | `3.1.0` | All 4 | Optional compact JSON log output (`Logging:UseJson=true`) for production log shippers |
| `OpenTelemetry.Extensions.Hosting` | `1.22.0` | All 4 | Integrates OpenTelemetry distributed tracing into ASP.NET Core startup |
| `OpenTelemetry.Instrumentation.AspNetCore` | `1.22.0` | All 4 | Automatically traces incoming HTTP requests and reads W3C `traceparent` headers |
| `OpenTelemetry.Instrumentation.Http` | `1.22.0` | All 4 | Automatically traces outgoing `HttpClient` calls and propagates `traceparent` |
| `OpenTelemetry.Exporter.OpenTelemetryProtocol` | `1.22.0` | All 4 | Exports traces via standard OTLP when `OpenTelemetry:OtlpEndpoint` is configured |
| `RabbitMQ.Client` | `7.3.1` | `OrderService`, `KitchenService` | Official .NET client for publishing and consuming events over AMQP with correlation headers |
| `Microsoft.EntityFrameworkCore.InMemory` | `10.0.1` | `Menu`, `Order`, `Kitchen` | Default zero-setup database provider for dev (no real DB needed yet) and tests |
| `Microsoft.EntityFrameworkCore.SqlServer` | `10.0.1` | `Menu`, `Order`, `Kitchen` | Ready-to-use provider when switching `Database:Provider` to `SqlServer` |
| `Swashbuckle.AspNetCore` | `11.0.1` | `Menu`, `Order`, `Kitchen` | Serves Swagger UI for inspecting and testing each microservice individually |
| `System.Security.Cryptography.Pkcs` | `9.0.23` | `Menu`, `Order`, `Kitchen` | Explicit version pin for cryptographic support needed by SQL Server libraries |
| `System.Text.Json` | `11.0.1` | All 4 | Explicit pin past vulnerable `11.0.0` transitive version (clears NuGet `NU1903` warnings) |

**Frontend packages (`frontend/`)**

| Package | Version | Why it's used |
|---|---|---|
| `@angular/*` (`common`, `compiler`, `core`, `forms`, `platform-browser`) | `^20.3.0` | Builds the standalone Tiffin Express dashboard |
| `rxjs` | `~7.8.0` | Handles async HTTP calls to `ApiGateway` |
| `zone.js` | `~0.15.0` | Drives Angular's automatic change detection on polling updates |
| `tslib` | `^2.3.0` | Shared runtime helper functions generated by TypeScript |
| `@angular/cli`, `@angular/build`, `@angular/compiler-cli` | `^20.3.x` | Dev server, compiler, and production build tooling |
| `typescript` | `~5.9.2` | Type-safe frontend code |

**Backend testing packages (`backend/tests/TiffinExpress.Tests/`)**

| Package | Version | Why it's used |
|---|---|---|
| `xunit` | `2.9.3` | Runs unit and integration tests across all 4 backend projects |
| `xunit.runner.visualstudio` | `3.1.4` | Lets `dotnet test` and Visual Studio discover and run xUnit tests |
| `FluentAssertions` | `7.2.0` | Makes test assertions easy to read |
| `Microsoft.NET.Test.Sdk` | `17.14.1` | Core test runner platform used by `dotnet test` |
| `Microsoft.AspNetCore.Mvc.Testing` | `10.0.1` | Boots each service in memory for full HTTP integration tests without live infra |
| `coverlet.collector` | `6.0.4` | Collects code coverage data when running tests |

## Folder structure

```
10-microservices-tiffin/
  README.md
  docker-compose.yml            # Ready-to-run compose template (RabbitMQ + 4 services)
  .github/workflows/ci.yml      # GitHub Actions: dotnet test + Angular build
  backend/
    TiffinExpress.slnx
    src/
      ApiGateway/               # YARP gateway + CorrelationIdMiddleware (:5100)
      MenuService/              # Meal catalog, availability, MenuDbContext (:5101)
      OrderService/             # Orders, HTTP MenuServiceClient, RabbitMQ pub/sub (:5102)
      KitchenService/           # Tickets, workflow, RabbitMQ pub/sub (:5103)
    tests/
      TiffinExpress.Tests/      # 14 tests across gateway + all 3 services (zero live infra)
  frontend/                     # Angular 20 dashboard talking only to ApiGateway (:4200)
```

## Switching to real SQL Server later

1. In each service's `appsettings.json`, change `"Database": { "Provider": "InMemory" }` to `"Provider": "SqlServer"`.
2. Verify `ConnectionStrings:DefaultConnection` points at your SQL Server / LocalDB instance.
3. Each service calls `db.Database.EnsureCreated()` on startup—or generate formal EF Core migrations with `dotnet-ef` if you want versioned schema history.
