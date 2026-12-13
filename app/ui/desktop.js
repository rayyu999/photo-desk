// Desktop-only controller for the shared Photo Desk markup. The native host
// embeds these files and owns all paths, image decoding and persistent writes.
(() => {
'use strict';
const $ = id => document.getElementById(id);
const icon = id => '<svg class="ico" aria-hidden="true"><use href="#'+id+'"/></svg>';
const esc = text => String(text ?? '').replace(/[&<>"']/g, ch => ({'&':'&amp;','<':'&lt;','>':'&gt;','"':'&quot;',"'":'&#39;'}[ch]));
const send = (action, args = {}) => chrome.webview.postMessage({ action, ...args });
const key = p => ({id:p.id,version:p.version});
const mb = n => (n / 1048576).toFixed(2)+' MB';
const folderName = path => path.split('\\').pop() || path;
const src = (p, large=false) => '/'+(large?'large':'thumb')+'/'+p.id+'/'+p.version;
const image = (p, extra='') => '<img alt="" '+extra+(p.offline?'':' src="'+src(p)+'"')+'>';
const photos = new Map(), history = [], preloaded = new Map();
const albums = {all:'全部照片',none:'未评分',good:'四星及以上',trash:'待删除'};
const icons = {all:'library',none:'unrated',good:'star',trash:'trash'};
let folders=[], rows=[], album='all', filter=-1, sort='new', selected, big=false, auto=false;
let scanning=false, recycling=false, importing=false, pinned=false, pending=0, showHint=true, timer, issues=[];
let sequence=0, detailsKey='', focusedKey='', infoVisible=false;
const inTrash = () => album==='trash';
const current = () => photos.get(selected);
const narrow = () => matchMedia('(max-width:820px)').matches;
const folder = () => folders.find(f=>f.path===album);
const belongs = (p,f) => p.directory.toUpperCase()===f.path.toUpperCase() ||
    f.recursive && p.path.toUpperCase().startsWith(f.prefix);
const byDate = (a,b) => (a.info.date<b.info.date?1:a.info.date>b.info.date?-1:0) || a.id.localeCompare(b.id);
const byName = new Intl.Collator('zh-CN',{numeric:true,sensitivity:'base'});

$('demo').title='刷新图库 · F5';
$('demo').setAttribute('aria-label','刷新图库');
$('libraryCover').hidden=true;
document.querySelector('.canvas').insertAdjacentHTML('beforeend','<span id="largeError" hidden></span>');
$('notice').insertAdjacentHTML('beforebegin','<div id="scan" hidden><span id="progress"></span><button id="resort" hidden></button><button id="details" hidden>查看跳过项</button><button id="stop">停止扫描</button><button id="hideScan" aria-label="收起提示">'+icon('close')+'</button></div>');

function message(text, undoable=false) {
  clearTimeout(timer);
  const toast=$('toast');
  (big?document.querySelector('.lightbox'):$('work')).append(toast);
  toast.innerHTML='<span>'+esc(text)+'</span>'+(undoable?'<button id="undo">撤销</button>':'');
  toast.hidden=false;
  timer=setTimeout(()=>toast.hidden=true,undoable?3200:2600);
}
function dialog(title, body, ok, accept, danger=false) {
  const modal=$('modal');
  if(modal.open)modal.close();
  $('toast').hidden=true;
  modal.innerHTML='<h3 id="dialogTitle">'+esc(title)+'<button class="iconbtn" id="dismiss" aria-label="关闭">'+icon('close')+'</button></h3>'+body+
    '<div class="dialogActions">'+(ok?'<button class="secondary" id="cancel" autofocus>取消</button>':'')+
    '<button id="accept" class="'+(danger?'danger':'primary')+'">'+(ok||'知道了')+'</button></div>';
  $('dismiss').onclick=()=>modal.close();
  if(ok)$('cancel').onclick=()=>modal.close();
  $('accept').onclick=()=>{modal.close();accept?.()};
  modal.showModal();
  if(ok)$('cancel').focus();
}
function problems(title, list) {
  dialog(title,'<div class="issueList">'+list.map(x=>'<div>'+esc(x.path)+'<small>'+esc(x.reason)+'</small></div>').join('')+'</div>');
}
function setFolders(data) {
  folders=data.map(f=>({...f,prefix:f.path.toUpperCase().replace(/\\?$/,'\\')}));
  if(!albums[album]&&!folder()) {album='all';filter=-1}
}
function navigation() {
  const all=Array.from(photos.values()), active=all.filter(p=>!p.marked);
  const counts={all:active.length,trash:all.length-active.length,none:0,good:0};
  for(const p of active) { if(!p.stars)counts.none++; if(p.stars>=4)counts.good++ }
  const nav=(a,label,count,lead,idx)=>'<button data-view="'+(idx==null?a:'d'+idx)+'" title="'+esc(a===label?label:albums[a]||a)+'" '+
    (a===album?'aria-current="page" ':'')+'class="'+(idx!=null?'dir ':'')+(a===album?'active':'')+'">'+
    icon(lead)+'<b>'+esc(label)+'</b><span class="qty">'+count+'</span>'+(idx!=null?'<span title="目录选项" class="manage">···</span>':'')+'</button>';
  $('collection').innerHTML=Object.keys(albums).map(a=>nav(a,albums[a],counts[a],icons[a])).join('');
  $('folderList').innerHTML=folders.map((f,i)=>nav(f.path,folderName(f.path),active.reduce((n,p)=>n+Number(belongs(p,f)),0),'folder',i)).join('');
  $('folders').hidden=!folders.length;
  document.querySelector('.libraryStatus small').textContent=counts.all+' 张';
  const cover=active.find(p=>!p.offline);
  $('libraryCover').hidden=!cover;
  if(cover && $('libraryCover').getAttribute('src')!==src(cover))$('libraryCover').src=src(cover);
}
function header() {
  const sizes=[0,0,0,0,0,0];
  for(const p of rows)sizes[p.stars]++;
  $('title').textContent=albums[album]||folderName(album);
  $('amount').textContent=rows.length+' 张';
  $('left').hidden=inTrash()||album==='none'||!sizes[0];
  $('left').textContent='未评 '+sizes[0];
  $('spread').hidden=!rows.length;
  $('spread').innerHTML=sizes.map((n,s)=>n?'<i class="s'+s+'" style="flex:'+n+'"></i>':'').join('');
  $('spread').title=sizes.map((n,s)=>(s?s+' 星':'未评分')+' '+n+' 张').join('，');
  $('spread').setAttribute('aria-label',$('spread').title);
  $('tools').hidden=big&&!inTrash();
  $('filterBox').hidden=inTrash()||album==='none'||album==='good';
  $('ratingFilter').value=filter;
  $('sizeBox').hidden=big||inTrash();
  $('review').hidden=!inTrash();
  $('review').disabled=!rows.length||scanning||recycling;
  $('review').textContent='移入回收站 ('+rows.length+')';
  $('notice').hidden=!inTrash()||!rows.length;
  $('noticeText').textContent='共 '+rows.length+' 张，合计 '+mb(rows.reduce((n,p)=>n+p.bytes,0))+'。请确认原图路径，误选的照片可在下方恢复。';
  $('showGrid').setAttribute('aria-pressed',!big);
  $('showFocus').setAttribute('aria-pressed',big);
  $('showFocus').disabled=$('infoButton').disabled=!rows.length;
  $('demo').disabled=$('import').disabled=scanning||recycling;
}
function results() {
  const dir=folder();
  const matches=Array.from(photos.values()).filter(p=>{
    if(inTrash())return p.marked;
    if(p.marked||album==='none'&&p.stars||album==='good'&&p.stars<4||dir&&!belongs(p,dir))return false;
    return filter<0||(filter===0?!p.stars:p.stars>=filter);
  });
  if(pinned){
    const rank=new Map(rows.map((p,i)=>[p.id,i]));
    pending+=matches.reduce((n,p)=>n+Number(!rank.has(p.id)),0);
    return matches.sort((a,b)=>(rank.get(a.id)??Infinity)-(rank.get(b.id)??Infinity));
  }
  return matches.sort((a,b)=>sort==='name'?byName.compare(a.file,b.file)||byDate(a,b):
      sort==='rate'?b.stars-a.stars||byDate(a,b):sort==='old'?byDate(b,a):byDate(a,b));
}
function draw(reset=false,follow=true) {
  const previous=rows.findIndex(p=>p.id===selected);
  rows=results();
  if(importing&&!pinned)selected=rows[0]?.id;
  else if(!rows.some(p=>p.id===selected))selected=rows[Math.max(0,Math.min(previous,rows.length-1))]?.id;
  if(!rows.length){big=false;infoVisible=false}
  navigation();header();
  $('controls').hidden=!rows.length;
  $('gridView').hidden=big||!rows.length;
  $('bigView').hidden=!big||!rows.length;
  $('empty').hidden=!!rows.length;
  if(!rows.length){
    const fresh=!folders.length;
    const title=scanning?'正在查找照片…':fresh?'导入第一个照片目录':inTrash()?'没有待删除的照片':'没有符合条件的照片';
    const note=scanning?'发现照片后就可以开始选片。':fresh?'支持本机 JPEG 和 PNG。照片保留在原目录，评分只存到本机图库。':
      inTrash()?'按 Delete 标记后，可以在这里逐张复核。':'试试其他评分条件，或导入新的目录。';
    $('empty').innerHTML='<span class="glyph">'+icon(fresh?'addAlbum':inTrash()?'trash':'photo')+'</span><strong>'+title+'</strong><p>'+note+'</p>'+
      (scanning?'':fresh||album==='all'&&filter<0?'<button class="primary" id="startImport">'+icon('folder')+'导入目录</button>':'<button class="secondary" id="back">返回全部照片</button>');
  }
  if(reset)$('gridView').scrollTop=0;
  $('resort').hidden=!pending;
  $('resort').textContent='新增 '+pending+' 张，重新排序';
  update(follow);
}
function go(a) {
  album=a;filter=-1;big=false;infoVisible=false;selected=undefined;rows=[];pinned=false;pending=0;
  $('layout').classList.remove('open');$('toast').hidden=true;
  draw(true);
}

// Virtualize both axes independently. Only visible items and a small margin
// receive image URLs, and unchanged nodes survive selection and scan updates.
function stars(n) {
  return '<span class="mini'+(!n?' none':'')+'">'+[1,2,3,4,5].map(i=>'<svg class="ico '+(n>=i?'on':'off')+'"><use href="#star"/></svg>').join('')+
    (n?'<i>'+n+'</i>':'')+'</span>';
}
const dots=n=>'<span class="dots">'+[1,2,3,4,5].map(i=>'<i class="'+(i<=n?'on':'')+'"></i>').join('')+'</span>';
const ratingLabel=p=>p.file+'，'+(p.stars?p.stars+' 星':'未评分');
function build(p,film) {
  const el=document.createElement('button');
  el.dataset.id=p.id;
  el.dataset.stamp=p.version+p.offline;
  el.dataset.stars=p.stars;
  el.setAttribute('aria-label',ratingLabel(p));
  el.title=p.path+(p.offline?' · 文件离线':'');
  if(film){
    el.innerHTML=image(p)+dots(p.stars);
  }else{
    el.className='tile';
    el.innerHTML='<span class="frame">'+image(p)+'<span class="missing" '+(p.offline?'':'hidden')+'>文件离线</span><span class="check">'+icon('check')+'</span></span>'+
      '<span class="caption"><span>'+esc(p.file)+'</span>'+stars(p.stars)+'</span>';
    el.querySelector('img').onerror=()=>{const label=el.querySelector('.missing');label.hidden=false;label.textContent='无法读取，请刷新'};
  }
  return el;
}
function render(follow=false) {
  const box=big?$('strip'):$('tiles'), scroll=big?box:$('gridView');
  if(!rows.length||!box.clientWidth) {box.replaceChildren();return}
  const gap=innerWidth<=610?12:innerWidth<=820?14:innerWidth<=1220?16:20;
  const unit=(innerWidth<610?155:innerWidth<=820?212:innerWidth<1060?222:253)*(.65+Number($('size').value)*.008);
  const cols=big?1:Math.max(1,Math.min(9,Math.round((box.clientWidth+gap)/(unit+gap)),Math.floor((box.clientWidth+gap)/165)));
  const width=big?84:(box.clientWidth-(cols-1)*gap)/cols;
  const step=big?94:width*2/3+36+gap;
  const at=rows.findIndex(p=>p.id===selected);
  const total=Math.ceil(rows.length/cols)*step;
  if(big)box.style.setProperty('--extent',total+'px');else box.style.height=(total-gap)+'px';
  if(follow&&at>=0){
    const position=Math.floor(at/cols)*step;
    if(big)scroll.scrollLeft=position+47-box.clientWidth/2;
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
    if(!node||node.dataset.stamp!==p.version+p.offline){
      node?.remove();node=build(p,big);box.append(node);
    }else if(+node.dataset.stars!==p.stars){
      node.dataset.stars=p.stars;
      node.setAttribute('aria-label',ratingLabel(p));
      node.querySelector(big?'.dots':'.mini').outerHTML=big?dots(p.stars):stars(p.stars);
    }
    node.style.left=(big?i*step+4:(i%cols)*(width+gap))+'px';
    if(!big){node.style.top=Math.floor(i/cols)*step+'px';node.style.width=width+'px'}
    node.classList.toggle('selected',p.id===selected);node.setAttribute('aria-pressed',p.id===selected);
    old.delete(p.id);
  }
  old.forEach(node=>node.remove());
}
function info(p){
  const meta=p.info;
  const group=(name,pairs)=>'<h4>'+name+'</h4><dl>'+pairs.map(([k,v])=>'<div><dt>'+k+'</dt><dd>'+esc(v||'—')+'</dd></div>').join('')+'</dl>';
  return '<h3>照片信息<button id="closeInfo" class="iconbtn" aria-label="关闭信息">'+icon('close')+'</button></h3>'+image(p,'class="preview"')+
    '<div class="infoFile"><b>'+esc(p.file)+'</b><span>'+(p.offline?'离线':'本机')+'</span></div><p class="path">'+esc(p.path)+'</p>'+
    group('文件',[[meta.fromExif?'拍摄时间':'修改时间',meta.date],['分辨率',meta.width+' × '+meta.height],['文件大小',mb(p.bytes)]])+
    group('相机',[['机型',meta.camera],['镜头',meta.lens]]);
}
function lightbox(p) {
  const at=rows.findIndex(q=>q.id===p.id);
  $('prev').disabled=at===0;$('nextBtn').disabled=at===rows.length-1;
  $('pos').textContent=(at+1)+' / '+rows.length;$('hint').hidden=!showHint;
  const tag=p.version+p.offline;
  if(focusedKey===tag)return;
  focusedKey=tag;
  const large=$('large'), problem=$('largeError');
  problem.hidden=!p.offline;
  problem.textContent='文件离线，请检查目录后刷新。';
  if(p.offline){large.removeAttribute('src');return}
  const load=q=>{
    if(!preloaded.has(q.version)){
      const im=new Image();im.src=src(q,true);preloaded.set(q.version,im);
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
    if(request===sequence&&focusedKey===tag){problem.hidden=false;problem.textContent='无法加载照片，请刷新图库。';large.removeAttribute('src')}
  });
}
function update(follow=true) {
  $('infoPanel').hidden=!infoVisible;$('infoButton').setAttribute('aria-pressed',infoVisible);
  $('size').style.setProperty('--fill',$('size').value+'%');
  const p=current();
  if(!big||!p){sequence++;focusedKey='';preloaded.clear();$('large').removeAttribute('src')}
  if(!p){$('strip').replaceChildren();$('tiles').replaceChildren();return}
  if($('small').getAttribute('src')!==src(p)||p.offline){
    $('small').removeAttribute('src');
    if(!p.offline)$('small').src=src(p);
  }
  $('name').textContent=p.file;$('name').title=p.path;
  $('folderName').textContent=p.offline?'文件离线':folderName(p.directory);
  $('takenAt').textContent=p.info.date.slice(0,16);
  $('advance').hidden=$('rating').hidden=inTrash();
  $('advance').setAttribute('aria-checked',auto);
  $('rating').innerHTML=[1,2,3,4,5].map(n=>'<button class="'+(n<=p.stars?'lit':'')+'" data-rate="'+n+'" '+(p.offline?'disabled':'')+' title="'+(n===p.stars?'清空评分':n+' 星')+'">'+icon('star')+'</button>').join('')+'<kbd>1 – 5</kbd>';
  $('mark').classList.toggle('restore',inTrash());
  $('mark').innerHTML=inTrash()?icon('restore')+'<span>恢复照片</span>':icon('trash')+'<span>标为待删除</span><kbd>Delete</kbd>';
  $('mark').title=inTrash()?'恢复照片':'标为待删除';$('mark').disabled=!inTrash()&&p.offline;
  if(infoVisible && detailsKey!==p.version+p.offline){
    $('infoPanel').innerHTML=info(p);detailsKey=p.version+p.offline;$('infoPanel').scrollTop=0;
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
function choose(id) {
  if(!photos.has(id))return;
  lockOrder();selected=id;if(big)showHint=false;update();
}
function step(n) {
  const next=rows[rows.findIndex(p=>p.id===selected)+n];
  if(next)choose(next.id);
}
function edit(field,value) {
  const p=current();
  if(!p||recycling||p.offline&&value!==false)return;
  if(p[field]===value){if(field==='stars'&&auto)step(1);return}
  lockOrder();
  const next=rows[rows.findIndex(q=>q.id===selected)+1];
  history.push({...key(p),field,value:p[field],album,filter,big});
  send('edit',{...key(p),[field]:value});
  p[field]=value;
  if(field==='stars'&&auto&&next)selected=next.id;
  if(big)showHint=false;
  draw();
  if(field==='marked')message(value?'已标为待删除，原图未改动':'已恢复到图库',true);
  else if(auto||p.id!==selected)message(p.file+(value?' 已评 '+value+' 星':' 已清空评分'),true);
}
function undo() {
  const h=history.pop();
  if(!h)return message('没有可撤销的操作');
  const p=photos.get(h.id);
  if(p?.version!==h.version||p.offline)return message('照片已变化或离线，无法撤销');
  send('edit',{...key(p),[h.field]:h.value});
  p[h.field]=h.value;
  album=h.album;filter=h.filter;big=h.big;selected=p.id;
  draw();message('已撤销 · '+p.file);
}
function sidebar(open) {
  $('layout').classList.toggle('open',narrow()&&open);
  if(!narrow())$('layout').classList.toggle('collapsed',!open);
  render(true);
}
function addFolder() {
  if(scanning||recycling)return message('请等待当前任务完成');
  if(narrow())sidebar(false);
  send('choose');
}
function importFolder(path) {
  dialog('导入目录','<p>仅建立本机索引，照片保留在原位置。</p><div class="importFolder">'+icon('folder')+
    '<div><b>'+esc(folderName(path))+'</b><small>'+esc(path)+'</small></div></div>'+
    '<label class="checkRow"><input type="checkbox" id="recursive" checked><span>包含子目录<small>支持 JPG、JPEG、PNG，自动跳过已收录的照片。</small></span></label>'+
    '<p class="note">评分保存在本机，随时可以停止扫描。</p>','导入目录',()=>send('import',{recursive:$('recursive').checked}));
}
function manage(root){
  if(scanning)return message('请先停止扫描或等待扫描完成');
  dialog('从图库移除目录？','<p class="path">'+esc(root.path)+'</p><p class="note">只解除目录关联，保留本机评分和磁盘原图。其他目录中的照片仍可查看。</p>',
    '移除目录',()=>send('detach',{path:root.path}));
}
function review(){
  if(!inTrash()||!rows.length||scanning||recycling)return;
  const target=rows.map(key);
  const dirs=new Set(rows.map(p=>p.directory.toUpperCase())).size;
  const total=rows.reduce((sum,p)=>sum+p.bytes,0);
  dialog('移入系统回收站？','<div class="stats"><div><b>'+rows.length+'</b><span>张照片</span></div><div><b>'+mb(total).split(' ')[0]+
    '</b><span>MB 合计</span></div><div><b>'+dirs+'</b><span>个文件夹</span></div></div>'+
    '<p>请核对原图路径。确认后将处理以下磁盘文件。</p><div class="reviewList">'+
    rows.map(p=>'<div class="reviewItem">'+image(p,'loading="lazy"')+'<div><b>'+esc(p.file)+'</b><small>'+esc(p.path)+'</small></div><span class="size">'+(p.offline?'离线，跳过':mb(p.bytes))+'</span></div>').join('')+
    '</div><p class="note">'+icon('info')+'已回收的文件只能从 Windows 回收站还原。文件已变化、离线或无法回收时会跳过。</p>',
    '确认移入回收站',()=>{
      recycling=true;$('layout').inert=true;
      message('正在逐张核对并移入回收站…');clearTimeout(timer);
      send('recycle',{items:target});
    },true);
}
function help(){
  const keys=[['导入目录','Ctrl + I'],['上一张 / 下一张','← →'],['网格 / 大图','空格'],['评分 / 清空','1 – 5 / 0'],['标为待删除','Delete'],['撤销','Ctrl + Z'],['照片信息','I'],['刷新图库','F5'],['关闭 / 返回','Esc']];
  dialog('选片快捷键','<div class="keyList">'+keys.map(([name,k])=>'<div><span>'+name+'</span><kbd>'+k+'</kbd></div>').join('')+
    '</div><p class="note">再次点击已选星级可以清空评分。打开「评分后前进」可连续选片。右键点击目录可移除关联。</p>');
}
function reorder(){
  pinned=false;pending=0;
  if(!scanning&&!issues.length)$('scan').hidden=true;
  draw();
}
chrome.webview.addEventListener('message',({data:{type,data}})=>{
  switch(type) {
    case 'library':
      photos.clear();history.length=0;
      setFolders(data.folders);data.photos.forEach(p=>photos.set(p.id,p));draw();break;
    case 'chosen': importFolder(data);break;
    case 'scanning':
      scanning=true;importing=data.imported;setFolders(data.folders);issues=[];
      $('scan').hidden=$('stop').hidden=false;$('details').hidden=$('hideScan').hidden=true;
      $('progress').textContent='扫描中 · '+data.path;
      if(data.imported){
        go(data.path);$('folders').open=true;
        document.activeElement?.blur();
      }else draw(false,false);
      break;
    case 'batch':
      data.photos.forEach(p=>photos.set(p.id,p));
      if(data.count!=null)$('progress').textContent='扫描中 · 已找到 '+data.count+' 张 · 跳过 '+(data.skipped+data.unsupported)+' 项';
      if(data.photos.length)draw(false,false);
      break;
    case 'done':
      scanning=false;importing=false;issues=data.issues;
      $('stop').hidden=true;$('hideScan').hidden=false;$('details').hidden=!issues.length;
      $('progress').textContent=(data.cancelled?'已停止扫描':'扫描完成')+' · 收录 '+photos.size+' 张 · 不支持 '+data.unsupported+' 项 · 异常 '+data.skipped+' 项'+
        (data.invalidated?' · 文件变化，已撤销 '+data.invalidated+' 个待删标记':'');
      draw(false,false);
      if(!issues.length&&!pending&&!data.invalidated)setTimeout(()=>{if(!scanning&&!issues.length&&!pending)$('scan').hidden=true},3500);
      break;
    case 'error':
    case 'recycled':
      recycling=false;$('layout').inert=false;$('toast').hidden=true;header();
      if(type==='error')dialog('操作未完成','<p class="path">'+esc(data)+'</p><p>请检查目录并刷新图库。</p>');
      else if(data.issues.length)problems('已回收 '+data.count+' 张，跳过 '+data.issues.length+' 张',data.issues);
      else message('已将 '+data.count+' 张照片移入系统回收站');
      break;
    case 'message': message(data);break;
  }
});
$('nav').onclick=e=>{
  const b=e.target.closest('button');
  if(!b)return;
  const dest=b.dataset.view;
  const root=dest.startsWith('d')?folders[Number(dest.slice(1))]:null;
  if(root&&e.target.closest('.manage'))manage(root);else go(root?.path||dest);
};
$('folderList').oncontextmenu=e=>{e.preventDefault();const btn=e.target.closest('button');if(btn)manage(folders[+btn.dataset.view.slice(1)])};
$('import').onclick=addFolder;
$('keys').onclick=help;
$('demo').onclick=()=>send('refresh');
$('menu').onclick=()=>sidebar(true);
$('fold').onclick=$('veil').onclick=()=>sidebar(false);
$('showGrid').onclick=()=>view(false);
$('showFocus').onclick=()=>view(true);
$('large').onclick=()=>view(false);
$('prev').onclick=()=>step(-1);
$('nextBtn').onclick=()=>step(1);
$('infoButton').onclick=()=>{infoVisible=!infoVisible;update()};
$('infoPanel').onclick=e=>{if(e.target.closest('#closeInfo'))$('infoButton').click()};
$('filterBox').onchange=e=>{filter=+e.target.value;selected=undefined;e.target.blur();reorder()};
$('sortBy').onchange=e=>{sort=e.target.value;e.target.blur();reorder()};
$('size').oninput=()=>{$('size').style.setProperty('--fill',$('size').value+'%');render(true)};
$('size').onchange=e=>e.target.blur();
$('tiles').onclick=$('strip').onclick=e=>{
  const b=e.target.closest('[data-id]');if(!b)return;
  choose(b.dataset.id);if(e.detail===2&&!big)view(true);
};
$('strip').onwheel=e=>{if(e.deltaY&&!e.shiftKey){e.preventDefault();$('strip').scrollLeft+=e.deltaY}};
$('gridView').onscroll=$('strip').onscroll=e=>{if(!e.target.hidden){lockOrder();render()}};
$('rating').onclick=e=>{
  const b=e.target.closest('[data-rate]');if(!b)return;
  const n=+b.dataset.rate;edit('stars',n===current().stars?0:n);
};
$('advance').onclick=()=>{auto=!auto;update();message(auto?'评分后自动前进':'评分后停留在当前照片')};
$('mark').onclick=()=>edit('marked',!inTrash());
$('review').onclick=review;
$('empty').onclick=e=>{if(e.target.closest('#startImport'))addFolder();else if(e.target.closest('#back'))go('all')};
$('toast').onclick=e=>{if(e.target.id==='undo')undo()};
$('stop').onclick=()=>send('stop');
$('resort').onclick=reorder;
$('details').onclick=()=>problems('已跳过的项目（每个目录最多显示 100 项）',issues);
$('hideScan').onclick=()=>{$('scan').hidden=true};
document.addEventListener('click',e=>{
  const btn=e.target.closest('button');
  if(btn&&e.detail&&!btn.closest('dialog'))btn.blur();
},true);
window.addEventListener('keydown',e=>{
  if(recycling||$('modal').open)return;
  if(e.key==='Escape'){
    if($('layout').classList.contains('open'))sidebar(false);
    else if(infoVisible)$('infoButton').click();else if(big)view(false);
    return;
  }
  if(e.ctrlKey&&e.key.toLowerCase()==='i'){e.preventDefault();if(!e.repeat)addFolder();return}
  if(e.key==='F5'){e.preventDefault();if(!scanning&&!e.repeat)send('refresh');return}
  if(e.altKey||e.metaKey||e.target.closest('select,input,summary')||narrow()&&$('layout').classList.contains('open'))return;
  if(e.ctrlKey){if(e.key.toLowerCase()==='z'&&!e.shiftKey){e.preventDefault();undo()}return}
  if(e.key==='?'){help();return}
  if(!current()||e.target.closest('button'))return;
  if(e.key==='ArrowRight'||e.key==='ArrowLeft'){e.preventDefault();step(e.key==='ArrowRight'?1:-1);return}
  if(e.repeat)return;
  if(e.key===' '){e.preventDefault();view(!big)}
  else if(e.key.toLowerCase()==='i')$('infoButton').click();
  else if(!inTrash()&&e.key==='Delete'&&!e.shiftKey){e.preventDefault();edit('marked',true)}
  else if(!inTrash()&&/^[0-5]$/.test(e.key))edit('stars',+e.key);
});
new ResizeObserver(()=>render()).observe($('work'));
window.addEventListener('resize',()=>{if(!narrow())$('layout').classList.remove('open');render()});
send('ready');
})();
