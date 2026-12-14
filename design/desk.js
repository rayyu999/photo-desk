// 设计稿只操作这一页的样片状态，不访问用户文件系统。
(() => {
'use strict';
const $ = id => document.getElementById(id);
const icon = (n, cls) => '<svg class="ico'+(cls?' '+cls:'')+'" aria-hidden="true"><use href="#'+n+'"/></svg>';
const pad = n => String(n).padStart(2,'0');
const folders = ['山野纪行','海岸线','公路旅行','春日漫游'];
const names = {all:'全部照片',none:'未评分',good:'四星及以上',bin:'回收站'};
const icons = ['library','unrated','star','bin'];
let list, current, mode, album, filter, sorted, auto, history, extra, rows, timer, hinted;
let shown = {small:null, mark:null, rating:null, info:null, large:null};
const selection = new PhotoSelection(p=>p.i);
const nodes = new Map(); // 照片 ID → 已建好的网格卡片和胶片缩略图
const inBin = () => album==='bin';
const failed = () => current===undefined;
const slim = () => window.matchMedia('(max-width:820px)').matches;
function initial(){
  selection.clear();
  const stars=[4,5,0,3,0,4,5,0,3,0,4,5,0,3,0,2,4,3,0,5,4,0,3,5,1,0];
  list=stars.map((s,i)=>sample(i,s,i===24||i===25));
  current=list[0]; mode='grid'; album='all'; filter='-1'; sorted='new'; auto=false;
  history=[]; extra=false; hinted=false; $('folders').open=true;
  $('ratingFilter').value='-1'; $('sortBy').value='new';
  $('infoPanel').hidden=true; $('size').value=43;thumbnailSize.fill();
  $('toast').hidden=true;
  nodes.clear(); $('tiles').replaceChildren(); $('strip').replaceChildren();
  draw(true);
}
function sample(i,stars,trashed){
  const group=i>=26?3:i===24?0:i===25?1:i<16?0:i<20?1:2;
  const id=i>=26?i-30:i;
  return {i,id,stars,trashed,group,src:'photos/p'+pad(i)+'.jpg',file:'DSC_'+(8426-id*3)+'.JPG',
    date:['2026.10.16','2026.09.21','2026.08.03','2026.11.08'][group]+'  '+pad(18-Math.floor(((i>=26?i-26:i)%16)/3))+':'+pad(54-(i>=26?i-26:i)%3*17),
    mb:6+((i*23+8)%60)/10};
}
const directoryOf=p=>'D:/Photos/'+folders[p.group]+'/'+(p.i>=28?'沿途/':'');
const pathOf=p=>directoryOf(p)+p.file;
function match(p,a){
  if(a==='bin')return p.trashed;
  return !p.trashed && (a==='all'||a==='good'&&p.stars>=4||a==='none'&&!p.stars||a==='d'+p.group);
}
function results(){
  return list.filter(p=> match(p,album) && (inBin()||PhotoSelection.matches(p.stars,filter)))
    .sort((a,b)=>(sorted==='rate'?b.stars-a.stars:0)||((sorted==='old'||sorted==='name')?b.id-a.id:a.id-b.id));
}
function navItem(k,label,lead=''){
  const n=list.filter(p=>match(p,k)).length;
  return '<button data-view="'+k+'" class="'+(k===album?'active ':'')+(k[0]==='d'?'dir':'')+'" '+(k===album?'aria-current="page"':'')+'>'+lead+'<b>'+label+'</b><span>'+n+'</span></button>';
}
const label = p => p.file+'，'+(p.stars?p.stars+' 星':'未评分');
// 星级始终占五个位置：实心是已评，空心是未评，窄卡片收成一个星和数字。
const mini = p => '<span class="mini'+(p.stars?'':' none')+'">'+icon('star','on').repeat(p.stars)+icon('star','off').repeat(5-p.stars)+(p.stars?'<i>'+p.stars+'</i>':'')+'</span>';
const dots = p => '<span class="dots" aria-hidden="true">'+[1,2,3,4,5].map(n=>'<i'+(p.stars>=n?' class="on"':'')+'></i>').join('')+'</span>';
const tile = p => '<button class="tile" data-id="'+p.i+'" aria-label="'+label(p)+'"><span class="frame"><img src="'+p.src+'" alt=""><span class="check" title="点击增减选择 · Shift 连选">'+icon('check')+'</span></span><span class="caption"><span>'+p.file+'</span>'+mini(p)+'</span></button>';
const thumb = p => '<button data-id="'+p.i+'" aria-label="'+label(p)+'"><img alt="" src="'+p.src+'">'+dots(p)+'</button>';
const fields = (title,pairs) => '<h4>'+title+'</h4><dl>'+pairs.map(([k,v])=>'<div><dt>'+k+'</dt><dd>'+v+'</dd></div>').join('')+'</dl>';
function info(p){
  return '<h3>照片信息<button id="closeInfo" aria-label="关闭信息" class="iconbtn">'+icon('close')+'</button></h3>'+
    '<img class="preview" src="'+p.src+'" alt="">'+
    '<div class="infoFile"><b>'+p.file+'</b><span>样片</span></div><p class="path">'+pathOf(p)+'</p>'+
    fields('文件',[['拍摄时间',p.date],['分辨率',([5,15,17,20].includes(p.i)?'4000 × 6000':'6000 × 4000')],['文件大小',p.mb.toFixed(1)+' MB']])+
    fields('相机',[['相机','Sony α7 III'],['焦距',[35,50,70,24][p.i%4]+' mm'],['光圈','ƒ/'+[8,5.6,4,2.8][p.i%4]],['快门','1/'+[320,500,250,125][p.i%4]+' s'],['感光度','ISO '+[100,200,400][p.i%3]]])+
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
  $('folderList').innerHTML=folders.slice(0,extra?4:3).map((f,i)=>navItem('d'+i,f)).join('');
  $('title').textContent=names[album]||folders[+album.slice(1)];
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
  return {tile:a.content.firstElementChild, thumb:b.content.firstElementChild, stars:p.stars};
}
function paint(n,p){
  n.tile.querySelector('.mini').outerHTML=mini(p);
  n.thumb.querySelector('.dots').outerHTML=dots(p);
  n.tile.setAttribute('aria-label',label(p));
  n.thumb.setAttribute('aria-label',label(p));
  n.stars=p.stars;
}
function sync(){
  const tiles=$('tiles'), strip=$('strip');
  const have=[...tiles.children].map(el=>el.dataset.id);
  const want=rows.map(p=>String(p.i));
  if(have.length===want.length&&have.every((id,i)=>id===want[i])){
    for(const p of rows)if(nodes.get(p.i).stars!==p.stars)paint(nodes.get(p.i),p);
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
    else if(n.stars!==p.stars)paint(n,p);
  }
  tiles.replaceChildren(...rows.map(p=>nodes.get(p.i).tile));
  strip.replaceChildren(...rows.map(p=>nodes.get(p.i).thumb));
}
function draw(reset=false){
  $('toast').hidden=true;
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
  $('empty').innerHTML='<span class="glyph">'+icon(bin?'bin':'photo')+'</span><strong>'+(bin?'回收站是空的':'没有符合条件的照片')+'</strong><p>'+(bin?'移入回收站的照片会出现在这里，可恢复或彻底删除':'试试其他筛选条件，或导入新的目录')+'</p>'+
    (bin?'':filter!=='-1'?'<button class="secondary" id="clearFilter">清除评分筛选</button>':'<button class="secondary" id="back">返回全部照片</button>');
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
  $('infoButton').setAttribute('aria-pressed',String(!$('infoPanel').hidden));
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
  if(!$('infoPanel').hidden&&shown.info!==p.i){
    shown.info=p.i;
    $('infoPanel').innerHTML=info(p);
    $('infoPanel').scrollTop=0;
  }
  resize();
  if(mode==='grid')document.querySelector('#tiles .current')?.scrollIntoView({block:'nearest',inline:'nearest'});
}
function go(a){
  selection.clear();
  $('layout').classList.remove('open'); album=a; filter='-1'; mode='grid';current=undefined;
  $('infoPanel').hidden=true;draw(true);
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
  history.push({before,kind,saved:items.map(p=>({p,value:p[kind]})),album,filter,mode});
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
function undo(){
  const h=history.pop();
  if(!h){message('没有可撤销的操作');return}
  for(const {p,value} of h.saved)p[h.kind]=value;
  current=h.before;album=h.album;filter=h.filter;mode=h.mode;
  selection.clear();selection.replace(h.saved.map(s=>s.p));
  draw();message('已撤销 · '+(h.saved.length>1?h.saved.length+' 张照片':current.file));
}
function message(value,revert=false){
  clearTimeout(timer);
  const host=mode==='big'?document.querySelector('.lightbox'):$('work');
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
  box.showModal();
  if(ok)$('cancel').focus();
}
function help(){
  const row=(name,keys)=>'<div><span>'+name+'</span><span>'+keys.map(k=>'<kbd>'+k+'</kbd>').join('')+'</span></div>';
  dialog('选片快捷键','<div class="keyList">'+
    row('导入目录',['Ctrl','I'])+row('增减选择',['Ctrl','单击'])+row('连续选择',['Shift','单击'])+row('全选当前结果',['Ctrl','A'])+row('上一张 / 下一张',['←','→'])+row('网格 / 大图',['空格'])+
    row('评星 / 清空',['1 – 5','0'])+row('移入回收站',['Delete'])+row('撤销',['Ctrl','Z'])+
    row('照片信息',['I'])+row('关闭 / 返回',['Esc'])+row('显示本窗口',['?'])+
    '</div><p>单张按 Delete 直接移入回收站，多选时先确认清单。Ctrl+Z 撤销评分或回收，Esc 取消多选。点击已选星级可清空评分。开启「评分后前进」即可连续选片。回收站内评分和 Delete 不生效，可恢复单张或彻底删除。</p><p class="note">这是交互设计稿。仅操作样片，刷新可重置。</p>');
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
    if(h.kind==='stars')return h.saved.every(({p})=>list.includes(p));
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
$('nav').onclick=e=>{const b=e.target.closest('button');if(b)go(b.dataset.view)};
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
$('infoPanel').onclick=e=>{if(e.target.closest('#closeInfo'))$('infoButton').click()};
$('showGrid').onclick=() => view('grid');
$('showFocus').onclick=() => view('big');
$('large').onclick=()=>view('grid');
$('prev').onclick=()=>step(-1); $('nextBtn').onclick=()=>step(1);
function filterByRating(value){
  if(album==='none'||album==='good')album='all';
  selection.clear();filter=value;current=undefined;draw(true);
}
$('empty').onclick=e=>{if(e.target.id==='back')go('all');else if(e.target.id==='clearFilter')filterByRating('-1')};
// A styled select returns focus from the option after change. Release it for photo shortcuts.
$('tools').onchange=({target})=>{
  if(!target.matches('select'))return;
  if(target.contains(document.activeElement)&&document.activeElement!==target)
    target.addEventListener('focus',()=>target.blur(),{once:true});
  else target.blur();
};
$('ratingFilter').onchange=e=>filterByRating(e.target.value);
$('cancelSelection').onclick=cancelSelection;
$('gridView').onclick=e=>{if(selection.many&&!e.target.closest('[data-id]'))cancelSelection()};
$('sortBy').onchange=e=>{sorted=e.target.value;draw()};
$('size').oninput=()=>{
  resize();
  document.querySelector('#tiles .current')?.scrollIntoView({block:'nearest',inline:'nearest'});
};
$('size').onchange=e=>{e.target.blur();update()};
$('import').onclick=importDemo;
$('keys').onclick=help;
$('demo').onclick=()=>dialog('重置样片演示？','<p>恢复初始的 24 张图库样片和 2 张回收站样片，本次模拟操作将被清空。</p>','重置演示',()=>{initial();$('layout').classList.remove('open')});
$('toast').onclick=e=>{if(e.target.id==='undo')undo()};
document.addEventListener('click',e=>{
  const btn=e.target.closest('button');
  if(e.detail&&btn&&!btn.closest('dialog'))btn.blur();
});
setupFrames({
  library:()=>list.filter(p=>!p.trashed).map(p=>({...p,path:pathOf(p)})),
  source:p=>p.src,dialog
});
window.addEventListener('keydown',e=>{
  if(!$('framePage').hidden)return;
  if($('modal').open||e.target.closest(':is(option,select:open)'))return;
  if(e.ctrlKey&&!e.altKey&&!e.shiftKey&&e.key.toLowerCase()==='i'){
    e.preventDefault();
    if(!e.repeat)importDemo();
    return;
  }
  if(e.key==='Escape'){
    if($('layout').classList.contains('open'))sidebar(false);
    else if(selection.many)cancelSelection();
    else if(!$('infoPanel').hidden)$('infoButton').click();
    else view('grid');
    return;
  }
  if(slim()&&$('layout').classList.contains('open'))return;
  if(['SELECT','INPUT','SUMMARY'].includes(e.target.tagName)||e.altKey)return;
  if(e.ctrlKey&&e.key.toLowerCase()==='a'&&!e.shiftKey&&!failed()&&!inBin()){
    e.preventDefault();selection.all(rows,current.i);update();return;
  }
  if(e.ctrlKey||e.metaKey){if(e.key.toLowerCase()==='z'&&!e.shiftKey){e.preventDefault();undo()}return}
  if(e.key==='?'){help();return}
  if(failed()||e.target.closest('button')&&[' ','Enter'].includes(e.key))return;
  if(e.target.closest('button')&&/^[0-5]$|^Delete$/.test(e.key))return;
  if(e.key==='ArrowRight'||e.key==='ArrowLeft'){
    e.preventDefault();step(e.key==='ArrowRight'?1:-1,e);return;
  }
  if(e.repeat)return;
  if(e.key===' '){e.preventDefault();view(mode==='grid'?'big':'grid')}
  else if(e.key.toLowerCase()==='i')$('infoButton').click();
  else if(!inBin()&&e.key==='Delete'&&!e.shiftKey){e.preventDefault();recycle()}
  else if(!inBin()&&/^[0-5]$/.test(e.key))change('stars',Number(e.key));
});
new ResizeObserver(resize).observe($('gridView'));
window.addEventListener('resize',()=>{if(!slim())$('layout').classList.remove('open');resize()});
$('libraryCover').src='photos/p01.jpg';
initial();
})();
