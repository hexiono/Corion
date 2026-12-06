(function (host) {
  'use strict';
  const nameOf = value => { const name = String(value || '').trim(); if (!name || name.length > 40 || /[\x00-\x1f\x7f]/.test(name)) throw new Error('Choose a name with 1–40 characters.'); return name; };
  const folderOf = (document, id) => { const folder = (document.folders || []).find(item => item.id === id); if (!folder) throw new Error('This folder changed or was removed. Reopen it and try again.'); return folder; };
  function normalizeUrl(value) {
    let address = String(value || '').trim();
    if (!address || address.length > 2048 || /[\\\x00-\x1f\x7f]/.test(address)) throw new Error('Enter a valid HTTP(S) website address.');
    if (/^[a-z][a-z0-9+.-]*:/i.test(address) && !/^https?:\/\//i.test(address) && !/^[^\s/:]+\.[^\s/:]+:\d+(?:\/|$)/.test(address)) throw new Error('Use an HTTP(S) website address.');
    if (!/^https?:\/\//i.test(address)) address = 'https://' + address;
    let url; try { url = new URL(address); } catch (_) { throw new Error('Enter a website address such as example.com.'); }
    if (!['http:', 'https:'].includes(url.protocol) || !url.hostname || url.username || url.password || url.href.length > 2048) throw new Error('Use an HTTP(S) address without a username or password.');
    return url.href;
  }
  const operations = Object.freeze({
    normalizeUrl,
    create(document, name, deckId, id) {
      if ((document.folders || []).length >= 12) throw new Error('You have 12 folders. Remove one before adding another.');
      if (!document.decks.some(deck => deck.id === deckId) || [...document.links, ...(document.folders || [])].some(item => item.id === id)) throw new Error('Choose an existing deck and a new folder identity.');
      return { ...document, folders: [...(document.folders || []), { id, name: nameOf(name), deckId, appearance: { kind: 'icon' }, showInSidebar: false }] };
    },
    rename(document, id, name) { folderOf(document, id); return { ...document, folders: document.folders.map(folder => folder.id === id ? { ...folder, name: nameOf(name) } : folder) }; },
    pin(document, id, pinned) { folderOf(document, id); return { ...document, folders: document.folders.map(folder => folder.id === id ? { ...folder, showInSidebar: !!pinned } : folder) }; },
    remove(document, id) { folderOf(document, id); return { ...document, folders: document.folders.filter(folder => folder.id !== id), links: document.links.map(link => link.folderId === id ? { ...link, folderId: null } : link) }; },
    deleteWebsite(document, id) { if (!document.links.some(link => link.id === id)) throw new Error('This website was removed.'); return { ...document, links: document.links.filter(link => link.id !== id) }; },
    move(document, linkId, folderId) {
      const link = document.links.find(item => item.id === linkId); if (!link) throw new Error('This website was removed.');
      if (folderId && folderOf(document, folderId).deckId !== link.deckId) throw new Error('A website and its folder must belong to the same deck.');
      return { ...document, links: document.links.map(item => item.id === linkId ? { ...item, folderId: folderId || null } : item) };
    },
    addWebsite(document, folderId, name, address, id) {
      const folder = folderOf(document, folderId); if (document.links.length >= 28) throw new Error('You have 28 websites in this profile. Remove one before adding another.');
      if ([...document.links, ...document.folders].some(item => item.id === id)) throw new Error('This website identity is already in use.');
      return { ...document, links: [...document.links, { id, name: nameOf(name), url: normalizeUrl(address), deckId: folder.deckId, folderId, appearance: { kind: 'icon' } }] };
    }
  });
  if (typeof module !== 'undefined' && module.exports) module.exports = operations;
  if (!host || !host.document) return;
  const document = host.document;
  let api, pending = null, panel = null, panelAnchor = null, currentFolder = null, mode = '';
  const uid = prefix => prefix + '-' + (host.crypto?.randomUUID?.() || Date.now().toString(36) + Math.random().toString(36).slice(2));
  const element = (tag, className, text) => { const node = document.createElement(tag); if (className) node.className = className; if (text !== undefined) node.textContent = text; return node; };
  const button = (text, callback, className = '') => { const node = element('button', className, text); node.type = 'button'; node.addEventListener('click', event => { event.stopPropagation(); callback(); }); return node; };
  const saved = () => api?.getDocument();
  const isReadOnly = () => !saved() || api.getReadOnly();
  function error(message) { const target = panel?.querySelector('[data-folder-status]'); if (target) { target.textContent = message; target.setAttribute('role', 'alert'); } else api?.announce(message); }
  function releaseGrid() { for (const item of panel?.querySelectorAll('[data-folder-child]') || []) api.release?.(item.dataset.folderChild); }
  function dismiss(restoreFocus = false) {
    releaseGrid(); panel?.remove(); panel = null; currentFolder = null; mode = '';
    if (restoreFocus && panelAnchor?.isConnected) panelAnchor.focus(); panelAnchor = null;
  }
  function place() {
    if (!panel) return;
    const rect = panelAnchor?.getBoundingClientRect?.() || { left: host.innerWidth / 2, right: host.innerWidth / 2, top: 72, bottom: 72 };
    const width = Math.min(mode === 'manage' ? 440 : 370, Math.max(200, host.innerWidth - 24));
    panel.style.width = width + 'px'; panel.style.maxHeight = Math.max(120, host.innerHeight - 24) + 'px';
    const height = Math.min(panel.scrollHeight, host.innerHeight - 24);
    panel.style.left = Math.max(12, Math.min(rect.left, host.innerWidth - width - 12)) + 'px';
    panel.style.top = Math.max(12, Math.min(rect.bottom + 8, host.innerHeight - height - 12)) + 'px';
  }
  function openPanel(title, anchor, nextMode, folderId = null) {
    dismiss(); mode = nextMode; panelAnchor = anchor; currentFolder = folderId;
    panel = element('section', 'home-folder-panel'); panel.setAttribute('role', 'dialog'); panel.setAttribute('aria-label', title);
    const header = element('header', 'home-folder-header'); const heading = element('h2', '', title); header.append(heading, button('×', () => dismiss(true), 'home-folder-close'));
    header.lastChild.setAttribute('aria-label', 'Close ' + title); panel.append(header);
    const body = element('div', 'home-folder-body'); panel.append(body);
    const status = element('p', 'home-folder-status'); status.dataset.folderStatus = 'true'; status.setAttribute('aria-live', 'polite'); panel.append(status);
    document.body.append(panel); return body;
  }
  function field(body, label, maxLength, placeholder = '') {
    const group = element('label', 'home-folder-field', label); const input = element('input'); input.maxLength = maxLength; input.placeholder = placeholder; group.append(input); body.append(group); return input;
  }
  function transact(change, message, closeOnSuccess = false) {
    if (isReadOnly() || pending) return;
    try {
      const original = saved(), candidate = change(original); const requestId = uid('folder-save');
      pending = { requestId, message, closeOnSuccess };
      api.post('folders.save', candidate, requestId);
      error('Saving…'); for (const control of panel?.querySelectorAll('button,input,select') || []) control.disabled = true;
    } catch (failure) { pending = null; error(failure.message || 'Folder changes could not be saved.'); }
  }
  function render(container) {
    if (!api || !saved()) return;
    const folders = (saved().folders || []).filter(folder => folder.deckId === api.getDeck());
    const alive = new Set(folders.map(folder => folder.id));
    for (const node of container.querySelectorAll('[data-folder-id]')) if (!alive.has(node.dataset.folderId)) { api.release?.(node.dataset.folderId); node.remove(); }
    for (const folder of folders) {
      const children = saved().links.filter(link => link.folderId === folder.id);
      const visual = api.visual ? api.visual(folder) : folder;
      const signature = JSON.stringify([folder.showInSidebar,visual, children.slice(0, 4).map(link => [link.id, link.name, link.icon, link.iconData])]);
      let tile = Array.from(container.children).find(node => node.dataset.folderId === folder.id);
      if (tile?.dataset.signature === signature) { container.append(tile); continue; }
      if (tile) { api.release?.(folder.id); tile.remove(); }
      tile = element('div', 'shortcut home-folder-shortcut'); tile.dataset.shortcutId = tile.dataset.folderId = folder.id; tile.dataset.signature = signature; tile.dataset.sidebarPinned=String(!!folder.showInSidebar);
      const open = button('', () => openGrid(folder.id, open), 'shortcut-tile home-folder-tile'); open.setAttribute('aria-label', 'Open folder ' + folder.name); open.setAttribute('aria-haspopup', 'dialog'); open.title = folder.name;
      if (visual.appearance?.kind && visual.appearance.kind !== 'icon') api.paint(visual, open);
      else {
        const glyph = document.createElementNS('http://www.w3.org/2000/svg', 'svg'); glyph.setAttribute('class', 'home-folder-glyph'); glyph.setAttribute('viewBox', '0 0 48 48'); glyph.setAttribute('aria-hidden', 'true');
        const path = document.createElementNS('http://www.w3.org/2000/svg', 'path'); path.setAttribute('d', 'M5 12h13l5 5h20v24H5z'); path.setAttribute('fill', 'currentColor'); path.setAttribute('fill-opacity', '.12'); path.setAttribute('stroke', 'currentColor'); path.setAttribute('stroke-width', '2'); path.setAttribute('stroke-linejoin', 'round'); glyph.append(path); open.append(glyph);
        if (children.length) { const previews = element('span', 'home-folder-previews'); previews.setAttribute('aria-hidden', 'true'); for (const link of children.slice(0, 4)) previews.append(api.icon(link)); open.append(previews); }
      }
      const dragged=()=>{const id=api.getDraggedId?.();return !isReadOnly()&&saved().links.some(link=>link.id===id&&link.deckId===folder.deckId&&link.folderId!==folder.id)?id:null;};
      open.addEventListener('dragover',event=>{if(!dragged())return;event.preventDefault();event.stopPropagation();event.dataTransfer.dropEffect='move';open.classList.add('folder-drop-target');});
      open.addEventListener('dragleave',()=>open.classList.remove('folder-drop-target'));
      open.addEventListener('drop',event=>{open.classList.remove('folder-drop-target');const id=dragged();if(!id||event.dataTransfer?.getData('text/plain')!==id)return;event.preventDefault();event.stopPropagation();api.endDrag?.();transact(value=>operations.move(value,id,folder.id),'Website moved into '+folder.name+'.');});
      open.addEventListener('contextmenu', event => { event.preventDefault(); event.stopPropagation(); openMenu(folder.id, open); });
      open.addEventListener('keydown', event => { if (event.key === 'ContextMenu' || event.key === 'F10' && event.shiftKey) { event.preventDefault(); openMenu(folder.id, open); } });
      const label = element('span', 'shortcut-label', folder.name); label.title = folder.name;
      const options = button('···', () => openMenu(folder.id, options), 'shortcut-options'); options.setAttribute('aria-label', 'Options for folder ' + folder.name); options.setAttribute('aria-haspopup', 'menu');
      tile.append(open, label, options); container.append(tile);
    }
    if (currentFolder && !alive.has(currentFolder)) dismiss();
    else if (currentFolder && panel && !panelAnchor?.isConnected) {
      panelAnchor = Array.from(container.children).find(node => node.dataset.folderId === currentFolder)?.querySelector('.shortcut-tile'); place();
    }
  }
  function openAdd(anchor) {
    if (isReadOnly()) return;
    const body = openPanel('Add', anchor, 'add');
    const website = button('Website', () => { dismiss(); api.openWebsite(); }, 'home-folder-action'); website.disabled = saved().links.length >= 28;
    const folder = button('Folder', () => createFolder(anchor), 'home-folder-action'); folder.disabled = (saved().folders || []).length >= 12;
    body.append(website, folder); place(); (website.disabled ? folder : website).focus();
  }
  function createFolder(anchor) {
    const body = openPanel('Create folder', anchor, 'create'); const input = field(body, 'Folder name', 40, 'Research');
    const submit = button('Create folder', () => transact(value => operations.create(value, input.value, api.getDeck(), uid('folder')), 'Folder created.', true), 'home-folder-action');
    input.addEventListener('keydown', event => { if (event.key === 'Enter') { event.preventDefault(); submit.click(); } }); body.append(submit); place(); input.focus();
  }
  function openGrid(id, anchor) {
    const folder = folderOf(saved(), id); const body = openPanel(folder.name, anchor, 'grid', id);
    const links = saved().links.filter(link => link.folderId === id); const grid = element('div', 'home-folder-grid');
    for (const link of links) {
      const entry = element('a', 'home-folder-child'); entry.href = link.url; entry.dataset.folderChild = link.id; entry.title = link.name; entry.setAttribute('aria-label', link.name);
      const cover = element('span', 'home-folder-child-cover'); api.paint(api.visual ? api.visual(link) : link, cover);
      entry.append(cover, element('span', 'home-folder-child-name', link.name)); entry.addEventListener('click', event => { api.navigate(event); dismiss(); }); grid.append(entry);
    }
    body.append(grid);
    if (!links.length) body.append(element('p', 'home-folder-empty', 'This folder has no websites yet.'));
    if (!isReadOnly()) body.append(button(links.length ? 'Manage websites' : 'Add website', () => openManage(id, anchor), 'home-folder-action'));
    place(); (grid.firstChild || body.querySelector('button') || panel.querySelector('button'))?.focus();
  }
  function openMenu(id, anchor) {
    const folder = folderOf(saved(), id); const body = openPanel(folder.name, anchor, 'menu', id); body.setAttribute('role', 'menu');
    const addAction = (title, action) => { const control = button(title, action, 'home-folder-action'); control.setAttribute('role', 'menuitem'); control.disabled = isReadOnly(); body.append(control); };
    addAction('Rename', () => {
      const area = openPanel('Rename folder', anchor, 'rename', id); const input = field(area, 'Folder name', 40); input.value = folder.name;
      const submit = button('Save name', () => transact(value => operations.rename(value, id, input.value), 'Folder renamed.', true), 'home-folder-action'); area.append(submit);
      input.addEventListener('keydown', event => { if (event.key === 'Enter') { event.preventDefault(); submit.click(); } }); place(); input.focus(); input.select();
    });
    addAction('Change folder icon', () => {dismiss();api.openAppearance?.(id);});
    addAction('Manage websites', () => openManage(id, anchor));
    const pinned=api.sidebarPinned?api.sidebarPinned(folder):folder.showInSidebar;
    addAction(pinned ? 'Hide in sidebar' : 'Show in sidebar', () => {
      if(!api.setSidebar){transact(value=>operations.pin(value,id,!pinned),'Sidebar folder updated.',true);return;}
      if(isReadOnly()||pending)return;
      const requestId=uid('folder-pin');pending={requestId,message:'Sidebar folder updated.',closeOnSuccess:true};
      try { api.setSidebar(id,!pinned,requestId);error('Saving?'); }
      catch(failure){pending=null;error(failure.message||'Sidebar placement could not be saved.');}
    });
    addAction('Delete folder', () => { if (host.confirm('Delete “' + folder.name + '”? Its websites will return to the deck.')) transact(value => operations.remove(value, id), 'Folder deleted. Its websites are back in the deck.', true); });
    place(); body.firstChild?.focus();
  }
  function openManage(id, anchor) {
    const folder = folderOf(saved(), id); const body = openPanel('Manage ' + folder.name, anchor, 'manage', id);
    const members = element('div', 'home-folder-members');
    for (const link of saved().links.filter(link => link.folderId === id)) {
      const row = element('div', 'home-folder-member'); const name = element('span', '', link.name); name.title = link.url;
      const back = button('Move to deck', () => transact(value => operations.move(value, link.id, null), link.name + ' moved to the deck.'));
      back.setAttribute('aria-label', 'Move ' + link.name + ' back to its deck');
      const edit = button('Edit', () => { dismiss(); api.openWebsite(link.id); }); edit.setAttribute('aria-label', 'Edit ' + link.name);
      const remove = button('Delete', () => { if (host.confirm('Delete the saved website “' + link.name + '”?')) transact(value => operations.deleteWebsite(value, link.id), 'Website deleted.'); }); remove.setAttribute('aria-label', 'Delete website ' + link.name);
      row.append(name, edit, back, remove); members.append(row);
    }
    if (!members.children.length) members.append(element('p', 'home-folder-empty', 'No websites in this folder.')); body.append(members);
    const choices = saved().links.filter(link => link.deckId === folder.deckId && link.folderId !== id);
    if (choices.length) {
      const label = element('label', 'home-folder-field', 'Move an existing website into this folder'); const select = element('select');
      for (const link of choices) { const option = element('option', '', link.name); option.value = link.id; select.append(option); } label.append(select); body.append(label);
      body.append(button('Move website into folder', () => transact(value => operations.move(value, select.value, id), 'Website moved into folder.'), 'home-folder-action'));
    }
    const form = element('form', 'home-folder-new-site'); form.append(element('h3', '', 'Add a website'));
    const name = field(form, 'Website name', 40, 'Reference'); const address = field(form, 'Website address', 2048, 'example.com');
    const submit = element('button', 'home-folder-action', 'Add website'); submit.type = 'submit'; submit.disabled = saved().links.length >= 28; form.append(submit);
    form.addEventListener('submit', event => { event.preventDefault(); transact(value => operations.addWebsite(value, id, name.value, address.value, uid('shortcut')), 'Website added to folder.'); });
    body.append(form); place(); (body.querySelector('button') || name).focus();
  }
  function accept(values) {
    if (!api) return;
    const own = pending && values.requestId === pending.requestId;
    if (own) { const complete = pending; pending = null; api.announce(complete.message); if (complete.closeOnSuccess) dismiss(); }
    if (!panel || !currentFolder) return;
    const folder = saved()?.folders?.find(item => item.id === currentFolder); if (!folder) { dismiss(); return; }
    const id = currentFolder, anchor = panelAnchor;
    if (mode === 'grid') openGrid(id, anchor);
    else if (mode === 'manage' && own) openManage(id, anchor);
    else if (mode === 'manage' || mode === 'rename') { for (const control of panel.querySelectorAll('button,input,select')) control.disabled = false; if (!own) error('Folders changed in another window. Review the latest websites before saving.'); }
  }
  function receive(values) {
    if (values.status !== 'error' || !pending || values.requestId !== pending.requestId) return false;
    pending = null;
    if (values.document) api.receiveDocument?.({ ...values, readOnly: api.getReadOnly() });
    for (const control of panel?.querySelectorAll('button,input,select') || []) control.disabled = false;
    error(values.message || 'Folder changes were not saved. Review the latest state and retry.'); return true;
  }
  document.addEventListener('pointerdown', event => { if (panel && !panel.contains(event.target) && !panelAnchor?.contains?.(event.target)) dismiss(); });
  document.addEventListener('keydown', event => {
    if (!panel) return;
    if (event.key === 'Escape') { event.preventDefault(); event.stopPropagation(); dismiss(true); return; }
    if (event.key === 'Tab') { const controls = [...panel.querySelectorAll('button,input,select,a[href]')].filter(node => !node.disabled); if (!controls.length) return; const first = controls[0], last = controls[controls.length - 1]; if (event.shiftKey && document.activeElement === first) { event.preventDefault(); last.focus(); } else if (!event.shiftKey && document.activeElement === last) { event.preventDefault(); first.focus(); } }
  }, true);
  host.addEventListener('resize', place); host.addEventListener('scroll', place, { passive: true });
  host.corionHomeFolders = Object.freeze({ configure(value) { api = value; }, render, openAdd, accept, receive, dismiss, openGrid, openManage });
})(typeof window === 'undefined' ? null : window);
