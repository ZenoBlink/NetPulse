(() => {'use strict';
const { createBarFxPalette, prepareBarFxMaterial, seedBarFxParticle, seedBarFxPuff, depositBarFxSnow, drawBarFxMaterial, barFxWind } = window.NetPulseFxMaterials;

const themes = new Set(['snow', 'liquid', 'cyber', 'aurora']);
const kinds = new Set(['quota', 'context', 'consumption', 'ring', 'capsule', 'row']);
const targets = '.progress-track,.barfx-row-track,.wm-cap-slot,.wm-multi-btn,.live-task-meta-row';
const IDLE_LIMIT = 400;
const BOOST_LIMIT = 700;
const PUFF_LIMIT = 84;
const owners = new WeakMap();
const surfaces = new WeakMap();
const rowValues = new WeakMap();
const noop = () => {};
let engine = null;
let boostWanted = false;
let hostVisible = !window.chrome?.webview;

function getBarFxSpeedTier(speed) {
  if (!Number.isFinite(speed) || speed < 0) return null;
  if (speed < 15) return 'slow';
  if (speed < 40) return 'normal';
  if (speed < 80) return 'fast';
  return 'blazing';
}

function ancestor(el, selector) {
  return el?.closest?.(selector) || el?.getRootNode?.().host?.closest?.(selector) || null;
}

function isHidden(el) {
  for (let node = el; node; node = node.parentNode || node.host) {
    if (node.hidden || node.hasAttribute?.('hidden')) return true;
  }
  return false;
}

function docHidden(rt) {
  return !hostVisible || rt.doc.hidden || rt.doc.visibilityState === 'hidden';
}

function reduced(rt) {
  return rt.media?.matches || rt.doc.documentElement.dataset.reduced === 'true';
}

function setHostVisible(visible) {
  if (hostVisible === Boolean(visible)) return;
  hostVisible = Boolean(visible);
  engine?.visibility();
}

function motionChanged() {
  if (!engine) return;
  cancelFrame(engine);
  engine.refresh();
}

function awake(s) {
  return s.inView && !s.hidden && (s.geometryDirty || (s.width > 0 && s.height > 0));
}

function cancelFrame(rt) {
  if (rt.frame !== null) rt.cancel?.(rt.frame);
  rt.frame = null;
  rt.lastTime = null;
}

function wake(rt) {
  if (!rt || rt !== engine || rt.drawing) return;
  const moving = !reduced(rt) && Boolean(rt.request);
  let needed = false;
  for (let i = 0; i < rt.items.length; i++) {
    const s = rt.items[i];
    if (awake(s) && (moving || s.dirty)) { needed = true; break; }
  }
  if (docHidden(rt) || !needed) {
    cancelFrame(rt);
    return;
  }
  if (rt.frame !== null) return;
  if (rt.request) rt.frame = rt.request(rt.tick);
  else renderFrame(rt, 0);
}

function startEngine(doc) {
  const win = doc.defaultView || globalThis.window || globalThis;
  const rt = {
    doc, win, items: [], watched: new WeakMap(), palettes: new Map(), frame: null, lastTime: null,
    request: win.requestAnimationFrame?.bind(win) || globalThis.requestAnimationFrame?.bind(globalThis),
    cancel: win.cancelAnimationFrame?.bind(win) || globalThis.cancelAnimationFrame?.bind(globalThis),
    boost: 0, boostFrom: 0, ramp: 0, dt: 0, clock: 0, drawing: false,
    free: Array.from({ length: BOOST_LIMIT }, () => ({
      x: 0, y: 0, age: 0, life: 1, size: 1, speed: 0, vy: 0, phase: 0, freq: 1, spin: 0,
      alpha: 1, layer: 0, clump: false, crystal: false, pop: 0,
    })),
    media: win.matchMedia?.('(prefers-reduced-motion: reduce)'),
  };
  rt.tick = time => renderFrame(rt, time);
  rt.refresh = () => {
    for (const s of rt.items) { s.geometryDirty = true; s.dirty = true; }
    wake(rt);
  };
  rt.visibility = () => {
    rt.lastTime = null;
    if (docHidden(rt)) for (const s of rt.items) if (s.snow) sleepSurface(s);
    rt.refresh();
  };
  const IO = win.IntersectionObserver || globalThis.IntersectionObserver;
  const RO = win.ResizeObserver || globalThis.ResizeObserver;
  if (IO) rt.intersection = new IO(entries => {
    if (engine !== rt) return;
    for (const e of entries) {
      const s = surfaces.get(e.target);
      if (!s) continue;
      s.inView = e.isIntersecting;
      s.dirty = true;
      if (!s.inView) sleepSurface(s);
    }
    wake(rt);
  });
  if (RO) rt.resize = new RO(entries => {
    if (engine !== rt) return;
    for (const e of entries) {
      const s = rt.watched.get(e.target);
      if (s) { s.geometryDirty = true; s.dirty = true; }
    }
    wake(rt);
  });
  doc.addEventListener?.('visibilitychange', rt.visibility);
  if (rt.media?.addEventListener) rt.media.addEventListener('change', rt.refresh);
  else rt.media?.addListener?.(rt.refresh);
  win.addEventListener?.('resize', rt.refresh);
  engine = rt;
  return rt;
}

function stopEngine(rt) {
  cancelFrame(rt);
  rt.intersection?.disconnect();
  rt.resize?.disconnect();
  rt.doc.removeEventListener?.('visibilitychange', rt.visibility);
  if (rt.media?.removeEventListener) rt.media.removeEventListener('change', rt.refresh);
  else rt.media?.removeListener?.(rt.refresh);
  rt.win.removeEventListener?.('resize', rt.refresh);
  rt.palettes.clear();
  engine = null;
}

function watchSize(s, el) {
  s.watch.push(el);
  s.rt.watched.set(el, s);
  s.rt.resize?.observe(el);
}

function unwatchSizes(s) {
  for (const el of s.watch) {
    s.rt.watched.delete(el);
    s.rt.resize?.unobserve(el);
  }
  s.watch.length = 0;
}

function bindParts(s) {
  unwatchSizes(s);
  watchSize(s, s.host);
  s.fill = s.host.querySelector('.progress-fill');
  s.ring = s.kind === 'ring' ? s.host.querySelector('.wm-ring-svg') : null;
  s.arc = s.ring?.querySelector('.wm-ring-fill');
  s.segments = s.linked ? s.host.querySelectorAll('.progress-seg') : null;
  if (s.fill) watchSize(s, s.fill);
  if (s.ring) watchSize(s, s.ring);
  if (s.segments) for (const el of s.segments) watchSize(s, el);
}

function percent(val) {
  return Math.min(1, Math.max(0, Number(val) / 100 || 0));
}

function measure(s) {
  const rect = s.host.getBoundingClientRect();
  const scaleX = rect.width && s.host.offsetWidth ? s.host.offsetWidth / rect.width : 1;
  const scaleY = rect.height && s.host.offsetHeight ? s.host.offsetHeight / rect.height : 1;
  const box = s.ring?.getBoundingClientRect() || rect;
  const w = box.width * scaleX, h = box.height * scaleY;
  const dpr = Math.min(2, s.rt.win.devicePixelRatio || 1);
  const left = (box.left - rect.left) * scaleX - s.side;
  const top = (box.top - rect.top) * scaleY - s.sky;
  if (s.left !== left || s.top !== top) {
    s.canvas.style.left = left + 'px'; s.canvas.style.top = top + 'px';
    s.left = left; s.top = top;
  }
  if (s.width !== w || s.height !== h || s.dpr !== dpr) {
    s.width = w; s.height = h; s.dpr = dpr; s.materialDirty = true;
    const cw = w + s.side * 2, ch = h + s.sky + s.bottom;
    s.canvas.style.width = cw + 'px'; s.canvas.style.height = ch + 'px';
    s.canvas.width = Math.max(1, Math.round(cw * dpr));
    s.canvas.height = Math.max(1, Math.round(ch * dpr));
    s.ctx.setTransform(dpr, 0, 0, dpr, s.side * dpr, s.sky * dpr);
    if (s.kind === 'capsule') {
      const style = s.rt.win.getComputedStyle?.(s.host);
      s.radius = Math.min(h / 2, parseFloat(style?.borderTopLeftRadius) || 4);
    }
  }
  if (s.getValue) s.value = percent(s.getValue());
  else if (s.arc) {
    const total = Number(s.arc.getAttribute('stroke-dasharray')) || 1;
    s.value = percent(100 * (1 - Number(s.arc.getAttribute('stroke-dashoffset')) / total));
  } else if (s.fill) {
    s.value = rect.width ? Math.min(1, s.fill.getBoundingClientRect().width / rect.width) : 0;
  } else if (s.segments) {
    let right = rect.left;
    for (const el of s.segments) {
      const part = el.getBoundingClientRect();
      if (part.width > 0) right = Math.max(right, part.right);
    }
    s.value = rect.width ? Math.min(1, (right - rect.left) / rect.width) : 0;
  }
  s.geometryDirty = false;
}

function prepare(s) {
  if (s.geometryDirty) measure(s);
  else if (s.getValue) s.value = percent(s.getValue());
  if (s.width <= 0 || s.height <= 0) return;
  let level = s.level;
  if (s.getLevel) level = s.getLevel();
  else if (s.dirty) {
    const toneNode = s.fill || s.arc;
    level = toneNode?.classList.contains('tone-danger') ? 'danger'
      : toneNode?.classList.contains('tone-warn') ? 'warn' : 'normal';
  }
  if (s.level !== level || s.paletteDirty) {
    s.level = level;
    s.palette = createBarFxPalette(s.doc, s.host, s.theme, level, s.rt.palettes);
    s.fieldAt = -1;
    s.paletteDirty = false;
    s.materialDirty = true;
  }
  if (s.materialDirty) {
    prepareBarFxMaterial(s);
    if (s.first) s.lastValue = s.value;
    s.materialDirty = false;
  }
}

function demand(s, boost) {
  if (s.kind === 'ring') return s.theme === 'snow' && s.value > 0 ? Math.round(2 + boost) : 0;
  if (s.kind === 'capsule') return s.theme === 'snow' ? Math.round(8 + 6 * boost) : 0;
  const w = s.width;
  let count;
  if (s.theme === 'snow') count = (9 + w / 5.2) * s.palette.snowDensity * (1 + boost);
  else if (s.theme === 'liquid') count = (2 + w * s.value / 12) * (1 + 0.82 * boost);
  else if (s.theme === 'cyber') count = s.value > 0 ? 2 + 3 * boost : 0;
  else count = 2 + w / 47 + boost * 3;
  // Linked meters keep discrete flakes and sparks while their light is gentler.
  return Math.round(Math.min(200, count * (s.linked ? 0.51 : s.atmosphere)));
}

function recycle(s, count) {
  while (s.particles.length > count) s.rt.free.push(s.particles.pop());
}

function sleepSurface(s) {
  recycle(s, 0); s.first = true;
  if (!s.snow) return;
  while (s.snow.puffs.length) s.rt.free.push(s.snow.puffs.pop());
  s.snow.pointerX = null; s.snow.count = 0; s.snow.readyAt = 0; s.snow.boostUntil = 0; s.snow.anchor = s.value;
}

function bindSnowInput(s) {
  if (s.theme !== 'snow') return;
  // Identical-sized neighbouring meters grow different crystals. Resizing or
  // recoloring the same surface always recreates its own pattern.
  s.frostVariant ??= s.rt.items.indexOf(s);
  // Row tracks leave hit testing to their footer. Observe it passively and
  // accept movement only within the narrow band around the actual ridge.
  const target = s.kind === 'row' && s.host.parentNode?.classList?.contains('live-task-meta-row') ? s.host.parentNode : s.host;
  const snow = s.snow = { puffs: [], count: 0, target, pointerX: null, readyAt: 0, boostUntil: 0, hoverAt: -1, clientX: NaN };
  snow.hover = event => {
    const rt = s.rt;
    if (!awake(s) || docHidden(rt) || reduced(rt) || !rt.request || rt.clock < snow.hoverAt) return;
    if (event.type === 'pointermove' && Math.abs(event.clientX - snow.clientX) < 6) return;
    const box = (s.ring || s.host).getBoundingClientRect();
    if (!box.width) return;
    if (target !== s.host && (event.clientY < box.top - 6 || event.clientY > box.bottom + 2)) return;
    snow.clientX = event.clientX;
    snow.pointerX = Number.isFinite(event.clientX) ? Math.max(0, Math.min(1, (event.clientX - box.left) / box.width)) : 0.5;
    snow.hoverAt = rt.clock + 0.20;
    wake(rt);
  };
  target.addEventListener('pointerenter', snow.hover, { passive: true });
  target.addEventListener('pointermove', snow.hover, { passive: true });
}

function unbindSnowInput(s) {
  if (!s.snow) return;
  s.snow.target.removeEventListener('pointerenter', s.snow.hover);
  s.snow.target.removeEventListener('pointermove', s.snow.hover);
  s.snow = null; s.frostSkin = null; s.frostPalette = null; s.snowCap = null; s.snowIce = null;
}

function planSnowPuffs(s, boostStarted) {
  const snow = s.snow, clock = s.rt.clock;
  snow.count = 0;
  for (let i = snow.puffs.length - 1; i >= 0; i--) {
    const a = snow.puffs[i];
    if (a.age < a.life) continue;
    snow.puffs[i] = snow.puffs[snow.puffs.length - 1]; snow.puffs.pop(); s.rt.free.push(a);
  }
  if (s.first) { snow.anchor = s.value; s.lastValue = s.value; }
  if (boostStarted) snow.boostUntil = clock + 0.60;
  if (clock < snow.readyAt) return;
  const delta = Math.abs(s.value - snow.anchor);
  const moved = delta > 0.00001;
  if (snow.pointerX === null && !moved && clock >= snow.boostUntil) return;
  snow.origin = snow.pointerX ?? (moved ? s.value : (0.15 + 0.70 * (s.seed % 1)) * s.value);
  snow.count = Math.min(22 - snow.puffs.length, 6 + Math.min(8, Math.round((moved ? delta : 0.16) * 28)));
}

function reserveSnowPuffs(items, occupied) {
  // Serve the user's ridge first. Keep an unserved pointer or value change
  // pending while the earlier grains finish their short flight.
  for (let pass = 0; pass < 2; pass++) for (const s of items) {
    const snow = s.snow;
    if (!snow?.count || (snow.pointerX !== null) !== (pass === 0)) continue;
    const grant = Math.min(snow.count, PUFF_LIMIT - occupied);
    snow.count = grant >= 6 ? grant : 0;
    occupied += snow.count;
  }
  return occupied;
}

function emitSnowPuffs(s) {
  const snow = s.snow;
  for (let j = 0; j < snow.count; j++) {
    const a = s.rt.free.pop();
    seedBarFxPuff(s, a, snow.origin); snow.puffs.push(a);
  }
  const last = s.bed.length - 1;
  depositBarFxSnow(s.bed, Math.round(snow.origin * last), -0.32, Math.floor(s.value * last));
  snow.count = 0; snow.pointerX = null; snow.boostUntil = 0; snow.anchor = s.value; snow.readyAt = s.rt.clock + 0.22;
}

function renderFrame(rt, time) {
  rt.frame = null;
  if (rt !== engine || docHidden(rt)) return;
  const still = reduced(rt) || !rt.request;
  const elapsed = rt.lastTime === null ? 0 : time - rt.lastTime;
  rt.drawing = true;
  rt.lastTime = time;
  rt.dt = still ? 0 : Math.max(0, Math.min(0.05, elapsed / 1000));
  rt.ramp = Math.min(1, rt.ramp + rt.dt / 0.6);
  const eased = rt.ramp * rt.ramp * (3 - 2 * rt.ramp);
  rt.boost = rt.boostFrom + (Number(boostWanted) - rt.boostFrom) * eased;
  rt.clock += rt.dt;
  const wind = barFxWind(rt.clock, rt.boost);
  let total = 0, puffSlots = 0, requestedPuffs = 0;
  try {
    // An unavailable backing store on one surface must not stop its neighbours.
    for (let i = rt.items.length - 1; i >= 0; i--) {
      const s = rt.items[i];
      if (awake(s) && (!still || s.dirty)) {
        try { prepare(s); } catch { s.fallback(); continue; }
      }
      const visible = awake(s);
      if (s.snow) {
        if (s.still && !still) s.first = true;
        s.still = still;
        if (still || !visible || !s.frostSkin) sleepSurface(s);
        else {
          planSnowPuffs(s, rt.boostBurst && !s.first);
          puffSlots += s.snow.puffs.length; requestedPuffs += s.snow.count;
        }
      }
      s.wanted = visible && !(s.snow && still) ? demand(s, rt.boost) : 0;
      total += s.wanted;
    }
    const budget = Math.floor(IDLE_LIMIT + (BOOST_LIMIT - IDLE_LIMIT) * rt.boost);
    if (requestedPuffs) puffSlots = reserveSnowPuffs(rt.items, puffSlots);
    const available = budget - puffSlots;
    const share = total > available ? available / total : 1;
    for (let i = 0; i < rt.items.length; i++) {
      const s = rt.items[i];
      s.wanted = Math.floor(s.wanted * share);
      recycle(s, s.wanted);
    }
    for (let i = rt.items.length - 1; i >= 0; i--) {
      const s = rt.items[i];
      if (!awake(s) || (still && !s.dirty)) continue;
      if (s.snow?.count) emitSnowPuffs(s);
      while (s.particles.length < s.wanted) {
        const a = rt.free.pop();
        seedBarFxParticle(s, a, s.first || still);
        s.particles.push(a);
      }
      s.wind = wind;
      if (still) s.glitchTime = 0;
      try { drawBarFxMaterial(s, rt.dt, rt.boost); } catch { s.fallback(); continue; }
      s.dirty = false;
      s.first = false;
    }
  } finally {
    rt.drawing = false;
    rt.boostBurst = false;
  }
  wake(rt);
}

function setBarFxBoost(boost) {
  if (boostWanted === Boolean(boost)) return;
  boostWanted = Boolean(boost);
  if (!engine) return;
  engine.boostFrom = engine.boost;
  engine.ramp = 0;
  engine.boostBurst = boostWanted && !reduced(engine) && !docHidden(engine);
  wake(engine);
}

// A snapshot for diagnostics. Nothing reads back pixels or counts DOM nodes.
function getBarFxStats() {
  return { surfaces: engine?.items.length || 0, particles: engine ? BOOST_LIMIT - engine.free.length : 0,
    boost: engine?.boost || 0, dt: engine?.dt || 0, scheduled: engine?.frame != null };
}

function skyHeight(kind, theme) {
  if (kind === 'ring') return 3;
  if (kind === 'capsule') return 6;
  if (kind === 'row') return 9;
  return theme === 'snow' ? 17 : 8;
}

function surfaceTheme(host, owner) {
  const preview = host.getAttribute('data-barfx-preview');
  return themes.has(preview) ? preview : owner.theme;
}

function mount(owner, host, kind, getValue, getLevel) {
  const theme = surfaceTheme(host, owner);
  if (!themes.has(theme)) return noop;
  const existing = surfaces.get(host);
  if (existing && existing.owner !== owner) existing.dispose();
  else if (existing) {
    if (getValue) existing.getValue = getValue;
    if (getLevel) existing.getLevel = getLevel;
    return existing.dispose;
  }
  if (owner.excluded.has(host)) return noop;
  const doc = host.ownerDocument || globalThis.document;
  const canvas = doc.createElement('canvas');
  let ctx;
  try { ctx = canvas.getContext?.('2d'); } catch { /* Static CSS material. */ }
  if (!ctx) { owner.excluded.add(host); return noop; }
  const rt = engine || startEngine(doc);
  const linked = kind === 'context' || kind === 'consumption';
  const sky = skyHeight(kind, theme);
  const s = {
    owner, host, canvas, ctx, doc, rt, kind, theme, linked, getValue, getLevel, sky,
    side: kind === 'ring' ? 3 : 4, bottom: kind === 'ring' ? 3 : 5, radius: 4,
    width: 0, height: 0, inView: !rt.intersection, hidden: isHidden(host), dirty: true,
    geometryDirty: true, materialDirty: true, paletteDirty: true, first: true, watch: [], particles: [],
    value: 1, lastValue: 1, seed: Math.random() * 160, clock: Math.random() * 8, retreat: 0, crumbleIndex: 0,
    glitchIn: 2 + Math.random() * 3, glitchTime: 0, glitchSlices: 1 + Math.floor(Math.random() * 3),
    atmosphere: linked ? 0.27 : kind === 'row' ? 0.72 : 1,
  };
  canvas.className = 'barfx-canvas';
  canvas.setAttribute('aria-hidden', 'true');
  canvas.style.pointerEvents = 'none';
  canvas.style.position = 'absolute';
  host.setAttribute('data-barfx-kind', kind);
  host.appendChild(canvas);
  rt.items.push(s);
  surfaces.set(host, s);
  owner.items.set(host, s);
  bindParts(s);
  bindSnowInput(s);
  s.dispose = () => {
    if (surfaces.get(host) !== s) return;
    unwatchSizes(s);
    rt.intersection?.unobserve(host);
    sleepSurface(s);
    unbindSnowInput(s);
    rt.items.splice(rt.items.indexOf(s), 1);
    surfaces.delete(host);
    owner.items.delete(host);
    canvas.removeEventListener('contextlost', s.fallback);
    host.removeAttribute('data-barfx-kind');
    canvas.remove();
    if (!rt.items.length) stopEngine(rt);
    else wake(rt);
  };
  s.fallback = () => { owner.excluded.add(host); s.dispose(); };
  canvas.addEventListener('contextlost', s.fallback);
  rt.intersection?.observe(host);
  wake(rt);
  return s.dispose;
}

function kindOf(el, owner) {
  const cls = el.classList;
  if (cls.contains('barfx-row-track')) return 'row';
  if (cls.contains('progress-track')) {
    if (cls.contains('ctx-segment-meter')) return owner.link && 'context';
    if (cls.contains('cons-seg-bar')) return owner.link && 'consumption';
    if (el.querySelector('.progress-fill')) return 'quota';
  }
  if (cls.contains('wm-seg-quota') && el.querySelector('.wm-ring-fill.is-quota')) return 'ring';
  if (cls.contains('wm-multi-btn') && (cls.contains('is-running') || cls.contains('is-waiting'))) return 'capsule';
  return null;
}

function syncRow(owner, meta) {
  const value = rowValues.get(meta);
  let track = owner.rows.get(meta);
  if (value == null) {
    if (track) { surfaces.get(track)?.dispose(); track.remove(); owner.rows.delete(meta); }
    return;
  }
  if (!track) {
    const doc = meta.ownerDocument || globalThis.document;
    track = doc.createElement('span');
    track.className = 'barfx-row-track';
    track.setAttribute('aria-hidden', 'true');
    const fill = doc.createElement('span');
    fill.className = 'progress-fill';
    track.appendChild(fill);
    owner.rows.set(meta, track);
    meta.appendChild(track);
  }
  const width = value + '%';
  if (track.firstChild.style.getPropertyValue('--fill-w') !== width) track.firstChild.style.setProperty('--fill-w', width);
  mount(owner, track, 'row');
}

function ownerOf(el) {
  for (let node = el; node; node = node.parentNode || node.host) {
    const owner = owners.get(node);
    if (owner) return owner;
  }
  return null;
}

// Retain the telemetry alongside its keyed row even while the popover sleeps.
// Minimal needs neither a decoration node nor a data attribute on the row.
function setBarFxRowValue(meta, value) {
  if (!meta) return;
  const pct = value != null && Number.isFinite(Number(value)) ? Math.min(100, Math.max(0, Number(value))) : null;
  if (rowValues.get(meta) === pct) return;
  rowValues.set(meta, pct);
  const owner = ownerOf(meta);
  if (owner) syncRow(owner, meta);
}

function discover(owner, el) {
  if (el.classList.contains('live-task-meta-row')) { syncRow(owner, el); return; }
  const kind = kindOf(el, owner);
  const s = surfaces.get(el);
  if (s && !s.manual && kind !== s.kind) s.dispose();
  if (kind) mount(owner, el, kind);
}

function scan(owner, tree) {
  if (tree.matches?.(targets)) discover(owner, tree);
  for (const el of tree.querySelectorAll?.(targets) || []) discover(owner, el);
}

function invalidate(s, parts = false) {
  if (parts) bindParts(s);
  s.geometryDirty = true;
  s.dirty = true;
}

function mutations(owner, records) {
  if (owners.get(owner.root) !== owner) return;
  let removed = false;
  for (const m of records) {
    const el = m.target;
    if (el.tagName === 'CANVAS') continue;
    if (m.type === 'attributes' && el === owner.root &&
        ['data-bar-theme', 'data-bar-theme-link', 'data-color-scheme'].includes(m.attributeName)) {
      syncBarFxRoot(owner.root);
      if (owners.get(owner.root) !== owner) return;
    }
    if (m.attributeName === 'hidden' || (m.attributeName === 'class' && el === owner.root)) {
      for (const s of owner.items.values()) {
        if (el !== owner.root && !el.contains?.(s.host)) continue;
        s.hidden = isHidden(s.host);
        invalidate(s);
        if (s.hidden) sleepSurface(s);
      }
    }
    if (m.type === 'childList') {
      for (const n of m.addedNodes) if (n.nodeType === 1 && n.tagName !== 'CANVAS') scan(owner, n);
      for (const n of m.removedNodes) if (n.nodeType === 1 && n.tagName !== 'CANVAS') removed = true;
    }
    if (el === owner.root && m.attributeName === 'style') {
      for (const s of owner.items.values()) { s.paletteDirty = true; s.dirty = true; }
    }
    const host = surfaces.has(el) ? el : el.closest?.('.progress-track,.barfx-row-track,.wm-cap-slot,.wm-multi-btn');
    if (host && owner.scope.contains(host)) {
      discover(owner, host);
      const s = surfaces.get(host);
      if (s) {
        if (s.canvas.parentNode !== host) host.appendChild(s.canvas);
        if (m.type !== 'childList' || [...m.addedNodes, ...m.removedNodes].some(n => n.tagName !== 'CANVAS')) {
          invalidate(s, m.type === 'childList' && (el === host || el === s.ring));
        }
      }
    }
  }
  if (removed) {
    for (const [el, s] of owner.items) if (!owner.scope.contains(el)) s.dispose();
    for (const [meta, track] of owner.rows) {
      if (!owner.scope.contains(meta)) { track.remove(); owner.rows.delete(meta); }
    }
  }
  wake(engine);
}

function releaseBarFxRoot(root) {
  const owner = owners.get(root);
  if (!owner) return;
  owners.delete(root);
  owner.observer?.disconnect();
  for (const s of owner.items.values()) s.dispose();
  for (const track of owner.rows.values()) track.remove();
  owner.rows.clear();
}

function syncBarFxRoot(root) {
  const theme = root?.getAttribute?.('data-bar-theme');
  let owner = owners.get(root);
  if (!themes.has(theme) && theme !== 'minimal') { if (owner) releaseBarFxRoot(root); return; }
  const link = root.getAttribute('data-bar-theme-link') === 'true';
  const scheme = root.getAttribute('data-color-scheme');
  if (owner && owner.theme === theme && owner.link === link && owner.scheme === scheme) return;
  if (!owner) {
    owner = { root, scope: root.shadowRoot || root, items: new Map(), rows: new Map(), excluded: new WeakSet() };
    owners.set(root, owner);
    const MO = root.ownerDocument?.defaultView?.MutationObserver || globalThis.MutationObserver;
    if (MO) {
      owner.observer = new MO(records => mutations(owner, records));
      const attrs = ['class','style','hidden','stroke-dashoffset','data-bar-theme','data-bar-theme-link','data-color-scheme'];
      owner.observer.observe(owner.scope, { subtree: true, childList: true, attributes: true, attributeFilter: attrs });
      if (owner.scope !== root) owner.observer.observe(root, { attributes: true, attributeFilter: attrs });
    }
  }
  owner.theme = theme; owner.link = link; owner.scheme = scheme;
  for (const s of owner.items.values()) {
    if (!link && s.linked) { s.dispose(); continue; }
    const nextTheme = surfaceTheme(s.host, owner);
    if (!themes.has(nextTheme)) { s.dispose(); continue; }
    if (nextTheme !== s.theme) {
      sleepSurface(s);
      unbindSnowInput(s);
      s.theme = nextTheme; s.sky = skyHeight(s.kind, nextTheme);
      s.bed = null; s.field = null; s.fieldCtx = null; s.pixels = null;
      s.dpr = 0; s.first = true; s.retreat = 0;
      bindSnowInput(s);
    }
    s.paletteDirty = true; invalidate(s);
  }
  scan(owner, owner.scope);
  wake(engine);
}

/** getValue returns a percentage (0..100), getLevel returns normal/warn/danger. */
function attachBarFx(hostEl, { kind = 'quota', getValue, getLevel } = {}) {
  if (!hostEl || !kinds.has(kind)) return noop;
  let owner = ownerOf(hostEl);
  if (!owner) {
    if (hostEl.hasAttribute('data-barfx-preview')) return noop;
    const root = ancestor(hostEl, '[data-bar-theme]');
    if (!root) return noop;
    syncBarFxRoot(root);
    owner = owners.get(root);
  }
  if (!owner || ((kind === 'context' || kind === 'consumption') && !owner.link)) return noop;
  owner.excluded.delete(hostEl);
  const previous = surfaces.get(hostEl);
  if (previous && previous.kind !== kind) previous.dispose();
  mount(owner, hostEl, kind, getValue, getLevel);
  const s = surfaces.get(hostEl);
  if (!s) return noop;
  s.manual = true; invalidate(s); wake(s.rt);
  return () => {
    if (surfaces.get(hostEl) !== s) return;
    owner.excluded.add(hostEl);
    s.dispose();
  };
}
window.NetPulseFx = Object.freeze({ syncBarFxRoot, releaseBarFxRoot, attachBarFx, setBarFxRowValue, getBarFxSpeedTier, getBarFxStats, setBarFxBoost, visible: setHostVisible, motionChanged });
})();
