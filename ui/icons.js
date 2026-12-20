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

  function site(target, cached) {
    if (target.IsBuiltin && /^[a-z0-9-]+$/.test(target.Id)) return 'site-' + target.Id + '.png';
    if (typeof cached === 'string' && /^data:image\/(?:png|x-icon|jpeg|gif|webp);base64,[A-Za-z0-9+/]+={0,2}$/.test(cached)) return cached;
    const letter = escapeXml(Array.from(String(target.Name || 'N').trim())[0]?.toUpperCase() || 'N');
    return dataUri('<svg xmlns="' + svgNs + '" viewBox="0 0 24 24"><rect width="24" height="24" rx="5.5" fill="#3e5ea7"/>' +
      '<text x="12" y="13" dominant-baseline="middle" text-anchor="middle" font-family="Segoe UI,sans-serif" font-size="12" font-weight="700" fill="white">' +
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
