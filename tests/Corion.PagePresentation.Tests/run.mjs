import assert from 'node:assert/strict';
import { readFileSync } from 'node:fs';
import vm from 'node:vm';

const pages = ['start', 'settings'];
const checks = [];
const test = (name, run) => checks.push({ name, run });
const flush = async () => { for (let i = 0; i < 8; i++) await Promise.resolve(); };

function deferred() {
  let resolve;
  let reject;
  const promise = new Promise((yes, no) => { resolve = yes; reject = no; });
  return { promise, resolve, reject };
}

class Element {
  constructor(tagName = 'div', attributes = {}) {
    this.tagName = tagName.toUpperCase();
    this.attributes = attributes;
    this.dataset = {};
    this.hidden = 'hidden' in attributes;
    this.disabled = 'disabled' in attributes;
    this.value = attributes.value || '';
    this.children = [];
    this.events = new Map();
    const classes = new Set((attributes.class || '').split(/\s+/).filter(Boolean));
    this.classList = { add: (...names) => names.forEach(name => classes.add(name)), remove: (...names) => names.forEach(name => classes.delete(name)),
      contains: name => classes.has(name), toggle: (name, force) => { const enabled = force ?? !classes.has(name); if (enabled) classes.add(name); else classes.delete(name); return enabled; } };
    this.style = { setProperty(name, value) { this[name] = value; }, removeProperty(name) { delete this[name]; } };
    for (const [name, value] of Object.entries(attributes)) {
      if (name.startsWith('data-')) this.dataset[name.slice(5)] = value;
    }
  }
  cloneNode() { return new Element(this.tagName, {...this.attributes}); }
  setAttribute(name, value) { this.attributes[name] = String(value); }
  getAttribute(name) { return this.attributes[name] ?? null; }
  toggleAttribute(name, force) { const exists = name in this.attributes; const set = force === undefined ? !exists : force; if(set)this.attributes[name]=''; else delete this.attributes[name]; return set; }
  hasAttribute(name) { return name in this.attributes; }
  removeAttribute(name) { delete this.attributes[name]; }
  contains(node) { return node === this || this.children.some(child => child.contains?.(node)); }
  querySelector() { return null; }
  querySelectorAll() { return []; }
  append(...elements) { this.children.push(...elements); }
  appendChild(element) { this.append(element); return element; }
  insertBefore(element, reference) {
    this.children = this.children.filter(child => child !== element);
    const index = this.children.indexOf(reference); this.children.splice(index < 0 ? this.children.length : index, 0, element); return element;
  }
  after(element) { /* Detached readiness fixture has no rendering parent. */ }
  pause() { this.paused = true; }
  load() {}
  remove() {}
  before(element) { /* Background surface insertion does not affect presentation readiness. */ }
  replaceChildren(...elements) { this.children = elements; }
  focus() {}
  addEventListener(name, callback, options) {
    const handlers = this.events.get(name) || [];
    handlers.push({ callback, once: Boolean(options?.once) });
    this.events.set(name, handlers);
  }
  dispatch(name) {
    const handlers = this.events.get(name) || [];
    this.events.set(name, handlers.filter(handler => !handler.once));
    handlers.forEach(handler => handler.callback({ type: name, target: this }));
  }
}

function load(page, { bridge = true, reducedMotion = false, throwBridge = false } = {}) {
  const html = readFileSync(new URL(`../../src/Corion.Shell/Pages/${page}.html`, import.meta.url), 'utf8');
  const elements = new Map();
  for (const match of html.matchAll(/<([a-z][a-z0-9-]*)\b([^>]*)>/gi)) {
    const attributes = {};
    for (const attribute of match[2].matchAll(/([a-z][a-z0-9-]*)(?:\s*=\s*(?:"([^"]*)"|'([^']*)'))?/gi)) {
      attributes[attribute[1]] = attribute[2] ?? attribute[3] ?? '';
    }
    if (attributes.id) elements.set(attributes.id, new Element(match[1], attributes));
  }
  // Read the actual simple text nodes used by count/label spans, so initial
  // markup is checked before any native dashboard update can replace it.
  for (const match of html.matchAll(/<([a-z][a-z0-9-]*)\b[^>]*id="([^"]+)"[^>]*>([^<]*)<\/\1\s*>/gi)) {
    const element = elements.get(match[2]);
    if (element) element.textContent = match[3];
  }
  const root = new Element('html');
  const document = {
    documentElement: root,
    hidden: false,
    getElementById: id => elements.get(id) ?? null,
    querySelector: selector => {
      if (selector === '.clock') return elements.get('home-clock');
      if (selector === '.brand-search') return new Element('main');
      assert.equal(selector, '.credit a:last-child', 'Unexpected selector requires a DOM fixture');
      return new Element('a');
    },
    querySelectorAll: selector => {
      if (selector === '.wallpaper, #mod-background-image, #mod-background-video') return [...elements.values()].filter(element => (element.attributes.class || '').split(' ').includes('wallpaper'));
      if (['.study-tool','.study-tool[data-tool]','.extension-action','.history-action','.login-action','.favourite-action','.extension-action, .study-tool', '.extension-action, .study-tool, .everyday-tool'].includes(selector)) return [];
      if (selector === '.setting') return []; // These non-ID search rows are outside the presentation fixture.
      if (selector === '[data-key]') return [...elements.values()].filter(element => element.dataset.key);
      if (selector === '[role="tab"]') return [...elements.values()].filter(element => element.getAttribute('role') === 'tab');
      throw new Error(`Unexpected selector requires a DOM fixture: ${selector}`);
    },
    createElement: tag => new Element(tag),
    createTextNode: text => ({textContent:text}),
    createElementNS: (_, tag) => new Element(tag),
    addEventListener() {},
  };
  const fonts = deferred();
  document.fonts = { ready: fonts.promise };
  const images = [];
  class Image {
    constructor() { this.decoded = deferred(); }
    set src(source) { this.source = source; images.push(this); }
    decode() { return this.decoded.promise; }
    load() { this.onload(); }
    fail() { this.onerror(); }
  }
  let now = 0;
  let nextTimer = 0;
  const timers = new Map();
  let frames = [];
  const posts = [];
  let nextToken = 0;
  const crypto = { randomUUID: () => `${page}-document-${++nextToken}` };
  const window = {
    crypto,
    location: { hash: '', assign() {} },
    matchMedia: () => ({ matches: reducedMotion, addEventListener() {} }),
    requestAnimationFrame: callback => { frames.push(callback); },
    setTimeout: (callback, delay) => {
      const id = ++nextTimer;
      timers.set(id, { callback, at: now + delay });
      return id;
    },
    clearTimeout: id => timers.delete(id),
    addEventListener() {},
  };
  if (bridge) window.CefSharp = { PostMessage: payload => {
    if (throwBridge) throw new Error('Bridge unavailable');
    posts.push(payload);
  } };
  const context = vm.createContext({ window, document, crypto, Image, URL, console, AbortController,
    performance:{now:()=>now},setTimeout:window.setTimeout,clearTimeout:window.clearTimeout,
    getComputedStyle:()=>({objectPosition:"50% 50%"}),
    localStorage: { getItem: () => null, setItem() {} } });
  if (page === 'start') {
    new vm.Script(readFileSync(new URL('../../src/Corion.Shell/Pages/ambient-background.js', import.meta.url), 'utf8'),
      { filename: 'ambient-background.js' }).runInContext(context);
  }
  const scripts = [...html.matchAll(/<script\b[^>]*>([\s\S]*?)<\/script\s*>/gi)];
  assert.ok(scripts.length, 'Page must contain an executable script');
  for (const [index, match] of scripts.entries()) {
    new vm.Script(match[1], { filename: `${page}.html:inline-${index}` }).runInContext(context);
  }
  return {
    api: window.corionPresentation,
    dashboard: window.corionDashboard,
    element: id => elements.get(id) ?? null,
    html,
    veil: elements.get('presentation-veil'),
    root, fonts, images, timers,
    readyPosts: () => posts.filter(post => post.type === 'corion.presentation.ready'),
    frame() {
      const callbacks = frames;
      frames = [];
      callbacks.forEach(callback => callback(now));
    },
    get queuedFrames() { return frames.length; },
    advance(milliseconds) {
      const target = now + milliseconds;
      while (true) {
        const due = [...timers].filter(([, timer]) => timer.at <= target).sort((a, b) => a[1].at - b[1].at)[0];
        if (!due) break;
        const [id, timer] = due;
        timers.delete(id);
        now = timer.at;
        timer.callback();
      }
      now = target;
    },
  };
}

async function ready(harness) {
  harness.fonts.resolve();
  harness.images.forEach(image => { image.load(); image.decoded.resolve(); });
  await flush();
  assert.equal(harness.api.ready, true);
}

for (const page of pages) {
  test(`${page}: readiness waits for every image and fonts without requesting a frame`, async () => {
    const h = load(page);
    assert.equal(h.api.ready, false);
    assert.equal(h.images.length, page === 'start' ? 2 : 1);
    assert.equal(h.api.reveal(h.api.documentId, true), false, 'Premature reveal rejected');
    h.images.forEach(image => { image.load(); image.decoded.resolve(); });
    await flush();
    assert.equal(h.api.ready, false, 'Fonts still pending');
    assert.equal(h.readyPosts().length, 0);
    h.fonts.resolve();
    await flush();
    assert.equal(h.api.ready, true);
    assert.equal(h.readyPosts().length, 1);
    assert.equal(h.readyPosts()[0].documentId, h.api.documentId);
    assert.equal(h.queuedFrames, 0, 'Hidden renderer frames cannot block readiness');
    assert.equal(h.veil.hidden, page === 'start', 'Start asset readiness removes its cover; Settings waits for native reveal');
  });

  test(`${page}: image decode remains part of readiness after load`, async () => {
    const h = load(page);
    h.fonts.resolve();
    h.images.forEach(image => image.load());
    h.images.slice(1).forEach(image => image.decoded.resolve());
    await flush();
    assert.equal(h.api.ready, false, 'First image decode still pending');
    h.images[0].decoded.resolve();
    await flush();
    assert.equal(h.api.ready, true);
    assert.equal(h.readyPosts().length, 1);
  });

  test(`${page}: reveal rejects another document and fades after exactly two frames`, async () => {
    const h = load(page);
    await ready(h);
    assert.equal(h.api.reveal('different-document', true), false);
    assert.equal(h.root.classList.contains('presentation-revealed'), page === 'start');
    assert.equal(h.queuedFrames, 0);
    assert.equal(h.api.reveal(h.api.documentId, true), true);
    assert.equal(h.root.classList.contains('presentation-revealed'), true);
    if (page === 'start') { assert.equal(h.veil.hidden,true); assert.equal(h.queuedFrames,0); assert.equal(h.api.reveal(h.api.documentId,true),true); return; }
    assert.equal(h.veil.hidden, false);
    assert.notEqual(h.veil.style.opacity, '0');
    h.frame();
    assert.notEqual(h.veil.style.opacity, '0', 'First frame does not start fade');
    h.frame();
    assert.equal(h.veil.style.opacity, '0', 'Second frame starts fade');
    assert.equal(h.veil.hidden, false, 'Veil remains through the transition');
    assert.equal(h.api.reveal(h.api.documentId, true), true, 'Repeat reveal is idempotent');
    assert.equal(h.queuedFrames, 0);
    h.veil.dispatch('transitionend');
    assert.equal(h.veil.hidden, true, 'Transition completion hides veil');
    assert.equal(h.api.reveal('different-document', true), false, 'ID guard remains after reveal');
  });

  test(`${page}: fade completion has a timer fallback`, async () => {
    const h = load(page);
    await ready(h);
    h.api.reveal(h.api.documentId, true);
    if(page === 'start') { assert.equal(h.veil.hidden,true); assert.equal(h.queuedFrames,0); return; }
    h.frame();
    h.frame();
    h.advance(179);
    assert.equal(h.veil.hidden, false);
    h.advance(1);
    assert.equal(h.veil.hidden, true, '180ms failsafe hides veil when transitionend is absent');
  });

  for (const mode of ['reduced motion', 'animation disabled']) {
    test(`${page}: ${mode} hides the veil immediately`, async () => {
      const h = load(page, { reducedMotion: mode === 'reduced motion' });
      await ready(h);
      assert.equal(h.api.reveal(h.api.documentId, mode !== 'animation disabled'), true);
      assert.equal(h.veil.hidden, true);
      assert.equal(h.queuedFrames, 0);
    });
  }

  test(`${page}: standalone preview reveals after readiness`, async () => {
    const h = load(page, { bridge: false });
    await ready(h);
    assert.equal(h.readyPosts().length, 0);
    assert.equal(h.queuedFrames, 1);
    h.frame();
    h.frame();
    if(page !== 'start') assert.equal(h.veil.style.opacity, '0');
    h.veil.dispatch('transitionend');
    assert.equal(h.veil.hidden, true);
  });

  test(`${page}: failed assets and fonts do not leave a permanent veil`, async () => {
    const h = load(page);
    h.fonts.reject(new Error('Font load failed'));
    h.images.forEach(image => image.fail());
    await flush();
    assert.equal(h.api.ready, true);
    assert.equal(h.readyPosts().length, 1);
    assert.equal(h.api.reveal(h.api.documentId, false), true);
    assert.equal(h.veil.hidden, true);
  });

  test(`${page}: stalled assets and fonts become ready at the timeout`, async () => {
    const h = load(page);
    h.advance(page === 'start' ? 1799 : 4999);
    await flush();
    assert.equal(h.api.ready, false);
    h.advance(1);
    await flush();
    assert.equal(h.api.ready, true);
    assert.equal(h.readyPosts().length, 1);
  });

  test(`${page}: host can poll readiness when the message bridge throws`, async () => {
    const h = load(page, { throwBridge: true });
    await ready(h);
    assert.equal(h.readyPosts().length, 0);
    assert.equal(h.api.reveal(h.api.documentId, false), true);
    assert.equal(h.veil.hidden, true);
  });
}

// The warm start page shows one Shield chip: "Shield: Hunting · N blocked".
// It never shows a bare dash; an unknown count reads "count unavailable".
const summary = h => h.element('blocked-summary').textContent;

test('start: unknown blocker count stays pending before verified native measurements', () => {
  const h = load('start');
  assert.equal(summary(h), 'count unavailable');
  assert.equal(h.element('shield-stats').dataset.measurement, 'pending');
  assert.match(h.element('shield-stats').title, /not available yet/i);
  h.dashboard.updateStats();
  assert.equal(summary(h), 'count unavailable');
  assert.equal(h.element('shield-stats').dataset.measurement, 'pending');
});

test('start: a verified zero count is measured rather than unavailable', () => {
  const h = load('start');
  h.dashboard.updateStats({ trackersBlocked: 0 });
  assert.equal(summary(h), '0 blocked');
  assert.equal(h.element('shield-stats').dataset.measurement, 'measured');
  assert.match(h.element('shield-stats').title, /requests Corion Shield canceled during this browser session/i);
  assert.match(h.element('shield-stats').title, /repeated requests count separately/i);
});

test('start: invalid counts cannot turn pending data into a measured zero', () => {
  const h = load('start');
  for (const count of [null, undefined, '0', true, -1, 0.5, NaN, Infinity, Number.MAX_SAFE_INTEGER + 1]) {
    h.dashboard.updateStats({ trackersBlocked: count });
    assert.equal(summary(h), 'count unavailable');
    assert.equal(h.element('shield-stats').dataset.measurement, 'pending');
  }
});

test('start: malformed stats updates retain the last verified request count', () => {
  const h = load('start');
  h.dashboard.updateStats({ trackersBlocked: 12 });
  assert.equal(summary(h), '12 blocked');
  const arrayUpdate = Object.assign([], { trackersBlocked: 99, protectionEnabled: false });
  for (const update of [null, false, 'invalid', arrayUpdate, { trackersBlocked: -1 }, { trackersBlocked: 1.5 }, { trackersBlocked: '99' }]) {
    h.dashboard.updateStats(update);
    assert.equal(summary(h), '12 blocked');
    assert.equal(h.element('shield-stats').dataset.measurement, 'measured');
    assert.equal(h.element('shield-stats').dataset.protection, 'on');
  }
  h.dashboard.updateStats({ trackersBlocked: 0 });
  assert.equal(summary(h), '0 blocked', 'A measured reset to zero is valid');
});

test('start: Shield state and accessible labels update independently of count availability', () => {
  const h = load('start');
  h.dashboard.updateStats({ protectionEnabled: false });
  assert.equal(h.element('shield-stats').dataset.protection, 'off');
  assert.equal(h.element('protection-label').textContent, 'Corion Shield is off.');
  assert.equal(h.element('shield-mode').textContent, 'Shield: Relaxing');
  assert.equal(summary(h), 'blocking is off');
  h.dashboard.updateStats({ trackersBlocked: 3, protectionEnabled: true, protectionLabel: ' Hunting for this session. ' });
  assert.equal(h.element('shield-stats').dataset.protection, 'on');
  assert.equal(h.element('protection-label').textContent, 'Hunting for this session.');
  assert.equal(h.element('shield-mode').textContent, 'Shield: Hunting');
  assert.equal(summary(h), '3 blocked');
  h.dashboard.updateStats({ protectionEnabled: 'off', protectionLabel: '  ', trackersBlocked: '0' });
  assert.equal(h.element('shield-stats').dataset.protection, 'on');
  assert.equal(h.element('protection-label').textContent, 'Hunting for this session.');
  h.dashboard.updateStats({ protectionLabel: 'x'.repeat(200) });
  assert.equal(h.element('protection-label').textContent.length, 160);
});

test('start: dashboard displays request counts without fabricated savings', () => {
  const h = load('start');
  assert.ok(/id="blocked-summary"/.test(h.html), 'Count markup must have the blocked summary');
  assert.ok(!/trackers blocked|id="data-saved"|id="time-saved"|stat-separator|dataSavedBytes|timeSavedMs|MB saved|\d+(?:\.\d+)?s saved/.test(h.html),
    'Dashboard must omit savings markup and processing until those metrics are measured');
  h.dashboard.updateStats({ trackersBlocked: 7, dataSavedBytes: 10000000, timeSavedMs: 10000 });
  assert.equal(summary(h), '7 blocked');
  assert.equal(h.element('data-saved'), null);
  assert.equal(h.element('time-saved'), null);
});

let failures = 0;
for (const { name, run } of checks) {
  try { await run(); console.log(`PASS: ${name}`); }
  catch (error) { failures++; console.error(`FAIL: ${name}\n${error.stack}`); }
}
console.log(`${checks.length - failures}/${checks.length} page presentation checks passed.`);
process.exitCode = failures ? 1 : 0;
