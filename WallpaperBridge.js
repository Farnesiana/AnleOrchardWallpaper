// Zero-intrusion compatibility bridge injected before document scripts execute.
// Works both in WebView2 (window.chrome.webview) and in browser iframe preview.
(() => {
  if (window.__anleWallpaperBridgeInstalled) return;
  window.__anleWallpaperBridgeInstalled = true;

  const isWebView2 = !!(window.chrome && window.chrome.webview);
  const state = {
    mode: 'wallpaper',       // 'wallpaper' | 'interactive'
    cameraMode: 'keep',      // 'keep' (pure CSS hide, zero zoom jump) | 'observe' (native observe mode)
    paused: false,
    targetFps: 30,
    hideHud: true,
    muted: true,
    forwardClicks: false,
    upstreamProtocol: false,
    ready: false
  };

  let enteredObserveByBridge = false;
  let lastHudHidden = null;
  let lastCameraMode = null;

  function postToHost(payload) {
    try {
      if (isWebView2) {
        window.chrome.webview.postMessage(JSON.stringify(payload));
      } else if (window.parent && window.parent !== window) {
        window.parent.postMessage({ __anleHostMsg: true, payload }, '*');
      }
    } catch (_) {
      // Ignore host transport errors during unload.
    }
  }

  // -------------------------------------------------------------------------
  // 1. Virtualized Page Visibility API so pause triggers upstream life.save(),
  //    stops 1s setInterval ticks, and resets PixelBudget cleanly on resume.
  // -------------------------------------------------------------------------
  const hiddenDesc = Object.getOwnPropertyDescriptor(Document.prototype, 'hidden');
  const visStateDesc = Object.getOwnPropertyDescriptor(Document.prototype, 'visibilityState');

  function getNativeHidden() {
    try {
      return hiddenDesc && hiddenDesc.get ? !!hiddenDesc.get.call(document) : false;
    } catch (_) {
      return false;
    }
  }

  function getNativeVisibilityState() {
    try {
      return visStateDesc && visStateDesc.get ? visStateDesc.get.call(document) : 'visible';
    } catch (_) {
      return 'visible';
    }
  }

  try {
    Object.defineProperty(document, 'hidden', {
      configurable: true,
      get() {
        return state.paused || getNativeHidden();
      }
    });
    Object.defineProperty(document, 'visibilityState', {
      configurable: true,
      get() {
        return state.paused ? 'hidden' : getNativeVisibilityState();
      }
    });
  } catch (_) {
    // Non-fatal if browser locks document visibility descriptors.
  }

  // -------------------------------------------------------------------------
  // 2. Non-invasive requestAnimationFrame gate (pause + wallpaper-only FPS cap)
  // -------------------------------------------------------------------------
  const nativeRAF = window.requestAnimationFrame.bind(window);
  const nativeCAF = window.cancelAnimationFrame.bind(window);
  const pending = new Map();
  let nextHandle = 1;
  let scheduled = false;
  let lastDraw = 0;
  let renderedFrames = 0;
  let lastFpsReport = performance.now();

  function schedulePump() {
    if (scheduled || state.paused || pending.size === 0) return;
    scheduled = true;
    nativeRAF(pump);
  }

  function pump(now) {
    scheduled = false;
    if (state.paused) return;

    // Only apply FPS cap in wallpaper mode; interactive window runs at full native cadence.
    const capActive = state.mode === 'wallpaper' && state.targetFps > 0 && state.targetFps < 60;
    const minInterval = capActive ? (1000 / state.targetFps) - 1.4 : 0;

    if (minInterval > 0 && now - lastDraw < minInterval) {
      schedulePump();
      return;
    }

    lastDraw = now;
    renderedFrames++;
    if (now - lastFpsReport >= 1000) {
      const measured = Math.round((renderedFrames * 1000) / Math.max(1, now - lastFpsReport));
      renderedFrames = 0;
      lastFpsReport = now;
      postToHost({ type: 'metrics', fps: measured, paused: state.paused, mode: state.mode });
    }

    const batch = Array.from(pending.entries());
    pending.clear();
    for (let i = 0; i < batch.length; i++) {
      const cb = batch[i][1];
      try {
        cb(now);
      } catch (err) {
        setTimeout(() => { throw err; }, 0);
      }
    }

    if (pending.size > 0 && !state.paused) {
      schedulePump();
    }
  }

  window.requestAnimationFrame = function patchedRAF(callback) {
    const id = nextHandle++;
    pending.set(id, callback);
    if (!state.paused) schedulePump();
    return id;
  };

  window.cancelAnimationFrame = function patchedCAF(id) {
    if (pending.has(id)) {
      pending.delete(id);
    } else {
      nativeCAF(id);
    }
  };

  // -------------------------------------------------------------------------
  // 3. Scoped HUD visibility layer (covers #hud, .waymark, #vitals, #playbar)
  // -------------------------------------------------------------------------
  function ensureStyleNode() {
    let style = document.getElementById('ao-wallpaper-style');
    if (style) return style;
    style = document.createElement('style');
    style.id = 'ao-wallpaper-style';
    style.textContent = `
      #hud, #playbar, #panel, #tooltip, #notice {
        transition: opacity .22s ease;
      }
      html[data-ao-wallpaper-hud="hidden"] #hud,
      html[data-ao-wallpaper-hud="hidden"] #playbar,
      html[data-ao-wallpaper-hud="hidden"] #panel,
      html[data-ao-wallpaper-hud="hidden"] #tooltip,
      html[data-ao-wallpaper-hud="hidden"] #notice {
        opacity: 0 !important;
        pointer-events: none !important;
        visibility: hidden !important;
      }
      html[data-ao-wallpaper-hud="hidden"] #scene {
        cursor: default !important;
      }
    `;
    (document.head || document.documentElement).appendChild(style);
    return style;
  }

  function syncHudVisibility() {
    ensureStyleNode();
    const shouldHide = state.mode === 'wallpaper' && state.hideHud;
    document.documentElement.dataset.aoMode = state.mode;
    document.documentElement.dataset.aoWallpaperHud = shouldHide ? 'hidden' : 'visible';

    // Prefer upstream official hook if future versions expose it.
    if (typeof window.__anleWallpaperHook === 'function') {
      state.upstreamProtocol = true;
      try {
        window.__anleWallpaperHook({ ...state });
      } catch (_) {}
      lastHudHidden = shouldHide;
      return;
    }

    if (!state.ready || (shouldHide === lastHudHidden && state.cameraMode === lastCameraMode)) return;
    lastHudHidden = shouldHide;
    lastCameraMode = state.cameraMode;

    if (shouldHide) {
      if (state.cameraMode === 'observe') {
        if (!enteredObserveByBridge) {
          const observeBtn = document.querySelector('#hud:not([hidden]) [data-a="observe"]');
          if (observeBtn && typeof observeBtn.click === 'function') {
            observeBtn.click();
            enteredObserveByBridge = true;
          }
        }
      } else {
        // Pure CSS hide mode: preserve the user's current zoom & camera follow with zero jump.
        if (enteredObserveByBridge) {
          enteredObserveByBridge = false;
          const leaveBtn = document.querySelector('#playbar:not([hidden]) [data-a="leave"]');
          if (leaveBtn && typeof leaveBtn.click === 'function') {
            leaveBtn.click();
          }
        }
        // Close any open modal panel (e.g. settings/album) so pets continue autonomous life.
        const closeBtn = document.querySelector('#panel:not([hidden]) [data-a="close"]');
        if (closeBtn && typeof closeBtn.click === 'function') {
          closeBtn.click();
        }
      }
    } else if (enteredObserveByBridge) {
      enteredObserveByBridge = false;
      const leaveBtn = document.querySelector('#playbar:not([hidden]) [data-a="leave"]');
      if (leaveBtn && typeof leaveBtn.click === 'function') {
        leaveBtn.click();
      }
    }
  }

  // -------------------------------------------------------------------------
  // 4. Pause / Resume with real visibilitychange persistence & PixelBudget reset
  // -------------------------------------------------------------------------
  function setPaused(nextPaused) {
    const flag = !!nextPaused;
    if (state.paused === flag) return;
    state.paused = flag;

    try {
      document.dispatchEvent(new Event('visibilitychange'));
      window.dispatchEvent(new CustomEvent(flag ? 'anle:wallpaper-pause' : 'anle:wallpaper-resume'));
    } catch (_) {}

    if (flag) {
      postToHost({ type: 'metrics', fps: 0, paused: true, mode: state.mode });
    } else {
      lastDraw = 0;
      lastFpsReport = performance.now();
      renderedFrames = 0;
      schedulePump();
    }

    if (typeof window.__anleWallpaperHook === 'function') {
      try {
        window.__anleWallpaperHook({ ...state });
      } catch (_) {}
    }
  }

  // -------------------------------------------------------------------------
  // 5. Desktop click forwarding (optional experimental interactive wallpaper)
  // -------------------------------------------------------------------------
  function forwardPointer(evt) {
    if (!state.forwardClicks || state.paused || state.mode !== 'wallpaper') return;
    const target = document.getElementById('scene') || document.querySelector('canvas');
    if (!target) return;
    const rect = target.getBoundingClientRect();
    const clientX = rect.left + evt.nx * rect.width;
    const clientY = rect.top + evt.ny * rect.height;
    const eventType = evt.kind === 'down'
      ? 'pointerdown'
      : evt.kind === 'up'
        ? 'pointerup'
        : 'pointermove';

    try {
      target.dispatchEvent(new PointerEvent(eventType, {
        bubbles: true,
        cancelable: true,
        clientX,
        clientY,
        pointerId: 1,
        pointerType: 'mouse',
        isPrimary: true,
        button: 0,
        buttons: evt.kind === 'down' ? 1 : 0
      }));
      if (evt.kind === 'up') {
        target.dispatchEvent(new MouseEvent('click', {
          bubbles: true,
          cancelable: true,
          clientX,
          clientY,
          button: 0
        }));
      }
    } catch (_) {}
  }

  // -------------------------------------------------------------------------
  // 6. Command receiver (WebView2 + Preview iframe)
  // -------------------------------------------------------------------------
  function handleHostCommand(raw) {
    if (!raw) return;
    let msg = raw;
    if (typeof raw === 'string') {
      // Upstream native window messages ("normal" | "mini" | "fullscreen" | "saved") are handled by main.js.
      if (raw === 'normal' || raw === 'mini' || raw === 'fullscreen' || raw === 'saved') return;
      if (raw === 'pause') { setPaused(true); return; }
      if (raw === 'resume') { setPaused(false); return; }
      if (raw === 'wallpaper') { state.mode = 'wallpaper'; syncHudVisibility(); return; }
      if (raw === 'interactive') { state.mode = 'interactive'; syncHudVisibility(); return; }
      if (raw.startsWith('fps:')) {
        const parsed = parseInt(raw.slice(4), 10);
        if (!Number.isNaN(parsed)) state.targetFps = parsed;
        return;
      }
      try {
        msg = JSON.parse(raw);
      } catch (_) {
        return;
      }
    }

    if (msg.type === 'config') {
      if (msg.mode) state.mode = msg.mode;
      if (msg.cameraMode === 'keep' || msg.cameraMode === 'observe') state.cameraMode = msg.cameraMode;
      if (typeof msg.targetFps === 'number') state.targetFps = msg.targetFps;
      if (typeof msg.hideHud === 'boolean') state.hideHud = msg.hideHud;
      if (typeof msg.muted === 'boolean') state.muted = msg.muted;
      if (typeof msg.forwardClicks === 'boolean') state.forwardClicks = msg.forwardClicks;
      if (typeof msg.paused === 'boolean') setPaused(msg.paused);
      syncHudVisibility();
      postToHost({ type: 'ack', state: { ...state } });
    } else if (msg.type === 'pause') {
      setPaused(!!msg.paused);
    } else if (msg.type === 'pointer') {
      forwardPointer(msg);
    }
  }

  if (isWebView2) {
    window.chrome.webview.addEventListener('message', (e) => handleHostCommand(e.data));
  }
  window.addEventListener('message', (e) => {
    if (e.data && e.data.__anleBridgeCmd) {
      handleHostCommand(e.data.payload);
    }
  });

  // Watch for game ready signal (anle-orchard sets document.body.dataset.ready = 'yes')
  function checkReady() {
    ensureStyleNode();
    const isGameReady = document.body && document.body.dataset && document.body.dataset.ready === 'yes';
    if (isGameReady || document.readyState === 'complete') {
      if (!state.ready) {
        state.ready = true;
        lastHudHidden = null;
        lastCameraMode = null;
      }
      syncHudVisibility();
      postToHost({
        type: 'ready',
        title: document.title || '安乐果园',
        hasSceneCanvas: !!document.getElementById('scene'),
        hasHud: !!document.getElementById('hud'),
        upstreamProtocol: typeof window.__anleWallpaperHook === 'function'
      });
    }
  }

  document.addEventListener('DOMContentLoaded', () => {
    ensureStyleNode();
    syncHudVisibility();
    if (document.body) {
      const obs = new MutationObserver(() => {
        if (document.body.dataset.ready === 'yes' && !state.ready) {
          checkReady();
          obs.disconnect();
        }
      });
      obs.observe(document.body, { attributes: true, attributeFilter: ['data-ready'] });
    }
  });

  window.addEventListener('load', () => {
    setTimeout(checkReady, 180);
  });
})();
