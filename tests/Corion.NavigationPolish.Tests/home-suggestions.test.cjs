'use strict';
const assert = require('node:assert/strict');
const fs = require('node:fs');
const path = require('node:path');
const http = require('node:http');
const { chromium } = require(path.resolve('.tools/mods-ui-check/node_modules/playwright-core'));
const root = process.cwd();
const output = path.resolve('obj/navigation-polish-validation');
fs.mkdirSync(output, { recursive: true });
const server = http.createServer((request, response) => {
  const url = new URL(request.url, 'http://localhost');
  const file = path.resolve(root, url.pathname.startsWith('/Pages/') ? 'src/Corion.Shell' + url.pathname : '.' + url.pathname);
  if (!file.startsWith(root + path.sep)) { response.writeHead(403); return response.end(); }
  fs.readFile(file, (error, data) => {
    if (error) { response.writeHead(404); return response.end(); }
    response.setHeader('Content-Type', ({ '.html': 'text/html', '.css': 'text/css', '.js': 'text/javascript', '.png': 'image/png', '.jpg': 'image/jpeg' })[path.extname(file)] || 'application/octet-stream');
    response.end(data);
  });
});

(async () => {
  await new Promise(resolve => server.listen(0, '127.0.0.1', resolve));
  const browser = await chromium.launch({ headless: true,
    executablePath: 'C:/Program Files (x86)/Microsoft/Edge/Application/msedge.exe', args: ['--no-first-run'] });
  try {
    const page = await browser.newPage({ viewport: { width: 1400, height: 900 }, reducedMotion: 'reduce' });
    const errors = [];
    page.on('pageerror', error => errors.push(error.message));
    await page.addInitScript(() => {
      window.messages = [];
      window.CefSharp = { PostMessage: value => messages.push(value) };
    });
    await page.goto('http://127.0.0.1:' + server.address().port + '/Pages/start.html');
    await page.waitForFunction(() => window.corionPresentation?.ready);
    await page.evaluate(() => { corionPresentation.reveal(corionPresentation.documentId, false); corionDashboard.setActive(true, false); });
    const rows = [
      { id: 'website-youtube.com', kind: 'website', text: 'YouTube', description: 'youtube.com · Website' },
      { id: 'query', kind: 'search', text: 'youtube', description: 'Search with Brave' },
      { id: 'search-music', kind: 'search', text: 'youtube music', description: 'Suggested search' }
    ];
    const input = page.locator('#search-input');
    async function populate() {
      await input.fill('youtube');
      const request = await page.evaluate(() => messages.filter(value => value.type === 'corion.home.suggestions.request').at(-1));
      assert.equal(request.query, 'youtube');
      await page.evaluate(({ request, rows }) => corionDashboard.receiveHomeSuggestions({ ...request, rows }), { request, rows });
      return request;
    }
    async function lastSubmit() {
      return page.evaluate(() => messages.filter(value => value.type === 'corion.home.suggestions.submit').at(-1));
    }
    await populate();
    await page.locator('[data-suggestion-id="website-youtube.com"]').click();
    assert.equal((await lastSubmit()).selectedId, 'website-youtube.com');
    console.log('PASS homepage pointer selects the canonical website row identity.');

    await populate();
    await input.press('ArrowDown'); await input.press('Enter');
    assert.equal((await lastSubmit()).selectedId, 'website-youtube.com');
    console.log('PASS homepage first keyboard choice retains website intent.');

    await populate();
    await input.press('ArrowDown'); await input.press('ArrowDown'); await input.press('Enter');
    assert.equal((await lastSubmit()).selectedId, 'query');
    await populate();
    await input.press('ArrowDown'); await input.press('ArrowDown'); await input.press('ArrowDown'); await input.press('Enter');
    assert.equal((await lastSubmit()).selectedId, 'search-music');
    console.log('PASS explicit query and provider phrase retain independent search identities.');

    const request = await populate();
    const option = page.locator('[data-suggestion-id="website-youtube.com"]');
    const bounds = await option.boundingBox();
    await page.mouse.move(bounds.x + 50, bounds.y + bounds.height / 2); await page.mouse.down();
    await page.evaluate(({ request, rows }) => corionDashboard.receiveHomeSuggestions({ ...request,
      rows: [...rows, { id: 'search-late', kind: 'search', text: 'youtube tutorials', description: 'Suggested search' }] }), { request, rows });
    await page.mouse.up();
    assert.equal((await lastSubmit()).selectedId, 'website-youtube.com');
    console.log('PASS a late provider response preserves a website pointer gesture.');

    await populate();
    await page.screenshot({ path: path.join(output, 'homepage-site-suggestions.png') });
    assert.deepEqual(errors, []);
  } finally { await browser.close(); await new Promise(resolve => server.close(resolve)); }
})().catch(error => { console.error(error); process.exitCode = 1; server.close(); });
