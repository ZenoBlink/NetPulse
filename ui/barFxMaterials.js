(() => {'use strict';
// Material coordinates are CSS pixels. y=0 is the top lip of the original DOM
// track, and negative y is the air above it. No renderer owns a clock or DOM.
const TAU = Math.PI * 2;
const snowKernel = [0.13, 0.55, 1, 0.55, 0.13];
const hudDashes = [1, 2.4];
const edgeDashes = [7, 19];
const solid = [];
const rampStops = ['base', 'lead', 'mid', 'bridge', 'tip'];
const lattice = new Float32Array(256);
for (let i = 0; i < lattice.length; i++) {
  const n = Math.sin(i * 127.1 + 311.7) * 43758.5453;
  lattice[i] = n - Math.floor(n);
}

function noise(x) {
  const i = Math.floor(x);
  const f = x - i;
  return lattice[i & 255] + (lattice[(i + 1) & 255] - lattice[i & 255]) * f * f * (3 - 2 * f);
}

// Samples of the same weather reach every exposed surface in the window.
function barFxWind(time, boost) {
  return (noise(time * 0.17) - 0.42) * 13 + 19 * boost +
    Math.max(0, noise(time * 0.39 + 21) - 0.68) * 36;
}

function bitmap(doc, w, h) {
  const image = doc.createElement('canvas');
  image.width = w;
  image.height = h;
  return image;
}

function lightSprite(doc, color, coreRadius = 0) {
  const image = bitmap(doc, 32, 32);
  const c = image.getContext('2d');
  c.fillStyle = color;
  c.fillRect(0, 0, 32, 32);
  c.globalCompositeOperation = 'destination-in';
  const gradient = c.createRadialGradient(16, 16, coreRadius, 16, 16, 16);
  gradient.addColorStop(0, color);
  gradient.addColorStop(1, 'transparent');
  c.fillStyle = gradient;
  c.fillRect(0, 0, 32, 32);
  return image;
}

function streakSprite(doc, light, angle) {
  const image = bitmap(doc, 32, 32);
  const c = image.getContext('2d');
  c.translate(16, 16);
  c.rotate(angle);
  c.drawImage(light, -15, -5.5, 30, 11);
  return image;
}

function snowSprites(doc, p) {
  p.powder = lightSprite(doc, p.flakeRgb, 5);
  const shadow = lightSprite(doc, p.flakeEdge, 4);
  p.flake = bitmap(doc, 32, 32);
  const grain = p.flake.getContext('2d');
  // A smaller, displaced lobe defines only the underside on white paper.
  // Both discs fall to zero alpha in their own hue. There is no perimeter ink.
  grain.globalAlpha = p.flakeShadow; grain.drawImage(shadow, 7, 9, 25, 23);
  grain.globalAlpha = 1; grain.drawImage(p.powder, 0, 0, 27, 27);
  p.puff = bitmap(doc, 32, 32);
  const dust = p.puff.getContext('2d');
  dust.globalAlpha = p.flakeShadow; dust.drawImage(shadow, 7, 9, 25, 23);
  dust.globalAlpha = 1; dust.drawImage(lightSprite(doc, p.puffRgb, 2), 0, 0, 28, 28);

  p.crystal = bitmap(doc, 32, 32);
  const c = p.crystal.getContext('2d');
  // Six connected arms share a hexagonal heart. Bake the offset, feathered
  // silhouette once so its tips stay distinct even against white paper.
  const arm = [[-2.4, -2], [-1.8, -6.1], [-4.8, -8.8], [-4.4, -9.5], [-1.4, -8],
    [0, -13.4], [1.4, -8], [4.4, -9.5], [4.8, -8.8], [1.8, -6.1], [2.4, -2], [0, 1]];
  c.beginPath();
  for (let i = 0; i < 6; i++) {
    const cos = Math.cos(i * TAU / 6), sin = Math.sin(i * TAU / 6);
    for (let j = 0; j < arm.length; j++) {
      const [u, v] = arm[j], x = 14 + u * cos - v * sin, y = 14 + u * sin + v * cos;
      if (j === 0) c.moveTo(x, y); else c.lineTo(x, y);
    }
    c.closePath();
  }
  c.fillStyle = p.flakeRgb;
  c.shadowColor = p.flakeEdge; c.globalAlpha = p.flakeShadow;
  c.shadowBlur = 3.5; c.shadowOffsetX = 2.6; c.shadowOffsetY = 3.4; c.fill();
  c.shadowColor = p.clearWhite; c.globalAlpha = 1; c.fill();

  if (p.mistOpacity > 0) {
    p.mistBand = bitmap(doc, 96, 24);
    const mist = p.mistBand.getContext('2d');
    mist.fillStyle = p.mist; mist.fillRect(0, 0, 96, 24);
    // Apply only the gradient's alpha. Some canvas backends interpolate
    // transparent black into RGB when a gradient supplies the pigment itself.
    mist.globalCompositeOperation = 'destination-in';
    const rise = mist.createLinearGradient(0, 0, 0, 24);
    rise.addColorStop(0, 'transparent'); rise.addColorStop(0.18, 'transparent'); rise.addColorStop(1, p.mist);
    mist.fillStyle = rise; mist.fillRect(0, 0, 96, 24);
    const ends = mist.createLinearGradient(0, 0, 96, 0);
    ends.addColorStop(0, 'transparent'); ends.addColorStop(0.045, p.mist);
    ends.addColorStop(0.955, p.mist); ends.addColorStop(1, 'transparent');
    mist.fillStyle = ends; mist.fillRect(0, 0, 96, 24);
  }
}

function liquidSprites(doc, p) {
  p.bubble = bitmap(doc, 32, 32);
  const c = p.bubble.getContext('2d');
  // The smallest bubbles occupy only a few backing pixels. A filled lens
  // with an upper-left reflection survives minification at any subpixel phase.
  const lens = c.createRadialGradient(16, 16, 0, 16, 16, 12.8);
  lens.addColorStop(0, p.white); lens.addColorStop(0.83, p.white); lens.addColorStop(1, p.clearWhite);
  c.fillStyle = lens;
  c.beginPath(); c.arc(16, 16, 12.8, 0, TAU); c.closePath();
  c.globalAlpha = 0.43; c.fill();
  c.beginPath(); c.arc(12, 11.5, 2.7, 0, TAU); c.closePath();
  c.fillStyle = p.white; c.globalAlpha = 0.86; c.fill();

  p.burst = bitmap(doc, 32, 32);
  const burst = p.burst.getContext('2d');
  const glint = lightSprite(doc, p.white, 3.5);
  burst.drawImage(glint, 9, 9, 14, 14);
  for (let i = 0; i < 5; i++) {
    const angle = i * TAU / 5 - Math.PI / 2;
    burst.drawImage(glint, 12.5 + 10 * Math.cos(angle), 12.5 + 10 * Math.sin(angle), 7, 7);
  }
}

// CanvasGradient uses sRGB. Match the CSS ramp with short, deliberately
// chromatic steps (e.g. cyan → blue → violet), also on the return of a conic ring.
function materialRamp(gradient, p, cyclic = false) {
  const end = rampStops.length - 1;
  const steps = cyclic ? end * 2 : end;
  for (let i = 0; i <= steps; i++) {
    gradient.addColorStop(i / steps, p[rampStops[i <= end ? i : steps - i]]);
  }
  return gradient;
}

function createBarFxPalette(doc, host, theme, level, cache) {
  const style = (doc.defaultView || globalThis.window)?.getComputedStyle?.(host);
  const read = (key, fallback) => style?.getPropertyValue('--barfx-' + key)?.trim() || fallback;
  const tone = level === 'warn' || level === 'danger' ? level + '-' : '';
  const glow = read(tone + 'glow', '#b6e4ff');
  const p = {
    base: read(tone + 'base', '#3b82f6'), lead: read(tone + 'lead', '#419afa'), mid: read(tone + 'mid', '#49affb'),
    bridge: read(tone + 'bridge', '#60c1fc'), tip: read(tone + 'tip', '#7dd3fc'),
    glow, bloomTint: tone ? glow : read('bloom', glow),
    bed: read('bed', '#e8f1fb'), white: read('white', '#ffffff'), clearWhite: read('clear-white', '#ffffff00'),
    splitRed: read('split-red', '#ff5378'), splitBlue: read('split-blue', '#58e3fc'),
  };
  if (theme === 'snow') Object.assign(p, {
    hazeCenter: read('frost-haze-center', '#e7f1ff02'), hazeEdge: read('frost-haze-edge', '#e7f1ff31'),
    speck: read('frost-speck', '#e7f2ff73'), fern: read('frost-fern', '#d9e9ff86'), rim: read('frost-rim', '#edf6ff57'),
    driftTop: read('frost-drift-top', '#ffffff'), driftBottom: read('frost-drift-bottom', '#ccdcf1bc'),
    driftStroke: read('frost-drift-stroke', '#c3dbf83a'), flakeRgb: read('frost-flake', p.white),
    flakeEdge: read('frost-shadow', '#496184'), flakeShadow: Number(read('frost-shadow-opacity', '.36')),
    puffRgb: read('frost-puff', '#edf5ff'), mist: read('mist', '#bfdbfe'), mistOpacity: Number(read('mist-opacity', '0')),
    flakeScale: Number(read('flake-scale', '1')), snowDensity: Math.max(0, Math.min(2.5, Number(read('snow-density', '1')))),
    radius: parseFloat(read('radius', '2')), rowRadius: parseFloat(read('row-radius', '.65')),
  });
  const key = theme + '/' + Object.values(p).join('/');
  if (cache?.has(key)) return cache.get(key);
  p.light = lightSprite(doc, p.glow);
  if (theme === 'snow') snowSprites(doc, p);
  if (theme === 'liquid') liquidSprites(doc, p);
  if (theme === 'cyber') p.spark = streakSprite(doc, lightSprite(doc, p.tip), -0.45);
  if (theme === 'aurora') {
    p.bloom = p.bloomTint === glow ? p.light : lightSprite(doc, p.bloomTint);
    const c = bitmap(doc, 256, 1).getContext('2d', { willReadFrequently: true });
    c.fillStyle = materialRamp(c.createLinearGradient(0, 0, 255, 0), p);
    c.fillRect(0, 0, 256, 1);
    p.spectrum = c.getImageData(0, 0, 256, 1).data;
  }
  cache?.set(key, p);
  return p;
}

function depositBarFxSnow(map, index, amount, filledIndex) {
  for (let k = 0; k < snowKernel.length; k++) {
    const j = index + k - 2;
    if (j >= 0 && j < map.length) {
      map[j] = Math.max(0, Math.min(j <= filledIndex ? 3.8 : 0.95, map[j] + amount * snowKernel[k]));
    }
  }
}

function settleBarFxSnow(map, dt, filledIndex) {
  let previous = map[0];
  for (let i = 0; i < map.length; i++) {
    const h = map[i];
    const next = i + 1 < map.length ? map[i + 1] : h;
    map[i] = Math.max(0, Math.min(i <= filledIndex ? 3.8 : 0.95,
      h + dt * (1.65 * (previous + next - 2 * h) - 0.024 * h)));
    previous = h;
  }
}

// Each fern grows inward from the rim. Two ranks of leaflets meet a curved
// spine and taper into the clear ice.
function frostFern(c, x, y, run, rise, random) {
  const nodes = 5 + Math.floor(random() * 4);
  const bend = rise * (0.22 + random() * 0.35);
  c.lineWidth = 0.65; c.beginPath(); c.moveTo(x, y);
  c.quadraticCurveTo(x + run * 0.42, y + rise * 0.5 + bend, x + run, y + rise); c.stroke();
  c.lineWidth = 0.5; c.beginPath();
  for (let j = 1; j < nodes; j++) {
    const t = j / nodes, u = 1 - t;
    const jointX = x + run * (0.84 * u * t + t * t);
    const jointY = y + rise * t + 2 * u * t * bend;
    for (let side = -1; side <= 1; side += 2) {
      const dx = run * u * (0.12 + random() * 0.16);
      const dy = rise * u * (side < 0 ? -0.62 : 0.88);
      c.moveTo(jointX, jointY); c.lineTo(jointX + dx, jointY + dy);
      if (u > 0.48) {
        c.moveTo(jointX + dx * 0.65, jointY + dy * 0.65);
        c.lineTo(jointX + dx * 1.07, jointY + dy * 0.77);
      }
    }
  }
  c.stroke();
}

function frostSkin(s, pixelsWide, pixelsHigh, radius) {
  const { width: w, height: h, palette: p } = s;
  const skin = bitmap(s.doc, pixelsWide, pixelsHigh), c = skin.getContext('2d');
  let state = Math.imul(pixelsWide, 73856093) ^ Math.imul(pixelsHigh, 19349663) ^ Math.imul(1 + (s.frostVariant ?? 0), 83492791);
  const random = () => ((state = (Math.imul(state, 1664525) + 1013904223) >>> 0) / 4294967296);
  c.setTransform(pixelsWide / w, 0, 0, pixelsHigh / h, 0, 0);
  const ring = s.kind === 'ring', arc = Math.min(w, h) * 5.2 / 14;
  c.save();
  if (ring) {
    c.beginPath(); c.arc(w / 2, h / 2, arc + 1.05, 0, TAU);
    c.arc(w / 2, h / 2, Math.max(0, arc - 1.05), 0, TAU, true); c.clip('evenodd');
  } else { rounded(c, 0, 0, w, h, radius); c.clip(); }
  c.save(); c.translate(w / 2, h / 2); c.transform(w / 2, 0, 0, h / 2, 0, 0);
  const haze = c.createRadialGradient(0, 0, 0, 0, 0, 1.22);
  haze.addColorStop(0, p.hazeCenter); haze.addColorStop(0.46, p.hazeCenter); haze.addColorStop(1, p.hazeEdge);
  c.fillStyle = haze; c.fillRect(-1, -1, 2, 2); c.restore();

  c.fillStyle = p.speck; c.beginPath();
  const grains = Math.min(1200, Math.ceil(w * h / 13));
  for (let i = 0; i < grains; i++) {
    const x = random() * w, inset = random(), y = h * inset * inset * 0.5;
    const py = i % 2 ? h - y : y, r = 0.17 + 0.25 * random();
    c.moveTo(x + r, py); c.arc(x, py, r, 0, TAU);
  }
  c.fill();
  if (!ring) {
    c.strokeStyle = p.fern; c.lineCap = 'round'; c.lineJoin = 'round';
    const leadingEnd = random() < 0.5 ? -1 : 1;
    for (let edge = 0; edge < 2; edge++) {
      const y = edge * h, inward = edge ? -1 : 1;
      for (const side of [-1, 1]) {
        const primary = side === leadingEnd * inward;
        const inset = Math.min(w * 0.08, 1 + random() * 6);
        const run = primary ? 18 + random() * 17 : 6 + random() * 10;
        c.globalAlpha = primary ? 0.62 : 0.38;
        frostFern(c, side > 0 ? inset : w - inset, y, side * Math.min(w * 0.30, run),
          inward * Math.min(h * (primary ? 0.52 : 0.33), 6) * (0.67 + random() * 0.33), random);
      }
      for (let x = 22 + 29 * random(); x < w - 16; x += 43 + 46 * random()) {
        c.globalAlpha = 0.27 + random() * 0.19;
        frostFern(c, x, y, (random() < 0.5 ? -1 : 1) * (9 + 12 * random()),
          inward * Math.min(3.6, h * 0.32) * (0.6 + 0.4 * random()), random);
      }
    }
  }
  c.globalAlpha = 0.74; c.lineWidth = 0.65; c.strokeStyle = p.rim;
  if (ring) { c.beginPath(); c.arc(w / 2, h / 2, arc + 0.73, 0, TAU); }
  else rounded(c, 0.33, 0.33, Math.max(0, w - 0.66), Math.max(0, h - 0.66), Math.max(0, radius - 0.33));
  c.stroke(); c.restore();
  return skin;
}

function prepareBarFxMaterial(s) {
  const { ctx: c, width: w, height: h, palette: p } = s;
  const length = Math.max(4, Math.min(256, Math.ceil(w / 3) + 1));
  const previous = s.bed;
  if (s.theme === 'snow' || s.theme === 'liquid') {
    s.bed = new Float32Array(length);
    s.velocity = s.theme === 'liquid' ? new Float32Array(length) : null;
    for (let i = 0; i < length; i++) {
      const x = i / (length - 1);
      if (previous) s.bed[i] = previous[Math.round(x * (previous.length - 1))];
      else if (s.theme === 'snow') s.bed[i] = (0.65 + 2.5 * noise(x * w / 26 + s.seed)) * (s.value > 0 && x <= s.value ? 1 : 0.30);
      else s.bed[i] = (noise(i / 3 + s.seed) - 0.5) * 1.65;
    }
  }
  s.gradient = materialRamp(c.createLinearGradient(0, 0, Math.max(1, w), 0), p);
  if (s.theme === 'aurora' && s.kind !== 'ring' && s.kind !== 'capsule' && !s.field) {
    s.field = bitmap(s.doc, 64, 8);
    s.fieldCtx = s.field.getContext('2d');
    s.pixels = s.fieldCtx.createImageData(64, 8);
    s.fieldAt = -1;
  }
  if (s.kind === 'ring') {
    const radius = w * 0.37;
    const conic = s.theme === 'aurora' && !!c.createConicGradient;
    s.ringInk = materialRamp(conic ? c.createConicGradient(0, 0, 0)
      : c.createLinearGradient(-radius, -radius, radius, radius), p, conic);
  }
  s.glass = null;
  if (s.theme !== 'snow') s.frostSkin = null;
  if (s.theme === 'liquid' && s.kind !== 'capsule' && s.kind !== 'ring') {
    s.glass = c.createLinearGradient(0, 0, 0, h);
    s.glass.addColorStop(0, p.clearWhite); s.glass.addColorStop(0.12, p.white);
    s.glass.addColorStop(0.25, p.white); s.glass.addColorStop(0.28, p.clearWhite);
    s.glass.addColorStop(1, p.clearWhite);
  }
  if (s.theme === 'snow') {
    const pw = Math.max(1, Math.min(1536, Math.ceil(w * s.dpr))), ph = Math.max(1, Math.ceil(h * s.dpr));
    const radius = s.kind === 'capsule' ? (s.radius ?? p.radius) : s.kind === 'row' ? p.rowRadius : p.radius;
    if (s.frostSkin?.width !== pw || s.frostSkin.height !== ph || s.frostPalette !== p || s.frostRadius !== radius) {
      s.frostSkin = frostSkin(s, pw, ph, radius); s.frostPalette = p; s.frostRadius = radius;
    }
    if (s.snowCap?.crest.length !== length) {
      s.snowCap = { crest: new Float32Array(length), foot: new Float32Array(length),
        relief: new Float32Array(length), rim: new Float32Array(length) };
    }
    s.ridgeLeft = s.kind === 'ring' ? w * 0.26 : 0;
    s.ridgeWidth = w - 2 * s.ridgeLeft;
    for (let i = 0; i < length; i++) {
      const along = s.ridgeWidth * i / (length - 1), x = s.ridgeLeft + along;
      const taper = Math.min(1, along / 3, (s.ridgeWidth - along) / 3);
      s.snowCap.relief[i] = taper * (0.42 + 0.58 * noise(x / 34 + s.seed + 11)) * (s.kind === 'ring' ? 0.33 : 1);
      s.snowCap.rim[i] = iceRimY(s, x);
    }
    const top = s.kind === 'ring' ? iceRimY(s, w / 2) : 0;
    s.snowIce = c.createLinearGradient(0, top - 3, 0, top + 1.35);
    s.snowIce.addColorStop(0, p.driftTop); s.snowIce.addColorStop(0.64, p.driftTop); s.snowIce.addColorStop(1, p.driftBottom);
  } else { s.snowCap = null; s.frostPalette = null; }
}

// Both flake placement and bubble lifecycles reuse the scheduler's particle slots.
function seedBarFxParticle(s, a, spread) {
  const r = Math.random;
  a.phase = r() * TAU; a.freq = 0.65 + r() * 1.6; a.spin = (r() - 0.5) * 0.95;
  a.age = spread ? r() : 0; a.clump = false; a.pop = 0;
  const layer = r();
  a.layer = layer < 0.48 ? 0 : layer < 0.85 ? 1 : 2;
  if (s.theme === 'snow') {
    a.layer = layer < 0.57 ? 0 : layer < 0.95 ? 1 : 2;
    const compact = s.kind === 'ring' ? 0.58 : 1;
    a.size = compact * (a.layer === 0 ? 0.60 + r() * 0.40 : a.layer === 1 ? 1 + r() * 0.54 : 1.57 + r() * 0.64);
    a.speed = compact * (3.2 + r() * 2.5 + a.layer * 2.3);
    a.vy = a.speed * (spread ? 1 : 0.65); a.freq = 0.48 + r() * 0.75;
    a.alpha = 0.28 + r() * 0.19 + a.layer * 0.105;
    a.crystal = a.layer === 2 && r() < 0.22;
    const travel = (s.sky + 1.5) / a.speed;
    a.life = travel * (0.87 + r() * 0.62);
    const progress = spread ? r() * 0.94 : 0;
    a.age = progress * Math.min(travel, a.life * 0.87);
    a.x = s.ridgeLeft + r() * s.ridgeWidth;
    a.y = -(s.sky + a.size) * (1 - progress);
  } else if (s.theme === 'liquid') {
    a.x = r() * s.width * s.value;
    a.y = spread ? r() * s.height : s.height + 1;
    a.size = 0.72 + r() * 1.1; a.speed = 2.3 + r() * 4.5;
    a.alpha = 0.4 + r() * 0.45;
  } else {
    a.life = 0.45 + r() * 1.05;
    a.age *= a.life;
    a.speed = 5 + r() * 19; a.vy = -3 - r() * 14;
    a.size = 0.5 + r() * 0.85;
    a.x = s.theme === 'cyber' ? s.width * s.value : r() * s.width;
    a.y = s.theme === 'cyber' ? r() * s.height : -r() * s.sky * 0.88;
    a.alpha = 0.45 + r() * 0.5;
  }
}

function rounded(c, x, y, w, h, r) {
  c.beginPath();
  c.roundRect(x, y, w, h, Math.min(Math.max(0, r), w / 2, h / 2));
}

function glow(c, sprite, x, y, w, h, alpha) {
  c.save();
  c.globalCompositeOperation = 'lighter';
  c.globalAlpha = alpha;
  c.drawImage(sprite, x - w / 2, y - h / 2, w, h);
  c.restore();
}

function iceRimY(s, x) {
  if (s.kind === 'ring') {
    const r = Math.min(s.width, s.height) * 5.2 / 14, dx = x - s.width / 2;
    return s.height / 2 - Math.sqrt(Math.max(0, r * r - dx * dx)) - 0.7;
  }
  const r = Math.min(s.frostRadius || 0, s.width / 2, s.height / 2);
  const edge = Math.max(0, r - Math.min(x, s.width - x));
  return r - Math.sqrt(Math.max(0, r * r - edge * edge));
}

function traceSnowEdge(c, heights, left, spacing, reverse = false) {
  const last = heights.length - 1, step = reverse ? -1 : 1;
  let i = reverse ? last : 0, x = left + i * spacing, y = heights[i];
  if (reverse) c.lineTo(x, y); else c.moveTo(x, y);
  for (i += step; i >= 0 && i <= last; i += step) {
    const nextX = left + i * spacing, nextY = heights[i];
    c.quadraticCurveTo(x, y, (x + nextX) / 2, (y + nextY) / 2);
    x = nextX; y = nextY;
  }
  c.lineTo(x, y);
}

function drawSnowDrift(s, dt) {
  const { ctx: c, bed, ridgeWidth: w, ridgeLeft: left } = s;
  const { crest, foot, relief, rim } = s.snowCap;
  const last = bed.length - 1, spacing = w / last, fill = s.value * w;
  const cut = s.value > 0 ? Math.floor(s.value * last) : -1;
  settleBarFxSnow(bed, dt, cut);
  for (let i = 0; i <= last; i++) {
    const tail = i > cut && cut >= 0 ? Math.max(0, 1 - (i * spacing - fill) / 4.5) : 0;
    const depth = Math.max(bed[i], tail > 0 ? bed[cut] * tail * tail : 0) * relief[i];
    crest[i] = rim[i] - depth;
    foot[i] = rim[i] + Math.min(s.height * 0.28, Math.min(1, depth) * 0.46 + depth * 0.45);
  }
  c.beginPath(); traceSnowEdge(c, crest, left, spacing); traceSnowEdge(c, foot, left, spacing, true);
  c.closePath(); c.fillStyle = s.snowIce;
  c.globalAlpha = s.linked ? 0.34 : 0.93 * s.atmosphere; c.fill();
  c.lineJoin = 'round'; c.lineWidth = 0.55; c.strokeStyle = s.palette.driftStroke; c.stroke();
}

function drawSnowflakes(s, dt, boost) {
  const { ctx: c, particles, palette: p, ridgeLeft: left, ridgeWidth: w, bed } = s;
  const last = bed.length - 1, cut = s.value > 0 ? Math.floor(last * s.value) : -1;
  const retreat = (s.lastValue - s.value) * w;
  if (retreat > 0 && dt > 0) {
    s.retreat += retreat;
    const count = Math.min(particles.length, 4, Math.floor(s.retreat / 5));
    for (let i = 0; i < count; i++) {
      const a = particles[s.crumbleIndex++ % particles.length];
      a.clump = true; a.crystal = false; a.x = left + s.value * w + Math.random() * Math.min(retreat + 2, 10);
      a.y = iceRimY(s, a.x) + 0.35; a.speed = 2 + Math.random() * 3;
      a.size = 0.85 + Math.random() * 0.65; a.alpha = 0.66; a.age = 0.06; a.life = 0.58;
    }
    s.retreat %= 5;
  }
  const wind = s.wind * 0.42, intensity = s.linked ? 0.49 : s.atmosphere;
  for (let i = 0; i < particles.length; i++) {
    const a = particles[i];
    a.age += dt; a.phase += dt * a.freq;
    if (a.age >= a.life) { seedBarFxParticle(s, a, false); continue; }
    let landing = 1;
    if (a.clump) {
      a.speed += 36 * dt; a.x += dt * 3; a.y += a.speed * dt;
    } else {
      a.x += (wind + Math.sin(a.phase) * (1.7 + a.layer * 0.8)) * dt;
      if (a.x < left) a.x += w;
      if (a.x > left + w) a.x -= w;
      a.vy += (a.speed * (1 + 0.35 * boost) - a.vy) * 2.2 * dt;
      a.y += a.vy * dt;
      const j = Math.max(0, Math.min(last, Math.round((a.x - left) / w * last)));
      const distance = s.snowCap.crest[j] - a.y - a.size * 0.3;
      if (distance <= 0) {
        depositBarFxSnow(bed, j, a.size * (j <= cut ? 0.26 : 0.085), cut);
        seedBarFxParticle(s, a, false); continue;
      }
      landing = Math.min(1, distance / 1.35);
    }
    // Grains fade at birth and expiry. A grain that lands earlier dissolves
    // into the ridge during its final pixels of travel.
    const fade = Math.min(1, a.age / 0.28, (a.life - a.age) / 0.44, landing);
    const alpha = Math.min(s.linked ? 0.35 : 1, a.alpha * intensity * p.flakeScale) * fade;
    if (alpha < 0.012) continue;
    c.globalAlpha = alpha;
    const d = a.size * p.flakeScale * (a.crystal ? 2.6 : 2);
    if (a.crystal) {
      c.save(); c.translate(a.x, a.y); c.rotate(a.phase * a.spin);
      c.drawImage(p.crystal, -d / 2, -d / 2, d, d); c.restore();
    } else c.drawImage(p.flake, a.x - d / 2, a.y - d / 2, d, d);
  }
}

// The scheduler lends these grains from the same pool as the snowfall.
function seedBarFxPuff(s, a, fraction) {
  const compact = s.kind === 'ring' ? 0.32 : s.kind === 'capsule' ? 0.68 : 1;
  const j = Math.round(fraction * (s.bed.length - 1));
  const direction = Math.random() * 2 - 1;
  a.x = s.ridgeLeft + fraction * s.ridgeWidth + direction * 3.5 * compact;
  a.y = s.snowCap.rim[j] - s.bed[j] * s.snowCap.relief[j];
  a.vx = direction * (10 + Math.random() * 18) * compact;
  a.vy = -(9 + Math.random() * 16) * compact;
  a.age = 0; a.life = 0.38 + Math.random() * 0.29;
  a.size = (0.48 + Math.random() * 0.74) * (0.6 + 0.4 * compact);
  const headroom = Math.max(1, s.sky + a.y - a.size * 1.4);
  a.vy = Math.max(a.vy, -Math.sqrt(2 * (s.kind === 'ring' ? 9 : 25) * headroom));
  if ((a.x < 2 && a.vx < 0) || (a.x > s.width - 2 && a.vx > 0)) a.vx *= -0.45;
  a.alpha = 0.55 + Math.random() * 0.32;
}

function drawSnow(s, dt, boost) {
  const { ctx: c, palette: p } = s;
  if (!s.linked) c.globalCompositeOperation = 'source-over';
  if (p.mistBand && s.kind !== 'ring') {
    c.globalAlpha = p.mistOpacity; c.drawImage(p.mistBand, 0, -s.sky, s.width, s.sky);
  }
  c.globalAlpha = (s.kind === 'capsule' ? 0.62 : 0.84) * s.atmosphere;
  c.drawImage(s.frostSkin, 0, 0, s.width, s.height);
  drawSnowDrift(s, dt);
  if (s.still) return;
  drawSnowflakes(s, dt, boost);
  const puffs = s.snow?.puffs;
  if (!puffs?.length) return;
  for (const a of puffs) {
    a.age = Math.min(a.life, a.age + dt); a.x += a.vx * dt; a.y += a.vy * dt;
    a.vy += dt * (s.kind === 'ring' ? 9 : 25);
    const t = a.age / a.life, d = 2.5 * a.size * (1 + 0.35 * t);
    c.globalAlpha = Math.min(s.linked ? 0.35 : 1, a.alpha * s.atmosphere) * Math.min(1, t * 12) * (1 - t) * (1 - 0.28 * t);
    c.drawImage(p.puff, a.x - d / 2, a.y - d / 2, d, d);
  }
}

function drawBubbles(s, dt, energy, lip, fill) {
  const { ctx: c, height: h, palette: p, bed } = s;
  // A rectangle inset by r(1 − 1/√2) fits inside a rounded tube, even when
  // the fill is shorter than its height. Keep the whole sprite inside it.
  const shortSide = Math.min(fill, h);
  const inset = shortSide * 0.5 * (1 - Math.SQRT1_2) + 0.12;
  const maxRadius = Math.min(2.35, shortSide / 2 - inset);
  if (maxRadius < 0.36) return;
  const margin = inset + maxRadius, span = Math.max(0, fill - 2 * margin), last = bed.length - 1;
  for (let i = 0; i < s.particles.length; i++) {
    const a = s.particles[i];
    a.phase += dt * a.freq;
    a.x = (a.x + dt * (3 + 3 * Math.sin(a.phase))) % fill;
    const x = margin + a.x / fill * span;
    const column = Math.min(last, Math.floor(x / fill * last));
    const surface = Math.max(inset, lip + bed[column]);
    let radius = Math.min(a.size, maxRadius, (h - inset - surface) * 0.44);
    if (radius < 0.3) continue;
    a.y = Math.min(h - inset - radius, a.y - dt * a.speed * energy);
    let y = a.y, sprite = p.bubble;
    c.globalAlpha = a.alpha * s.atmosphere;
    if (a.pop > 0 || y - radius <= surface) {
      a.pop += dt;
      if (a.pop >= 0.17) { seedBarFxParticle(s, a, false); continue; }
      const progress = a.pop / 0.17;
      radius = Math.min(maxRadius, 0.8 + 1.55 * progress);
      y = Math.max(inset + radius, Math.min(h - inset - radius, surface));
      sprite = p.burst;
      c.globalAlpha *= 0.9 * (1 - progress);
    }
    c.drawImage(sprite, x - radius, y - radius, 2 * radius, 2 * radius);
  }
}

function drawLiquid(s, dt, boost) {
  const { ctx: c, width: w, height: h, palette: p, bed, velocity } = s;
  const fill = w * s.value;
  // Both walls continue through the clear part of the tube, including at zero.
  c.save(); rounded(c, 0, 0, w, h, h / 2); c.clip();
  c.fillStyle = s.glass; c.globalAlpha = 0.34 * s.atmosphere; c.fillRect(0, 0, w, h);
  c.fillStyle = p.white; c.globalAlpha = 0.19 * s.atmosphere;
  c.fillRect(0, h - Math.min(1.7, h * 0.23), w, Math.min(0.85, h * 0.12));
  rounded(c, 0.5, 0.5, Math.max(0, w - 1), Math.max(0, h - 1), h / 2);
  c.strokeStyle = p.white; c.lineWidth = 0.8; c.globalAlpha = 0.30 * s.atmosphere; c.stroke();
  if (fill < 0.5) { c.restore(); return; }
  const last = bed.length - 1;
  const energy = 1 + boost * 1.35;
  velocity[last] += Math.max(-3, Math.min(3, (s.value - s.lastValue) * s.width)) * 2.7;
  // Symplectic integration. Sample neighbours from the same displacement field
  // before advancing it, so waves travel in both directions without bias.
  for (let i = 0; i <= last; i++) {
    const d = bed[i];
    const neighbours = bed[Math.max(0, i - 1)] + bed[Math.min(last, i + 1)] - 2 * d;
    const drive = (noise(i * 0.15 - s.clock * 1.25 + s.seed) - 0.5) * 26 * energy;
    velocity[i] += (138 * neighbours - 12 * d - 3.5 * velocity[i] + drive) * dt;
  }
  const amplitude = Math.min(2.8, h * 0.18);
  for (let i = 0; i <= last; i++) bed[i] = Math.max(-amplitude, Math.min(amplitude, bed[i] + velocity[i] * dt));
  rounded(c, 0, 0, fill, h, h / 2); c.clip();
  const lip = h * 0.38;
  c.beginPath(); c.moveTo(0, 0); c.lineTo(0, lip + bed[0]);
  for (let i = 1; i <= last; i++) c.lineTo(i / last * fill, lip + bed[i]);
  c.lineTo(fill, 0); c.closePath(); c.fillStyle = p.glow;
  c.globalAlpha = 0.20 * s.atmosphere; c.fill();
  c.beginPath(); c.moveTo(0, lip + bed[0]);
  for (let i = 1; i <= last; i++) c.lineTo(i / last * fill, lip + bed[i]);
  c.strokeStyle = p.white; c.globalAlpha = 0.35 * s.atmosphere; c.lineWidth = 1; c.stroke();
  for (let i = 0; i < 2; i++) {
    const x = ((s.clock * (8 + 3 * i) + s.seed + i * 0.48 * fill) % (fill + 50)) - 25;
    c.save(); c.translate(x, h * 0.58); c.transform(1, 0, -1.4, 1, 0, 0);
    glow(c, p.light, 0, 0, Math.min(52, fill * 0.42), h * 1.65, (0.26 + 0.09 * boost) * s.atmosphere);
    c.restore();
  }
  drawBubbles(s, dt, energy, lip, fill);
  const bevel = Math.min(fill / 2, h * 0.39);
  glow(c, p.light, fill - bevel * 0.55, h * 0.58, bevel * 2.6, h * 1.18, 0.49 * s.atmosphere);
  c.strokeStyle = p.white; c.globalAlpha = 0.35 * s.atmosphere; c.lineWidth = Math.min(1.5, h * 0.22);
  c.beginPath(); c.moveTo(fill - bevel, 0.7);
  c.quadraticCurveTo(fill + bed[last] * 0.60, h * 0.46, fill - bevel * 0.85, h - 0.8); c.stroke();
  c.restore();
}

function drawCyber(s, dt, boost) {
  const { ctx: c, width: w, height: h, palette: p } = s;
  const fill = w * s.value;
  // Neon Flow: one continuous neon tube, no LED cells. A single soft comet
  // glides along the fill; the empty track only keeps three faint HUD ticks.
  c.save(); rounded(c, 0, 0, w, h, h / 2); c.clip();
  c.fillStyle = p.mid;
  for (let q = 1; q < 4; q++) {
    const x = Math.round(w * q / 4);
    if (x <= fill + 2) continue;
    c.globalAlpha = 0.22 * s.atmosphere;
    c.fillRect(x, h * 0.3, 0.8, h * 0.4);
  }
  if (fill > 1) {
    c.save(); c.beginPath(); c.rect(0, 0, fill, h); c.clip();
    // Filament: a thin bright core line that breathes slowly.
    const breath = 0.5 + 0.5 * Math.sin(s.clock * 1.3 + s.seed);
    c.fillStyle = p.white;
    c.globalAlpha = (0.16 + 0.1 * breath + 0.06 * boost) * s.atmosphere;
    c.fillRect(0, Math.max(1, h * 0.32), fill, Math.max(0.6, h * 0.1));
    // Comet: a long soft highlight that traverses the fill (~3.2 s idle).
    const span = Math.max(1, fill);
    const run = (s.clock * 0.31 + s.seed) % 1.35;
    const head = run * (span + span * 0.4) - span * 0.2;
    const tail = Math.max(16, span * 0.32);
    glow(c, p.light, head - tail * 0.35, h / 2, tail, h * 1.5, (0.34 + 0.14 * boost) * s.atmosphere);
    glow(c, p.light, head, h / 2, Math.max(8, tail * 0.28), h * 1.1, (0.32 + 0.12 * boost) * s.atmosphere);
    // Sparse data motes drift slowly inside the tube.
    c.fillStyle = p.white;
    const motes = Math.max(1, Math.floor(fill / 42));
    for (let i = 0; i < motes; i++) {
      const x = (i * 42 + s.clock * 7 + noise(i + s.seed) * 30) % fill;
      const y = h * (0.45 + 0.2 * noise(i * 1.7 + s.seed));
      c.globalAlpha = (0.18 + 0.2 * noise(i * 3.1 + s.clock * 0.2)) * s.atmosphere;
      c.fillRect(x, y, 1.6, 0.7);
    }
    // Glitch only while an AI turn is running, rare and subtle.
    if (boost > 0.5) {
      s.glitchIn -= dt * boost;
      if (s.glitchIn <= 0) {
        s.glitchTime = 0.08; s.glitchIn = 8 + Math.random() * 6;
        s.glitchSlices = 1 + Math.floor(Math.random() * 2);
      }
    } else s.glitchTime = 0;
    if (s.glitchTime > 0) {
      s.glitchTime -= dt;
      for (let i = 0; i < s.glitchSlices; i++) {
        const x = noise(s.glitchIn + i) * fill;
        const y = (i + 0.5) * h / s.glitchSlices;
        const width = Math.min(fill - x, fill * 0.3);
        if (width <= 0) continue;
        const shift = i & 1 ? -1.5 : 1.5;
        c.globalAlpha = 0.45 * s.atmosphere;
        c.drawImage(s.canvas, (s.side + x) * s.dpr, (s.sky + y) * s.dpr, width * s.dpr, s.dpr,
          x + shift, y, width, 1);
        c.fillStyle = p.splitRed; c.fillRect(x + shift, y, 2, 1);
        c.fillStyle = p.splitBlue; c.fillRect(x + width - shift, y, 2, 1);
      }
    }
    c.restore();
  }
  c.restore();
  if (fill > 0.5) {
    glow(c, p.light, fill - 1, h / 2, 9, h + 5, (0.42 + boost * 0.2) * s.atmosphere);
    c.save(); c.globalCompositeOperation = 'lighter';
    for (let i = 0; i < s.particles.length; i++) {
      const a = s.particles[i];
      a.age += dt; if (a.age >= a.life) seedBarFxParticle(s, a, false);
      a.x += a.speed * 0.5 * dt; a.y += a.vy * 0.45 * dt;
      c.globalAlpha = (1 - a.age / a.life) * 0.55 * s.atmosphere;
      c.drawImage(p.spark, a.x - 1.6, a.y - 1.2, 2.6, 2.6);
    }
    c.restore();
  }
  if (s.kind === 'quota') {
    c.strokeStyle = p.mid; c.globalAlpha = 0.5; c.lineWidth = 1;
    c.beginPath(); c.moveTo(-2, 3); c.lineTo(-2, -1); c.lineTo(4, -1);
    c.moveTo(w + 2, h - 3); c.lineTo(w + 2, h + 1); c.lineTo(w - 4, h + 1); c.stroke();
  }
}

function drawAurora(s, dt, boost) {
  const { ctx: c, palette: p, height: h } = s;
  const fill = s.width * s.value;
  if (fill > 0.5) {
    // Aurora Flow: the veil drifts along the bar, folds and flickers visibly.
    // Field refreshes at ~30 fps; time runs ~2.7x faster than the first cut.
    if (s.fieldAt < 0 || s.clock - s.fieldAt >= 0.033) {
      s.fieldAt = s.clock;
      const pixels = s.pixels.data, colors = p.spectrum;
      const t = s.clock * 1.05 + s.seed;
      for (let x = 0; x < 64; x++) {
        const u = x / 63, flow = u * 6.2 - t * 1.15;
        const fold = noise(u * 3.6 - t * 0.55);
        const ridge = 4.6 + 1.9 * Math.sin(flow + 1.8 * fold) + 0.8 * Math.sin(u * 17 - t * 1.6);
        const veil = 2.1 + 1.9 * Math.sin(u * 9.1 - t * 0.9 + fold) + 0.6 * Math.sin(u * 19 + t * 1.3);
        const ray = Math.min(1, noise(x * 1.67 - t * 1.4) * (0.82 + 0.3 * Math.sin(t * 2.3 + x * 0.7)));
        const reach = 1.1 + 4.8 * ray;
        const hue = 0.08 + 0.67 * u + 0.09 * fold + 0.06 * Math.sin(u * 5 - t * 0.7);
        for (let y = 0; y < 8; y++) {
          const distance = y - ridge;
          const shaft = distance < 0 ? Math.max(0, 1 + distance / reach) * ray * ray : 0;
          const light = Math.exp(-Math.abs(distance) * 1.65) * (0.6 + 0.4 * ray) + 0.72 * shaft;
          const silk = Math.exp(-Math.abs(y - veil) * 1.32) * (0.56 + 0.37 * (1 - ray));
          const k = Math.round(255 * Math.min(1, hue + (silk > light * 0.82 ? 0.15 * silk : shaft * 0.12))) * 4;
          const i = (y * 64 + x) * 4;
          pixels[i] = colors[k]; pixels[i + 1] = colors[k + 1]; pixels[i + 2] = colors[k + 2];
          pixels[i + 3] = 255 * Math.min(1, Math.max(light * 1.22, silk * 1.32));
        }
      }
      s.fieldCtx.putImageData(s.pixels, 0, 0);
    }
    const breathe = 0.5 + 0.5 * Math.sin(s.clock * 1.1 + s.seed);
    glow(c, p.bloom, fill / 2, h / 2, fill + 6, h + 6, (0.1 + 0.06 * breathe + 0.08 * boost) * s.atmosphere);
    c.save(); rounded(c, 0, 0, fill, h, 5); c.clip();
    c.globalAlpha = (0.68 + 0.12 * breathe + 0.12 * boost) * s.atmosphere; c.imageSmoothingEnabled = true;
    c.drawImage(s.field, 0, 0, fill, h);
    // A luminous pulse travels left to right (~4.5 s idle), plus a slow drifting sheen.
    const pulse = ((s.clock * 0.22 + s.seed) % 1.25) * (fill + fill * 0.5) - fill * 0.25;
    glow(c, p.light, pulse, h * 0.5, Math.max(14, fill * 0.28), h * 1.2, (0.3 + 0.12 * boost) * s.atmosphere);
    glow(c, p.light, (0.5 + 0.5 * Math.sin(s.clock * 0.9)) * fill, h * 0.55, fill * 0.39, h, 0.16 * s.atmosphere);
    c.restore();
  }
  c.fillStyle = p.white;
  for (let i = 0; i < s.particles.length; i++) {
    const a = s.particles[i];
    a.x = (a.x + dt * a.freq * 1.2) % s.width;
    const twinkle = 0.5 + 0.5 * Math.sin(a.phase + s.clock * a.freq);
    c.globalAlpha = twinkle * a.alpha * s.atmosphere;
    c.fillRect(a.x, a.y, a.size, a.size);
    if (twinkle > 0.88) {
      // A star high in the sky remains a point. Bloom only reaches the first
      // six pixels outside the track, even on a short row bar.
      const radius = Math.min(2.5, 6 + a.y);
      if (radius > 0.5) glow(c, p.light, a.x, a.y, radius * 2, radius * 2, twinkle * 0.32 * s.atmosphere);
    }
  }
}

function drawRing(s) {
  const { ctx: c, palette: p, width: w, height: h } = s;
  if (s.value <= 0) return;
  const r = Math.min(w, h) * 5.2 / 14, end = TAU * s.value;
  c.save(); c.translate(w / 2, h / 2); c.rotate(-Math.PI / 2);
  if (s.theme === 'cyber') {
    c.strokeStyle = p.mid; c.globalAlpha = 0.55; c.lineWidth = 0.7;
    c.globalAlpha = 0.32; c.setLineDash(hudDashes); c.lineDashOffset = -s.clock * 0.9;
    c.beginPath(); c.arc(0, 0, r + 1.9, 0, TAU); c.stroke(); c.setLineDash(solid);
  }
  const rotation = s.theme === 'aurora' ? s.clock * 0.43 : 0;
  c.rotate(rotation);
  c.beginPath(); c.arc(0, 0, r, -rotation, end - rotation);
  c.strokeStyle = p.glow; c.lineCap = 'round';
  c.lineWidth = 4; c.globalAlpha = 0.18; c.stroke();
  c.strokeStyle = s.ringInk;
  c.lineWidth = 2.1; c.globalAlpha = 1; c.stroke(); c.rotate(-rotation);
  if (s.theme === 'liquid') {
    c.strokeStyle = p.white; c.lineWidth = 0.65; c.globalAlpha = 0.82; c.beginPath();
    for (let i = 0; i <= 12; i++) {
      const a = end * i / 12;
      const rr = r - 0.34 + Math.sin(a * 4 - s.clock * 2.5) * 0.48;
      if (i === 0) c.moveTo(rr, 0); else c.lineTo(Math.cos(a) * rr, Math.sin(a) * rr);
    }
    c.stroke();
  }
  const x = Math.cos(end) * r, y = Math.sin(end) * r;
  glow(c, p.light, x, y, 4.4, 4.4, 0.82);
  c.fillStyle = p.white; c.beginPath(); c.arc(x, y, 0.65, 0, TAU); c.fill(); c.restore();
}

function drawCapsule(s, dt, boost) {
  const { ctx: c, palette: p, width: w, height: h } = s;
  if (s.theme === 'snow') {
    if (!s.still) {
      const x = ((s.clock * 0.17 + s.seed) % 1.6) * (w + 18) - 9;
      c.save(); rounded(c, 0, 0, w, h, s.radius); c.clip();
      glow(c, p.light, x, 1, 17, h * 0.40, 0.16 + boost * 0.06); c.restore();
    }
    drawSnow(s, dt, boost); return;
  }
  const breath = 0.5 + 0.5 * Math.sin(s.clock * 2);
  const r = s.radius;
  c.save(); rounded(c, -0.5, -0.5, w + 1, h + 1, r);
  c.strokeStyle = p.glow; c.lineWidth = 3.4; c.globalAlpha = 0.09 + breath * 0.13; c.stroke();
  c.strokeStyle = s.gradient;
  c.lineWidth = 1.05; c.globalAlpha = 0.49 + breath * 0.36; c.stroke();
  if (s.theme === 'cyber') {
    c.strokeStyle = p.white; c.globalAlpha *= 0.55; c.setLineDash(edgeDashes); c.lineDashOffset = -s.clock * 4;
    c.lineWidth = 1; c.stroke();
  }
  c.restore();
  c.save(); rounded(c, 0, 0, w, h, r); c.clip();
  const sweep = ((s.clock * 0.26 + s.seed) % 2.1) * (w + 26) - 13;
  c.save(); c.transform(1, 0, -0.4, 1, sweep, 0);
  glow(c, p.light, 0, h / 2, 19, h * 2.3, 0.27 + boost * 0.16); c.restore();
  if (s.theme === 'liquid') {
    c.beginPath(); c.moveTo(0, h);
    for (let x = 0; x <= w + 3; x += 3) c.lineTo(x, h - 3 + Math.sin(x * 0.09 + s.clock * 1.8) * 1.25);
    c.lineTo(w, h); c.fillStyle = s.gradient; c.globalAlpha = 0.47; c.fill();
  }
  if (s.theme === 'aurora') {
    glow(c, p.bloom, w * (0.5 + 0.5 * Math.sin(s.clock * 0.6)), 0, w * 0.88, 6, 0.47);
    glow(c, p.light, w * (0.5 - 0.5 * Math.sin(s.clock * 0.6)), h, w * 0.7, 5, 0.46);
  }
  c.restore();
}

function drawBarFxMaterial(s, dt, boost) {
  const c = s.ctx;
  c.clearRect(-s.side, -s.sky, s.width + 2 * s.side, s.height + s.sky + s.bottom);
  c.globalCompositeOperation = s.kind === 'capsule' || s.kind === 'ring' ? 'source-over' : 'screen';
  s.clock += dt * (1 + 0.48 * boost);
  if (s.kind === 'ring') {
    drawRing(s);
    if (s.theme === 'snow') drawSnow(s, dt, boost);
  }
  else if (s.kind === 'capsule') drawCapsule(s, dt, boost);
  else if (s.theme === 'snow') drawSnow(s, dt, boost);
  else if (s.theme === 'liquid') drawLiquid(s, dt, boost);
  else if (s.theme === 'cyber') drawCyber(s, dt, boost);
  else drawAurora(s, dt, boost);
  c.globalAlpha = 1;
  c.globalCompositeOperation = 'source-over';
  s.lastValue = s.value;
}
window.NetPulseFxMaterials = Object.freeze({ barFxWind, createBarFxPalette, depositBarFxSnow, settleBarFxSnow, prepareBarFxMaterial, seedBarFxParticle, seedBarFxPuff, drawBarFxMaterial });
})();
