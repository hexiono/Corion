const assert = require('node:assert/strict');
const fs = require('node:fs');
const path = require('node:path');
const { execFileSync } = require('node:child_process');
const { pathToFileURL } = require('node:url');
function playwright() {
  try { return require('playwright'); } catch (_) {}
  const cache = path.join(process.env.LOCALAPPDATA, 'npm-cache', '_npx');
  for (const entry of fs.readdirSync(cache)) { try { return require(path.join(cache, entry, 'node_modules/playwright')); } catch (_) {} }
  throw new Error('Playwright is required.');
}
const root = path.resolve(__dirname, '../..');
const source = path.join(root, 'src/Corion.Shell/Pages/ambient-background.js');
const output = path.join(__dirname, 'obj/loops'); fs.mkdirSync(output, { recursive: true });
const tools = path.join(process.env.LOCALAPPDATA, 'Corion/Shell/Mods/Tools');
const ffmpeg = process.env.CORION_FFMPEG || fs.readdirSync(tools).map(entry => path.join(tools, entry, 'ffmpeg.exe')).find(fs.existsSync);
assert.ok(ffmpeg, 'A local FFmpeg fixture generator is required.');
const gif = path.join(output, 'boundary.gif'), video = path.join(output, 'boundary.webm');
if (!fs.existsSync(gif)) execFileSync(ffmpeg, ['-nostdin','-hide_banner','-loglevel','error','-f','lavfi','-i','testsrc2=size=96x64:rate=10','-t','0.8','-y',gif], { windowsHide:true });
if (!fs.existsSync(video)) execFileSync(ffmpeg, ['-nostdin','-hide_banner','-loglevel','error','-f','lavfi','-i','testsrc2=size=96x64:rate=24','-t','1','-c:v','libvpx-vp9','-pix_fmt','yuv420p','-an','-y',video], { windowsHide:true });
const html = path.join(output, 'boundary.html');
fs.writeFileSync(html, `<!doctype html><html><head><style>html,body{margin:0;background:#151515}.media{position:absolute;inset:0;width:320px;height:240px;object-fit:cover;object-position:75% 25%}.media[hidden]{display:none}</style></head><body><img id="image" class="media" hidden><video id="video" class="media" muted playsinline hidden></video><script src="${pathToFileURL(source).href}"></script><script>
window.active=false;window.reduced=false;window.failures=0;window.controller=CorionAmbientBackground.create({image:document.getElementById('image'),video:document.getElementById('video'),visible:()=>active,reducedMotion:()=>reduced,onFailure:()=>failures++});
window.samples=[];window.record=false;window.lastFrame=-1;
function sample(){if(record){const s=controller.state;const media=[...document.querySelectorAll('.media')].filter(el=>!el.hidden);let lit=false;for(const el of media){const c=document.createElement('canvas');c.width=32;c.height=24;try{c.getContext('2d').drawImage(el,0,0,32,24);const p=c.getContext('2d').getImageData(0,0,32,24).data;lit ||=p.some((v,i)=>i%4!==3&&v>30);}catch(e){}}samples.push({t:performance.now(),frame:s.frameIndex,loop:s.loopCount,time:s.playbackTime,ready:s.ready,lit,scheduled:s.scheduled});}requestAnimationFrame(sample)}requestAnimationFrame(sample);
</script></body></html>`);
const delay = ms => new Promise(resolve=>setTimeout(resolve,ms));
(async()=>{
  const edge = path.join(process.env['PROGRAMFILES(X86)'], 'Microsoft/Edge/Application/msedge.exe');
  const browser = await playwright().chromium.launch({headless:true,args:["--allow-file-access-from-files"],...(fs.existsSync(edge)?{executablePath:edge}:{})});
  try {
    const page = await browser.newPage({viewport:{width:320,height:240}});
    await page.addInitScript(bytes=>{
      const realFetch=window.fetch.bind(window);window.fetch=(url,options)=>String(url).startsWith('corion-bg://gif/')?Promise.resolve(new Response(new Uint8Array(bytes),{headers:{'content-type':'image/gif','content-length':String(bytes.length)}})):realFetch(url,options);
      window.decodeRequests=0;window.liveFrames=0;window.peakFrames=0;
      const nativeDecode=ImageDecoder.prototype.decode;
      ImageDecoder.prototype.decode=async function(options){window.decodeRequests++;const result=await nativeDecode.call(this,options);await new Promise(resolve=>setTimeout(resolve,35));const track=frame=>{window.liveFrames++;window.peakFrames=Math.max(window.peakFrames,window.liveFrames);const close=frame.close.bind(frame),clone=frame.clone.bind(frame);let closed=false;frame.close=()=>{if(!closed){closed=true;window.liveFrames--;}close()};frame.clone=()=>track(clone());return frame};track(result.image);return result;};
    }, [...fs.readFileSync(gif)]);
    await page.goto(pathToFileURL(html).href);
    const gifUrl='corion-bg://gif/'+'b'.repeat(64)+'.gif';
    await page.evaluate(({url,gifUrl})=>controller.apply(url,'gif',gifUrl),{url:pathToFileURL(gif).href,gifUrl});
    await page.waitForFunction(()=>controller.state.ready);
    assert.equal(await page.evaluate(()=>decodeRequests),1,'Inactive startup must decode only its displayed first frame.');
    await page.evaluate(()=>{active=true;record=true;controller.sync()});
    await page.waitForFunction(()=>samples.filter((s,i)=>i&&s.frame===0&&samples[i-1].frame>0).length>=4,{},{timeout:10000});
    let samples=await page.evaluate(()=>samples);
    const wraps=samples.filter((s,i)=>i&&s.frame===0&&samples[i-1].frame>0);
    const periods=wraps.slice(1).map((sample,i)=>sample.t-wraps[i].t);
    assert.ok(periods.every(ms=>ms>=700&&ms<=920),`An 800ms GIF must retain its cadence across boundaries despite a 35ms decode cost: ${periods.map(Math.round)}`);
    assert.ok(samples.every(s=>s.lit),'GIF exposed an empty canvas at a loop boundary.');
    assert.ok(await page.evaluate(()=>peakFrames<=3),'Decoded GIF frames must have a bounded first/next cache.');
    await page.evaluate(()=>{active=false;record=false;controller.sync()});await delay(100);
    const held=await page.screenshot(),before=await page.evaluate(()=>({frame:controller.state.frameIndex,requests:decodeRequests}));
    await delay(350);assert.deepEqual(await page.screenshot(),held,'Inactive GIF changed its held frame.');
    assert.deepEqual(await page.evaluate(()=>({frame:controller.state.frameIndex,requests:decodeRequests})),before,'Inactive GIF continued decoding.');
    assert.equal(await page.evaluate(()=>controller.state.scheduled),false);
    await page.evaluate(()=>{active=true;controller.sync()});await page.waitForFunction(frame=>controller.state.frameIndex!==frame,before.frame);
    console.log('PASS Edge: four real GIF loops keep 800ms cadence with decode cost absorbed before the deadline, no blank frame, bounded frames, and inactive decode/freeze/resume.');
    await page.evaluate(url=>{samples=[];record=true;active=true;controller.apply(url,'video')},pathToFileURL(video).href);
    await page.waitForFunction(()=>controller.state.ready);
    await page.waitForFunction(()=>controller.state.loopCount>=4,{},{timeout:8000});
    samples=await page.evaluate(()=>samples.filter(s=>s.ready&&s.time!==undefined));
    assert.ok(samples.length>100,'Loop fixture did not sample enough presented video frames.');
    if(samples.some(s=>!s.lit)) console.log(JSON.stringify({bad:samples.filter(s=>!s.lit).slice(0,8),total:samples.length,lit:samples.filter(s=>s.lit).length,videos:await page.evaluate(()=>[...document.querySelectorAll('video')].map(v=>({ready:v.readyState,hidden:v.hidden,time:v.currentTime,src:v.src})))},null,2));assert.ok(samples.every(s=>s.lit),'Video exposed a black/empty surface across a loop.');
    const boundaries=samples.filter((s,i)=>i&&s.loop>samples[i-1].loop);
    assert.equal(boundaries.length,4,'Every local video boundary must be observed.');
    assert.ok(boundaries.slice(1).every((s,i)=>s.t-boundaries[i].t<1150),'Video loop restart stalled instead of using the primed surface.');
    await page.evaluate(()=>{active=false;record=false;controller.sync()});
    const paused=await page.evaluate(()=>({time:controller.state.playbackTime,loop:controller.state.loopCount})),heldVideo=await page.screenshot();
    await delay(500);assert.deepEqual(await page.screenshot(),heldVideo,'Inactive video failed to retain its displayed pixels.');
    assert.deepEqual(await page.evaluate(()=>({time:controller.state.playbackTime,loop:controller.state.loopCount})),paused,'Inactive video reset or advanced its held timestamp.');
    assert.equal(await page.evaluate(()=>[...document.querySelectorAll('video')].every(v=>v.paused)),true,'A spare video remained active while inactive.');
    assert.equal(await page.evaluate(()=>controller.state.scheduled),false);
    await page.evaluate(()=>{active=true;controller.sync()});await page.waitForFunction(time=>controller.state.playbackTime!==time,paused.time);
    console.log('PASS Edge: four real local video loops use a primed surface without an empty frame, and both media surfaces pause with held timestamp preserved.');
    await page.evaluate(()=>{reduced=true;controller.sync()});const reducedShot=await page.screenshot();await delay(150);assert.deepEqual(await page.screenshot(),reducedShot);
    await page.evaluate(()=>controller.dispose());assert.equal(await page.evaluate(()=>liveFrames),0,'Disposal leaked a decoded GIF frame.');assert.equal(await page.evaluate(()=>document.querySelectorAll('video').length),1,'Disposal leaked its spare video.');
    assert.equal(await page.evaluate(()=>failures),0,'A real local loop failed.');
    console.log('PASS Edge: reduced motion and disposal cancel animation and release decoded frames and spare media.');
  }finally{await browser.close()}
})().catch(error=>{console.error(error);process.exitCode=1});
