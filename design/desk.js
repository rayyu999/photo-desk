// 设计稿只操作这一页的样片状态，不访问用户文件系统。
(() => {
'use strict';
const $ = id => document.getElementById(id);
const icon = (n, cls) => '<svg class="ico'+(cls?' '+cls:'')+'" aria-hidden="true"><use href="#'+n+'"/></svg>';
const pad = n => String(n).padStart(2,'0');
const folders = ['山野纪行','海岸线','公路旅行','春日漫游'];
const names = {all:'全部照片',none:'未评分',good:'四星及以上',gear:'设备与镜头',map:'照片地图',bin:'回收站'};
const icons = ['library','unrated','star','gearTab','mapIcon','bin'];
let list, current, mode, album, filter, sorted, auto, history, extra, rows, timer, hinted;
let cameraFilter=null, lensFilter=null, filmFilter=null, tagFilter=null, mapGroup=null, locationAccess;
let gearTotals={cameras:new Map(),lenses:new Map(),films:new Map()};
let rollSummary=[], rollByKey=new Map();
const demoGear=[
  ['FUJIFILM X100VI','Fujinon 23mm F2',null],
  ['Konica Hexar AF','Konica 35mm F2','Kodak Portra 400'],
  ['Rolleiflex 3.5E2','Planar 75mm F3.5','Kodak Portra 400 (120)'],
  ['Leica M6','Summicron-M 35mm F2 ASPH.','Ilford HP5 Plus 400'],
  ['Nikon FM2','NIKKOR 50mm F1.4','Fujifilm Superia 400'],
  ['Apple iPhone 16 Pro','iPhone 16 Pro back triple camera 6.765mm f/1.78',null],
  ['Hasselblad 500C/M','Planar 80mm F2.8','Fujifilm Pro 400H (120)'],
  ['Canon EOS R5','RF 15-35mm F2.8L IS USM',null]
];
let shown = {small:null, mark:null, rating:null, info:null, large:null};
const selection = new PhotoSelection(p=>p.i);
const nodes = new Map(); // 照片 ID → 已建好的网格卡片和胶片缩略图
const inBin = () => album==='bin';
const inGear = () => album==='gear';
const inRoll = () => typeof album==='string' && album.startsWith('roll:');
const activeRollKey = () => inRoll()?album.slice(5):'';
const activeRoll = () => inRoll()?(rollByKey.get(activeRollKey())||null):null;
const failed = () => current===undefined;
const slim = () => window.matchMedia('(max-width:820px)').matches;
function initial(){
  selection.clear();
  const stars=[4,5,0,3,0,4,5,0,3,0,4,5,0,3,0,2,4,3,0,5,4,0,3,5,1,0];
  list=stars.map((s,i)=>sample(i,s,i===24||i===25));
  current=list[0]; mode='grid'; album='all'; filter='-1'; sorted='new'; auto=false;
  cameraFilter=null; lensFilter=null; filmFilter=null; tagFilter=null;
  history=[]; extra=false; hinted=false; $('folders').open=true;
  gearBar.close();
  $('ratingFilter').value='-1'; $('sortBy').value='new';
  $('infoPanel').hidden=true; $('size').value=43;thumbnailSize.fill();
  $('toast').hidden=true;
  nodes.clear(); $('tiles').replaceChildren(); $('strip').replaceChildren();
  draw(true);
}
// Illustrative positions for the offline demo only. Never written to the JPEGs.
const demoPlaces=[[31.23,121.47],[30.25,120.15],[25.04,121.56],[22.28,114.17],[23.13,113.26],[24.48,118.09],[26.07,119.3],[32.06,118.8],[28.68,115.86]];
const demoTags=[
  ['旅行'],['旅行','风景'],['街拍'],['人像'],['夜景','旅行'],[],
  ['旅行'],['风景','街拍'],[],['人像'],['夜景','旅行'],['风景'],
  ['旅行','夜景'],['街拍'],['人像'],['旅行'],['风景'],[],['旅行','人像'],['夜景'],['街拍'],['旅行','风景'],[],['人像']
];
function sample(i,stars,trashed){
  const group=i>=26?3:i===24?0:i===25?1:i<16?0:i<20?1:2;
  const id=i>=26?i-30:i;
  let [camera,lens,film]=demoGear[i%demoGear.length];
  let roll=null;
  if(!trashed&&[1,5,9,13,17,21].includes(i)){
    camera='Konica Hexar AF';lens='Konica 35mm F2';film='Kodak Portra 400';roll='2026.10 · 山野 Portra 400';
  }else if(!trashed&&[2,6,10,14].includes(i)){
    camera='Rolleiflex 3.5E2';lens='Planar 75mm F3.5';film='Kodak Portra 400 (120)';roll='2026.09 · 海岸 120';
  }
  const [lat,lon]=demoPlaces[i%demoPlaces.length];
  const tags=trashed?(i===24?['旧照']:['旧照','旅行']):demoTags[i%24];
  const isPort=[5,15,17,20].includes(i);
  const isSq=!trashed&&[2,6,10,14].includes(i);
  const date=['2026.10.16','2026.09.21','2026.08.03','2026.11.08'][group]+'  '+pad(18-Math.floor(((i>=26?i-26:i)%16)/3))+':'+pad(54-(i>=26?i-26:i)%3*17);
  return {i,id,stars,trashed,group,tags,src:'photos/p'+pad(i)+'.jpg',file:'DSC_'+(8426-id*3)+'.JPG',
    info:{camera,lens,film,roll,date,width:isSq?4000:isPort?4000:6000,height:isSq?4000:isPort?6000:4000,location:i%5===4?null:{lat:lat+i*.0004,lon:lon-i*.0007}},
    date,
    mb:6+((i*23+8)%60)/10};
}
const directoryOf=p=>'D:/Photos/'+folders[p.group]+'/'+(p.i>=28?'沿途/':'');
const pathOf=p=>directoryOf(p)+p.file;
function match(p,a){
  if(a==='bin')return p.trashed;
  if(a==='map')return PhotoMap.valid(p);
  if(typeof a==='string'&&a.startsWith('roll:'))return !p.trashed&&PhotoRolls.rollKey(p)===a.slice(5);
  return !p.trashed && (a==='all'||a==='gear'||a==='good'&&p.stars>=4||a==='none'&&!p.stars||a==='d'+p.group);
}
function scopeMatch(p){
  if(!match(p,album))return false;
  if(album==='map'&&!mapGroup?.has(p.id))return false;
  if(inBin())return true;
  return (!inGear()||!cameraFilter||PhotoGear.cameraKey(p)===cameraFilter) &&
    (!inGear()||!lensFilter||PhotoGear.lensKey(p)===lensFilter) &&
    (!inGear()||!filmFilter||PhotoGear.filmKey(p)===filmFilter) &&
    PhotoSelection.matches(p.stars,filter);
}
function results(){
  return list.filter(p=>scopeMatch(p)&&(inBin()||!tagFilter||PhotoTags.has(p.tags,tagFilter)))
    .sort((a,b)=>(sorted==='rate'?b.stars-a.stars:0)||((sorted==='old'||sorted==='name')?b.id-a.id:a.id-b.id));
}
function syncTagFilter(){
  if(inBin()||(tagFilter&&!list.some(p=>!p.trashed&&PhotoTags.has(p.tags,tagFilter))))tagFilter=null;
}
function navItem(k,label,lead=''){
  const n=list.filter(p=>match(p,k)).length;
  return '<button data-view="'+k+'" class="'+(k===album?'active ':'')+(k[0]==='d'?'dir':'')+'" '+(k===album?'aria-current="page"':'')+'>'+lead+'<b>'+label+'</b><span>'+n+'</span></button>';
}
const label = p => p.file+'，'+(p.stars?p.stars+' 星':'未评分');
const tagText = p => (p.tags&&p.tags.length)?'标签：'+p.tags.slice(0,3).join('、')+(p.tags.length>3?' 等 '+p.tags.length+' 个':''):'';
const tagAttr = p => tagText(p)?' title="'+PhotoTags.esc(tagText(p))+'"':'';
// 星级始终占五个位置：实心是已评，空心是未评，窄卡片收成一个星和数字。
const mini = p => '<span class="mini'+(p.stars?'':' none')+'">'+icon('star','on').repeat(p.stars)+icon('star','off').repeat(5-p.stars)+(p.stars?'<i>'+p.stars+'</i>':'')+'</span>';
const dots = p => '<span class="dots" aria-hidden="true">'+[1,2,3,4,5].map(n=>'<i'+(p.stars>=n?' class="on"':'')+'></i>').join('')+'</span>';
const tile = p => '<button class="tile" data-id="'+p.i+'" aria-label="'+label(p)+'"'+tagAttr(p)+'><span class="frame"><img src="'+p.src+'" alt=""><span class="check" title="点击增减选择 · Shift 连选">'+icon('check')+'</span></span><span class="caption"><span>'+p.file+'</span>'+mini(p)+'</span></button>';
const thumb = p => '<button data-id="'+p.i+'" aria-label="'+label(p)+'"'+tagAttr(p)+'><img alt="" src="'+p.src+'">'+dots(p)+'</button>';
const fields = (title,pairs) => '<h4>'+title+'</h4><dl>'+pairs.map(([k,v])=>'<div><dt>'+k+'</dt><dd>'+v+'</dd></div>').join('')+'</dl>';
function tagsHtml(p){
  const tags=p.tags||[];
  const chips=tags.map(t=>{
    const name=PhotoTags.esc(t);
    return '<span class="tagChip"><button class="tagName" data-tag="'+name+'" aria-pressed="'+String(tagFilter===PhotoTags.key(t))+'" title="'+PhotoTags.esc('只看带「'+t+'」的照片')+'"'+(inBin()?' disabled':'')+'>'+name+'</button>'+
      '<button class="tagRemove" data-tag="'+name+'" aria-label="'+PhotoTags.esc('移除标签 '+t)+'" title="'+PhotoTags.esc('移除标签 '+t)+'"'+(inBin()?' disabled':'')+'>'+icon('close')+'</button></span>';
  }).join('');
  const add=inBin()?'':'<button class="tagAdd" id="tagAdd" aria-haspopup="dialog" aria-controls="tagDialog">添加标签</button>';
  return '<h4>标签</h4><div class="tagList" id="tagList">'+chips+add+'</div>'+(tags.length?'':'<p class="tagEmpty" id="tagEmpty">还没有标签</p>');
}
function info(p){
  const cSpec=PhotoGear.cameraSpec(p.info?.camera);
  const lSpec=PhotoGear.lensSpec(p.info?.lens,p.info?.camera);
  const fSpec=PhotoGear.filmSpec(p.info?.film);
  const cTotal=gearTotals.cameras.get(cSpec.key)?.count||0;
  const lTotal=gearTotals.lenses.get(lSpec.key)?.count||0;
  const fTotal=gearTotals.films.get(fSpec.key)?.count||0;
  const cAliasNote=(!cSpec.unknown&&cSpec.rawName&&cSpec.rawName.toUpperCase()!==cSpec.fullName.toUpperCase())?' · '+cSpec.rawName:'';
  const cSub=cSpec.category+cAliasNote+(cTotal?' · 图库 '+cTotal+' 张':'')+(p.cameraOverride!=null?' · 手动':'');
  const lSub=lSpec.category+(lTotal?' · 图库 '+lTotal+' 张':'')+(p.lensOverride!=null?' · 手动':'');
  const fSub=(fSpec.unknown?'点击记录胶片型号':fSpec.category+(fTotal?' · 图库 '+fTotal+' 张':''))+(p.filmOverride!=null?' · 手动':'');
  const filmCard=fSpec.unknown
    ?'<button class="gearCard" data-gear-edit="film"'+(inBin()?' disabled':'')+' title="记录胶片型号">'+PhotoGear.renderFilmSvg(fSpec)+'<span><b>'+PhotoGear.esc(fSpec.shortName)+'</b><small>'+PhotoGear.esc(fSub)+'</small></span></button>'
    :'<button class="gearCard" data-gear="film" data-key="'+PhotoGear.esc(fSpec.key)+'" aria-pressed="'+String(inGear()&&filmFilter===fSpec.key)+'"'+(inBin()?' disabled':'')+'>'+PhotoGear.renderFilmSvg(fSpec)+'<span><b>'+PhotoGear.esc(fSpec.shortName)+'</b><small>'+PhotoGear.esc(fSub)+'</small></span></button>';
  const rName=PhotoRolls.rollName(p), rKey=PhotoRolls.rollKey(p), rObj=rKey?rollByKey.get(rKey):null;
  const rollArt=rObj?.filmSpec&&!rObj.filmSpec.unknown?PhotoGear.renderFilmSvg(rObj.filmSpec):'<span class="gearImg" style="display:grid;place-items:center;color:var(--faint)">'+icon('filmRoll')+'</span>';
  const rSub=rName?('胶片卷'+(rObj?' · 本卷 '+rObj.count+' 张':'')+(p.rollOverride!=null?' · 手动':'')):'点击标记为同一卷胶片';
  const rollCard=rName
    ?'<button class="gearCard" data-roll="open" data-key="'+PhotoGear.esc(rKey)+'" aria-pressed="'+String(inRoll()&&activeRollKey()===rKey)+'"'+(inBin()?' disabled':'')+' title="'+PhotoGear.esc('查看胶片卷「'+rName+'」')+'">'+
      rollArt+'<span><b>'+PhotoGear.esc(rName)+'</b><small>'+PhotoGear.esc(rSub)+'</small></span></button>'
    :'<button class="gearCard" data-roll="assign"'+(inBin()?' disabled':'')+' title="归入胶片卷">'+
      rollArt+'<span><b>未归入胶片卷</b><small>'+PhotoGear.esc(rSub)+'</small></span></button>';
  const origMatch=!inBin()?PhotoGear.findOriginalMatch(p,list.filter(q=>!q.trashed),q=>q.i):null;
  const origHtml=origMatch
    ?'<button class="gearOrigBtn" id="gearSyncOriginal" title="'+PhotoGear.esc('从 '+origMatch.source.file+' 同步 '+origMatch.labels.join('、'))+'">'+
      '<span><b>从同名原片同步</b><small>来自 '+PhotoGear.esc(origMatch.source.file)+' · '+PhotoGear.esc(origMatch.labels.join('、'))+'</small></span>'+icon('next')+'</button>'
    :'';
  const gearHtml='<div class="gearHeading"><h4>相机、镜头与胶片</h4>'+(inBin()?'':'<button class="gearEditBtn" id="gearEdit" aria-haspopup="dialog" aria-controls="gearDialog">'+icon('edit')+'修改</button>')+'</div><div class="gearCards">'+
    '<button class="gearCard" data-gear="camera" data-key="'+PhotoGear.esc(cSpec.key)+'" aria-pressed="'+String(inGear()&&cameraFilter===cSpec.key)+'"'+(cSpec.unknown||inBin()?' disabled':'')+'>'+
      PhotoGear.renderCameraSvg(cSpec)+'<span><b>'+PhotoGear.esc(cSpec.fullName)+'</b><small>'+PhotoGear.esc(cSub)+'</small></span></button>'+
    '<button class="gearCard" data-gear="lens" data-key="'+PhotoGear.esc(lSpec.key)+'" aria-pressed="'+String(inGear()&&lensFilter===lSpec.key)+'"'+(lSpec.unknown||inBin()?' disabled':'')+'>'+
      PhotoGear.renderLensSvg(lSpec)+'<span><b>'+PhotoGear.esc(lSpec.shortName)+'</b><small>'+PhotoGear.esc(lSub)+'</small></span></button>'+
    filmCard+rollCard+'</div>'+origHtml;
  return '<h3>照片信息<button id="closeInfo" aria-label="关闭信息" class="iconbtn">'+icon('close')+'</button></h3>'+
    '<img class="preview" src="'+p.src+'" alt="">'+
    '<div class="infoFile"><b>'+p.file+'</b><span>样片</span></div><p class="path">'+pathOf(p)+'</p>'+
    fields('文件',[['拍摄时间',p.date],['分辨率',([5,15,17,20].includes(p.i)?'4000 × 6000':'6000 × 4000')],['文件大小',p.mb.toFixed(1)+' MB']])+
    tagsHtml(p)+photoMap.info(p)+gearHtml+
    fields('参数',[['焦距',[35,50,70,24][p.i%4]+' mm'],['光圈','ƒ/'+[8,5.6,4,2.8][p.i%4]],['快门','1/'+[320,500,250,125][p.i%4]+' s'],['感光度','ISO '+[100,200,400][p.i%3]]])+
    '<p class="note">样片演示 · 参数为模拟数据</p>';
}
function spread(){
  const box=$('spread'), count=[0,0,0,0,0,0];
  rows.forEach(p=>count[p.stars]++);
  const text='评分分布：'+[5,4,3,2,1].map(s=>s+' 星 '+count[s]+' 张').join('，')+'，未评分 '+count[0]+' 张';
  box.hidden=!rows.length||inBin(); box.title=text; box.setAttribute('aria-label',text);
  box.innerHTML=count.map((n,s)=>n?'<i class="s'+s+'" style="flex:'+n+'"></i>':'').join('');
}
function notice(){
  const on=inBin()&&!failed();
  $('notice').hidden=!on;
  if(on)$('noticeText').textContent='回收站共 '+rows.length+' 张，合计 '+rows.reduce((a,p)=>a+p.mb,0).toFixed(1)+' MB。可恢复到原位置，彻底删除后无法恢复。';
}
function outline(){
  $('collection').innerHTML=Object.keys(names).map((k,i)=>navItem(k,names[k],icon(icons[i]))).join('');
  const active=list.filter(p=>!p.trashed);
  rollSummary=PhotoRolls.summarizeRolls(active);
  rollByKey=new Map(rollSummary.map(r=>[r.key,r]));
  if($('rolls')&&$('rollList')){
    $('rolls').hidden=!rollSummary.length;
    $('rollList').innerHTML=rollSummary.map(r=>{
      const view='roll:'+r.key;
      const on=album===view;
      const art=r.filmSpec&&!r.filmSpec.unknown?PhotoGear.renderFilmSvg(r.filmSpec):icon('filmRoll');
      return '<button data-view="'+PhotoRolls.esc(view)+'" class="'+(on?'active':'')+'" '+(on?'aria-current="page"':'')+' title="'+PhotoRolls.esc(r.name)+'">'+
        '<span class="rollMiniArt">'+art+'</span><b>'+PhotoRolls.esc(r.name)+'</b><span>'+r.count+'</span></button>';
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
    }
  }
  $('folderList').innerHTML=folders.slice(0,extra?4:3).map((f,i)=>navItem('d'+i,f)).join('');
  photoMap.sync(active,locationAccess);
  $('mapBar').hidden=album!=='map';
  if(album==='map')$('mapBar').querySelector('span').textContent='所选地点 · '+active.filter(p=>mapGroup?.has(p.id)&&PhotoMap.valid(p)).length+' 张';
  const allGear=PhotoGear.summarize(active,null,null,null);
  gearTotals={cameras:new Map(allGear.cameras.map(x=>[x.key,x])),lenses:new Map(allGear.lenses.map(x=>[x.key,x])),films:new Map(allGear.films.map(x=>[x.key,x]))};
  const hasAnyFilm=allGear.films.some(x=>!x.unknown);
  const scoped=inGear()?PhotoGear.summarize(active,cameraFilter,lensFilter,filmFilter):allGear;
  gearBar.sync({
    visible:inGear()&&active.length>0,
    total:active.length,
    cameras:scoped.cameras,
    lenses:scoped.lenses,
    films:scoped.films,
    hasAnyFilm,
    activeCamera:inGear()?cameraFilter:null,
    activeLens:inGear()?lensFilter:null,
    activeFilm:inGear()?filmFilter:null
  });
  $('title').textContent=inRoll()?(activeRoll()?.name||'胶片卷'):names[album]||folders[+album.slice(1)];
  $('amount').textContent=rows.length+' 张';
  const left=rows.filter(p=>!p.stars).length;
  $('left').hidden=inBin()||album==='none'||!left;
  $('left').textContent='未评 '+left;
  $('showGrid').setAttribute('aria-pressed',String(mode==='grid'));
  $('showFocus').setAttribute('aria-pressed',String(mode==='big'));
  $('showFocus').disabled=failed();
  $('infoButton').disabled=failed();
  $('filterBox').hidden=inBin();
  $('sortBy').closest('.picker').hidden=inBin();
  const tagSummary=PhotoTags.summarize(active);
  $('tagFilterBox').hidden=inBin()||!tagSummary.length;
  if(!$('tagFilterBox').hidden){
    const counts=new Map(tagSummary.map(x=>[x.key,0]));
    for(const p of active)if(scopeMatch(p))
      for(const k of new Set((p.tags||[]).map(PhotoTags.key)))if(counts.has(k))counts.set(k,counts.get(k)+1);
    const items=tagSummary.map(x=>({...x,count:counts.get(x.key)||0}))
      .sort((a,b)=>b.count-a.count||PhotoTags.compare(a.name,b.name));
    if(tagFilter){
      const at=items.findIndex(x=>x.key===tagFilter);
      if(at>0)items.unshift(items.splice(at,1)[0]);
    }
    $('tagFilter').innerHTML='<option value="">全部标签</option>'+items.map(x=>'<option value="'+PhotoTags.esc(x.key)+'">'+PhotoTags.esc(x.name+' · '+x.count+' 张')+'</option>').join('');
    $('tagFilter').value=tagFilter||'';
  }else{
    $('tagFilter').innerHTML='<option value="">全部标签</option>';
    $('tagFilter').value='';
  }
  $('review').hidden=!inBin(); $('review').disabled=failed();
  $('purge').hidden=!inBin()||failed(); $('purge').disabled=failed();
  $('sizeBox').hidden=inBin()||mode==='big';
  $('ratingFilter').value=album==='none'?'0':album==='good'?'4':filter;
  spread(); notice();
}
// 复用样片的网格与胶片节点。顺序不变时只刷新评分，排序变化时再移动节点。
function make(p){
  const a=document.createElement('template'), b=document.createElement('template');
  a.innerHTML=tile(p); b.innerHTML=thumb(p);
  return {tile:a.content.firstElementChild, thumb:b.content.firstElementChild, stars:p.stars, tags:(p.tags||[]).join('\n')};
}
function paint(n,p){
  n.tile.querySelector('.mini').outerHTML=mini(p);
  n.thumb.querySelector('.dots').outerHTML=dots(p);
  n.tile.setAttribute('aria-label',label(p));
  n.thumb.setAttribute('aria-label',label(p));
  const t=tagText(p);
  if(t){n.tile.title=t;n.thumb.title=t}else{n.tile.removeAttribute('title');n.thumb.removeAttribute('title')}
  n.stars=p.stars;
  n.tags=(p.tags||[]).join('\n');
}
function sync(){
  const tiles=$('tiles'), strip=$('strip');
  const have=[...tiles.children].map(el=>el.dataset.id);
  const want=rows.map(p=>String(p.i));
  if(have.length===want.length&&have.every((id,i)=>id===want[i])){
    for(const p of rows){const n=nodes.get(p.i);if(n.stars!==p.stars||n.tags!==(p.tags||[]).join('\n'))paint(n,p)}
    return;
  }
  const gone=have.filter(id=>!want.includes(id));
  if(gone.length===1&&have.length===want.length+1){
    tiles.querySelector('[data-id="'+gone[0]+'"]').remove();
    strip.querySelector('[data-id="'+gone[0]+'"]').remove();
    return;
  }
  for(const p of rows){
    let n=nodes.get(p.i);
    if(!n){n=make(p);nodes.set(p.i,n)}
    else if(n.stars!==p.stars||n.tags!==(p.tags||[]).join('\n'))paint(n,p);
  }
  tiles.replaceChildren(...rows.map(p=>nodes.get(p.i).tile));
  strip.replaceChildren(...rows.map(p=>nodes.get(p.i).thumb));
}
function draw(reset=false){
  $('toast').hidden=true;
  syncTagFilter();
  rows=results();
  if(!rows.includes(current))current=rows[0];
  const focus=selection.reconcile(rows,current?.i);
  if(current?.i!==focus)current=rows.find(p=>p.i===focus);
  if(failed()){
    mode='grid'; $('infoPanel').hidden=true;
    for(const el of ['tiles','strip','infoPanel','rating'])$(el).replaceChildren();
    $('large').removeAttribute('src');$('small').removeAttribute('src');
    $('name').textContent=''; $('folderName').textContent=''; $('takenAt').textContent='';
    shown={small:null, mark:null, rating:null, info:null, large:null};
  }
  outline();
  $('empty').hidden=!failed();
  const bin=inBin();
  const clears=[];
  if(!bin){
    if(filter!=='-1')clears.push('<button class="secondary" id="clearFilter">清除评分筛选</button>');
    if(cameraFilter||lensFilter||filmFilter)clears.push('<button class="secondary" id="clearGear">清除设备/镜头/胶片筛选</button>');
    if(tagFilter)clears.push('<button class="secondary" id="clearTags">清除标签筛选</button>');
  }
  const emptyActions=bin?'':clears.length?'<div class="emptyActions">'+clears.join('')+'</div>':'<div class="emptyActions"><button class="secondary" id="back">返回全部照片</button></div>';
  $('empty').innerHTML='<span class="glyph">'+icon(bin?'bin':'photo')+'</span><strong>'+(bin?'回收站是空的':'没有符合条件的照片')+'</strong><p>'+(bin?'移入回收站的照片会出现在这里，可恢复或彻底删除':'试试其他筛选条件，或导入新的目录')+'</p>'+emptyActions;
  $('gridView').hidden=mode!=='grid'||failed();
  $('bigView').hidden=mode!=='big'||failed();
  $('controls').hidden=failed();
  if(!failed())sync();
  if(reset)$('gridView').scrollTop=0;
  update();
}
function resize(){
  const w=$('tiles').clientWidth;
  if(!w)return;
  const cols=thumbnailSize.columns(w,15,Math.floor((w+14)/(innerWidth<=610?161:195)));
  $('tiles').style.setProperty('--columns',cols);
}
function update(){
  syncFrameShortcut();
  syncEditorShortcut();
  $('infoButton').setAttribute('aria-pressed',String(!$('infoPanel').hidden));
  const tagItems=failed()?[]:selection.items(rows,current);
  $('tagCurrent').hidden=inBin()||!tagItems.length;
  if(!$('tagCurrent').hidden){
    $('tagCurrent').title=tagItems.length>1?'标签 · 已选 '+tagItems.length+' 张 · T':'标签 · T';
    $('tagCurrent').setAttribute('aria-label',$('tagCurrent').title);
  }
  $('gearCurrent').hidden=inBin()||!tagItems.length;
  if(!$('gearCurrent').hidden){
    $('gearCurrent').title=tagItems.length>1?'设备与镜头 · 已选 '+tagItems.length+' 张 · G':'设备与镜头 · G';
    $('gearCurrent').setAttribute('aria-label',$('gearCurrent').title);
  }
  if($('rollCurrent')){
    $('rollCurrent').hidden=inBin()||!tagItems.length;
    if(!$('rollCurrent').hidden){
      $('rollCurrent').title=tagItems.length>1?'归入胶片卷 · 已选 '+tagItems.length+' 张 · R':'归入胶片卷 · R';
      $('rollCurrent').setAttribute('aria-label',$('rollCurrent').title);
    }
  }
  if(failed())return;
  const p=current, at=rows.indexOf(p);
  if(shown.small!==p.i){$('small').src=p.src;shown.small=p.i}
  $('name').textContent=p.file;
  $('folderName').textContent=folders[p.group];
  $('takenAt').textContent=p.date.replace('  ',' ');
  $('advance').setAttribute('aria-checked',String(auto));
  const rating=selection.footer(selection.items(rows,p));
  $('advance').hidden=selection.many||inBin();
  $('rating').hidden=inBin();
  const mark=inBin()?'restore':'trash';
  if(shown.mark!==mark){
    shown.mark=mark;
    $('mark').innerHTML=icon(mark)+'<span>'+(inBin()?'恢复照片':'移入回收站')+'</span>'+(inBin()?'':'<kbd aria-hidden="true">Delete</kbd>');
    $('mark').classList.toggle('restore',inBin());
    $('mark').title=inBin()?'恢复照片':'移入回收站 · Delete';
    $('mark').setAttribute('aria-label',$('mark').title);
  }
  if(shown.rating!==rating||!$('rating').children.length){
    shown.rating=rating;
    $('rating').innerHTML=[1,2,3,4,5].map(n=>'<button class="'+(rating>=n?'lit':'')+'" data-rate="'+n+'" title="'+(n===rating?'清空评分 · 0':n+' 星')+'" aria-label="'+(rating===n?'清空评分':n+' 星')+'">'+icon('star')+'</button>').join('')+'<kbd aria-hidden="true">1 – 5</kbd>';
  }
  document.querySelectorAll('[data-id]').forEach(el=>selection.paint(el,+el.dataset.id,p.i));
  if(mode==='big'){
    if(shown.large!==p.i){$('large').src=p.src;shown.large=p.i}
    $('large').alt=p.file;
    $('pos').textContent=(at+1)+' / '+rows.length+(selection.many?' · 已选 '+selection.ids.size:'');
    $('prev').disabled=at===0; $('nextBtn').disabled=rows.at(-1)===p;
    $('hint').hidden=inBin()||hinted;
    const strip=$('strip'), sel=strip.querySelector('.current');
    if(sel)strip.scrollLeft=sel.offsetLeft+sel.offsetWidth/2-strip.clientWidth/2;
  }
  const origForKey=(!$('infoPanel').hidden&&!inBin())?PhotoGear.findOriginalMatch(p,list.filter(q=>!q.trashed),q=>q.i):null;
  const infoKey=p.i+'|'+album+'|'+(cameraFilter||'')+'|'+(lensFilter||'')+'|'+(filmFilter||'')+'|'+(p.info?.camera||'')+'|'+(p.info?.lens||'')+'|'+(p.info?.film||'')+'|'+(p.info?.roll||'')+'|'+(p.cameraOverride==null?'~':p.cameraOverride)+'|'+(p.lensOverride==null?'~':p.lensOverride)+'|'+(p.filmOverride==null?'~':p.filmOverride)+'|'+(p.rollOverride==null?'~':p.rollOverride)+'|'+(rollByKey.get(PhotoRolls.rollKey(p))?.count||0)+'|'+(p.tags||[]).join('\n')+'|'+(tagFilter||'')+'|'+p.stars+'|'+(origForKey?origForKey.source.i+':'+origForKey.labels.join(','):'');
  if(!$('infoPanel').hidden&&shown.info!==infoKey){
    shown.info=infoKey;
    $('infoPanel').innerHTML=info(p);
    $('infoPanel').scrollTop=0;
  }
  resize();
  if(mode==='grid')document.querySelector('#tiles .current')?.scrollIntoView({block:'nearest',inline:'nearest'});
}
function go(a){
  selection.clear();
  gearBar.close();
  if(a!=='gear'){cameraFilter=null;lensFilter=null;filmFilter=null}
  $('layout').classList.remove('open'); album=a; filter='-1'; tagFilter=null; mode='grid';current=undefined;
  $('infoPanel').hidden=true;draw(true);
}
function toggleGear(kind,key,fromInfo=false){
  selection.clear();
  gearBar.close();
  const entering=!inGear();
  album='gear';
  if(entering){filter='-1';cameraFilter=null;lensFilter=null;filmFilter=null}
  if(kind==='camera')cameraFilter=cameraFilter===key?null:key;
  else if(kind==='lens')lensFilter=lensFilter===key?null:key;
  else filmFilter=filmFilter===key?null:key;
  current=undefined;
  if(slim()&&!fromInfo)$('layout').classList.remove('open');
  if(fromInfo&&slim())$('infoPanel').hidden=true;
  draw(true);
}
function view(v){if(!failed()){mode=v;draw()}}
function pick(i,modifiers){
  const focus=selection.pick(rows,current.i,i,inBin()?undefined:modifiers);
  current=rows.find(p=>p.i===focus);update();
}
function cancelSelection(){selection.clear();update()}
function step(n,modifiers){
  const p=rows[rows.indexOf(current)+n];
  if(p){if(mode==='big')hinted=true;pick(p.i,modifiers)}
}
function change(kind,value){
  if(failed()||inBin())return;
  const old=rows.indexOf(current),before=current,next=rows[old+1];
  const items=selection.items(rows,current),many=selection.many;
  if(items.every(p=>p[kind]===value)){if(!many&&kind==='stars'&&auto&&next)step(1);return}
  history.push({before,kind,saved:items.map(p=>({p,value:p[kind]})),album,filter,tag:tagFilter,mapGroup:album==='map'?mapGroup:null,camera:cameraFilter,lens:lensFilter,film:filmFilter,mode});
  for(const p of items)p[kind]=value;
  const fresh=results();
  if(!fresh.includes(before))current=fresh[Math.min(old,fresh.length-1)];
  else if(!many&&kind==='stars'&&auto&&next)current=next;
  if(mode==='big')hinted=true;
  draw();
  if(kind==='trashed')message(many?items.length+' 张照片已移入回收站':'已移入回收站 · '+before.file,true);
  else if(many)message(items.length+' 张照片'+(value?'已评 '+value+' 星':'已清空评分'),true);
  else if(auto||current!==before)message(before.file+(value?' 已评 '+value+' 星':' 已清空评分'),true);
}
function applyDemoGear(p,gear,writeFile=false){
  if(p.exifCamera===undefined)p.exifCamera=p.info?.camera??null;
  if(p.exifLens===undefined)p.exifLens=p.info?.lens??null;
  if(p.exifFilm===undefined)p.exifFilm=p.info?.film??null;
  if(p.exifRoll===undefined)p.exifRoll=p.info?.roll??null;
  p.info={...(p.info||{})};
  if('exifCamera' in gear)p.exifCamera=gear.exifCamera;
  if('exifLens' in gear)p.exifLens=gear.exifLens;
  if('exifFilm' in gear)p.exifFilm=gear.exifFilm;
  if('exifRoll' in gear)p.exifRoll=gear.exifRoll;
  if('camera' in gear){
    if(writeFile&&gear.camera!==null){
      p.exifCamera=gear.camera||null;
      p.cameraOverride=null;
      p.info.camera=gear.camera||null;
    }else{
      p.cameraOverride=gear.camera;
      p.info.camera=gear.camera==null?p.exifCamera:(gear.camera||null);
    }
  }
  if('lens' in gear){
    if(writeFile&&gear.lens!==null){
      p.exifLens=gear.lens||null;
      p.lensOverride=null;
      p.info.lens=gear.lens||null;
    }else{
      p.lensOverride=gear.lens;
      p.info.lens=gear.lens==null?p.exifLens:(gear.lens||null);
    }
  }
  if('film' in gear){
    if(writeFile&&gear.film!==null){
      p.exifFilm=gear.film||null;
      p.filmOverride=null;
      p.info.film=gear.film||null;
    }else{
      p.filmOverride=gear.film;
      p.info.film=gear.film==null?p.exifFilm:(gear.film||null);
    }
  }
  if('roll' in gear){
    if(writeFile&&gear.roll!==null){
      p.exifRoll=gear.roll||null;
      p.rollOverride=null;
      p.info.roll=gear.roll||null;
    }else{
      p.rollOverride=gear.roll;
      p.info.roll=gear.roll==null?p.exifRoll:(gear.roll||null);
    }
  }
}
function undo(){
  const h=history.pop();
  if(!h){message('没有可撤销的操作');return}
  for(const {p,value} of h.saved){
    if(h.kind==='gear')applyDemoGear(p,value);
    else if(h.kind==='meta'){
      if(value.gear)applyDemoGear(p,value.gear);
      if('stars' in value)p.stars=value.stars;
      if('tags' in value)p.tags=value.tags.slice();
    }
    else p[h.kind]=value;
  }
  current=h.before;album=h.album;filter=h.filter;tagFilter=h.tag??null;mapGroup=h.mapGroup;cameraFilter=h.camera??null;lensFilter=h.lens??null;filmFilter=h.film??null;mode=h.mode;
  selection.clear();selection.replace(h.saved.map(s=>s.p));
  draw();
  if(tagDialog.isOpen())tagDialog.refresh();
  if(gearDialog.isOpen())gearDialog.refresh();
  if(rollDialog.isOpen())rollDialog.refresh();
  message('已撤销 · '+(h.saved.length>1?h.saved.length+' 张照片':current.file));
}
function message(value,revert=false){
  clearTimeout(timer);
  const host=$('tagDialog').open?$('tagDialog'):$('gearDialog').open?$('gearDialog'):$('rollDialog')?.open?$('rollDialog'):mode==='big'?document.querySelector('.lightbox'):$('work');
  if($('toast').parentNode!==host)host.append($('toast'));
  $('toast').innerHTML='<span>'+value+'</span>'+(revert?'<button id="undo">撤销</button>':'');
  $('toast').hidden=false;
  timer=setTimeout(()=>$('toast').hidden=true,revert?3000:1900);
}
function dialog(title,body,ok,execute,alert=false){
  $('toast').hidden=true;
  const box=$('modal');
  box.innerHTML='<h3 id="dialogTitle">'+title+'<button class="iconbtn" id="dismiss" aria-label="关闭">'+icon('close')+'</button></h3>'+body+
    '<div class="dialogActions">'+(ok?'<button class="secondary" id="cancel" autofocus>取消</button>':'')+'<button id="accept" class="'+(alert?'danger':'primary')+'">'+(ok||'知道了')+'</button></div>';
  $('dismiss').onclick=() => box.close();
  if(ok)$('cancel').onclick=() => box.close();
  $('accept').onclick=()=>{box.close();execute?.()};
  window.getSelection?.()?.removeAllRanges();
  box.showModal();
  if(ok)$('cancel').focus();
  window.getSelection?.()?.removeAllRanges();
}
function importDemo(){
  dialog('导入目录','<p>设计稿使用预设目录演示，只建立索引，保留原图位置。</p>'+
    '<div class="importFolder">'+icon('folder')+'<div><b>春日漫游</b><small>D:/Photos/春日漫游</small></div></div>'+
    '<label class="checkRow"><input type="checkbox" id="recursive" checked><span>包含子目录<small>样片目录含 2 张照片，子目录另有 2 张</small></span></label>'+
    '<p class="note">这是设计稿，不会读取真实文件夹，也不会移动任何文件。</p>','模拟导入',()=>{
    const count=$('recursive').checked?4:2;
    let added=0;
    for(let i=26;i<26+count;i++){
      if(!list.some(p=>p.i===i)){list.push(sample(i,0,false));added++}
    }
    extra=true;$('folders').open=true;go('d3');
    $('gridView').focus({preventScroll:true});
    message(added?'已导入 '+added+' 张样片':'目录已收录，没有新增照片');
  });
}
function recycle(){
  if(inBin()||failed())return;
  if(!selection.many)return change('trashed',true);
  const target=selection.items(rows,current), total=target.reduce((a,p)=>a+p.mb,0);
  const dirs=new Set(target.map(directoryOf)).size;
  dialog('将选中的照片移入回收站？',
    '<div class="stats"><div><b>'+target.length+'</b><span>张照片</span></div><div><b>'+total.toFixed(1)+'</b><span>MB 合计</span></div><div><b>'+dirs+'</b><span>个文件夹</span></div></div>'+
    '<p>请核对清单。确认后这些照片会移入回收站，可随时恢复或彻底删除。</p>'+
    '<div class="reviewList">'+target.map(p=>'<div class="reviewItem"><img src="'+p.src+'" alt=""><div><b>'+p.file+'</b><small>'+pathOf(p)+'</small></div><span class="size">'+p.mb.toFixed(1)+' MB</span></div>').join('')+'</div>'+
    '<p class="note">'+icon('info')+'仅模拟移入回收站，不会改动磁盘上的任何文件。</p>',
    '移入回收站 ('+target.length+')',()=>change('trashed',true),true);
}
// 手动恢复或彻底删除后，撤销只处理仍在回收站的同批照片。
function pruneHistory(){
  history=history.filter(h=>{
    if(h.kind==='stars'||h.kind==='tags'||h.kind==='gear'||h.kind==='meta')return h.saved.every(({p})=>list.includes(p));
    h.saved=h.saved.filter(({p})=>list.includes(p)&&p.trashed);
    if(!h.saved.length)return false;
    if(!h.saved.some(({p})=>p===h.before))h.before=h.saved[0].p;
    return true;
  });
}
function drop(target){
  const first=target[0], at=first?rows.indexOf(first):-1;
  list=list.filter(p=>!target.includes(p)); target.forEach(p=>nodes.delete(p.i));
  const fresh=results();
  current=at>=0?fresh[Math.min(at,fresh.length-1)]:fresh[0];
  selection.clear();pruneHistory();draw();
}
function restore(){
  if(!inBin()||!current)return;
  const p=current, at=rows.indexOf(p);
  p.trashed=false;
  const fresh=results();
  current=fresh[Math.min(at,fresh.length-1)];
  selection.clear();pruneHistory();draw();message('已恢复 · '+p.file);
}
function purgeDialog(){
  const p=current;
  if(!inBin()||!p)return;
  dialog('彻底删除这张照片？',
    '<div class="stats"><div><b>1</b><span>张照片</span></div><div><b>'+p.mb.toFixed(1)+'</b><span>MB 合计</span></div></div>'+
    '<p class="note">'+icon('info')+'永久删除，不会进入系统回收站，无法恢复。</p>'+
    '<div class="reviewList"><div class="reviewItem"><img src="'+p.src+'" alt=""><div><b>'+p.file+'</b><small>'+pathOf(p)+'</small></div><span class="size">'+p.mb.toFixed(1)+' MB</span></div></div>',
    '彻底删除',()=>{const name=p.file;drop([p]);message('已彻底删除 · '+name)},true);
}
function emptyDialog(){
  if(!inBin()||!rows.length)return;
  const target=rows.slice(), total=target.reduce((a,p)=>a+p.mb,0), dirs=new Set(target.map(directoryOf)).size;
  dialog('清空回收站？',
    '<div class="stats"><div><b>'+target.length+'</b><span>张照片</span></div><div><b>'+total.toFixed(1)+'</b><span>MB 合计</span></div><div><b>'+dirs+'</b><span>个文件夹</span></div></div>'+
    '<p class="note">'+icon('info')+'永久删除，不会进入系统回收站，无法恢复。</p>'+
    '<div class="reviewList">'+target.map(p=>'<div class="reviewItem"><img src="'+p.src+'" alt=""><div><b>'+p.file+'</b><small>'+pathOf(p)+'</small></div><span class="size">'+p.mb.toFixed(1)+' MB</span></div>').join('')+'</div>',
    '清空回收站',()=>{const count=target.length;drop(target);message('已清空回收站 · '+count+' 张')},true);
}
const photoMap=PhotoMap.create({
  source:p=>p.src,
  browse(items,focus){
    mapGroup=new Set(items.map(p=>p.id));
    go('map');
    if(focus){pick(focus.i);view('big')}
  }
});
function openMap(focus,resume=false){
  gearBar.close();
  photoMap.show(list.filter(p=>!p.trashed),focus,resume);
}
$('returnMap').onclick=()=>openMap(null,true);
const gearBar=PhotoGear.mountBar($('gearBar'),{
  onSelect(kind,key){
    selection.clear();
    if(kind==='camera')cameraFilter=key;
    else if(kind==='lens')lensFilter=key;
    else filmFilter=key;
    current=undefined;
    draw(true);
  },
  onClear(){
    selection.clear();
    cameraFilter=null;lensFilter=null;filmFilter=null;
    current=undefined;
    draw(true);
  }
});
$('nav').onclick=e=>{
  const b=e.target.closest('button');if(!b)return;
  if(b.dataset.view==='map')openMap();else if(b.dataset.view)go(b.dataset.view);
};
$('tiles').onclick=e=>{
  const b=e.target.closest('button');if(!b)return;
  pick(+b.dataset.id,e);if(e.detail===2&&!e.target.closest('.check')&&!e.ctrlKey&&!e.shiftKey)view('big');
};
$('strip').onclick=e=>{const b=e.target.closest('button');if(b)pick(+b.dataset.id,e)};
$('strip').addEventListener('wheel',e=>{
  if(!e.deltaY||e.shiftKey)return;
  e.preventDefault(); $('strip').scrollLeft+=e.deltaY;
},{passive:false});
$('rating').onclick=e=>{
  const b=e.target.closest('button');if(!b)return;
  const n=+b.dataset.rate;change('stars',selection.items(rows,current).every(p=>p.stars===n)?0:n);
};
function sidebar(show){
  const narrow=slim();
  $('layout').classList.toggle('open',narrow&&show);
  if(!narrow)$('layout').classList.toggle('collapsed',!show);
  const target=show?'fold':'menu';
  if(document.activeElement.closest('#sidebarPanel, #menu'))$(target).focus({preventScroll:true});
  if(!narrow)update();
}
$('menu').onclick=()=>sidebar(true);
$('fold').onclick=$('veil').onclick=()=>sidebar(false);
$('advance').onclick=()=>{auto=!auto;update();message(auto?'评分后自动前进':'评分后停留在当前照片')};
$('mark').onclick=()=>{if(inBin())restore();else recycle()};
$('review').onclick=emptyDialog;
$('purge').onclick=purgeDialog;
$('infoButton').onclick=()=>{$('infoPanel').hidden=!$('infoPanel').hidden;update()};
$('infoPanel').onclick=e=>{
  if(e.target.closest('#closeInfo')){$('infoButton').click();return}
  if(e.target.closest('#showLocation')){openMap(current);return}
  if(e.target.closest('#tagAdd')){if(current)openTagDialog([current.i]);return}
  if(e.target.closest('#gearEdit')){if(current)openGearDialog([current.i]);return}
  if(e.target.closest('#gearSyncOriginal')){
    if(current&&!inBin()){
      const m=PhotoGear.findOriginalMatch(current,list.filter(q=>!q.trashed),q=>q.i);
      if(m)applySyncFromOriginal([m],{writeFile:PhotoGear.readSyncPref()});
    }
    return;
  }
  const tagName=e.target.closest('.tagName[data-tag]');
  if(tagName&&!tagName.disabled){setTagFilter(tagFilter===PhotoTags.key(tagName.dataset.tag)?null:PhotoTags.key(tagName.dataset.tag),true);return}
  const tagRemove=e.target.closest('.tagRemove[data-tag]');
  if(tagRemove&&!tagRemove.disabled&&current){
    const name=tagRemove.dataset.tag;
    applyTagChanges([{id:current.i,tags:PhotoTags.withoutTag(current.tags,name)}],'已移除标签「'+name+'」');
    return;
  }
  const editCard=e.target.closest('.gearCard[data-gear-edit]');
  if(editCard&&!editCard.disabled&&current){openGearDialog([current.i],editCard.dataset.gearEdit);return}
  const rollCard=e.target.closest('.gearCard[data-roll]');
  if(rollCard&&!rollCard.disabled){
    if(rollCard.dataset.roll==='open'&&rollCard.dataset.key){
      if(slim())$('infoPanel').hidden=true;
      go('roll:'+rollCard.dataset.key);
    }else if(current){
      openRollDialog([current.i]);
    }
    return;
  }
  const card=e.target.closest('.gearCard[data-gear]');
  if(card&&!card.disabled)toggleGear(card.dataset.gear,card.dataset.key,true);
};
$('showGrid').onclick=() => view('grid');
$('showFocus').onclick=() => view('big');
$('large').onclick=()=>view('grid');
$('prev').onclick=()=>step(-1); $('nextBtn').onclick=()=>step(1);
function filterByRating(value){
  if(album==='none'||album==='good')album='all';
  selection.clear();filter=value;current=undefined;draw(true);
}
function setTagFilter(value,hideInfo=false){
  selection.clear();tagFilter=value||null;
  if(hideInfo&&slim())$('infoPanel').hidden=true;
  current=undefined;draw(true);
}
function sameTagList(a,b){
  return (a||[]).length===(b||[]).length&&(a||[]).every((t,i)=>t===b[i]);
}
function applyTagChanges(changes,text,opts={}){
  if(failed()||inBin())return false;
  const map=new Map(changes.map(c=>[c.id,c.tags]));
  const changed=changes.map(c=>list.find(p=>p.i===c.id)).filter(p=>p&&!p.trashed&&!sameTagList(p.tags,map.get(p.i)));
  if(!changed.length)return true;
  const before=current;
  history.push({before,kind:'tags',saved:changed.map(p=>({p,value:(p.tags||[]).slice()})),album,filter,tag:tagFilter,mapGroup:album==='map'?mapGroup:null,camera:cameraFilter,lens:lensFilter,film:filmFilter,mode});
  for(const p of changed)p.tags=map.get(p.i).slice();
  if(mode==='big')hinted=true;
  const wantWrite=('writeFile' in opts)?!!opts.writeFile:PhotoTags.readMetaSyncPref();
  draw();message(text+(wantWrite?' · 已模拟写入 XMP':''),true);
  return true;
}
function openTagDialog(ids){
  if(inBin())return;
  const targets=(ids||selection.items(rows,current).map(p=>p.i)).map(i=>list.find(p=>p.i===i)).filter(p=>p&&!p.trashed);
  if(!targets.length)return;
  tagDialog.open(targets.map(p=>p.i));
}
const tagDialog=PhotoTags.mountDialog($('tagDialog'),{
  idOf:p=>p.i,
  isDemo:true,
  resolve:ids=>ids.map(i=>list.find(p=>p.i===i)).filter(Boolean),
  library:()=>list.filter(p=>!p.trashed),
  apply:applyTagChanges,
  onClose:()=>{
    const toast=$('toast');
    if(toast.parentNode===$('tagDialog'))(mode==='big'?document.querySelector('.lightbox'):$('work')).append(toast);
  }
});
$('tagCurrent').onclick=()=>openTagDialog();
function applyGearChanges(changes,text,opts={}){
  if(failed()||inBin())return false;
  const writeFile=!!opts.writeFile;
  const byId=new Map(changes.map(c=>[c.id,c]));
  const changed=changes.map(c=>list.find(p=>p.i===c.id)).filter(p=>{
    if(!p||p.trashed)return false;
    const c=byId.get(p.i);
    if(writeFile){
      const exifCam=p.exifCamera===undefined?(p.info?.camera??null):p.exifCamera;
      const exifLen=p.exifLens===undefined?(p.info?.lens??null):p.exifLens;
      const exifFlm=p.exifFilm===undefined?(p.info?.film??null):p.exifFilm;
      const exifRoll=p.exifRoll===undefined?(p.info?.roll??null):p.exifRoll;
      const camDiff='camera' in c && ((c.camera===null&&p.cameraOverride!=null)||(c.camera!==null&&((exifCam??'')!==c.camera||p.cameraOverride!=null)));
      const lenDiff='lens' in c && ((c.lens===null&&p.lensOverride!=null)||(c.lens!==null&&((exifLen??'')!==c.lens||p.lensOverride!=null)));
      const flmDiff='film' in c && ((c.film===null&&p.filmOverride!=null)||(c.film!==null&&((exifFlm??'')!==c.film||p.filmOverride!=null)));
      const rollDiff='roll' in c && ((c.roll===null&&p.rollOverride!=null)||(c.roll!==null&&((exifRoll??'')!==c.roll||p.rollOverride!=null)));
      return camDiff||lenDiff||flmDiff||rollDiff;
    }
    return ('camera' in c && (p.cameraOverride??null)!==c.camera)||('lens' in c && (p.lensOverride??null)!==c.lens)||('film' in c && (p.filmOverride??null)!==c.film)||('roll' in c && (p.rollOverride??null)!==c.roll);
  });
  if(!changed.length)return true;
  const before=current;
  history.push({before,kind:'gear',saved:changed.map(p=>{
    const c=byId.get(p.i), prev={};
    if('camera' in c){
      prev.camera=p.cameraOverride??null;
      prev.exifCamera=p.exifCamera===undefined?(p.info?.camera??null):p.exifCamera;
    }
    if('lens' in c){
      prev.lens=p.lensOverride??null;
      prev.exifLens=p.exifLens===undefined?(p.info?.lens??null):p.exifLens;
    }
    if('film' in c){
      prev.film=p.filmOverride??null;
      prev.exifFilm=p.exifFilm===undefined?(p.info?.film??null):p.exifFilm;
    }
    if('roll' in c){
      prev.roll=p.rollOverride??null;
      prev.exifRoll=p.exifRoll===undefined?(p.info?.roll??null):p.exifRoll;
    }
    return {p,value:prev};
  }),album,filter,tag:tagFilter,mapGroup:album==='map'?mapGroup:null,camera:cameraFilter,lens:lensFilter,film:filmFilter,mode});
  for(const p of changed)applyDemoGear(p,byId.get(p.i),writeFile);
  if(opts.renamedFrom&&opts.renamedTo&&album==='roll:'+opts.renamedFrom)album='roll:'+opts.renamedTo;
  if(opts.dissolvedKey&&album==='roll:'+opts.dissolvedKey){album='all';selection.clear()}
  if(mode==='big')hinted=true;
  const suffix=writeFile?(changed.every(p=>/\.jpe?g$/i.test(p.file||''))?' · 已模拟写入 EXIF':' · 已模拟写入文件'):'';
  draw();message(text+suffix,true);
  return true;
}
function applySyncFromOriginal(matches,opts={}){
  if(failed()||inBin()||!matches?.length)return false;
  const writeFile=!!opts.writeFile;
  const before=current;
  history.push({before,kind:'meta',saved:matches.map(({target:p,fields})=>{
    const prev={};
    if('camera' in fields||'lens' in fields||'film' in fields||'roll' in fields){
      prev.gear={};
      if('camera' in fields){prev.gear.camera=p.cameraOverride??null;prev.gear.exifCamera=p.exifCamera===undefined?(p.info?.camera??null):p.exifCamera}
      if('lens' in fields){prev.gear.lens=p.lensOverride??null;prev.gear.exifLens=p.exifLens===undefined?(p.info?.lens??null):p.exifLens}
      if('film' in fields){prev.gear.film=p.filmOverride??null;prev.gear.exifFilm=p.exifFilm===undefined?(p.info?.film??null):p.exifFilm}
      if('roll' in fields){prev.gear.roll=p.rollOverride??null;prev.gear.exifRoll=p.exifRoll===undefined?(p.info?.roll??null):p.exifRoll}
    }
    if('stars' in fields)prev.stars=p.stars;
    if('tags' in fields)prev.tags=(p.tags||[]).slice();
    return {p,value:prev};
  }),album,filter,tag:tagFilter,mapGroup:album==='map'?mapGroup:null,camera:cameraFilter,lens:lensFilter,film:filmFilter,mode});
  for(const {target:p,fields} of matches){
    if('camera' in fields||'lens' in fields||'film' in fields||'roll' in fields)applyDemoGear(p,fields,writeFile);
    if('stars' in fields)p.stars=fields.stars;
    if('tags' in fields)p.tags=fields.tags.slice();
  }
  if(mode==='big')hinted=true;
  const text=matches.length===1
    ?'已从 '+matches[0].source.file+' 同步'+matches[0].labels.join('、')
    :'已从同名原片同步 '+matches.length+' 张照片';
  draw();message(text+(writeFile?' · 已模拟写入文件':''),true);
  return true;
}
function openGearDialog(ids,initialTab='camera'){
  if(inBin())return;
  const targets=(ids||selection.items(rows,current).map(p=>p.i)).map(i=>list.find(p=>p.i===i)).filter(p=>p&&!p.trashed);
  if(!targets.length)return;
  gearDialog.open(targets.map(p=>p.i),initialTab);
}
const gearDialog=PhotoGear.mountEditDialog($('gearDialog'),{
  idOf:p=>p.i,
  isDemo:true,
  resolve:ids=>ids.map(i=>list.find(p=>p.i===i)).filter(Boolean),
  library:()=>list.filter(p=>!p.trashed),
  apply:applyGearChanges,
  syncFromOriginal:applySyncFromOriginal,
  onClose:()=>{
    const toast=$('toast');
    if(toast.parentNode===$('gearDialog'))(mode==='big'?document.querySelector('.lightbox'):$('work')).append(toast);
  }
});
$('gearCurrent').onclick=()=>openGearDialog();
function openRollDialog(ids,opts={}){
  if(inBin())return;
  const targets=(ids||selection.items(rows,current).map(p=>p.i)).map(i=>list.find(p=>p.i===i)).filter(p=>p&&!p.trashed);
  if(!targets.length)return;
  rollDialog.open(targets.map(p=>p.i),opts);
}
const rollDialog=PhotoRolls.mountRollDialog($('rollDialog'),{
  idOf:p=>p.i,
  isDemo:true,
  resolve:ids=>ids.map(i=>list.find(p=>p.i===i)).filter(Boolean),
  library:()=>list.filter(p=>!p.trashed),
  apply:applyGearChanges,
  onClose:()=>{
    const toast=$('toast');
    if(toast.parentNode===$('rollDialog'))(mode==='big'?document.querySelector('.lightbox'):$('work')).append(toast);
  }
});
if($('rollCurrent'))$('rollCurrent').onclick=()=>openRollDialog();
if($('rollEditBtn'))$('rollEditBtn').onclick=()=>{
  const r=activeRoll();
  if(r)openRollDialog(r.photos.map(p=>p.i),{mode:'edit',rollKey:r.key});
};
if($('rollSheetBtn'))$('rollSheetBtn').onclick=()=>{
  const r=activeRoll();
  if(r)contactSheet.open(r.photos,r);
};
$('empty').onclick=e=>{
  if(e.target.id==='back')go('all');
  else if(e.target.id==='clearFilter')filterByRating('-1');
  else if(e.target.id==='clearGear'){cameraFilter=null;lensFilter=null;filmFilter=null;draw(true)}
  else if(e.target.id==='clearTags'){tagFilter=null;draw(true)}
};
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
$('sortBy').onchange=e=>{sorted=e.target.value;draw()};
$('size').oninput=()=>{
  resize();
  document.querySelector('#tiles .current')?.scrollIntoView({block:'nearest',inline:'nearest'});
};
$('size').onchange=e=>{e.target.blur();update()};
$('import').onclick=importDemo;
$('demo').onclick=()=>dialog('重置样片演示？','<p>恢复初始的 24 张图库样片和 2 张回收站样片，本次模拟操作将被清空。</p>','重置演示',()=>{initial();$('layout').classList.remove('open')});
$('toast').onclick=e=>{if(e.target.id==='undo')undo()};
document.addEventListener('click',e=>{
  const btn=e.target.closest('button');
  if(e.detail&&btn&&!btn.closest('dialog'))btn.blur();
});
const syncFrameShortcut=setupFrames({
  getCurrent:()=>current&&({...current,path:pathOf(current)}),
  library:()=>list.filter(p=>!p.trashed).map(p=>({...p,path:pathOf(p)})),
  source:p=>p.src
});
const contactSheet=PhotoRolls.mountContactSheet($('sheetPage'),{
  idOf:p=>p.i,
  source:p=>p.src,
  frames:syncFrameShortcut,
  isNative:false
});
const syncEditorShortcut=setupEditors({
  getItems:()=>failed()?[]:selection.items(rows,current).map(p=>({...p,path:pathOf(p)})),
  inBin,locked:()=>false,source:p=>p.src,message,icon,touch:false
});
window.addEventListener('keydown',e=>{
  if(!$('framePage').hidden||($('sheetPage')&&!$('sheetPage').hidden))return;
  if($('modal').open||$('editorDialog')?.open||$('tagDialog').open||$('gearDialog').open||$('rollDialog')?.open||e.target.closest(':is(option,select:open)')){
    if((e.ctrlKey||e.metaKey)&&e.key.toLowerCase()==='a'&&!e.shiftKey&&!e.target.closest('input,textarea,[contenteditable]'))e.preventDefault();
    return;
  }
  if(e.ctrlKey&&!e.altKey&&!e.shiftKey&&e.key.toLowerCase()==='i'){
    e.preventDefault();
    if(!e.repeat)importDemo();
    return;
  }
  if(e.key==='Escape'){
    if(gearBar.close())return;
    if($('layout').classList.contains('open'))sidebar(false);
    else if(selection.many)cancelSelection();
    else if(!$('infoPanel').hidden)$('infoButton').click();
    else view('grid');
    return;
  }
  if(slim()&&$('layout').classList.contains('open'))return;
  if(['SELECT','INPUT','SUMMARY'].includes(e.target.tagName)||e.altKey)return;
  if(e.ctrlKey&&e.key.toLowerCase()==='a'&&!e.shiftKey){
    e.preventDefault();
    if(!failed()&&!inBin()){selection.all(rows,current.i);update()}
    return;
  }
  if(e.ctrlKey||e.metaKey){if(e.key.toLowerCase()==='z'&&!e.shiftKey){e.preventDefault();undo()}return}
  if(failed()||e.target.closest('button')&&[' ','Enter'].includes(e.key))return;
  if(e.target.closest('button')&&/^[0-5]$|^Delete$/.test(e.key))return;
  if(e.key==='ArrowRight'||e.key==='ArrowLeft'){
    e.preventDefault();step(e.key==='ArrowRight'?1:-1,e);return;
  }
  if(e.repeat)return;
  if(e.key===' '){e.preventDefault();view(mode==='grid'?'big':'grid')}
  else if(e.key.toLowerCase()==='i')$('infoButton').click();
  else if(!inBin()&&e.key.toLowerCase()==='e')$('editorCurrent')?.click();
  else if(!inBin()&&e.key.toLowerCase()==='t'){e.preventDefault();openTagDialog()}
  else if(!inBin()&&e.key.toLowerCase()==='g'){e.preventDefault();openGearDialog()}
  else if(!inBin()&&e.key.toLowerCase()==='r'){e.preventDefault();openRollDialog()}
  else if(!inBin()&&e.key==='Delete'&&!e.shiftKey){e.preventDefault();recycle()}
  else if(!inBin()&&/^[0-5]$/.test(e.key))change('stars',Number(e.key));
});
new ResizeObserver(resize).observe($('gridView'));
window.addEventListener('resize',()=>{if(!slim())$('layout').classList.remove('open');resize()});
$('libraryCover').src='photos/p01.jpg';
initial();
})();
