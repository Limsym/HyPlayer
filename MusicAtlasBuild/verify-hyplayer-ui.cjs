// Run with Node + Playwright: node verify-hyplayer-ui.cjs [2240-track fixture] [state] [output dir]
const fs=require('node:fs'),path=require('node:path'),assert=require('node:assert/strict');
let chromium;try{({chromium}=require('playwright'))}catch{({chromium}=require(path.resolve(path.dirname(process.execPath),'../node_modules/playwright')))}
const read=p=>JSON.parse(fs.readFileSync(p,'utf8').replace(/^\ufeff/,''));
const tracks=process.argv[2]?read(process.argv[2]):[
 {id:'ncm-song-22605222',title:'Creep',artist:'Radiohead',album:'Pablo Honey',styles:['摇滚-另类摇滚'],emotions:['甜蜜','悲伤'],genreState:'known',emotionState:'known'},
 {id:'test2',title:'示例二',artist:'歌手',album:'专辑',styles:['流行','摇滚'],emotions:['活力'],genreState:'known',emotionState:'known'},
 {id:'test3',title:'示例三',artist:'歌手',album:'专辑',styles:[],emotions:[],genreState:'known',emotionState:'known'}];
const state=process.argv[3]?read(process.argv[3]):null,out=path.resolve(process.argv[4]||'ui-preview');fs.mkdirSync(out,{recursive:true});
let html=fs.readFileSync(path.resolve(__dirname,'../HyPlayer/Assets/MusicAtlas/index.html'),'utf8');
const end=html.lastIndexOf('})();');assert(end>0);
html=html.slice(0,end)+`window.audit={get overrides(){return overrides},get tracks(){return tracks},dimTags,groupData,editSong,counts,setDimensionTags,resetDimension};`+html.slice(end);
(async()=>{
 const browser=await chromium.launch({executablePath:process.env.EDGE_PATH||'C:/Program Files (x86)/Microsoft/Edge/Application/msedge.exe',headless:true});
 const errors=[],checks=[];
 try{
  const context=await browser.newContext({viewport:{width:1280,height:1000},colorScheme:'light'});
  await context.addInitScript(()=>{window.messages=[];window.chrome.webview={postMessage:m=>{messages.push(m);if(m.type==='saveState')queueMicrotask(()=>receive({data:{type:'saved',requestId:m.requestId,revision:String(messages.length)}}))},addEventListener:(n,f)=>window.receive=f}});
  await context.route('https://atlas-ui.test/',r=>r.fulfill({contentType:'text/html',body:html}));
  const page=await context.newPage();page.on('pageerror',e=>errors.push(e.message));await page.goto('https://atlas-ui.test/');
  const send=m=>page.evaluate(m=>receive({data:m}),m);
  await send({type:'configuration',revision:'0',state});
  await send({type:'playlist',playlistId:'ui-test',name:'0 | ❤',tracks});
  if(state)assert.deepEqual(await page.evaluate(()=>audit.overrides),state.overrides);
  await send({type:'appearance',theme:'dark',accent:'#d0b59b',accentInk:'#202020'});
  assert.equal(await page.locator('html').getAttribute('data-theme'),'dark');
  await page.locator('#settingsBtn').click();assert.equal(await page.locator('#themeMode').isVisible(),false);await page.locator('#closeSettings').click();
  await page.emulateMedia({colorScheme:'dark'});await page.emulateMedia({colorScheme:'light'}); // Host theme remains authoritative.
  assert.equal(await page.locator('html').getAttribute('data-theme'),'dark');
  await page.screenshot({path:path.join(out,'map-dark.png'),fullPage:true});
  const votes=await page.evaluate(()=>audit.groupData().reduce((s,g)=>s+g.count,0));
  const share=await page.locator('.tile').first().getAttribute('data-share');
  const last=page.locator('#groups .type.selected').last();if(await last.count())await last.click();
  assert.equal(await page.evaluate(()=>audit.groupData().reduce((s,g)=>s+g.count,0)),votes);
  assert.equal(await page.locator('.tile').first().getAttribute('data-share'),share);
  checks.push('Full-playlist voting and unaffected tile areas survive category folding');
  await page.locator('#recommendBtn').click();
  await page.locator('#filterPanel summary').click();await page.locator('[data-filter="nc:摇滚"]').click();
  if(await page.locator('[data-filter="m-energy"]').count())await page.locator('[data-filter="m-energy"]').click();
  else await page.locator('[data-filter="mood:活力"]').click();
  await page.locator('#randomBtn').click();
  const expected=await page.evaluate(()=>audit.tracks.filter(t=>audit.dimTags(t,'genre').includes('nc:摇滚')&&(audit.dimTags(t,'mood').includes('m-energy')||document.querySelector('[data-filter="mood:活力"][aria-pressed="true"]')&&audit.dimTags(t,'mood').includes('mood:活力'))).map(t=>t.id));
  assert(expected.length);assert.deepEqual(await page.evaluate(()=>messages.filter(m=>m.type==='play').at(-1).ids),expected);
  checks.push('Combination filters still send the exact selected queue to HyPlayer');
  await page.locator('#clearFilters').click();await page.locator('#filterPanel summary').click();
  await send({type:'appearance',theme:'light',accent:'#785b45',accentInk:'#ffffff'});
  assert.equal(await page.locator('body').evaluate(e=>getComputedStyle(e).backgroundColor),'rgb(250, 250, 250)');
  await page.screenshot({path:path.join(out,'map-light.png'),fullPage:true});
  await send({type:'appearance',theme:'dark',accent:'invalid',accentInk:'#ffffff'});assert.equal(await page.locator('html').getAttribute('data-theme'),'light');
  checks.push('Native theme overrides OS theme, updates live, rejects invalid tokens');
  for(const width of [360,500,800,1280]){
   await page.setViewportSize({width,height:900});
   assert.equal(await page.evaluate(()=>document.documentElement.scrollWidth>innerWidth),false,'Map overflow '+width);
   assert(await page.locator('.tile').evaluateAll(nodes=>nodes.every(n=>getComputedStyle(n.querySelector('.size')).display==='none'||parseFloat(getComputedStyle(n.querySelector('.name')).fontSize)>=parseFloat(getComputedStyle(n.querySelector('.size')).fontSize))));
  }
  await page.setViewportSize({width:500,height:900});await page.screenshot({path:path.join(out,'map-narrow.png'),fullPage:true});
  const creep=tracks.find(t=>t.id==='ncm-song-22605222');assert(creep);
  await page.setViewportSize({width:1100,height:900});await page.evaluate(id=>audit.editSong(id),creep.id);await page.locator('[data-editor-dim="mood"]').click();
  const sweet=page.locator('[data-edit-category="mood:甜蜜"]');assert.equal(await sweet.getAttribute('data-provider'),'true');assert.equal(await sweet.getAttribute('aria-pressed'),'false');
  await page.screenshot({path:path.join(out,'editor-light.png')});
  await page.locator('#closeDetails').click();
  await send({type:'playlist',playlistId:'song:'+creep.id,name:creep.title,tracks:[creep],editor:true});
  await send({type:'appearance',theme:'dark',accent:'#d0b59b',accentInk:'#202020'});
  for(const width of [360,500]){await page.setViewportSize({width,height:550});assert.equal(await page.evaluate(()=>document.documentElement.scrollWidth>innerWidth),false,'Editor overflow '+width)}
  await page.screenshot({path:path.join(out,'editor-dark.png'),fullPage:true});
  await page.locator('[data-edit-category="mood:孤独"]').click();
  const saved=await page.evaluate(()=>messages.filter(m=>m.type==='saveState').at(-1).state);assert(saved.overrides[creep.id].mood);
  if(state)for(const [id,value] of Object.entries(state.overrides))if(id!==creep.id)assert.deepEqual(saved.overrides[id],value);
  checks.push('Unified tag pool retains provider stars, manual priority, save bridge and other songs');
  checks.push('360–1280px: map/editor no horizontal overflow, category text ≥ counts');
  assert.deepEqual(errors,[]);fs.writeFileSync(path.join(out,'checks.json'),JSON.stringify({tracks:tracks.length,manualSongs:state?Object.keys(state.overrides).length:0,checks,errors},null,2));console.log(JSON.stringify({checks,errors},null,2));
 }finally{await browser.close()}
})().catch(e=>{console.error(e);process.exitCode=1});
