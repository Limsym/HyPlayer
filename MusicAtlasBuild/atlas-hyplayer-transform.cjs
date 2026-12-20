const fs = require('node:fs');
module.exports = function (html) {
  const replace = (from, to) => {
    if (!html.includes(from)) throw Error('Missing HyPlayer UI anchor: ' + from.slice(0, 70));
    html = html.replace(from, to);
  };
  replace('</style>', fs.readFileSync('atlas-hyplayer.css', 'utf8') + '\n</style>');
  replace('<div class="kicker">HYPLAYER / MUSIC ATLAS</div><h1 id="playlistName">正在等待歌单…</h1>', '<h1>音乐地图</h1><div class="kicker" id="playlistName">正在等待歌单…</div>');
  // The native header already names the playlist; retain statistics inside settings.
  replace('<div class="stats"><div class="stat"><strong id="sAll">—</strong><span>首歌曲</span></div><div class="stat"><strong id="sHome">—</strong><span>个地图分类</span></div></div>', '<div hidden><span id="sAll"></span><span id="sHome"></span></div>');
  replace('EXPLORE · 当前类别', '歌曲');
  replace('id="settingsBtn" class="btn">设置', 'id="settingsBtn" class="btn" aria-label="音乐地图设置">地图设置');
  replace('class="btn primary" id="recommendBtn"', 'class="btn" id="recommendBtn"');
  replace('<h2>设置</h2>', '<h2>音乐地图设置</h2>');
  replace('<section class="setting-section"><h3>外观</h3>', '<section class="setting-section" id="appearanceSettings"><h3>外观</h3><p class="hint" id="themeHelp">连接播放器后，明暗与强调色跟随 HyPlayer。</p>');
  replace("const systemTheme=matchMedia", "let hostAppearance=null;\nconst systemTheme=matchMedia");
  html = html.replace(/^function applyTheme\(\).*$/m, `function applyTheme(){
const dark=hostAppearance?hostAppearance.theme==='dark':prefs.theme==='dark'||(prefs.theme==='system'&&systemTheme.matches);
document.documentElement.dataset.theme=dark?'dark':'light';
document.documentElement.style.setProperty('--accent',hostAppearance?.accent||(dark?'#d0b59b':'#785b45'));
document.documentElement.style.setProperty('--accent-ink',hostAppearance?.accentInk||(dark?'#202020':'#ffffff'));
}`);
  replace("const m=event.data;", `const m=event.data;
 if(m.type==='appearance'){
  if(!['light','dark'].includes(m.theme)||!/^#[0-9a-f]{6}$/i.test(m.accent)||!/^#[0-9a-f]{6}$/i.test(m.accentInk))return;
  hostAppearance={theme:m.theme,accent:m.accent,accentInk:m.accentInk};applyTheme();
  $('themeHelp').textContent='明暗与强调色跟随 HyPlayer，在播放器设置中调整。';
  $('themeMode').closest('label').hidden=true;return;
 }`);
  // Atlas no longer has a separate fixed accent palette. IDs stay for old prefs/imports.
  replace("applyTheme();systemTheme.addEventListener", "$('accent').closest('label').hidden=true;\napplyTheme();systemTheme.addEventListener");
  return html;
};
