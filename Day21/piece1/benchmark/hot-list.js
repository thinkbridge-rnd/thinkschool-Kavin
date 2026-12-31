// Same request pattern for BEFORE and AFTER: 50 virtual users, 30 s, each request reads one of
// 10 hot pages (page 1-10, size 50) of GET /api/quotes, chosen at random. Read only.
import http from 'k6/http';
import { check } from 'k6';

export const options = {
  scenarios: {
    hot_reads: { executor: 'constant-vus', vus: Number(__ENV.VUS || 50), duration: __ENV.DURATION || '30s' },
  },
  summaryTrendStats: ['avg', 'med', 'p(90)', 'p(95)', 'p(99)', 'max'],
};

const base = __ENV.BASE_URL || 'http://127.0.0.1:5299';

export default function () {
  const page = 1 + Math.floor(Math.random() * 10);
  const res = http.get(`${base}/api/quotes?page=${page}&size=50`);
  check(res, { 'status 200': (r) => r.status === 200 });
}
