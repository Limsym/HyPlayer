// Per-dimension labels and selections. The map always describes the full playlist.
let activeDim='genre',expansion={genre:'auto',mood:'auto',source:'auto'};
let filters={genre:new Set(),mood:new Set(),source:new Set()},tagCache=new WeakMap();
let editorOnly=false,editDim='genre';
const moodNames=['放松','治愈','悲伤','平静','活力','思念','浪漫','孤独','欢快','苦情','狂欢','热血励志','自信','抑郁','甜蜜'];
for(const [i,name] of moodNames.entries()){const c={id:'mood:'+name,dim:'mood',name,color:palette[i%palette.length],defaultHome:true};definitions.push(c);categories.push({...c})}
// Shared curation is a baseline, never a personal override or a provider label.
for(const c of moodCuration.categories){if(!definitions.some(x=>x.id===c.id))definitions.push({...c});if(!categories.some(x=>x.id===c.id))categories.push({...c})}
for(const name of genreCatalog){if(!name.includes('-'))continue;const c={id:'nc:'+name,dim:'genre',name,parent:'nc:'+name.split('-')[0],color:palette[0]};definitions.push(c);categories.push({...c})}
let catalogById=new Map(categories.map(c=>[c.id,c])), cachedCounts=null;
const dimOf=id=>catalogById.get(id)?.dim;
const dimTags=(t,dim=activeDim)=>profileOf(t)[dim];
function moodCorrection(t){return Object.hasOwn(moodCuration.tracks,t.id)?moodCuration.tracks[t.id]:null}
function autoMoodTags(t){const ids=new Set((t.emotions||[]).filter(s=>moodNames.includes(s)).map(s=>'mood:'+s)),correction=moodCorrection(t);if(correction){for(const id of correction.remove)ids.delete(id);for(const id of correction.add)ids.add(id)}return [...ids]}
function autoTags(t){return [...new Set([...(t.styles||[]).map(s=>'nc:'+s),...autoMoodTags(t),...legacyTags(t).filter(id=>id.startsWith('s-'))])]}
function rawTagsOf(t,dim){const manual=overrides[t.id]||{};return [...new Set(Object.hasOwn(manual,dim)?manual[dim]:autoTags(t).filter(id=>dimOf(id)===dim))].filter(id=>dimOf(id)===dim)}
// Resolve automatic labels once per song. Cache each dimension and its deduplicated root votes.
function profileOf(t) {
 const cached=tagCache.get(t);
 if(cached)return cached;
 const manual=overrides[t.id]||{},auto=autoTags(t);
 const profile={all:[]};
 for(const {id:dim} of dimensions){
  const raw=Object.hasOwn(manual,dim)?manual[dim]:auto,roots=new Set();
  for(const id of raw){const c=catalogById.get(id);if(c?.dim===dim)roots.add(c.parent||id)}
  profile[dim]=[...roots];profile.all.push(...roots);
 }
 tagCache.set(t,profile);
 return profile;
}
function tagsOf(t){return profileOf(t).all}
function stateDocument(){return {schema:4,categories,home:[...home],overrides,activeDim,expansion}}
function save(){try{const state=stateDocument();localStorage.setItem(STORE+'session',JSON.stringify(state));window.chrome?.webview?.postMessage({type:'saveState',state})}catch{msg('分类保存失败')}}
function applyHostState(state){if(!state||state.schema!==4||!Array.isArray(state.categories))return;const changed=JSON.stringify(state.overrides)!==JSON.stringify(overrides);localStorage.setItem(STORE+'session',JSON.stringify(state));const currentDim=activeDim;restore();activeDim=currentDim;render();if(changed&&editId&&($('songDetails').open||editorOnly))editSong(editId)}
function restore(){try{
 const raw=localStorage.getItem(STORE+'session'),s=JSON.parse(raw||'null');if(!s||!Array.isArray(s.categories))return;
 let old=null;try{old=JSON.parse(localStorage.getItem(STORE+'phase0-backup')||'null')}catch{}
 const known=new Map([...legacyDefinitions,...(old?.categories||[])].map(c=>[c.id,c]));
 const merged=new Map(definitions.map(c=>[c.id,{...c}]));
 const used=new Set(Object.values(s.overrides||{}).flatMap(v=>Array.isArray(v)?v:Object.values(v).flat()));
 for(const c of [...(old?.categories||[]),...s.categories]){if((c.id.startsWith('g-')||c.id.startsWith('m-'))&&!used.has(c.id))continue;const dim=dimensions.some(d=>d.id===c.dim)?c.dim:known.get(c.id)?.dim||'genre';merged.set(c.id,{...c,dim})}
 categories=[...merged.values()];catalogById=new Map(categories.map(c=>[c.id,c]));home=new Set(s.home||[]);
 if(s.schema>=3){overrides=s.overrides||{};activeDim=dimensions.some(d=>d.id===s.activeDim)?s.activeDim:'genre';expansion={...expansion,...s.expansion};return}
 // Preserve original bytes before migrating, including explicit empty edits.
 if(!localStorage.getItem(STORE+'before-dimensions-v3'))localStorage.setItem(STORE+'before-dimensions-v3',raw);
 overrides={};
 const migrate=(entries,fromBackup)=>{for(const [id,labels] of Object.entries(entries||{})){if(!Array.isArray(labels))continue;const value=overrides[id]||{};for(const d of dimensions){if(fromBackup&&d.id==='genre')continue;const ids=[...new Set(labels.filter(x=>dimOf(x)===d.id))];if(ids.length)value[d.id]=ids}if(!labels.length){for(const d of dimensions)if(!fromBackup||d.id!=='genre')value[d.id]=[]}overrides[id]=value}};
 migrate(old?.overrides,true);migrate(s.overrides,false);
 save();
 }catch{msg('读取分类设置失败，原设置未清除')}}
function counts(){if(cachedCounts)return cachedCounts;const result=Object.fromEntries(categories.map(c=>[c.id,0]));for(const t of tracks)for(const id of tagsOf(t))result[id]++;return cachedCounts=result}
function ranked(dim,n=counts()){return categories.filter(c=>c.dim===dim&&n[c.id]>0).sort((a,b)=>n[b.id]-n[a.id]||a.name.localeCompare(b.name,'zh-CN'))}
function recommend(dim,n=counts()){const all=ranked(dim,n),total=all.reduce((sum,c)=>sum+n[c.id],0);let sum=0;return all.filter(c=>{const include=all.length<=10||sum<total*.9;if(include)sum+=n[c.id];return include}).map(c=>c.id)}
function applyExpansion(){const n=counts();for(const d of dimensions)if(expansion[d.id]==='auto'){for(const c of categories.filter(c=>c.dim===d.id))home.delete(c.id);for(const id of recommend(d.id,n))home.add(id)}}
function groupData(){const n=counts(),groups=ranked(activeDim,n).filter(c=>home.has(c.id)).map(c=>({...c,count:n[c.id],songs:n[c.id]}));let hidden=0,hiddenSongs=0;const missing={known:0,pending:0,failed:0};for(const t of tracks){const ids=dimTags(t),votes=ids.filter(id=>!home.has(id)).length;hidden+=votes;if(votes)hiddenSongs++;if(!ids.length)missing[tagState(t,activeDim)]++}if(hidden)groups.push({id:'__other__',name:'其它',color:'#74798b',count:hidden,songs:hiddenSongs});for(const [state,id,name] of [['known','__unclassified__','未分类'],['pending','__pending__','待查询'],['failed','__failed__','查询失败']])if(missing[state])groups.push({id,name,color:'#65717e',count:missing[state],songs:missing[state]});return groups.sort((a,b)=>b.count-a.count||a.name.localeCompare(b.name,'zh-CN'))}
function matchesFilters(t){return dimensions.every(d=>!filters[d.id].size||dimTags(t,d.id).some(id=>filters[d.id].has(id)))}
function matchesView(t){if(!matchesFilters(t))return false;const ids=dimTags(t);if(selected==='__all__')return true;if(selected==='__other__')return ids.some(id=>!home.has(id));const state={__unclassified__:'known',__pending__:'pending',__failed__:'failed'}[selected];return state?!ids.length&&tagState(t,activeDim)===state:ids.includes(selected)}
function renderMap(){const groups=groupData(),root=$('map'),sum=groups.reduce((v,g)=>v+g.count,0);root.replaceChildren();if(!groups.length){root.textContent='正在等待歌单…';return}for(const g of treemap(groups,0,0,1,1)){const b=document.createElement('button');b.className='tile'+(g.id===selected?' selected':'')+(g.w*g.h<.04?' tiny':g.w*g.h<.09?' small':'');b.style.cssText=`top:${g.y*100}%;left:${g.x*100}%;width:${g.w*100}%;height:${g.h*100}%;background:${g.color}`;b.dataset.category=g.id;b.dataset.votes=g.count;b.dataset.share=g.count/sum;const name=document.createElement('div');name.className='name';name.textContent=g.name;const bottom=document.createElement('div');bottom.innerHTML=`<div class="size">${g.songs}<small> 首</small></div><div class="cover">${g.count} 票 · ${(g.count/sum*100).toFixed(1)}%</div>`;b.append(name,bottom);b.setAttribute('aria-pressed',String(g.id===selected));b.title=`${g.name}：涉及 ${g.songs} 首，${g.count} 票，当前维度总票数占比 ${(g.count/sum*100).toFixed(1)}%`;b.onclick=()=>choose(g.id,true);root.append(b)}}
function renderChooser(){const n=counts(),root=$('groups');root.replaceChildren();const d=dimensions.find(d=>d.id===activeDim),row=document.createElement('div');row.className='group-row';row.style.setProperty('--group',d.color);const label=document.createElement('div');label.className='group-name';label.textContent=d.name;const list=document.createElement('div');list.className='type-list';for(const c of categories.filter(c=>c.dim===activeDim&&!c.parent).sort((a,b)=>(n[b.id]||0)-(n[a.id]||0)||a.name.localeCompare(b.name,'zh-CN'))){const b=document.createElement('button');b.className='type'+(home.has(c.id)?' selected':'');b.style.setProperty('--type',c.color);b.innerHTML=`<span class="dot"></span><span class="type-name"></span><span class="cnt">${n[c.id]||0} 首</span><span class="mark">${home.has(c.id)?'✓':'＋'}</span>`;b.querySelector('.type-name').textContent=c.name;b.setAttribute('aria-pressed',String(home.has(c.id)));b.dataset.category=c.id;b.onclick=()=>{expansion[activeDim]='custom';home.has(c.id)?home.delete(c.id):home.add(c.id);if(selected===c.id&&!home.has(c.id))selected='__other__';render();save()};list.append(b)}row.append(label,list);root.append(row);$('recommendBtn').textContent=expansion[activeDim]==='auto'?'自动展开 · 90%':'系统推荐 · 90%'}
function renderDimensions(){const tabs=$('dimensionTabs');tabs.replaceChildren();for(const d of dimensions){const b=document.createElement('button');b.className='btn dimension-tab';b.textContent=d.name;b.dataset.dimension=d.id;b.setAttribute('aria-pressed',String(d.id===activeDim));b.onclick=()=>{activeDim=d.id;selected='__all__';songLimit=80;render(true);save()};tabs.append(b)}const n=counts(),list=ranked(activeDim,n),total=list.reduce((s,c)=>s+n[c.id],0),shown=list.filter(c=>home.has(c.id)).reduce((s,c)=>s+n[c.id],0),all=groupData().reduce((s,c)=>s+c.count,0);$('mapSummary').textContent=`整个歌单 ${tracks.length} 首 · 当前维度 ${all} 总票（含未分类） · 已展开 ${total?(shown/total*100).toFixed(1):'0'}% 分类票数 · 折叠不改变总票数`;
 const root=$('filterGroups');root.replaceChildren();for(const d of dimensions){const row=document.createElement('div');row.className='filter-row';const name=document.createElement('strong');name.textContent=d.name;row.append(name);for(const c of categories.filter(c=>c.dim===d.id&&(n[c.id]>0||filters[d.id].has(c.id))).sort((a,b)=>(n[b.id]||0)-(n[a.id]||0))){const b=document.createElement('button');b.className='chip'+(filters[d.id].has(c.id)?' on':'');b.textContent=c.name+' '+(n[c.id]||0);b.dataset.filter=c.id;b.setAttribute('aria-pressed',String(filters[d.id].has(c.id)));b.onclick=()=>{filters[d.id].has(c.id)?filters[d.id].delete(c.id):filters[d.id].add(c.id);selected='__all__';songLimit=80;render(true)};row.append(b)}root.append(row)}const count=tracks.filter(matchesFilters).length,labels=dimensions.filter(d=>filters[d.id].size).map(d=>[...filters[d.id]].map(id=>categories.find(c=>c.id===id)?.name).join(' / '));$('filterSummary').textContent=labels.length?'· '+labels.join(' ＋ ')+' · '+count+' 首':'· 未限制';}
function renderStats(){const all=counts();$('sAll').textContent=tracks.length.toLocaleString('zh-CN');$('sAssigned').textContent=categories.filter(c=>c.dim===activeDim).reduce((s,c)=>s+all[c.id],0);$('sCovered').textContent=tracks.filter(t=>dimTags(t).length).length;$('sHome').textContent=groupData().length;$('sVerified').textContent=tracks.filter(t=>Object.hasOwn(overrides[t.id]||{},activeDim)).length;$('sourceBadge').textContent='曲风：网易云；气质：网易云＋人工校正；来源：本地规则初判。手动修改只覆盖同维度。'}
function choose(id,clicked=false){selected=id;songLimit=80;const name={__all__:'全部歌曲',__other__:'其它',__unclassified__:'未分类',__pending__:'待查询',__failed__:'查询失败'}[id]||categories.find(c=>c.id===id)?.name||'全部歌曲';$('detailTitle').textContent=name;$('detailMeta').textContent=`${tracks.filter(matchesView).length} 首 · ${dimensions.find(d=>d.id===activeDim).name}维度`+(dimensions.some(d=>filters[d.id].size)?' · 已应用组合筛选':'');renderMap();renderSongs();if(clicked&&$('autoPlay').checked)random();if(clicked&&innerWidth<950)$('detailTitle').scrollIntoView({behavior:'smooth',block:'start'})}
function setDimensionTags(t,dim,ids){overrides[t.id]={...(overrides[t.id]||{}),[dim]:[...new Set(ids)]};render();save()}
function resetDimension(t,dim){if(overrides[t.id]){delete overrides[t.id][dim];if(!Object.keys(overrides[t.id]).length)delete overrides[t.id]}render();save()}
function render(reuse=false){
 ensureFineGenres();
 catalogById=new Map(categories.map(c=>[c.id,c]));
 if(!reuse)tagCache=new WeakMap();
 cachedCounts=null;
 if(editorOnly)return;
 for(const d of dimensions)for(const id of filters[d.id])if(dimOf(id)!==d.id)filters[d.id].delete(id);
 if(!selected.startsWith('__')&&dimOf(selected)!==activeDim)selected='__all__';
 if(tracks.length)applyExpansion();
 renderStats();renderDimensions();renderChooser();choose(selected)
}
function download(){const data={schema:3,tracks,categories,home:[...home],overrides,activeDim,expansion,preferences:prefs},blob=new Blob([JSON.stringify(data,null,2)],{type:'application/json'}),url=URL.createObjectURL(blob),a=document.createElement('a');a.href=url;a.download='music_atlas_dimensions_'+new Date().toISOString().slice(0,10)+'.json';a.click();setTimeout(()=>URL.revokeObjectURL(url),2000)}
$('clearFilters').onclick=()=>{filters={genre:new Set(),mood:new Set(),source:new Set()};selected='__all__';render()};
