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

## What was added in the production-hardening pass

Everything in this section and the next was added in a dedicated follow-up pass, after the
original microservices/gateway/correlation-ID work above was already complete and working. Kept
separate from the rest of this README on purpose, so it's clear what's original project scope
and what's the later "what happens when things go wrong at scale" upgrade:

- **Resilience** — tool: `Microsoft.Extensions.Http.Resilience` (Polly under the hood). Used to
  wrap OrderService's HTTP call to MenuService in a composed retry → circuit breaker →
  per-attempt timeout pipeline, fixing a real bug where a MenuService outage used to hang every
  request for the full 5-second timeout instead of failing fast.
- **RabbitMQ retry + dead-letter queue** — tool: RabbitMQ's own TTL + dead-letter-exchange
  mechanics (no extra package - just topology/config). Used because the consumer code was found
  to be silently dropping failed messages; this gives failed messages a bounded number of
  automatic retries before landing in a terminal queue instead of vanishing.
- **Observability** — tools: `Microsoft.Extensions.Diagnostics.HealthChecks` (real health checks,
  replacing a hardcoded `"Healthy"` response) and `OpenTelemetry` + `OpenTelemetry.Exporter.Console`
  (metrics across all 4 services). Used so an operator can actually tell whether a dependency is
  down, instead of every service reporting healthy regardless of reality.
- **Data consistency** — pattern: the transactional outbox (plain EF Core, no extra package).
  Used because OrderService saved an order and published its event as two separate steps - if
  RabbitMQ was down at that exact moment, the order was saved but the kitchen never found out.
  The outbox makes the save and the "to-be-published" record atomic.
- **Architecture** — tool: `MediatR` (pinned to `12.4.1` specifically for its license - see the
  architecture section below). Used to refactor OrdersController from containing all the business
  logic directly into CQRS: the controller only translates HTTP ↔ command/query now.
- **Load testing** — tool: k6. Used to measure, not just claim, the actual effect of the
  resilience pipeline above - a baseline scenario and a MenuService-outage scenario, compared.

See below for the full detail on each, including what's verified live vs. not.

## Production hardening

**Status: resilience, observability, and the outbox pattern verified live; CQRS verified live and via tests; load testing written but not yet run (see caveat below).** Added after the original microservices/gateway/correlation-ID work above, specifically targeting "what happens when things go wrong at scale" - the kind of production concern a basic CRUD demo doesn't surface.

### Resilience (Polly)

`OrderService`'s call to `MenuService` is wrapped in an explicit 3-stage pipeline (`Microsoft.Extensions.Http.Resilience`, Polly under the hood) instead of the one-line default handler, so each piece's purpose is visible in the code: **retry** (3 attempts, exponential backoff with jitter) → **circuit breaker** (opens after a 50% failure ratio over a 10s window, stays open 15s) → **per-attempt timeout** (2s). This directly fixes a real, already-documented bug: before this, *every single request* during a MenuService outage took the full 5-second `HttpClient.Timeout` before returning 503, for the entire outage, with no recovery mechanism.

**Verified live, the full lifecycle**: stopped MenuService, confirmed the first request paid the retry cost (~9.2s) then the circuit opened (`OnCircuitOpened` in the logs); every subsequent request failed in ~10ms instead of hanging (`BrokenCircuitException`, mapped to a clean 503); restarted MenuService, confirmed the circuit's half-open probe succeeded and normal order placement resumed (261ms, 201 Created). A deterministic automated test (`OrderServiceResilienceTests`) exercises the real pipeline (not a mock) by swapping only the innermost HTTP handler for one that counts invocations - proving retries happen and that an open circuit stops hitting the network entirely, without any real timing dependency.

### RabbitMQ: real TTL-retry + dead-letter queue

Found during the audit: despite looking like it had retry/DLQ handling, the consumer code actually **silently dropped** any message that failed to process (`BasicNackAsync(..., requeue: false)` with no dead-letter exchange ever declared - RabbitMQ just discards it). Replaced with the standard TTL-based retry pattern: a failed message dead-letters into a side "retry" queue with a 10s TTL, which dead-letters it *again* once the TTL expires - landing it back in the main queue for another attempt, tracked via RabbitMQ's own `x-death` header (not a custom counter). After 3 attempts, it goes to a terminal DLQ instead of retrying forever.

**Not live-verified** - no RabbitMQ broker was available in the environment this was built in (no Docker, no native install). The x-death parsing logic *is* covered by a pure unit test (`RabbitMqRetryTopologyTests`, 4 tests) against RabbitMQ's documented header format, but the actual queue/exchange topology and TTL behavior need a real broker to confirm. Flagged clearly rather than claimed as working.

### Observability: real health checks + metrics

The old `/health` endpoints on all 4 services returned a hardcoded `"status": "Healthy"` regardless of whether anything was actually working. Replaced with real `Microsoft.Extensions.Diagnostics.HealthChecks` checks: each data-owning service checks its own `DbContext` and (when using RabbitMQ) actually opens a connection to the broker; `OrderService` additionally checks MenuService's reachability; `ApiGateway` aggregates all 3 downstream services' real `/health` status into one view, on top of YARP's own built-in active health-check monitoring (config-driven per cluster - there's no public builder method to opt in with in this YARP version, confirmed via reflection after training-data-recalled code didn't compile).

**Two real bugs found and fixed via live testing** (not assumed from the design alone):
1. **Cascading timeouts.** `OrderService`'s own MenuService-reachability check and the Gateway's check of `OrderService` both used the same 3s timeout - when MenuService was down, OrderService correctly took ~3s to report itself "Degraded," but that pushed its own `/health` response past the Gateway's 3s budget for calling *it*, so the Gateway incorrectly reported OrderService as fully "Unreachable" instead of merely degraded. Fixed by making inner timeouts meaningfully shorter than whatever calls them (1.5s inner, 4s outer), not the same number.
2. **Degraded flattened to Healthy.** ASP.NET Core's health middleware returns HTTP 200 for both `Healthy` and `Degraded` overall status - the Gateway's downstream check was only looking at the status code, so a genuinely degraded OrderService looked fully healthy from the Gateway's view. Fixed by parsing the real `status` field out of the downstream JSON body instead of inferring from the HTTP status code alone.

Also added: OpenTelemetry metrics (ASP.NET Core, HttpClient, and .NET runtime instrumentation) alongside the existing tracing, plus a custom `OrderService.Business` meter (`orders.placed`, `orders.rejected` tagged by reason, `outbox.published`, `outbox.publish_failures`) - **verified live** via the OTel console exporter, confirming the custom counter actually increments and exports, not just compiles.

### Data consistency: the outbox pattern

Found via the audit: `OrderService` saved the order to its database, then published `OrderPlacedEvent` to RabbitMQ as a completely separate step - a classic dual-write problem. If RabbitMQ was down at that exact moment, the order was already committed, the client got a 502, and the kitchen never found out, with no retry.

Fixed with the standard outbox pattern: the `Order` row and an `OutboxMessage` row are added to the same `DbContext` and saved in **one** transaction. A background `OutboxDispatcher` polls for unpublished messages every 2 seconds and publishes them, retrying indefinitely on failure (unlike the RabbitMQ-side DLQ above, there's no "poison payload" here - only "the broker isn't reachable yet," so it doesn't give up).

**Verified via a real integration test, not just reasoning about it**: `OutboxDispatcherTests` uses a publisher that fails twice then succeeds, confirms the order is saved and returned to the client **immediately** (the controller never waits on the publisher at all anymore), confirms the `OutboxMessage` row exists and is unpublished while the publisher is still failing, then confirms the event is eventually delivered with `Attempts == 2` once the dispatcher retries past the simulated outage.

### Architecture: CQRS (MediatR)

`OrdersController` previously contained all the business logic directly (menu lookup, resilience exception handling, the outbox write). Refactored to CQRS: the controller now only translates HTTP ↔ command/query (`PlaceOrderCommand`, `GetOrderByIdQuery`, `GetAllOrdersQuery`), with all the actual logic living in handlers under `Orders/`, independent of ASP.NET Core. Uses `MediatR` **12.4.1** deliberately, not the latest version - MediatR 15.x relicensed to a dual RPL-1.5/commercial model in 2025, and 12.4.1 is the last version released under the original, unencumbered Apache-2.0 license (confirmed by reading the installed package's own `.nuspec`, not assumed from the version number).

**Verified live** (placed a real order through the gateway → CQRS → outbox → resilience stack end to end, got the correct response) and via the full test suite (all 21 tests, including the circuit-breaker and outbox tests above, pass unchanged through the new CQRS layer).

### Load testing (k6)

A k6 script (`load-test/order-placement.js`) exists to measure order-placement latency/error rate in two phases - MenuService healthy vs. MenuService down - specifically to show the circuit breaker's fail-fast behavior under load, not just under one manual request. **Not run anywhere yet**: k6 could be *installed* via `winget` in the environment this was built in, but actually *executing* `k6.exe` was blocked outright ("Access is denied" - the same endpoint-security restriction that's blocked installers throughout this whole portfolio), confirmed by trying two different invocation methods before giving up rather than after one failure. See `load-test/README.md` for exact run instructions and what the numbers should look like once it runs somewhere k6 actually works.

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

21 automated backend tests covering:
- `ApiGateway`: correlation-ID generation/preservation (tested against `/`, not `/health`, since `/health` now genuinely depends on downstream reachability), and `/health` reporting each real downstream service by name.
- `MenuService`: seeded Indian tiffin menu, `404` for unknown item, toggling availability via `PATCH`.
- `OrderService`: server-side price lookup via `IMenuServiceClient`, preserving `X-Correlation-Id`, publishing `OrderPlacedEvent`, `409` on sold-out items, `404` on unknown items, `503` when `MenuService` is down.
- `KitchenService`: status workflow rules, advancing a ticket and publishing `KitchenStatusChangedEvent` with the original `CorrelationId`, `409` on already-delivered orders, `404` on unknown orders.
- Correlation propagation: `CorrelationIdDelegatingHandler` copies `X-Correlation-Id` onto outgoing `HttpClient` requests.
- **Production hardening**: `OrderServiceResilienceTests` (real Polly pipeline - retry then circuit-open, via a counting fake handler, no network or timing dependency), `RabbitMqRetryTopologyTests` (4 tests, x-death header parsing), `OutboxDispatcherTests` (the actual atomicity + retry-until-delivered guarantee, with a publisher that fails twice then succeeds).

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
| `Microsoft.Extensions.Http.Resilience` | `11.1.0` | `OrderService` | Polly-based retry/circuit-breaker/timeout pipeline on the call to `MenuService` |
| `Microsoft.Extensions.Diagnostics.HealthChecks.EntityFrameworkCore` | `10.0.1` | `Menu`, `Order`, `Kitchen` | Real `DbContext` health checks (pinned to `10.0.1` - the `11.0.1` latest only targets `net11.0`, these services are `net10.0`) |
| `OpenTelemetry.Instrumentation.Runtime` | `1.22.0` | All 4 | GC/thread-pool/process metrics alongside the existing tracing |
| `OpenTelemetry.Exporter.Console` | `1.22.0` | All 4 | Lets traces/metrics be verified locally (`OpenTelemetry:UseConsoleExporter=true`) without needing a real OTLP collector running |
| `MediatR` | `12.4.1` | `OrderService` | CQRS command/query dispatch - pinned to the last Apache-2.0-licensed version before MediatR 15.x's 2025 relicensing to RPL-1.5/commercial |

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
      ApiGateway/               # YARP gateway + CorrelationIdMiddleware + downstream health checks (:5100)
      MenuService/              # Meal catalog, availability, MenuDbContext (:5101)
      OrderService/             # Orders/ (CQRS commands+queries), outbox pattern, Polly resilience, RabbitMQ pub/sub (:5102)
      KitchenService/           # Tickets, workflow, RabbitMQ pub/sub + DLQ retry topology (:5103)
    tests/
      TiffinExpress.Tests/      # 21 tests across gateway + all 3 services (zero live infra)
  load-test/                    # k6 script + runbook for order-placement resilience (written, not yet run - see README)
  frontend/                     # Angular 20 dashboard talking only to ApiGateway (:4200)
```

## Switching to real SQL Server later

1. In each service's `appsettings.json`, change `"Database": { "Provider": "InMemory" }` to `"Provider": "SqlServer"`.
2. Verify `ConnectionStrings:DefaultConnection` points at your SQL Server / LocalDB instance.
3. Each service calls `db.Database.EnsureCreated()` on startup—or generate formal EF Core migrations with `dotnet-ef` if you want versioned schema history.
