(function () {
  'use strict';

  var tokenMeta = document.querySelector('meta[name="periphpower-token"]');
  var token = tokenMeta ? tokenMeta.content : '';

  function $(id) { return document.getElementById(id); }
  function esc(value) {
    return String(value == null ? '' : value).replace(/[&<>"']/g, function (c) {
      return { '&': '&amp;', '<': '&lt;', '>': '&gt;', '"': '&quot;', "'": '&#39;' }[c];
    });
  }

  var state = null;
  var lastText = '';
  var lastStatus = '';
  var lastDeviceSig = null;
  var lastHiddenSig = null;
  var toastTimer = null;
  var currentCard = null;
  var lastPos = null;
  var firstRender = true;

  // Chromium restores scroll position per profile; a re-opened window must
  // always start at the top of the current view.
  try { if ('scrollRestoration' in history) history.scrollRestoration = 'manual'; } catch (e) { }

  function api(path, options) {
    var opt = options || {};
    opt.headers = Object.assign({ 'X-PeriphPower-Token': token }, opt.headers || {});
    opt.cache = 'no-store';
    return fetch(path, opt);
  }
  function post(path) {
    return api(path, { method: 'POST' }).catch(function () { });
  }

  // ---- icons ---------------------------------------------------------

  var K = 18;
  function svg(inner) {
    return '<svg viewBox="0 0 24 24" width="' + K + '" height="' + K + '" fill="none" ' +
      'stroke="currentColor" stroke-width="1.7" stroke-linecap="round" stroke-linejoin="round">' +
      inner + '</svg>';
  }
  function kindIcon(kind) {
    switch (kind) {
      case 'mouse':
        return svg('<rect x="6" y="2.6" width="12" height="18.8" rx="6"/><path d="M12 6.4v4.2"/><path d="M6 10.6h12"/>');
      case 'keyboard':
        return svg('<rect x="2.4" y="6" width="19.2" height="12" rx="3"/><path d="M6 10h.01M9.5 10h.01M13 10h.01M16.5 10h.01M7.5 14h9"/>');
      case 'headset':
        return svg('<path d="M4 13v-1a8 8 0 0 1 16 0v1"/><rect x="3" y="12.6" width="4" height="6.4" rx="1.8"/><rect x="17" y="12.6" width="4" height="6.4" rx="1.8"/>');
      case 'gamepad':
        return svg('<rect x="2.2" y="7" width="19.6" height="10.4" rx="5"/><path d="M7.4 10.6v3.6M5.6 12.4h3.6"/><path d="M16.4 11.6h.01M18.4 13.6h.01"/>');
      case 'pen':
        return svg('<path d="M5 19l1.2-4.2L16.8 4.2a2 2 0 0 1 2.8 2.8L9 17.8 5 19z"/><path d="M14.6 6.4l3 3"/>');
      case 'laptop':
        return svg('<rect x="5" y="5" width="14" height="10" rx="2"/><path d="M3 18.6h18"/>');
      case 'receiver':
        return svg('<rect x="9.4" y="10.4" width="5.2" height="8" rx="1.6"/><path d="M7 8.6a7 7 0 0 1 10 0"/><path d="M4.6 5.6a10.6 10.6 0 0 1 14.8 0"/>');
      default:
        return svg('<rect x="2.6" y="8" width="16.2" height="8.6" rx="2.6"/><path d="M21.4 11v2.6"/>');
    }
  }

  function stateLabel(name) {
    switch (name) {
      case 'high': return '正常';
      case 'mid': return '偏低';
      case 'low': return '低电量';
      case 'charge': return '充电中';
      case 'off': return '离线';
      default: return '等待上报';
    }
  }

  function chipFor(d) {
    if (d.candidate) return '<span class="chip chip-warn">待确认</span>';
    if (d.frozen) return '<span class="chip chip-warn">读数暂停</span>';
    if (!d.levelKnown && d.passive) return '<span class="chip chip-idle">等待上报</span>';
    if (!d.levelKnown) return '<span class="chip chip-idle">未提供电量</span>';
    if (d.charging) return '<span class="chip chip-charge">充电中</span>';
    return '<span class="chip chip-ok">已连接</span>';
  }

  // ---- render --------------------------------------------------------

  function card(d) {
    var level = d.levelKnown ? d.level : 0;
    var ratio = d.levelKnown && !d.candidate ? Math.max(0, Math.min(100, level)) / 100 : 0;
    var pct;
    if (d.candidate) pct = '<div class="pct unknown"><span class="num">待确认</span></div>';
    else if (d.levelKnown) pct = '<div class="pct"><span class="num">' + level + '</span><span class="unit">%</span></div>';
    else pct = '<div class="pct unknown"><span class="num">未提供</span></div>';

    var meta = esc(d.transport || '') + (d.protocol ? ' · ' + esc(d.protocol) : '');
    var approve = d.candidate
      ? '<div class="approve-row"><button class="btn" data-approve="' + esc(d.passiveKey || d.id) + '">采用此读数</button>' +
        '<span>核对设备名无误后采用，才会显示电量</span></div>'
      : '';

    return '<article class="device-card" data-state="' + esc(d.state) + '" data-id="' + esc(d.id) + '" ' +
      'title="' + esc(d.note || '') + '">' +
      '<div class="dev-head">' +
        '<span class="kind-icon">' + kindIcon(d.kind) + '</span>' +
        '<div class="dev-title">' +
          '<span class="vendor">' + esc(d.vendor || '设备') + '</span>' +
          '<h3>' + esc(d.model || d.name) + '</h3>' +
        '</div>' +
        '<button class="icon-btn more" data-more="' + esc(d.id) + '" title="更多操作" aria-label="更多操作">' +
          '<svg viewBox="0 0 24 24" width="16" height="16" fill="currentColor"><circle cx="5.5" cy="12" r="1.5"/><circle cx="12" cy="12" r="1.5"/><circle cx="18.5" cy="12" r="1.5"/></svg>' +
        '</button>' +
      '</div>' +
      '<div class="dev-main">' + pct +
        '<div class="vbattery" style="--ratio:' + ratio + '"><i></i></div>' +
      '</div>' +
      '<div class="dev-status">' + chipFor(d) + '<span class="meta" title="' + meta + '">' + meta + '</span></div>' +
      approve +
      '<div class="dev-foot"><span class="meta" title="' + esc(d.source || '') + '">' + esc(d.source || '') + '</span>' +
        '<span class="time mono">' + esc(d.time || '') + '</span></div>' +
      '</article>';
  }

  // Everything card() renders, minus the volatile timestamp fields: when this
  // signature is unchanged the cards are kept as-is and only .time is patched,
  // so hover/focus/scroll are not reset by the 3 s refresh.
  function deviceSig(list) {
    var out = [];
    for (var i = 0; i < list.length; i++) {
      var d = list[i];
      out.push([d.id, d.passiveKey, d.name, d.vendor, d.model, d.kind, d.level,
        d.levelKnown, d.connected, d.charging, d.candidate, d.frozen, d.passive,
        d.transport, d.protocol, d.source, d.note, d.state].join('|'));
    }
    return out.join('\n');
  }

  function render() {
    if (!state) return;
    var s = state.summary || {};
    var settings = state.settings || {};

    $('navDevices').textContent = s.devices || 0;
    $('deviceCount').textContent = s.devices || 0;
    $('portLabel').textContent = '127.0.0.1:' + state.port;
    $('serviceUrl').textContent = '127.0.0.1:' + state.port;
    $('versionLabel').textContent = 'v' + state.version;
    $('aboutVersion').textContent = 'v' + state.version;
    $('aboutPort').textContent = '127.0.0.1:' + state.port;
    $('aboutDataDir').textContent = state.dataDir || '—';

    var hero = $('hero');
    hero.dataset.state = s.minState || 'unknown';
    var hasLevel = s.minLevel >= 0;
    $('masterLevel').textContent = hasLevel ? s.minLevel : '—';
    $('masterBar').style.width = (hasLevel ? s.minLevel : 0) + '%';
    $('masterState').textContent = stateLabel(s.minState);
    $('masterSub').textContent = (s.connected || 0) + ' 台已连接 · ' + (s.known || 0) + ' 台有读数';
    $('masterUpdated').textContent = '上次刷新 ' + (state.updated || '—');
    $('masterKnown').textContent = (s.known || 0) + ' / ' + (s.devices || 0);

    $('statConnected').textContent = s.connected || 0;
    $('statKnown').textContent = s.known || 0;
    $('statCharging').textContent = s.charging || 0;
    $('statCandidates').textContent = s.candidates || 0;

    $('deviceMeta').textContent = '被动监听 · 只收不发 · 更新 ' + (state.updated || '—');
    var deviceList = state.devices || [];
    var grid = $('deviceGrid');
    var sig = deviceSig(deviceList);
    if (sig !== lastDeviceSig) {
      lastDeviceSig = sig;
      grid.innerHTML = deviceList.map(card).join('');
    } else {
      var nodes = grid.children;
      for (var i = 0; i < nodes.length && i < deviceList.length; i++) {
        var timeEl = nodes[i].querySelector('.time');
        if (timeEl) {
          var nextTime = deviceList[i].time || '';
          if (timeEl.textContent !== nextTime) timeEl.textContent = nextTime;
        }
      }
    }
    $('emptyState').hidden = deviceList.length > 0;

    document.querySelectorAll('.segmented').forEach(function (seg) {
      var key = seg.dataset.key;
      var value = key === 'display' ? settings.displayPosition
        : key === 'interval' ? settings.intervalSec : settings.threshold;
      seg.querySelectorAll('button').forEach(function (b) {
        b.classList.toggle('active', Number(b.dataset.value) === Number(value));
      });
    });
    document.querySelectorAll('[data-switch]').forEach(function (sw) {
      var on = sw.dataset.switch === 'autoStart' ? settings.autoStart : settings.lowAlert;
      sw.setAttribute('aria-checked', on ? 'true' : 'false');
    });

    var hidden = state.hidden || [];
    $('hiddenCount').textContent = hidden.length;
    var hiddenSig = hidden.map(function (h) { return h.id + '|' + h.name; }).join('\n');
    if (hiddenSig !== lastHiddenSig) {
      lastHiddenSig = hiddenSig;
      $('hiddenList').innerHTML = hidden.length === 0
        ? '<p class="hint" style="margin-top:2px">没有隐藏的设备。</p>'
        : hidden.map(function (h) {
          return '<div class="hidden-row"><span class="name">' + esc(h.name) + '</span>' +
            '<button class="btn btn-ghost" data-unhide="' + esc(h.id) + '">取消隐藏</button></div>';
        }).join('');
    }

    var statusActive = !!state.status && (state.statusUntil
      ? Number(state.statusUntil) > Date.now()
      : state.statusLeft > 0);
    if (statusActive) {
      if (state.status !== lastStatus) {
        lastStatus = state.status;
        showToast(state.status);
      }
    } else {
      lastStatus = '';
    }

    if (firstRender) {
      firstRender = false;
      $('content').scrollTop = 0;
      reportDiag();
    }
  }

  function reportDiag() {
    var line = 'inner=' + window.innerWidth + 'x' + window.innerHeight +
      ' dpr=' + (window.devicePixelRatio || 1) +
      ' shell=' + $('shell').offsetWidth + 'x' + $('shell').offsetHeight +
      ' side=' + $('sidebar').offsetWidth + 'x' + $('sidebar').offsetHeight +
      ' content=' + $('content').clientWidth + 'x' + $('content').clientHeight;
    post('/api/diag?line=' + encodeURIComponent(line));
  }

  // ---- toast ---------------------------------------------------------

  function showToast(text) {
    var el = $('toast');
    el.textContent = text;
    el.hidden = false;
    if (toastTimer) clearTimeout(toastTimer);
    toastTimer = setTimeout(function () { el.hidden = true; }, 4500);
  }

  // ---- menu ----------------------------------------------------------

  function closeMenu() { $('ctxMenu').hidden = true; currentCard = null; }

  function openMenu(x, y, cardEl) {
    var d = (state.devices || []).filter(function (item) {
      return item.id === cardEl.dataset.id;
    })[0];
    if (!d) return;
    currentCard = d;
    var html = '';
    if (d.candidate) html += '<button data-menu="approve">采用此设备读数</button>';
    if (d.hasDriver) html += '<button data-menu="driver">' + esc(d.driverLabel || '打开官方驱动设置') + '</button>';
    html += '<button data-menu="hide" class="danger">隐藏此设备</button>' +
      '<div class="sep"></div><button data-menu="refresh">立即刷新</button>';
    var menu = $('ctxMenu');
    menu.innerHTML = html;
    menu.hidden = false;
    var w = menu.offsetWidth, h = menu.offsetHeight;
    menu.style.left = Math.max(8, Math.min(x, window.innerWidth - w - 8)) + 'px';
    menu.style.top = Math.max(8, Math.min(y, window.innerHeight - h - 8)) + 'px';
  }

  // ---- routing -------------------------------------------------------

  var titles = { devices: '设备', settings: '设置', about: '关于' };
  function routeFromHash() {
    var name = (location.hash || '').replace(/^#\//, '');
    if (!titles[name]) name = 'devices';
    document.querySelectorAll('.view').forEach(function (v) {
      v.hidden = v.dataset.view !== name;
    });
    document.querySelectorAll('.nav-item').forEach(function (a) {
      a.classList.toggle('active', a.dataset.view === name);
    });
    $('crumb').textContent = titles[name];
    $('content').scrollTop = 0;
    closeMenu();
  }
  window.addEventListener('hashchange', routeFromHash);

  // ---- polling -------------------------------------------------------

  function poll() {
    api('/api/state').then(function (r) {
      if (!r.ok) throw new Error('bad status');
      return r.text();
    }).then(function (text) {
      $('serviceDot').classList.remove('off');
      if (text === lastText) return;
      lastText = text;
      state = JSON.parse(text);
      render();
    }).catch(function () {
      $('serviceDot').classList.add('off');
    });
  }

  function refreshNow() {
    var btn = $('refreshBtn');
    var label = btn.textContent;
    btn.disabled = true;
    btn.textContent = '刷新中…';
    post('/api/refresh').then(function () {
      setTimeout(function () {
        btn.disabled = false;
        btn.textContent = label;
        poll();
      }, 450);
    });
  }

  // ---- events --------------------------------------------------------

  document.addEventListener('click', function (ev) {
    var target = ev.target;

    var approve = target.closest('[data-approve]');
    if (approve) {
      post('/api/approve?key=' + encodeURIComponent(approve.dataset.approve));
      setTimeout(poll, 350);
      return;
    }

    var more = target.closest('[data-more]');
    if (more) {
      var rect = more.getBoundingClientRect();
      var card = more.closest('.device-card');
      if (card) openMenu(rect.left, rect.bottom + 4, card);
      return;
    }

    var unhide = target.closest('[data-unhide]');
    if (unhide) {
      post('/api/unhide?id=' + encodeURIComponent(unhide.dataset.unhide));
      setTimeout(poll, 350);
      return;
    }

    var seg = target.closest('.segmented button');
    if (seg) {
      var group = seg.closest('.segmented');
      group.querySelectorAll('button').forEach(function (b) { b.classList.remove('active'); });
      seg.classList.add('active');
      post('/api/settings?key=' + encodeURIComponent(group.dataset.key) +
        '&value=' + encodeURIComponent(seg.dataset.value));
      setTimeout(poll, 250);
      return;
    }

    var sw = target.closest('[data-switch]');
    if (sw) {
      var next = sw.getAttribute('aria-checked') !== 'true';
      sw.setAttribute('aria-checked', next ? 'true' : 'false');
      post('/api/settings?key=' + encodeURIComponent(sw.dataset.switch) +
        '&value=' + (next ? '1' : '0'));
      setTimeout(poll, 250);
      return;
    }

    var menuItem = target.closest('#ctxMenu [data-menu]');
    if (menuItem) {
      var action = menuItem.dataset.menu;
      var d = currentCard;
      closeMenu();
      if (!d) return;
      if (action === 'approve') {
        post('/api/approve?key=' + encodeURIComponent(d.passiveKey || d.id));
      } else if (action === 'driver') {
        post('/api/open-driver?id=' + encodeURIComponent(d.id));
      } else if (action === 'hide') {
        post('/api/hide?id=' + encodeURIComponent(d.id) + '&name=' + encodeURIComponent(d.name));
      } else if (action === 'refresh') {
        post('/api/refresh');
      }
      setTimeout(poll, 350);
      return;
    }

    if (!target.closest('#ctxMenu')) closeMenu();
  });

  document.addEventListener('contextmenu', function (ev) {
    var card = ev.target.closest('.device-card');
    if (!card) return;
    ev.preventDefault();
    openMenu(ev.clientX, ev.clientY, card);
  });

  document.addEventListener('keydown', function (ev) {
    if (ev.key === 'Escape') closeMenu();
  });
  window.addEventListener('scroll', closeMenu, true);
  window.addEventListener('resize', closeMenu);

  $('refreshBtn').addEventListener('click', refreshNow);
  $('heroSettings').addEventListener('click', function () { location.hash = '#/settings'; });
  $('quitBtn').addEventListener('click', function () {
    if (!window.confirm('确定退出外设电量？退出后托盘图标与提醒都会停止。')) return;
    post('/api/quit');
  });

  var collapseBtn = $('collapseBtn');
  function syncCollapseButton() {
    var collapsed = document.body.classList.contains('collapsed');
    collapseBtn.title = collapsed ? '展开侧栏' : '折叠侧栏';
    collapseBtn.setAttribute('aria-label', collapsed ? '展开侧栏' : '折叠侧栏');
  }
  collapseBtn.addEventListener('click', function () {
    document.body.classList.toggle('collapsed');
    syncCollapseButton();
    try { localStorage.setItem('pp.collapsed', document.body.classList.contains('collapsed') ? '1' : '0'); }
    catch (e) { }
  });
  try {
    if (localStorage.getItem('pp.collapsed') === '1' ||
      (window.innerWidth < 960 && localStorage.getItem('pp.collapsed') !== '0')) {
      document.body.classList.add('collapsed');
    }
  } catch (e) { }
  syncCollapseButton();

  setInterval(function () {
    if (!state || !state.settings || state.settings.displayPosition !== 1) return;
    var x = Math.round(window.screenX), y = Math.round(window.screenY);
    if (lastPos && lastPos.x === x && lastPos.y === y) return;
    lastPos = { x: x, y: y };
    post('/api/position?x=' + x + '&y=' + y);
  }, 3000);

  // Edge restores the last session URL for the app window; always land on
  // the device view so a re-opened panel never starts on a settings page.
  try {
    if (location.hash !== '#/devices') history.replaceState(null, '', '#/devices');
  } catch (e) { }

  routeFromHash();
  poll();
  setInterval(poll, 1000);
})();