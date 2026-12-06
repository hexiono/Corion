import test from 'node:test';
import assert from 'node:assert/strict';
import worker, { validateReport, cleanup, RETENTION_SECONDS } from '../src/service.js';

const report = { schemaVersion: 1, consent: true, consentVersion: '2026-11-08', appVersion: '4.0', runtimeVersion: '10.0.14', category: 'startup', platform: 'windows-x64' };
const request = (body = report, options = {}) => new Request('https://reports.example/v1/reports', {
  method: 'POST', headers: { 'content-type': 'application/json', ...options.headers }, body: JSON.stringify(body)
});
function fixture({ full = false, limited = false } = {}) {
  const statements = [], rateKeys = [];
  const env = {
    RATE_LIMIT_SALT: 'fixture-only-salt-with-more-than-32-characters', REPORTS_ENABLED: 'true',
    REPORT_LIMITER: { async limit({ key }) { rateKeys.push(key); return { success: !limited }; } },
    DB: {
      prepare(sql) {
        const statement = { sql, values: [], bind(...values) { this.values = values; return this; }, async run() { statements.push(this); return { success: true }; } };
        return statement;
      },
      async batch(items) { statements.push(...items); return items.map((_, index) => ({ meta: { changes: index === 1 && full ? 0 : 1 } })); }
    }
  };
  return { env, statements, rateKeys };
}

test('strict schema rejects private extra fields, consent omission and secret strings', () => {
  assert.equal(validateReport(report), report);
  for (const invalid of [{ ...report, url: 'https://private.example' }, { ...report, consent: false }, { ...report, category: 'token=SECRET' }, { ...report, appVersion: 'C:\\Users\\Private' }, [], null])
    assert.throws(() => validateReport(invalid));
});
test('accepted report stores a receipt hash and only allowed fields', async () => {
  const { env, statements, rateKeys } = fixture();
  const response = await worker.fetch(request(report, { headers: { 'CF-Connecting-IP': '192.0.2.42' } }), env);
  assert.equal(response.status, 201);
  const data = await response.json(); assert.match(data.receipt, /^[a-f0-9]{64}$/);
  assert.notEqual(statements[1].values[0], data.receipt);
  assert.match(statements[1].values[0], /^[a-f0-9]{64}$/);
  assert.equal(statements[1].values.length, 8);
  assert.ok(!JSON.stringify(statements).includes('192.0.2.42'));
  assert.match(rateKeys[0], /^[a-f0-9]{64}$/);
  assert.equal(response.headers.get('cache-control'), 'no-store');
});
test('missing configuration fails closed without touching the database', async () => {
  const { env, statements } = fixture(); delete env.RATE_LIMIT_SALT;
  assert.equal((await worker.fetch(request(), env)).status, 503); assert.equal(statements.length, 0);
});
test('disabled uploads still allow deletion using a receipt', async () => {
  const { env, statements } = fixture(); env.REPORTS_ENABLED = 'false';
  assert.equal((await worker.fetch(request(), env)).status, 503);
  const response = await worker.fetch(new Request('https://reports.example/v1/reports', { method: 'DELETE', headers: { authorization: 'Bearer ' + 'a'.repeat(64) } }), env);
  assert.equal(response.status, 204); assert.match(statements[0].sql, /^DELETE/);
  assert.notEqual(statements[0].values[0], 'a'.repeat(64));
});
test('oversized stream without Content-Length is rejected before storage', async () => {
  const { env, statements } = fixture();
  const response = await worker.fetch(new Request('https://reports.example/v1/reports', { method: 'POST', headers: { 'content-type': 'application/json' }, body: 'x'.repeat(1025) }), env);
  assert.equal(response.status, 413); assert.equal(statements.length, 0);
});
test('web origins and receipt tokens in query strings are rejected', async () => {
  const { env } = fixture();
  assert.equal((await worker.fetch(request(report, { headers: { origin: 'https://attacker.example' } }), env)).status, 403);
  assert.equal((await worker.fetch(new Request('https://reports.example/v1/reports?token=secret', { method: 'DELETE' }), env)).status, 403);
});
test('rate limiter and daily accepted-report cap are enforced', async () => {
  const limited = fixture({ limited: true });
  assert.equal((await worker.fetch(request(), limited.env)).status, 429); assert.equal(limited.statements.length, 0);
  assert.equal((await worker.fetch(request(), fixture({ full: true }).env)).status, 429);
});
test('cleanup uses the thirty day cutoff and clears only old budgets', async () => {
  const { env, statements } = fixture(); const now = 2000000000;
  await cleanup(env, now);
  assert.equal(statements[0].values[0], now - RETENTION_SECONDS);
  assert.equal(statements[1].values[0], Math.floor(now / 86400) - 2);
});
test('storage errors never echo internal exception contents', async () => {
  const { env } = fixture(); env.DB.batch = async () => { throw new Error('SECRET_DB_PASSWORD'); };
  const response = await worker.fetch(request(), env);
  assert.equal(response.status, 503); assert.ok(!(await response.text()).includes('SECRET'));
});
