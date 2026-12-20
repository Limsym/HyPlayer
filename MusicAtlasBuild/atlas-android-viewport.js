// Ephemeral UI state stays inside the current owner's in-memory ViewModel.
let viewportTimer=0, lastViewport='';
function rememberViewport(){
 if(!atlasHost||!snapshotId||editorOnly)return;
 const view={activeDim,selected,query:$('search').value.slice(0,256),limit:Math.min(songLimit,30000),
   scroll:Math.round(window.scrollY),panel:$('filterPanel').open,legend:$('categoryLegend').open,
   filters:Object.fromEntries(dimensions.map(d=>[d.id,[...filters[d.id]].slice(0,100)]))};
 // A refresh may repeat the same filters on a different playlist revision.
 const key=JSON.stringify([snapshotId,view]);
 if(key!==lastViewport){lastViewport=key;atlasHost.postMessage({type:'viewport',snapshotId,view})}
}
function restoreViewport(message){
 const view=message.view;
 if(!view||message.snapshotId!==snapshotId||editorOnly)return;
 if(dimensions.some(d=>d.id===view.activeDim))activeDim=view.activeDim;
 for(const d of dimensions){
  const choices=view.filters?.[d.id];
  filters[d.id]=new Set(Array.isArray(choices)?choices.filter(id=>dimOf(id)===d.id):[]);
 }
 if(['__all__','__other__','__unclassified__','__pending__','__failed__'].includes(view.selected)||
     dimOf(view.selected)===activeDim)selected=view.selected;
 $('search').value=typeof view.query==='string'?view.query.slice(0,256):'';
 $('filterPanel').open=!!view.panel;
 $('categoryLegend').open=!!view.legend;
 if(Number.isInteger(view.limit))songLimit=Math.max(80,Math.min(30000,view.limit));
 render(true);
 requestAnimationFrame(()=>{
  if(message.snapshotId!==snapshotId)return;
  if(Number.isFinite(view.scroll))window.scrollTo(0,Math.max(0,view.scroll));
  rememberViewport();
 });
}
document.addEventListener('click', ()=>queueMicrotask(rememberViewport));
$('search').addEventListener('input', rememberViewport);
$('search').maxLength=256;
for(const id of ['filterPanel','categoryLegend'])$(id).addEventListener('toggle',rememberViewport);
window.addEventListener('scroll', ()=>{
 clearTimeout(viewportTimer);
 viewportTimer=setTimeout(rememberViewport,140);
},{passive:true});
