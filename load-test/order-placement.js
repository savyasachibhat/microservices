// k6 load test for POST /api/orders, run through the ApiGateway (port 5100 by default).
//
// NOT RUN YET IN THE ENVIRONMENT THIS WAS WRITTEN IN - k6 could be installed via winget here,
// but actually *executing* k6.exe was blocked ("Access is denied", the same endpoint-security
// block that's affected installers throughout this whole portfolio). Written carefully against
// k6's documented API, but needs to actually run on a machine where k6 works (e.g. at home) to
// get real numbers - don't trust the "expected behavior" comments below until it's been run.
//
// Two phases, run one after the other, to get a genuine before/after comparison of the
// resilience work (Polly retry + circuit breaker on OrderService -> MenuService):
//
//   Phase 1 - baseline (MenuService healthy):
//     k6 run --env SCENARIO=baseline order-placement.js
//
//   Phase 2 - MenuService down (stop MenuService, *then* run this):
//     k6 run --env SCENARIO=outage order-placement.js
//
// What to expect, and why:
//   - Phase 1 should show low, consistent latency and ~0% errors - the normal path.
//   - Phase 2, for the first few seconds, should show a handful of slow requests (each paying
//     the retry+timeout cost, up to ~6s: 3 retries x up to 2s timeout each) before the circuit
//     breaker opens - then every subsequent request should fail FAST (sub-50ms, a 503 "circuit
//     open" response) instead of every single request hanging for several seconds. That
//     fail-fast behavior under sustained load is the actual point of the circuit breaker: a
//     dependency outage degrades response time for a few seconds, not for the rest of the outage.
//   - Compare phase 2's p95 latency against phase 1's: it should NOT be anywhere near
//     "every request takes the full retry+timeout budget" - if it is, the circuit breaker
//     isn't opening the way Program.cs's config (FailureRatio 0.5, MinimumThroughput 4) expects,
//     and that's a real finding worth investigating, not a test-script bug to paper over.

import http from 'k6/http';
import { check, sleep } from 'k6';
import { Counter, Trend } from 'k6/metrics';

const BASE_URL = __ENV.BASE_URL || 'http://localhost:5100';
const SCENARIO = __ENV.SCENARIO || 'baseline';

export const options = {
  scenarios: {
    order_placement: {
      executor: 'constant-vus',
      vus: 10,
      duration: '30s',
    },
  },
  thresholds: {
    // Phase 1 (baseline) should comfortably clear this. Phase 2 (outage) is EXPECTED to miss
    // it on success rate - that's not a failing test, that's the outage being real; read the
    // custom metrics below instead of just the pass/fail on this threshold during phase 2.
    http_req_duration: ['p(95)<2000'],
  },
};

const circuitOpenResponses = new Counter('circuit_open_responses');
const successResponses = new Counter('success_responses');
const otherErrorResponses = new Counter('other_error_responses');
const successLatency = new Trend('success_latency_ms', true);
const circuitOpenLatency = new Trend('circuit_open_latency_ms', true);

export default function () {
  const payload = JSON.stringify({
    customerName: 'Load Test Customer',
    menuItemId: 1, // "Paneer Butter Masala Meal" - always present in the seed data
    quantity: 1,
  });

  const params = { headers: { 'Content-Type': 'application/json' } };
  const res = http.post(`${BASE_URL}/api/orders`, payload, params);

  const isCircuitOpen = res.status === 503 && res.body && res.body.includes('circuit open');

  check(res, {
    'status is 201 or a handled failure (503/409/404), not a raw 5xx crash': (r) =>
      [201, 503, 409, 404].includes(r.status),
  });

  if (res.status === 201) {
    successResponses.add(1);
    successLatency.add(res.timings.duration);
  } else if (isCircuitOpen) {
    circuitOpenResponses.add(1);
    circuitOpenLatency.add(res.timings.duration);
  } else {
    otherErrorResponses.add(1);
  }

  sleep(0.1);
}

export function handleSummary(data) {
  console.log(`\n=== Scenario: ${SCENARIO} ===`);
  return {
    stdout: JSON.stringify(data, null, 2),
  };
}
