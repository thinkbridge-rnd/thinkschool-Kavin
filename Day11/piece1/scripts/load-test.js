// k6 load test for GET /api/quotes/slow-report. Fixed VUs, fixed duration: identical for
// every trial. The warm-up is a separate run (see run-baseline.ps1), not part of this file.
import http from 'k6/http';
import { check } from 'k6';

export const options = {
  scenarios: {
    baseline: {
      executor: 'constant-vus',
      vus: Number(__ENV.VUS || 4),
      duration: __ENV.DURATION || '120s',
      gracefulStop: '90s', // let in-flight slow requests finish instead of being cut off
    },
  },
  summaryTrendStats: ['min', 'med', 'p(90)', 'p(95)', 'p(99)', 'max'],
  thresholds: {},
};

const BASE = __ENV.BASE_URL || 'http://localhost:5099';

export default function () {
  const res = http.get(`${BASE}/api/quotes/slow-report`, { timeout: '120s' });
  check(res, {
    'status 200': (r) => r.status === 200,
    'has 100 authors': (r) => r.status === 200 && r.json('authorCount') === 100,
  });
}
