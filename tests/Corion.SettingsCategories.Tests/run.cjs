'use strict';
const assert = require('node:assert/strict');
const fs = require('node:fs');
const path = require('node:path');
const http = require('node:http');
const { chromium } = require(path.resolve('.tools/mods-ui-check/node_modules/playwright-core'));
const root = process.cwd();
const output = path.join(root, 'obj/settings-declutter-check');
fs.mkdirSync(output, { recursive: true });
const preferences = {
  startupBehavior: 'restore', searchEndpoint: 'https://search.brave.com/search?q={query}', searchSuggestionsEnabled: true,
  clockFont: 'serif', quickbarPosition: 'pos-right', backgroundDim: .42, shieldAggressiveness: 'strict', hibernationMinutes: 30,
  askToSaveLogins: true, showTaskbarHistory: true, themePreset: 'stone', uiContrast: 'normal', bookmarksBarMode: 'new-tab',
  showHomeLogo: true, showHomeClock: true, showHomeShortcuts: true, showHomeBlockedCount: false,
  toolbarOrder: ['player', 'music', 'logins', 'dock', 'reminders', 'calculator', 'extensions', 'downloads', 'settings', 'menu'], toolbarHiddenItems: ['dock'],
  showTabPreviews: true, downloadNotifications: false, watchNotifications: false, privateAudioEnabled: false,
  privateAudioMuted: false, privateAudioVolume: .25, musicWidgetEnabled: true, musicPlayerSource: 'spotify', musicPlayerCustomUrl: '',
  defaultProtectionEnabled: true
};
const historyRow = { id: 'a'.repeat(32), query: 'secret-history-fixture', searchedAt: '2026-10-14T12:00:00Z' };
const loginRow = { id: 'b'.repeat(32), origin: 'https://accounts.example/', username: 'secret-account-fixture' };
const tests = [];
const test = (name, run) => tests.push({ name, run });
const server = http.createServer((request, response) => {
  const pathname = new URL(request.url, 'http://localhost').pathname;
  const file = path.resolve(root, pathname.startsWith('/Pages/') ? 'src/Corion.Shell' + pathname : '.' + pathname);
  if (!file.startsWith(root + path.sep)) { response.writeHead(403); response.end(); return; }
  fs.readFile(file, (error, bytes) => {
    if (error) { response.writeHead(404); response.end(); return; }
    response.setHeader('Content-Type', ({ '.html': 'text/html', '.png': 'image/png' })[path.extname(file)] || 'application/octet-stream');
    response.end(bytes);
  });
});
let browser, address;
async function pageFor(hash = '', viewport = { width: 1280, height: 900 }) {
  const page = await browser.newPage({ viewport });
  page.failures = [];
  page.on('pageerror', error => page.failures.push(error.message));
  await page.addInitScript(() => { window.testMessages = []; window.CefSharp = { PostMessage: message => window.testMessages.push(message) }; });
  await page.goto(address + hash);
  await page.waitForFunction(() => !!window.corionSettings);
  await page.waitForFunction(() => window.corionPresentation?.ready === true);
  await page.evaluate(() => window.corionPresentation.reveal(window.corionPresentation.documentId, false));
  return page;
}
async function snapshot(page, changes = {}, reply = true) {
  await page.evaluate(({ preferences, changes, reply }) => {
    const messages = window.testMessages;
    const request = messages.filter(message => message.type === 'corion.settings.get' || message.type === 'corion.settings.set' || message.type === 'corion.settings.mods.open' || message.type === 'corion.settings.tools.open' || message.type.startsWith('corion.settings.profile.picture.') || message.type.startsWith('corion.settings.logins.')).at(-1);
    const historyMessage = messages.filter(message => message.type === 'corion.settings.get' || message.type === 'corion.settings.history.section').at(-1);
    window.corionSettings.receive({ documentId: window.corionPresentation.documentId, requestId: reply ? request.requestId : '',
      preferences, historyEpoch: historyMessage.historyEpoch, historyAccessRevision: 10,
      historyAllowed: false, historyLockEnabled: true, historyLockManageAllowed: true, history: [],
      loginsAllowed: true, logins: [], favourites: [], taskbarAllowed: true, taskbarNeedsRecovery: false,
      version: '3.01 - Settings Simplified', profileName: 'Fixture profile', ...changes });
  }, { preferences, changes, reply });
}
async function selected(page) { return page.locator('[role="tab"][aria-selected="true"]').getAttribute('id'); }
async function latestHistory(page) { return page.evaluate(() => window.testMessages.filter(message => message.type === 'corion.settings.history.section').at(-1)); }

test('nine categories retain controls in their new homes without duplicate IDs', async () => {
  const page = await pageFor();
  try {
    assert.deepEqual(await page.locator('[role="tab"] span').allTextContents(), ['General', 'Profiles', 'Study / Recovery', 'Corion Mods', 'Shield / Privacy', 'Search History', 'Extensions', 'Updates', 'About']);
    assert.equal(await page.locator('[role="tabpanel"]').count(), 9);
    for (const id of ['toolbarOrder', 'toolbarHiddenItems', 'open-native-customization', 'open-shortcut-media'])
      assert.equal(await page.locator('#' + id).evaluate(node => node.closest('[role="tabpanel"]').id), 'panel-mods', id);
    for (const id of ['showTabPreviews', 'hibernationMinutes', 'bookmarksBarMode', 'showTaskbarHistory', 'favourite-form', 'favourites-list', 'clear-taskbar-history', 'open-web-panels'])
      assert.equal(await page.locator('#' + id).evaluate(node => node.closest('[role="tabpanel"]').id), 'panel-general', id);
    assert.equal(await page.locator('#panel-logins').evaluate(node => node.closest('[role="tabpanel"]').id), 'panel-history');
    assert.equal(await page.locator('#panel-logins').evaluate(node => !!node.closest('#history-content')), false, 'logins do not inherit history authorization');
    assert.equal(await page.locator('#quickbarPosition,[data-key="quickbarPosition"],#open-homepage-customization,[data-tool="appearance"]').count(), 0, 'duplicate layout editors and position pickers are removed');
    const ids = await page.locator('[id]').evaluateAll(nodes => nodes.map(node => node.id));
    assert.equal(new Set(ids).size, ids.length, 'IDs are unique');
    assert.equal(await page.locator('#tab-profiles use').getAttribute('href'), '#icon-profiles');
    assert.equal(await page.locator('#icon-profiles path').getAttribute('d'), 'M8,1 A3,3 0 1 1 8,7 A3,3 0 1 1 8,1 Z M2,15 L2,12 C2,9 14,9 14,12 L14,15');
    await snapshot(page);
    assert.equal(await page.locator('#themePreset,#uiContrast,#showHomeLogo,#showHomeClock,#showHomeShortcuts,#showHomeBlockedCount,#clockFont,#backgroundDim,#musicWidgetEnabled,#privateAudioEnabled,#privateAudioMuted,#privateAudioVolume').count(), 0, 'appearance and audio controls live only in Mods');
    assert.equal(await page.locator('[data-tool=permissions]').evaluate(node=>node.closest('[role=tabpanel]').id), 'panel-shield');
    assert.equal(await page.locator('#searchEndpoint').isVisible(), false);
    await page.locator('#searchProvider').selectOption('custom');
    assert.equal(await page.locator('#searchEndpoint').isVisible(), true);
    assert.equal(await page.locator('#hibernationMinutes').inputValue(), '30');
    assert.equal(await page.locator('#bookmarksBarMode').inputValue(), 'new-tab');
    assert.deepEqual(page.failures, []);
  } finally { await page.close(); }
});

test('old hash routes and native aliases open the canonical category and retained region', async () => {
  for (const [alias, category] of [['appearance', 'mods'], ['customization', 'mods'], ['performance', 'general'], ['taskbar', 'general'], ['logins', 'history']]) {
    const page = await pageFor('#' + alias);
    try {
      assert.equal(await selected(page), 'tab-' + category, 'hash ' + alias);
      assert.equal(await page.locator('#panel-' + alias).isVisible(), true);
      await snapshot(page);
      await page.getByRole('tab', { name: 'About', exact: true }).click();
      await page.evaluate(alias => window.corionSettings.showSection(alias), alias);
      assert.equal(await selected(page), 'tab-' + category, 'native ' + alias);
      assert.equal((await latestHistory(page)).value, category === 'history');
      assert.deepEqual(page.failures, []);
    } finally { await page.close(); }
  }
});

test('history passcode state and separate login authorization survive consolidation and stale replies', async () => {
  const page = await pageFor();
  try {
    await snapshot(page, { logins: [loginRow] });
    await page.getByRole('tab', { name: 'Search History', exact: true }).click();
    const historyMessage = await latestHistory(page);
    assert.equal(historyMessage.value, true);
    await snapshot(page, { history: [historyRow], historyAllowed: false, logins: [loginRow] }, false);
    assert.equal(await page.locator('#history-content').isVisible(), false);
    assert.equal(await page.locator('#history-list').textContent(), '');
    assert.equal(await page.locator('#panel-logins').isVisible(), true);
    assert.ok((await page.locator('#logins-list').textContent()).includes(loginRow.username));
    const before = await page.evaluate(() => window.testMessages.length);
    await page.getByRole('button', { name: 'Update password', exact: true }).click();
    assert.deepEqual(await page.evaluate(before => window.testMessages.slice(before).filter(message => !message.type.endsWith('.section')).map(message => message.type), before), ['corion.settings.logins.update']);
    await snapshot(page, { historyAllowed: false, logins: [loginRow] });
    await snapshot(page, { loginsAllowed: false, logins: [loginRow], historyAllowed: true, history: [historyRow], historyAccessRevision: 11 }, false);
    assert.equal(await page.locator('#add-login').isDisabled(), true);
    assert.equal(await page.locator('#logins-list').textContent(), '');
    assert.ok((await page.locator('#history-list').textContent()).includes(historyRow.query));
    await page.getByRole('tab', { name: 'General', exact: true }).click();
    assert.equal((await latestHistory(page)).value, false);
    assert.equal(await page.locator('#history-list').textContent(), '');
    await snapshot(page, { historyEpoch: historyMessage.historyEpoch, historyAllowed: true, history: [historyRow], historyAccessRevision: 99 }, false);
    assert.equal(await page.locator('#history-list').textContent(), '', 'old history epoch cannot repopulate a departed category');
    await page.locator('#settings-search').fill(loginRow.username);
    assert.equal(await page.locator('#settings-results button').count(), 0, 'account values never enter the static settings index');
    assert.deepEqual(page.failures, []);
  } finally { await page.close(); }
});

test('moved controls save once and the primary Mods action opens the existing live editor', async () => {
  const page = await pageFor();
  try {
    await snapshot(page);
    await page.getByRole('tab', { name: 'Corion Mods', exact: true }).click();
    assert.equal(await page.locator('#open-mods').getAttribute('class'), 'button primary');
    await page.getByRole('tab', { name: 'General', exact: true }).click();
    await page.locator('#hibernationMinutes').selectOption('15');
    const saves = await page.evaluate(() => window.testMessages.filter(message => message.type === 'corion.settings.set' && message.key === 'hibernationMinutes'));
    assert.equal(saves.length, 1); assert.equal(saves[0].value, 15);
    await snapshot(page);
    await page.getByRole('tab', { name: 'Corion Mods', exact: true }).click();
    await page.locator('#open-mods').click();
    assert.equal(await page.evaluate(() => window.testMessages.filter(message => message.type === 'corion.settings.mods.open').length), 1);
    assert.deepEqual(page.failures, []);
  } finally { await page.close(); }
});

test('keyboard categories and narrow layouts expose the consolidated content', async () => {
  const page = await pageFor();
  try {
    await snapshot(page);
    await page.locator('#tab-general').focus();
    await page.keyboard.press('ArrowDown'); assert.equal(await selected(page), 'tab-profiles');
    await page.keyboard.press('End'); assert.equal(await selected(page), 'tab-about');
    await page.keyboard.press('ArrowDown'); assert.equal(await selected(page), 'tab-general');
    for (const viewport of [{ width: 1280, height: 900 }, { width: 720, height: 600 }, { width: 360, height: 800 }]) {
      await page.setViewportSize(viewport);
      await page.getByRole('tab', { name: 'Corion Mods', exact: true }).click();
      assert.equal(await page.locator('#open-mods').isVisible(), true);
      assert.ok(await page.evaluate(() => document.documentElement.scrollWidth <= innerWidth), 'no horizontal overflow at ' + viewport.width);
      await page.screenshot({ path: path.join(output, 'mods-' + viewport.width + '.png'), fullPage: true });
    }
    await page.setViewportSize({ width: 1280, height: 900 });
    await page.getByRole('tab', { name: 'General', exact: true }).click();
    await page.screenshot({ path: path.join(output, 'general-1280.png'), fullPage: true });
    await page.getByRole('tab', { name: 'Search History', exact: true }).click();
    await snapshot(page, { logins: [loginRow] }, false);
    await page.screenshot({ path: path.join(output, 'history-locked-1280.png'), fullPage: true });
    assert.deepEqual(page.failures, []);
  } finally { await page.close(); }
});

test('profile picture preview and native choose/reset actions stay scoped to the profile', async () => {
  const page = await pageFor('#profiles');
  const picture = 'data:image/png;base64,' + fs.readFileSync(path.join(root, 'assets/brand/corion-logo.png')).toString('base64');
  try {
    await snapshot(page, { profilePicture: picture, profilePictureAllowed: true });
    assert.equal(await page.locator('#profile-picture-image').getAttribute('href'), picture);
    await page.screenshot({ path: path.join(output, 'profiles-picture-1280.png'), fullPage: true });
    await page.setViewportSize({ width: 360, height: 740 });
    assert.equal(await page.evaluate(() => document.documentElement.scrollWidth <= innerWidth), true, 'profile picture controls fit a narrow Settings page');
    await page.getByRole('button', { name: 'Change profile picture', exact: true }).click();
    await page.waitForFunction(() => testMessages.some(message => message.type === 'corion.settings.profile.picture.choose'));
    await snapshot(page, { profilePicture: null, profilePictureAllowed: true });
    assert.equal(await page.getByRole('button', { name: 'Reset profile picture', exact: true }).isEnabled(), false);
    await snapshot(page, { profilePicture: picture, profilePictureAllowed: true }, false);
    await page.getByRole('button', { name: 'Reset profile picture', exact: true }).click();
    await page.waitForFunction(() => testMessages.some(message => message.type === 'corion.settings.profile.picture.reset'));
    await snapshot(page, { profilePicture: 'https://invalid.example/photo.png', profilePictureAllowed: false });
    assert.equal(await page.locator('#profile-picture-image').getAttribute('href'), null);
    assert.equal(await page.getByRole('button', { name: 'Change profile picture', exact: true }).isEnabled(), false);
    assert.deepEqual(page.failures, []);
  } finally { await page.close(); }
});


test('permission action sends its native tool key from Privacy', async()=>{
  const page=await pageFor('#shield');
  try {await snapshot(page);await page.locator('[data-tool=permissions]').click();
    assert.equal(await page.evaluate(()=>testMessages.findLast(m=>m.type==='corion.settings.tools.open')?.key),'permissions');
  }finally{await page.close();}
});

test('Advanced search reveals custom providers and indexed results; Spotify fallback requires a click', async () => {
  const page=await pageFor();
  try {
    await snapshot(page,{preferences:{...preferences,searchEndpoint:'https://example.org/search?q={query}'}});
    assert.equal(await page.locator('#search-advanced').evaluate(el=>el.open),true);
    await page.locator('#search-advanced summary').click();
    await page.locator('#settings-search').fill('Search endpoint');
    await page.locator('#settings-results button').first().click();
    assert.equal(await page.locator('#searchEndpoint').isVisible(),true);
    await page.getByRole('tab',{name:'Corion Mods',exact:true}).click();
    assert.equal(await page.evaluate(()=>testMessages.some(m=>m.type==='corion.settings.music.external')),false);
    await page.getByRole('button',{name:'Open Spotify in Edge',exact:true}).click();
    assert.equal(await page.evaluate(()=>testMessages.filter(m=>m.type==='corion.settings.music.external').length),1,JSON.stringify(await page.evaluate(()=>({messages:testMessages,status:document.getElementById('save-status').textContent})))) ;
    assert.deepEqual(page.failures,[]);
  } finally {await page.close();}
});

test('privacy and legal information stay readable in Settings', async()=>{
  const page=await pageFor('#shield');
  try {
    assert.equal(await page.locator('#privacy-center').isVisible(),true);
    assert.match(await page.locator('#privacy-center').innerText(),/acoustic fingerprint/);
    assert.match(await page.locator('#privacy-center').innerText(),/1 MiB/);
    await page.getByRole('tab',{name:'About',exact:true}).click();
    assert.equal(await page.locator('#legal-information').isVisible(),true);
    assert.match(await page.locator('#legal-information').innerText(),/Unlicense/);
    assert.deepEqual(page.failures,[]);
    await page.screenshot({path:path.join(output,'privacy-legal-400.png'),fullPage:true});
  }finally{await page.close();}
});

test('finishing controls expose real performance settings and native tool actions', async()=>{
  const page=await pageFor('#performance');
  try {
    await snapshot(page,{preferences:{...preferences,performanceMode:'balanced',reduceMotion:false}});
    assert.equal(await page.locator('#performanceMode').inputValue(),'balanced');
    await page.locator('#performanceMode').selectOption('battery');
    assert.equal(await page.evaluate(()=>testMessages.findLast(m=>m.type==='corion.settings.set')?.key),'performanceMode');
    await snapshot(page,{preferences:{...preferences,performanceMode:'battery',reduceMotion:true,hibernationMinutes:15,showTabPreviews:false}});
    assert.equal(await page.locator('#hibernationMinutes').inputValue(),'15');
    assert.equal(await page.locator('#reduceMotion').inputValue(),'true');
    assert.equal(await page.locator('#showTabPreviews').inputValue(),'false');
    await page.locator('[data-tool=palette]').click();
    assert.equal(await page.evaluate(()=>testMessages.findLast(m=>m.type==='corion.settings.tools.open')?.key),'palette');
    assert.deepEqual(page.failures,[]);
    await page.screenshot({path:path.join(output,'finishing-settings.png'),fullPage:true});
  }finally{await page.close();}
});

test('expanded 4.0 tools send guarded native actions', async()=>{
  const page=await pageFor();
  try {
    await snapshot(page,{preferences});
    for (const key of ['setup','backup','health']) {
      await page.locator('[data-tool='+key+']').click();
      assert.equal(await page.evaluate(()=>testMessages.findLast(m=>m.type==='corion.settings.tools.open')?.key),key);
      await snapshot(page,{preferences});
    }
    await page.getByRole('tab',{name:'Updates',exact:true}).click();
    await page.locator('[data-tool=automaticupdates]').click();
    assert.equal(await page.evaluate(()=>testMessages.findLast(m=>m.type==='corion.settings.tools.open')?.key),'automaticupdates');
    assert.deepEqual(page.failures,[]);
  }finally{await page.close();}
});

(async () => {
  await new Promise(resolve => server.listen(0, '127.0.0.1', resolve));
  address = 'http://127.0.0.1:' + server.address().port + '/Pages/settings.html';
  browser = await chromium.launch({ headless: true, executablePath: 'C:/Program Files (x86)/Microsoft/Edge/Application/msedge.exe', args: ['--no-first-run'] });
  let failures = 0;
  try {
    for (const { name, run } of tests) {
      try { await run(); console.log('PASS: ' + name); }
      catch (error) { failures++; console.error('FAIL: ' + name + '\n' + error.stack); }
    }
    console.log((tests.length - failures) + '/' + tests.length + ' Settings category checks passed.');
    process.exitCode = failures ? 1 : 0;
  } finally { await browser.close(); server.close(); }
})().catch(error => { console.error(error); server.close(); process.exitCode = 1; });
