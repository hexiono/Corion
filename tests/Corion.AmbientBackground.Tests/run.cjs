const assert = require('node:assert/strict');
const fs = require('node:fs');
const path = require('node:path');
const { execFileSync } = require('node:child_process');
const { pathToFileURL } = require('node:url');
const modulePath = path.resolve(__dirname, '../../src/Corion.Shell/Pages/ambient-background.js');
assert.ok(fs.existsSync(modulePath), 'The background freeze/resume controller is missing.');
function playwright() {
  try { return require('playwright'); } catch (_) { }
  const cache = path.join(process.env.LOCALAPPDATA, 'npm-cache', '_npx');
  for (const folder of fs.readdirSync(cache)) { try { return require(path.join(cache, folder, 'node_modules', 'playwright')); } catch (_) { } }
  throw new Error('Install Playwright or make its existing package available to this fixture.');
}
const tools = path.join(process.env.LOCALAPPDATA, 'Corion', 'Shell', 'Mods', 'Tools');
const ffmpeg = process.env.CORION_FFMPEG || fs.readdirSync(tools).map(folder => path.join(tools, folder, 'ffmpeg.exe')).find(file => fs.existsSync(file));
assert.ok(ffmpeg, 'A local ffmpeg fixture generator is required.');
const output = path.join(__dirname, 'obj', 'fixtures'); fs.mkdirSync(output, { recursive: true });
const gif = path.join(output, 'moving.gif'), webm = path.join(output, 'moving.webm'), image = path.join(output, 'still.png');
function generate(target, arguments) { if (!fs.existsSync(target)) execFileSync(ffmpeg, ['-nostdin', '-hide_banner', '-loglevel', 'error', ...arguments, '-y', target], { windowsHide: true }); }
generate(gif, ['-f','lavfi','-i','testsrc2=size=96x64:rate=6','-t','3']);
generate(webm, ['-f','lavfi','-i','testsrc2=size=96x64:rate=12','-t','3','-c:v','libvpx-vp9','-pix_fmt','yuv420p','-an']);
generate(image, ['-f','lavfi','-i','color=c=orange:size=96x64','-frames:v','1']);
const fixture = path.join(output, 'start.html');
fs.writeFileSync(fixture, `<!doctype html><html><head><style>html,body{margin:0;background:#191715}.wallpaper{position:fixed;inset:0;width:320px;height:240px;object-fit:cover;object-position:75% 25%}.wallpaper[hidden]{display:none}</style></head><body><img id="image" class="wallpaper" hidden><video id="video" class="wallpaper" muted loop playsinline hidden></video><script src="${pathToFileURL(modulePath).href}"></script><script>window.nativeActive=false;window.reduced=false;window.readyCount=0;window.failed=0;window.controller=CorionAmbientBackground.create({image:document.getElementById('image'),video:document.getElementById('video'),visible:()=>nativeActive,reducedMotion:()=>reduced,onReady:()=>readyCount++,onFailure:()=>failed++});</script></body></html>`);
const delay = milliseconds => new Promise(resolve => setTimeout(resolve, milliseconds));
(async () => {
  const browser = await playwright().chromium.launch({ headless: true });
  try {
    const page = await browser.newPage({ viewport: { width: 320, height: 240 } });
    const gifBytes = [...fs.readFileSync(gif)];
    await page.addInitScript(bytes => {
      const nativeFetch = window.fetch.bind(window);
      window.fetch = (url, options) => String(url).startsWith('corion-bg://gif/') ? Promise.resolve(new Response(new Uint8Array(bytes), { headers: {'content-type':'image/gif','content-length':String(bytes.length)} })) : nativeFetch(url, options);
    }, gifBytes);
    await page.goto(pathToFileURL(fixture).href);
    const gifUrl = 'corion-bg://gif/' + 'a'.repeat(64) + '.gif';
    await page.evaluate(({ url, gifUrl }) => controller.apply(url, 'gif', gifUrl), { url: pathToFileURL(gif).href, gifUrl });
    await page.waitForFunction(() => controller.state.ready);
    assert.deepEqual(await page.evaluate(() => ({frame:controller.state.frameIndex,timer:controller.state.scheduled})), {frame:0,timer:false}, 'Inactive startup must hold one GIF frame and schedule no animation.');
    await page.evaluate(() => { nativeActive = true; controller.sync(); });
    await page.waitForFunction(() => controller.state.frameIndex > 1);
    await page.evaluate(() => { nativeActive = false; controller.sync(); });
    const frozenIndex = await page.evaluate(() => controller.state.frameIndex);
    assert.ok(frozenIndex > 0, 'The held GIF must be the displayed animation frame, not frame zero.');
    const frozen = await page.screenshot({ path: path.join(output,'gif-frozen.png') });
    await delay(550); assert.deepEqual(await page.screenshot(), frozen, 'Inactive GIF frame changed.');
    assert.equal(await page.evaluate(() => controller.state.scheduled), false);
    assert.equal(await page.evaluate(() => getComputedStyle(document.getElementById('mod-background-frame')).objectPosition), '75% 25%');
    await page.evaluate(() => { nativeActive = true; controller.sync(); });
    await page.waitForFunction(index => controller.state.frameIndex !== index, frozenIndex);
    await page.evaluate(() => { reduced = true; controller.sync(); });
    const reducedFrame = await page.screenshot(); await delay(300); assert.deepEqual(await page.screenshot(), reducedFrame);
    assert.equal(await page.evaluate(() => controller.state.scheduled), false);
    console.log('PASS: real moving GIF resumes, holds the displayed frame with no inactive timer, preserves crop and respects reduced motion.');

    await page.evaluate(url => { reduced=false;nativeActive=true;controller.apply(url,'video'); }, pathToFileURL(webm).href);
    await page.waitForFunction(() => controller.state.ready && document.getElementById('video').currentTime > .3);
    await page.evaluate(() => { nativeActive=false;controller.sync(); });
    assert.equal(await page.evaluate(() => document.getElementById('video').getAttribute('src')), pathToFileURL(webm).href, 'Inactive video source was removed.');
    const pausedTime = await page.evaluate(() => document.getElementById('video').currentTime);
    const stillVideo = await page.screenshot({path:path.join(output,'video-frozen.png')});
    await delay(400); assert.deepEqual(await page.screenshot(), stillVideo, 'Inactive video displayed a black or changed frame.');
    assert.equal(await page.evaluate(() => document.getElementById('video').currentTime), pausedTime);
    assert.equal(await page.evaluate(() => controller.state.held), true);
    await page.evaluate(() => {nativeActive=true;controller.sync();});
    await page.waitForFunction(time => document.getElementById('video').currentTime > time + .1, pausedTime);
    console.log('PASS: real local WebM keeps its source, captures the last displayed frame and resumes at its paused position.');

    await page.evaluate(url => {nativeActive=false;controller.apply(url,'image');},pathToFileURL(image).href);
    await page.waitForFunction(() => controller.state.ready && !document.getElementById('image').hidden);
    const imageSource = await page.evaluate(() => document.getElementById('image').src);
    await page.evaluate(() => controller.sync()); await delay(100);
    assert.equal(await page.evaluate(() => document.getElementById('image').src),imageSource);
    assert.equal(await page.evaluate(() => document.getElementById('image').hidden),false);
    await page.evaluate(({url,gifUrl,image}) => {controller.apply(url,'gif',gifUrl);controller.apply(image,'image');}, {url:pathToFileURL(gif).href,gifUrl,image:pathToFileURL(image).href});
    await page.waitForFunction(() => controller.state.ready && controller.state.kind === 'image');
    await delay(200); assert.equal(await page.evaluate(() => controller.state.kind),'image');
    assert.equal(await page.evaluate(() => controller.state.scheduled),false);
    await page.evaluate(() => controller.dispose());
    assert.equal(await page.evaluate(() => document.getElementById('mod-background-frame')),null);
    console.log('PASS: still photographs persist while inactive; rapid GIF replacement cannot paint stale data; disposal removes timers and surfaces.');
    assert.equal(await page.evaluate(() => failed),0,'A local fixture failed to render.');
  } finally { await browser.close(); }
})().catch(error => { console.error(error); process.exitCode=1; });
