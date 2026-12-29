// Shared controller for the native Photo Desk apps. The host
// embeds these files and owns all paths, image decoding and persistent writes.
(() => {
'use strict';
const $ = id => document.getElementById(id);
const icon = id => '<svg class="ico" aria-hidden="true"><use href="#'+id+'"/></svg>';
const esc = text => String(text ?? '').replace(/[&<>"']/g, ch => ({'&':'&amp;','<':'&lt;','>':'&gt;','"':'&quot;',"'":'&#39;'}[ch]));
const send = (action, args = {}) => chrome.webview.postMessage({ action, ...args });
const touch=!!chrome.webview.android;
const mac=!!window.photoDeskMac;
const modKey=e=>mac?e.metaKey:e.ctrlKey;
const trashWarn=touch?'永久删除，不进入系统相册回收站，无法恢复。':mac?'永久删除，不进入系统废纸篓，无法恢复。':'永久删除，不进入 Windows 回收站，无法恢复。';
const key = p => ({id:p.id,version:p.version});
const mb = n => (n / 1048576).toFixed(2)+' MB';
const pad = n => String(n).padStart(2,'0');
const folderName = path => path.split(mac?'/':'\\').pop() || path;
const isUnc = path => typeof path === 'string' && path.startsWith('\\\\');
const src = (p, large=false) => '/'+(large?'large':'thumb')+'/'+p.id+'/'+p.version;
// Previews are always requested, even for offline rows, so a local cache can
// answer later. A failed request is never repeated for the same node.
const image = (p, extra='') => '<img alt="" '+extra+' src="'+src(p)+'">';
const photos = new Map(), preloaded = new Map();
const pendingEdits = new Map();
const selection = new PhotoSelection(p=>p.id);
let history=[], editSequence=0;
const albums = {all:'全部照片',none:'未评分',good:'四星及以上',gear:'设备与镜头',map:'照片地图',bin:'回收站'};
const icons = {all:'library',none:'unrated',good:'star',gear:'gearTab',map:'mapIcon',bin:'bin'};
const states = {ok:'回收站',missing:'文件缺失',offline:'离线',changed:'文件已变化',unverified:'无法核实'};
let folders=[], rows=[], album='all', filter='-1', sort='new', selected, big=false, auto=false;
let cameraFilter=null, lensFilter=null, filmFilter=null, tagFilter=null, mapGroup=null, locationAccess;
let gearTotals={cameras:new Map(),lenses:new Map(),films:new Map()};
let rollSummary=[], rollByKey=new Map();
let scanning=false, recycling=false, refreshing=false, importing=false, pinned=false, pending=0, showHint=true, timer, issues=[];
let sequence=0, detailsKey='', focusedKey='', infoVisible=false, binContext=null, restoreName='';
const systemAlbum = () => touch && album==='system';
let albumAccess, initialLibrary=true;
const inBin = () => album==='bin';
const inGear = () => album==='gear';
const inRoll = () => typeof album==='string' && album.startsWith('roll:');
const activeRollKey = () => inRoll()?album.slice(5):'';
const activeRoll = () => inRoll()?(rollByKey.get(activeRollKey())||null):null;
const current = () => photos.get(selected);
// Session accepts edits and their undo during a scan, but no other writes.
const locked = () => recycling||refreshing;
const busy = () => scanning||locked();
const galleryPhotos = () => Array.from(photos.values()).filter(p=>!p.trashed);
const narrow = () => matchMedia('(max-width:820px)').matches;
const folder = () => folders.find(f=>f.path===album);
const belongs = (p,f) => touch ? p.root===f.root : p.directory.toUpperCase()===f.path.toUpperCase() ||
    f.recursive && p.path.toUpperCase().startsWith(f.prefix);
const byDate = (a,b) => (a.info.date<b.info.date?1:a.info.date>b.info.date?-1:0) || a.id.localeCompare(b.id);
const byName = new Intl.Collator('zh-CN',{numeric:true,sensitivity:'base'});
const stamp = p => p.version+p.offline+p.trashed+(p.binStatus||'');
const statusText = p => p.trashed ? (states[p.binStatus]||states.unverified) : (p.offline?'文件离线':'');
// Only rows that need attention carry a badge on the tile.
const badgeText = p => p.trashed ? (p.binStatus==='ok'?'':statusText(p)) : (p.offline?'文件离线':'');
const usable = p => !p.trashed || p.binStatus==='ok';
const canEdit = p => !p.trashed&&!p.offline;
const fmtTime = iso => { const d=new Date(iso); return isNaN(d)?String(iso??'—')
    : d.getFullYear()+'.'+pad(d.getMonth()+1)+'.'+pad(d.getDate())+' '+pad(d.getHours())+':'+pad(d.getMinutes()); };

$('demo').title='刷新图库 · '+(mac?'⌘R':'F5');
$('demo').setAttribute('aria-label','刷新图库');
if(mac&&$('import')){$('import').title='导入目录 · ⌘ + I';$('import').setAttribute('aria-keyshortcuts','Meta+i');const k=$('import').querySelector('kbd');if(k)k.textContent='⌘ + I'}
$('libraryCover').hidden=true;
document.querySelector('.canvas').insertAdjacentHTML('beforeend','<span id="largeError" hidden></span>');
$('notice').insertAdjacentHTML('beforebegin','<div id="scan" hidden><span id="progress"></span><button id="resort" hidden></button><button id="details" hidden>查看跳过项</button><button id="stop">停止扫描</button><button id="hideScan" aria-label="收起提示">'+icon('close')+'</button></div>');
$('sortBy').closest('.picker').id='sortBox';
document.querySelector('.action').insertAdjacentHTML('beforeend',
  '<button id="forget" class="secondary" hidden title="移除记录" aria-label="移除记录"><span>移除记录</span></button>');
$('small').onerror=()=>$('small').removeAttribute('src');

function message(text, undoable=false, duration=undoable?3200:2600) {
  clearTimeout(timer);
  const toast=$('toast'), home=$('homePage');
  const host=$('tagDialog')?.open?$('tagDialog'):$('gearDialog')?.open?$('gearDialog'):$('rollDialog')?.open?$('rollDialog'):home&&!home.hidden?home:big?document.querySelector('.lightbox'):$('work');
  host.append(toast);
  toast.innerHTML='<span>'+esc(text)+'</span>'+(undoable?'<button id="undo">撤销</button>':'');
  toast.hidden=false;
  timer=setTimeout(()=>{toast.hidden=true},duration);
}
function dialog(title, body, ok, accept, danger=false, after=null) {
  const modal=$('modal');
  if(modal.open)modal.close();
  $('toast').hidden=true;
  modal.innerHTML='<h3 id="dialogTitle">'+esc(title)+'<button class="iconbtn" id="dismiss" aria-label="关闭">'+icon('close')+'</button></h3>'+body+
    '<div class="dialogActions">'+(ok?'<button class="secondary" id="cancel" autofocus>取消</button>':'')+
    '<button id="accept" class="'+(danger?'danger':'primary')+'">'+(ok||'知道了')+'</button></div>';
  $('dismiss').onclick=()=>modal.close();
  if(ok)$('cancel').onclick=()=>modal.close();
  $('accept').onclick=()=>{modal.close();accept?.()};
  modal.onclose=()=>{const next=after;after=null;next?.()};
  window.getSelection?.()?.removeAllRanges();
  modal.showModal();
  if(ok)$('cancel').focus();
  window.getSelection?.()?.removeAllRanges();
}
const issueBody = list => '<div class="issueList">'+list.map(x=>'<div>'+esc(x.path)+'<small>'+esc(x.reason)+'</small></div>').join('')+'</div>';
function problems(title, list) { dialog(title, issueBody(list)); }
function wireImages(root) { root.querySelectorAll('img').forEach(im=>{im.onerror=()=>im.removeAttribute('src')}); }
function lock(text) {
  recycling=true;$('layout').inert=true;
  message(text);clearTimeout(timer);header();
}
function unlock() { recycling=false;refreshing=false;$('layout').inert=false; }
function setFolders(data) {
  folders=data.map(f=>({...f,prefix:f.path.toUpperCase().replace(mac?/\/?$/:/\\?$/,'')+(mac?'/':'\\')}));
  if(!albums[album]&&!folder()&&!systemAlbum()&&!inRoll()) {album='all';filter='-1';selection.clear()}
}
function navigation() {
  const active=galleryPhotos();
  const counts={all:active.length,none:0,good:0,gear:active.length,map:active.filter(PhotoMap.valid).length,bin:photos.size-active.length};
  for(const p of active) { if(!p.stars)counts.none++; if(p.stars>=4)counts.good++ }
  const nav=(a,label,count,lead,idx)=>{
    const tag=idx!=null?(folders[idx].kind==='smb'?'SMB':folders[idx].kind==='webdav'?'DAV':isUnc(a)?'NAS':''):'';
    return '<button data-view="'+(idx==null?a:'d'+idx)+'" title="'+esc(a===label?label:albums[a]||a)+'" '+
      (a===album?'aria-current="page" ':'')+'class="'+(idx!=null?'dir ':'')+(a===album?'active':'')+'">'+
      icon(lead)+'<b>'+esc(label)+'</b>'+(tag?'<span class="nas">'+tag+'</span>':'')+'<span class="qty">'+count+'</span>'+
      (idx!=null?'<span title="目录选项" class="manage">···</span>':'')+'</button>';
  };
  $('collection').innerHTML=Object.keys(albums).map(a=>nav(a,albums[a],counts[a],icons[a])).join('');
  rollSummary=PhotoRolls.summarizeRolls(active);
  rollByKey=new Map(rollSummary.map(r=>[r.key,r]));
  if($('rolls')&&$('rollList')){
    $('rolls').hidden=!rollSummary.length;
    $('rollList').innerHTML=rollSummary.map(r=>{
      const view='roll:'+r.key;
      const on=album===view;
      const art=r.filmSpec&&!r.filmSpec.unknown?PhotoGear.renderFilmSvg(r.filmSpec):icon('filmRoll');
      const tip=[r.name,r.primaryFilm,r.count+' 张'].filter(Boolean).join(' · ');
      return '<button data-view="'+esc(view)+'" title="'+esc(tip)+'" '+(on?'aria-current="page" ':'')+'class="'+(on?'active':'')+'">'+
        '<span class="rollMiniArt">'+art+'</span><b>'+esc(r.name)+'</b><span class="qty">'+r.count+'</span></button>';
    }).join('');
  }
  if($('rollBar')){
    const r=activeRoll();
    $('rollBar').hidden=!r;
    if(r){
      $('rollBarArt').innerHTML=r.filmSpec&&!r.filmSpec.unknown?PhotoGear.renderFilmSvg(r.filmSpec):icon('filmRoll');
      $('rollBarTitle').textContent=r.name;
      const camShort=r.primaryCamera?PhotoGear.cameraSpec(r.primaryCamera).shortName:'';
      const lensShort=r.primaryLens&&r.primaryLens.toUpperCase()!==(r.primaryCamera||'').toUpperCase()?PhotoGear.lensSpec(r.primaryLens,r.primaryCamera).shortName:'';
      $('rollBarSub').textContent=[r.count+' 张',r.primaryFilm,camShort,lensShort,r.dateRange].filter(Boolean).join(' · ');
      const anyOnline=r.photos.some(p=>!p.offline);
      $('rollEditBtn').disabled=locked()||!anyOnline;
      $('rollSheetBtn').disabled=locked()||!anyOnline;
    }
  }
  $('folderList').innerHTML=folders.map((f,i)=>nav(f.path,folderName(f.path),active.reduce((n,p)=>n+Number(belongs(p,f)),0),'folder',i)).join('');
  $('folders').hidden=!touch&&!folders.length;
  photoMap.sync(active,locationAccess);
  $('mapBar').hidden=album!=='map';
  if(album==='map')$('mapBar').querySelector('span').textContent='所选地点 · '+active.filter(p=>mapGroup?.has(p.id)&&PhotoMap.valid(p)).length+' 张';
  const allGear=PhotoGear.summarize(active,null,null,null);
  gearTotals={
    cameras:new Map(allGear.cameras.map(x=>[x.key,x])),
    lenses:new Map(allGear.lenses.map(x=>[x.key,x])),
    films:new Map(allGear.films.map(x=>[x.key,x]))
  };
  const hasAnyFilm=allGear.films.some(x=>!x.unknown);
  const scopedGear=inGear()?PhotoGear.summarize(active,cameraFilter,lensFilter,filmFilter):allGear;
  gearBar.sync({
    visible:inGear()&&active.length>0,
    total:active.length,
    cameras:scopedGear.cameras,
    lenses:scopedGear.lenses,
    films:scopedGear.films,
    hasAnyFilm,
    activeCamera:inGear()?cameraFilter:null,
    activeLens:inGear()?lensFilter:null,
    activeFilm:inGear()?filmFilter:null
  });
  if(touch)touchControls.albumNavigation({
    access:albumAccess,active:systemAlbum(),photos:active,counts,folders:folders.length,
    nasFolders:folders.filter(f=>f.kind==='smb'||f.kind==='webdav').length,scanning
  });
  else homeControls?.sync({counts,folders:folders.length,photos:active,scanning});
  document.querySelector('.libraryStatus small').textContent=counts.all+' 张';
  const cover=active.find(p=>!p.offline);
  $('libraryCover').hidden=!cover;
  if(cover && $('libraryCover').getAttribute('src')!==src(cover))$('libraryCover').src=src(cover);
}
function header() {
  const sizes=[0,0,0,0,0,0];
  for(const p of rows)sizes[p.stars]++;
  const bin=inBin();
  $('title').textContent=systemAlbum()?'系统相册':inRoll()?(activeRoll()?.name||'胶片卷'):albums[album]||folderName(album);
  $('amount').textContent=rows.length+' 张';
  $('left').hidden=bin||album==='none'||!sizes[0];
  $('left').textContent='未评 '+sizes[0];
  $('spread').hidden=!rows.length||bin;
  $('spread').innerHTML=sizes.map((n,s)=>n?'<i class="s'+s+'" style="flex:'+n+'"></i>':'').join('');
  $('spread').title=sizes.map((n,s)=>(s?s+' 星':'未评分')+' '+n+' 张').join('，');
  $('spread').setAttribute('aria-label',$('spread').title);
  $('filterBox').hidden=bin;
  $('ratingFilter').value=album==='none'?'0':album==='good'?'4':filter;
  $('sortBox').hidden=bin;
  const active=galleryPhotos(), tagSummary=PhotoTags.summarize(active);
  $('tagFilterBox').hidden=bin||!tagSummary.length;
  if(!$('tagFilterBox').hidden){
    const tagCounts=new Map(tagSummary.map(x=>[x.key,0]));
    for(const p of active)if(scopeMatch(p))
      for(const k of new Set((p.tags||[]).map(PhotoTags.key)))if(tagCounts.has(k))tagCounts.set(k,tagCounts.get(k)+1);
    const tagOptions=tagSummary.map(x=>({...x,count:tagCounts.get(x.key)||0}))
      .sort((a,b)=>b.count-a.count||PhotoTags.compare(a.name,b.name));
    if(tagFilter){
      const at=tagOptions.findIndex(x=>x.key===tagFilter);
      if(at>0)tagOptions.unshift(tagOptions.splice(at,1)[0]);
    }
    $('tagFilter').innerHTML='<option value="">全部标签</option>'+tagOptions.map(x=>'<option value="'+esc(x.key)+'">'+esc(x.name+' · '+x.count+' 张')+'</option>').join('');
    $('tagFilter').value=tagFilter||'';
  }else{
    $('tagFilter').innerHTML='<option value="">全部标签</option>';
    $('tagFilter').value='';
  }
  $('sizeBox').hidden=big||bin;
  $('review').hidden=!bin;
  $('review').disabled=!rows.length||busy();
  $('notice').hidden=!bin||!rows.length;
  if(bin)$('noticeText').textContent='共 '+rows.length+' 张，合计 '+mb(rows.reduce((n,p)=>n+p.bytes,0))+'。可恢复到原位置，彻底删除后无法恢复。';
  $('showGrid').setAttribute('aria-pressed',!big);
  $('showFocus').setAttribute('aria-pressed',big);
  $('showFocus').disabled=$('infoButton').disabled=!rows.length;
  $('demo').disabled=busy();
  $('import').disabled=busy();
  if(!touch)homeControls?.syncBusy?.();
  if($('startImport'))$('startImport').disabled=busy();
  document.body.dataset.busy=String(busy());
}
function scopeMatch(p) {
  const dir=folder();
  if(inBin())return p.trashed;
  if(p.trashed||systemAlbum()&&!p.system)return false;
  if(album==='none'&&p.stars||album==='good'&&p.stars<4||dir&&!belongs(p,dir))return false;
  if(inRoll()&&PhotoRolls.rollKey(p)!==activeRollKey())return false;
  if(album==='map'&&(!mapGroup?.has(p.id)||!PhotoMap.valid(p)))return false;
  if(inGear()&&cameraFilter&&PhotoGear.cameraKey(p)!==cameraFilter)return false;
  if(inGear()&&lensFilter&&PhotoGear.lensKey(p)!==lensFilter)return false;
  if(inGear()&&filmFilter&&PhotoGear.filmKey(p)!==filmFilter)return false;
  return PhotoSelection.matches(p.stars,filter);
}
function syncTagFilter() {
  if(inBin()||(tagFilter&&!galleryPhotos().some(p=>PhotoTags.has(p.tags,tagFilter))))tagFilter=null;
}
function results() {
  const matches=Array.from(photos.values()).filter(p=>scopeMatch(p)&&(inBin()||!tagFilter||PhotoTags.has(p.tags,tagFilter)));
  if(inBin())return matches.sort((a,b)=>(b.trashAt||'').localeCompare(a.trashAt||'')||byName.compare(a.file,b.file));
  if(pinned){
    const rank=new Map(rows.map((p,i)=>[p.id,i]));
    pending+=matches.reduce((n,p)=>n+Number(!rank.has(p.id)),0);
    return matches.sort((a,b)=>(rank.get(a.id)??Infinity)-(rank.get(b.id)??Infinity));
  }
  return matches.sort((a,b)=>sort==='name'?byName.compare(a.file,b.file)||byDate(a,b):
      sort==='rate'?b.stars-a.stars||byDate(a,b):sort==='old'?byDate(b,a):byDate(a,b));
}
function draw(reset=false,follow=true) {
  syncTagFilter();
  const previous=rows.findIndex(p=>p.id===selected);
  rows=results();
  if(importing&&!pinned)selected=rows[0]?.id;
  else if(!rows.some(p=>p.id===selected))selected=rows[Math.max(0,Math.min(previous,rows.length-1))]?.id;
  selected=selection.reconcile(rows,selected);
  if(!rows.length){big=false;infoVisible=false}
  $('controls').hidden=!rows.length;
  $('gridView').hidden=big||!rows.length;
  $('bigView').hidden=!big||!rows.length;
  $('empty').hidden=!!rows.length;
  if(!rows.length){
    const fresh=!folders.length&&!galleryPhotos().length, bin=inBin();
    const title=bin?'回收站是空的':scanning?'正在查找照片…':fresh?'导入第一个照片目录':!galleryPhotos().length?'图库里没有照片':'没有符合条件的照片';
    const note=bin?'移入回收站的照片可在这里恢复或彻底删除。':scanning?'发现照片后就可以开始选片。':
      fresh&&touch?'选择一个照片文件夹。支持 JPEG、PNG、WebP、HEIC 和相机 RAW（含富士 RAF），部分格式需要设备支持。':
      fresh?'支持本机与 NAS 目录中的 JPEG、PNG 和相机 RAW（含富士 RAF）。评分只存到本机图库。':
      !galleryPhotos().length?'可在回收站恢复照片，或导入新的目录。':'试试其他筛选条件，或导入新的目录。';
    const clears=[];
    if(!scanning&&!bin){
      if(filter!=='-1')clears.push('<button class="secondary" id="clearFilter">清除评分筛选</button>');
      if(cameraFilter||lensFilter||filmFilter)clears.push('<button class="secondary" id="clearGear">清除设备/镜头/胶片筛选</button>');
      if(tagFilter)clears.push('<button class="secondary" id="clearTags">清除标签筛选</button>');
    }
    const actions=scanning||bin?'':clears.length?'<div class="emptyActions">'+clears.join('')+'</div>':
      fresh||album==='all'?'<div class="emptyActions"><button class="primary" id="startImport">'+icon('folder')+'导入目录</button></div>':
      '<div class="emptyActions"><button class="secondary" id="back">返回全部照片</button></div>';
    $('empty').innerHTML='<span class="glyph">'+icon(bin?'bin':fresh?'addAlbum':'photo')+'</span><strong>'+title+'</strong><p>'+note+'</p>'+actions;
  }
  if(touch)touchControls.albumPage(albumAccess,systemAlbum(),!rows.length&&filter==='-1'&&!tagFilter&&!scanning,rows.length);
  navigation();header();
  if(reset)$('gridView').scrollTop=0;
  $('resort').hidden=!pending;
  $('resort').textContent='新增 '+pending+' 张，重新排序';
  update(follow);
}
function go(a) {
  selection.clear();
  gearBar.close();
  if(a!=='gear'){cameraFilter=null;lensFilter=null;filmFilter=null}
  album=a;filter='-1';tagFilter=null;big=false;infoVisible=false;selected=undefined;rows=[];pinned=false;pending=0;
  $('layout').classList.remove('open');$('toast').hidden=true;
  draw(true);
  if(a==='bin')refresh(true);
}
function toggleGear(kind,key,fromInfo=false){
  if($('modal').open||recycling)return;
  selection.clear();
  gearBar.close();
  const entering=!inGear();
  album='gear';
  if(entering){filter='-1';cameraFilter=null;lensFilter=null;filmFilter=null}
  if(kind==='camera')cameraFilter=cameraFilter===key?null:key;
  else if(kind==='lens')lensFilter=lensFilter===key?null:key;
  else filmFilter=filmFilter===key?null:key;
  selected=undefined;pinned=false;pending=0;
  if(narrow()&&!fromInfo)$('layout').classList.remove('open');
  if(fromInfo&&(narrow()||touch))infoVisible=false;
  $('toast').hidden=true;
  draw(true);
}
function refresh(binOnly=false) {
  if(locked())return;
  if(scanning)return message(binOnly?'扫描进行中，稍后核对回收站':'扫描进行中，稍后刷新');
  refreshing=true;
  message(binOnly?'正在核对回收站…':'正在核对并刷新图库…');
  header();update(false);
  send(binOnly?'refreshBin':systemAlbum()?'refreshAlbum':'refresh');
}

// Virtualize both axes independently. Only visible items and a small margin
// receive image URLs, and unchanged nodes survive selection and scan updates.
function stars(n) {
  return '<span class="mini'+(!n?' none':'')+'">'+[1,2,3,4,5].map(i=>'<svg class="ico '+(n>=i?'on':'off')+'"><use href="#star"/></svg>').join('')+
    (n?'<i>'+n+'</i>':'')+'</span>';
}
const dots=n=>'<span class="dots">'+[1,2,3,4,5].map(i=>'<i class="'+(i<=n?'on':'')+'"></i>').join('')+'</span>';
const ratingLabel=p=>p.file+'，'+(p.stars?p.stars+' 星':'未评分')+(statusText(p)?'，'+statusText(p):'');
const tagsTitle=p=>(p.tags&&p.tags.length)?' · 标签：'+p.tags.slice(0,3).join('、')+(p.tags.length>3?' 等 '+p.tags.length+' 个':''):'';
const titleOf=(p,state)=>p.path+(state?' · '+state:'')+tagsTitle(p);
function build(p,film) {
  const el=document.createElement('button');
  const state=badgeText(p);
  el.dataset.id=p.id;
  el.dataset.stamp=stamp(p);
  el.dataset.stars=p.stars;
  el.setAttribute('aria-label',ratingLabel(p));
  el.title=titleOf(p,state);
  if(film){
    el.innerHTML=image(p)+dots(p.stars);
  }else{
    el.className='tile';
    el.innerHTML='<span class="frame">'+image(p)+'<span class="missing" hidden></span>'+
      (state?'<span class="state">'+esc(state)+'</span>':'')+
      '<span class="check"'+(p.trashed?'':' title="点击增减选择 · Shift 连选"')+'>'+icon('check')+'</span></span>'+
      '<span class="caption"><span>'+esc(p.file)+'</span>'+stars(p.stars)+'</span>';
  }
  const img=el.querySelector('img');
  img.onerror=()=>{
    if(img.getAttribute('src')===src(p,true)){
      // The large preview may be missing offline. Fall back once and keep
      // the attempt recorded so another scroll cannot start a retry loop.
      img.src=src(p);
      return;
    }
    img.removeAttribute('src');
    const label=el.querySelector('.missing');
    if(label){label.hidden=false;label.textContent=p.trashed?'暂无预览':'无法读取，请刷新'}
  };
  return el;
}
let detailTimer;
function sharpenVisibleTiles(box,scroll) {
  // Wait for the slider/scroll to settle before asking the NAS for full
  // previews. Cards in the virtual grid's overscan keep their thumbnails.
  const viewport=scroll.getBoundingClientRect();
  for(const node of box.children){
    if(node.dataset.detail)continue;
    const frame=node.querySelector('.frame').getBoundingClientRect();
    if(frame.bottom<=viewport.top||frame.top>=viewport.bottom)continue;
    const p=photos.get(node.dataset.id);
    if(!p)continue;
    // The frame crops with object-fit:cover. A portrait can need more pixels
    // than the width of its landscape card, even on a standard DPI monitor.
    const {width,height}=p.info, edge=Math.max(width,height);
    const scale=Math.max(frame.width/width,frame.height/height)*devicePixelRatio;
    if(edge<=512||edge*scale<=512)continue;
    const img=node.querySelector('img');
    node.dataset.detail='1';
    img.onload=()=>{node.querySelector('.missing').hidden=true};
    img.src=src(p,true);
  }
}
function render(follow=false) {
  clearTimeout(detailTimer);
  const box=big?$('strip'):$('tiles'), scroll=big?box:$('gridView');
  if(!rows.length||!box.clientWidth) {box.replaceChildren();return}
  const gap=innerWidth<=610?12:innerWidth<=820?14:innerWidth<=1220?16:20;
  const cols=big?1:thumbnailSize.columns(box.clientWidth,gap,Math.floor((box.clientWidth+gap)/(touch?110:165)));
  const enlarged=!big&&thumbnailSize.enlarged;
  const width=big?84:(box.clientWidth-(cols-1)*gap)/cols;
  const step=big?94:width*2/3+36+gap;
  const at=rows.findIndex(p=>p.id===selected);
  const total=Math.ceil(rows.length/cols)*step;
  if(big)box.style.setProperty('--extent',total+'px');else box.style.height=(total-gap)+'px';
  if(follow&&at>=0){
    const position=Math.floor(at/cols)*step;
    if(big)scroll.scrollLeft=position+47-box.clientWidth/2;
    else if(enlarged&&step+24>scroll.clientHeight)scroll.scrollTop=position+(step+24-scroll.clientHeight)/2;
    else if(position<scroll.scrollTop)scroll.scrollTop=position;
    else if(position+step+24>scroll.scrollTop+scroll.clientHeight)scroll.scrollTop=position+step+24-scroll.clientHeight;
  }
  const start=big?scroll.scrollLeft:scroll.scrollTop;
  const end=start+(big?scroll.clientWidth:scroll.clientHeight);
  const from=Math.max(0,(Math.floor(start/step)-2)*cols),to=Math.min(rows.length,(Math.ceil(end/step)+2)*cols);
  const old=new Map([...box.children].map(el=>[el.dataset.id,el]));
  for(let i=from;i<to;i++){
    const p=rows[i];
    let node=old.get(p.id);
    if(!node||node.dataset.stamp!==stamp(p)||!enlarged&&node.dataset.detail){
      node?.remove();node=build(p,big);box.append(node);
    }else if(+node.dataset.stars!==p.stars){
      node.dataset.stars=p.stars;
      node.setAttribute('aria-label',ratingLabel(p));
      node.querySelector(big?'.dots':'.mini').outerHTML=big?dots(p.stars):stars(p.stars);
    }
    node.style.left=(big?i*step+4:(i%cols)*(width+gap))+'px';
    if(!big){node.style.top=Math.floor(i/cols)*step+'px';node.style.width=width+'px'}
    node.title=titleOf(p,badgeText(p));
    selection.paint(node,p.id,selected);
    old.delete(p.id);
  }
  old.forEach(node=>node.remove());
  if(enlarged)detailTimer=setTimeout(()=>sharpenVisibleTiles(box,scroll),140);
}
function info(p){
  const meta=p.info;
  const group=(name,pairs)=>'<h4>'+name+'</h4><dl>'+pairs.map(([k,v])=>'<div><dt>'+k+'</dt><dd>'+esc(v||'—')+'</dd></div>').join('')+'</dl>';
  const state=statusText(p);
  const badge=p.trashed?(state||'回收站'):(p.offline?'离线':p.kind==='smb'?'SMB':p.kind==='webdav'?'WebDAV':p.mediaOnly?'系统相册':touch?'授权目录':isUnc(p.directory)?'NAS':'本机');
  const bin=p.trashed?group('回收站',[['回收时间',fmtTime(p.trashAt)],['回收位置',p.trashPath],['状态',state||'正常']]):'';
  const tags=p.tags||[];
  const tagChips=tags.map(t=>{
    const name=esc(t);
    return '<span class="tagChip"><button class="tagName" data-tag="'+name+'" aria-pressed="'+String(tagFilter===PhotoTags.key(t))+'" title="'+esc('只看带「'+t+'」的照片')+'"'+(inBin()?' disabled':'')+'>'+name+'</button>'+
      '<button class="tagRemove" data-tag="'+name+'" aria-label="'+esc('移除标签 '+t)+'" title="'+esc('移除标签 '+t)+'"'+(inBin()?' disabled':'')+'>'+icon('close')+'</button></span>';
  }).join('');
  const tagsHtml='<h4>标签</h4><div class="tagList" id="tagList">'+tagChips+(inBin()?'':'<button class="tagAdd" id="tagAdd" aria-haspopup="dialog" aria-controls="tagDialog">添加标签</button>')+'</div>'+
    (tags.length?'':'<p class="tagEmpty" id="tagEmpty">还没有标签</p>');
  const cSpec=PhotoGear.cameraSpec(meta.camera);
  const lSpec=PhotoGear.lensSpec(meta.lens,meta.camera);
  const fSpec=PhotoGear.filmSpec(meta.film);
  const cTotal=gearTotals.cameras.get(cSpec.key)?.count||0;
  const lTotal=gearTotals.lenses.get(lSpec.key)?.count||0;
  const fTotal=gearTotals.films.get(fSpec.key)?.count||0;
  const cAliasNote=(!cSpec.unknown&&cSpec.rawName&&cSpec.rawName.toUpperCase()!==cSpec.fullName.toUpperCase())?' · '+cSpec.rawName:'';
  const cSub=(cSpec.unknown?'未记录设备':cSpec.category+cAliasNote+(cTotal?' · 图库 '+cTotal+' 张':''))+(p.cameraOverride!=null?' · 手动':'');
  const lSub=(lSpec.unknown?'未记录镜头':lSpec.category+(lTotal?' · 图库 '+lTotal+' 张':''))+(p.lensOverride!=null?' · 手动':'');
  const fSub=(fSpec.unknown?'点击记录胶片型号':fSpec.category+(fTotal?' · 图库 '+fTotal+' 张':''))+(p.filmOverride!=null?' · 手动':'');
  const filmCard=fSpec.unknown
    ?'<button class="gearCard" data-gear-edit="film"'+(inBin()||p.offline||locked()?' disabled':'')+' title="记录胶片型号">'+
      PhotoGear.renderFilmSvg(fSpec)+'<span><b>'+esc(fSpec.shortName)+'</b><small>'+esc(fSub)+'</small></span></button>'
    :'<button class="gearCard" data-gear="film" data-key="'+esc(fSpec.key)+'" aria-pressed="'+String(inGear()&&filmFilter===fSpec.key)+'"'+(inBin()?' disabled':'')+' title="'+esc('只看 '+fSpec.shortName)+'">'+
      PhotoGear.renderFilmSvg(fSpec)+'<span><b>'+esc(fSpec.shortName)+'</b><small>'+esc(fSub)+'</small></span></button>';
  const rName=PhotoRolls.rollName(p), rKey=PhotoRolls.rollKey(p), rObj=rKey?rollByKey.get(rKey):null;
  const rollArt=rObj?.filmSpec&&!rObj.filmSpec.unknown?PhotoGear.renderFilmSvg(rObj.filmSpec):'<span class="gearImg" style="display:grid;place-items:center;color:var(--faint)">'+icon('filmRoll')+'</span>';
  const rSub=rName?('胶片卷'+(rObj?' · 本卷 '+rObj.count+' 张':'')+(p.rollOverride!=null?' · 手动':'')):'点击标记为同一卷胶片';
  const rollCard=rName
    ?'<button class="gearCard" data-roll="open" data-key="'+esc(rKey)+'" aria-pressed="'+String(inRoll()&&activeRollKey()===rKey)+'"'+(inBin()?' disabled':'')+' title="'+esc('查看胶片卷「'+rName+'」')+'">'+
      rollArt+'<span><b>'+esc(rName)+'</b><small>'+esc(rSub)+'</small></span></button>'
    :'<button class="gearCard" data-roll="assign"'+(inBin()||p.offline||locked()?' disabled':'')+' title="归入胶片卷">'+
      rollArt+'<span><b>未归入胶片卷</b><small>'+esc(rSub)+'</small></span></button>';
  const origMatch=(!inBin()&&!p.offline)?PhotoGear.findOriginalMatch(p,galleryPhotos(),q=>q.id):null;
  const origHtml=origMatch
    ?'<button class="gearOrigBtn" id="gearSyncOriginal"'+(locked()?' disabled':'')+' title="'+esc('从 '+origMatch.source.file+' 同步 '+origMatch.labels.join('、'))+'">'+
      '<span><b>从同名原片同步</b><small>来自 '+esc(origMatch.source.file)+' · '+esc(origMatch.labels.join('、'))+'</small></span>'+icon('next')+'</button>'
    :'';
  const gearHtml='<div class="gearHeading"><h4>相机、镜头与胶片</h4>'+(inBin()?'':'<button class="gearEditBtn" id="gearEdit" aria-haspopup="dialog" aria-controls="gearDialog"'+(p.offline||locked()?' disabled':'')+'>'+icon('edit')+'修改</button>')+'</div><div class="gearCards">'+
    '<button class="gearCard" data-gear="camera" data-key="'+esc(cSpec.key)+'" aria-pressed="'+String(inGear()&&cameraFilter===cSpec.key)+'"'+(cSpec.unknown||inBin()?' disabled':'')+' title="'+esc(cSpec.unknown?'未记录设备':'只看 '+cSpec.fullName)+'">'+
      PhotoGear.renderCameraSvg(cSpec)+'<span><b>'+esc(cSpec.fullName)+'</b><small>'+esc(cSub)+'</small></span></button>'+
    '<button class="gearCard" data-gear="lens" data-key="'+esc(lSpec.key)+'" aria-pressed="'+String(inGear()&&lensFilter===lSpec.key)+'"'+(lSpec.unknown||inBin()?' disabled':'')+' title="'+esc(lSpec.unknown?'未记录镜头':'只看 '+lSpec.shortName)+'">'+
      PhotoGear.renderLensSvg(lSpec)+'<span><b>'+esc(lSpec.shortName)+'</b><small>'+esc(lSub)+'</small></span></button>'+
    filmCard+rollCard+'</div>'+origHtml;
  return '<h3>照片信息<button id="closeInfo" class="iconbtn" aria-label="关闭信息">'+icon('close')+'</button></h3>'+image(p,'class="preview"')+
    '<div class="infoFile"><b>'+esc(p.file)+'</b><span>'+esc(badge)+'</span></div><p class="path">'+esc(p.path)+'</p>'+bin+
    group('文件',[[meta.fromExif?'拍摄时间':'修改时间',meta.date],[meta.preview?'内嵌预览':'分辨率',meta.width+' × '+meta.height],['文件大小',mb(p.bytes)]])+
    tagsHtml+photoMap.info(p)+gearHtml;
}
function lightbox(p) {
  const at=rows.findIndex(q=>q.id===p.id);
  $('prev').disabled=at===0;$('nextBtn').disabled=at===rows.length-1;
  $('pos').textContent=(at+1)+' / '+rows.length+(selection.many?' · 已选 '+selection.ids.size:'');$('hint').hidden=inBin()||!showHint;
  const tag=stamp(p);
  if(focusedKey===tag)return;
  focusedKey=tag;
  const large=$('large'), problem=$('largeError');
  problem.hidden=true;
  const load=q=>{
    if(!preloaded.has(q.version)){
      const im=new Image();
      // A late failure must not evict a replacement request for the same version.
      im.onerror=()=>{if(preloaded.get(q.version)===im)preloaded.delete(q.version)};
      im.src=src(q,true);preloaded.set(q.version,im);
    }
    return preloaded.get(q.version);
  };
  const request=++sequence, full=load(p);
  const adjacent=[rows[at-1],rows[at+1]].filter(q=>q&&!q.offline);
  for(const id of preloaded.keys())if(id!==p.version&&!adjacent.some(q=>q.version===id))preloaded.delete(id);
  large.removeAttribute('src');
  large.src=src(p);
  full.decode().then(()=>{
    if(request!==sequence||focusedKey!==tag)return;
    large.src=full.src;
    adjacent.forEach(load);
  }).catch(()=>{
    if(preloaded.get(p.version)===full)preloaded.delete(p.version);
    if(request===sequence&&focusedKey===tag){
      problem.hidden=false;
      problem.textContent=p.offline?'文件离线，暂无预览。请检查目录后刷新。':'无法加载照片，请刷新图库。';
      large.removeAttribute('src');
    }
  });
}
function update(follow=true) {
  syncFrameShortcut();
  syncEditorShortcut();
  $('infoPanel').hidden=!infoVisible;$('infoButton').setAttribute('aria-pressed',infoVisible);
  const p=current(), items=selection.items(rows,p);
  const rating=selection.footer(items);
  $('tagCurrent').hidden=inBin()||!items.length;
  if(!$('tagCurrent').hidden){
    const allOffline=items.every(q=>q.offline);
    $('tagCurrent').setAttribute('aria-disabled',String(allOffline||locked()));
    $('tagCurrent').title=allOffline?'所选照片全部离线，无法添加标签':items.length>1?'标签 · 已选 '+items.length+' 张'+(touch?'':' · T'):'标签'+(touch?'':' · T');
    $('tagCurrent').setAttribute('aria-label',$('tagCurrent').title);
  }
  $('gearCurrent').hidden=inBin()||!items.length;
  if(!$('gearCurrent').hidden){
    const allOffline=items.every(q=>q.offline);
    $('gearCurrent').setAttribute('aria-disabled',String(allOffline||locked()));
    $('gearCurrent').title=allOffline?'所选照片全部离线，无法修改设备信息':items.length>1?'设备与镜头 · 已选 '+items.length+' 张'+(touch?'':' · G'):'设备与镜头'+(touch?'':' · G');
    $('gearCurrent').setAttribute('aria-label',$('gearCurrent').title);
  }
  if($('rollCurrent')){
    $('rollCurrent').hidden=inBin()||!items.length;
    if(!$('rollCurrent').hidden){
      const allOffline=items.every(q=>q.offline);
      $('rollCurrent').setAttribute('aria-disabled',String(allOffline||locked()));
      $('rollCurrent').title=allOffline?'所选照片全部离线，无法归入胶片卷':items.length>1?'归入胶片卷 · 已选 '+items.length+' 张'+(touch?'':' · R'):'归入胶片卷'+(touch?'':' · R');
      $('rollCurrent').setAttribute('aria-label',$('rollCurrent').title);
    }
  }
  if(touch)touchControls.sync({big,bin:inBin(),count:items.length,filtered:$('ratingFilter').value!=='-1'||!!tagFilter});
  if(!big||!p){sequence++;focusedKey='';preloaded.clear();$('large').removeAttribute('src')}
  if(!p){$('strip').replaceChildren();$('tiles').replaceChildren();return}
  if($('small').getAttribute('src')!==src(p)){
    $('small').removeAttribute('src');
    $('small').src=src(p);
  }
  const state=statusText(p), bin=!!p.trashed;
  $('name').textContent=p.file;$('name').title=p.path;
  $('folderName').textContent=bin?(state||'回收站'):(p.offline?'文件离线':folderName(p.directory));
  $('takenAt').textContent=bin?fmtTime(p.trashAt):p.info.date.slice(0,16);
  $('advance').hidden=bin||selection.many;
  $('rating').hidden=bin;
  const offline=items.some(item=>item.offline);
  $('advance').setAttribute('aria-checked',auto);
  $('rating').innerHTML=[1,2,3,4,5].map(n=>'<button class="'+(n<=rating?'lit':'')+'" data-rate="'+n+'" '+
    (bin||offline||locked()?'disabled':'')+' title="'+(n===rating?'清空评分':n+' 星')+'">'+icon('star')+'</button>').join('')+(bin?'':'<kbd>1 – 5</kbd>');
  $('mark').classList.toggle('restore',bin);
  $('mark').innerHTML=bin?icon('restore')+'<span>恢复照片</span>':icon('trash')+'<span>移入回收站</span><kbd>Delete</kbd>';
  $('mark').title=bin?'恢复照片':scanning?'请先停止扫描或等待扫描完成':selection.many?'移入回收站前核对所选照片':'移入回收站 · '+(mac?'⌘Z':'Ctrl+Z')+' 撤销';
  if(touch&&items.some(q=>q.mediaOnly)){
    $('mark').innerHTML=icon('folder')+'<span>授权原目录</span>';
    $('mark').title='回收前需授权照片所在目录';
    $('mark').setAttribute('aria-label',$('mark').title);
  }
  $('mark').disabled=busy()||(bin?!usable(p):items.every(q=>q.offline));
  if(offline&&!bin)$('rating').title='选区中有离线照片，请先取消选中或重新连接';
  else $('rating').removeAttribute('title');
  $('purge').hidden=!bin;$('purge').disabled=busy()||!usable(p);
  $('forget').hidden=!(bin&&p.binStatus==='missing');$('forget').disabled=busy();
  const origMatchForKey=(infoVisible&&!inBin()&&!p.offline)?PhotoGear.findOriginalMatch(p,galleryPhotos(),q=>q.id):null;
  const infoKey=stamp(p)+'|'+locationAccess+'|'+JSON.stringify(p.info.location)+'|'+(p.info.camera||'')+'|'+(p.info.lens||'')+'|'+(p.info.film||'')+'|'+(p.info.roll||'')+'|'+(p.cameraOverride==null?'~':p.cameraOverride)+'|'+(p.lensOverride==null?'~':p.lensOverride)+'|'+(p.filmOverride==null?'~':p.filmOverride)+'|'+(p.rollOverride==null?'~':p.rollOverride)+'|'+album+'|'+(cameraFilter||'')+'|'+(lensFilter||'')+'|'+(filmFilter||'')+'|'+(gearTotals.cameras.get(PhotoGear.cameraKey(p))?.count||0)+'|'+(gearTotals.films.get(PhotoGear.filmKey(p))?.count||0)+'|'+(rollByKey.get(PhotoRolls.rollKey(p))?.count||0)+'|'+JSON.stringify(p.tags||[])+'|'+(tagFilter||'')+'|'+p.stars+'|'+(origMatchForKey?origMatchForKey.source.id+':'+origMatchForKey.labels.join(','):'');
  if(infoVisible && detailsKey!==infoKey){
    $('infoPanel').innerHTML=info(p);detailsKey=infoKey;$('infoPanel').scrollTop=0;
    wireImages($('infoPanel'));
  }
  if(big)lightbox(p);
  render(follow);
}
function lockOrder(){if(scanning)pinned=true}
function view(next) {
  if(!current())return;
  big=next;lockOrder();$('toast').hidden=true;
  $('gridView').hidden=big;$('bigView').hidden=!big;
  header();update();
}
function choose(id,modifiers) {
  if(!rows.some(p=>p.id===id))return;
  lockOrder();
  selected=selection.pick(rows,selected,id,inBin()?undefined:modifiers);
  if(big)showHint=false;
  update();
}
function cancelSelection() {selection.clear();update()}
function step(n,modifiers) {
  const next=rows[rows.findIndex(p=>p.id===selected)+n];
  if(next)choose(next.id,modifiers);
}
function captureGearBefore(p,nextGear,writeFile=false) {
  const saved={};
  if('camera' in nextGear){
    saved.camera=p.cameraOverride??null;
    if(writeFile)saved.fileCamera=p.exifCamera??'';
  }
  if('lens' in nextGear){
    saved.lens=p.lensOverride??null;
    if(writeFile)saved.fileLens=p.exifLens??'';
  }
  if('film' in nextGear){
    saved.film=p.filmOverride??null;
    if(writeFile)saved.fileFilm=p.exifFilm??'';
  }
  if('roll' in nextGear){
    saved.roll=p.rollOverride??null;
    if(writeFile)saved.fileRoll=p.exifRoll??'';
  }
  return saved;
}
function gearUndoPayload(p,savedGear,writeFile) {
  const out={};
  const synced=writeFile&&!p?.mediaOnly;
  if('camera' in savedGear)out.camera=synced?savedGear.fileCamera:savedGear.camera;
  if('lens' in savedGear)out.lens=synced?savedGear.fileLens:savedGear.lens;
  if('film' in savedGear)out.film=synced?savedGear.fileFilm:savedGear.film;
  if('roll' in savedGear)out.roll=synced?savedGear.fileRoll:savedGear.roll;
  return out;
}
function applyGearSnapshot(p,gear,writeFile=false) {
  if(!p||!gear)return;
  const info={...(p.info||{})};
  const synced=writeFile&&!p.mediaOnly;
  if('camera' in gear){
    if(synced&&gear.camera!==null){
      p.exifCamera=gear.camera||null;
      p.cameraOverride=null;
      info.camera=gear.camera||null;
    }else{
      p.cameraOverride=gear.camera;
      info.camera=gear.camera==null?(p.exifCamera??null):(gear.camera||null);
    }
  }
  if('lens' in gear){
    if(synced&&gear.lens!==null){
      p.exifLens=gear.lens||null;
      p.lensOverride=null;
      info.lens=gear.lens||null;
    }else{
      p.lensOverride=gear.lens;
      info.lens=gear.lens==null?(p.exifLens??null):(gear.lens||null);
    }
  }
  if('film' in gear){
    if(synced&&gear.film!==null){
      p.exifFilm=gear.film||null;
      p.filmOverride=null;
      info.film=gear.film||null;
    }else{
      p.filmOverride=gear.film;
      info.film=gear.film==null?(p.exifFilm??null):(gear.film||null);
    }
  }
  if('roll' in gear){
    if(synced&&gear.roll!==null){
      p.exifRoll=gear.roll||null;
      p.rollOverride=null;
      info.roll=gear.roll||null;
    }else{
      p.rollOverride=gear.roll;
      info.roll=gear.roll==null?(p.exifRoll??null):(gear.roll||null);
    }
  }
  p.info=info;
}
function captureMetaBefore(p,nextMeta,writeFile=false) {
  const saved={};
  if('camera' in nextMeta||'lens' in nextMeta||'film' in nextMeta||'roll' in nextMeta){
    saved.gear=captureGearBefore(p,nextMeta,writeFile);
  }
  if('stars' in nextMeta)saved.stars=p.stars;
  if('tags' in nextMeta)saved.tags=(p.tags||[]).slice();
  return saved;
}
function metaUndoPayload(p,savedMeta,writeFile) {
  const out=savedMeta.gear?gearUndoPayload(p,savedMeta.gear,writeFile):{};
  if('stars' in savedMeta)out.stars=savedMeta.stars;
  if('tags' in savedMeta)out.tags=(savedMeta.tags||[]).slice();
  return out;
}
function applyMetaSnapshot(p,meta,writeFile=false) {
  if(!p||!meta)return;
  if('camera' in meta||'lens' in meta||'film' in meta||'roll' in meta)applyGearSnapshot(p,meta,writeFile);
  if('stars' in meta)p.stars=meta.stars;
  if('tags' in meta)p.tags=(meta.tags||[]).slice();
}
function formatFileWriteNote(fw,field) {
  if(!fw)return '';
  const parts=[];
  const xmpOnly=field==='stars'||field==='tags';
  if(fw.exif>0){
    if(xmpOnly)parts.push(fw.exif===1&&!fw.xmp&&!fw.skipped?'已写入文件 XMP':'写入 '+fw.exif+' 张文件 XMP');
    else parts.push(fw.exif===1&&!fw.xmp&&!fw.skipped?'已写入 EXIF':'写入 '+fw.exif+' 张 EXIF');
  }
  if(fw.xmp>0)parts.push(fw.xmp===1&&!fw.exif&&!fw.skipped?'已更新 .xmp':'更新 '+fw.xmp+' 个 .xmp');
  if(fw.skipped>0)parts.push(fw.skippedReason||(fw.skipped+' 张仅保存到图库'));
  return parts.join('、');
}
function submitEdit(items,field,values,undoEntry,options={}) {
  const editId=++editSequence;
  const writeFile=undoEntry?!!undoEntry.writeFile:!!options.writeFile;
  const entry=undoEntry||{album,filter,tag:tagFilter,mapGroup:album==='map'?mapGroup:null,camera:cameraFilter,lens:lensFilter,film:filmFilter,big,selected,editId,field,writeFile,
    before:new Map(items.map(p=>[p.id,
      field==='gear'?{...key(p),gear:captureGearBefore(p,values.get(p.id),writeFile)}:
      field==='meta'?{...key(p),meta:captureMetaBefore(p,values.get(p.id),writeFile)}:
      field==='tags'?{...key(p),tags:(p.tags||[]).slice()}:
      {...key(p),[field]:p[field]}]))};
  if(!undoEntry)history.push(entry);
  const changes=items.map(p=>{
    if(field==='gear'){
      const g=undoEntry?gearUndoPayload(p,entry.before.get(p.id).gear,writeFile):values.get(p.id);
      return {...key(p),gear:g};
    }
    if(field==='meta'){
      const m=undoEntry?metaUndoPayload(p,entry.before.get(p.id).meta,writeFile):values.get(p.id);
      return {...key(p),meta:m};
    }
    return {...key(p),[field]:undoEntry?entry.before.get(p.id)[field]:values.get(p.id)};
  });
  pendingEdits.set(editId,{entry,field,writeFile,toastText:options.toastText||null,changes:new Map(changes.map(c=>[c.id,c])),undo:!!undoEntry});
  const wire=changes.map(c=>field==='gear'?{id:c.id,version:c.version,...c.gear}:field==='meta'?{id:c.id,version:c.version,...c.meta}:c);
  const payload=wire.length===1?{...wire[0],editId}:{items:wire,editId};
  if(writeFile)payload.writeFile=true;
  send('edit',payload);
  for(const change of changes){
    if(field==='gear')applyGearSnapshot(photos.get(change.id),change.gear,writeFile);
    else if(field==='meta')applyMetaSnapshot(photos.get(change.id),change.meta,writeFile);
    else photos.get(change.id)[field]=change[field];
  }
  return editId;
}
function mergePhoto(p) {
  // Reapply queued edits after a scan or failed write, rebasing each undo
  // value independently so a mixed selection restores its original values.
  for(const {entry,field,writeFile,changes,undo} of pendingEdits.values()) {
    const change=changes.get(p.id);
    if(!change||change.version!==p.version)continue;
    if(field==='gear'){
      if(!undo)entry.before.get(p.id).gear=captureGearBefore(p,change.gear,writeFile);
      applyGearSnapshot(p,change.gear,writeFile);
    }else if(field==='meta'){
      if(!undo)entry.before.get(p.id).meta=captureMetaBefore(p,change.meta,writeFile);
      applyMetaSnapshot(p,change.meta,writeFile);
    }else{
      if(!undo)entry.before.get(p.id)[field]=field==='tags'?(p.tags||[]).slice():p[field];
      p[field]=change[field];
    }
  }
  photos.set(p.id,p);
}
function matchesBatch(ticket,batch) {
  const p=photos.get(ticket.id);
  return p?.trashed&&p.version===ticket.version&&p.trashBatch===batch;
}
function validEntry(entry) {
  if(entry.token)return entry.items.some(t=>matchesBatch(t,entry.batch));
  // Keep older ratings while their photos are in the bin. Undoing the move
  // restores the same identities and makes these ratings editable again.
  for(const saved of entry.before.values()){
    const p=photos.get(saved.id);
    if(!p||p.version!==saved.version)return false;
  }
  return true;
}
function pruneHistory() {history=history.filter(validEntry)}
function editResult({editId,error,photo,photos:corrections,fileWrite,partial}) {
  const command=pendingEdits.get(editId);
  pendingEdits.delete(editId);
  if(!command)return;
  if(!error) {
    const updated=corrections||(photo?[photo]:[]);
    if(updated.length) {
      updated.forEach(mergePhoto);
      draw(false,false);
      if(tagDialog.isOpen())tagDialog.refresh();
      if(gearDialog.isOpen())gearDialog.refresh();
      if(rollDialog.isOpen())rollDialog.refresh();
    }
    if(fileWrite) {
      const note=formatFileWriteNote(fileWrite,command.field);
      if(note) {
        if(command.undo)message('已撤销 · '+note,false);
        else if(command.toastText)message(command.toastText+' · '+note,true);
      }
    }
    return;
  }
  const {entry,undo}=command;
  if(tagDialog.isOpen())tagDialog.close();
  if(gearDialog.isOpen())gearDialog.close();
  if(rollDialog.isOpen())rollDialog.close();
  const restored=corrections||(photo?[photo]:[]);
  for(const id of entry.before.keys())photos.delete(id);
  restored.forEach(mergePhoto);
  if(!undo) {
    entry.failed=true;
    const index=history.indexOf(entry);
    if(index>=0)history.splice(index,1);
  } else if(!entry.failed&&validEntry(entry)&&
            ![...pendingEdits.values()].some(({entry:e})=>
              [...entry.before.values()].some(p=>e.before.get(p.id)?.version===p.version))) {
    history.push(entry);
    history.sort((a,b)=>a.editId-b.editId);
  }
  pruneHistory();
  $('toast').hidden=true;
  draw(false,false);
  dialog('操作未完成','<p class="path">'+esc(error)+'</p><p>'+
    (partial?'部分照片已写入，失败项未修改。':entry.before.size>1?'这批更改均未保存。':'')+'请检查目录并刷新图库。</p>');
}
function rate(value) {
  const p=current(), items=selection.items(rows,p), many=selection.many;
  if(!p)return;
  if(locked())return message('正在核对回收站，请稍后');
  if(!items.every(canEdit)){
    if(many)message('选区中有离线照片，请先取消选中或重新连接');
    return;
  }
  if(items.every(q=>q.stars===value)){if(!many&&auto)step(1);return}
  lockOrder();
  const next=rows[rows.findIndex(q=>q.id===selected)+1];
  const writeFile=PhotoTags.readMetaSyncPref()&&items.some(q=>!q.mediaOnly);
  const rateMsg=many
    ?(items.length+' 张照片'+(value?'已评 '+value+' 星':'已清空评分'))
    :(p.file+(value?' 已评 '+value+' 星':' 已清空评分'));
  $('toast').hidden=true;
  const editId=submitEdit(items,'stars',new Map(items.map(q=>[q.id,value])),null,{writeFile});
  if(!many&&auto&&next)selected=next.id;
  if(big)showHint=false;
  draw();
  if(many||touch||auto||p.id!==selected){
    const cmd=pendingEdits.get(editId);
    if(cmd)cmd.toastText=rateMsg;
    message(rateMsg,true);
  }
}
function restoreSelection(h,items) {
  album=h.album;filter=h.filter;tagFilter=h.tag??null;mapGroup=h.mapGroup;cameraFilter=h.camera??null;lensFilter=h.lens??null;filmFilter=h.film??null;big=h.big;
  selected=items.some(p=>p.id===h.selected)?h.selected:items[0].id;
  selection.clear();selection.replace(items);
  const root=folder();
  if(systemAlbum()){
    if(items.some(p=>!p.system))album='all';
  }else if(!albums[album]&&!inRoll()&&(!root||items.some(p=>!belongs(p,root))))album='all';
}
function undo() {
  if(locked())return message('正在核对回收站，请稍后');
  const h=history.at(-1);
  if(!h)return message('没有可撤销的操作');
  if(h.token&&scanning)return message('请先停止扫描或等待扫描完成');
  history.pop();
  if(h.token){
    binContext={...h,items:h.items.filter(t=>matchesBatch(t,h.batch))};
    lock('正在恢复照片…');
    send('undoBatch',{token:h.token});
    return;
  }
  const items=[...h.before.keys()].map(id=>photos.get(id));
  if(!validEntry(h)||!items.every(canEdit))return message('照片已变化或离线，无法撤销');
  submitEdit(items,h.field||'stars',null,h);
  restoreSelection(h,items);
  draw();
  if(tagDialog.isOpen())tagDialog.refresh();
  if(gearDialog.isOpen())gearDialog.refresh();
  if(rollDialog.isOpen())rollDialog.refresh();
  message(h.writeFile?'正在撤销并恢复文件…':'已撤销 · '+(items.length>1?items.length+' 张照片':items[0].file));
}
function sidebar(open) {
  $('layout').classList.toggle('open',narrow()&&open);
  if(!narrow())$('layout').classList.toggle('collapsed',!open);
  // Touch users may have scrolled well past the selected photo before opening the drawer.
  render(!touch);
}
function addFolder() {
  if(busy())return message('请等待当前任务完成');
  if(narrow())sidebar(false);
  send('choose');
}
function importFolder(path) {
  dialog('导入目录','<p>只建立索引，照片保留在原位置。</p><div class="importFolder">'+icon('folder')+
    '<div><b>'+esc(folderName(path))+'</b><small>'+esc(path)+'</small></div></div>'+
    '<label class="checkRow"><input type="checkbox" id="recursive" checked><span>包含子目录<small>支持 JPG、JPEG、PNG 和相机 RAW（含富士 RAF）。同名 RAW 与 JPEG 独立管理。</small></span></label>'+
    (touch?'<p class="note">仅访问授权目录。评分保存在本机，回收和恢复需要目录支持移动文件。</p>':
      mac?'<p class="note">本机与网络磁盘原地索引，程序不保存任何账号或密码。评分保存在本机，随时可以停止扫描。</p>':
      '<p class="note">本机与 NAS 目录都使用 Windows 已保存的凭据，程序不保存账号密码。评分保存在本机，随时可以停止扫描。</p>'),
    '导入目录',()=>send('import',{recursive:$('recursive').checked}));
}
function manage(root){
  if(busy())return message(scanning?'请先停止扫描或等待扫描完成':'请等待当前任务完成');
  dialog('从图库移除目录？','<p class="path">'+esc(root.path)+'</p><p class="note">只解除目录关联，保留本机评分、回收站记录和磁盘原图。其他目录中的照片仍可查看。</p>',
    '移除目录',()=>send('detach',{path:root.path}));
}
function recycle(){
  if(inBin()||!current()||locked()||$('modal').open)return;
  if(scanning)return message('请先停止扫描或等待扫描完成');
  const target=selection.items(rows,current());
  if(touch&&target.some(p=>p.mediaOnly)){
    dialog('授权照片所在目录','<p>系统相册只允许读取。要把照片移入软件回收站，请先导入原文件夹，再选择要回收的照片。</p><p class="note">本次不会移动任何文件。</p>',
      '导入目录',addFolder);
    return;
  }
  if(target.every(p=>p.offline))return message('照片离线，请重新连接后刷新图库');
  const items=target.map(key);
  const move=()=>{
    binContext={album,filter,tag:tagFilter,mapGroup:album==='map'?mapGroup:null,camera:cameraFilter,lens:lensFilter,big,selected,items};
    lock('正在移入回收站…');
    send('recycle',{items});
  };
  if(items.length===1)return move();
  const dirs=new Set(target.map(p=>p.directory.toUpperCase())).size;
  const total=target.reduce((sum,p)=>sum+p.bytes,0);
  dialog('将选中的照片移入回收站？','<div class="stats"><div><b>'+target.length+'</b><span>张照片</span></div><div><b>'+mb(total).split(' ')[0]+
    '</b><span>MB 合计</span></div><div><b>'+dirs+'</b><span>个文件夹</span></div></div>'+
    '<p>请核对原图路径。确认后这些文件会移到各自导入根目录下的 <span class="mono">.photodesk-trash</span>，原文件夹不再保留它们。</p><div class="reviewList">'+
    target.map(p=>'<div class="reviewItem">'+image(p,'loading="lazy"')+'<div><b>'+esc(p.file)+'</b><small>'+esc(p.path)+'</small></div><span class="size">'+(p.offline?'离线，跳过':mb(p.bytes))+'</span></div>').join('')+
    '</div><p class="note">'+icon('info')+'移入后可以恢复。离线或已变化的文件会跳过并说明原因。</p>',
    '移入回收站 ('+target.length+')',move,true);
  wireImages($('modal'));
}
function restore(){
  const p=current();
  if(!p||!p.trashed||busy()||!usable(p))return;
  restoreName=p.file;
  lock('正在恢复照片…');
  send('restore',{item:key(p)});
}
function purgeDialog(){
  const p=current();
  if(!p||!p.trashed||busy()||!usable(p))return;
  dialog('彻底删除这张照片？','<div class="stats"><div><b>1</b><span>张照片</span></div><div><b>'+mb(p.bytes).split(' ')[0]+'</b><span>MB 合计</span></div></div>'+
    '<p class="warn">'+icon('info')+trashWarn+'</p>'+
    '<p>将删除回收站中的这个文件，合计 1 张。</p><div class="reviewList">'+
    '<div class="reviewItem">'+image(p,'loading="lazy"')+'<div><b>'+esc(p.file)+'</b><small>'+esc(p.trashPath||p.path)+'</small></div><span class="size">'+mb(p.bytes)+'</span></div></div>',
    '彻底删除',()=>{lock('正在彻底删除…');send('purge',{item:key(p)});},true);
  wireImages($('modal'));
}
function emptyDialog(){
  if(!inBin()||!rows.length||busy())return;
  const target=rows.map(key);
  const keep=rows.filter(p=>!usable(p)).map(p=>p.id);
  const total=rows.reduce((sum,p)=>sum+p.bytes,0);
  const batches=new Set(rows.map(p=>p.trashBatch)).size;
  dialog('清空回收站？','<div class="stats"><div><b>'+rows.length+'</b><span>张照片</span></div><div><b>'+mb(total).split(' ')[0]+
    '</b><span>MB 合计</span></div><div><b>'+batches+'</b><span>个批次</span></div></div>'+
    '<p class="warn">'+icon('info')+trashWarn+'</p>'+
    '<p>将核对并删除其中 '+(target.length-keep.length)+' 个文件。文件缺失、已变化或无法核实的条目会保留并说明原因。</p><div class="reviewList">'+
    rows.map(p=>'<div class="reviewItem">'+image(p,'loading="lazy"')+'<div><b>'+esc(p.file)+'</b><small>'+esc(p.trashPath||p.path)+'</small></div><span class="size">'+
      (usable(p)?mb(p.bytes):statusText(p))+'</span></div>').join('')+'</div>',
    '清空回收站',()=>{lock('正在彻底删除…');send('emptyBin',{items:target,keep});},true);
  wireImages($('modal'));
}
function forgetDialog(){
  const p=current();
  if(!p||!p.trashed||busy()||p.binStatus!=='missing')return;
  dialog('移除这条记录？','<p class="path">'+esc(p.trashPath||p.path)+'</p><p class="note">'+icon('info')+
    '回收目录中已经找不到这个文件。这里只移除图库记录，不会删除任何磁盘文件。</p>',
    '移除记录',()=>{lock('正在移除记录…');send('forgetMissing',{item:key(p)});});
}
function reorder(){
  pinned=false;pending=0;
  if(!scanning&&!issues.length)$('scan').hidden=true;
  draw();
}
chrome.webview.addEventListener('message',({data:{type,data}})=>{
  switch(type) {
    case 'library':
      if(touch){
        albumAccess=data.albumAccess;locationAccess=data.locationAccess;
        if(initialLibrary&&albumAccess&&!data.folders.length)album='system';
        initialLibrary=false;
      }
      photos.clear();
      setFolders(data.folders);data.photos.forEach(mergePhoto);
      pruneHistory();
      if(refreshing){
        refreshing=false;$('toast').hidden=true;
        // A reconnect can leave the version unchanged. Retry once on explicit refresh.
        document.querySelectorAll('#tiles img:not([src]),#strip img:not([src])')
          .forEach(img=>img.closest('[data-id]').remove());
        if(!$('largeError').hidden)focusedKey='';
      }
      draw();break;
    case 'chosen': importFolder(data);break;
    case 'editResult': editResult(data);break;
    case 'scanning':
      scanning=true;importing=data.imported;refreshing=!!data.checking;setFolders(data.folders);issues=[];
      $('scan').hidden=$('stop').hidden=false;$('details').hidden=$('hideScan').hidden=true;
      $('progress').textContent='扫描中 · '+data.path;
      if(data.imported){
        if(touch)touchControls.enterWorkspace();
        else homeControls?.enterWorkspace();
        go(data.path);$('folders').open=true;
        document.activeElement?.blur();
      }else draw(false,false);
      break;
    case 'batch':
      data.photos.forEach(mergePhoto);
      if(data.count!=null)$('progress').textContent='扫描中 · 已找到 '+data.count+' 张 · 跳过 '+(data.skipped+data.unsupported)+' 项';
      if(data.photos.length){pruneHistory();draw(false,false)}
      break;
    case 'done':
      scanning=false;importing=false;refreshing=false;issues=data.issues;
      $('stop').hidden=true;$('hideScan').hidden=false;$('details').hidden=!issues.length;
      $('progress').textContent=(data.cancelled?'已停止扫描':'扫描完成')+' · 收录 '+galleryPhotos().length+' 张 · 不支持 '+data.unsupported+' 项 · 异常 '+data.skipped+' 项';
      draw(false,false);
      if(!issues.length&&!pending)setTimeout(()=>{if(!scanning&&!issues.length&&!pending)$('scan').hidden=true},3500);
      if(inBin())refresh(true);
      break;
    case 'binResult': {
      unlock();$('toast').hidden=true;
      const {action,count=0,issues:list=[],warnings=[],token=null,batch}=data;
      const context=binContext;
      binContext=null;
      // The native library snapshot arrives first. Only successful moves are
      // part of this undo; skipped or subsequently replaced files stay put.
      if(action==='recycle'&&token&&context){
        const items=context.items.filter(t=>matchesBatch(t,batch));
        if(items.length)history.push({...context,items,token,batch,editId:++editSequence});
      }else if(action==='undoBatch'&&count&&context){
        const restored=context.items.filter(t=>photos.get(t.id)?.version===t.version).map(t=>photos.get(t.id)).filter(p=>!p.trashed);
        if(restored.length)restoreSelection(context,restored);
      }
      draw();
      const label={recycle:'已移入回收站',restore:'已恢复',purge:'已彻底删除',emptyBin:'已彻底删除',undoBatch:'已撤销',forgetMissing:'已移除记录'}[action]||'已完成';
      const summary=label+' '+count+' 张';
      const undoable=action==='recycle'&&!!token;
      if(list.length||warnings.length){
        const title=summary+(list.length?'，跳过 '+list.length+' 项':'')+(warnings.length?'，警告 '+warnings.length+' 项':'');
        dialog(title,issueBody([...list,...warnings]),null,null,false,()=>{if(undoable)message(summary,true,9000)});
      }
      else if(action==='restore')message('已恢复 · '+restoreName);
      else if(action==='forgetMissing')message('已移除记录');
      else if(undoable)message(summary,true,9000);
      else message(summary);
      break;
    }
    case 'error':
      // The library snapshot preceding an error was rendered with disabled controls.
      binContext=null;unlock();$('toast').hidden=true;draw();
      dialog('操作未完成','<p class="path">'+esc(data)+'</p><p>请检查目录并刷新图库。</p>');
      break;
    case 'message': message(data);break;
  }
});
const photoMap=PhotoMap.create({
  source:src,send,
  browse(items,focus){
    mapGroup=new Set(items.map(p=>p.id));
    go('map');
    if(focus){choose(focus.id);view(true)}
  }
});
window.photoDeskMapBack=()=>photoMap.back();
function openMap(focus,resume=false){
  gearBar.close();
  photoMap.show(galleryPhotos().sort(byDate),focus,resume);
}
$('returnMap').onclick=()=>openMap(null,true);
const gearBar=PhotoGear.mountBar($('gearBar'),{
  onSelect(kind,key){
    if($('modal').open||recycling)return;
    selection.clear();
    if(kind==='camera')cameraFilter=key;
    else if(kind==='lens')lensFilter=key;
    else filmFilter=key;
    selected=undefined;pinned=false;pending=0;
    $('toast').hidden=true;
    draw(true);
  },
  onClear(){
    if($('modal').open||recycling)return;
    selection.clear();
    cameraFilter=null;lensFilter=null;filmFilter=null;
    selected=undefined;pinned=false;pending=0;
    $('toast').hidden=true;
    draw(true);
  }
});
window.photoDeskGearBack=()=>gearBar.close();
$('nav').onclick=e=>{
  const b=e.target.closest('button');
  if(!b||$('modal').open||recycling)return;
  const dest=b.dataset.view;
  if(!dest)return;
  if(dest==='map'){openMap();return}
  const root=dest.startsWith('d')?folders[Number(dest.slice(1))]:null;
  if(touch&&dest==='system'){go('system');return}
  if(root&&e.target.closest('.manage'))manage(root);else go(root?.path||dest);
};
$('folderList').oncontextmenu=e=>{e.preventDefault();if($('modal').open||recycling)return;const btn=e.target.closest('button');if(btn)manage(folders[+btn.dataset.view.slice(1)])};
$('import').onclick=addFolder;
$('demo').onclick=()=>refresh();
$('menu').onclick=()=>sidebar(true);
$('fold').onclick=$('veil').onclick=()=>sidebar(false);
$('showGrid').onclick=()=>view(false);
$('showFocus').onclick=()=>view(true);
$('large').onclick=()=>view(false);
$('prev').onclick=()=>step(-1);
$('nextBtn').onclick=()=>step(1);
$('infoButton').onclick=()=>{infoVisible=!infoVisible;update()};
$('infoPanel').onclick=e=>{
  if(e.target.closest('#closeInfo')){$('infoButton').click();return}
  if(e.target.closest('#showLocation')){openMap(current());return}
  if(e.target.closest('#tagAdd')){const p=current();if(p)openTagDialog([p.id]);return}
  if(e.target.closest('#gearEdit')){const p=current();if(p)openGearDialog([p.id]);return}
  if(e.target.closest('#gearSyncOriginal')){
    const p=current();
    if(p&&!p.offline&&!inBin()){
      const m=PhotoGear.findOriginalMatch(p,galleryPhotos(),q=>q.id);
      if(m)applySyncFromOriginal([m],{writeFile:PhotoGear.readSyncPref()&&!p.mediaOnly});
    }
    return;
  }
  const tagName=e.target.closest('.tagName[data-tag]');
  if(tagName&&!tagName.disabled){const k=PhotoTags.key(tagName.dataset.tag);setTagFilter(tagFilter===k?null:k,true);return}
  const tagRemove=e.target.closest('.tagRemove[data-tag]');
  if(tagRemove&&!tagRemove.disabled){
    const p=current();
    if(p){
      const name=tagRemove.dataset.tag;
      applyTagChanges([{id:p.id,tags:PhotoTags.withoutTag(p.tags,name)}],'已移除标签「'+name+'」');
    }
    return;
  }
  const editCard=e.target.closest('.gearCard[data-gear-edit]');
  if(editCard&&!editCard.disabled){const p=current();if(p)openGearDialog([p.id],editCard.dataset.gearEdit);return}
  const rollCard=e.target.closest('.gearCard[data-roll]');
  if(rollCard&&!rollCard.disabled){
    if(rollCard.dataset.roll==='open'&&rollCard.dataset.key){
      if(narrow()||touch)infoVisible=false;
      go('roll:'+rollCard.dataset.key);
    }else{
      const p=current();if(p)openRollDialog([p.id]);
    }
    return;
  }
  const card=e.target.closest('.gearCard[data-gear]');
  if(card&&!card.disabled)toggleGear(card.dataset.gear,card.dataset.key,true);
};
function filterByRating(value){
  if(album==='none'||album==='good')album='all';
  selection.clear();filter=value;selected=undefined;reorder();
}
function setTagFilter(value,hideInfo=false){
  selection.clear();tagFilter=value||null;selected=undefined;pinned=false;pending=0;
  if(hideInfo&&(narrow()||touch))infoVisible=false;
  $('toast').hidden=true;
  reorder();
}
function sameTags(a,b){
  return (a||[]).length===(b||[]).length&&(a||[]).every((t,i)=>t===b[i]);
}
function applyTagChanges(changes,text,opts={}){
  const all=[];
  for(const c of changes){
    const p=photos.get(c.id);
    if(p&&!p.trashed)all.push({p,c});
  }
  if(!all.length)return true;
  if(locked()){message('正在核对回收站，请稍后');return false}
  if(!all.every(({p})=>canEdit(p))){
    message(all.length>1?'选区中有离线照片，请先取消选中或重新连接':'文件离线，请刷新图库');
    return false;
  }
  const changed=all.filter(({p,c})=>!sameTags(p.tags,c.tags));
  if(!changed.length)return true;
  const items=changed.map(({p})=>p),values=new Map(changed.map(({p,c})=>[p.id,(c.tags||[]).slice()]));
  const wantWrite=('writeFile' in opts)?!!opts.writeFile:PhotoTags.readMetaSyncPref();
  const writeFile=wantWrite&&items.some(q=>!q.mediaOnly);
  lockOrder();
  $('toast').hidden=true;
  submitEdit(items,'tags',values,null,{writeFile,toastText:text});
  if(big)showHint=false;
  draw();
  message(writeFile?text+' · 正在写入文件…':text,!writeFile);
  return true;
}
function openTagDialog(ids){
  if(inBin())return;
  const list=(ids||selection.items(rows,current()).map(p=>p.id)).map(id=>photos.get(id)).filter(p=>p&&!p.trashed);
  if(!list.length)return;
  if(locked())return message('正在核对回收站，请稍后');
  if(!list.some(p=>!p.offline))return message('所选 '+list.length+' 张照片全部离线，请重新连接目录后刷新。');
  tagDialog.open(list.map(p=>p.id));
}
function applyGearChanges(changes,text,opts={}){
  const all=[];
  for(const c of changes){
    const p=photos.get(c.id);
    if(p&&!p.trashed)all.push({p,c});
  }
  if(!all.length)return true;
  if(locked()){message('正在核对回收站，请稍后');return false}
  if(!all.every(({p})=>canEdit(p))){
    message(all.length>1?'选区中有离线照片，请先取消选中或重新连接':'文件离线，请刷新图库');
    return false;
  }
  const writeFile=!!opts.writeFile;
  const changed=all.filter(({p,c})=>{
    if(writeFile&&!p.mediaOnly){
      const camDiff='camera' in c && (
        (c.camera===null && p.cameraOverride!=null) ||
        (c.camera!==null && ((p.exifCamera??'')!==c.camera || p.cameraOverride!=null))
      );
      const lenDiff='lens' in c && (
        (c.lens===null && p.lensOverride!=null) ||
        (c.lens!==null && ((p.exifLens??'')!==c.lens || p.lensOverride!=null))
      );
      const flmDiff='film' in c && (
        (c.film===null && p.filmOverride!=null) ||
        (c.film!==null && ((p.exifFilm??'')!==c.film || p.filmOverride!=null))
      );
      const rollDiff='roll' in c && (
        (c.roll===null && p.rollOverride!=null) ||
        (c.roll!==null && ((p.exifRoll??'')!==c.roll || p.rollOverride!=null))
      );
      return camDiff||lenDiff||flmDiff||rollDiff;
    }
    const camDiff='camera' in c && (p.cameraOverride??null)!==c.camera;
    const lenDiff='lens' in c && (p.lensOverride??null)!==c.lens;
    const flmDiff='film' in c && (p.filmOverride??null)!==c.film;
    const rollDiff='roll' in c && (p.rollOverride??null)!==c.roll;
    return camDiff||lenDiff||flmDiff||rollDiff;
  });
  if(!changed.length)return true;
  const items=changed.map(({p})=>p);
  const values=new Map(changed.map(({p,c})=>{
    const g={};
    if('camera' in c)g.camera=c.camera;
    if('lens' in c)g.lens=c.lens;
    if('film' in c)g.film=c.film;
    if('roll' in c)g.roll=c.roll;
    return [p.id,g];
  }));
  lockOrder();
  $('toast').hidden=true;
  submitEdit(items,'gear',values,null,{writeFile,toastText:text});
  if(opts.renamedFrom&&opts.renamedTo&&album==='roll:'+opts.renamedFrom)album='roll:'+opts.renamedTo;
  if(opts.dissolvedKey&&album==='roll:'+opts.dissolvedKey){album='all';selection.clear()}
  if(big)showHint=false;
  draw();
  message(writeFile?text+' · 正在写入文件…':text,!writeFile);
  return true;
}
function openRollDialog(ids,opts={}){
  if(inBin())return;
  const list=(ids||selection.items(rows,current()).map(p=>p.id)).map(id=>photos.get(id)).filter(p=>p&&!p.trashed);
  if(!list.length)return;
  if(locked())return message('正在核对回收站，请稍后');
  if(!list.some(p=>!p.offline))return message('所选 '+list.length+' 张照片全部离线，请重新连接目录后刷新。');
  rollDialog.open(list.map(p=>p.id),opts);
}
function applySyncFromOriginal(matches,opts={}){
  if(!matches||!matches.length)return false;
  if(locked()){message('正在核对回收站，请稍后');return false}
  const list=matches.map(m=>({p:photos.get(m.target.id),m})).filter(({p})=>p&&!p.trashed);
  if(!list.length)return false;
  if(!list.every(({p})=>canEdit(p))){
    message(list.length>1?'选区中有离线照片，请先取消选中或重新连接':'文件离线，请刷新图库');
    return false;
  }
  const items=list.map(({p})=>p);
  const values=new Map(list.map(({p,m})=>[p.id,{...m.fields}]));
  const writeFile=!!opts.writeFile&&items.some(q=>!q.mediaOnly);
  const text=items.length===1
    ?'已从 '+list[0].m.source.file+' 同步'+list[0].m.labels.join('、')
    :'已从同名原片同步 '+items.length+' 张照片';
  lockOrder();
  $('toast').hidden=true;
  submitEdit(items,'meta',values,null,{writeFile,toastText:text});
  if(big)showHint=false;
  draw();
  message(writeFile?text+' · 正在写入文件…':text,!writeFile);
  return true;
}
function openGearDialog(ids,initialTab='camera'){
  if(inBin())return;
  const list=(ids||selection.items(rows,current()).map(p=>p.id)).map(id=>photos.get(id)).filter(p=>p&&!p.trashed);
  if(!list.length)return;
  if(locked())return message('正在核对回收站，请稍后');
  if(!list.some(p=>!p.offline))return message('所选 '+list.length+' 张照片全部离线，请重新连接目录后刷新。');
  gearDialog.open(list.map(p=>p.id),initialTab);
}
// A styled select returns focus from the option after change. Release it for photo shortcuts.
$('tools').onchange=({target})=>{
  if(!target.matches('select'))return;
  if(target.contains(document.activeElement)&&document.activeElement!==target)
    target.addEventListener('focus',()=>target.blur(),{once:true});
  else target.blur();
};
$('ratingFilter').onchange=e=>filterByRating(e.target.value);
$('tagFilter').onchange=e=>setTagFilter(e.target.value);
$('cancelSelection').onclick=cancelSelection;
$('gridView').onclick=e=>{if(selection.many&&!e.target.closest('[data-id]'))cancelSelection()};
$('sortBy').onchange=e=>{sort=e.target.value;reorder()};
$('size').oninput=()=>render(true);
$('size').onchange=e=>e.target.blur();
$('tiles').onclick=$('strip').onclick=e=>{
  const b=e.target.closest('[data-id]');if(!b)return;
  choose(b.dataset.id,e);if(e.detail===2&&!e.target.closest('.check')&&!big&&!e.ctrlKey&&!e.shiftKey&&!(mac&&e.metaKey))view(true);
};
$('strip').onwheel=e=>{if(e.deltaY&&!e.shiftKey){e.preventDefault();$('strip').scrollLeft+=e.deltaY}};
$('gridView').onscroll=$('strip').onscroll=e=>{if(!e.target.hidden){lockOrder();render()}};
$('rating').onclick=e=>{
  const b=e.target.closest('[data-rate]');if(!b||b.disabled||!current())return;
  const n=+b.dataset.rate;rate(selection.items(rows,current()).every(p=>p.stars===n)?0:n);
};
$('advance').onclick=()=>{auto=!auto;update();message(auto?'评分后自动前进':'评分后停留在当前照片')};
$('mark').onclick=()=>{if(inBin())restore();else recycle()};
$('purge').onclick=purgeDialog;
$('forget').onclick=forgetDialog;
$('review').onclick=emptyDialog;
$('empty').onclick=e=>{
  if(e.target.closest('#startImport'))addFolder();
  else if(e.target.closest('#clearFilter'))filterByRating('-1');
  else if(e.target.closest('#clearGear')){cameraFilter=null;lensFilter=null;filmFilter=null;draw(true)}
  else if(e.target.closest('#clearTags')){tagFilter=null;draw(true)}
  else if(e.target.closest('#back'))go('all');
};
$('tagCurrent').onclick=()=>openTagDialog();
$('gearCurrent').onclick=()=>openGearDialog();
if($('rollCurrent'))$('rollCurrent').onclick=()=>openRollDialog();
if($('rollEditBtn'))$('rollEditBtn').onclick=()=>{
  const r=activeRoll();
  if(r)openRollDialog(r.photos.map(p=>p.id),{mode:'edit',rollKey:r.key});
};
if($('rollSheetBtn'))$('rollSheetBtn').onclick=()=>{
  const r=activeRoll();
  if(!r)return;
  if(locked())return message('正在核对回收站，请稍后');
  if(!contactSheet.open(r.photos,r))message('本卷暂无可用在线照片，请检查目录后刷新');
};
const tagDialog=PhotoTags.mountDialog($('tagDialog'),{
  resolve:ids=>ids.map(id=>photos.get(id)).filter(Boolean),
  library:()=>galleryPhotos(),
  apply:applyTagChanges,
  onClose:()=>{
    const toast=$('toast'),home=$('homePage');
    if(toast.parentNode===$('tagDialog'))(home&&!home.hidden?home:big?document.querySelector('.lightbox'):$('work')).append(toast);
  }
});
const gearDialog=PhotoGear.mountEditDialog($('gearDialog'),{
  resolve:ids=>ids.map(id=>photos.get(id)).filter(Boolean),
  library:()=>galleryPhotos(),
  apply:applyGearChanges,
  syncFromOriginal:applySyncFromOriginal,
  onClose:()=>{
    const toast=$('toast'),home=$('homePage');
    if(toast.parentNode===$('gearDialog'))(home&&!home.hidden?home:big?document.querySelector('.lightbox'):$('work')).append(toast);
  }
});
const rollDialog=PhotoRolls.mountRollDialog($('rollDialog'),{
  resolve:ids=>ids.map(id=>photos.get(id)).filter(Boolean),
  library:()=>galleryPhotos(),
  apply:applyGearChanges,
  onClose:()=>{
    const toast=$('toast'),home=$('homePage');
    if(toast.parentNode===$('rollDialog'))(home&&!home.hidden?home:big?document.querySelector('.lightbox'):$('work')).append(toast);
  }
});
$('toast').onclick=e=>{if(e.target.id==='undo')undo()};
$('stop').onclick=()=>send('stop');
$('resort').onclick=reorder;
$('details').onclick=()=>problems('已跳过的项目（每个目录最多显示 100 项）',issues);
$('hideScan').onclick=()=>{$('scan').hidden=true};
document.addEventListener('click',e=>{
  const btn=e.target.closest('button');
  if(btn&&e.detail&&!btn.closest('dialog'))btn.blur();
},true);
const syncFrameShortcut=setupFrames({library:()=>galleryPhotos().sort(byDate),source:src,send,getCurrent:current});
const contactSheet=PhotoRolls.mountContactSheet($('sheetPage'),{source:src,frames:syncFrameShortcut,isNative:true});
const syncEditorShortcut=setupEditors({getItems:()=>selection.items(rows,current()),inBin,locked,source:src,send,message,icon,touch});
window.addEventListener('keydown',e=>{
  if(!$('framePage').hidden||($('sheetPage')&&!$('sheetPage').hidden))return;
  if($('tagDialog').open||$('gearDialog').open||$('rollDialog')?.open)return;
  if($('modal').open){
    if(e.key==='Escape'){e.preventDefault();$('modal').close()}
    else if(modKey(e)&&e.key.toLowerCase()==='a'&&!e.shiftKey&&!e.target.closest('input,textarea,[contenteditable]'))e.preventDefault();
    return;
  }
  if($('editorDialog')?.open){
    if(e.key==='Escape'){e.preventDefault();window.photoDeskEditorBack?.()}
    else if(modKey(e)&&e.key.toLowerCase()==='a'&&!e.shiftKey&&!e.target.closest('input,textarea,[contenteditable]'))e.preventDefault();
    return;
  }
  const refreshKey=e=>e.key==='F5'||(mac&&e.metaKey&&!e.shiftKey&&e.key.toLowerCase()==='r');
  if(!touch&&homeControls?.isOpen()){
    if(modKey(e)&&e.key.toLowerCase()==='i'){e.preventDefault();if(!e.repeat)addFolder()}
    else if(modKey(e)&&e.key.toLowerCase()==='a'&&!e.shiftKey&&!e.target.closest('input,textarea,[contenteditable]'))e.preventDefault();
    else if(refreshKey(e)){e.preventDefault();if(!e.repeat)refresh()}
    return;
  }
  if(recycling||e.target.closest(touch?'option,select':':is(option,select:open)'))return;
  if(e.key==='Escape'){
    if(gearBar.close())return;
    if($('layout').classList.contains('open'))sidebar(false);
    else if(selection.many)cancelSelection();
    else if(infoVisible)$('infoButton').click();else if(big)view(false);
    else if(album==='map')openMap(null,true);
    return;
  }
  if(modKey(e)&&e.key.toLowerCase()==='i'){e.preventDefault();if(!e.repeat)addFolder();return}
  if(refreshKey(e)){e.preventDefault();if(!e.repeat)refresh();return}
  if(e.altKey||(!mac&&e.metaKey)||e.target.closest('select,input,summary')||narrow()&&$('layout').classList.contains('open'))return;
  if(modKey(e)&&e.key.toLowerCase()==='a'&&!e.shiftKey){
    if(e.target.closest('#infoPanel')&&!window.getSelection().isCollapsed)return;
    e.preventDefault();
    if(!inBin()&&rows.length){lockOrder();selection.all(rows,selected);update(false)}
    return;
  }
  if(modKey(e)){if(e.key.toLowerCase()==='z'&&!e.shiftKey){e.preventDefault();undo()}return}
  if(!current()||e.target.closest('button'))return;
  if(e.key==='ArrowRight'||e.key==='ArrowLeft'){e.preventDefault();step(e.key==='ArrowRight'?1:-1,e);return}
  if(e.repeat)return;
  if(e.key===' '){e.preventDefault();view(!big)}
  else if(e.key.toLowerCase()==='i')$('infoButton').click();
  else if(!inBin()&&e.key.toLowerCase()==='e')$('editorCurrent')?.click();
  else if(!inBin()&&e.key.toLowerCase()==='t'){e.preventDefault();openTagDialog()}
  else if(!inBin()&&e.key.toLowerCase()==='g'){e.preventDefault();openGearDialog()}
  else if(!inBin()&&e.key.toLowerCase()==='r'){e.preventDefault();openRollDialog()}
  else if(!inBin()&&(e.key==='Delete'||(mac&&e.key==='Backspace'))&&!e.shiftKey){e.preventDefault();recycle()}
  else if(!inBin()&&/^[0-5]$/.test(e.key))rate(+e.key);
});
new ResizeObserver(()=>render()).observe($('work'));
window.addEventListener('resize',()=>{if(!narrow())$('layout').classList.remove('open');render()});
const touchControls=touch && setupTouch({
  send,icon,choose,view,step,cancelSelection,locked,go,src,
  selectAll(){if(!inBin()&&rows.length){lockOrder();selection.all(rows,selected);update(false)}}
});
const homeControls=!touch && typeof setupHome==='function' && setupHome({
  locked,busy,go,src,inBin,addFolder,
  afterEnter(){render(false)}
});
refreshing=true;header();
send('ready');


})();
