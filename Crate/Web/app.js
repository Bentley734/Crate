'use strict';

const $ = s => document.querySelector(s);
const app = $('#app'), panel = $('#panel'), bridge = window.chrome.webview;
const post = (type, data = {}) => bridge.postMessage({type, ...data});
const esc = val => String(val ?? '').replace(/[&<>"']/g, ch => ({
  '&':'&amp;', '<':'&lt;', '>':'&gt;', '"':'&quot;', "'":'&#39;'
}[ch]));
const num = n => Number(n).toLocaleString();
const amount = (n, unit) => `${num(n)} ${unit}${n === 1 ? '' : 's'}`;
const bytes = n => n < 1024 ? n+' B' : n < 1048576 ? (n/1024).toFixed(0)+' KB' :
  n < 1073741824 ? (n/1048576).toFixed(1)+' MB' : (n/1073741824).toFixed(2)+' GB';
const time = s => s ? Math.floor(s/60)+':'+String(s%60).padStart(2,'0') : '—';
const label = (a, b) => [a, b].filter(Boolean).join('  ·  ');
const names = {albums:'Albums', artists:'Artists', tracks:'Tracks', playlists:'Playlists',
  folders:'Folders', local:'Folders', downloads:'Downloads'};
const symbols = {albums:'album', artists:'artist', tracks:'track', playlists:'playlist',
  folders:'folder', downloads:'downloads'};
const brand = '<div class="brand"><img src="crate.png" alt="">Crate</div>';
const btn = (action, text, glyph, cls = 'btn') =>
  `<button data-act="${action}" class="${cls}">${glyph ? icon(glyph,18) : ''}${text}</button>`;
const tool = (action, glyph, title, attrs = '') =>
  `<button data-act="${action}" class="tool" title="${esc(title)}" aria-label="${esc(title)}" ${attrs}>${icon(glyph,18)}</button>`;
const loading = `<span class="spinner"></span>`;
const folderTab = () => view.tab === 'folders' || view.tab === 'local';
const head = () => view.path.at(-1);
const currentServer = () => state.servers.find(s => s.id === state.server)?.name ?? '';
const currentSection = () => state.sections.find(s => s.id === state.section)?.name ?? '';
const fresh = tab => ({tab, path:[], query:'', sort:'name', offset:0, scroll:0});
let state = {}, jobs = [], view = fresh('albums'), page = null, seq = 0, grid = true;
let searchTimer, toastTimer, waitTimer, previous = [], forward = [];
const selected = new Set();
let update = {status:'idle', auto:true, current:'', latest:''};
const updateEntry = `<button class="update-entry" data-act="updates" hidden>${icon('update',18)}<span>Updates</span></button>`;

function notify(text, queueLink = false) {
  const el = $('#toast');
  el.innerHTML = `${icon(queueLink ? 'check' : 'info')}<span>${esc(text)}</span>${queueLink ?
    btn('queue','View downloads',null,'link') : ''}${tool('dismiss','close','Dismiss')}`;
  el.hidden = false;
  clearTimeout(toastTimer);
  toastTimer = setTimeout(() => el.hidden = true, 4600);
}
function destination(browse = false) {
  return `<div class="destination">${icon('folder',21)}
    <div><small>Download folder</small><strong class="location" title="${esc(state.destination)}">${esc(state.destination)}</strong></div>
    ${browse ? btn('browseDownloads','Browse files','folder') : ''}${btn('destination','Change',null,'link')}</div>`;
}
function choices() {
  const group = (title, items, selectedId, action, glyph) => items.length ?
    `<div class="choices"><small>${title}</small>${items.map(x => `<button data-act="${action}" data-id="${esc(x.id)}"
      class="choice ${selectedId === x.id ? 'current':''}">${icon(glyph)}<span>${esc(x.name)}</span>
      ${icon(selectedId === x.id ? 'check':'right',16)}</button>`).join('')}</div>` : '';
  return group('Server',state.servers,state.server,'server','server') +
    group('Music library',state.sections,state.section,'section','album');
}
function welcome() {
  const {stage, connected, message} = state;
  let content;
  if (stage === 'welcome') content = `<h1>Your Plex music,<br><em>on your PC.</em></h1>
    <p>Download tracks, albums, artists and playlists in their original quality, or browse your files by folder.</p>
    <div class="actions">${btn('link','Connect Plex','plex','btn primary')}${btn('local','Browse this PC','folder')}</div>
    ${btn('demo','Explore the sample library '+icon('arrow',15),null,'link preview')}`;
  else if (stage === 'pin') content = `<h1>Link your account</h1>
    <p>Enter this code at <b>plex.tv/link</b>. Crate will connect automatically once you approve.</p>
    <div class="code">${[...state.code].map(c=>`<b>${esc(c)}</b>`).join('')}</div>
    <div class="actions">${btn('openLink','Open plex.tv/link','open','btn primary')}${btn('cancelLink','Cancel')}</div>`;
  else if (stage === 'loading') content = `<div class="waiting">${loading}<h2>${esc(message)}</h2></div>
    ${btn(connected?'signout':'cancelLink',connected?'Disconnect':'Cancel')}`;
  else content = `<h1>${stage === 'choose' ? esc(message) : 'Couldn’t connect'}</h1>
    ${stage === 'error' ? `<p>${esc(message)}</p>` : ''}${choices()}
    <div class="actions">${stage === 'error' ? btn(connected?'refresh':'link','Try again','refresh','btn primary') : ''}
    ${btn(connected?'signout':'cancelLink',connected?'Disconnect':'Back')}</div>`;
  app.innerHTML = `<div class="welcome"><header>${brand}${updateEntry}</header>
    <section class="onboard ${stage}"><div class="intro">${content}</div>
    <div class="artwork"><img src="crate.png" alt=""></div></section>
    <footer>${destination()}</footer></div>`;
  renderUpdates();
  document.body.dataset.ready = 'true';
}

function updateSection() {
  return `<section id="updates" aria-label="App updates">
    <div class="update-line">
      <div><strong id="updateVersion"></strong><small id="updateChecked"></small></div>
      ${btn('checkUpdates','Check for updates','refresh')}
    </div>
    <div class="update-info">
      <div id="updateRelease" class="update-line">
        <strong id="updateLatest"></strong>
        ${btn('releasePage','View on GitHub','open','link')}
      </div>
      <div id="updateNotes" tabindex="0" role="region" aria-label="Release notes"></div>
      <p id="updateStatus" role="status"></p>
      <div id="updateTransfer" class="update-line">
        <progress id="updateProgress" max="100" aria-label="Update download"></progress>
        <span id="updatePercent"></span>${btn('cancelUpdate','Cancel')}
      </div>
      ${btn('installUpdate','Update and restart','update','btn primary')}
    </div>
    <label class="update-line update-auto">
      <span>Check automatically<small>On launch and every 24 hours</small></span>
      <input id="autoUpdates" type="checkbox" role="switch">
    </label>
  </section>`;
}

function updatesDialog() {
  panel.innerHTML = `<div class="panel-head"><h2 id="panel-title">Updates</h2>${tool('close','close','Close updates')}</div>
    ${updateSection()}`;
  renderUpdates();
  if (!panel.open) panel.showModal();
}

// Keep this independent of the library state so navigation doesn't interrupt an update.
function renderUpdates() {
  const {status, current, latest, checked, message, notes, auto} = update;
  const checking = status === 'checking', downloading = status === 'downloading';
  const installing = status === 'installing', error = status === 'error';
  const available = !!latest && (status === 'available' || error);
  const progress = Math.max(0, Math.min(100, Number(update.progress) || 0));
  const entry = $('[data-act=updates]');
  if (entry) {
    entry.hidden = !entry.closest('header') && !available && !downloading && !installing;
    entry.classList.toggle('highlight', available || downloading || installing);
    entry.querySelector('span').textContent = downloading ? `Updating ${progress}%` :
      installing ? 'Installing…' : available ? 'Update available' : 'Updates';
  }
  const section = $('#updates');
  if (!section) return;
  section.dataset.status = status;
  const text = (selector, value) => {
    const el = $(selector);
    if (el.textContent !== value) el.textContent = value;
    el.hidden = !value;
  };
  text('#updateVersion', current ? `Crate ${current} installed` : 'Crate');
  text('#updateChecked', checked ? 'Last checked '+checked : '');
  const check = $('[data-act=checkUpdates]');
  check.disabled = checking || !current;
  check.hidden = downloading || installing;
  check.lastChild.textContent = checking ? 'Checking…' : error && !latest ? 'Try again' : 'Check for updates';
  $('#autoUpdates').checked = !!auto;
  $('#autoUpdates').disabled = !current || installing;
  $('#updateRelease').hidden = !available && !error;
  text('#updateLatest', available ? `Crate ${latest} available` : error ? 'Update failed' : '');
  // GitHub release text is untrusted. Preserve line breaks without interpreting markup.
  text('#updateNotes', available && notes ? notes : '');
  const fallback = {current:'Crate is up to date.', error:'Try checking for updates again.',
    downloading:`Downloading Crate ${latest}…`, installing:'Installing the update and restarting Crate…'};
  text('#updateStatus', message || fallback[status] || '');
  $('#updateTransfer').hidden = !downloading;
  $('#updateProgress').value = progress;
  text('#updatePercent', progress+'%');
  $('[data-act=installUpdate]').hidden = !available;
  $('.update-info').hidden = !available && !error && !downloading && !installing && $('#updateStatus').hidden;
  panel.querySelector('[data-act=close]').hidden = installing;
}

function settings() {
  const connected = state.stage === 'library';
  panel.innerHTML = `<div class="panel-head"><h2 id="panel-title">Settings</h2>${tool('close','close','Close settings')}</div>
    ${state.demo ? '<p>You’re exploring the sample library. Downloads here save short, original WAV samples to your PC.</p>' :
      connected ? choices() : '<p>Connect Plex to choose a server and music library.</p>'}
    ${destination()}<h3 class="update-heading">Updates</h3>${updateSection()}<div class="actions">
    ${connected ? btn('signout',state.demo?'Leave sample library':'Disconnect Plex','exit') : btn('link','Connect Plex','plex','btn primary')}
    ${btn('close','Done')}</div>`;
  renderUpdates();
  panel.showModal();
}

function nav(tab) {
  const active = view.tab === tab || tab === 'folders' && view.tab === 'local';
  return `<button data-nav="${tab}" ${active?'aria-current="page"':''}>${icon(symbols[tab],20)}${names[tab]}
    ${tab === 'downloads' ? '<span id="badge" hidden></span>' : ''}</button>`;
}

function show() {
  clearTimeout(searchTimer);
  clearTimeout(waitTimer);
  seq++;
  selected.clear();
  page = null;
  if (state.stage !== 'library' && view.tab !== 'local') { welcome(); return; }
  const connected = state.stage === 'library';
  const downloads = view.tab === 'downloads';
  const source = connected ? `<button class="source" data-act="settings" title="Library settings">
    <div class="dot"></div><span><strong>${esc(currentServer())}</strong><small>${esc(currentSection())}</small></span>
    ${icon('down',15)}</button>` : btn('link','Connect Plex','plex','btn primary');
  app.innerHTML = `<div class="shell">
    <aside>${brand}${source}
      <div class="nav-title">Library</div><nav>
        ${connected ? ['albums','artists','tracks','playlists'].map(nav).join('') : ''}${nav('folders')}
      </nav>
      ${connected ? '<hr><nav>'+nav('downloads')+'</nav>' : ''}
      <div class="bottom">
        ${updateEntry}
        ${state.demo ? btn('signout','Exit sample','exit','plain') : connected ? '' : btn('home','Welcome','left','plain')}
        ${btn('settings','Settings','gear','plain')}
      </div>
    </aside>
    <main>
      <header class="bar"><div class="steps">
        ${tool('back','left','Back (Alt+Left)', previous.length?'':'disabled')}
        ${tool('forward','right','Forward (Alt+Right)', forward.length?'':'disabled')}
      </div>
      ${downloads ? '<div class="grow"></div>' : `<label class="search">${icon('search',18)}
        <input type="text" id="search" autocomplete="off" maxlength="240" aria-label="Search this view"
          placeholder="Search ${head() ? 'this '+typeLabel(head().kind) : folderTab()?'this folder':names[view.tab].toLowerCase()}"
          value="${esc(view.query)}"><kbd>Ctrl K</kbd>${tool('clearSearch','close','Clear search')}</label>`}
      <div class="bar-right">${downloads ? '' : tool('refresh','refresh',view.tab==='local'?'Reload folder':'Refresh Plex library')}
        ${tool('openFolder','folder','Open download folder')}</div></header>
      <section id="workspace"></section>
    </main></div>`;
  renderUpdates();
  queueBadge();
  if (downloads) renderQueue();
  else requestPage();
}

function go(next, replace = false) {
  if (!replace) {
    saveScroll();
    previous.push(view);
    if (previous.length > 60) previous.shift();
    forward = [];
  }
  view = next;
  show();
}
function saveScroll() { view.scroll = $('#scroll')?.scrollTop ?? 0; }
function step(from, to) {
  if (!from.length) return;
  saveScroll();
  to.push(view);
  view = from.pop();
  show();
}

function requestPage() {
  clearTimeout(waitTimer);
  clearTimeout(searchTimer);
  const {tab, query, sort, offset} = view;
  const request = {seq:++seq, tab, query, sort, offset, id:head()?.id || ''};
  post('list', request);
  waitTimer = setTimeout(() => {
    if ($('#workspace')) $('#workspace').innerHTML = `<div class="empty">${loading}Loading…</div>`;
  },250);
}
function typeLabel(kind) { return kind === 'localFolder' ? 'folder' : kind; }
function sortControls(tiles) {
  const detail = head()?.kind;
  const options = {name:'Name A–Z', reverse:'Name Z–A'};
  if (['playlist','album'].includes(detail)) options.order = detail === 'album' ? 'Track order' : 'Playlist order';
  if (!folderTab() && view.tab !== 'playlists' && (view.tab !== 'artists' || detail)) {
    options.artist = 'Artist';
    options.year = 'Newest year';
  }
  if (folderTab() || view.tab === 'tracks') options.size = 'Largest first';
  return `<div class="controls">
    <label class="sort">${icon('sort',17)}<select aria-label="Sort by" id="sort">${
      Object.entries(options).map(([value,name])=>`<option value="${value}" ${view.sort===value?'selected':''}>${name}</option>`).join('')
    }</select>${icon('down',13)}</label>
    ${tiles ? `<div class="layout">${tool('grid','grid','Grid view',`aria-pressed="${grid}"`)}
      ${tool('list','list','List view',`aria-pressed="${!grid}"`)}</div>` : ''}</div>`;
}

function cover(item) {
  const kind = item.kind;
  const placeholder = icon(kind,32);
  const art = item.art;
  let img = '';
  if (art?.startsWith('demo-')) {
    const cell = [3,13,14,4,7,6,12,5,1,8,11,0,10,9,2][Number(art.slice(5))];
    img = `<i class="sample" style="background-position:${cell%5*25}% ${Math.floor(cell/5)*50}%"></i>`;
  } else if (art) img = `<img loading="lazy" alt="" src="/art/${encodeURIComponent(art)}">`;
  return `<span class="cover ${kind}">${placeholder}${img}</span>`;
}
function downloadTool(e) {
  return tool('download','download','Download '+e.name,`data-id="${esc(e.id)}"`);
}
function checkbox(row) {
  return `<input type="checkbox" aria-label="Select ${esc(row.name)}" data-pick="${esc(row.id)}"
    ${selected.has(row.id)?'checked':''}>`;
}
function subtitle(row) {
  if (row.kind === 'artist') return label(amount(row.albums,'album'),amount(row.count,'track'));
  if (row.kind === 'album') return row.artist || 'Unknown artist';
  return amount(row.count,'track');
}
function tilesHtml(items) {
  return `<div class="tiles">${items.map(row=>`<article class="tile">
    <button class="tile-body" data-act="open" data-id="${esc(row.id)}" title="${esc(row.name)}">
      ${cover(row)}<strong>${esc(row.name)}</strong><small>${esc(subtitle(row))}</small>
    </button>${downloadTool(row)}${checkbox(row)}
  </article>`).join('')}</div>`;
}

function tableHtml(items, groups) {
  const disk = view.tab === 'local';
  const folder = folderTab();
  const detail = head()?.kind;
  const listClass = folder ? 'files' : groups ? 'groups' : 'songs';
  const fields = folder ? '<span>Name</span><span>Type</span><span>Size</span>' :
    groups ? '<span>Name</span><span>Tracks</span><span>Year</span>' :
    `<span>Title</span><span>Album</span><span>Format</span><span>${icon('clock',16)}</span>`;
  return `<div class="table ${listClass}"><div class="row columns">
    ${disk ? '' : '<input type="checkbox" id="all" aria-label="Select all on this page">'}${fields}<span></span>
  </div>${items.map(row=>{
    const id = esc(row.id), name = esc(row.name);
    const dir = ['folder','localFolder'].includes(row.kind);
    const action = `data-act="${row.kind === 'localFile'?'reveal':'open'}" data-id="${id}"`;
    let data;
    if (folder) {
      const type = dir ? 'Folder' : (row.name.match(/\.([^.]{1,9})$/)?.[1]?.toUpperCase() || 'File');
      data = `<button ${action} class="filename ${dir?'dir':''}" title="${name}">${icon(dir?'folder':'file',20)}<span>${name}</span></button>
        <span>${esc(type)}</span><span>${dir && disk?'—':bytes(row.size)}</span>`;
    } else if (groups) {
      data = `<button ${action} class="record">${cover(row)}<span><strong>${name}</strong><small>${esc(subtitle(row))}</small></span></button>
        <span>${num(row.count)}</span><span>${row.year || '—'}</span>`;
    } else {
      data = `<div class="record">${detail ? `<span class="number">${row.number || '–'}</span>` : ''}
        ${detail === 'album'?'':cover(row)}<span><strong title="${name}">${name}</strong><small>${esc(row.artist)}</small></span>
        </div><span title="${esc(row.album)}">${esc(row.album)}</span><span class="format">${esc(row.format || '—')}</span>
        <span>${time(row.seconds)}</span>`;
    }
    const end = disk ? tool(dir?'open':'reveal',dir?'right':'open',dir?'Browse folder':'Show in Explorer',`data-id="${id}"`) : downloadTool(row);
    return `<div class="row ${disk?'disk':''}">${disk?'':checkbox(row)}${data}${end}</div>`;
  }).join('')}</div>`;
}

function folderControls() {
  const disk = view.tab === 'local';
  return `<div class="folder-controls">
    <div class="switch">
      ${state.stage === 'library'?`<button data-act="plexFolders" aria-pressed="${!disk}">${icon('server',16)}Plex server</button>`:''}
      <button data-act="pcFolders" aria-pressed="${disk}">${icon('pc',16)}This PC</button>
    </div>
    ${disk?btn('local','Choose folder','folder')+tool('explore','open','Open current folder in Explorer'):''}
  </div>`;
}

function breadcrumbs() {
  if (!view.path.length && !folderTab()) return '';
  const folder = folderTab(), disk = view.tab === 'local';
  const root = folder && page.path ? (disk ? state.local : page.path) : names[view.tab];
  const parts = [{name:root},...view.path];
  return `<div class="crumbs">${parts.map((part,i) =>
    `${i ? icon('right',13) : folder ? icon('folder',16) : ''}
    <button title="${esc(part.name)}" data-act="crumb" data-depth="${i}" ${i===parts.length-1?'disabled':''}>${esc(part.name)}</button>`
  ).join('')}</div>`;
}

function details(parent) {
  const detail = parent.kind;
  const sub = [parent.artist, parent.year, parent.albums && amount(parent.albums,'album'), amount(parent.count,'track'),
    parent.size && bytes(parent.size)].filter(Boolean).join('  ·  ');
  return `<div class="details">${detail === 'folder' ? '' : cover(parent)}
    <div><small>${detail}</small><h2 title="${esc(parent.name)}">${esc(parent.name)}</h2><p>${esc(sub)}</p></div>
    <button class="btn primary" data-act="download" data-id="${esc(parent.id)}" ${parent.count?'':'disabled'}>
      ${icon('download',17)}Download ${detail}</button></div>`;
}

function renderPage() {
  const items = page.items, parent = page.parent;
  const groups = !folderTab() && view.tab !== 'tracks' && !['album','playlist'].includes(parent?.kind);
  const title = folderTab() ? 'Folders' : parent?.kind === 'artist' ? 'Albums' :
    parent ? 'Tracks' : names[view.tab];
  const summary = view.query ? amount(page.total,'result') : num(page.total);
  const empty = `<div class="empty">${icon(view.query?'search':symbols[view.tab] || 'folder',34)}
    <h3>${view.query ? 'No matches found' : folderTab()?'This folder is empty':'No '+title.toLowerCase()+' here'}</h3>
    ${view.query ? btn('clearSearch','Clear search') : ''}</div>`;
  const content = !items.length ? empty : groups && grid ? tilesHtml(items) : tableHtml(items,groups);
  const pages = page.total > items.length ? `<div class="pager">${tool('prevPage','left','Previous page',page.offset?'':'disabled')}
    ${num(page.offset+1)}–${num(page.offset+items.length)} of ${num(page.total)}
    ${tool('nextPage','right','Next page',page.offset+items.length<page.total?'':'disabled')}</div>` : '';
  const heading = `<div class="heading"><h2>${title} <span>${summary}</span></h2>${sortControls(groups)}</div>`;
  $('#workspace').innerHTML = `<div id="scroll">
    ${folderTab() ? heading+folderControls() : ''}
    ${breadcrumbs()}${parent ? details(parent) : ''}
    ${folderTab() ? '' : heading}
    ${page.note ? `<div class="note">${icon('info',17)}${esc(page.note)}</div>` : ''}
    ${content}${pages}</div><div id="selection" hidden></div>`;
  $('#scroll').scrollTop = view.scroll;
  updateSelection();
  document.body.dataset.ready = 'true';
}
function updateSelection() {
  const bar = $('#selection');
  if (!bar) return;
  const n = selected.size;
  bar.hidden = !n;
  if (n) bar.innerHTML = `${tool('unselect','close','Clear selection')}<strong>${num(n)} selected</strong>
    ${btn('downloadPicked','Download selected','download','btn primary')}`;
  if ($('#all')) {
    const visible = page.items.filter(x => selected.has(x.id)).length;
    $('#all').checked = visible === page.items.length;
    $('#all').indeterminate = visible > 0 && visible < page.items.length;
  }
}

function queueBadge() {
  const count = jobs.filter(x => x.status === 'running' || x.status === 'queued').length;
  if (!$('#badge')) return;
  $('#badge').hidden = !count;
  $('#badge').textContent = count;
}
function renderQueue() {
  if (!$('#jobs')) {
    $('#toast').hidden = true;
    $('#workspace').innerHTML = `<div id="scroll">
      <div class="heading"><h2>Downloads</h2>${btn('clear','Clear finished',null,'link')}</div>
      ${destination(true)}<div id="jobs"></div></div>`;
  }
  $('#jobs').innerHTML = jobs.map(j => {
    const active = ['running','queued'].includes(j.status);
    const error = j.error && j.status==='failed';
    const open = tool('openFolder','folder','Open download folder',`data-id="${j.id}"`);
    const status = {running:'Downloading',queued:'Queued',failed:'Failed',completed:'Complete',canceled:'Canceled'}[j.status];
    const action = j.status === 'completed' ? '' : active ?
      tool('cancel','close','Cancel download',`data-id="${j.id}"`) : tool('retry','refresh','Retry unfinished files',`data-id="${j.id}"`);
    return `<article class="job ${j.status}">
      <div class="job-title"><strong title="${esc(j.title)}">${esc(j.title)}</strong><span>${status}</span>${open}${action}</div>
      <small>${num(j.done)} of ${amount(j.total,'track')}${j.existing ? ' · '+num(j.existing)+' already saved':''}
      ${j.current?' · '+esc(j.current):''}</small>
      ${active ? `<progress value="${j.progress}" max="1"></progress>` : ''}
      ${error ? `<p>${amount(j.failed,'file')} failed. ${esc(j.error)}</p>` : ''}
      <small title="${esc(j.destination)}">${esc(j.destination)}</small></article>`;
  }).join('') || `<div class="empty">${icon('downloads',40)}<h3>No downloads yet</h3>
    <p>Choose the download arrow next to a track, album, artist or playlist.</p>${btn('albums','Browse albums')}</div>`;
  $('[data-act=clear]').disabled = !jobs.some(j=>!['queued','running'].includes(j.status));
}

function changePage(offset) {
  view.offset = offset;
  view.scroll = 0;
  requestPage();
}

document.addEventListener('click', event => {
  const b = event.target.closest('button');
  if (!b || b.disabled) return;
  let {act, nav:tab, id, depth} = b.dataset;
  if (tab) {
    if (tab === 'folders' && state.stage !== 'library') tab = 'local';
    go(fresh(tab));
    return;
  }
  switch(act) {
    case 'back': step(previous,forward); break;
    case 'forward': step(forward,previous); break;
    case 'home': previous = []; forward = []; go(fresh('albums'),true); break;
    case 'queue': $('#toast').hidden = true; go(fresh('downloads')); break;
    case 'albums': go(fresh('albums')); break;
    case 'pcFolders': state.local ? go(fresh('local')) : post('local'); break;
    case 'plexFolders': go(fresh('folders')); break;
    case 'open': {
      const row = page.items.find(x=>x.id===id);
      if (row) go({...fresh(view.tab), path:[...view.path,row], sort:['album','playlist'].includes(row.kind)?'order':'name'});
      break;
    }
    case 'crumb': go({...fresh(view.tab), path:view.path.slice(0,Number(depth))}); break;
    case 'download': case 'downloadPicked': {
      const ids = act === 'download' ? [id] : [...selected];
      post('download',{ids});
      if (act === 'downloadPicked') { selected.clear(); saveScroll(); renderPage(); }
      break;
    }
    case 'unselect': selected.clear(); saveScroll(); renderPage(); break;
    case 'prevPage': changePage(Math.max(0,page.offset-100)); break;
    case 'nextPage': changePage(page.offset+page.items.length); break;
    case 'settings': settings(); break;
    case 'updates': updatesDialog(); break;
    case 'checkUpdates': case 'installUpdate': case 'cancelUpdate': case 'releasePage': post(act); break;
    case 'close': panel.close(); break;
    case 'dismiss': $('#toast').hidden = true; break;
    case 'grid': case 'list': grid = act==='grid'; view.scroll = 0; renderPage(); break;
    case 'clearSearch': $('#search').value = ''; view.query = ''; $('#search').focus(); changePage(0); break;
    case 'refresh':
      if (view.tab === 'local' && $('#workspace')) { requestPage(); break; }
      post(act);
      break;
    case 'reloadPage': requestPage(); break;
    case 'explore': post(act,{id:head()?.id || ''}); break;
    case 'demo': case 'link': case 'cancelLink': case 'openLink':
    case 'signout': case 'server': case 'section':
      panel.close(); post(act,{id}); break;
    case 'destination': case 'local': case 'browseDownloads': case 'openFolder': case 'reveal':
    case 'cancel': case 'retry': case 'clear': post(act,{id}); break;
  }
});

document.addEventListener('input',e=>{
  if (e.target.id !== 'search') return;
  view.query = e.target.value;
  view.offset = view.scroll = 0;
  selected.clear();
  clearTimeout(searchTimer);
  searchTimer = setTimeout(requestPage,155);
});
document.addEventListener('change',e=>{
  const target = e.target, id = target.dataset.pick;
  if (target.id === 'autoUpdates') { post('autoUpdates',{enabled:target.checked}); return; }
  if (target.id === 'sort') { view.sort = target.value; changePage(0); return; }
  if (target.id === 'all') {
    page.items.forEach(x=>target.checked ? selected.add(x.id) : selected.delete(x.id));
    document.querySelectorAll('[data-pick]').forEach(el=>el.checked = target.checked);
  } else if (id) target.checked ? selected.add(id) : selected.delete(id);
  updateSelection();
});
panel.addEventListener('cancel', e => { if (update.status === 'installing') e.preventDefault(); });
document.addEventListener('keydown',e=>{
  if (panel.open) return;
  if (e.ctrlKey && ['k','f'].includes(e.key.toLowerCase()) && $('#search')) {
    e.preventDefault(); $('#search').select();
  }
  if (e.key === 'Escape') {
    if (selected.size) $('[data-act=unselect]')?.click();
    else if ($('#search')?.value) $('[data-act=clearSearch]').click();
  }
  if (e.altKey && e.key==='ArrowLeft') step(previous,forward);
  if (e.altKey && e.key==='ArrowRight') step(forward,previous);
});
document.addEventListener('error',e=>{ if (e.target.matches?.('.cover img')) e.target.remove(); },true);
bridge.addEventListener('message',({data:m})=>{
  switch (m.type) {
    case 'update':
      update = m;
      if (m.status === 'installing' && (!panel.open || $('.update-heading'))) updatesDialog();
      else renderUpdates();
      break;
    case 'state':
      state = m;
      if (m.stage === 'welcome') $('#toast').hidden = true;
      previous = []; forward = [];
      go(fresh('albums'),true);
      break;
    case 'page':
      if (m.seq !== seq) return;
      clearTimeout(waitTimer);
      if (m.error) {
        $('#workspace').innerHTML = `<div class="empty">${icon('info',32)}<p>${esc(m.error)}</p>
          ${btn('reloadPage','Retry','refresh')}${view.tab === 'local'?btn('local','Choose folder','folder'):''}</div>`;
        return;
      }
      page = m.page;
      renderPage();
      break;
    case 'queue': {
      const failed = m.jobs.find(j => j.status === 'failed' && !jobs.some(old => old.id === j.id && old.status === 'failed'));
      jobs = m.jobs;
      queueBadge();
      if (view.tab === 'downloads' && $('#workspace')) renderQueue();
      else if (failed) notify('Download failed. '+failed.error,true);
      break;
    }
    case 'queued': notify(amount(m.count,'track')+' added to downloads',true); break;
    case 'notice': notify(m.text); break;
    case 'local':
      state.local = m.path;
      previous = previous.filter(x=>x.tab!=='local');
      forward = [];
      go(fresh('local'),view.tab==='local' || state.stage!=='library');
      break;
    case 'destination':
      state.destination = m.path;
      document.querySelectorAll('.location').forEach(el=>el.title = el.textContent = m.path);
      break;
  }
});
post('init');
