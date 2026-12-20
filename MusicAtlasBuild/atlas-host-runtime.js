// Host owns the durable document. The page keeps one acknowledged baseline and coalesces later edits.
// Playlist and tag refreshes change derived data only and must never submit a new classification document.
let hostRevision = null, confirmed = null, submitted = null, draft = null, newer = null;
let requestSequence = 0, playSequence = 0, pendingPlay = null, snapshotId = '', savingTimer = 0;
const cloneDocument = value => value == null ? null : JSON.parse(JSON.stringify(value));
const equalDocument = (a, b) => JSON.stringify(a) === JSON.stringify(b);
const currentDocument = () => cloneDocument(stateDocument());

let playingId = '';
for (const [type, title] of [['import','导入分类'], ['restoreBackup','恢复备份']]) {
  const item = document.createElement('button');
  item.className = 'btn';
  item.textContent = title;
  item.dataset.transfer = type;
  item.onclick = () => atlasHost?.postMessage({type});
  if (atlasHost) $('exportBtn').before(item);
}
$('exportBtn').textContent = '导出分类';
$('newName').maxLength = 40;
function transferNotice(text) {
  if (!$('settings').open) { msg(text); return }
  let note = $('transferNotice');
  if (!note) {
    note = document.createElement('p');
    note.className = 'hint';
    note.setAttribute('role', 'status');
    note.id = 'transferNotice';
    $('exportBtn').parentElement.after(note);
  }
  note.textContent = text;
}
function markPlaying() {
  for (const song of document.querySelectorAll('.song[data-track]')) {
    if (song.dataset.track === playingId) song.setAttribute('aria-current','true');
    else song.removeAttribute('aria-current');
  }
}

for (const id of ['settings', 'songDetails']) $(id).addEventListener('close', () => {
  const box = $('atlasSaveNotice');
  if (box) document.body.append(box);
});

// The treemap intentionally collapses the long tail. Give every category a text target too,
// including labels too small to draw, without changing map expansion or the saved document.
function renderCategoryList(groups) {
  const panel = $('categoryLegend'), root = $('categoryList'), totals = counts();
  const named = ranked(activeDim, totals);
  const special = groups.filter(g => g.id.startsWith('__'));
  panel.hidden = !groups.length;
  $('categorySummary').textContent = '分类列表 · ' + (named.length + special.length) + ' 项';
  if (!panel.open) { root.replaceChildren(); return }
  const focus = root.contains(document.activeElement) ? document.activeElement.dataset.legend : null;
  const fragment = document.createDocumentFragment();
  const rows = [...named, ...special];
  let restore;
  for (const item of rows) {
    const button = document.createElement('button');
    button.className = 'btn legend-choice';
    button.dataset.legend = item.id;
    button.setAttribute('aria-pressed', String(item.id === selected));
    const dot = document.createElement('i');
    dot.style.backgroundColor = item.color;
    const name = document.createElement('span'), count = document.createElement('span');
    name.textContent = item.name;
    count.textContent = (item.songs ?? totals[item.id]) + ' 首';
    button.append(dot, name, count);
    button.onclick = () => choose(item.id, true);
    fragment.append(button);
    if (item.id === focus) restore = button;
  }
  root.replaceChildren(fragment);
  restore?.focus({preventScroll:true});
}
$('categoryLegend').addEventListener('toggle', () => renderCategoryList(groupData()));

function visibleTracks() {
  const query = $('search').value.trim().toLowerCase();
  return tracks.filter(t => matchesView(t) &&
    (!query || (t.title + ' ' + t.artist + ' ' + t.album).toLowerCase().includes(query)));
}

function play(t) {
  if (!atlasHost || !playlistId) { msg('请先打开歌单'); return }
  const ids = visibleTracks().map(item => item.id);
  if (!ids.includes(t.id)) { msg('请选择筛选结果中的歌曲'); return }
  if (pendingPlay && pendingPlay.startId === t.id && pendingPlay.snapshotId === snapshotId &&
      equalDocument(pendingPlay.ids, ids)) return;
  const requestId = String(++playSequence);
  pendingPlay = {type:'play', requestId, playlistId, snapshotId, ids, startId:t.id};
  try { atlasHost.postMessage(pendingPlay) }
  catch { pendingPlay = null; msg('播放队列过大，请缩小筛选范围'); return }
  setTimeout(() => {
    if (pendingPlay?.requestId === requestId) { pendingPlay = null; msg('播放请求超时，请重试') }
  }, 12000);
}

function settlePlay(message) {
  if (message.requestId && pendingPlay?.requestId !== message.requestId) return;
  pendingPlay = null;
  if (message.type === 'error') msg(message.message || '播放失败，请重试');
  else if (message.title) msg('已选中：' + message.title);
}

function showSaveNotice(message, actions = []) {
  let box = $('atlasSaveNotice');
  if (!message) { box?.remove(); return }
  if (!box) {
    box = document.createElement('div');
    box.id = 'atlasSaveNotice';
    box.setAttribute('role','alert');
  }
  const container = $('songDetails').open ? $('songDetails') : $('settings').open ? $('settings') : document.body;
  if (box.parentNode !== container) container.append(box);
  box.replaceChildren();
  const label = document.createElement('span');
  label.textContent = message;
  box.append(label);
  for (const [text, action] of actions) {
    const button = document.createElement('button');
    button.className = 'btn'; button.textContent = text; button.onclick = action;
    box.append(button);
  }
}

function rememberConfirmed(state) {
  if (!state) return;
  try { atlasCache.setItem(STORE + 'session', JSON.stringify(state)) } catch {}
}

function displayDocument(state) {
  if (!state || state.schema !== 4 || !Array.isArray(state.categories)) return;
  const changed = !equalDocument(state.overrides, overrides);
  const dim = activeDim;
  // restore() adopts categories/overrides by reference. Never let later edits mutate the acknowledged base.
  restore(cloneDocument(state));
  activeDim = dim;
  render();
  if (changed) refreshTagEditor();
}

function save() {
  const state = currentDocument();
  if (!atlasHost) { rememberConfirmed(state); return }
  draft = state;
  flagPending(true);
  flushEdits();
}

function flushEdits() {
  if (!submitted && !draft && !newer) flagPending(false);
  if (submitted || !draft || newer || !atlasHost || hostRevision === null) return;
  if (equalDocument(draft, confirmed)) { draft = null; flagPending(false); showSaveNotice(''); return }
  const requestId = String(++requestSequence);
  submitted = {requestId, state:draft};
  draft = null;
  clearTimeout(savingTimer);
  savingTimer = setTimeout(() => {
    if (submitted?.requestId === requestId) failSave('保存确认超时，本次修改还在此页');
  }, 10000);
  try {
    atlasHost.postMessage({type:'saveState', requestId, baseRevision:hostRevision, state:submitted.state});
  } catch { failSave('保存失败，本次修改还在此页') }
}

function failSave(reason) {
  clearTimeout(savingTimer);
  draft = draft || submitted?.state || currentDocument();
  submitted = null;
  showSaveNotice(reason || '分类保存失败', [['重试保存', () => {
    showSaveNotice('');
    if (newer) resolveConflict(newer); else flushEdits();
  }]]);
}

// Three-way merge at (song, dimension) granularity. A missing property restores automatic tags.
// An explicit [] remains a deliberate manual clear. Never overwrite a simultaneous edit silently.
function mergeDocuments(base, mine, remote, force = false) {
  const result = cloneDocument(remote);
  result.overrides ||= {};
  let collision = false;
  const changed = (a, b) => !equalDocument(a, b);
  for (const id of new Set([...Object.keys(base.overrides || {}), ...Object.keys(mine.overrides || {})])) {
    if (!/^ncm-song-[1-9][0-9]{0,18}$/.test(id)) continue;
    for (const {id:dim} of dimensions) {
      const old = base.overrides?.[id]?.[dim], edit = mine.overrides?.[id]?.[dim];
      const other = remote.overrides?.[id]?.[dim];
      if (!changed(old, edit)) continue;
      if (changed(old, other) && changed(edit, other)) collision = true;
      result.overrides[id] ||= {};
      if (edit === undefined) delete result.overrides[id][dim];
      else result.overrides[id][dim] = [...edit];
      if (!Object.keys(result.overrides[id]).length) delete result.overrides[id];
    }
  }
  const catalog = new Map((remote.categories || []).map(c => [c.id, c]));
  for (const c of mine.categories || []) if (!catalog.has(c.id)) catalog.set(c.id, c);
  result.categories = [...catalog.values()];
  // The host may have different automatically expanded categories for another playlist.
  const home = new Set(remote.home || []);
  for (const {id:dim} of dimensions) {
    const before = base.expansion?.[dim], after = mine.expansion?.[dim];
    const forDim = s => (s.home || []).filter(id => catalog.get(id)?.dim === dim);
    if (before !== after || (after === 'custom' && changed(forDim(base), forDim(mine)))) {
      result.expansion ||= {};
      result.expansion[dim] = after || 'auto';
      for (const id of home) if (catalog.get(id)?.dim === dim) home.delete(id);
      for (const id of forDim(mine)) home.add(id);
    }
  }
  result.home = [...home];
  if (mine.activeDim !== base.activeDim) result.activeDim = mine.activeDim;
  return collision && !force ? null : result;
}

function resolveConflict(message, force = false) {
  newer = message;
  const mine = draft || currentDocument();
  const remote = message.state;
  const merged = confirmed && remote ? mergeDocuments(confirmed, mine, remote, force) : null;
  if (!merged && !force) {
    showSaveNotice('另一窗口修改了同一项。请选择要保留的版本。', [
      ['保留我的修改', () => resolveConflict(message, true)],
      ['采用最新版', () => {
        newer = draft = submitted = null; showSaveNotice('');
        receiveConfiguration(message);
      }],
    ]);
    return;
  }
  hostRevision = message.revision;
  confirmed = cloneDocument(remote);
  newer = null;
  draft = merged || mine;
  displayDocument(draft);
  showSaveNotice('');
  flushEdits();
}

function receiveConfiguration(message) {
  if (message.notice) msg(message.notice);
  if (submitted) { newer = message; return }
  if (draft && hostRevision !== null) { resolveConflict(message); return }
  const first = hostRevision === null;
  hostRevision = message.revision ?? '';
  if (message.state) {
    rememberConfirmed(message.state);
    displayDocument(message.state);
    if (first && dimensions.some(d => d.id === message.state.activeDim)) {
      activeDim = message.state.activeDim;
      render();
    }
  }
  else if (first && !mobileHost) { restore(); render() }
  confirmed = currentDocument();
  flushEdits();
}

function receiveSave(message) {
  if (!submitted || message.requestId !== submitted.requestId) return;
  clearTimeout(savingTimer);
  const completed = submitted;
  submitted = null;
  if (message.type === 'saveError') {
    draft ||= completed.state;
    failSave(message.message);
    return;
  }
  if (message.type === 'conflict') {
    draft ||= completed.state;
    resolveConflict(message);
    return;
  }
  hostRevision = message.revision;
  confirmed = completed.state;
  rememberConfirmed(confirmed);
  showSaveNotice('');
  const remote = newer;
  newer = null;
  if (remote && remote.revision !== hostRevision) {
    if (draft) resolveConflict(remote);
    else receiveConfiguration(remote);
  }
  flushEdits();
}
