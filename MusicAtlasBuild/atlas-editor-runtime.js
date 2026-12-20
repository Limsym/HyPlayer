function ensureFineGenres(){
 const known=new Set(categories.map(c=>c.id));
 for(const t of tracks)for(const name of t.styles||[]){
  const id='nc:'+name;if(known.has(id))continue;
  const root='nc:'+name.split('-')[0];
  if(!known.has(root)){known.add(root);categories.push({id:root,dim:'genre',name:name.split('-')[0],color:palette[categories.length%palette.length]})}
  if(id!==root){known.add(id);categories.push({id,dim:'genre',name,parent:root,color:palette[categories.length%palette.length]})}
 }
}
function tagState(t,dim){return Object.hasOwn(overrides[t.id]||{},dim)||dim==='source'||(dim==='mood'&&moodCorrection(t)&&autoMoodTags(t).length)?'known':dim==='genre'?t.genreState||'pending':t.emotionState||'pending'}
function providerText(t,dim){const values=dim==='genre'?t.styles||[]:t.emotions||[],state=dim==='genre'?t.genreState:t.emotionState;return values.length?values.join('、')+(state==='failed'?'（更新失败，显示缓存）':''):({known:'未提供',pending:'正在查询',failed:'查询失败'}[state]||'尚未查询')}
// A metadata or cross-window update may arrive halfway through typing a Chinese tag.
// Defer destructive DOM work until the IME commits. Draft names never enter a saved configuration.
let composingTag = null, tagRefreshQueued = false;
document.addEventListener('compositionstart', event => {
  if (event.target.closest?.('#tagEditor')) composingTag = event.target;
});
function finishTagComposition(event) {
  if (event.target !== composingTag) return;
  composingTag = null;
  if (tagRefreshQueued) {
    tagRefreshQueued = false;
    setTimeout(refreshTagEditor, 0);
  }
}
document.addEventListener('compositionend', finishTagComposition);
document.addEventListener('focusout', finishTagComposition);

function refreshTagEditor() {
  const modal = $('songDetails'), form = $('tagEditor');
  if (!editId || (!editorOnly && !modal.open)) return;
  if (composingTag && form.contains(composingTag)) { tagRefreshQueued = true; return }
  const name = form.querySelector('.tag-create input'), parent = form.querySelector('.tag-create select');
  const focused = document.activeElement;
  const selector = focused === name ? '.tag-create input' : focused === parent ? '.tag-create select' :
    focused === $('tagSearch') ? '#tagSearch' : null;
  const draft = {
    name:name?.value || '', parent:parent?.value || '', open:!!form.querySelector('details')?.open,
    start:focused?.selectionStart, end:focused?.selectionEnd, direction:focused?.selectionDirection,
    modal:modal.scrollTop, page:window.scrollY, results:$('tagResults')?.scrollTop || 0,
  };
  editSong(editId);
  const choice = form.querySelector('.tag-create select');
  if (choice) {
    form.querySelector('.tag-create input').value = draft.name;
    form.querySelector('details').open = draft.open;
    if ([...choice.options].some(o => o.value === draft.parent)) choice.value = draft.parent;
  }
  const target = selector && form.querySelector(selector);
  if (target) {
    target.focus({preventScroll:true});
    if (Number.isInteger(draft.start)) target.setSelectionRange(draft.start, draft.end, draft.direction);
  }
  if ($('tagResults')) $('tagResults').scrollTop = draft.results;
  modal.scrollTop = draft.modal;
  if (editorOnly) window.scrollTo(0,draft.page);
}

let editQuery='';
function editSong(id){
 if(editId!==id)editQuery='';
 editId=id;const t=tracks.find(t=>t.id===id);if(!t)return;
 $('editor').hidden=false;if(!editorOnly&&!$('songDetails').open)$('songDetails').showModal();
 $('editTitle').textContent=t.title+' — '+t.artist;
 const ed=$('tagEditor');ed.replaceChildren();
 const tabs=document.createElement('div');tabs.className='tag-tabs';for(const d of dimensions){const b=document.createElement('button');b.className='btn'+(editDim===d.id?' primary':'');b.textContent=d.name;b.dataset.editorDim=d.id;b.setAttribute('aria-pressed',String(editDim===d.id));b.onclick=()=>{editDim=d.id;editQuery='';editSong(id)};tabs.append(b)}
 const provenance=document.createElement('span');provenance.className='hint tag-provenance';provenance.id='tagProvenance';provenance.textContent=editDim==='genre'?'网易云细分：'+providerText(t,'genre'):editDim==='mood'?'网易云情绪：'+((t.emotions||[]).length?'已用 ★ 标记':providerText(t,'mood')):'来源：本地规则初判';tabs.append(provenance);ed.append(tabs);
 const assigned=rawTagsOf(t,editDim),effective=new Set(dimTags(t,editDim));
 const provider=new Set((editDim==='genre'?t.styles||[]:editDim==='mood'?(t.emotions||[]).filter(x=>moodNames.includes(x)):[]).map(s=>(editDim==='genre'?'nc:':'mood:')+s));
 const highlighted=c=>c.parent?assigned.includes(c.id):effective.has(c.id);
 const starred=c=>provider.has(c.id)||(!c.parent&&[...provider].some(id=>categories.find(x=>x.id===id)?.parent===c.id));
 const toggle=cid=>{const c=categories.find(c=>c.id===cid),next=new Set(rawTagsOf(t,editDim));if(highlighted(c)){for(const id of next)if(id===cid||(!c.parent&&categories.find(x=>x.id===id)?.parent===cid))next.delete(id)}else{if(c.parent)next.delete(c.parent);next.add(cid)}setDimensionTags(t,editDim,[...next]);editSong(id)};
 const correction=editDim==='mood'?moodCorrection(t):null,manual=Object.hasOwn(overrides[t.id]||{},editDim);
 const caption=document.createElement('p');caption.className='hint tag-caption';caption.textContent='高亮＝当前生效'+(editDim==='source'?'':' · ★＝网易云识别')+' · '+(manual?'手动修改优先':correction?'人工校正':'自动分类')+(!assigned.length?' · '+(tagState(t,editDim)==='known'?'未分类':tagState(t,editDim)==='failed'?'查询失败':'待查询'):'');if(correction)caption.title=(manual?'恢复自动标签后采用人工校正：':'人工校正：')+correction.reason;ed.append(caption);
 const search=document.createElement('input');search.type='search';search.className='search';search.id='tagSearch';search.value=editQuery;search.placeholder=editDim==='genre'?'搜索大类或细类，如：后摇、日本流行、民乐':'搜索标签';search.setAttribute('aria-label','搜索分类');ed.append(search);
 const results=document.createElement('div');results.className='tag-search-results';results.id='tagResults';ed.append(results);
 function showResults(){const q=search.value.trim().toLowerCase();results.replaceChildren();const choices=categories.filter(c=>c.dim===editDim&&!c.id.startsWith('g-')&&(q?c.name.toLowerCase().includes(q):!c.parent));for(const c of choices.sort((a,b)=>a.name.localeCompare(b.name,'zh-CN')).slice(0,80)){const b=document.createElement('button');b.className='chip'+(highlighted(c)?' on':'');b.textContent=c.name+(starred(c)?' ★':'');b.dataset.editCategory=c.id;b.dataset.provider=String(starred(c));b.setAttribute('aria-pressed',String(highlighted(c)));b.title=c.name+(starred(c)?' · 网易云识别':'')+(highlighted(c)?' · 当前生效':'');b.onclick=()=>toggle(c.id);results.append(b)}if(!choices.length)results.textContent='没有匹配类别，可在下面添加自定义标签';}
 search.oninput=()=>{editQuery=search.value;showResults()};showResults();
 const tools=document.createElement('div');tools.className='tag-tools';const reset=document.createElement('button');reset.className='btn';reset.textContent='恢复此维度自动标签';reset.dataset.resetDimension=editDim;reset.title=correction?'恢复网易云标签，并应用共享人工校正':'恢复此维度自动标签';reset.onclick=()=>{resetDimension(t,editDim);editSong(id)};const clear=document.createElement('button');clear.className='btn';clear.textContent='清空此维度';clear.onclick=()=>{setDimensionTags(t,editDim,[]);editSong(id)};tools.append(reset,clear);if(editorOnly&&(t.genreState==='failed'||t.emotionState==='failed')){const retry=document.createElement('button');retry.className='btn';retry.textContent='重试标签查询';retry.onclick=()=>window.chrome?.webview?.postMessage({type:'retryTags'});tools.append(retry)}ed.append(tools);
 const custom=document.createElement('details');const heading=document.createElement('summary');heading.textContent='添加自定义标签';custom.append(heading);const row=document.createElement('div');row.className='tag-create';const input=document.createElement('input');input.className='search';input.maxLength=40;input.placeholder='新标签名称';input.setAttribute('aria-label','自定义标签名称');const parent=document.createElement('select');parent.className='btn';parent.setAttribute('aria-label','所属地图大类');const empty=document.createElement('option');empty.value='';empty.textContent='独立地图类别';parent.append(empty);if(editDim==='genre')for(const c of categories.filter(c=>c.dim==='genre'&&!c.parent&&!c.id.startsWith('g-'))){const option=document.createElement('option');option.value=c.id;option.textContent=c.name;parent.append(option)}parent.hidden=editDim!=='genre';const add=document.createElement('button');add.className='btn';add.textContent='添加并选中';add.onclick=()=>{const name=input.value.trim();if(!name)return;const existing=categories.find(c=>c.dim===editDim&&c.name===name);if(existing){if(!assigned.includes(existing.id))toggle(existing.id);return}const cid='custom-'+Date.now().toString(36);categories.push({id:cid,name,dim:editDim,color:palette[categories.length%palette.length],...(parent.value?{parent:parent.value}:{})});setDimensionTags(t,editDim,[...assigned,cid]);editSong(id)};row.append(input,parent,add);custom.append(row);ed.append(custom);
}
