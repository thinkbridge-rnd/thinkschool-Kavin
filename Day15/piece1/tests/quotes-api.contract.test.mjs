// Day 15 Piece 1: characterization test of the REAL Week 1 Quotes API (nothing is mocked).
//
//   API_URL=http://127.0.0.1:5199 CONTRACT_EMAIL=... CONTRACT_PASSWORD=... \
//     node --test Day15/piece1/tests/quotes-api.contract.test.mjs
//
// Pins what the Angular client will depend on: the JSON shape of GET /api/quotes and the shape of
// real 4xx responses. It asserts structure and types only, never IDs, timestamps, trace IDs or
// total counts. The credentials belong to a throwaway account of an isolated, temporary API
// instance. They are used only to seed quotes, and are never printed or written to evidence.
//
// Set CONTRACT_EVIDENCE_DIR to also save sanitised real responses (traceId is redacted).
import { test, before } from 'node:test';
import assert from 'node:assert/strict';
import { mkdirSync, writeFileSync } from 'node:fs';
import { join } from 'node:path';

const { API_URL, CONTRACT_EMAIL, CONTRACT_PASSWORD, CONTRACT_EVIDENCE_DIR } = process.env;
if (!API_URL || !CONTRACT_EMAIL || !CONTRACT_PASSWORD) {
  throw new Error('Set API_URL, CONTRACT_EMAIL and CONTRACT_PASSWORD (see the header of this file).');
}
if (CONTRACT_EVIDENCE_DIR) mkdirSync(CONTRACT_EVIDENCE_DIR, { recursive: true });

const MAX_SIZE = 100; // PaginationRules.MaxSize
const PAGINATION_MESSAGE = 'Invalid page or size. Size must be between 1 and 100.';

// Fetches a URL and returns status, content type and the parsed body (null when the body is empty).
async function call(path, init) {
  const response = await fetch(`${API_URL}${path}`, init);
  const raw = await response.text();
  return {
    status: response.status,
    contentType: response.headers.get('content-type') ?? '',
    raw,
    body: raw.length > 0 ? JSON.parse(raw) : null,
  };
}

// Saves a response for the evidence folder. traceId changes on every request, so it is redacted.
function record(name, url, result) {
  if (!CONTRACT_EVIDENCE_DIR) return;
  const body =
    result.body && typeof result.body === 'object' && !Array.isArray(result.body) && 'traceId' in result.body
      ? { ...result.body, traceId: '<redacted>' }
      : result.body;
  const saved = { request: `GET ${url}`, status: result.status, contentType: result.contentType, body };
  writeFileSync(join(CONTRACT_EVIDENCE_DIR, `${name}.json`), JSON.stringify(saved, null, 2) + '\n');
}

function assertQuote(quote) {
  assert.deepEqual(Object.keys(quote).sort(), ['author', 'id', 'text'], 'a quote has exactly id, author, text');
  assert.equal(typeof quote.id, 'number');
  assert.ok(Number.isInteger(quote.id), 'id is an integer');
  assert.equal(typeof quote.author, 'string');
  assert.ok(quote.author.length > 0);
  assert.equal(typeof quote.text, 'string');
  assert.ok(quote.text.length > 0);
}

// The list is empty on a fresh database, so the test creates its own data through the real API.
before(async () => {
  const login = await call('/api/auth/login', {
    method: 'POST',
    headers: { 'content-type': 'application/json' },
    body: JSON.stringify({ email: CONTRACT_EMAIL, password: CONTRACT_PASSWORD }),
  });
  assert.equal(login.status, 200, 'seed login must succeed');
  const headers = { 'content-type': 'application/json', authorization: `Bearer ${login.body.access_token}` };
  for (let i = 1; i <= 3; i++) {
    const created = await call('/api/quotes', {
      method: 'POST',
      headers,
      body: JSON.stringify({ author: `Contract Author ${i}`, text: `Contract quote text ${i}.` }),
    });
    assert.equal(created.status, 201, 'seed quote must be created');
  }
});

test('GET /api/quotes?page=1&size=20: 200, application/json, bare array of {id, author, text}', async () => {
  const url = '/api/quotes?page=1&size=20';
  const result = await call(url);
  record('get-quotes-page1-size20-200', url, result);

  assert.equal(result.status, 200);
  assert.match(result.contentType, /^application\/json/);
  assert.ok(Array.isArray(result.body), 'the root is a bare array, not an envelope with items/total');
  assert.ok(result.body.length > 0, 'non-empty, so the field assertions below are meaningful');
  assert.ok(result.body.length <= 20, 'never more than the requested size');
  result.body.forEach(assertQuote);
});

test('GET /api/quotes: no pagination metadata anywhere (no envelope, no headers)', async () => {
  const response = await fetch(`${API_URL}/api/quotes?page=1&size=20`);
  assert.equal(response.headers.get('x-total-count'), null);
  assert.equal(response.headers.get('link'), null);
  assert.equal(Array.isArray(await response.json()), true);
});

test('pagination: size limits the page, and page 2 continues without overlap', async () => {
  const first = await call('/api/quotes?page=1&size=1');
  const second = await call('/api/quotes?page=2&size=1');
  record('get-quotes-page1-size1-200', '/api/quotes?page=1&size=1', first);
  record('get-quotes-page2-size1-200', '/api/quotes?page=2&size=1', second);

  assert.equal(first.body.length, 1);
  assert.equal(second.body.length, 1);
  assert.notEqual(first.body[0].id, second.body[0].id);
});

test('pagination: a page past the end is 200 with an empty array, not an error', async () => {
  const url = '/api/quotes?page=1000000&size=100';
  const result = await call(url);
  record('get-quotes-past-end-200', url, result);

  assert.equal(result.status, 200);
  assert.deepEqual(result.body, []);
});

test('pagination: no parameters means page 1 with size 10', async () => {
  const result = await call('/api/quotes');
  assert.equal(result.status, 200);
  assert.ok(result.body.length > 0 && result.body.length <= 10);
});

test('pagination: size=100 (the maximum) is accepted', async () => {
  const result = await call(`/api/quotes?page=1&size=${MAX_SIZE}`);
  assert.equal(result.status, 200);
  assert.ok(result.body.length <= MAX_SIZE);
});

// Each case is a genuine request the server rejects with the same ValidationProblem shape.
for (const query of ['page=0&size=20', 'page=-1&size=20', 'page=1&size=0', 'page=1&size=101']) {
  test(`GET /api/quotes?${query}: 400 application/problem+json ValidationProblemDetails`, async () => {
    const url = `/api/quotes?${query}`;
    const result = await call(url);
    record(`get-quotes-invalid-${query.replace('=-', '=neg').replace(/[^a-z0-9]+/g, '-')}-400`, url, result);

    assert.equal(result.status, 400);
    assert.match(result.contentType, /^application\/problem\+json/);
    assert.equal(result.body.status, 400);
    assert.equal(result.body.title, 'One or more validation errors occurred.');
    assert.equal(typeof result.body.type, 'string');
    assert.equal(typeof result.body.traceId, 'string');
    assert.deepEqual(result.body.errors, { pagination: [PAGINATION_MESSAGE] });
  });
}

// A non-numeric value never reaches the endpoint code: model binding fails first, and the
// exception middleware answers with a shorter ProblemDetails (no errors dictionary, no traceId).
test('GET /api/quotes?page=abc: 400 application/problem+json plain ProblemDetails (different shape)', async () => {
  const url = '/api/quotes?page=abc&size=20';
  const result = await call(url);
  record('get-quotes-invalid-page-abc-400', url, result);

  assert.equal(result.status, 400);
  assert.match(result.contentType, /^application\/problem\+json/);
  assert.equal(result.body.status, 400);
  assert.equal(result.body.title, 'Invalid request');
  assert.equal(result.body.instance, '/api/quotes');
  assert.equal('errors' in result.body, false, 'no errors dictionary: clients must not assume one');
});

test('GET /api/quotes/{id}: unknown id is 404 with an EMPTY body (not ProblemDetails)', async () => {
  const result = await call('/api/quotes/2000000000');
  record('get-quote-unknown-404', '/api/quotes/2000000000', result);

  assert.equal(result.status, 404);
  assert.equal(result.raw, '');
  assert.equal(result.body, null);
});

test('POST /api/quotes without a token: 401 with an EMPTY body', async () => {
  const result = await call('/api/quotes', {
    method: 'POST',
    headers: { 'content-type': 'application/json' },
    body: JSON.stringify({ author: 'A', text: 'T' }),
  });
  assert.equal(result.status, 401);
  assert.equal(result.raw, '');
});
