'use strict';
const assert = require('node:assert/strict');
const fs = require('node:fs');
const path = require('node:path');
const http = require('node:http');
const { chromium } = require(path.resolve('.tools/mods-ui-check/node_modules/playwright-core'));
const root = process.cwd();
const output = path.resolve('obj/revisit-validation/homepage');
fs.mkdirSync(output, { recursive: true });
const server = http.createServer((request, response) => {
  const address = new URL(request.url, 'http://localhost');
  const file = path.resolve(root, address.pathname.startsWith('/Pages/') ? 'src/Corion.Shell' + address.pathname : '.' + address.pathname);
  if (!file.startsWith(root + path.sep)) { response.writeHead(403); return response.end(); }
  fs.readFile(file, (error, data) => {
    if (error) { response.writeHead(404); return response.end(); }
    response.setHeader('Content-Type', ({ '.html': 'text/html', '.css': 'text/css', '.js': 'text/javascript', '.jpg': 'image/jpeg', '.png': 'image/png' })[path.extname(file)] || 'application/octet-stream');
    response.end(data);
  });
});
(async () => {
  await new Promise(resolve => server.listen(0, '127.0.0.1', resolve));
  const browser = await chromium.launch({ headless: true, executablePath: 'C:/Program Files (x86)/Microsoft/Edge/Application/msedge.exe', args: ['--no-first-run'] });
  try {
    for (const scale of [1, 1.5, 2]) {
      for (const size of [{ width: 1400, height: 900 }, { width: 720, height: 600 }]) {
        const context = await browser.newContext({ viewport: size, deviceScaleFactor: scale, reducedMotion: 'reduce' });
        const page = await context.newPage();
        const errors = [];
        page.on('pageerror', error => errors.push(error.message));
        await page.addInitScript(() => { window.messages = []; window.CefSharp = { PostMessage: value => messages.push(value) }; });
        await page.goto('http://127.0.0.1:' + server.address().port + '/Pages/start.html');
        await page.waitForFunction(() => window.corionPresentation?.ready);
        await page.evaluate(() => corionPresentation.reveal(corionPresentation.documentId, false));
        const normal = await page.evaluate(() => ({ title: getComputedStyle(document.querySelector('.wordmark')).fontFamily, weight: getComputedStyle(document.querySelector('.wordmark')).fontWeight, search: getComputedStyle(document.querySelector('.search')).backgroundColor, logo: document.querySelector('.logo image').getAttribute('href'), width: document.documentElement.scrollWidth }));
        assert.match(normal.title, /Georgia/); assert.equal(normal.weight, '400');
        assert.match(normal.search, /rgba\(/); assert.match(normal.logo, /corion-logo\.png$/);
        assert.ok(normal.width <= size.width + 1, 'Homepage has no horizontal overflow.');
        await page.evaluate(() => { document.documentElement.toggleAttribute('data-custom-background', true); });
        assert.equal(await page.locator('.credit').evaluate(element => getComputedStyle(element).display), 'none', 'Custom wallpapers have no bundled-photo attribution.');
        assert.equal(await page.locator('.search').evaluate(element => getComputedStyle(element).backgroundColor), 'rgba(16, 16, 16, 0.72)', 'Bright custom backgrounds retain a readable search surface.');
        await page.evaluate(() => { document.documentElement.dataset.contrast = 'high'; });
        assert.equal(await page.locator('.search').evaluate(element => getComputedStyle(element).backgroundColor), 'rgb(16, 16, 16)');
        await page.evaluate(() => { document.documentElement.dataset.contrast = 'normal'; document.documentElement.toggleAttribute('data-custom-background', false); });
        if (scale === 1 && size.width === 1400) await page.screenshot({ path: path.join(output, 'normal.png') });
        await page.goto('http://127.0.0.1:' + server.address().port + '/Pages/private.html');
        await page.waitForFunction(() => window.corionPresentation?.ready);
        assert.equal(await page.locator('.clock,.quickbar,#home-suggestions').count(), 0);
        assert.equal(await page.locator('.wordmark').evaluate(element => getComputedStyle(element).fontWeight), '400');
        const search = await page.locator('#private-search').boundingBox();
        assert.ok(Math.abs(search.x + search.width / 2 - size.width / 2) < 1, 'Private search is centered.');
        await page.evaluate(() => corionPrivate.applyPreferences({ provider: 'DuckDuckGo', contrast: 'normal' }));
        await page.locator('#private-query').fill('private study fixture');
        await page.locator('#private-query').press('Enter');
        const message = await page.evaluate(() => messages.find(value => value.type === 'corion.private.search'));
        assert.equal(message.text, 'private study fixture');
        assert.equal(await page.locator('#private-query').getAttribute('placeholder'), 'Search privately with DuckDuckGo or enter address');
        assert.equal(await page.evaluate(() => messages.some(value => /suggest|history|dashboard/.test(value.type))), false);
        if (scale === 1 && size.width === 1400) await page.screenshot({ path: path.join(output, 'private.png') });
        assert.deepEqual(errors, []);
        console.log(`PASS: normal/private homepage, original logo, translucency, contrast and private Enter at ${size.width}x${size.height}, ${scale * 100}% scale.`);
        await context.close();
      }
    }
  } finally { await browser.close(); await new Promise(resolve => server.close(resolve)); }
})().catch(error => { console.error(error); process.exitCode = 1; server.close(); });
