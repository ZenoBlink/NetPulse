(() => {
  'use strict';

  const svgNs = 'http://www.w3.org/2000/svg';
  const controls = {
    pulse: 'M2 12h5l3-7 4 14 3-7h5',
    settings: 'M10.5 3h3l.7 2.3 1.8.8 2.1-1.1 2.1 2.1-1.1 2.1.8 1.8 2.1.6v3l-2.1.7-.8 1.8 1.1 2.1-2.1 2.1-2.1-1.1-1.8.8-.7 2h-3l-.7-2-1.8-.8L6 22l-2.1-2.1L5 17.8 4.2 16 2 15.3v-3l2.2-.6.8-1.8L3.9 7.8 6 5.7l2.1 1.1 1.8-.8z M15 13.5a3 3 0 1 1-6 0 3 3 0 0 1 6 0Z',
    close: 'm6 6 12 12M18 6 6 18',
    route: 'M4 18a2 2 0 1 0 0 .1 M20 6a2 2 0 1 0 0 .1 M6 16h8a3 3 0 0 0 0-6H9a3 3 0 0 1 0-6h7',
    refresh: 'M20 7v5h-5 M4 17v-5h5 M5.5 8a7 7 0 0 1 12-2l2.5 4M4 14l2.5 4a7 7 0 0 0 12-2',
    pause: 'M9 5v14m6-14v14',
    play: 'm8 5 11 7-11 7Z',
    leaf: 'M5 19c3-7 7-10 14-13 M7 16C2 12 8 3 20 4c.6 9-4 15-11 15',
    back: 'm11 6-6 6 6 6 M5 12h14',
    general: 'M4 6h16M4 12h16M4 18h16M8 4v4m8 2v4m-6 2v4',
    sites: 'M4 5h16v14H4zM4 9h16m-12-2h.1M8 13h3m-3 3h8',
    windows: 'M4 5h16v12H4z M7 20h10m-5-3v3 M8 9h5m-5 4h8',
    palette: 'M12 4a8 8 0 1 0 0 16h1.3a1.7 1.7 0 0 0 1.3-2.8c-.9-1 .1-2.2 1.3-2.2H18a2 2 0 0 0 2-2 8 8 0 0 0-8-9Z M8 10h.1M12 8h.1m4 2h.1m-9 4h.1',
    log: 'M6 3h10l3 3v15H6zM15 3v4h4M9 11h7m-7 4h7m-7 3h4',
    plus: 'M12 5v14M5 12h14',
    check: 'm5 12 4 4L19 6',
    pencil: 'm5 15 11-11 4 4L9 19l-5 1zM14 6l4 4',
    trash: 'M4 7h16M6 7l1 13h10l1-13M9 7V4h6v3m-5 3v7m4-7v7',
    clock: 'M12 4a8 8 0 1 0 0 16 8 8 0 0 0 0-16Zm0 3v5l3 2'
  };

  const logos = {
    google: ['#fff', '<path d="M21 12.2c0-.7-.06-1.2-.18-1.8H12v3.3h5c-.2 1-.85 2-1.85 2.65l2.7 2.1c1.8-1.65 3.15-3.65 3.15-6.25Z" fill="#4285f4"/><path d="M12 21c2.5 0 4.5-.83 5.85-2.55l-2.7-2.1c-.74.48-1.83.83-3.15.83-2.42 0-4.47-1.63-5.2-3.83l-2.8 2.15A9 9 0 0 0 12 21Z" fill="#34a853"/><path d="M6.8 13.35a5.4 5.4 0 0 1 0-3.5L4 7.7a9 9 0 0 0 0 7.8Z" fill="#fbbc05"/><path d="M12 6.2c1.4 0 2.63.48 3.6 1.4L18 5.3A8.5 8.5 0 0 0 12 3a9 9 0 0 0-8 4.7l2.8 2.15C7.53 7.65 9.58 6.2 12 6.2Z" fill="#ea4335"/>'],
    antigravity: ['#f2f5ff', '<defs><linearGradient id="g"><stop stop-color="#30ad87"/><stop offset=".52" stop-color="#478bff"/><stop offset="1" stop-color="#9a70ff"/></linearGradient></defs><path d="M4.7 17c2.8-3.8 4-9.4 7.3-10.5 3.3 1.1 4.5 6.7 7.3 10.5" fill="none" stroke="url(#g)" stroke-width="3.2" stroke-linecap="round"/><circle cx="12" cy="16" r="1.5" fill="#5476e3"/>'],
    chatgpt: ['#187963', '<g fill="none" stroke="white" stroke-width="1.25" stroke-linejoin="round"><path d="M12 5c3-2 6.5.1 6.5 3.2 3.2 1.4 3.2 5.1.7 6.9.2 3.5-3 5.6-5.8 4.4-2.7 2-6.5.2-6.6-3.1-3.2-1.4-3.3-5-.7-6.9C5.8 6 9.3 4 12 5Z"/><path d="m12 5-4 2.4v6l4 2.4m6.5-7.6-4.1-2.1-5 3v4.8m9.8 1.2v-4.6l-5-2.9-4.2 2.5m3.4 9.4 4-2.4v-6l-4-2.4m-6.6 7.7 4.1 2.1 5-3v-4.8m-9.8-1.2v4.6l5 2.9 4.2-2.5"/></g>'],
    claude: ['#ad553e', '<path d="m12 3 .7 6.2 3.4-4.9-1.9 5.9L20 7.5l-4.4 4.3 6.1.1-5.9 1.9 5.1 3.5-6-1.7 2.5 5.5-4.2-4.5-.9 5.2-1-5.1-4.1 4.3 2.3-5.4-5.8 1.5 4.8-3.4-5.6-1.8 6-.2-4.2-4.2 5.6 2.5-1.8-5.7 3.1 4.8Z" fill="#fff1e9"/>'],
    grok: ['#20222b', '<path d="M19.6 4.5 9 16.4c-.8-.9-1.3-2-1.3-3.3a5 5 0 0 1 6.9-4.6l1.6-1.8A7 7 0 0 0 5.6 13c0 2.1.9 4 2.4 5.3l1.4 1.3L20 7v-2.5Z" fill="#fff"/><path d="M12 19.9a7 7 0 0 0 8.1-7.5l-2 2.2a5.2 5.2 0 0 1-4.3 3.5Z" fill="#fff"/>'],
    baidu: ['#eef0ff', '<g fill="#293fc1"><ellipse cx="6.1" cy="9.1" rx="1.8" ry="2.4" transform="rotate(-23 6 9)"/><ellipse cx="10" cy="6.7" rx="1.7" ry="2.4" transform="rotate(-10 10 7)"/><ellipse cx="14.4" cy="6.8" rx="1.7" ry="2.3" transform="rotate(12 14 7)"/><ellipse cx="18.1" cy="9.6" rx="1.7" ry="2.3" transform="rotate(26 18 10)"/><path d="M8.5 12.6c1.6-1.2 2.1-2.5 3.6-2.5 1.7 0 2.2 1.3 3.6 2.5 1.4 1.3 3 2.8 2.4 4.5-.6 1.8-2.7 2.2-4 1.5a4.6 4.6 0 0 0-3.8 0c-1.5.7-3.5.2-4.1-1.5-.6-1.7.9-3.2 2.3-4.5Z"/></g><path d="M10 13v3.7H8.7v-2H10m1.6-.1v2h2v-2m1.6-.1v2" stroke="white" stroke-width=".7" fill="none"/>'],
    github: ['#252938', '<path d="M12 4a8 8 0 0 0-2.6 15.6c.4.08.55-.17.55-.39v-1.5c-2.3.5-2.9-1-2.9-1-.37-.92-.91-1.17-.91-1.17-.75-.52.06-.5.06-.5.83.06 1.27.84 1.27.84.74 1.25 1.93.89 2.4.67.08-.52.29-.89.53-1.1-1.88-.21-3.84-.93-3.84-4.16 0-.91.34-1.66.86-2.24-.09-.22-.37-1.07.08-2.22 0 0 .68-.22 2.25.85a8 8 0 0 1 4.1 0c1.57-1.07 2.25-.85 2.25-.85.45 1.15.17 2 .08 2.22.52.58.85 1.33.85 2.24 0 3.24-1.96 3.94-3.85 4.15.3.27.58.76.58 1.53v2.25c0 .22.15.47.56.39A8 8 0 0 0 12 4Z" fill="#fff"/>'],
    youtube: ['#d82035', '<rect x="3.5" y="6.5" width="17" height="11" rx="3.4" fill="#fff"/><path d="m10 9 5 3-5 3Z" fill="#d82035"/>'],
    x: ['#20232b', '<path d="M5 5h3.8L19 19h-3.8Z M18.8 5 5.3 19" stroke="#fff" stroke-width="1.55" stroke-linejoin="round" fill="none"/>'],
    facebook: ['#1768d6', '<path d="M14.6 8.2H16V5.4c-.6-.1-1.5-.3-2.5-.3-2.7 0-4 1.4-4 4.3v1.9H7v2.9h2.5V21h3.1v-6.8h2.7l.5-2.9h-3.2V9.7c0-1 .3-1.5 2-1.5Z" fill="white"/>'],
    netflix: ['#1c1a25', '<path d="M7 4h3.1v15l-3.1.6zm6.9.1H17v15.5l-3.1-.6Z" fill="#b51025"/><path d="M7 4h3.2l6.8 15.6-3.6-.6Z" fill="#ee2540"/>'],
    discord: ['#4e57d7', '<path d="M7 7.2a12 12 0 0 1 3-1l.4 1a10 10 0 0 1 3.2 0l.4-1a12 12 0 0 1 3 1c1.8 2.5 2.4 5 2.4 7.6a12 12 0 0 1-4 2l-.8-1.5 1.2-.6a9.5 9.5 0 0 1-7.6 0l1.2.6-.8 1.5a12 12 0 0 1-4-2c0-2.6.6-5.1 2.4-7.6Z" fill="white"/><g fill="#4e57d7"><ellipse cx="9.4" cy="12.3" rx="1.15" ry="1.45"/><ellipse cx="14.6" cy="12.3" rx="1.15" ry="1.45"/></g>'],
    telegram: ['#1688b8', '<path d="m4.5 11.4 14-5.4c.7-.2 1 .1.8.9l-2.4 11.3c-.1.7-.6.8-1.1.4l-3.7-2.8-1.8 1.7c-.2.2-.4.2-.5-.2l.2-3.2 6.8-6.2-8.5 5.4-3.5-1c-.7-.2-.7-.6-.3-.9Z" fill="white"/>'],
    reddit: ['#d74622', '<g stroke="white" stroke-width="1.3" fill="white"><path d="m12 9 1.1-4 4.3.9" fill="none"/><circle cx="18" cy="6" r="1.15"/><circle cx="5.4" cy="11.4" r="1.4"/><circle cx="18.6" cy="11.4" r="1.4"/><ellipse cx="12" cy="13.6" rx="6.6" ry="4.25"/></g><g fill="#d74622"><circle cx="9.4" cy="13" r="1"/><circle cx="14.6" cy="13" r="1"/><path d="M9.3 15.1c1.5 1.6 3.9 1.6 5.4 0" fill="none" stroke="#d74622" stroke-width=".7" stroke-linecap="round"/></g>'],
    spotify: ['#177849', '<g stroke="#e8ffee" stroke-linecap="round" fill="none"><path d="M5.5 9.1c4-1.4 9.4-1 13.2 1.1" stroke-width="1.9"/><path d="M6.7 12.3c3.7-1.2 7.6-.7 10.7.9" stroke-width="1.65"/><path d="M7.6 15.2c3.1-.8 6-.4 8.5.8" stroke-width="1.45"/></g>'],
    twitch: ['#6943c9', '<path d="M5 4h15v10l-4.4 4.4h-3.1L9 21v-2.6H5Z" fill="white"/><path d="M7.5 6.4H18v6.8l-3.4 3.1h-2.7L10 18v-1.7H7.5Z" fill="#6943c9"/><path d="M12 8.5v4m3.4-4v4" stroke="white" stroke-width="1.25"/>'],
    gemini: ['#263f8c', '<defs><linearGradient id="g" x2="1" y2="1"><stop stop-color="#bda2fc"/><stop offset=".48" stop-color="#85b1ff"/><stop offset="1" stop-color="#d1efff"/></linearGradient></defs><path d="M12 2.9c1.6 5.6 3.4 7.5 9 9.1-5.6 1.6-7.4 3.5-9 9.1-1.6-5.6-3.4-7.5-9-9.1 5.6-1.6 7.4-3.5 9-9.1Z" fill="url(#g)"/>']
  };

  function vector(name) {
    const svg = document.createElementNS(svgNs, 'svg');
    const path = document.createElementNS(svgNs, 'path');
    svg.setAttribute('class', 'glyph');
    svg.setAttribute('viewBox', '0 0 24 24');
    svg.setAttribute('fill', 'none');
    svg.setAttribute('stroke', 'currentColor');
    svg.setAttribute('stroke-width', '1.65');
    svg.setAttribute('stroke-linecap', 'round');
    svg.setAttribute('stroke-linejoin', 'round');
    svg.setAttribute('aria-hidden', 'true');
    path.setAttribute('d', controls[name] || controls.pulse);
    svg.append(path);
    return svg;
  }

  function dataUri(svg) {
    return 'data:image/svg+xml;charset=utf-8,' + encodeURIComponent(svg);
  }

  function escapeXml(value) {
    const entities = { '&': '&amp;', '<': '&lt;', '>': '&gt;', '"': '&quot;', "'": '&apos;' };
    return value.replace(/[&<>"']/g, char => entities[char]);
  }

  const builtins = new Map(Object.entries(logos).map(([id, [background, mark]]) => [
    id, dataUri('<svg xmlns="' + svgNs + '" viewBox="0 0 24 24"><rect width="24" height="24" rx="5.5" fill="' + background + '"/>' + mark + '</svg>')
  ]));

  function site(target, cached) {
    if (target.IsBuiltin && builtins.has(target.Id)) return builtins.get(target.Id);
    if (typeof cached === 'string' && /^data:image\/(?:png|x-icon|jpeg|gif|webp);base64,[A-Za-z0-9+/]+={0,2}$/.test(cached)) return cached;
    const seed = String(target.Id || target.Name || 'NetPulse');
    let hash = 2166136261;
    for (const char of seed) hash = Math.imul(hash ^ char.codePointAt(0), 16777619);
    const hue = (hash >>> 0) % 360;
    const letter = escapeXml(Array.from(String(target.Name || 'N').trim())[0]?.toUpperCase() || 'N');
    return dataUri('<svg xmlns="' + svgNs + '" viewBox="0 0 24 24"><defs><linearGradient id="g" x2="1" y2="1">' +
      '<stop stop-color="hsl(' + hue + ',58%,40%)"/><stop offset="1" stop-color="hsl(' + ((hue + 43) % 360) + ',64%,31%)"/>' +
      '</linearGradient></defs><rect width="24" height="24" rx="5.5" fill="url(#g)"/>' +
      '<text x="12" y="13" dominant-baseline="middle" text-anchor="middle" font-family="Segoe UI,sans-serif" font-size="13" font-weight="700" fill="white">' +
      letter + '</text></svg>');
  }

  const flags = {
    JP: '<rect width="18" height="12" fill="#fff"/><circle cx="9" cy="6" r="3.4" fill="#bc002d"/>',
    US: '<rect width="18" height="12" fill="#fff"/><path d="M0 .85h18M0 4.3h18M0 7.7h18M0 11.15h18" stroke="#b22234" stroke-width="1.7"/><rect width="8" height="6.8" fill="#3c3b6e"/><g fill="#fff"><circle cx="2" cy="1.8" r=".55"/><circle cx="4.2" cy="1.8" r=".55"/><circle cx="6.4" cy="1.8" r=".55"/><circle cx="3.1" cy="3.5" r=".55"/><circle cx="5.3" cy="3.5" r=".55"/><circle cx="2" cy="5.2" r=".55"/><circle cx="4.2" cy="5.2" r=".55"/><circle cx="6.4" cy="5.2" r=".55"/></g>',
    SG: '<rect width="18" height="6" fill="#ef3340"/><rect y="6" width="18" height="6" fill="#fff"/><circle cx="4" cy="3" r="1.9" fill="#fff"/><circle cx="4.7" cy="3" r="1.6" fill="#ef3340"/><g fill="#fff"><circle cx="5.8" cy="2.1" r=".45"/><circle cx="6.7" cy="3" r=".45"/><circle cx="5.8" cy="3.9" r=".45"/></g>',
    HK: '<rect width="18" height="12" fill="#de2910"/><g fill="#fff"><circle cx="9" cy="3.7" r="1.35"/><circle cx="11.2" cy="5.3" r="1.35"/><circle cx="10.4" cy="7.9" r="1.35"/><circle cx="7.6" cy="7.9" r="1.35"/><circle cx="6.8" cy="5.3" r="1.35"/></g><circle cx="9" cy="6" r=".85" fill="#de2910"/>',
    TW: '<rect width="18" height="12" fill="#fe0000"/><rect width="9" height="6.2" fill="#000095"/><circle cx="4.5" cy="3.1" r="1.8" fill="#fff"/>',
    KR: '<rect width="18" height="12" fill="#fff"/><path d="M6.3 6a2.7 2.7 0 0 1 5.4 0Z" fill="#cd2e3a"/><path d="M6.3 6a2.7 2.7 0 0 0 5.4 0Z" fill="#0047a0"/><path d="m2.5 3.3 2-1.7m9 0 2 1.7m-13 5.4 2 1.7m9 0 2-1.7" stroke="#19191c" stroke-width="1"/>',
    CN: '<rect width="18" height="12" fill="#de2910"/><path d="m3.6 1.7.45 1.3h1.35l-1.1.8.42 1.3-1.12-.8-1.12.8.42-1.3-1.1-.8H3.15Z" fill="#ffde00"/><g fill="#ffde00"><circle cx="6.5" cy="1.8" r=".48"/><circle cx="7.4" cy="3" r=".48"/><circle cx="7.3" cy="4.5" r=".48"/><circle cx="6.4" cy="5.6" r=".48"/></g>',
    MO: '<rect width="18" height="12" fill="#00785e"/><circle cx="9" cy="7.1" r="2" fill="#fff"/><circle cx="6.6" cy="7.3" r="1.2" fill="#fff"/><circle cx="11.4" cy="7.3" r="1.2" fill="#fff"/><circle cx="9" cy="3.2" r=".75" fill="#ffd700"/><circle cx="6.9" cy="4" r=".55" fill="#ffd700"/><circle cx="11.1" cy="4" r=".55" fill="#ffd700"/>',
    GB: '<rect width="18" height="12" fill="#012169"/><path d="m0 0 18 12M18 0 0 12" stroke="#fff" stroke-width="2.4"/><path d="m0 0 18 12M18 0 0 12" stroke="#c8102e" stroke-width="1"/><path d="M9 0v12M0 6h18" stroke="#fff" stroke-width="3.4"/><path d="M9 0v12M0 6h18" stroke="#c8102e" stroke-width="1.9"/>',
    AU: '<rect width="18" height="12" fill="#00008b"/><path d="m0 0 9 6M9 0 0 6" stroke="#fff" stroke-width="1.3"/><path d="M4.5 0v6M0 3h9" stroke="#fff" stroke-width="1.8"/><path d="M4.5 0v6M0 3h9" stroke="#c8102e" stroke-width="1"/><g fill="#fff"><circle cx="4.5" cy="9" r="1.1"/><circle cx="13.5" cy="2.8" r=".65"/><circle cx="15.2" cy="5.2" r=".65"/><circle cx="12" cy="5.8" r=".65"/><circle cx="13.5" cy="9.2" r=".75"/></g>',
    NZ: '<rect width="18" height="12" fill="#00247d"/><path d="m0 0 9 6M9 0 0 6" stroke="#fff" stroke-width="1.3"/><path d="M4.5 0v6M0 3h9" stroke="#fff" stroke-width="1.8"/><path d="M4.5 0v6M0 3h9" stroke="#c8102e" stroke-width="1"/><g fill="#cc142b"><circle cx="13.5" cy="2.8" r=".75"/><circle cx="15.2" cy="5.4" r=".75"/><circle cx="12" cy="5.8" r=".75"/><circle cx="13.5" cy="9.2" r=".85"/></g>',
    DE: '<rect width="18" height="4" fill="#141416"/><rect y="4" width="18" height="4" fill="#dd0000"/><rect y="8" width="18" height="4" fill="#ffce00"/>',
    FR: '<rect width="6" height="12" fill="#002395"/><rect x="6" width="6" height="12" fill="#fff"/><rect x="12" width="6" height="12" fill="#ed2939"/>',
    NL: '<rect width="18" height="4" fill="#ae1c28"/><rect y="4" width="18" height="4" fill="#fff"/><rect y="8" width="18" height="4" fill="#21468b"/>',
    LU: '<rect width="18" height="4" fill="#ea141d"/><rect y="4" width="18" height="4" fill="#fff"/><rect y="8" width="18" height="4" fill="#51adda"/>',
    CA: '<rect width="18" height="12" fill="#fff"/><rect width="4.8" height="12" fill="#d80621"/><rect x="13.2" width="4.8" height="12" fill="#d80621"/><path d="M9 3.2 10.1 5.4l1.9-.5-.8 1.9 1.2 1-2.6.2V9.3H8.2V8L5.6 7.8l1.2-1-.8-1.9 1.9.5Z" fill="#d80621"/>',
    CH: '<rect width="18" height="12" fill="#d52b1e"/><path d="M9 2.5v7M5.5 6h7" stroke="#fff" stroke-width="2.4"/>',
    SE: '<rect width="18" height="12" fill="#006aa7"/><path d="M6.2 0v12M0 6h18" stroke="#fecc02" stroke-width="2.5"/>',
    FI: '<rect width="18" height="12" fill="#fff"/><path d="M6.2 0v12M0 6h18" stroke="#003580" stroke-width="2.5"/>',
    NO: '<rect width="18" height="12" fill="#ba0c2f"/><path d="M6.2 0v12M0 6h18" stroke="#fff" stroke-width="3.2"/><path d="M6.2 0v12M0 6h18" stroke="#00205b" stroke-width="1.8"/>',
    DK: '<rect width="18" height="12" fill="#c8102e"/><path d="M6.2 0v12M0 6h18" stroke="#fff" stroke-width="2.4"/>',
    IE: '<rect width="6" height="12" fill="#169b62"/><rect x="6" width="6" height="12" fill="#fff"/><rect x="12" width="6" height="12" fill="#ff883e"/>',
    IT: '<rect width="6" height="12" fill="#009246"/><rect x="6" width="6" height="12" fill="#fff"/><rect x="12" width="6" height="12" fill="#ce2b37"/>',
    ES: '<rect width="18" height="12" fill="#aa151b"/><rect y="3" width="18" height="6" fill="#f1bf00"/>',
    PL: '<rect width="18" height="6" fill="#fff"/><rect y="6" width="18" height="6" fill="#dc143c"/>',
    AT: '<rect width="18" height="4" fill="#ed2939"/><rect y="4" width="18" height="4" fill="#fff"/><rect y="8" width="18" height="4" fill="#ed2939"/>',
    BE: '<rect width="6" height="12" fill="#141416"/><rect x="6" width="6" height="12" fill="#fdda24"/><rect x="12" width="6" height="12" fill="#ef3340"/>',
    RU: '<rect width="18" height="4" fill="#fff"/><rect y="4" width="18" height="4" fill="#0039a6"/><rect y="8" width="18" height="4" fill="#d52b1e"/>',
    UA: '<rect width="18" height="6" fill="#0057b7"/><rect y="6" width="18" height="6" fill="#ffd700"/>',
    TR: '<rect width="18" height="12" fill="#e30a17"/><circle cx="7.2" cy="6" r="2.7" fill="#fff"/><circle cx="8.2" cy="6" r="2.2" fill="#e30a17"/><circle cx="11.2" cy="6" r="1" fill="#fff"/>',
    IN: '<rect width="18" height="4" fill="#ff9933"/><rect y="4" width="18" height="4" fill="#fff"/><rect y="8" width="18" height="4" fill="#138808"/><circle cx="9" cy="6" r="1.3" fill="#000080"/>',
    TH: '<rect width="18" height="12" fill="#a51931"/><rect y="2" width="18" height="8" fill="#fff"/><rect y="4" width="18" height="4" fill="#2d2a4a"/>',
    VN: '<rect width="18" height="12" fill="#da251d"/><path d="m9 2.8.8 2.4h2.5l-2 1.5.75 2.4L9 7.65 6.95 9.1l.75-2.4-2-1.5h2.5Z" fill="#ffcd00"/>',
    MY: '<rect width="18" height="12" fill="#fff"/><path d="M0 .85h18M0 4.3h18M0 7.7h18M0 11.15h18" stroke="#cc0001" stroke-width="1.7"/><rect width="8.6" height="6.8" fill="#010066"/><circle cx="3.5" cy="3.4" r="1.8" fill="#ffcc00"/><circle cx="4.2" cy="3.4" r="1.5" fill="#010066"/><circle cx="5.9" cy="3.4" r="1" fill="#ffcc00"/>',
    ID: '<rect width="18" height="6" fill="#ce1126"/><rect y="6" width="18" height="6" fill="#fff"/>',
    PH: '<rect width="18" height="6" fill="#0038a8"/><rect y="6" width="18" height="6" fill="#ce1126"/><polygon points="0,0 8,6 0,12" fill="#fff"/><circle cx="2.9" cy="6" r="1.4" fill="#fcd116"/>',
    BR: '<rect width="18" height="12" fill="#009b3a"/><polygon points="9,1.5 16,6 9,10.5 2,6" fill="#ffdf00"/><circle cx="9" cy="6" r="2.1" fill="#002776"/>',
    AR: '<rect width="18" height="4" fill="#74acdf"/><rect y="4" width="18" height="4" fill="#fff"/><rect y="8" width="18" height="4" fill="#74acdf"/><circle cx="9" cy="6" r="1.3" fill="#f6b40e"/>',
    MX: '<rect width="6" height="12" fill="#006847"/><rect x="6" width="6" height="12" fill="#fff"/><rect x="12" width="6" height="12" fill="#ce1126"/><circle cx="9" cy="6" r="1.3" fill="#8b5a2b"/>'
  };

  function flag(code) {
    const norm = String(code || '').trim().toUpperCase();
    if (flags[norm]) {
      return dataUri('<svg xmlns="' + svgNs + '" viewBox="0 0 18 12">' + flags[norm] + '</svg>');
    }
    const label = escapeXml(norm.slice(0, 2) || '?');
    const bg = norm === 'T1' ? '#7d4698' : '#316ad5';
    return dataUri('<svg xmlns="' + svgNs + '" viewBox="0 0 18 12"><rect width="18" height="12" fill="' + bg + '"/>' +
      '<text x="9" y="6.6" dominant-baseline="middle" text-anchor="middle" font-family="Segoe UI,sans-serif" font-size="7.5" font-weight="700" fill="#fff">' +
      label + '</text></svg>');
  }

  window.NetPulseIcons = { vector, site, flag, svgNs };
})();
