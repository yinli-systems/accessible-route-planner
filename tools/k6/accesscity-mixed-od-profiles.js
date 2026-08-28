import http from 'k6/http';
import { check, sleep } from 'k6';
import exec from 'k6/execution';
import { Rate, Trend } from 'k6/metrics';

// Mixed origin/destination + 4 routing profiles. Coordinates are unique per
// iteration so request coalescing cannot collapse the mix into one OD.
//
// Honest capacity: this script measures the run you execute. It does not
// imply 1M DAU. Until a summary is exported, numbers are unmeasured.

const baseUrl = __ENV.BASE_URL || 'http://127.0.0.1:8080';
const duration = __ENV.DURATION || '30s';
const vus = Number(__ENV.VUS || 5);
const routeRate = Number(__ENV.ROUTE_RATE || 4);
const routePollTimeoutSeconds = Number(__ENV.ROUTE_POLL_TIMEOUT_SECONDS || 15);

export const routeFailure = new Rate('mixed_od_route_failure');
export const routeJobTimeout = new Rate('mixed_od_route_job_timeout');
export const routeEndToEndMs = new Trend('mixed_od_route_end_to_end_ms');

http.setResponseCallback(http.expectedStatuses(
  { min: 200, max: 399 },
  400,
  404,
  429,
  503,
  504,
));

export const options = {
  scenarios: {
    mixed_od_profiles: {
      executor: 'constant-arrival-rate',
      rate: routeRate,
      timeUnit: '1s',
      duration,
      preAllocatedVUs: Math.max(vus, routeRate * 2),
      maxVUs: Math.max(vus * 8, 80),
      exec: 'mixedOdRoute',
      gracefulStop: '15s',
    },
  },
  thresholds: {
    http_req_failed: ['rate<0.10'],
    checks: ['rate>0.80'],
    mixed_od_route_failure: ['rate<0.10'],
    mixed_od_route_job_timeout: ['rate<0.15'],
  },
};

const jsonHeaders = { headers: { 'Content-Type': 'application/json' }, timeout: '8s' };

const profiles = [
  'standard',
  'manual-wheelchair',
  'power-wheelchair',
  'stroller',
];

// Distinct Birmingham + London pedestrian pairs. Do not reuse a single OD.
const originDestinations = [
  { start: [-1.8985, 52.4814], end: [-1.9300, 52.4510], city: 'birmingham' },
  { start: [-1.8904, 52.4862], end: [-1.8894, 52.4862], city: 'birmingham' },
  { start: [-1.8885, 52.4835], end: [-1.8936, 52.4795], city: 'birmingham' },
  { start: [-1.9125, 52.4855], end: [-1.9015, 52.4805], city: 'birmingham' },
  { start: [-1.8999, 52.4788], end: [-1.8840, 52.4895], city: 'birmingham' },
  { start: [-1.9048, 52.4829], end: [-1.8930, 52.4740], city: 'birmingham' },
  { start: [-0.1419, 51.5014], end: [-0.1278, 51.5074], city: 'london' },
  { start: [-0.1195, 51.5033], end: [-0.1270, 51.4994], city: 'london' },
  { start: [-0.1233, 51.5320], end: [-0.1350, 51.5255], city: 'london' },
  { start: [-0.0720, 51.5155], end: [-0.1580, 51.5130], city: 'london' },
  { start: [-0.1870, 51.4946], end: [-0.1440, 51.5010], city: 'london' },
  { start: [-0.0980, 51.5115], end: [-0.0880, 51.5195], city: 'london' },
];

function parseJson(response) {
  try {
    return response.json();
  } catch (_) {
    return null;
  }
}

function pickRequest() {
  const iteration = exec.scenario.iterationInTest;
  const pair = originDestinations[iteration % originDestinations.length];
  const profile = profiles[iteration % profiles.length];
  // Unique jitter per iteration (not a tiny repeating grid).
  const jitterLng = ((iteration * 17) % 7919) * 0.000013;
  const jitterLat = ((iteration * 29) % 6151) * 0.000011;
  const reverse = iteration % 5 === 0;
  const start = reverse ? pair.end : pair.start;
  const end = reverse ? pair.start : pair.end;
  return {
    city: pair.city,
    profile,
    body: {
      start: { x: start[0] + jitterLng, y: start[1] + jitterLat },
      end: { x: end[0] - jitterLng, y: end[1] - jitterLat },
      preferences: profile === 'standard' ? ['avoid-reported-hazards'] : ['wheelchair', 'avoid-reported-hazards'],
      safetyWeight: profile === 'standard' ? 0.45 : 0.8,
      profile,
    },
  };
}

export function mixedOdRoute() {
  const started = Date.now();
  const request = pickRequest();
  const response = http.post(
    `${baseUrl}/api/v1/routing/safe-path/options`,
    JSON.stringify(request.body),
    {
      ...jsonHeaders,
      tags: { name: 'mixed-od-submit', profile: request.profile, city: request.city },
    },
  );

  const accepted = check(response, {
    'mixed OD accepted': (r) => [200, 202, 404].includes(r.status),
  });
  routeFailure.add(!accepted);
  if (response.status !== 202) {
    routeEndToEndMs.add(Date.now() - started);
    return;
  }

  const payload = parseJson(response);
  if (!payload?.jobId) {
    routeJobTimeout.add(true);
    return;
  }

  const deadline = Date.now() + routePollTimeoutSeconds * 1000;
  while (Date.now() < deadline) {
    const poll = http.get(`${baseUrl}/api/v1/routing/jobs/${encodeURIComponent(payload.jobId)}`, {
      timeout: '3s',
      tags: { name: 'mixed-od-poll', profile: request.profile },
    });
    const bodyJson = parseJson(poll);
    if (poll.status === 200 && (bodyJson?.status === 'Completed' || bodyJson?.status === 2)) {
      routeJobTimeout.add(false);
      routeEndToEndMs.add(Date.now() - started);
      return;
    }

    if (poll.status >= 500 || poll.status === 429 || bodyJson?.status === 'Failed' || bodyJson?.status === 3) {
      routeJobTimeout.add(true);
      return;
    }

    sleep(0.2);
  }

  routeJobTimeout.add(true);
}

export function handleSummary(data) {
  const failed = data.metrics.http_req_failed?.values?.rate;
  const durationP95 = data.metrics.http_req_duration?.values['p(95)'];
  const iterations = data.metrics.iterations?.values?.count;
  return {
    stdout: [
      '\n=== AccessCity mixed OD + 4-profile k6 ===',
      `Target: mixed OD, profiles=${profiles.join(',')}, arrival=${routeRate}/s, duration=${duration}`,
      'Title: historical/local. Claim: none. This is not a 1M DAU result. 1M DAU is a future target.',
      `Measured this run: iterations=${iterations ?? 'n/a'} http_req_failed=${failed ?? 'n/a'} p95_ms=${durationP95 ?? 'n/a'}`,
      'If you did not execute k6 against a live API, treat all latency/throughput numbers as unmeasured.',
      '',
    ].join('\n'),
    '/tmp/accesscity-mixed-od-profiles-k6-summary.json': JSON.stringify(data, null, 2),
  };
}
