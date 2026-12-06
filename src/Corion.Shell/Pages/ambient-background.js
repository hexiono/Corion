(() => {
  'use strict';
  const maximumGifBytes = 25 * 1024 * 1024;
  function create({ image, video, visible, reducedMotion, onReady, onFailure, frameId = 'mod-background-frame' }) {
    const canvas = document.createElement('canvas');
    canvas.id = frameId; canvas.className = image.className;
    canvas.setAttribute('aria-hidden', 'true'); canvas.hidden = true;
    image.before(canvas);
    const spareVideo = video.cloneNode(false);
    spareVideo.removeAttribute('id'); spareVideo.removeAttribute('src'); spareVideo.hidden = true;
    spareVideo.setAttribute('aria-hidden', 'true'); video.after(spareVideo);
    const videos = [video, spareVideo], lifetime = new AbortController();
    let source = { url: '', kind: 'none', gifUrl: '' }, generation = 0, ready = false, disposed = false;
    let abort = null, decoder = null, timer = 0, dueAt = 0, remaining = 100, frameIndex = 0, pending = null, playEpoch = 0;
    let firstFrame = null, nextFrame = null, frameCount = 0;
    let activeVideo = video, boundaryTimer = 0, videoCallback = 0, videoCallbackOwner = null, loopCount = 0;
    const playing = () => !disposed && !document.hidden && visible() && !reducedMotion();
    const current = stamp => !disposed && stamp === generation;
    const position = element => { canvas.style.objectPosition = getComputedStyle(element).objectPosition; };
    const duration = frame => Math.max(20, Math.min(60000, (frame.duration || 100000) / 1000));
    function closeNextFrame() {
      if (nextFrame && nextFrame.frame !== firstFrame) nextFrame.frame.close();
      nextFrame = null;
    }
    function stopTimer() {
      if (timer) { remaining = Math.max(0, dueAt - performance.now()); clearTimeout(timer); }
      timer = 0; dueAt = 0;
      if (boundaryTimer) clearTimeout(boundaryTimer);
      boundaryTimer = 0;
      if (videoCallback && videoCallbackOwner) videoCallbackOwner.cancelVideoFrameCallback(videoCallback);
      videoCallback = 0; videoCallbackOwner = null;
    }
    function holdVideo() {
      if (!ready || activeVideo.readyState < 2 || !activeVideo.videoWidth || !activeVideo.videoHeight) return;
      const scale = Math.min(1, 3840 / activeVideo.videoWidth, 2160 / activeVideo.videoHeight);
      const width = Math.max(1, Math.round(activeVideo.videoWidth * scale)), height = Math.max(1, Math.round(activeVideo.videoHeight * scale));
      if (canvas.width !== width || canvas.height !== height) { canvas.width = width; canvas.height = height; }
      canvas.getContext('2d').drawImage(activeVideo, 0, 0, width, height);
      position(activeVideo); canvas.hidden = false;
      for (const element of videos) element.hidden = true;
    }
    function pause() {
      stopTimer(); playEpoch++;
      if (source.kind === 'video') {
        for (const element of videos) element.pause();
        // The decoder and currentTime stay attached to the held surface. Resuming never seeks to zero.
        holdVideo();
      }
      if (pending && ready && decoder) { try { decoder.reset(); } catch (_) {} }
    }
    function fail(stamp) {
      if (!current(stamp)) return;
      pause(); ready = false; image.hidden = canvas.hidden = true;
      for (const element of videos) element.hidden = true;
      closeNextFrame(); firstFrame?.close(); firstFrame = null;
      decoder?.close(); decoder = null; onFailure?.();
    }
    function paint(frame) {
      if (canvas.width !== frame.displayWidth || canvas.height !== frame.displayHeight) {
        canvas.width = frame.displayWidth; canvas.height = frame.displayHeight;
      }
      canvas.getContext('2d').drawImage(frame, 0, 0);
      position(image); canvas.hidden = false; image.hidden = true;
      for (const element of videos) element.hidden = true;
      remaining = duration(frame);
    }
    function schedule() {
      if (timer || !decoder || !ready || !playing() || source.kind !== 'gif' || frameCount < 2) return;
      dueAt = performance.now() + remaining;
      timer = setTimeout(() => { timer = 0; dueAt = 0; remaining = 0; advance(); }, remaining);
    }
    function advance() {
      if (!playing() || !ready || source.kind !== 'gif') return;
      if (!nextFrame) { prepareNext(); return; }
      const item = nextFrame; nextFrame = null;
      try { paint(item.frame); frameIndex = item.index; }
      finally { if (item.frame !== firstFrame) item.frame.close(); }
      // Decode inside the current frame's display interval, not after its deadline.
      schedule(); prepareNext();
    }
    async function prepareNext() {
      if (!decoder || pending || nextFrame || !playing() || !ready || frameCount < 2) return;
      const index = (frameIndex + 1) % frameCount;
      if (index === 0) {
        nextFrame = { frame: firstFrame, index };
        if (remaining === 0 && !timer) advance();
        return;
      }
      const stamp = generation, epoch = playEpoch, ownDecoder = decoder;
      const request = {}; pending = request;
      try {
        const { image: frame } = await ownDecoder.decode({ frameIndex: index, completeFramesOnly: true });
        if (current(stamp) && epoch === playEpoch && playing() && decoder === ownDecoder) nextFrame = { frame, index };
        else frame.close();
      } catch (error) {
        if (current(stamp) && epoch === playEpoch && error.name !== 'AbortError') fail(stamp);
      } finally {
        if (pending === request) pending = null;
        if (current(stamp) && ready && playing() && source.kind === 'gif') {
          if (remaining === 0 && !timer && nextFrame) advance();
          else if (!nextFrame && epoch !== playEpoch) prepareNext();
        }
      }
    }
    async function loadGif(stamp) {
      try {
        if (typeof ImageDecoder !== 'function' || !/^corion-bg:\/\/gif\/[a-f0-9]{64}\.gif$/.test(source.gifUrl)) throw new Error('GIF decoding is unavailable.');
        const response = await fetch(source.gifUrl, { signal: abort.signal, credentials: 'omit', cache: 'no-store' });
        if (!response.ok || Number(response.headers.get('content-length')) > maximumGifBytes) throw new Error('GIF exceeds its limit.');
        const chunks = []; let size = 0;
        const reader = response.body.getReader();
        try {
          while (true) {
            const part = await reader.read(); if (part.done) break;
            size += part.value.byteLength; if (size > maximumGifBytes) { await reader.cancel(); throw new Error('GIF exceeds its limit.'); }
            chunks.push(part.value);
          }
        } finally { reader.releaseLock(); }
        if (!current(stamp)) return;
        const bytes = new Uint8Array(size); let offset = 0;
        for (const chunk of chunks) { bytes.set(chunk, offset); offset += chunk.byteLength; }
        const width = bytes[6] | bytes[7] << 8, height = bytes[8] | bytes[9] << 8;
        if (size < 13 || width < 1 || height < 1 || width > 8192 || height > 8192 || width * height > 33554432) throw new Error('GIF dimensions exceed their limit.');
        const scale = Math.min(1, 3840 / width, 2160 / height);
        const ownDecoder = new ImageDecoder({ data: bytes, type: 'image/gif', preferAnimation: true,
          desiredWidth: Math.max(1, Math.round(width * scale)), desiredHeight: Math.max(1, Math.round(height * scale)) });
        decoder = ownDecoder; await ownDecoder.tracks.ready;
        if (!current(stamp)) { ownDecoder.close(); return; }
        if (!ownDecoder.tracks.selectedTrack || ownDecoder.tracks.selectedTrack.frameCount > 10000) throw new Error('GIF frame count exceeds its limit.');
        frameCount = ownDecoder.tracks.selectedTrack.frameCount;
        const { image: frame } = await ownDecoder.decode({ frameIndex: 0, completeFramesOnly: true });
        if (!current(stamp)) { frame.close(); return; }
        // Only the first frame and the upcoming frame are retained, regardless of GIF length.
        firstFrame = frame; paint(frame); frameIndex = 0; ready = true; onReady?.('gif'); sync();
      } catch (error) { if (current(stamp) && error.name !== 'AbortError') { console.warn('Corion GIF could not render: ' + error.message); fail(stamp); } }
    }
    function armBoundary() {
      if (boundaryTimer) clearTimeout(boundaryTimer);
      boundaryTimer = 0;
      if (!playing() || !ready || source.kind !== 'video' || activeVideo.paused) return;
      const timeLeft = activeVideo.duration - activeVideo.currentTime;
      if (!Number.isFinite(timeLeft) || timeLeft <= 0) return;
      const stamp = generation, epoch = playEpoch, element = activeVideo;
      boundaryTimer = setTimeout(() => {
        boundaryTimer = 0;
        if (!current(stamp) || epoch !== playEpoch || !playing() || element !== activeVideo) return;
        if (element.duration - element.currentTime <= .003 || element.ended) swapVideo();
        else armBoundary();
      }, Math.max(1, Math.ceil(timeLeft * 1000)));
    }
    function watchVideo() {
      if (!playing() || !ready || source.kind !== 'video' || videoCallback) return;
      armBoundary();
      if (typeof activeVideo.requestVideoFrameCallback !== 'function') return;
      const stamp = generation, epoch = playEpoch, element = activeVideo;
      videoCallbackOwner = element;
      videoCallback = element.requestVideoFrameCallback(() => {
        videoCallback = 0; videoCallbackOwner = null;
        if (!current(stamp) || epoch !== playEpoch || !playing() || element !== activeVideo) return;
        // loadeddata and a primed decoder guarantee that a visible surface already contains pixels.
        element.hidden = false; canvas.hidden = true;
        watchVideo();
      });
    }
    function swapVideo() {
      if (!ready || !playing() || source.kind !== 'video') return;
      const previous = activeVideo, next = videos.find(element => element !== previous);
      if (next.readyState < 2 || next.seeking) {
        // Keep the terminal pixels while the standby surface finishes its local seek; never clear or replay the active decoder.
        holdVideo(); return;
      }
      stopTimer(); previous.pause();
      next.style.objectPosition = getComputedStyle(previous).objectPosition;
      activeVideo = next; loopCount++;
      next.hidden = false; previous.hidden = canvas.hidden = true;
      const stamp = generation, epoch = playEpoch;
      next.play().then(() => {
        if (current(stamp) && (epoch !== playEpoch || !playing())) pause();
        else if (current(stamp)) watchVideo();
      }).catch(() => { if (current(stamp)) holdVideo(); });
      // Rewind only the now-hidden spare, giving it a whole cycle to decode its first frame.
      previous.currentTime = 0;
      watchVideo();
    }
    function sync() {
      if (disposed || source.kind === 'none') return;
      if (source.kind === 'image') return;
      if (!playing()) { pause(); return; }
      if (source.kind === 'gif') { position(image); schedule(); prepareNext(); return; }
      if (!ready) return;
      if (activeVideo.ended) { swapVideo(); return; }
      activeVideo.hidden = false; canvas.hidden = true;
      const stamp = generation, epoch = playEpoch;
      activeVideo.play().then(() => {
        if (current(stamp) && (epoch !== playEpoch || !playing())) pause();
        else if (current(stamp)) watchVideo();
      }).catch(() => {});
      watchVideo();
    }
    function apply(url, kind, gifUrl = '') {
      if (disposed) return;
      if (source.url === url && source.kind === kind && source.gifUrl === gifUrl) { sync(); return; }
      generation++; pause(); abort?.abort(); decoder?.close(); decoder = null; pending = null;
      closeNextFrame(); firstFrame?.close(); firstFrame = null; frameCount = 0;
      abort = new AbortController(); source = { url, kind, gifUrl }; ready = false; frameIndex = 0; remaining = 100; loopCount = 0; activeVideo = video;
      for (const element of videos) { element.pause(); element.removeAttribute('src'); element.load(); element.hidden = true; }
      image.removeAttribute('src'); image.hidden = canvas.hidden = true; canvas.width = canvas.height = 1;
      const stamp = generation, events = { signal: abort.signal };
      if (kind === 'gif') { loadGif(stamp); return; }
      if (kind === 'image') {
        image.addEventListener('load', () => { if (current(stamp) && image.currentSrc === url) { ready = true; image.hidden = false; onReady?.('image'); } }, events);
        image.addEventListener('error', () => fail(stamp), events); image.src = url; return;
      }
      if (kind === 'video') {
        for (const element of videos) {
          element.addEventListener('loadeddata', () => {
            if (!current(stamp) || element.currentSrc !== url || element.readyState < 2) return;
            if (element === video && !ready) { ready = true; element.hidden = false; onReady?.('video'); sync(); }
            else if (activeVideo.ended && playing()) swapVideo();
          }, events);
          element.addEventListener('ended', () => { if (current(stamp) && element === activeVideo) swapVideo(); }, events);
          element.addEventListener('seeked', () => { if (current(stamp) && activeVideo.ended && playing()) swapVideo(); }, events);
          element.addEventListener('error', () => fail(stamp), events);
          element.loop = false; element.muted = true; element.defaultMuted = true; element.playsInline = true;
          element.preload = 'auto'; element.src = url; element.load();
        }
      }
    }
    function dispose() {
      if (disposed) return;
      generation++; pause(); disposed = true; abort?.abort(); lifetime.abort(); decoder?.close(); decoder = null; pending = null;
      closeNextFrame(); firstFrame?.close(); firstFrame = null;
      for (const element of videos) { element.pause(); element.removeAttribute('src'); element.load(); }
      image.removeAttribute('src'); canvas.remove(); spareVideo.remove();
    }
    document.addEventListener('visibilitychange', sync, { signal: lifetime.signal });
    return { apply, sync, dispose, get state() { return {
      kind: source.kind, ready, frameIndex, scheduled: Boolean(timer || boundaryTimer || videoCallback), paused: !playing(), held: !canvas.hidden, generation,
      loopCount, playbackTime: source.kind === 'video' ? activeVideo.currentTime : undefined,
      bufferedFrames: (firstFrame ? 1 : 0) + (nextFrame && nextFrame.frame !== firstFrame ? 1 : 0)
    }; } };
  }
  window.CorionAmbientBackground = Object.freeze({ create });
})();
