'use strict';
const assert = require('node:assert/strict');
const path = require('node:path');
const fs = require('node:fs');
const { chromium } = require(path.resolve('.tools/mods-ui-check/node_modules/playwright-core'));
const script = path.resolve('src/Corion.Shell/Pages/release-summary.js');
const css = path.resolve('src/Corion.Shell/Pages/release-summary.css');
const output = path.resolve('obj/release-summary-check');
const noPlans = 'No plans yet :( check our GitHub or website for more roadmap plans <3';
(async () => {
  const browser = await chromium.launch({ headless: true, executablePath: 'C:/Program Files (x86)/Microsoft/Edge/Application/msedge.exe', args: ['--no-first-run'] });
  try {
    const page = await browser.newPage({ viewport: { width: 940, height: 900 } });
    const errors = []; page.on('pageerror', error => errors.push(error.message));
    await page.setContent('<!doctype html><html><head><style>:root{color-scheme:dark;--edge:#36312c;--panel:#1c1916;--muted:#bfb8af;--foreground:#f8f2e8}*{box-sizing:border-box}body{margin:0;padding:24px;background:#101010;color:var(--foreground);font:14px "Segoe UI",sans-serif}</style></head><body><main><div id="summary"></div></main></body></html>');
    await page.addScriptTag({ path: script }); await page.addStyleTag({ path: css });
    const summary = { version: '3.10', name: 'Flow & Freedom', displayVersion: '3.1', header: 'The 3.1 Update is Here!', currentBuild: '3.10 - Flow & Freedom', newFeatures: ['Move folders between homepage and sidebar.', 'Choose a 12-hour or 24-hour clock.'], fixes: ['Canonical website suggestions.'], removed: ['Version removed from the clock area.'], nextPlans: [], isAvailable: true };
    await page.evaluate(summary => corionReleaseSummary.render(document.getElementById('summary'), summary), summary);
    assert.equal(await page.locator('.release-summary-title').innerText(), summary.header);
    assert.deepEqual(await page.locator('.release-summary-section h4').allTextContents(), ['Here is what’s new', 'Here is what we fixed', 'Here is what we removed', 'Here is our plan for the next update']);
    assert.equal(await page.locator('.release-summary-build-value').innerText(), summary.currentBuild);
    assert.equal(await page.locator('[data-release-section="nextPlans"] li').innerText(), noPlans);
    fs.mkdirSync(output, { recursive: true }); await page.screenshot({ path: path.join(output, 'settings-summary-940.png'), fullPage: true });
    console.log('PASS: current build, exact headings and the requested roadmap fallback.');

    await page.evaluate(summary => corionReleaseSummary.render(document.getElementById('summary'), { ...summary, newFeatures: ['<img src=x onerror="window.injected=true">', ...Array(100).fill('x'.repeat(3000))], fixes: [], removed: [], nextPlans: [] }), summary);
    assert.equal(await page.locator('#summary img').count(), 0);
    assert.equal(await page.evaluate(() => window.injected), undefined);
    assert.equal(await page.locator('[data-release-section="newFeatures"] li').count(), 30);
    assert.ok(await page.locator('[data-release-section="newFeatures"] li').evaluateAll(items => items.every(item => item.textContent.length <= 1200)));
    assert.equal(await page.locator('[data-release-section="fixes"] .release-summary-empty').innerText(), 'No fixes listed for this build.');
    console.log('PASS: release text is bounded, rendered literally and safe when sections are empty.');

    await page.evaluate(summary => corionReleaseSummary.render(document.getElementById('summary'), summary), summary);
    for (const width of [320, 480]) {
      await page.setViewportSize({ width, height: 780 });
      assert.ok(await page.evaluate(() => document.documentElement.scrollWidth <= innerWidth), 'Summary overflows the narrow viewport.');
      await page.screenshot({ path: path.join(output, `settings-summary-${width}.png`), fullPage: true });
    }
    await page.evaluate(() => corionReleaseSummary.render(document.getElementById('summary'), null));
    assert.equal(await page.locator('.release-summary-title').count(), 0, 'A later failure left stale release data.');
    assert.match(await page.locator('#summary').innerText(), /unavailable/i);
    assert.deepEqual(errors, []);
    console.log('PASS: 320/480px layouts fit, replacements remove stale data and the module raises no page errors.');
  } finally { await browser.close(); }
})().catch(error => { console.error(error); process.exitCode = 1; });
