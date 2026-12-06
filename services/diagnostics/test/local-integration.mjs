import assert from 'node:assert/strict';
import { execFileSync } from 'node:child_process';
const base = 'http://127.0.0.1:8787';
const report = { schemaVersion: 1, consent: true, consentVersion: '2026-11-08', appVersion: '4.0', runtimeVersion: '10.0.14', category: 'startup', platform: 'windows-x64' };
function sql(command) {
  return JSON.parse(execFileSync(process.execPath, ['node_modules/wrangler/bin/wrangler.js', 'd1', 'execute', 'corion-diagnostics', '--local', '--json', '--command', command], { encoding: 'utf8' }))[0].results;
}
const post = body => fetch(base + '/v1/reports', { method: 'POST', headers: { 'content-type': 'application/json' }, body: JSON.stringify(body) });
const check = (value, label) => { assert.ok(value, label); console.log('PASS ' + label); };
check((await fetch(base + '/health')).status === 200, 'local Worker health');
sql('DELETE FROM reports; DELETE FROM daily_budget;');
check((await post({ ...report, url: 'https://private.example' })).status === 400, 'unknown private field rejected');
check((await post({ ...report, consent: false })).status === 400, 'consent required');
check((await post({ ...report, extra: 'x'.repeat(2048) })).status === 413, 'oversized body rejected');
const response = await post(report); check(response.status === 201, 'real D1 insert');
const { receipt } = await response.json();
const stored = sql('SELECT receipt_hash, category FROM reports;');
check(stored.length === 1 && stored[0].receipt_hash !== receipt, 'database stores receipt hash');
check((await fetch(base + '/v1/reports', { method: 'DELETE', headers: { authorization: 'Bearer ' + receipt } })).status === 204, 'receipt deletion');
check(sql('SELECT count(*) AS count FROM reports;')[0].count === 0, 'deleted row absent');
const day = Math.floor(Date.now() / 86400000);
sql(`INSERT INTO daily_budget(day,received) VALUES (${day},4999) ON CONFLICT(day) DO UPDATE SET received=4999;`);
check((await post(report)).status === 201, 'daily cap permits report 5000');
check((await post(report)).status === 429, 'daily cap rejects report 5001');
check((await post(report)).status === 429, 'daily cap remains closed');
check(sql('SELECT received FROM daily_budget;')[0].received === 5001 && sql('SELECT count(*) AS count FROM reports;')[0].count === 1, 'actual SQL budget saturates and inserts only allowed report');
// Invoke the real scheduled handler against stale and recent database rows.
sql(`INSERT INTO reports VALUES ('${'f'.repeat(64)}',1,'4.0','10.0.14','startup','windows-x64','2026-11-08');`);
const scheduled = await fetch(base + '/__scheduled?cron=' + encodeURIComponent('17 * * * *'));
check(scheduled.ok, 'scheduled handler invoked locally');
check(sql(`SELECT count(*) AS count FROM reports WHERE receipt_hash='${'f'.repeat(64)}';`)[0].count === 0, 'scheduled retention deletes expired report');
check(sql('SELECT count(*) AS count FROM reports;')[0].count === 1, 'retention keeps recent report');
sql('DELETE FROM reports; DELETE FROM daily_budget;');
