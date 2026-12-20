// Run after generating the selected asset. Uses a local browser fixture, no player or network account.
const fs = require('node:fs'), path = require('node:path'), assert = require('node:assert/strict');
const { chromium } = require('playwright');
const mobile = process.argv.includes('--android');
const out = process.env.ATLAS_RESULTS;
const html = fs.readFileSync(path.join(__dirname, mobile
  ? '../android/feature/atlas/src/main/assets/music-atlas/index.html'
  : '../HyPlayer/Assets/MusicAtlas/index.html'), 'utf8');
const doc = JSON.parse(fs.readFileSync(path.join(__dirname, '../MusicAtlasData/classifications.json'), 'utf8').replace(/^\uFEFF/, ''));
const curation = JSON.parse(fs.readFileSync(path.join(__dirname, '../MusicAtlasData/mood-curation.json'), 'utf8'));
const read = p => JSON.parse(fs.readFileSync(p, 'utf8').replace(/^\uFEFF/, ''));
const fixture = process.env.ATLAS_FIXTURE ? read(process.env.ATLAS_FIXTURE) : null;
const url = mobile ? 'https://appassets.androidplatform.net/assets/music-atlas/index.html' : 'https://music-atlas.hyplayer.local/index.html';
assert(html.includes('const SEED_TRACKS=[];'));
assert.equal(Object.keys(doc.overrides).length, 53);
assert.equal(Object.keys(curation.tracks).length, 55);
const tracks = Array.from({length: 2240}, (_, i) => ({
  id:'ncm-song-' + (9007199254740993n + BigInt(i)).toString(),
  title:['海风','长路','再遇','远灯','月光','南山','静夜','蓝色'][i%8]+' '+String(i+1).padStart(4,'0'),
  artist:['陆远', '晴天', '闻声', '向晚'][i%4], album:'星海 🌗',
  styles:[['摇滚-后摇','摇滚-另类摇滚'],['流行'],['民谣'],['轻音乐'],['电子'],['古典'],['爵士'],[]][i%8],
  emotions:[['活力'],['思念','孤独'],['治愈'],['平静'],['放松'],['甜蜜'],['浪漫'],[]][i%8],
  genreState:'known', emotionState:'known',
}));
const initial = {type:'playlist', playlistId:'123456', snapshotId:'v1', name:'漫游', tracks};
const checks = [];
const metrics = {};
const mark = msg => checks.push(msg);

(async () => {
 const browser = await chromium.launch({ headless:true,
    ...(process.env.ATLAS_TEST_BROWSER ? {executablePath:process.env.ATLAS_TEST_BROWSER} : {}) });
 try {
  const page = await browser.newPage({viewport:{width:mobile?393:1280,height:mobile?675:950}, isMobile:mobile, hasTouch:mobile});
  const errors = [], requests = [];
  page.setDefaultTimeout(4500);
  page.on('pageerror', e=>errors.push(e.message));
  page.on('request', r=>{if(r.url()!==url)requests.push(r.url())});
  await page.route('**/*', r=>r.request().url()===url ? r.fulfill({contentType:'text/html',body:html}) : r.abort());
  await page.addInitScript(mobile => {
    window.messages = [];
    let parts = [];
    if (mobile) window.HyAtlasNative = {postMessage:raw=>{
      let m=JSON.parse(raw);
      if (m.type==='chunk') {
        if (!m.index) parts=[];
        parts.push(m.data);
        if (parts.length<m.total) return;
        m=JSON.parse(parts.join(''));
      }
      messages.push(m);
    }};
    else window.chrome.webview={postMessage:m=>messages.push(m),addEventListener:(type,fn)=>window.receive=fn};
    window.deliver=m=>{
      const now=performance.now();
      if (!mobile) window.receive({data:{...m,v:1}});
      else {
        const emit=x=>window.HyAtlasNative.onmessage({data:JSON.stringify({...x,v:1})});
        const raw=JSON.stringify({...m,v:1}),size=16384;
        if (raw.length<=size) emit(m);
        else for(let i=0;i<raw.length;i+=size)emit({type:'chunk',transfer:'t',index:i/size,total:Math.ceil(raw.length/size),data:raw.slice(i,i+size)});
      }
      return performance.now()-now;
    };
  },mobile);
  await page.goto(url);
  const send = m=>page.evaluate(x=>deliver(x),m);
  const last = type=>page.evaluate(type=>messages.filter(m=>m.type===type).at(-1),type);
  const count = type=>page.evaluate(type=>messages.filter(m=>m.type===type).length,type);
  const shot=async name=>{if(!out)return;fs.mkdirSync(out,{recursive:true});await page.screenshot({path:path.join(out,name+'.png')})};
  assert.deepEqual(await last('ready'),{type:'ready',v:1},JSON.stringify(errors));
  await send({type:'appearance',theme:'light',accent:'#006a70',accentInk:'#ffffff',autoPlay:false});
  await send({type:'configuration',revision:'a',state:doc});
  metrics.initial2240ms=await send(initial);
  assert.equal(await count('saveState'),0);
  assert.equal(await page.locator('.song').count(),80);
  await shot('host-map');
  const first=tracks[0].id;
  await send({type:'playback',id:first});
  assert.equal(await page.locator('.song[aria-current="true"]').getAttribute('data-track'), first);
  await page.locator('#search').fill('海风 0001');
  await page.locator('#randomBtn').click();
  let play=await last('play');
  assert.deepEqual(play.ids,[first]);assert.equal(play.snapshotId,'v1');assert.equal(play.startId,first);
  await page.locator('#randomBtn').click();assert.equal(await count('play'),1);
  await send({type:'accepted',requestId:'old'});await page.locator('#randomBtn').click();assert.equal(await count('play'),1);
  await send({type:'accepted',requestId:play.requestId,title:'海风'});
  await page.locator('#randomBtn').click();assert.equal(await count('play'),2);
  await page.locator('#search').fill('绝无匹配的曲名');assert(await page.locator('#randomBtn').isDisabled());
  await page.locator('#search').fill('');
  await page.locator('#randomBtn').click();
  assert.deepEqual((await last('play')).ids,tracks.map(t=>t.id));
  await page.locator('#categorySummary').click();
  const legend = page.locator('#categoryList [data-legend="mood:活力"]');
  await page.locator('#categoryList button').first().waitFor({state:'visible'});
  assert.equal(await legend.count(),1,await page.locator('#categoryList').innerText());
  await legend.click();
  assert.equal(await legend.getAttribute('aria-pressed'),'true');
  await page.locator('#randomBtn').click();
  assert.deepEqual((await last('play')).ids,tracks.filter((_,i)=>i%8===0).map(t=>t.id));
  await page.locator('#search').fill('海风 0001');
  if(mobile){
    const savedView=await last('viewport');
    assert.equal(savedView.view.query,'海风 0001');
    await send({...savedView,snapshotId:'unrelated',view:{query:'different'}});
    assert.equal(await page.locator('#search').inputValue(),'海风 0001');
    await page.locator('#allBtn').click();
    assert.equal(await page.locator('#search').inputValue(),'');
    await send(savedView);
    assert.equal(await page.locator('#search').inputValue(),'海风 0001');
    assert.equal(await legend.getAttribute('aria-pressed'),'true');
  }
  await page.locator('#allBtn').click();
  assert.equal(await page.locator('#search').inputValue(),'');
  assert.equal(await page.evaluate(()=>document.activeElement.id==='search'),false);
  await page.locator('#categorySummary').click();
  mark('Accessible category list selects the exact queue, all songs clears search' + (mobile?', scoped viewport restores selection and query':''));
  mark('Search scopes playback, exact 64-bit string IDs, duplicate taps and outdated replies, full queue across chunks');
  await page.locator('#filterPanel summary').click();
  metrics.filterMs=await page.evaluate(()=>{const before=performance.now();document.querySelector('[data-filter="nc:摇滚"]').click();return performance.now()-before});
  await page.locator('[data-filter="nc:流行"]').click();
  await page.locator('[data-filter="mood:活力"]').click();
  await page.locator('#randomBtn').click();
  assert.deepEqual((await last('play')).ids,tracks.filter((_,i)=>i%8===0).map(t=>t.id));
  await page.locator('#clearFilters').click();
  await page.locator('#filterPanel summary').click();
  await page.locator('.more').click();
  assert.equal(await page.locator('.song').count(),160);
  metrics.deltaMs=await send({type:'genres',playlistId:'123456',snapshotId:'v1',tracks:[{...tracks[0],emotions:['平静']}]});
  assert.equal(await page.locator('.song').count(),160);
  assert.equal(await count('saveState'),0);
  mark('OR within / AND across dimensions, partial update retains expanded list, derived updates never save manual state');
  await page.locator('.song').first().locator('button').first().click();
  await page.locator('[data-editor-dim="mood"]').click();
  await shot('host-editor');
  await page.locator('#tagEditor details summary').click();
  const newTag=page.locator('.tag-create input');
  await newTag.fill('夜间通勤');
  await newTag.evaluate(el=>el.setSelectionRange(1,3));
  await send({type:'genres',playlistId:'123456',snapshotId:'v1',tracks:[{...tracks[0],emotions:['平静']}]});
  assert.equal(await newTag.inputValue(),'夜间通勤');
  assert.deepEqual(await newTag.evaluate(el=>[document.activeElement===el,el.selectionStart,el.selectionEnd,el.closest('details').open]),[true,1,3,true]);
  await newTag.evaluate(el=>{
    window.draftNode = el;
    el.dispatchEvent(new CompositionEvent('compositionstart',{bubbles:true,data:'ye'}));
  });
  await send({type:'genres',playlistId:'123456',snapshotId:'v1',tracks:[{...tracks[0],emotions:['平静'],title:'编辑中'}]});
  assert.equal(await newTag.evaluate(el=>window.draftNode===el),true);
  await newTag.evaluate(el=>el.dispatchEvent(new CompositionEvent('compositionend',{bubbles:true,data:'夜'})));
  await page.waitForFunction(()=>document.querySelector('#editTitle').textContent.includes('编辑中'));
  assert.equal(await newTag.inputValue(),'夜间通勤');
  await send({type:'genres',playlistId:'123456',snapshotId:'v1',tracks:[{...tracks[0],emotions:['平静']}]});
  await newTag.fill('');
  await page.locator('#tagEditor details summary').click();
  await page.locator('#tagSearch').fill('浪');
  await send({type:'genres',playlistId:'123456',snapshotId:'v1',tracks:[{...tracks[0],emotions:['平静']}]});
  assert.deepEqual(await page.locator('#tagSearch').evaluate(el=>[el.value,document.activeElement===el]),['浪',true]);
  await page.locator('#tagSearch').fill('');
  assert.equal(await count('saveState'),0);
  mark('Late metadata keeps unsaved custom name, focus, selection and editor search query');
  await page.locator('[data-edit-category="mood:浪漫"]').click();
  const one=await last('saveState');
  assert.equal(one.baseRevision,'a');assert.equal((await last('pending')).value,true);
  assert(one.state.overrides[first].mood.includes('mood:浪漫'));
  await page.locator('[data-edit-category="mood:甜蜜"]').click();
  assert.equal(await count('saveState'),1);
  await send({type:'saved',requestId:one.requestId,revision:'b'});
  const two=await last('saveState');assert.equal(two.baseRevision,'b');
  assert(two.state.overrides[first].mood.includes('mood:甜蜜'));
  await send({type:'saveError',requestId:two.requestId,message:'模拟保存失败'});
  await page.locator('#atlasSaveNotice button').click();
  const retried=await last('saveState');assert.deepEqual(retried.state,two.state);
  const other=structuredClone(one.state);other.overrides[first].source=[];
  await send({type:'conflict',requestId:retried.requestId,state:other,revision:'c'});
  const rebased=await last('saveState');assert.equal(rebased.baseRevision,'c');
  assert.deepEqual(rebased.state.overrides[first].source,[]);
  assert(rebased.state.overrides[first].mood.includes('mood:甜蜜'));
  await send({type:'saved',requestId:rebased.requestId,revision:'d'});
  assert.equal((await last('pending')).value,false);
  mark('Rapid edits are coalesced, retries retain unsaved edits, cross-window unrelated changes merge without losing []');
  await page.locator('[data-edit-category="mood:孤独"]').click();
  const mine=await last('saveState');
  const other2=structuredClone(rebased.state);other2.overrides[first].mood=[];
  await send({type:'conflict',requestId:mine.requestId,state:other2,revision:'e'});
  assert.equal(await page.locator('#atlasSaveNotice button').count(),2);
  await page.locator('#atlasSaveNotice button').last().click();
  assert.equal(await page.locator('[data-edit-category="mood:孤独"]').getAttribute('aria-pressed'),'false');
  assert.equal((await last('pending')).value,false);
  await page.locator('#closeDetails').click();
  mark('Competing edits require an explicit choice and accept a remote manual clear');
  await page.locator('#search').fill('海风 0001');
  await send({...initial,snapshotId:'v2',tracks:tracks.slice(0,10)});
  assert.equal(await page.locator('#search').inputValue(),'海风 0001');
  await page.locator('#randomBtn').click();assert.equal((await last('play')).snapshotId,'v2');
  await send({...initial,playlistId:'234567',snapshotId:'v3',tracks:tracks.slice(0,100)});
  assert.equal(await page.locator('#search').inputValue(),'');
  await send({type:'appearance',theme:'dark',accent:'#81d9d3',accentInk:'#043537'});
  await page.evaluate(()=>window.scrollTo(0,0));
  await shot('host-dark');
  for(const width of [320,360,393,412,760,980]){
    await page.setViewportSize({width,height:width>=760?375:678});
    assert.equal(await page.evaluate(()=>document.documentElement.scrollWidth>innerWidth),false,'horizontal overflow '+width);
  }
  mark('Refresh retains search, changing playlist clears search, no horizontal overflow at six widths');
  await page.setViewportSize({width:mobile?393:1280,height:mobile?670:920});
  if(fixture){
    await send({type:'configuration',revision:'fixture',state:doc});
    await send({...initial,playlistId:'fixture',tracks:fixture,snapshotId:'fixture'});
    await page.locator('#filterPanel summary').click();
    await page.locator('[data-filter="nc:摇滚"]').click();
    if(await page.locator('[data-filter="m-energy"]').count())await page.locator('[data-filter="m-energy"]').click();
    await page.locator('#randomBtn').click();
    const combo=await last('play');
    metrics.fixtureSelection=combo.ids.length;
    metrics.fixtureIdDigest=require('node:crypto').createHash('sha256').update(JSON.stringify(combo.ids)).digest('hex');
    assert.equal(metrics.fixtureSelection,16);assert.equal(metrics.fixtureIdDigest,'cbd735f867684f9288aefedf1952b388dc2732e5ab5d9849fb4828ee8b83bcfc');
    mark('Local playlist fixture verified by queue count and non-reversible digest only');
  }
  assert.deepEqual(requests,[]);assert.deepEqual(errors,[]);
  const result={platform:mobile?'Android':'UWP',checks,metrics,errors};
  if(out)fs.writeFileSync(path.join(out,'host.json'),JSON.stringify(result,null,2));
  console.log(JSON.stringify(result,null,2));
 } finally { await browser.close() }
})().catch(e=>{console.error(e);process.exitCode=1});
