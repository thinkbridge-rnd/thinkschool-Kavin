// Cold-key stampede: N virtual users each send ONE request for the same page at the same moment,
// against a freshly started API with an empty cache. Run the API with EF command logging on and
// count the "Executed DbCommand" lines to see how many database queries those N requests cost.
import http from 'k6/http';
import { check } from 'k6';

export const options = {
  scenarios: {
    stampede: { executor: 'per-vu-iterations', vus: Number(__ENV.VUS || 200), iterations: 1, maxDuration: '30s' },
  },
};

export default function () {
  const res = http.get(`${__ENV.BASE_URL || 'http://127.0.0.1:5299'}/api/quotes?page=3&size=50`);
  check(res, { 'status 200': (r) => r.status === 200 });
}
