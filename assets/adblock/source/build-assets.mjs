// Corion asset assembler. No npm packages or network code is shipped into pages.
// Upstream inputs and their licenses are in vendor/, originals/, and ../licenses/.
import { createHash } from 'node:crypto';
import { promises as fs } from 'node:fs';
import path from 'node:path';
import { fileURLToPath, pathToFileURL } from 'node:url';

const sourceDir = path.dirname(fileURLToPath(import.meta.url));
const assetDir = path.dirname(sourceDir);
const lockPath = path.join(sourceDir, 'source-lock.json');
const lock = JSON.parse(await fs.readFile(lockPath, 'utf8'));
const args = new Set(process.argv.slice(2));
const allowedArgs = new Set(['--refresh-lists', '--restore-sources', '--record-source-files']);
for (const arg of args) if (!allowedArgs.has(arg)) throw new Error(`Unknown argument: ${arg}`);
const hash = data => createHash('sha256').update(data).digest('hex');
const read = relative => fs.readFile(path.join(sourceDir, relative));
const json = value => `${JSON.stringify(value, null, 2)}\n`;
const repository = id => lock.repositories.find(r => r.id === id);
const safeName = value => /^[a-z0-9][a-z0-9._-]*$/i.test(value) && !value.includes('..');

async function fetchBytes(url) {
  const parsed = new URL(url);
  const allowed = parsed.hostname === 'raw.githubusercontent.com'
    || parsed.hostname === 'api.github.com'
    || parsed.hostname === 'easylist.to'
    || parsed.hostname === 'malware-filter.gitlab.io';
  if (parsed.protocol !== 'https:' || !allowed || parsed.username || parsed.password) {
    throw new Error(`Unapproved upstream URL: ${url}`);
  }
  const response = await fetch(url, {
    redirect: 'error',
    headers: { 'User-Agent': 'Corion-adblock-assets', Accept: '*/*' },
    signal: AbortSignal.timeout(60000),
  });
  if (!response.ok) throw new Error(`Upstream returned ${response.status}: ${url}`);
  const bytes = Buffer.from(await response.arrayBuffer());
  if (bytes.length > 32 * 1024 * 1024) throw new Error(`Oversized upstream file: ${url}`);
  return bytes;
}

async function filesUnder(directory) {
  const found = [];
  for (const entry of await fs.readdir(directory, { withFileTypes: true })) {
    const full = path.join(directory, entry.name);
    if (entry.isDirectory()) found.push(...await filesUnder(full));
    else if (entry.isFile()) found.push(full);
  }
  return found.sort();
}

// Restore the exact committed resource sources, never the latest executable code.
if (args.has('--restore-sources')) {
  for (const file of lock.vendorFiles) {
    const bytes = await fetchBytes(file.url);
    if (hash(bytes) !== file.sha256) throw new Error(`Source hash mismatch: ${file.fileName}`);
    await fs.mkdir(path.dirname(path.join(sourceDir, file.fileName)), { recursive: true });
    await fs.writeFile(path.join(sourceDir, file.fileName), bytes);
  }
}

if (args.has('--record-source-files')) {
  lock.vendorFiles = [];
  for (const repo of lock.repositories.filter(r => r.id.startsWith('brave-') && r.id !== 'brave-filters')) {
    const root = path.join(sourceDir, 'vendor', repo.id);
    for (const file of await filesUnder(root)) {
      // Added locally only to allow importing unmodified ES modules in Node.
      if (repo.id === 'brave-ublock' && path.basename(file) === 'package.json') continue;
      const upstreamPath = path.relative(root, file).replaceAll('\\', '/');
      const bytes = await fs.readFile(file);
      lock.vendorFiles.push({
        fileName: `vendor/${repo.id}/${upstreamPath}`,
        url: `https://raw.githubusercontent.com/${repo.repository}/${repo.commit}/${upstreamPath}`,
        sha256: hash(bytes),
        size: bytes.length,
      });
    }
  }
}

for (const file of lock.vendorFiles) {
  if (hash(await read(file.fileName)) !== file.sha256) {
    throw new Error(`Vendored upstream source changed: ${file.fileName}`);
  }
}

if (lock.lists.length === 0) {
  const catalog = JSON.parse(await read('vendor/brave-adblock-resources/filter_lists/list_catalog.json'));
  const groups = new Map([
    ['Brave Default Adblock Filters', 'advertising'],
    ['Brave Default Privacy Filters', 'privacy'],
    ['Brave First Party Adblock Filters', 'firstparty'],
  ]);
  for (const entry of catalog.filter(e => e.default_enabled && e.hidden && groups.has(e.title))) {
    for (const source of entry.sources) {
      if (source.url.endsWith('/brave-android-specific.txt')) continue;
      let id;
      let permissionMask;
      if (source.url.startsWith('https://raw.githubusercontent.com/uBlockOrigin/uAssets/master/filters/')) {
        id = `ublock-${path.basename(new URL(source.url).pathname, '.txt')}`;
        permissionMask = entry.permission_mask || 0;
      } else if (source.url.startsWith('https://raw.githubusercontent.com/brave/adblock-lists/master/')) {
        id = source.url.endsWith('/master/brave-unbreak.txt') ? 'brave-unbreak-legacy' : path.basename(new URL(source.url).pathname, '.txt');
        // Brave-authored sources can use trusted uBO and Brave-only scriptlets.
        permissionMask = (entry.permission_mask || 0) | 2;
      } else if (source.url === 'https://easylist.to/easylist/easylist.txt') {
        id = 'easylist'; permissionMask = 0;
      } else if (source.url === 'https://easylist.to/easylist/easyprivacy.txt') {
        id = 'easyprivacy'; permissionMask = 0;
      } else if (source.url === 'https://malware-filter.gitlab.io/malware-filter/urlhaus-filter-agh-online.txt') {
        id = 'urlhaus-malicious'; permissionMask = 0;
      } else throw new Error(`Unreviewed catalog source: ${source.url}`);
      lock.lists.push({ id, title: source.title || entry.title, fileName: `${id}.txt`, url: source.url,
        permissionMask, format: source.format, group: groups.get(entry.title) });
    }
  }
}

if (args.has('--refresh-lists')) {
  // Resolve curated list repositories once, then download by immutable commit.
  // Scriptlet source commits are deliberately unaffected by a list refresh.
  for (const id of ['ublock-filters', 'brave-filters']) {
    const repo = repository(id);
    const result = JSON.parse(await fetchBytes(`https://api.github.com/repos/${repo.repository}/commits/master`));
    if (!/^[a-f0-9]{40}$/.test(result.sha)) throw new Error('Invalid upstream commit');
    repo.commit = result.sha;
  }
  const downloads = await Promise.all(lock.lists.map(async list => {
    if (!safeName(list.fileName)) throw new Error('Unsafe list filename');
    let sourceUrl = list.url;
    let sourceCommit = null;
    for (const id of ['ublock-filters', 'brave-filters']) {
      const repo = repository(id);
      const prefix = `https://raw.githubusercontent.com/${repo.repository}/master/`;
      if (sourceUrl.startsWith(prefix)) {
        sourceCommit = repo.commit;
        sourceUrl = sourceUrl.replace(prefix, `https://raw.githubusercontent.com/${repo.repository}/${repo.commit}/`);
      }
    }
    const bytes = await fetchBytes(sourceUrl);
    const text = new TextDecoder('utf-8', { fatal: true }).decode(bytes);
    if (bytes.length === 0 || /<!doctype html|<html[\s>]/i.test(text)) throw new Error(`Invalid filter body: ${list.id}`);
    if (list.id === 'easylist' || list.id === 'easyprivacy') {
      sourceCommit = text.match(/^! Commit: ([a-f0-9]{40})$/m)?.[1] ?? null;
    }
    return { list, bytes, sourceUrl, sourceCommit };
  }));
  for (const { list, bytes, sourceUrl, sourceCommit } of downloads) {
    await fs.writeFile(path.join(sourceDir, 'originals', list.fileName), bytes);
    Object.assign(list, { sourceUrl, sourceCommit, sourceSha256: hash(bytes), sourceSize: bytes.length });
  }
  lock.bundledAtUtc = new Date().toISOString();
}

// Match Brave packager's conditional processing, including its unknown-condition
// behavior, while retaining the original preferred source files separately.
const conditions = new Map([
  ...lock.enabledConditions.map(c => [c, true]),
  ...lock.disabledConditions.map(c => [c, false]),
]);
function preprocess(text) {
  const stack = [];
  const output = [];
  for (const raw of text.split('\n')) {
    const line = raw.trim();
    const current = stack.length ? stack.at(-1) : 'include';
    const match = line.match(/^!#if (!?)(.*)$/);
    if (match) {
      if (current === 'exclude') stack.push('exclude');
      else {
        const value = conditions.get(match[2]);
        stack.push(value === undefined ? 'unknown' : (match[1] ? !value : value) ? 'include' : 'exclude');
      }
    } else if (line === '!#else') {
      if (!stack.length) throw new Error('Unexpected filter preprocessor else');
      const previous = stack.pop();
      stack.push(previous === 'unknown' ? 'unknown' : previous === 'include' ? 'exclude' : 'include');
    } else if (line === '!#endif') {
      if (!stack.length) throw new Error('Unexpected filter preprocessor endif');
      stack.pop();
    } else if (current !== 'exclude') output.push(raw.replace(/\r$/, ''));
  }
  if (stack.length) throw new Error('Unterminated filter preprocessor condition');
  return output.join('\n');
}

const lists = [];
for (const list of lock.lists) {
  if (!safeName(list.fileName)) throw new Error(`Unsafe list filename: ${list.fileName}`);
  const original = await read(`originals/${list.fileName}`);
  if (list.sourceSha256 && hash(original) !== list.sourceSha256) throw new Error(`Original source changed: ${list.id}`);
  let filtered = preprocess(new TextDecoder('utf-8', { fatal: true }).decode(original));
  if (!(list.permissionMask & 2)) filtered = filtered.split('\n').filter(l => !l.includes('+js(brave-')).join('\n');
  const bytes = Buffer.from(filtered, 'utf8');
  lists.push({ ...list, sha256: hash(bytes), size: bytes.length, preprocessed: true });
  await fs.writeFile(path.join(assetDir, list.fileName), bytes);
}

// Import upstream ES modules instead of parsing JavaScript as text. Rust's
// resource assembler omits redirect resources with params; keep that behavior.
const ubRoot = path.join(sourceDir, 'vendor', 'brave-ublock');
const { default: redirectMap } = await import(pathToFileURL(path.join(ubRoot, 'src/js/redirect-resources.js')));
const { builtinScriptlets } = await import(pathToFileURL(path.join(ubRoot, 'src/js/resources/scriptlets.js')));
const mime = new Map([['css','text/css'],['gif','image/gif'],['html','text/html'],['js','application/javascript'],
  ['json','application/json'],['mp3','audio/mp3'],['mp4','video/mp4'],['png','image/png'],['txt','text/plain'],['xml','text/xml']]);
const resources = [];
for (const [name, props] of redirectMap) {
  if (props.params || name === 'google-ima-dai.js') continue;
  if (path.basename(name) !== name || name.includes('..')) throw new Error(`Unsafe resource path: ${name}`);
  const kind = mime.get(path.extname(name).slice(1)) || 'application/octet-stream';
  let bytes = await fs.readFile(path.join(ubRoot, 'src/web_accessible_resources', name));
  if (['application/javascript','text/html','text/plain'].includes(kind)) bytes = Buffer.from(bytes.toString('utf8').replaceAll('\r', ''));
  resources.push({ name, aliases: typeof props.alias === 'string' ? [props.alias] : props.alias || [],
    kind: { mime: kind }, content: bytes.toString('base64') });
}
const brRoot = path.join(sourceDir, 'vendor', 'brave-adblock-resources');
const metadata = JSON.parse(await fs.readFile(path.join(brRoot, 'metadata.json'), 'utf8'));
for (const item of metadata) {
  if (path.basename(item.resourcePath) !== item.resourcePath) throw new Error('Unsafe Brave resource path');
  const bytes = await fs.readFile(path.join(brRoot, 'resources', item.resourcePath));
  resources.push({ name: item.name, aliases: item.aliases || [], kind: item.kind,
    content: bytes.toString('base64'), ...(item.name.startsWith('brave-') ? { permission: 2 } : {}) });
}
for (const entry of builtinScriptlets) {
  resources.push({ name: entry.name, aliases: entry.aliases || [], kind: { mime: 'application/javascript' },
    content: Buffer.from(entry.fn.toString()).toString('base64'),
    ...(entry.dependencies?.length ? { dependencies: entry.dependencies } : {}),
    ...(entry.requiresTrust ? { permission: 1 } : {}) });
}
const resourceNames = new Map();
for (const resource of resources) {
  for (const name of [resource.name, ...resource.aliases]) {
    if (resourceNames.has(name)) throw new Error(`Duplicate resource name/alias: ${name}`);
    resourceNames.set(name, resource);
  }
}
for (const resource of resources) {
  for (const dependency of resource.dependencies || []) {
    if (resourceNames.get(dependency)?.name !== dependency) throw new Error(`Missing canonical dependency: ${dependency}`);
  }
}
const resourceBytes = Buffer.from(`${JSON.stringify(resources)}\n`);
await fs.writeFile(path.join(assetDir, 'resources.json'), resourceBytes);
const licenses = [
  { id: 'MPL-2.0', fileName: 'licenses/MPL-2.0.txt', title: 'Mozilla Public License 2.0',
    sources: ['https://github.com/brave/adblock-rust','https://github.com/brave/adblock-lists','https://github.com/brave/adblock-resources','https://github.com/brave/brave-core-crx-packager'] },
  { id: 'GPL-3.0', fileName: 'licenses/GPL-3.0.txt', title: 'GNU General Public License 3',
    sources: ['https://github.com/uBlockOrigin/uAssets','https://github.com/brave/uBlock','https://github.com/gorhill/uBlock','https://easylist.to/pages/licence.html'] },
  { id: 'MIT', fileName: 'licenses/urlhaus-LICENSE', title: 'URLhaus filter MIT license', sourceUrl: 'https://gitlab.com/malware-filter/urlhaus-filter/-/blob/main/LICENSE' },
  { id: 'CC0-1.0', fileName: 'licenses/urlhaus-LICENSE-CC0.md', title: 'URLhaus data CC0 1.0', sourceUrl: 'https://gitlab.com/malware-filter/urlhaus-filter/-/blob/main/LICENSE-CC0.md' },
  { id: 'MIT', fileName: 'licenses/MozillaVideoBackgroundPlay-MIT.txt', title: 'Mozilla video background play MIT license',
    sourceUrl: 'https://github.com/mozilla/video-bg-play/blob/7b034c926f3ab3174120695a59553fb83dbcd74c/LICENSE' },
  { id: 'MIT', fileName: 'licenses/TwitchAdSolutions-MIT.txt', title: 'TwitchAdSolutions MIT license',
    sourceUrl: 'https://github.com/pixeltris/TwitchAdSolutions/blob/c51ef2fe8f667f9dc9216eb550924cf0d732ce27/LICENSE' },
  { id: 'BSD-2-Clause', fileName: 'licenses/BSD-2-Clause.txt', title: 'Page visibility script BSD 2-Clause license',
    sourceUrl: 'https://addons.mozilla.org/en-US/firefox/addon/disable-page-visibility/' },
];
for (const license of licenses) license.sha256 = hash(await fs.readFile(path.join(assetDir, license.fileName)));
const manifest = {
  schemaVersion: 1, engineVersion: lock.engineVersion, bundledAtUtc: lock.bundledAtUtc,
  enabledConditions: lock.enabledConditions, disabledConditions: lock.disabledConditions,
  unknownConditionBehavior: lock.unknownConditionBehavior,
  lists,
  resources: { fileName: 'resources.json', url: null, sha256: hash(resourceBytes), size: resourceBytes.length,
    count: resources.length, sourceLockFile: 'source/source-lock.json' },
  licenses,
};
await fs.writeFile(path.join(assetDir, 'manifest.json'), json(manifest));
await fs.writeFile(lockPath, json(lock));
console.log(`Built ${lists.length} lists and ${resources.length} resources for adblock-rust ${lock.engineVersion}.`);
