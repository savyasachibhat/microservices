# Load testing — order placement resilience

**Status: script written and reviewed carefully, but not actually run anywhere yet.** k6 could
be installed via `winget` in the environment this was built in, but *executing* `k6.exe` was
blocked outright ("Access is denied", the same endpoint-security block that's affected
installers throughout this whole portfolio on this machine) — confirmed by trying both a
direct invocation and `Start-Process`, not assumed after one failure. This needs to actually run
on a machine where k6 works (e.g. at home) before any of the "expected" numbers below can be
trusted as real.

## What this tests

`order-placement.js` hits `POST /api/orders` through the gateway (`http://localhost:5100` by
default), in two phases, to get a genuine before/after picture of the Polly resilience work
(retry → circuit breaker → per-attempt timeout on OrderService's call to MenuService — see the
main project README's Milestone/resilience section):

```powershell
# Phase 1 - MenuService healthy
k6 run --env SCENARIO=baseline order-placement.js

# Phase 2 - stop MenuService first, then:
k6 run --env SCENARIO=outage order-placement.js
```

Both phases run against the **current** code (resilience already built in) - there's no toggle
to disable Polly and re-test the old behavior, because the old code (a flat 5-second
`HttpClient.Timeout`, no retry, no circuit breaker - see git history before this round of
changes) no longer exists in this branch. The honest comparison this load test actually gives
you is **phase 1 vs phase 2 of the current code**, which is still the meaningful one: does a
dependency outage degrade response time for a few seconds, or for the whole outage?

## The "before" baseline (from reading the old code, not from re-running it)

Documented here as a known fact about the prior implementation's structure, not a live
measurement — worth being explicit about the difference:

- **Old code**: `client.Timeout = TimeSpan.FromSeconds(5)`, no retry, no circuit breaker. Every
  single request during a MenuService outage would take up to 5 seconds before returning a 503
  - for the entire duration of the outage, with no recovery mechanism faster than MenuService
  itself coming back.
- **New code** (what this load test should actually measure): the first handful of requests
  during an outage pay a retry cost (up to ~6s: 3 retries × up to 2s per-attempt timeout) before
  the circuit breaker trips (confirmed live manually earlier in this project's development -
  see the main README). After that, requests should fail in single-digit milliseconds (a 503
  "circuit open" response, no network call attempted at all) until the breaker's 15-second
  break duration elapses and it probes MenuService again.

## Running it and recording real numbers

1. Start MenuService, OrderService, KitchenService, and ApiGateway (`Messaging:Provider` can be
   `InMemory` for this - the load test doesn't touch RabbitMQ).
2. Run the `baseline` scenario. Record: success rate, p50/p95 latency from k6's summary output.
3. Stop MenuService.
4. Run the `outage` scenario. Record: `circuit_open_responses` count and
   `circuit_open_latency_ms` p95 (should be very low, single-digit-to-low-double-digit ms) vs.
   `success_latency_ms` from phase 1.
5. Compare phase 2's `circuit_open_latency_ms` against the "before" baseline above (up to 5s per
   request, every request, for the whole outage) - that gap is the actual, demonstrable value
   of the circuit breaker.
6. Restart MenuService before using the app normally again.

## Custom metrics in the script

Beyond k6's built-in `http_req_duration`/`http_req_failed`:

| Metric | What it means |
|---|---|
| `success_responses` / `success_latency_ms` | Orders that placed successfully (201) |
| `circuit_open_responses` / `circuit_open_latency_ms` | Requests that failed fast because the circuit breaker was open - the key number for phase 2 |
| `other_error_responses` | Anything else (404/409 from the fixed seed data, or a genuine bug) - should be near-zero in both phases given the fixed `menuItemId: 1` payload |
