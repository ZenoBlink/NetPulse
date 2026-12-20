(() => {
  'use strict';

  const $ = id => document.getElementById(id);
  const { vector, site, flag } = window.NetPulseIcons;
  const effects = window.NetPulseFx;
  const bridge = window.chrome?.webview;
  const root = document.documentElement;
  const firstSites = new Set(['google', 'chatgpt', 'baidu']);
  const themes = [
    ['aurora', '极光'], ['liquid', '流体'], ['cyber', '赛博'], ['snow', '霜雪'], ['minimal', '极简']
  ];
  const accents = [
    ['blue', '蓝', '#4687f8'], ['emerald', '翡翠', '#24ae7d'], ['amber', '琥珀', '#dd8f2c'],
    ['violet', '紫', '#9270f5'], ['cyan', '青', '#14a8c6'], ['rose', '玫瑰', '#e95880']
  ];
  const tabs = [
    ['general', '常规', 'general'], ['sites', '站点', 'sites'], ['proxy', '代理', 'route'],
    ['windows', '悬浮窗', 'windows'], ['appearance', '外观', 'palette'], ['logs', '日志与维护', 'log']
  ];
  const eventFormat = new Intl.DateTimeFormat('zh-CN', { month: '2-digit', day: '2-digit', hour: '2-digit', minute: '2-digit' });
  const iconCache = new Map();
  const requestedIcons = new Map();
  let activeTab = 'general';
  let state;
  let saveSeq = 0;
  const inFlight = new Map();
  let hiddenRevisionMissed = false;
  let activeForm = null;
  let saveStateTimer = 0;
  let siteToggleSaved = false;
  let sitePending = false;
  let hostVisible = !bridge;
  let paintNotified = false;
  let paintFrame = 0;
  let noticeTimer;
  let deleteId;
  let eventItems = null;
  let incidentItems = null;
  let incidentWarning = '';
  let expandedIncident = null;
  let incidentReport = '';
  let listSeq = 0;
  let reportSeq = 0;

  function el(tag, className, text) {
    const node = document.createElement(tag);
    if (className) node.className = className;
    if (text !== undefined && text !== null) node.textContent = String(text);
    return node;
  }

  function put(node, value) {
    const text = String(value ?? '');
    if (node.textContent !== text) node.textContent = text;
  }

  function send(type, payload) {
    if (bridge) bridge.postMessage({ type, payload: payload || null });
  }

  function assignIcon(container, name) {
    container.replaceChildren(vector(name));
  }

  function button(text, icon, kind, handler) {
    const node = el('button', kind || 'button quiet');
    node.type = 'button';
    if (icon) node.append(vector(icon));
    if (text) node.append(el('span', '', text));
    if (handler) node.addEventListener('click', handler);
    return node;
  }

  function iconButton(label, icon, handler) {
    const node = button('', icon, 'icon-button', handler);
    node.title = label;
    node.setAttribute('aria-label', label);
    return node;
  }

  function timestamp(value, format) {
    const millis = Date.parse(value || '');
    return Number.isFinite(millis) ? format.format(millis) : '';
  }

  function appearance(config) {
    const theme = themes.some(([key]) => config.Theme === key) ? config.Theme : 'aurora';
    root.dataset.theme = root.dataset.barTheme = theme;
    root.dataset.accent = accents.some(([key]) => config.Accent === key) ? config.Accent : 'blue';
    root.dataset.color = root.dataset.colorScheme = config.ColorMode === 'system' ? (state?.systemDark ? 'dark' : 'light') :
      config.ColorMode === 'dark' ? 'dark' : 'light';
    const reduced = String(!!config.ReducedMotion);
    const changed = root.dataset.reduced !== reduced;
    root.dataset.reduced = reduced;
    effects.syncBarFxRoot(root);
    effects.setBarFxBoost(!!state?.busy);
    if (changed) effects.motionChanged();
  }

  function statusText(message, error) {
    const banner = $('notice');
    clearTimeout(noticeTimer);
    put(banner, message);
    banner.dataset.error = String(!!error);
    banner.hidden = false;
    noticeTimer = setTimeout(() => { banner.hidden = true; }, error ? 8200 : 3600);
  }

  function iconFor(target) {
    const entry = iconCache.get(target.Id);
    return site(target, entry?.url === target.Url ? entry.data : null);
  }

  function getIcon(target) {
    const img = el('img', 'site-icon');
    img.alt = '';
    img.width = 22;
    img.height = 22;
    img.dataset.siteId = target.Id;
    img.onerror = () => {
      img.onerror = null;
      img.src = site({ ...target, IsBuiltin: false }, null);
    };
    img.src = iconFor(target);
    if (!target.IsBuiltin && requestedIcons.get(target.Id) !== target.Url) {
      requestedIcons.set(target.Id, target.Url);
      send('iconRequest', { id: target.Id });
    }
    return img;
  }

  function receiveIcon(message) {
    const target = state?.config.Targets.find(entry => entry.Id === message.id);
    if (!target || target.Url !== message.url) return;
    iconCache.set(target.Id, { url: target.Url, data: message.data });
    const src = iconFor(target);
    for (const image of document.querySelectorAll('img[data-site-id]')) {
      if (image.dataset.siteId === target.Id) image.src = src;
    }
  }

  function setSaveState(text, tone = 'idle', revertMs = 0) {
    clearTimeout(saveStateTimer);
    saveStateTimer = 0;
    const node = $('save-state');
    if (!node) return;
    put(node, text);
    node.dataset.tone = tone;
    if (revertMs > 0) {
      saveStateTimer = setTimeout(() => {
        saveStateTimer = 0;
        const current = $('save-state');
        if (current) {
          put(current, '自动保存');
          current.dataset.tone = 'idle';
        }
      }, revertMs);
    }
  }

  function pruneStaleInFlight(maxAgeMs = 4000) {
    const now = Date.now();
    let pruned = false;
    for (const [seq, entry] of inFlight.entries()) {
      if (!entry || now - entry.sentAt > maxAgeMs) {
        inFlight.delete(seq);
        pruned = true;
      }
    }
    if (pruned && inFlight.size === 0) {
      const node = $('save-state');
      if (node && node.textContent === '保存中…') setSaveState('自动保存', 'idle');
    }
  }

  function flushActiveForm(explicit = false) {
    if (!activeForm) return;
    if (explicit || activeForm.hasPending()) activeForm.flush(explicit);
  }

  function chooseTab(id, focus) {
    if (id === activeTab) return;
    flushActiveForm(false);
    activeForm?.clearTimer();
    activeForm = null;
    activeTab = id;
    $('settings-scroll').scrollTop = 0;
    renderSettings();
    if (focus) $('tab-' + id).focus();
    if (id === 'logs') {
      send('events');
      refreshIncidents();
    }
  }

  function buildTabs() {
    const nav = $('settings-tabs');
    for (const [id, label, icon] of tabs) {
      const item = button(label, icon, 'nav-tab', () => chooseTab(id, false));
      item.id = 'tab-' + id;
      item.setAttribute('role', 'tab');
      item.setAttribute('aria-controls', 'settings-pane');
      nav.append(item);
    }
    nav.addEventListener('keydown', event => {
      const current = tabs.findIndex(([id]) => id === activeTab);
      let next;
      if (event.key === 'ArrowUp' || event.key === 'ArrowLeft') next = (current + tabs.length - 1) % tabs.length;
      else if (event.key === 'ArrowDown' || event.key === 'ArrowRight') next = (current + 1) % tabs.length;
      else if (event.key === 'Home') next = 0;
      else if (event.key === 'End') next = tabs.length - 1;
      else return;
      event.preventDefault();
      chooseTab(tabs[next][0], true);
    });
  }

  function card(title, note) {
    const section = el('section', 'config-card');
    if (title) section.append(el('h2', 'card-heading', title));
    if (note) section.append(el('p', 'card-note', note));
    return section;
  }

  function field(label, name, value, options = {}) {
    const wrap = el('label', 'field' + (options.wide ? ' span-all' : ''));
    const caption = el('span', '', label);
    let input;
    if (options.items) {
      input = el('select');
      for (const [key, text] of options.items) {
        const option = el('option', '', text);
        option.value = key;
        input.append(option);
      }
    } else {
      input = el('input');
      input.type = options.type || 'text';
      input.autocomplete = 'off';
      if (options.min != null) input.min = options.min;
      if (options.max != null) input.max = options.max;
      if (options.step != null) input.step = options.step;
      if (options.length) input.maxLength = options.length;
      if (options.placeholder) input.placeholder = options.placeholder;
    }
    if (options.numeric) input.dataset.numeric = 'true';
    input.name = name;
    input.value = value ?? '';
    input.required = !!options.required;
    wrap.append(caption, input);
    if (options.hint) wrap.append(el('small', '', options.hint));
    return wrap;
  }

  function checkbox(name, checked, label) {
    const click = el('span', 'switch');
    const input = el('input');
    input.type = 'checkbox';
    input.name = name;
    input.checked = !!checked;
    if (label) input.setAttribute('aria-label', label);
    input.setAttribute('role', 'switch');
    const visual = el('i');
    visual.setAttribute('aria-hidden', 'true');
    click.append(input, visual);
    return click;
  }

  function switchField(label, name, checked, note) {
    const wrap = el('label', 'switch-field');
    const copy = el('span', 'switch-copy');
    copy.append(el('strong', '', label));
    if (note) copy.append(el('small', '', note));
    wrap.append(copy, checkbox(name, checked));
    return wrap;
  }

  function fields(...children) {
    const grid = el('div', 'form-grid');
    grid.append(...children);
    return grid;
  }

  function number(label, name, value, min, max) {
    return field(label, name, value, { type: 'number', numeric: true, min, max, required: true });
  }

  function collect(form, fallback) {
    const config = {};
    for (const input of form.elements) {
      if (!input.name) continue;
      if (input.disabled) {
        if (fallback) config[input.name] = fallback[input.name];
        continue;
      }
      config[input.name] = input.type === 'checkbox' ? input.checked :
        input.dataset.numeric === 'true' ? Number(input.value) : input.value;
    }
    return config;
  }

  function validProxyUrl(value) {
    const text = String(value ?? '').trim();
    if (!text || text.length > 2048 || /[\u0000-\u001f\u007f]/.test(text)) return false;
    const match = /^(https?|socks5?):\/\/(.+)$/i.exec(text);
    if (!match) return false;
    if (match[2].includes('@')) return false;
    let url;
    try { url = new URL('http://' + match[2]); } catch { return false; }
    if (!url.hostname || url.username || url.password) return false;
    if (url.port !== '') {
      const port = Number(url.port);
      if (!Number.isInteger(port) || port < 1 || port > 65535) return false;
    }
    return true;
  }

  function validateSection(form, section) {
    for (const input of form.elements) {
      if (!input.name || input.disabled) continue;
      if (input.type === 'number') {
        const raw = input.value.trim();
        const num = Number(raw);
        const min = input.min !== '' ? Number(input.min) : -Infinity;
        const max = input.max !== '' ? Number(input.max) : Infinity;
        if (!raw || !Number.isFinite(num) || !Number.isInteger(num) || num < min || num > max) {
          return {
            ok: false,
            target: input,
            message: '请输入 ' + input.min + '–' + input.max + ' 之间的整数'
          };
        }
      } else if (input.type === 'range') {
        const num = Number(input.value);
        const min = input.min !== '' ? Number(input.min) : -Infinity;
        const max = input.max !== '' ? Number(input.max) : Infinity;
        if (!Number.isFinite(num) || num < min || num > max) {
          return { ok: false, target: input, message: '数值超出有效范围' };
        }
      }
    }
    if (section === 'proxy') {
      const fields = collect(form, state.config);
      if (fields.ProxyMode === 'custom') {
        const url = String(fields.CustomProxyUrl ?? '').trim();
        const target = form.elements.namedItem('CustomProxyUrl');
        if (!url) return { ok: false, target, message: '请填写代理地址后自动保存', incomplete: true };
        if (!validProxyUrl(url)) return { ok: false, target, message: '请输入有效的 HTTP、HTTPS 或 SOCKS5 无凭据代理地址' };
      }
    }
    return { ok: true };
  }

  function sameFields(a, b) {
    for (const key of Object.keys(a)) {
      const av = a[key];
      const bv = b[key];
      if (typeof av === 'boolean' || typeof bv === 'boolean') {
        if (Boolean(av) !== Boolean(bv)) return false;
      } else if (typeof av === 'number' || typeof bv === 'number') {
        if (!Number.isFinite(Number(av)) || !Number.isFinite(Number(bv)) || Math.abs(Number(av) - Number(bv)) >= 1e-6) return false;
      } else if (String(av ?? '').trim() !== String(bv ?? '').trim()) {
        return false;
      }
    }
    return true;
  }

  function settingsForm(section) {
    const form = el('form', 'config-form view-pane');
    let debounceTimer = 0;
    let lastSent = null;
    let invalid = false;

    const clearTimer = () => {
      clearTimeout(debounceTimer);
      debounceTimer = 0;
    };

    const commit = (explicit = false) => {
      clearTimer();
      const check = validateSection(form, section);
      if (!check.ok) {
        invalid = true;
        setSaveState(check.message, check.incomplete ? 'warn' : 'error');
        if (explicit && check.target && !check.target.disabled) check.target.focus();
        return false;
      }
      invalid = false;
      const fields = collect(form, state.config);
      const baseline = lastSent || state.config;
      if (sameFields(fields, baseline)) {
        if (explicit) setSaveState('已自动保存', 'saved', 1800);
        return false;
      }
      const seq = ++saveSeq;
      lastSent = fields;
      inFlight.set(seq, { section, sentAt: Date.now() });
      setSaveState('保存中…', 'idle');
      send('saveSettings', { section, seq, fields });
      return true;
    };

    const schedule = delay => {
      clearTimer();
      const check = validateSection(form, section);
      if (!check.ok) {
        invalid = true;
        setSaveState(check.message, check.incomplete ? 'warn' : 'error');
      } else {
        invalid = false;
        setSaveState('待保存…', 'idle');
      }
      debounceTimer = setTimeout(() => {
        debounceTimer = 0;
        commit(false);
      }, delay);
    };

    form.addEventListener('submit', event => {
      event.preventDefault();
      commit(true);
    });
    form.addEventListener('input', event => {
      if (section === 'appearance') appearance(collect(form, state.config));
      const target = event.target;
      if (!target || !target.name) return;
      if (target.type === 'range') schedule(180);
      else if (target.type === 'text' || target.type === 'number' || target.type === 'url') schedule(450);
    });
    form.addEventListener('change', event => {
      if (section === 'appearance') appearance(collect(form, state.config));
      const target = event.target;
      if (section === 'proxy' && target && target.name === 'ProxyMode' && target.value === 'custom') {
        const urlInput = form.elements.namedItem('CustomProxyUrl');
        if (urlInput && !urlInput.value.trim()) {
          commit(false);
          urlInput.focus();
          return;
        }
      }
      commit(false);
    });
    form.addEventListener('focusout', () => {
      if (debounceTimer) commit(false);
    });

    activeForm = {
      section,
      form,
      hasPending: () => !!debounceTimer,
      hasInvalid: () => invalid,
      flush: explicit => commit(!!explicit),
      clearTimer,
      resetBaseline: () => { lastSent = null; }
    };
    return form;
  }

  function general(config) {
    const form = settingsForm('general');
    const timing = card('检测策略');
    timing.append(fields(
      field('闲时检测间隔', 'IntervalSeconds', config.IntervalSeconds, {
        items: [5, 10, 15, 30, 60, 120, 300].map(n => [n, n >= 120 ? n / 60 + ' 分钟' : n + ' 秒']), numeric: true
      }),
      field('展开详情时检测间隔', 'ActiveIntervalSeconds', config.ActiveIntervalSeconds, {
        items: [[0, '连续检测（测完即测）'], [2, '2 秒'], [3, '3 秒'], [5, '5 秒'], [10, '10 秒'], [-1, '跟随闲时间隔']], numeric: true
      }),
      number('慢连接阈值（ms）', 'SlowLatencyMs', config.SlowLatencyMs, 100, 15000),
      number('唤醒宽限（秒）', 'WakeGraceSeconds', config.WakeGraceSeconds, 0, 120)
    ));
    const launch = card('开机行为');
    launch.append(switchField('开机后在托盘启动', 'AutoStart', config.AutoStart, '启动时直接显示托盘和已启用的悬浮窗。'));
    const warn = el('p', 'inline-warning', '任务管理器当前已禁用 NetPulse 自启动。');
    warn.id = 'startup-disabled-warn';
    warn.hidden = !state.startup?.DisabledInTaskManager;
    launch.append(warn);
    form.append(timing, launch);
    return form;
  }

  function siteLine(target, editable) {
    const row = el('div', 'site-config-row');
    const label = el('div', 'site-config-label');
    label.append(el('strong', '', target.Name), el('small', '', target.Method + ' · ' +
      (target.Channel === 'proxy' ? '代理' : '直连') + (editable ? ' · ' + target.Url : '')));
    const sw = checkbox('', target.Enabled, '启用 ' + target.Name);
    const input = sw.firstElementChild;
    input.dataset.focusId = target.Id;
    input.addEventListener('change', () => {
      siteToggleSaved = true;
      setSaveState('保存中…', 'idle');
      send('targetEnabled', { id: target.Id, enabled: input.checked });
    });
    row.append(getIcon(target), label);
    if (editable) {
      const actions = el('div', 'site-actions');
      actions.append(
        iconButton('刷新 ' + target.Name + ' 的图标', 'refresh', () => send('iconRefresh', { id: target.Id })),
        iconButton('编辑 ' + target.Name, 'pencil', () => openSiteDialog(target)),
        iconButton('删除 ' + target.Name, 'trash', () => confirmDelete(target))
      );
      row.append(actions);
    } else {
      row.append(iconButton('编辑 ' + target.Name, 'pencil', () => openSiteDialog(target)));
    }
    row.append(sw);
    return row;
  }

  function sites(config) {
    const stack = el('div', 'pane-stack');
    const builtin = card('默认站点');
    const preset = card('可选预设');
    const presetGrid = el('div', 'presets');
    const custom = card('自定义站点');
    const customItems = config.Targets.filter(target => !target.IsBuiltin);
    for (const target of config.Targets.filter(item => item.IsBuiltin)) {
      if (firstSites.has(target.Id)) builtin.append(siteLine(target, false));
      else {
        const option = button('', '', 'preset', () => {
          siteToggleSaved = true;
          setSaveState('保存中…', 'idle');
          send('targetEnabled', { id: target.Id, enabled: !target.Enabled });
        });
        option.setAttribute('aria-pressed', String(target.Enabled));
        option.dataset.focusId = target.Id;
        option.append(getIcon(target), el('span', '', target.Name), vector(target.Enabled ? 'check' : 'plus'));
        const group = el('div', 'site-config-row');
        option.style.flex = '1';
        group.append(option, iconButton('编辑 ' + target.Name, 'pencil', () => openSiteDialog(target)));
        presetGrid.append(group);
      }
    }
    preset.append(presetGrid);
    for (const target of customItems) custom.append(siteLine(target, true));
    if (!customItems.length) custom.append(el('p', 'card-note', '可为站点选择检测通道、自定义 HTTP 状态码和超时时间。'));
    const add = button('添加站点', 'plus', 'button quiet', () => openSiteDialog(null));
    add.id = 'site-add';
    custom.append(add);
    stack.append(builtin, preset, custom);
    return stack;
  }

  function openSiteDialog(target) {
    const dialog = $('site-dialog');
    const values = target || { Id: '', Name: '', Url: '', Method: 'HEAD', Channel: 'proxy', ValidStatusCodes: '200,204,301,302', TimeoutMs: 5000, Enabled: true };
    dialog.dataset.targetId = values.Id;
    put($('site-dialog-title'), values.IsBuiltin ? values.Name : target ? '编辑站点' : '添加自定义站点');
    const controls = $('site-fields');
    controls.replaceChildren();
    if (!values.IsBuiltin) controls.append(fields(
      field('显示名称', 'name', values.Name, { length: 80, required: true, wide: true }),
      field('探测地址', 'url', values.Url, { type: 'url', length: 2048, required: true, wide: true, placeholder: 'https://example.com/' }),
      field('HTTP 方法', 'method', values.Method, { items: [['HEAD', 'HEAD'], ['GET', 'GET']] }),
      field('检测通道', 'channel', values.Channel, { items: [['proxy', '代理'], ['direct', '直连']] }),
      field('有效 HTTP 状态码', 'codes', values.ValidStatusCodes, { length: 200, required: true, hint: '用英文逗号分隔。' }),
      number('超时（ms）', 'timeout', values.TimeoutMs, 500, 15000)
    ));
    controls.append(switchField('启用检测', 'enabled', values.Enabled),
      switchField('计入整体状态', 'includeInOverall', values.IncludeInOverall !== false,
        '关闭后仍显示本站结果。若所有启用的站点都关闭此项，整体状态按全部站点计算。'));
    $('site-error').hidden = true;
    $('site-save').disabled = false;
    sitePending = false;
    dialog.showModal();
    $('site-form').elements.namedItem(values.IsBuiltin ? 'enabled' : 'name').focus();
  }

  function confirmDelete(target) {
    deleteId = target.Id;
    put($('confirm-detail'), '删除「' + target.Name + '」及其图标缓存？');
    $('confirm-dialog').showModal();
  }

  function networkFacts() {
    const snapshot = state.snapshot?.Proxy;
    const list = el('dl', 'network-facts');
    if (!snapshot) {
      list.append(el('dt', '', '检测状态'), el('dd', '', '等待检测'));
      return list;
    }
    const listening = snapshot.PrimaryListening === true ? '监听中' :
      snapshot.PrimaryListening === false ? '未监听' : '未判定';
    const lines = [
      ['Windows 代理', snapshot.SystemEndpoint || (snapshot.AutoConfigEnabled || snapshot.AutoDetectEnabled ? '自动配置' : '未启用')]
    ];
    if (snapshot.ProxyBridgeRunning || snapshot.ProxyBridgeProfile) {
      const pbState = snapshot.ProxyBridgeRunning ? '运行中' : '未运行';
      const pbParts = [pbState, snapshot.ProxyBridgeProfile, snapshot.ProxyBridgeEndpoint,
        snapshot.ProxyBridgeRuleCount > 0 ? snapshot.ProxyBridgeRuleCount + ' 条规则' : ''].filter(Boolean);
      lines.push(['ProxyBridge', pbParts.join(' · ')]);
    }
    const sourceLabel = snapshot.PrimarySource === 'proxybridge' ? 'ProxyBridge' :
      snapshot.PrimarySource === 'system' ? '系统代理' :
      snapshot.PrimarySource === 'tun' ? 'TUN 虚拟网卡' :
      snapshot.PrimarySource === 'custom' ? '自定义' : snapshot.PrimarySource === 'direct' ? '直连' : '';
    lines.push(['代理入口', snapshot.PrimarySource === 'tun'
      ? ['TUN 虚拟网卡', snapshot.TunInterfaceName, snapshot.TunAddress, '活动'].filter(Boolean).join(' · ')
      : snapshot.PrimaryEndpoint
        ? [sourceLabel, snapshot.PrimaryEndpoint, listening].filter(Boolean).join(' · ')
        : (snapshot.Mode === 'direct' ? '全部直连' : '无可用入口')]);
    if (snapshot.ClientName) lines.push([snapshot.PrimarySource === 'tun' ? '代理客户端' : '监听进程', snapshot.ClientName + (snapshot.PrimaryProcessId ? ' · PID ' + snapshot.PrimaryProcessId : '')]);
    if (snapshot.NodeName) lines.push(['控制器选择', snapshot.NodeName]);
    if (state.config.DetectProxyRegion !== false && snapshot.Mode !== 'direct' && snapshot.EgressCountryCode) {
      const wrap = el('span', 'region-fact');
      const img = el('img', 'region-flag');
      img.alt = '';
      img.width = 18;
      img.height = 12;
      img.src = flag(snapshot.EgressCountryCode);
      const name = snapshot.EgressCountryName || snapshot.EgressCountryCode;
      const meta = snapshot.EgressColo ? snapshot.EgressCountryCode + ' · ' + snapshot.EgressColo : snapshot.EgressCountryCode;
      wrap.append(img, el('span', '', name === snapshot.EgressCountryCode ? meta : name + ' (' + meta + ')'));
      lines.push(['出口地区', wrap]);
    }
    for (const [name, value] of lines) {
      const dd = el('dd');
      if (value instanceof Node) dd.append(value);
      else dd.textContent = String(value);
      list.append(el('dt', '', name), dd);
    }
    return list;
  }

  function proxy(config) {
    const form = settingsForm('proxy');
    const primary = card('代理设置');
    const mode = field('代理模式', 'ProxyMode', config.ProxyMode, { items: [
      ['auto', '智能自动（系统代理 / ProxyBridge / TUN）'],
      ['proxybridge', '跟随 ProxyBridge 活动配置'],
      ['system', '仅跟随 Windows 系统代理'],
      ['custom', '自定义代理'],
      ['direct', '全部直连']
    ] });
    const address = field('代理地址', 'CustomProxyUrl', config.CustomProxyUrl, {
      wide: true, length: 2048, placeholder: 'http://127.0.0.1:7890', hint: '支持 HTTP、HTTPS 和 SOCKS5 无凭据地址。'
    });
    primary.append(fields(mode, address));
    primary.append(switchField('读取本机节点名称', 'DetectClientNodeName', config.DetectClientNodeName,
      '通过已检测到的 Clash / mihomo 本地无鉴权控制器读取当前选择。'));
    primary.append(switchField('查询代理出口地区', 'DetectProxyRegion', config.DetectProxyRegion !== false,
      '通过当前代理低频查询出口国家或地区，并在详情与状态中显示小国旗。'));
    const facts = card('当前识别');
    facts.id = 'network-card';
    facts.append(networkFacts());
    const toggle = () => {
      const custom = mode.querySelector('select').value === 'custom';
      address.hidden = !custom;
      address.querySelector('input').required = custom;
      address.querySelector('input').disabled = !custom;
    };
    mode.addEventListener('change', toggle);
    toggle();
    form.append(primary, facts);
    return form;
  }

  function windows(config) {
    const form = settingsForm('windows');
    const orb = card('悬浮窗与任务栏');
    const reset = $('orb-reset-control').content.firstElementChild.cloneNode(true);
    reset.addEventListener('click', () => send('resetOrb'));
    orb.append(switchField('显示悬浮窗', 'OrbEnabled', config.OrbEnabled));
    const placement = field('展示位置', 'OrbPlacement', config.OrbPlacement, {
      items: [['taskbar', '任务栏嵌入（托盘左侧）'], ['floating', '桌面悬浮窗']]
    });
    const opacity = field('不透明度', 'OrbOpacity', config.OrbOpacity, { type: 'range', numeric: true, min: .2, max: 1, step: .01 });
    opacity.append(el('small', '', Math.round(config.OrbOpacity * 100) + '%'));
    opacity.addEventListener('input', () => put(opacity.lastElementChild, Math.round(Number(opacity.querySelector('input').value) * 100) + '%'));
    const floatingOnly = [
      fields(field('形状', 'OrbShape', config.OrbShape, { items: [['orb', '圆球'], ['capsule', '胶囊']] }),
        number('收起延迟（ms）', 'OrbAutoHideDelayMs', config.OrbAutoHideDelayMs, 0, 10000)),
      switchField('靠边后自动收起', 'OrbAutoHideEdge', config.OrbAutoHideEdge),
      switchField('锁定位置', 'OrbLockPosition', config.OrbLockPosition)
    ];
    orb.append(fields(placement, opacity), switchField('全屏时隐藏', 'OrbHideOnFullscreen', config.OrbHideOnFullscreen),
      ...floatingOnly, reset);
    const mode = placement.querySelector('select');
    const toggle = () => {
      const taskbar = mode.value === 'taskbar';
      for (const group of floatingOnly) {
        group.hidden = taskbar;
        for (const input of group.querySelectorAll('input, select')) input.disabled = taskbar;
      }
      reset.hidden = reset.disabled = taskbar;
    };
    mode.addEventListener('change', toggle);
    toggle();
    form.append(orb);
    return form;
  }

  function hiddenField(name, value) {
    const input = el('input');
    input.type = 'hidden';
    input.name = name;
    input.value = value;
    return input;
  }

  function previewTrack(fillPercent, tone, theme) {
    const minimal = theme === 'minimal';
    const track = el('span', minimal ? 'bar-theme-minimal-track' : 'progress-track');
    const fill = el('span', minimal ? 'bar-theme-minimal-fill' : 'progress-fill');
    if (theme && !minimal) track.dataset.barfxPreview = theme;
    if (tone) fill.classList.add('tone-' + tone);
    fill.style.setProperty('--fill-w', fillPercent + '%');
    track.setAttribute('aria-hidden', 'true');
    track.append(fill);
    return track;
  }

  function optionsGroup(list, initial, key) {
    const isTheme = key === 'Theme';
    const group = el('div', isTheme ? 'bar-theme-picker' : 'accent-options');
    group.setAttribute('role', 'group');
    group.setAttribute('aria-label', isTheme ? '主题材质' : '强调色');
    const stored = hiddenField(key, initial);
    group.append(stored);
    for (const [id, name, shade] of list) {
      const item = button('', '', isTheme ? 'bar-theme-card' : 'accent-option');
      item.setAttribute('aria-pressed', String(id === initial));
      item.dataset.focusId = key + '-' + id;
      if (isTheme) {
        item.dataset.barTheme = id;
        if (id === 'minimal') item.classList.add('bar-theme-card--minimal');
        const check = el('span', 'bar-theme-check');
        check.setAttribute('aria-hidden', 'true');
        check.append(vector('check'));
        item.append(el('span', 'bar-theme-name', name), previewTrack(72, null, id), check);
      } else {
        const swatch = el('span', 'accent-chip');
        swatch.style.setProperty('--swatch', shade);
        swatch.setAttribute('aria-hidden', 'true');
        item.append(swatch, el('span', '', name));
      }
      item.addEventListener('click', () => {
        stored.value = id;
        for (const sibling of group.querySelectorAll('button')) sibling.setAttribute('aria-pressed', String(sibling === item));
        stored.dispatchEvent(new Event('change', { bubbles: true }));
      });
      group.append(item);
    }
    return group;
  }

  function styleSettings(config) {
    const form = settingsForm('appearance');
    const theme = card('材质');
    theme.append(optionsGroup(themes, config.Theme, 'Theme'));
    const accent = card('强调色');
    accent.append(optionsGroup(accents, config.Accent, 'Accent'));
    const display = card('颜色和动画');
    display.append(fields(field('颜色模式', 'ColorMode', config.ColorMode,
      { items: [['system', '跟随系统'], ['light', '浅色'], ['dark', '深色']] })),
      switchField('减少动态效果', 'ReducedMotion', config.ReducedMotion));
    const preview = card('状态预览');
    const sample = el('div', 'preview-states');
    for (const [label, tone, percent] of [['正常', null, 78], ['波动', 'warn', 56], ['异常', 'danger', 32]]) {
      const row = el('div', 'preview-state');
      row.append(el('span', '', label), previewTrack(percent, tone));
      sample.append(row);
    }
    preview.append(sample);
    form.append(theme, accent, display, preview);
    return form;
  }

  function renderEvents() {
    const target = $('events-list');
    if (!target) return;
    target.replaceChildren();
    if (!eventItems?.length) {
      target.append(el('li', 'card-note', eventItems ? '暂无事件。' : '正在读取事件日志…'));
      return;
    }
    for (const item of eventItems) {
      const row = el('li', 'event-item');
      row.dataset.level = item.Level;
      const time = el('time', '', timestamp(item.TimeUtcIso, eventFormat));
      time.dateTime = item.TimeUtcIso;
      const contents = el('div');
      contents.append(el('strong', '', item.Title));
      if (item.Detail) contents.append(el('p', '', item.Detail));
      row.append(time, contents);
      target.append(row);
    }
  }

  function refreshIncidents() {
    if (hostVisible && activeTab === 'logs') send('incidentsList', { seq: ++listSeq });
  }

  function readExpanded() {
    if (expandedIncident) send('incidentDetail', { id: expandedIncident, seq: ++reportSeq });
  }

  function duration(ms) {
    const seconds = Math.floor(ms / 1000);
    if (seconds < 1) return '< 1 秒';
    const hours = Math.floor(seconds / 3600);
    const minutes = Math.floor(seconds / 60) % 60;
    return (hours ? hours + ' 小时 ' : '') + (minutes ? minutes + ' 分 ' : '') + seconds % 60 + ' 秒';
  }

  function renderIncidents() {
    const list = $('incident-list');
    if (!list) return;
    const focused = document.activeElement?.dataset.incident;
    const previousScroll = list.scrollTop;
    list.replaceChildren();
    if (incidentWarning) list.append(el('p', 'inline-warning', incidentWarning));
    if (!incidentItems?.length) {
      if (!incidentWarning) list.append(el('p', 'card-note', incidentItems ? '暂无故障记录。' : '正在读取故障记录…'));
      return;
    }
    const labels = { Open: '持续中', Recovering: '恢复确认中', Closed: '已恢复', Interrupted: '观测中断' };
    for (const item of incidentItems) {
      const row = el('div', 'incident-row');
      const expanded = expandedIncident === item.Id;
      const toggle = button('', '', 'incident-toggle', () => {
        expandedIncident = expanded ? null : item.Id;
        incidentReport = '';
        renderIncidents();
        readExpanded();
      });
      toggle.dataset.incident = item.Id;
      toggle.setAttribute('aria-expanded', String(expanded));
      const badge = el('span', 'incident-badge', labels[item.State]);
      badge.dataset.state = item.State;
      const time = el('time', '', timestamp(item.StartedUtcIso, eventFormat));
      time.dateTime = item.StartedUtcIso;
      toggle.append(time, badge, el('span', 'incident-duration',
        (item.State === 'Closed' ? '' : '已记录 ') + duration(item.DurationMs)),
        el('span', 'incident-summary', item.suspicion));
      row.append(toggle);
      if (expanded) {
        const detail = el('pre', 'incident-report', incidentReport || '正在读取报告…');
        detail.id = 'incident-report';
        detail.tabIndex = 0;
        toggle.setAttribute('aria-controls', detail.id);
        row.append(detail, button('复制报告', '', 'button quiet', () => send('incidentCopy', { id: item.Id })));
      }
      list.append(row);
      if (focused === item.Id) toggle.focus({ preventScroll: true });
    }
    list.scrollTop = previousScroll;
  }

  function logs() {
    const stack = el('div', 'pane-stack');
    const access = card('本地数据', state.portable ? '便携模式 · 配置与日志保存在程序目录下的 NetPulseData 文件夹。' : '配置、日志与站点图标存放在当前用户的数据目录。');
    const actions = el('div', 'form-actions start');
    actions.append(
      button('打开数据目录', '', 'button quiet', () => send('openData')),
      button('导出分享配置', '', 'button quiet', () => send('export')),
      button('导入配置', '', 'button quiet', () => send('import')),
      button('清理本机数据', 'trash', 'button danger', () => send('clean'))
    );
    access.append(actions);
    if (state.configLoadFailed) access.append(el('p', 'inline-warning', '启动时未能载入现有配置，本次已使用默认设置。'));
    const incidents = card('故障诊断记录', '自动记录持续或多站点传输异常。脱敏报告仅保存在本地，最多保留 30 天、100 条。');
    const incidentList = el('div', 'incident-list');
    incidentList.id = 'incident-list';
    incidents.append(button('刷新记录', 'refresh', 'button quiet', refreshIncidents), incidentList);
    const events = card('事件日志');
    const eventList = el('ul', 'event-list');
    eventList.id = 'events-list';
    events.append(button('刷新日志', 'refresh', 'button quiet', () => send('events')), eventList);
    stack.append(access, incidents, events);
    return stack;
  }

  function renderSettings() {
    if (!state) return;
    hiddenRevisionMissed = false;
    const pane = $('settings-pane');
    const scroll = $('settings-scroll');
    const oldScroll = scroll.scrollTop;
    const focus = document.activeElement?.dataset.focusId;
    for (const [id] of tabs) {
      const tab = $('tab-' + id);
      tab.tabIndex = id === activeTab ? 0 : -1;
      tab.setAttribute('aria-selected', String(id === activeTab));
    }
    pane.setAttribute('aria-labelledby', 'tab-' + activeTab);
    const description = state.diagnosis.Title;
    put($('settings-status'), description);
    const label = tabs.find(([id]) => id === activeTab)[1];
    const heading = el('header', 'pane-head');
    heading.append(el('h1', '', label));
    if (activeTab !== 'logs') {
      const saveState = el('span', 'save-state', '自动保存');
      saveState.id = 'save-state';
      saveState.dataset.tone = 'idle';
      saveState.setAttribute('aria-live', 'polite');
      heading.append(saveState);
    }
    const config = state.config;
    activeForm?.clearTimer();
    activeForm = null;
    const pages = { general, sites, proxy, windows, appearance: styleSettings, logs };
    pane.replaceChildren(heading, pages[activeTab](config));
    if (activeTab === 'logs') {
      renderEvents();
      renderIncidents();
    }
    if (focus) {
      const control = Array.from(pane.querySelectorAll('[data-focus-id]')).find(item => item.dataset.focusId === focus);
      if (control) control.focus({ preventScroll: true });
    }
    scroll.scrollTop = oldScroll;
    appearance(config);
  }

  function acceptState(message) {
    pruneStaleInFlight(4000);
    const previous = state;
    state = message;
    put($('settings-status'), state.diagnosis.Title);
    const warn = $('startup-disabled-warn');
    if (warn) warn.hidden = !state.startup?.DisabledInTaskManager;
    const busyForm = activeForm && (activeForm.hasPending() || activeForm.hasInvalid());
    const revisionChanged = !!(previous && previous.revision !== state.revision);
    if (!previous || (revisionChanged && inFlight.size === 0 && !busyForm)) {
      renderSettings();
      if (revisionChanged && activeTab === 'sites' && siteToggleSaved) {
        siteToggleSaved = false;
        setSaveState('已自动保存', 'saved', 1800);
      }
    } else {
      if (revisionChanged) hiddenRevisionMissed = true;
      if (activeTab === 'proxy' && previous.snapshot !== state.snapshot) {
        const card = $('network-card');
        card?.lastElementChild.replaceWith(networkFacts());
      }
    }
    if (previous?.revision !== state.revision) {
      const ids = new Set(state.config.Targets.map(target => target.Id));
      for (const key of iconCache.keys()) if (!ids.has(key)) iconCache.delete(key);
      for (const key of requestedIcons.keys()) if (!ids.has(key)) requestedIcons.delete(key);
    }
    appearance(activeTab === 'appearance' && activeForm ? collect(activeForm.form, state.config) : state.config);
    notifyPaint();
  }

  function notifyPaint() {
    if (!hostVisible || document.hidden) {
      if (paintFrame) cancelAnimationFrame(paintFrame);
      paintFrame = 0;
    } else if (!paintNotified && !paintFrame && state) {
      paintFrame = requestAnimationFrame(() => {
        paintFrame = requestAnimationFrame(() => {
          paintFrame = 0;
          paintNotified = true;
          send('painted');
        });
      });
    }
  }

  function syncVisibility() {
    root.dataset.hostVisible = String(hostVisible && !document.hidden);
    notifyPaint();
  }

  function receive(event) {
    const message = event.data;
    if (!message || typeof message !== 'object') return;
    switch (message.type) {
      case 'state': acceptState(message); break;
      case 'visibility':
        hostVisible = !!message.visible;
        if (!hostVisible) {
          flushActiveForm(false);
        } else {
          pruneStaleInFlight(1500);
          refreshIncidents();
          if (hiddenRevisionMissed && inFlight.size === 0 && !(activeForm && (activeForm.hasPending() || activeForm.hasInvalid()))) {
            renderSettings();
          }
        }
        effects.visible(hostVisible);
        syncVisibility();
        break;
      case 'icon': receiveIcon(message); break;
      case 'incidentsChanged': refreshIncidents(); break;
      case 'incidentsList':
        if (message.seq !== listSeq) break;
        incidentItems = message.items || [];
        incidentWarning = message.error || message.unavailable ? '部分记录暂时无法读取或保存，请检查本地存储。' : '';
        if (!incidentItems.some(item => item.Id === expandedIncident)) expandedIncident = null;
        renderIncidents();
        if (hostVisible && activeTab === 'logs') readExpanded();
        break;
      case 'incidentDetail':
        if (message.seq !== reportSeq || (!message.error && message.id !== expandedIncident)) break;
        incidentReport = message.error ? '记录不可用，请刷新列表。' : message.report;
        if ($('incident-report')) put($('incident-report'), incidentReport);
        break;
      case 'events':
        eventItems = message.events;
        renderEvents();
        break;
      case 'openTab':
        if (tabs.some(([id]) => id === message.tab)) chooseTab(message.tab, false);
        break;
      case 'settingsSaved':
        inFlight.delete(message.seq);
        if (activeForm && activeForm.section === message.section && inFlight.size === 0 && !activeForm.hasPending() && !activeForm.hasInvalid()) {
          setSaveState('已自动保存', 'saved', 2200);
        }
        break;
      case 'settingsSaveFailed':
        inFlight.delete(message.seq);
        activeForm?.resetBaseline();
        if (activeForm && activeForm.section === message.section) {
          const msg = message.message || '保存失败';
          setSaveState(msg, 'error');
          if (!message.validation && inFlight.size === 0) {
            renderSettings();
            setSaveState(msg, 'error');
          }
        }
        break;
      case 'targetSaved':
        sitePending = false;
        if ($('site-dialog').open) $('site-dialog').close();
        $('site-add')?.focus({ preventScroll: true });
        break;
      case 'notice':
        if (message.scope === 'site' && message.error && sitePending && $('site-dialog').open) {
          sitePending = false;
          $('site-save').disabled = false;
          put($('site-error'), message.message);
          $('site-error').hidden = false;
        } else statusText(message.message || '', message.error);
        break;
    }
  }

  syncVisibility();
  for (const node of document.querySelectorAll('[data-icon]')) assignIcon(node, node.dataset.icon);
  buildTabs();
  $('site-form').addEventListener('submit', event => {
    event.preventDefault();
    if (sitePending) return;
    sitePending = true;
    $('site-error').hidden = true;
    $('site-save').disabled = true;
    send('targetSave', { id: $('site-dialog').dataset.targetId, ...collect(event.currentTarget) });
  });
  $('confirm-button').addEventListener('click', () => {
    if (deleteId) send('targetDelete', { id: deleteId });
    $('confirm-dialog').close();
    deleteId = null;
  });
  document.addEventListener('click', event => {
    const action = event.target.closest('[data-action]');
    if (action) {
      if (action.dataset.action === 'detail') flushActiveForm(false);
      send(action.dataset.action);
    }
    const close = event.target.closest('[data-close-dialog]');
    if (close) $(close.dataset.closeDialog).close();
  });
  document.addEventListener('keydown', event => {
    if (state && event.ctrlKey && event.key.toLowerCase() === 's') {
      event.preventDefault();
      if (!document.querySelector('dialog[open]') && activeForm) activeForm.flush(true);
    }
  });
  window.addEventListener('blur', () => flushActiveForm(false));
  document.addEventListener('visibilitychange', syncVisibility);
  if (bridge) {
    bridge.addEventListener('message', receive);
    send('ready');
  } else {
    put($('settings-status'), '请从 Windows 托盘打开 NetPulse。');
    for (const control of document.querySelectorAll('[data-action]')) control.disabled = true;
  }
})();
