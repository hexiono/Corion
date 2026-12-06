const DAY = 86400;
export const RETENTION_SECONDS = 30 * DAY;
const categories = new Set(['startup', 'renderer', 'network', 'storage', 'unknown']);
const fields = ['schemaVersion', 'consent', 'consentVersion', 'appVersion', 'runtimeVersion', 'category', 'platform'];
const headers = { 'content-type': 'application/json', 'cache-control': 'no-store', 'x-content-type-options': 'nosniff' };
const reply = (status, data) => new Response(data === undefined ? null : JSON.stringify(data), { status, headers });

export function validateReport(value) {
  if (!value || typeof value !== 'object' || Array.isArray(value) ||
      Object.keys(value).length !== fields.length || fields.some(key => !Object.hasOwn(value, key)) ||
      value.schemaVersion !== 1 || value.consent !== true || value.consentVersion !== '2026-11-08' ||
      !categories.has(value.category) || value.platform !== 'windows-x64' ||
      typeof value.appVersion !== 'string' || !/^\d{1,2}\.\d{1,2}(?:\.\d{1,4})?$/.test(value.appVersion) ||
      typeof value.runtimeVersion !== 'string' || !/^\d{1,2}\.\d{1,3}\.\d{1,4}$/.test(value.runtimeVersion))
    throw new Error('Invalid report');
  return value;
}

async function readReport(request) {
  if (request.headers.get('content-type')?.split(';')[0].trim() !== 'application/json') return { error: 415 };
  if (request.headers.has('content-encoding')) return { error: 415 };
  const reader = request.body?.getReader();
  if (!reader) return { error: 400 };
  const chunks = []; let size = 0;
  try {
    for (;;) {
      const { done, value } = await reader.read(); if (done) break;
      size += value.byteLength;
      if (size > 1024) { await reader.cancel(); return { error: 413 }; }
      chunks.push(value);
    }
    const bytes = new Uint8Array(size); let offset = 0;
    for (const chunk of chunks) { bytes.set(chunk, offset); offset += chunk.length; }
    return { report: validateReport(JSON.parse(new TextDecoder('utf-8', { fatal: true }).decode(bytes))) };
  } catch { return { error: 400 }; }
  finally { reader.releaseLock(); }
}

const hex = bytes => [...new Uint8Array(bytes)].map(value => value.toString(16).padStart(2, '0')).join('');
const hash = async value => hex(await crypto.subtle.digest('SHA-256', new TextEncoder().encode(value)));

async function rateKey(request, salt) {
  const key = await crypto.subtle.importKey('raw', new TextEncoder().encode(salt), { name: 'HMAC', hash: 'SHA-256' }, false, ['sign']);
  return hex(await crypto.subtle.sign('HMAC', key, new TextEncoder().encode(
    Math.floor(Date.now() / 86400000) + ':' + (request.headers.get('CF-Connecting-IP') || 'local'))));
}

export async function cleanup(env, now = Math.floor(Date.now() / 1000)) {
  await env.DB.batch([
    env.DB.prepare('DELETE FROM reports WHERE created_at <= ?').bind(now - RETENTION_SECONDS),
    env.DB.prepare('DELETE FROM daily_budget WHERE day < ?').bind(Math.floor(now / DAY) - 2)
  ]);
}

export async function handle(request, env) {
  const url = new URL(request.url);
  if (url.pathname === '/health' && request.method === 'GET') return reply(200, { service: 'corion-diagnostics', schemaVersion: 1 });
  if (url.pathname !== '/v1/reports') return reply(404, { error: 'not_found' });
  if (!['POST', 'DELETE'].includes(request.method)) return reply(405, { error: 'method_not_allowed' });
  // Native desktop clients do not send Origin. No browser CORS upload surface.
  if (request.headers.has('origin') || url.search) return reply(403, { error: 'forbidden' });
  if (!env.DB || !env.REPORT_LIMITER || !env.RATE_LIMIT_SALT || env.RATE_LIMIT_SALT.length < 32)
    return reply(503, { error: 'service_unavailable' });
  const allowed = await env.REPORT_LIMITER.limit({ key: await rateKey(request, env.RATE_LIMIT_SALT) });
  if (!allowed.success) return reply(429, { error: 'rate_limited' });
  if (request.method === 'DELETE') {
    const token = request.headers.get('authorization')?.match(/^Bearer ([a-f0-9]{64})$/)?.[1];
    if (!token) return reply(401, { error: 'receipt_required' });
    await env.DB.prepare('DELETE FROM reports WHERE receipt_hash = ?').bind(await hash(token)).run();
    return reply(204);
  }
  if (env.REPORTS_ENABLED !== 'true') return reply(503, { error: 'reporting_disabled' });
  const parsed = await readReport(request);
  if (parsed.error) return reply(parsed.error, { error: 'invalid_report' });
  const report = parsed.report;
  const receipt = hex(crypto.getRandomValues(new Uint8Array(32)));
  const created = Math.floor(Date.now() / 1000); const day = Math.floor(created / DAY);
  // Atomic daily cap bounds accepted storage and protects the free write budget.
  const results = await env.DB.batch([
    env.DB.prepare('INSERT INTO daily_budget(day,received) VALUES (?,1) ON CONFLICT(day) DO UPDATE SET received = received+1 WHERE received < 5001').bind(day),
    env.DB.prepare('INSERT INTO reports(receipt_hash,created_at,app_version,runtime_version,category,platform,consent_version) SELECT ?,?,?,?,?,?,? WHERE (SELECT received FROM daily_budget WHERE day=?) <= 5000')
      .bind(await hash(receipt), created, report.appVersion, report.runtimeVersion, report.category, report.platform, report.consentVersion, day)
  ]);
  if (results[1].meta.changes !== 1) return reply(429, { error: 'daily_capacity_reached' });
  return reply(201, { receipt, expiresAt: new Date((created + RETENTION_SECONDS) * 1000).toISOString() });
}

export default {
  async fetch(request, env) {
    try { return await handle(request, env); }
    catch { return reply(503, { error: 'service_unavailable' }); }
  },
  async scheduled(_event, env, context) { context.waitUntil(cleanup(env)); }
};
