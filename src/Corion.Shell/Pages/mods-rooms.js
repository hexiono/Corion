// Settings rooms (2 Dec 2026). Runs before the main Settings script: turns plain On/Off lists into switches, then gets
// the snapshots and a way to send requests from it. Every name shown here is put in as text, never as HTML.
(() => {
  'use strict';
  const $ = id => document.getElementById(id);
  const el = (tag, options = {}, ...children) => {
    const node = document.createElement(tag);
    for (const [name, value] of Object.entries(options)) {
      if (name === 'on') for (const [event, run] of Object.entries(value)) node.addEventListener(event, run);
      else if (name === 'class') node.className = value;
      else if (name in node) node[name] = value;
      else node.setAttribute(name, value);
    }
    node.append(...children.filter(child => child !== null && child !== undefined));
    return node;
  };
  const drawing = path => { const box = document.createElementNS('http://www.w3.org/2000/svg', 'svg'), line = document.createElementNS('http://www.w3.org/2000/svg', 'path'); box.setAttribute('viewBox', '0 0 24 24'); box.setAttribute('aria-hidden', 'true'); line.setAttribute('d', path); box.append(line); return box; };

  // On/Off lists become switches; the hidden field keeps its id and key, so saving is unchanged.
  for (const list of document.querySelectorAll('select[data-key]')) {
    const values = Array.from(list.options, option => option.value);
    if (values.length !== 2 || !values.includes('true') || !values.includes('false')) continue;
    const key = list.dataset.key, cell = list.parentElement;
    const field = el('input', { type: 'hidden', id: list.id, value: 'false', disabled: true }); field.dataset.key = key;
    const box = el('input', { type: 'checkbox', id: key + '-switch', disabled: true }); box.dataset.mirror = key;
    list.replaceWith(box, field); cell.className = 'switch-control';
    const label = document.querySelector('label[for="' + key + '"]'); if (label) label.htmlFor = box.id;
  }

  const performanceSays = { balanced: 'Balanced puts quiet tabs to sleep after 30 minutes.', battery: 'Battery Saver: tabs sleep after 15 minutes, less motion, fewer pictures.', performance: 'Performance keeps tabs ready; motion and tab pictures are off.', ultra: 'Ultra saves the most: tabs sleep after 5 minutes, heavy ones after 1; motion and tab pictures are off.', custom: 'Your own mix of the settings below.' };
  const sun = 'M12 7.800a4.200 4.200 0 1 0 0 8.400 4.200 4.200 0 0 0 0-8.400ZM12 2.500v3M12 18.500v3M2.500 12h3M18.500 12h3M5.300 5.300l2.100 2.100M16.600 16.600l2.100 2.100M18.700 5.300l-2.100 2.100M7.400 16.600l-2.100 2.100', moon = 'M19.500 14.500A8 8 0 0 1 9.500 4.500a8 8 0 1 0 10 10Z';
  const limits = [['private', 'Private windows', 'No private tabs or windows.'], ['downloads', 'Downloads', 'Files are not saved.'], ['extensions', 'Extensions', 'No adding or changing them.'], ['hunting', 'AI Hunting', 'No AI agent.'], ['shield', 'Turning Shield off', 'Shield stays on.'], ['clear', 'Clearing browsing data', 'History and cookies stay.']];
  let api = null, people = null, open = null, adding = '', managing = false, expanded = new Set();

  const ask = (action, key, value) => { if (api?.ready()) api.send('corion.settings.profiles.' + action, key, value); };
  const face = (profile, place) => {
    const box = el('span', { class: 'face', 'aria-hidden': 'true' });
    if (typeof profile.picture === 'string' && /^data:image\/png;base64,[A-Za-z0-9+/]+={0,2}$/.test(profile.picture)) box.style.backgroundImage = 'url(' + profile.picture + ')';
    else { box.classList.add('cave'); box.style.backgroundImage = 'url(cave/furs-' + (place === 0 ? 0 : 1 + (place - 1) % 5) + '.png)'; }
    return box;
  };

  function closeMenu(focus) { if (!open) return; const button = document.querySelector('.dots[aria-expanded="true"]'); open = null; renderPeople(); if (focus && button) document.querySelector('.dots[data-id="' + button.dataset.id + '"]')?.focus(); }

  function renderPeople() {
    const list = $('profile-list');
    list.replaceChildren(...(people?.list ?? []).map((profile, place) => {
      if (adding === profile.id) {
        const name = el('input', { type: 'text', maxLength: 40, value: profile.name, autocomplete: 'off', 'aria-label': 'New name for ' + profile.name });
        const form = el('form', { class: 'profile-form', on: { submit: event => { event.preventDefault(); const wanted = name.value.trim(); adding = ''; if (wanted && wanted !== profile.name) ask('rename', profile.id, wanted); renderPeople(); } } }, name,
          el('button', { class: 'button primary', type: 'submit', textContent: 'Rename' }), el('button', { class: 'button', type: 'button', textContent: 'Cancel', on: { click: () => { adding = ''; renderPeople(); } } }));
        name.addEventListener('keydown', event => { if (event.key === 'Escape') { adding = ''; renderPeople(); } });
        setTimeout(() => { name.focus(); name.select(); });
        const row = el('li', {}, face(profile, place), form); row.style.gridTemplateColumns = '52px minmax(0,1fr)'; return row;
      }
      const says = [profile.current ? 'You are here' : profile.running ? 'Open now' : '', profile.pin ? 'Locked with a PIN' : '', profile.limited ? 'Has limits' : ''].filter(Boolean).join(' · ') || 'Not open';
      const dots = el('button', { class: 'seg-btn dots', type: 'button', title: 'More', 'aria-label': 'More for ' + profile.name, 'aria-haspopup': 'menu', 'aria-expanded': String(open === profile.id), on: { click: event => { event.stopPropagation(); open = open === profile.id ? null : profile.id; renderPeople(); if (open) document.querySelector('.people-menu button:enabled')?.focus(); else document.querySelector('.dots[data-id="' + profile.id + '"]')?.focus(); } } });
      dots.dataset.id = profile.id; dots.append(drawing('M12 4.800a1.600 1.600 0 1 0 0 3.200 1.600 1.600 0 0 0 0-3.200ZM12 10.400a1.600 1.600 0 1 0 0 3.200 1.600 1.600 0 0 0 0-3.200ZM12 16a1.600 1.600 0 1 0 0 3.200 1.600 1.600 0 0 0 0-3.200Z'));
      const row = el('li', {}, face(profile, place), el('span', { class: 'who' }, el('b', { textContent: profile.name }), el('span', { textContent: says })),
        profile.current ? el('span') : el('button', { class: 'button open', type: 'button', textContent: 'Open', 'aria-label': 'Open ' + profile.name, on: { click: () => ask('open', profile.id) } }), dots);
      if (open === profile.id) {
        const pick = (label, path, run, off, bad) => { const item = el('button', { class: 'seg-btn' + (bad ? ' bad' : ''), type: 'button', role: 'menuitem', disabled: !!off, title: off || '', on: { click: event => { event.stopPropagation(); open = null; run(); renderPeople(); } } }, drawing(path), el('span', { textContent: label })); return item; };
        const fixed = profile.id === 'default';
        const menu = el('div', { class: 'people-menu', role: 'menu', 'aria-label': profile.name, on: { keydown: event => {
          if (event.key === 'Escape') { event.preventDefault(); closeMenu(true); return; }
          if (event.key !== 'ArrowDown' && event.key !== 'ArrowUp') return;
          event.preventDefault(); const all = Array.from(menu.querySelectorAll('button:enabled')), at = all.indexOf(document.activeElement); all[(at + (event.key === 'ArrowDown' ? 1 : all.length - 1)) % all.length]?.focus(); } } },
          pick('Profile picture', 'M4 5h16v14H4Z M4 16l5-5 4 4 3-3 4 4', () => ask('picture', profile.id)),
          profile.picture ? pick('Remove picture', 'M5 5l14 14M19 5 5 19', () => ask('picture.reset', profile.id)) : null,
          pick('Rename', 'M4 20l1-5L16 4l4 4L9 19Z', () => { adding = profile.id; }, fixed ? 'Default keeps its name' : people.unlocked ? '' : 'Open Manage profiles first'),
          pick('Delete', 'M5 7h14M9 7V4h6v3M7 7l1 13h8l1-13', () => ask('delete', profile.id), fixed ? 'Default can\'t be deleted' : profile.current ? 'You are in this profile' : profile.running ? 'Close its windows first' : people.unlocked ? '' : 'Open Manage profiles first', true));
        row.append(menu);
      }
      return row;
    }));
    $('profiles-manage').disabled = !people; $('profile-new').disabled = !people || !people.unlocked;
  }

  function renderManager() {
    if (!people) return;
    const locked = people.managePin && !people.unlocked;
    $('manage-locked').hidden = !locked; $('manage-open').hidden = locked;
    $('managepin-set').textContent = people.managePin ? 'Change' : 'Set a PIN'; $('managepin-remove').hidden = !people.managePin;
    $('managepin-says').textContent = people.managePin ? 'On. This page asks for it every time Settings opens.' : 'Without one, anyone in any profile can change what is set here.';
    const choice = (id, label, mark) => { const button = el('button', { class: 'seg-btn', type: 'button', role: 'radio', 'aria-checked': String(people.startup === id), on: { click: () => { if (people.startup !== id) ask('startup', undefined, id); } } }, mark, el('span', { textContent: label })); return button; };
    $('startup-choices').replaceChildren(...people.list.map((profile, place) => choice(profile.id, profile.name, face(profile, place))), choice('ask', 'Ask me', el('span', { class: 'ask', 'aria-hidden': 'true', textContent: '?' })));
    $('manage-list').replaceChildren(...people.list.map((profile, place) => {
      const state = [profile.pin ? 'PIN' : '', profile.off.length ? profile.off.length + (profile.off.length === 1 ? ' limit' : ' limits') : '', profile.sites ? profile.sites.split('\n').length + ' blocked' : ''].filter(Boolean).join(' · ') || 'Open to everyone';
      const line = (title, text, ...controls) => el('div', { class: 'line' }, el('div', {}, el('b', { textContent: title }), el('p', { textContent: text })), ...controls);
      const sites = el('textarea', { value: profile.sites, spellcheck: false, placeholder: 'example.com', 'aria-label': 'Blocked websites for ' + profile.name });
      const inside = el('div', { class: 'inside' },
        line('PIN', profile.pin ? 'Asked when this profile opens.' : 'Anyone can open this profile.', el('div', { class: 'actions' }, el('button', { class: 'button', type: 'button', textContent: profile.pin ? 'Change' : 'Set a PIN', on: { click: () => ask('pin', profile.id) } }), profile.pin ? el('button', { class: 'button', type: 'button', textContent: 'Remove', on: { click: () => ask('pin.remove', profile.id) } }) : null)),
        ...limits.map(([id, title, text]) => { const box = el('input', { type: 'checkbox', checked: !profile.off.includes(id), 'aria-label': title + ' in ' + profile.name }); box.addEventListener('change', () => ask('limit', profile.id, id + '=' + (box.checked ? 'on' : 'off'))); return line(title, box.checked ? 'Allowed.' : 'Off. ' + text, box); }),
        el('div', { class: 'line' }, el('div', { style: 'flex:1' }, el('b', { textContent: 'Blocked websites' }), el('p', { textContent: 'One per line. Their subdomains too.' }), sites, el('button', { class: 'button', type: 'button', textContent: 'Save list', on: { click: () => ask('sites', profile.id, sites.value) } }))));
      const box = el('details', { class: 'rule', open: expanded.has(profile.id), on: { toggle: () => { if (box.open) expanded.add(profile.id); else expanded.delete(profile.id); } } }, el('summary', {}, face(profile, place), el('b', { textContent: profile.name }), el('span', { class: 'state', textContent: state })), inside);
      return box;
    }));
  }

  function showManager(on) { managing = on; $('profiles-home').hidden = on; $('profiles-manager').hidden = !on; if (on) renderManager(); }

  const wayDrawings = { hello: 'M12 4a7 7 0 0 1 7 7v3M5 16v-5a7 7 0 0 1 4-6.400M8.500 19c.500-3 0-6 0-8a3.500 3.500 0 0 1 7 0c0 4-.500 7-1.500 9.500M12 11c0 4 0 7-1 10', computer: 'M3 5h18v11H3ZM9 20h6M12 16v4', words: 'M4 18 9 6l5 12M6 14h6M20 14a3 3 0 1 0 0 4M20 13v5', password: 'M6 11h12v9H6ZM8.500 11V8a3.500 3.500 0 0 1 7 0v3M12 14.500V17', code: 'M7 3h10v18H7ZM11 18h2M10 7h4M10 10h4' };
  function renderCards(cards) {
    const card = (action, key) => { if (api?.ready()) api.send('corion.settings.cards.' + action, key); };
    $('vault-room').dataset.made = String(!!cards.exists);
    $('vault-title').textContent = cards.exists ? (cards.cards === 1 ? '1 card' : cards.cards + ' cards') + ', locked' : 'Your cards, behind a boulder';
    $('vault-text').textContent = cards.exists ? 'Nobody sees them without one of your ways in. Not even Corion.' : 'Encrypted on this PC. Only what you choose opens it: a password, your fingerprint, your face.';
    $('vault-open').textContent = cards.exists ? 'Open the vault' : 'Make a vault'; $('vault-open').disabled = false; $('vault-open').onclick = () => card(cards.exists ? 'open' : 'way.add');
    $('vault-way').disabled = !cards.exists || !!cards.problem; $('vault-way').onclick = () => card('way.add'); $('vault-destroy').hidden = !cards.exists; $('vault-destroy').onclick = () => card('destroy');
    $('vault-problem').textContent = typeof cards.problem === 'string' ? cards.problem : '';
    const ways = Array.isArray(cards.ways) ? cards.ways.slice(0, 8) : [];
    const row = (path, title, text, label, run, off) => el('div', {}, drawing(path), el('div', {}, el('b', { textContent: title }), el('span', { textContent: text })), label ? el('button', { class: 'button', type: 'button', textContent: label, disabled: !!off, title: off || '', 'aria-label': label + ' ' + title, on: { click: run } }) : el('span'));
    const rows = ways.map(way => row(wayDrawings[way.kind] || wayDrawings.password, String(way.title), 'Added ' + String(way.added), 'Remove', () => card('way.remove', way.id), ways.length < 2 ? 'The only way in' : ''));
    if (cards.code) rows.push(row(wayDrawings.code, 'Authenticator app', 'Asked on top, every time', 'Turn off', () => card('code.remove')));
    $('vault-ways').replaceChildren(...rows);
  }

  let lastCount = null;
  function renderShield(totals, on) {
    const room = $('shield-room'); room.dataset.on = String(on);
    $('shield-room-title').textContent = on ? 'He is hunting' : 'He is relaxing';
    $('shield-room-text').textContent = on ? 'Ads and trackers are smashed before they load.' : 'Nothing is blocked until you send him hunting again.';
    if (!totals) return;
    const number = value => new Intl.NumberFormat().format(Number.isSafeInteger(value) && value >= 0 ? value : 0);
    $('shield-today').textContent = number(totals.today); $('shield-week').textContent = number(totals.week); $('shield-all').textContent = number(totals.all);
    const days = Array.isArray(totals.days) ? totals.days.slice(-7).map(value => Number(value) || 0) : [], most = Math.max(1, ...days);
    $('shield-strokes').replaceChildren(...days.map((value, at) => { const day = new Date(); day.setDate(day.getDate() - (days.length - 1 - at)); const bar = el('i'); bar.style.height = Math.round(value / most * 104) + 'px'; return el('div', { title: number(value) + ' on ' + day.toLocaleDateString([], { weekday: 'long' }) }, bar, el('span', { textContent: day.toLocaleDateString([], { weekday: 'narrow' }) })); }));
    $('shield-strokes').setAttribute('aria-label', 'Blocked each day, oldest first: ' + days.join(', '));
    $('shield-stones').replaceChildren(...Array.from({ length: on ? Math.min(9, Math.ceil(Math.log2(1 + (totals.today || 0)))) : 0 }, () => el('i')));
    if (lastCount !== null && totals.all > lastCount && on) { room.classList.add('hit'); setTimeout(() => room.classList.remove('hit'), 2200); }
    lastCount = totals.all;
  }

  function renderPreferences(values) {
    if (performanceSays[values.performanceMode]) $('performance-says').textContent = performanceSays[values.performanceMode];
    $('music-custom-row').hidden = values.musicPlayerSource !== 'custom';
    $('daynight-row').classList.toggle('off', !values.homeSky);
    const hour = new Date().getHours(), night = hour < 6 || hour >= 20;
    $('auto-sky').replaceChildren(drawing(night ? moon : sun));
    $('daynight-says').textContent = values.dayNight === 'day' ? 'Always day.' : values.dayNight === 'night' ? 'Always night.' : 'Auto follows your clock. Now: ' + (night ? 'night' : hour < 9 ? 'morning' : hour >= 17 ? 'evening' : 'day') + '.';
    const furs = /^[0-5]$/.test(values.companionFurs) ? values.companionFurs : '0';
    $('friend-man').style.backgroundImage = 'url(cave/furs-' + furs + '.png)'; $('friend-stage').classList.toggle('friend-off', !values.companion);
  }

  window.corionRooms = Object.freeze({
    start(given) {
      api = given;
      $('profiles-manage').addEventListener('click', () => showManager(true)); $('profiles-back').addEventListener('click', () => { showManager(false); $('profiles-manage').focus(); });
      $('manage-unlock').addEventListener('click', () => ask('unlock')); $('managepin-set').addEventListener('click', () => ask('managepin')); $('managepin-remove').addEventListener('click', () => ask('managepin.remove'));
      $('profile-new').addEventListener('click', () => { $('profile-form').hidden = false; $('profile-form-name').focus(); });
      $('profile-form-cancel').addEventListener('click', () => { $('profile-form').hidden = true; $('profile-new').focus(); });
      $('profile-form').addEventListener('submit', event => { event.preventDefault(); const name = $('profile-form-name').value.trim(); if (!name) return; ask('create', undefined, name); $('profile-form').hidden = true; $('profile-form').reset(); });
      document.addEventListener('click', event => { if (open && !event.target.closest('.people-menu')) closeMenu(false); });
    },
    receive(payload, values) {
      if (payload.profiles && Array.isArray(payload.profiles.list)) {
        people = { ...payload.profiles, list: payload.profiles.list.slice(0, 40).filter(item => item && typeof item.id === 'string' && /^(default|[a-f0-9]{32})$/.test(item.id) && typeof item.name === 'string').map(item => ({ ...item, off: Array.isArray(item.off) ? item.off : [], sites: typeof item.sites === 'string' ? item.sites : '' })) };
        if (!adding) renderPeople();
        if (managing) renderManager();
      }
      if (payload.cards && typeof payload.cards === 'object') renderCards(payload.cards);
      renderShield(payload.shieldTotals, values.defaultProtectionEnabled !== false);
      renderPreferences(values);
    },
    show(section) { if (section === 'manage') showManager(true); else if (section === 'profiles') showManager(false); }
  });
})();
