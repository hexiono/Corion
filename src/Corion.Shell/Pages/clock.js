(() => {
  'use strict';
  let nextClockId = 0;
  const defaults = Object.freeze({ style: 'digital', faceAsset: '', size: 200, showNumbers: true, showSeconds: true, smoothHands: true,
    faceColor: '#181818', handColor: '#F5F5F5', accentColor: '#A77348', faceOpacity: 1 });
  const number = (value, fallback, minimum, maximum) => typeof value === 'number' && Number.isFinite(value) ? Math.min(maximum, Math.max(minimum, value)) : fallback;
  const color = (value, fallback) => typeof value === 'string' && /^#[a-f0-9]{6}$/i.test(value) ? value : fallback;
  function normalize(value) {
    const input = value && typeof value === 'object' ? value : {};
    return { style: ['digital', 'watch', 'wall'].includes(input.style) ? input.style : defaults.style,
      faceAsset: typeof input.faceAsset === 'string' ? input.faceAsset : '', size: Math.round(number(input.size, defaults.size, 96, 360)),
      showNumbers: typeof input.showNumbers === 'boolean' ? input.showNumbers : defaults.showNumbers,
      showSeconds: typeof input.showSeconds === 'boolean' ? input.showSeconds : defaults.showSeconds,
      smoothHands: typeof input.smoothHands === 'boolean' ? input.smoothHands : defaults.smoothHands,
      faceColor: color(input.faceColor, defaults.faceColor), handColor: color(input.handColor, defaults.handColor),
      accentColor: color(input.accentColor, defaults.accentColor), faceOpacity: number(input.faceOpacity, defaults.faceOpacity, 0, 1) };
  }
  function create({ host, digital, visible = () => true, reducedMotion = () => false }) {
    if (!host || !digital) throw new TypeError('A clock host and its digital time element are required.');
    const id = ++nextClockId, lifetime = new AbortController();
    const originalDigitalHidden = digital.hidden;
    host.classList.add('corion-clock-host'); digital.classList.add('corion-clock-digital');
    const shell = document.createElement('div'); shell.className = 'corion-clock-shell'; shell.hidden = true;
    shell.setAttribute('role', 'img');
    const face = document.createElement('div'); face.className = 'corion-clock-face';
    const image = document.createElement('img'); image.className = 'corion-clock-media'; image.alt = ''; image.hidden = true;
    image.setAttribute('aria-hidden', 'true');
    const video = document.createElement('video'); video.className = 'corion-clock-media'; video.hidden = true;
    video.setAttribute('aria-hidden', 'true'); video.muted = true; video.playsInline = true;
    face.append(image, video); shell.appendChild(face);
    const svgNamespace = 'http://www.w3.org/2000/svg';
    function element(name, attributes) {
      const node = document.createElementNS(svgNamespace, name);
      for (const [key, value] of Object.entries(attributes)) node.setAttribute(key, String(value));
      return node;
    }
    const dial = element('svg', { class: 'corion-clock-dial', viewBox: '0 0 200 200', 'aria-hidden': 'true' });
    for (let index = 0; index < 60; index++) {
      dial.appendChild(element('line', { class: 'corion-clock-tick' + (index % 5 === 0 ? ' corion-clock-tick-major' : ''),
        x1: 100, y1: 9, x2: 100, y2: index % 5 === 0 ? 20 : 14, transform: 'rotate(' + index * 6 + ' 100 100)' }));
    }
    const numbers = element('g', { class: 'corion-clock-numbers' });
    for (let hour = 1; hour <= 12; hour++) {
      const radians = (hour * 30 - 90) * Math.PI / 180;
      const label = element('text', { class: 'corion-clock-number', x: 100 + 72 * Math.cos(radians), y: 100 + 72 * Math.sin(radians),
        'text-anchor': 'middle', 'dominant-baseline': 'central' });
      label.textContent = String(hour); numbers.appendChild(label);
    }
    dial.appendChild(numbers);
    const hourHand = element('line', { class: 'corion-clock-hand corion-clock-hand-hour', x1: 100, y1: 106, x2: 100, y2: 53 });
    const minuteHand = element('line', { class: 'corion-clock-hand corion-clock-hand-minute', x1: 100, y1: 110, x2: 100, y2: 31 });
    const secondHand = element('line', { class: 'corion-clock-hand corion-clock-hand-second', x1: 100, y1: 117, x2: 100, y2: 23 });
    dial.append(hourHand, minuteHand, secondHand, element('circle', { class: 'corion-clock-pin', cx: 100, cy: 100, r: 4 }));
    shell.appendChild(dial); digital.before(shell);
    let options = normalize(), disposed = false, enabled = true, timer = 0, animation = 0;
    let angles = { hour: 0, minute: 0, second: 0 }, faceKind = 'none', faceReady = false;
    const active = () => !disposed && enabled && !document.hidden && !host.hidden && visible();
    const smooth = () => options.smoothHands && options.showSeconds && !reducedMotion();
    const media = window.CorionAmbientBackground?.create({ image, video, frameId: 'corion-clock-face-' + id,
      visible: () => active() && options.style !== 'digital' && options.faceOpacity > 0,
      reducedMotion, onReady: () => { faceReady = true; }, onFailure: () => { faceReady = false; } });
    function cancelTick() {
      if (timer) clearTimeout(timer); if (animation) cancelAnimationFrame(animation);
      timer = 0; animation = 0;
    }
    function render() {
      const now = new Date(), seconds = now.getSeconds() + (smooth() ? now.getMilliseconds() / 1000 : 0);
      angles = { hour: now.getHours() % 12 * 30 + now.getMinutes() / 2 + seconds / 120,
        minute: now.getMinutes() * 6 + seconds / 10, second: seconds * 6 };
      hourHand.setAttribute('transform', 'rotate(' + angles.hour + ' 100 100)');
      minuteHand.setAttribute('transform', 'rotate(' + angles.minute + ' 100 100)');
      secondHand.setAttribute('transform', 'rotate(' + angles.second + ' 100 100)');
      const time = [now.getHours(), now.getMinutes(), ...(options.showSeconds ? [now.getSeconds()] : [])].map(value => String(value).padStart(2, '0')).join(':');
      shell.setAttribute('aria-label', (options.style === 'watch' ? 'Watch' : 'Wall clock') + ', ' + time);
    }
    function tick() {
      timer = 0; animation = 0;
      if (!active() || options.style === 'digital') return;
      render();
      if (smooth()) animation = requestAnimationFrame(tick);
      else {
        const now = new Date(), period = options.showSeconds ? 1000 : 60000;
        const elapsed = options.showSeconds ? now.getMilliseconds() : now.getSeconds() * 1000 + now.getMilliseconds();
        timer = setTimeout(tick, Math.max(20, period - elapsed + 10));
      }
    }
    function refreshActivity() {
      if (disposed) return;
      cancelTick(); media?.sync();
      if (active() && options.style !== 'digital') tick();
    }
    function resolveFace(faceUrl) {
      const candidate = typeof faceUrl === 'string' ? faceUrl : faceUrl && typeof faceUrl.url === 'string' ? faceUrl.url : '';
      if (!candidate) return { url: '', kind: 'none', gifUrl: '' };
      let parsed;
      try { parsed = new URL(candidate); } catch (_) { return { url: '', kind: 'none', gifUrl: '' }; }
      const local = parsed.protocol === 'file:' && (!parsed.hostname || parsed.hostname === 'localhost');
      const directGif = /^corion-bg:\/\/gif\/[a-f0-9]{64}\.gif$/.test(candidate);
      if (!local && !directGif) return { url: '', kind: 'none', gifUrl: '' };
      const asset = options.faceAsset.toLowerCase(), gifAsset = /^[a-f0-9]{64}\.gif$/.test(asset);
      const suppliedGif = faceUrl && typeof faceUrl === 'object' && typeof faceUrl.gifUrl === 'string' ? faceUrl.gifUrl : '';
      const gifUrl = directGif ? candidate : /^corion-bg:\/\/gif\/[a-f0-9]{64}\.gif$/.test(suppliedGif) ? suppliedGif : gifAsset ? 'corion-bg://gif/' + asset : '';
      const gif = /\.gif$/i.test(parsed.pathname) || gifAsset;
      if (gif && !gifUrl) return { url: '', kind: 'none', gifUrl: '' };
      return { url: candidate, kind: gif ? 'gif' : 'image', gifUrl };
    }
    function apply(value, faceUrl = '') {
      if (disposed) return;
      options = normalize(value); cancelTick();
      const analog = options.style !== 'digital';
      shell.hidden = !analog; shell.dataset.style = options.style;
      host.classList.toggle('corion-clock-analog', analog); digital.hidden = analog || originalDigitalHidden;
      shell.style.setProperty('--clock-diameter', options.size + 'px');
      shell.style.setProperty('--clock-face-color', options.faceColor);
      shell.style.setProperty('--clock-hand-color', options.handColor);
      shell.style.setProperty('--clock-accent-color', options.accentColor);
      shell.style.setProperty('--clock-face-opacity', String(options.faceOpacity));
      numbers.style.display = options.showNumbers ? '' : 'none';
      secondHand.style.display = options.showSeconds ? '' : 'none';
      const source = analog ? resolveFace(faceUrl) : { url: '', kind: 'none', gifUrl: '' };
      faceKind = source.kind;
      media?.apply(source.url, source.kind, source.gifUrl);
      faceReady = source.kind !== 'none' && Boolean(media?.state.ready);
      if (analog) render(); refreshActivity();
    }
    function setActive(value) { enabled = typeof value === 'boolean' ? value : true; refreshActivity(); }
    function state() { return { style: options.style, size: options.size, active: active(), scheduled: Boolean(timer || animation),
      smooth: smooth() && options.style !== 'digital', angles: { ...angles }, faceKind, faceReady, faceState: media?.state || { ready: false, scheduled: false, paused: true }, disposed }; }
    function dispose() {
      if (disposed) return;
      cancelTick(); disposed = true; lifetime.abort(); media?.dispose(); shell.remove();
      host.classList.remove('corion-clock-host', 'corion-clock-analog'); digital.classList.remove('corion-clock-digital'); digital.hidden = originalDigitalHidden;
    }
    document.addEventListener('visibilitychange', refreshActivity, { signal: lifetime.signal });
    return Object.freeze({ apply, setActive, refreshActivity, dispose, state });
  }
  window.CorionClock = Object.freeze({ create });
})();
