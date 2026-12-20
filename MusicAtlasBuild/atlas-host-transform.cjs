const fs = require('node:fs');
const path = require('node:path');

module.exports = function transformHost(html, mobile = false) {
  const load = file => fs.readFileSync(path.join(__dirname, file), 'utf8');
  const replace = (before, after) => {
    if (!html.includes(before)) throw Error('Missing host anchor: ' + before.slice(0,90));
    html = html.replace(before, () => after);
  };
  const section = (start, end, replacement) => {
    const i = html.indexOf(start), j = html.indexOf(end, i + start.length);
    if (i < 0 || j < 0) throw Error('Missing host section: ' + start);
    html = html.slice(0, i) + replacement + html.slice(j);
  };
  html = html.replaceAll('localStorage', 'atlasCache')
             .replaceAll('window.chrome?.webview', 'atlasHost').replaceAll('window.chrome.webview', 'atlasHost');
  replace('let playbackPending=false;', 'const mobileHost=' + mobile + ';\n' + load('atlas-host-adapter.js'));
  replace('<div class="map" id="map"></div>', [
    '<div class="map" id="map"></div>',
    '<details id="categoryLegend" hidden><summary id="categorySummary">分类列表</summary>',
    '<div id="categoryList"></div></details>',
  ].join(''));
  replace("const groups=groupData(),root=$('map'),sum=groups.reduce((v,g)=>v+g.count,0);root.replaceChildren();",
    "const groups=groupData(),root=$('map'),sum=groups.reduce((v,g)=>v+g.count,0);root.replaceChildren();renderCategoryList(groups);");
  replace("$('allBtn').onclick=()=>{choose('__all__');$('search').focus()};$('unclassifiedBtn').onclick=()=>{choose('__unclassified__');$('search').focus()};",
    "for(const [button,id] of [['allBtn','__all__'],['unclassifiedBtn','__unclassified__']])$(button).onclick=()=>{$('search').value='';songLimit=80;choose(id)};");
  section('function play(t){', 'function random(){', '');
  replace('function random(){let sub=tracks.filter(t=>matchesView(t));', 'function random(){const sub=visibleTracks();');
  section('function renderSongs(){', 'const cap=arr.slice(0,songLimit);', [
    "function renderSongs(){const root=$('tracks');root.replaceChildren();const arr=visibleTracks();",
    "const querying=!!$('search').value.trim(),filtered=dimensions.some(d=>filters[d.id].size);",
    "$('allBtn').textContent=filtered?'筛选结果':'全部歌曲';if(selected==='__all__')$('detailTitle').textContent=$('allBtn').textContent;",
    "$('detailMeta').textContent=arr.length+(querying?' 首匹配':' 首')+' · '+dimensions.find(d=>d.id===activeDim).name+'维度'+(dimensions.some(d=>filters[d.id].size)?' · 已应用组合筛选':'');",
    "$('randomBtn').textContent=querying?'播放结果':'播放此类';$('randomBtn').disabled=!arr.length;",
  ].join('\n'));
  section("function choose(id,clicked=false){selected=id;songLimit=80;", "const name={__all__:", "function choose(id,clicked=false){if(selected!==id||clicked)songLimit=80;selected=id;");
  section("$('detailTitle').textContent=name;$('detailMeta').textContent=", "renderMap();renderSongs();", "$('detailTitle').textContent=name;");
  replace("const r=document.createElement('div');r.className='song';",
    "const r=document.createElement('div');r.className='song';r.dataset.track=t.id;if(t.id===playingId)r.setAttribute('aria-current','true');");
  section('function save(){try{const state=stateDocument()', 'function restore(){try{', load('atlas-host-runtime.js')+'\n');
  replace('function restore(){try{', 'function restore(input){try{');
  replace("s=JSON.parse(raw||'null');", "s=input??JSON.parse(raw||'null');");
  replace("if(m.type==='configuration'){applyHostState(m.state);return}", [
    "if(m.type==='configuration'){receiveConfiguration(m);return}",
    "if(['saved','conflict','saveError'].includes(m.type)){receiveSave(m);return}",
    "if(m.type==='playback'){playingId=String(m.id||'');markPlaying();return}",
    "if(m.type==='notice'){transferNotice(m.message);return}",
    "if(m.type==='back'){const modal=document.activeElement?.closest('dialog[open]')||document.querySelector('dialog[open]');if(modal&&!editorOnly)modal.close();else atlasHost.postMessage({type:'back'});return}",
  ].join('\n')+'\n ');
  replace('const samePlaylist=playlistId===m.playlistId;', [
    'const samePlaylist=playlistId===m.playlistId;',
    "if(!samePlaylist||snapshotId!==m.snapshotId)pendingPlay=null;snapshotId=m.snapshotId||'';",
    "if(!samePlaylist){for(const d of dimensions)filters[d.id].clear();songLimit=80;editId=null;if($('songDetails').open)$('songDetails').close()}",
  ].join('\n  '));
  replace('ensureGenres();render();save();if(editorOnly&&tracks.length)', 'ensureGenres();render();if(editorOnly&&tracks.length)');
  replace("}else if(m.type==='genres'&&m.playlistId===playlistId){",
    "}else if(m.type==='genres'&&m.playlistId===playlistId&&(!m.snapshotId||m.snapshotId===snapshotId)){");
  replace("album:String(t.album),styles:", "album:String(t.album),detailPending:!!t.detailPending,styles:");
  replace("if(u){t.styles=", "if(u){tagCache.delete(t);if(typeof u.title==='string'){t.title=u.title;t.artist=u.artist||'';t.album=u.album||'';t.detailPending=!!u.detailPending}t.styles=");
  replace("function tagState(t,dim){return ", "function tagState(t,dim){if(dim==='source'&&t.detailPending&&!Object.hasOwn(overrides[t.id]||{},dim))return 'pending';return ");
  replace("ensureGenres();save();render();if(($('songDetails').open||editorOnly)&&editId)editSong(editId);",
    "ensureGenres();render(true);if(editId&&changes.has(editId))refreshTagEditor();");
  section("}else if(m.type==='accepted'){", "\n});\natlasHost.postMessage({type:'ready'});",
    "}else if(m.type==='accepted'||m.type==='error'){settlePlay(m)}");
  replace("if(!confirm('清除本机音乐地图的人工分类与主页选择？'))return;overrides={};", 'confirmReset(()=>{overrides={};');
  replace('ensureGenres();save();render()};', 'ensureGenres();save();render()})};');
  replace("$('exportBtn').onclick=download;", "$('exportBtn').onclick=()=>atlasHost?atlasHost.postMessage({type:'export'}):download();");
  replace("restore();render();choose(selected);if(Object.keys(overrides).length)msg('已恢复本浏览器上次编辑的分类配置');",
    "if(!atlasHost)restore();render();choose(selected);");
  replace('</style>', [
    '#atlasSaveNotice{position:fixed;bottom:12px;left:50%;transform:translateX(-50%);z-index:4000;width:min(calc(100vw - 32px),520px);display:flex;align-items:center;flex-wrap:wrap;gap:8px;padding:14px;color:var(--ink);background:var(--paper,#fff);box-shadow:0 4px 28px #0004;border:1px solid var(--accent);border-radius:14px}',
    '#atlasSaveNotice span{flex:1 0 100%;font-size:14px;line-height:1.55}',
    'html[data-theme="dark"] #atlasSaveNotice{background:#282c2c;color:#f5f5f5}',
    '.song[aria-current="true"] .song-title{color:var(--accent);font-weight:700}',
    '.song[aria-current="true"] .song-title:before{content:"▶ ";font-size:.8em}',
    '#randomBtn:disabled{opacity:.55;cursor:default}',
    '#categoryLegend{margin:10px 0 0}#categoryLegend summary{padding:9px 3px;cursor:pointer;font-size:14px;font-weight:500;color:var(--accent)}',
    '#categoryList{display:grid;gap:6px;grid-template-columns:repeat(auto-fit,minmax(min(100%,158px),1fr))}',
    '#categoryList .legend-choice{display:grid;grid-template-columns:9px minmax(0,1fr) auto;align-items:center;gap:7px;padding:8px 10px;text-align:left;white-space:normal;overflow-wrap:anywhere}',
    '#categoryList i{display:block;width:9px;height:9px;border-radius:50%}#categoryList span:last-child{font-size:12px;white-space:nowrap}',
    '#categoryList [aria-pressed=true]{box-shadow:inset 0 0 0 2px var(--accent);font-weight:600}',
    '#categoryLegend summary:focus-visible,#categoryList .legend-choice:focus-visible{outline:2px solid var(--accent);outline-offset:1px}',
    '</style>',
  ].join('\n'));
  return html;
};
