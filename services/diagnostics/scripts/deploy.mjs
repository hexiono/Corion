import { readFileSync, writeFileSync, existsSync } from 'node:fs';
import { randomBytes } from 'node:crypto';
import { spawnSync } from 'node:child_process';
import { fileURLToPath } from 'node:url';

process.chdir(fileURLToPath(new URL('..', import.meta.url)));
function run(args, input) {
  const result = spawnSync(process.execPath, ['node_modules/wrangler/bin/wrangler.js', ...args], {
    input, encoding: 'utf8', stdio: input ? ['pipe', 'inherit', 'inherit'] : 'inherit'
  });
  if (result.status !== 0) process.exit(result.status || 1);
}
const config = 'wrangler.production.jsonc';
if (!existsSync(config)) {
  writeFileSync(config, readFileSync('wrangler.jsonc'));
}
const configuredId = readFileSync(config, 'utf8').match(/"database_id"\s*:\s*"([a-f0-9-]{36})"/i)?.[1];
if (!configuredId || configuredId === '00000000-0000-0000-0000-000000000000') {
  run(['d1', 'create', 'corion-diagnostics', '--jurisdiction', 'eu', '--binding', 'DB', '--update-config', '--config', config]);
}
// Wrangler may rewrite JSONC with comments: extract only the database ID here.
const text = readFileSync(config, 'utf8');
const id = text.match(/"database_id"\s*:\s*"([a-f0-9-]{36})"/i)?.[1];
if (!id || id === '00000000-0000-0000-0000-000000000000') {
  console.error('Production database is not configured. Run wrangler login, then create the EU database using the README command.');
  process.exit(1);
}
run(['d1', 'migrations', 'apply', 'corion-diagnostics', '--remote', '--config', config]);
// The initial deployed service fails closed until its salt is installed.
run(['deploy', '--config', config]);
run(['secret', 'put', 'RATE_LIMIT_SALT', '--config', config], randomBytes(32).toString('hex') + '\n');
console.log('Deployment and private rate-limit salt configured. Verify health, upload/delete and scheduled cleanup before connecting the browser.');
