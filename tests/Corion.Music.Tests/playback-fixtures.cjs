const fs = require('node:fs');
const vm = require('node:vm');
const assert = require('node:assert/strict');
const scripts = JSON.parse(fs.readFileSync(process.argv[2], 'utf8'));
function fixture(options = {}) {
  const media = { tagName: options.video ? 'VIDEO' : 'AUDIO', isConnected: true, readyState: 4, paused: false, loop: false, videoWidth: options.video ? 1280 : 0, videoHeight:720, duration: 100,volume:1,muted:false,mediaKeys:options.protected?{}:null,
    getBoundingClientRect(){return {left:12,top:24,width:640,height:360};},
    seekable: { length: 1, start: () => 0 }, currentTime: 24, playCalls: 0, pauseCalls: 0,
    async play() { this.paused = false; this.playCalls++; }, pause() { this.paused = true; this.pauseCalls++; },
    async requestPictureInPicture() { this.pipRequests = (this.pipRequests || 0) + 1; } };
  const mediaList = [media,...Array.from({length:(options.count||1)-1},()=>({...media}))];
  const buttons = options.buttons || [];
  const session = { playbackState: 'playing', metadata: { title: 'Fixture track', artist: 'Artist', artwork: [{src:'https://images.example/cover.png'}] },
    originalRegistrations: [], setActionHandler(action, callback) { this.originalRegistrations.push(action); } };
  const context = vm.createContext({ window: {}, navigator: { mediaSession: session }, location: { href: 'https://player.example/' }, URL,scrollX:0,scrollY:0,innerWidth:1280,innerHeight:720,
    document: { title: 'Source tab', pictureInPictureEnabled: true, pictureInPictureElement: null,
      createElement(){return {width:0,height:0,getContext(){return {drawImage(){if(options.tainted)throw new Error('SecurityError');}};},toDataURL(){return 'data:image/jpeg;base64,ZmFrZQ==';}};},
      querySelectorAll(selector) { return selector === 'video,audio' ? options.noMedia ? [] : mediaList : buttons; },
      querySelector(selector) { return buttons.find(b => selector.includes(b.testid || '__never__')) || null; } } });
  return { context, media,mediaList, session, run: async script => JSON.parse(await vm.runInContext(script, context)) };
}
function button(label, testid) {
  return { label, testid, disabled: false, clicks: 0, pressed: false,
    getAttribute(name) { return name === 'aria-label' ? this.label : name === 'aria-pressed' ? String(this.pressed) : null; },
    getClientRects() { return [{}]; }, click() { this.clicks++; this.pressed = !this.pressed; } };
}
(async () => {
  const multiple = fixture({video:true});
  const first = await multiple.run(scripts.attach);
  assert.equal(first.kind, 'video');
  const second = await multiple.run(scripts.attachSecond);
  assert.equal(second.existingLease, 'fixture-lease', 'Opening an already leased source should return its player, not replace the lease.');
  assert.equal((await multiple.run(scripts.poll)).exists, true, 'A second request must not retire the first source.');
  assert.equal(multiple.media.pipRequests || 0, 0, 'Corion floating videos must not use Chromium singleton PiP.');
  const two = fixture({video:true,count:2});const originalBridge=two.session.setActionHandler;
  await two.run(scripts.attach);await two.run(scripts.attachSecond);
  assert.equal((await two.run(scripts.poll)).exists,true);assert.equal((await two.run(scripts.pollSecond)).exists,true);
  await two.run(scripts.toggle);assert.equal(two.mediaList[0].paused,true);assert.equal(two.mediaList[1].paused,false,'Commands must stay with their original element.');
  await two.run(scripts.volume);await two.run(scripts.mute);
  assert.equal(two.media.volume,.25);assert.equal(two.media.muted,true);assert.equal(two.mediaList[1].volume,1);
  const frame=await two.run(scripts.frame);assert.equal(frame.exists,true);assert.equal(frame.data,'data:image/jpeg;base64,ZmFrZQ==');
  assert.equal(two.context.window.__corionFloatingPlayers.leases['fixture-lease'].canvas.width,960);
  await two.run(scripts.retire);assert.equal((await two.run(scripts.poll)).exists,false);assert.equal((await two.run(scripts.pollSecond)).exists,true);
  assert.notEqual(two.session.setActionHandler,originalBridge,'Retiring one source must preserve the shared action bridge.');
  await two.run(scripts.retireSecond);assert.equal(two.session.setActionHandler,originalBridge);
  const protectedVideo=fixture({video:true,protected:true});assert.match((await protectedVideo.run(scripts.attach)).error,/protected/i);
  const tainted=fixture({video:true,tainted:true});await tainted.run(scripts.attach);const surface=await tainted.run(scripts.frame);
  assert.equal(surface.surface,true);assert.deepEqual([surface.x,surface.y,surface.width,surface.height],[12,24,640,360]);
  console.log('PASS: simultaneous independent video leases, original-source volume/mute, bounded frames, cross-origin crop fallback and protected-video rejection.');
  const source = fixture(); const originalRegister = source.session.setActionHandler;
  assert.equal((await source.run(scripts.attach)).kind, 'audio');
  assert.equal(source.context.window.__corionFloatingPlayers.leases['fixture-lease'].media, source.media, 'Lease must point to the original media element.');
  let state = await source.run(scripts.poll);
  assert.equal(state.canNext, false); assert.equal(state.canPrevious, false); assert.equal(state.canRepeat, true);
  assert.equal(state.artwork, 'https://images.example/cover.png');
  assert.equal((await source.run(scripts.next)).applied, false);
  await source.run(scripts.toggle); assert.equal(source.media.paused, true); assert.equal(source.media.pauseCalls, 1);
  await source.run(scripts.toggle); assert.equal(source.media.playCalls, 1); assert.equal(source.media.paused, false);
  await source.run(scripts.repeat); assert.equal(source.media.loop, true);
  await source.run(scripts.stop); assert.equal(source.media.paused, true); assert.equal(source.media.currentTime, 0);
  const calls = source.media.playCalls + source.media.pauseCalls;
  assert.equal((await source.run(scripts.stale)).exists, false); assert.equal(calls, source.media.playCalls + source.media.pauseCalls);
  let nextCalls = 0; source.session.setActionHandler('nexttrack', () => { nextCalls++; });
  assert.equal((await source.run(scripts.poll)).canNext, true); await source.run(scripts.next); assert.equal(nextCalls, 1);
  await source.run(scripts.retire); assert.equal(source.context.window.__corionFloatingPlayers, undefined);
  assert.equal(source.session.setActionHandler, originalRegister, 'Retirement must restore the original Media Session API.');
  assert.equal((await source.run(scripts.toggle)).exists, false);
  console.log('PASS: original element play/pause/stop/repeat, capability checks, Media Session callbacks and lease retirement.');

  const previous = button('Previous track', 'control-button-skip-back'), next = button('Next track', 'control-button-skip-forward');
  const spotify = fixture({ buttons: [previous, next] }); await spotify.run(scripts.attachSpotify);
  assert.equal((await spotify.run(scripts.poll)).canPrevious, true); await spotify.run(scripts.previous); await spotify.run(scripts.next);
  assert.equal(previous.clicks, 1); assert.equal(next.clicks, 1); next.disabled = true;
  assert.equal((await spotify.run(scripts.poll)).canNext, false); assert.equal((await spotify.run(scripts.next)).applied, false);
  spotify.media.isConnected=false;
  const replacement={...spotify.media,isConnected:true,paused:true};spotify.mediaList.push(replacement);
  assert.equal((await spotify.run(scripts.poll)).exists,true,'Spotify audio replacement must retain its source lease');
  await spotify.run(scripts.toggle);assert.equal(replacement.paused,false,'Spotify commands must follow a replaced audio element in the same document');
  const appleNext = button('Next song'), applePlay = button('Pause'); const apple = fixture({noMedia:true, buttons:[appleNext, applePlay]});
  await apple.run(scripts.attachApple); assert.equal((await apple.run(scripts.poll)).canStop, false); await apple.run(scripts.next); assert.equal(appleNext.clicks,1);
  await apple.run(scripts.toggle); assert.equal(applePlay.clicks,1);
  console.log('PASS: Spotify DOM actions, disabled provider actions and Apple Music control fallback without another player.');

  const unsupported = fixture({noMedia:true}); assert.match((await unsupported.run(scripts.attach)).error, /does not expose/);
  const navigationNext = button('Next'), custom = fixture({buttons:[navigationNext]}); await custom.run(scripts.attach);
  assert.equal((await custom.run(scripts.poll)).canNext, false, 'Unrelated page navigation cannot be advertised as track control.');
  custom.media.isConnected = false; assert.equal((await custom.run(scripts.poll)).exists, false);
  console.log('PASS: unsupported Web Audio source, unrelated page navigation and disconnected source.');
  const musicVideo = fixture({video:true});
  assert.equal((await musicVideo.run(scripts.attachAutomatic)).kind, 'audio', 'Auto music detection must use the music widget for its source video.');
  assert.equal(musicVideo.media.pipRequests || 0, 0, 'Auto music detection cannot open a separate native video PiP.');
  console.log('PASS: configured source video uses music controls without requesting another video presentation.');
})().catch(error => { console.error(error); process.exitCode = 1; });
