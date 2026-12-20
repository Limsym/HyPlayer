const fs = require('node:fs');
const path = require('node:path');

module.exports = function androidLayout(html) {
  const replace = (before, after) => {
    if (!html.includes(before)) throw Error('Missing Android anchor: ' + before.slice(0, 80));
    html = html.replace(before, () => after);
  };
  replace('搜索当前类别的歌名、歌手、专辑','搜歌名、歌手或专辑');
  replace('showOther:true,autoPlay:true','showOther:true,autoPlay:false');
  replace('点击方块即播放此类','点选分类后立即播放');
  replace('</style>', fs.readFileSync(path.join(__dirname, 'atlas-android.css'), 'utf8') + '\n</style>');
  replace("document.querySelector('.page').style.paddingBottom='154px';", '');
  replace('<div class="stats"><div class="stat"><strong id="sAll">—</strong><span>首歌曲</span></div><div class="stat"><strong id="sHome">—</strong><span>个地图分类</span></div></div>',
    '<div hidden><span id="sAll"></span><span id="sHome"></span></div>');
  replace('<div id="dimensionTabs" class="actions"></div>', '<div class="mobile-tabs"><div id="dimensionTabs" class="actions"></div><button class="btn" id="atlasSettings" aria-label="地图设置">设置</button></div>');
  replace('<details id="filterPanel">','<div class="filter-shell"><button class="btn" id="goSongs">看歌曲 ↓</button><details id="filterPanel">');
  replace('清除组合筛选</button></details>','清除组合筛选</button></details></div>');
  replace('EXPLORE · 当前类别','<button class="btn" id="goMap">地图 ↑</button>');
  replace('<h2>设置</h2>', '<h2>地图设置</h2>');
  replace('整个歌单 ${tracks.length} 首 · 当前维度 ${all} 总票（含未分类） · 已展开 ${total?(shown/total*100).toFixed(1):\'0\'}% 分类票数 · 折叠不改变总票数',
    '${tracks.length} 首 · ${all} 票 · 展开 ${total?(shown/total*100).toFixed(1):\'0\'}% 分类票');
  replace('const systemTheme=matchMedia', 'let nativeTheme=null;\nconst systemTheme=matchMedia');
  html = html.replace(/^function applyTheme\(\).*$/m, [
    "function applyTheme(){document.documentElement.dataset.theme=nativeTheme||(systemTheme.matches?'dark':'light')}",
    "function saveMobileOptions(){if(atlasHost)atlasHost.postMessage({type:'preferences',autoPlay:prefs.autoPlay})}",
    "$('atlasSettings').onclick=()=>$('settings').showModal();",
    "$('goSongs').onclick=()=>$('detailTitle').scrollIntoView({block:'start'});",
    "$('goMap').onclick=()=>window.scrollTo({top:0,behavior:'instant'});",
    "$('themeMode').closest('section').hidden=true;",
  ].join('\n'));
  replace("$('autoPlay').onchange=e=>{prefs.autoPlay=e.target.checked;savePrefs()}",
          "$('autoPlay').onchange=e=>{prefs.autoPlay=e.target.checked;saveMobileOptions()}");
  replace('if(atlasHost){\natlasHost.addEventListener', fs.readFileSync(path.join(__dirname,'atlas-android-viewport.js'),'utf8')+'\nif(atlasHost){\natlasHost.addEventListener');
  replace("$('playlistName').textContent=m.name;ensureGenres();render();",
    "$('playlistName').textContent=m.name;ensureGenres();render();if(samePlaylist)rememberViewport();");
  replace('const m=event.data;', [
    'const m=event.data;',
    " if(m.type==='viewport'){restoreViewport(m);return}",
    " if(m.type==='appearance'){",
    "  if(['light','dark'].includes(m.theme)){nativeTheme=m.theme; applyTheme()}",
    "  if(typeof m.autoPlay==='boolean')prefs.autoPlay=$('autoPlay').checked=m.autoPlay;",
    '  return;',
    ' }',
  ].join('\n'));
  // The song editor is shown under a native header on phones, without another modal dialog.
  replace("b.onclick=()=>choose(g.id,true);root.append(b)", [
    "b.setAttribute('aria-label', b.title);",
    "b.onclick=()=>choose(g.id,true);root.append(b)",
  ].join(''));
  return html;
};
