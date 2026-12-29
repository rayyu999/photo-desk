'use strict';
// The library has one row per identity, including photos shared by a folder and MediaStore.
function pickHomePhotos(photos,limit,previous=[],random=Math.random){
  const imported=[],album=[];
  // Keep eligible photos in order during a scan. New visits start with no previous picks.
  const kept=new Map(previous.map((photo,i)=>[photo.id,i-previous.length]));
  for(const photo of photos){
    if(photo.offline||photo.trashed)continue;
    if(photo.mediaOnly&&imported.length===limit)continue;
    const pool=photo.mediaOnly?album:imported;
    // Exponential keys sample without replacement. Every star doubles the weight.
    const rank=kept.get(photo.id)??(-Math.log1p(-random()) / 2**(photo.stars||0));
    if(pool.length===limit&&rank>=pool[limit-1].rank)continue;
    let i=pool.length;
    while(i&&rank<pool[i-1].rank)i--;
    pool.splice(i,0,{photo,rank});
    if(pool.length>limit)pool.pop();
  }
  return imported.concat(album).slice(0,limit).map(item=>item.photo);
}

function setupTouch({send,icon,choose,view,step,cancelSelection,selectAll,locked,go,src}){
  const $=id=>document.getElementById(id);
  const home=$('homePage'),layout=$('layout');
  const logo=document.querySelector('.brandmark');
  logo.setAttribute('aria-hidden','true');
  $('homeTitle').prepend(logo.cloneNode(true));
  logo.insertAdjacentHTML('afterend','<button id="homeEntry">首页</button>');
  $('homeEntry').prepend(logo);
  layout.hidden=true;

  const reel=$('homeReel');
  let summary,covers=[];
  const unavailable=new Set();
  const slides=Array.from({length:6},()=>{
    const cell=document.createElement('span'),img=new Image();
    img.alt='';img.hidden=true;
    img.onload=()=>{
      img.hidden=false;
      cell.classList.add('loaded');
      updateArt();
    };
    img.onerror=()=>{
      const url=img.getAttribute('src');
      if(!url)return;
      img.removeAttribute('src');
      if(home.hidden)return;
      unavailable.add(url);
      paintCovers();
    };
    cell.append(img);
    reel.append(cell);
    return img;
  });
  // A narrow phone shows four slides, a wider one five, and landscape shows six.
  function updateArt(){
    const visible=slides.filter(img=>img.parentElement.offsetWidth);
    if(visible.length)reel.style.setProperty('--ink',visible.filter(img=>img.hidden).length/visible.length);
  }
  new ResizeObserver(updateArt).observe(reel);
  function refreshHome(){
    if(!summary||home.hidden)return;
    const {access,counts,folders,nasFolders,scanning,photos,albumLabel}=summary;
    const welcome=!counts.all&&!folders&&!scanning&&!['full','partial'].includes(access);
    home.classList.toggle('welcome',welcome);
    $('homeIntro').hidden=!welcome;
    $('homeGallery').hidden=welcome;
    $('homeGallery').disabled=false;
    $('homeSummary').textContent=scanning?'正在查找照片…':
      counts.all+' 张照片 · '+counts.none+' 张未评分';
    const queued=$('frameCount').textContent;
    $('homeQueue').textContent=queued?'待导出 '+queued+' 张':'给照片加边框，导出方形图片';
    const album=$('homeAlbum');
    album.hidden=false;
    album.querySelector('span').textContent=welcome?
      ({denied:'重新授权系统相册',settings:'去设置开启相册权限',error:'重试读取相册'})[access]||'授权系统相册':'系统相册';
    album.querySelector('small').textContent=albumLabel;
    $('homeImport').disabled=scanning;
    $('homeImport').querySelector('small').textContent=folders?'已导入 '+folders+' 个':'';
    $('homeNas').disabled=scanning;
    $('homeNasCount').textContent=nasFolders?'已连 '+nasFolders+' 个':'局域网';
    $('homeBin').hidden=welcome&&!counts.bin;
    $('homeBin').querySelector('small').textContent=counts.bin?counts.bin+' 张':'空';

    // Keep a second row of candidates in reserve, without loading their thumbnails.
    covers=pickHomePhotos(photos,slides.length*2,covers);
    paintCovers();
  }
  function paintCovers(){
    const urls=covers.map(photo=>src(photo)).filter(url=>!unavailable.has(url));
    slides.forEach((img,i)=>{
      const url=urls[i]||null;
      if(img.getAttribute('src')===url)return;
      img.hidden=true;
      img.parentElement.classList.remove('loaded');
      if(url)img.src=url;else img.removeAttribute('src');
    });
    updateArt();
  }
  function enterWorkspace(){
    covers=[];
    unavailable.clear();
    home.hidden=true;
    layout.hidden=false;
  }
  function showHome(){
    if(locked())return;
    layout.classList.remove('open');
    $('toast').hidden=true;
    layout.hidden=true;
    home.hidden=false;
    refreshHome();
    $('homeTitle').focus({preventScroll:true});
  }
  $('homeEntry').onclick=()=>{
    if(!$('framePage').hidden)$('frameBack').click();
    if($('sheetPage')&&!$('sheetPage').hidden)$('sheetBack').click();
    if(home.hidden)showHome();
  };
  $('homeSettings').onclick=()=>$('settings').click();
  $('homeImport').onclick=()=>$('import').click();
  $('homeGallery').onclick=()=>{
    enterWorkspace();
    if(bin||summary.emptyAlbum)go('all');
  };
  $('homeAlbum').onclick=()=>{
    enterWorkspace();
    picking=false;
    go('system');
    if(home.classList.contains('welcome'))$('openAlbum')?.click();
  };
  $('homeBin').onclick=()=>{enterWorkspace();go('bin')};

  // The frame queue is shared. Only the destination of Back depends on its entry point.
  let framesFromHome=false;
  function frameOrigin(fromHome){
    framesFromHome=fromHome;
    const back=$('frameBack');
    back.title=back.lastChild.textContent=fromHome?'返回首页':'返回选片';
  }
  for(const id of ['frameEntry','frameCurrent'])$(id).addEventListener('click',()=>{
    if($('framePage').hidden)frameOrigin(false);
  },true);
  $('homeFrames').onclick=()=>{
    enterWorkspace();
    $('frameEntry').click();
    frameOrigin(true);
  };
  $('frameBack').addEventListener('click',()=>{if(framesFromHome)showHome()});
  window.addEventListener('keydown',e=>{
    if(document.querySelector('dialog[open]'))return;
    if(!home.hidden)e.stopImmediatePropagation();
    else if(e.key==='Escape'&&!$('framePage').hidden&&framesFromHome&&!layout.classList.contains('open')){
      e.preventDefault();e.stopImmediatePropagation();$('frameBack').click();
    }
  },true);

  // Keep this separate from removable SAF directories, even with zero grants.
  $('import').insertAdjacentHTML('afterend',
    '<button id="sidebarNas" aria-haspopup="dialog" aria-controls="nasDialog">'+icon('server')+'连接 NAS<span id="nasCount"></span></button>');
  $('folderList').insertAdjacentHTML('beforebegin',
    '<button id="systemAlbum" data-view="system">'+icon('photo')+'<b>系统相册</b><span></span></button>');
  $('notice').insertAdjacentHTML('beforebegin',
    '<div id="albumScope" hidden><span>仅显示已授权的照片</span><button id="morePhotos">选择更多照片</button></div>');
  $('morePhotos').onclick=()=>send('albumAccess');
  function albumNavigation({access,active,photos,counts,folders,nasFolders=0,scanning}){
    let total=0;
    for(const photo of photos)if(photo.system)total++;
    const entry=$('systemAlbum');
    entry.classList.toggle('active',active);
    entry.setAttribute('aria-current',active?'page':'false');
    const albumLabel=({none:'授权',denied:'未授权',settings:'未授权',error:'重试',
      partial:'已选 '+total+' 张'})[access]||total+' 张';
    entry.querySelector('span').textContent=albumLabel;
    $('sidebarNas').disabled=scanning;
    $('nasCount').textContent=nasFolders?nasFolders+' 个':'';
    summary={access,counts,folders,nasFolders,scanning,photos,albumLabel,emptyAlbum:active&&!total&&counts.all>0};
    refreshHome();
  }
  function albumPage(access,active,empty,total){
    $('albumScope').hidden=!active||access!=='partial'||!total;
    if(!active||!empty)return;
    const [title,note,action]=({
      full:['系统相册里还没有照片','拍照后刷新，或直接导入一个照片目录。','刷新相册'],
      partial:['没有可显示的照片','仅显示已授权的照片。你可以继续选择照片。','选择更多照片'],
      denied:['尚未授权系统相册','可重新允许照片访问，或只导入指定文件夹。','重新授权'],
      settings:['尚未授权系统相册','请在系统设置中允许访问照片，也可只导入指定文件夹。','去设置'],
      error:['系统相册暂时不可用','请检查存储设备和照片权限后重试。','重试']
    })[access]||['浏览系统相册','授权后即可浏览手机照片，无需逐个导入目录。评分保存在本机，照片留在原处。','授权系统相册'];
    $('empty').innerHTML='<span class="glyph">'+icon('photo')+'</span><strong>'+title+'</strong><p>'+note+'</p>'+
      '<button id="openAlbum" class="primary">'+action+'</button><button class="secondary" id="startImport">导入目录</button>';
    $('openAlbum').onclick=()=>send(access==='full'||access==='error'?'refreshAlbum':'albumAccess');
  }
  const header=document.querySelector('.viewTools');
  header.append($('review'));
  const tagBtn=$('tagCurrent');
  document.querySelector('.action').insertBefore(tagBtn,$('mark'));
  tagBtn.insertAdjacentHTML('beforeend','<span>标签</span>');
  const gearBtn=$('gearCurrent');
  document.querySelector('.action').insertBefore(gearBtn,$('mark'));
  gearBtn.insertAdjacentHTML('beforeend','<span>设备</span>');
  const rollBtn=$('rollCurrent');
  if(rollBtn){
    document.querySelector('.action').insertBefore(rollBtn,$('mark'));
    rollBtn.insertAdjacentHTML('beforeend','<span>胶片卷</span>');
  }
  header.insertAdjacentHTML('beforeend',
    '<button id="touchFilter" aria-label="筛选与排序"><svg class="ico"><use href="#filter"/></svg>筛选</button>'+
    '<button id="touchMulti" hidden>多选</button><button id="touchAll" hidden>全选</button>');
  document.querySelector('.heading').insertAdjacentHTML('beforeend','<strong id="touchCount" hidden></strong>');
  document.body.insertAdjacentHTML('beforeend',
    '<dialog id="touchSheet" aria-labelledby="touchLabel"><h3 id="touchLabel">筛选与排序<button id="closeSheet">完成</button></h3></dialog>');
  const sheet=$('touchSheet');
  sheet.append($('tools'),$('advance'));
  $('touchFilter').onclick=()=>sheet.showModal();
  $('closeSheet').onclick=()=>sheet.close();
  // 遮罩和面板内边距的事件目标都是 dialog，只在遮罩上按下并点完后收起。
  function onBackdrop(e){
    if(e.target!==sheet)return false;
    const {left,right,top,bottom}=sheet.getBoundingClientRect();
    return e.clientX<left||e.clientX>=right||e.clientY<top||e.clientY>=bottom;
  }
  let pressedOutside=false;
  sheet.addEventListener('pointerdown',e=>{pressedOutside=onBackdrop(e)});
  sheet.addEventListener('pointercancel',()=>{pressedOutside=false});
  sheet.addEventListener('click',e=>{
    if(pressedOutside&&onBackdrop(e))sheet.close();
    pressedOutside=false;
  });
  $('review').textContent='清空';
  $('review').setAttribute('aria-label','清空回收站');
  $('frameQuery').removeAttribute('autofocus');
  let picking=false, bin=false, big=false, count=0;

  function paint(){
    const active=picking||count>1;
    document.body.classList.toggle('picking',active);
    $('touchMulti').hidden=bin||big||!count;
    $('touchMulti').textContent=active?'取消':'多选';
    $('touchAll').hidden=!active;
    $('touchCount').hidden=!active;
    $('touchCount').textContent='已选 '+count+' 张';
    $('infoButton').hidden=active||!count;
    $('touchFilter').hidden=bin||active;
    $('mark').setAttribute('aria-label',bin?'恢复照片':'移入回收站');
  }
  function end(){
    picking=false;
    cancelSelection();
  }
  $('touchMulti').onclick=()=>{
    if(picking||count>1)end();
    else {picking=true;paint()}
  };
  $('touchAll').onclick=selectAll;
  $('ratingFilter').addEventListener('change',()=>{picking=false},true);
  $('sidebarPanel').addEventListener('click',e=>{
    if(e.target.closest('[data-view],[data-gear]'))picking=false;
  },true);

  const tiles=$('tiles');
  let timer, pressed, start;
  function cancel(){clearTimeout(timer);start=null}
  tiles.addEventListener('pointerdown',e=>{
    cancel();pressed=false;
    const tile=e.target.closest('[data-id]');
    if(!tile||bin||!e.isPrimary||locked())return;
    start=e;
    timer=setTimeout(()=>{
      if(!tile.isConnected||locked())return;
      pressed=true;
      choose(tile.dataset.id,{ctrlKey:picking||count>1});
      picking=true;paint();
    },440);
  });
  tiles.addEventListener('pointermove',e=>{
    if(start&&Math.hypot(start.clientX-e.clientX,start.clientY-e.clientY)>9)cancel();
  });
  for(const event of ['pointerup','pointercancel'])tiles.addEventListener(event,cancel);
  tiles.oncontextmenu=e=>e.preventDefault();
  tiles.onclick=e=>{
    const tile=e.target.closest('[data-id]');
    if(!tile||pressed||locked())return;
    const multi=picking||count>1;
    choose(tile.dataset.id,{ctrlKey:multi});
    if(!multi)view(true);
  };

  const canvas=document.querySelector('.canvas');
  let origin;
  canvas.addEventListener('touchstart',e=>{origin=e.touches.length===1?e.touches[0]:null},{passive:true});
  canvas.addEventListener('touchend',e=>{
    if(!origin||locked())return;
    const dx=e.changedTouches[0].clientX-origin.clientX, dy=e.changedTouches[0].clientY-origin.clientY;
    origin=null;
    if(Math.abs(dx)>45&&Math.abs(dx)>Math.abs(dy)){e.preventDefault();step(dx<0?1:-1)}
    else if(dy < -55){e.preventDefault();view(false)}
  },{passive:false});
  canvas.addEventListener('touchcancel',()=>{origin=null});
  // ---- 局域网 NAS（SMB / WebDAV）发现、连接与目录浏览 ----
  const nasDialog=$('nasDialog');
  const nasEsc=s=>String(s??'').replace(/[&<>"']/g,c=>({'&':'&amp;','<':'&lt;','>':'&gt;','"':'&quot;',"'":'&#39;'}[c]));
  let nasStep=1, nasStep3Origin=1, nasConnecting=false, nasBrowsing=false, nasScanning=false;
  let nasServers=[], nasDevices=[], nasEditing=null, nasPendingDelete=null;
  let nasCurrent={server:null,share:'',path:'',canImport:false};

  function setNasStep(step){
    nasStep=step;
    if(step!==1&&nasScanning)send('nasStopDiscover');
    for(const n of [1,2,3]){
      $('nasView'+n).hidden=n!==step;
      $('nasFoot'+n).hidden=n!==step;
      const item=$('nasStep'+n);
      if(n===step)item.setAttribute('aria-current','step');else item.removeAttribute('aria-current');
    }
    $('nasView'+step).scrollTop=0;
  }
  function setNasProtocol(proto){
    const smb=proto!=='webdav';
    for(const b of $('nasProtocol').children)b.setAttribute('aria-pressed',String(b.dataset.protocol===(smb?'smb':'webdav')));
    $('nasSmbFields').hidden=!smb;
    $('nasDavFields').hidden=smb;
    clearNasError();
  }
  function currentNasProtocol(){
    return $('nasProtocol').querySelector('[aria-pressed=true]')?.dataset.protocol||'smb';
  }
  function clearNasError(){
    $('nasError').hidden=true;$('nasErrorText').textContent='';
    nasDialog.querySelectorAll('[aria-invalid]').forEach(el=>el.removeAttribute('aria-invalid'));
  }
  function showNasError(msg,fieldId){
    $('nasErrorText').textContent=msg;
    $('nasError').hidden=false;
    if(fieldId){
      const f=$(fieldId);
      if(f){f.setAttribute('aria-invalid','true');f.focus({preventScroll:true})}
    }
  }
  function setNasBusy(busy){
    nasConnecting=busy;
    const btn=$('nasConnect');
    btn.disabled=busy;
    btn.textContent=busy?'正在连接…':'连接';
    btn.setAttribute('aria-busy',String(busy));
    nasDialog.querySelectorAll('#nasView2 input, #nasProtocol button').forEach(el=>{
      if(busy)el.disabled=true;
      else el.disabled=(el.id==='nasUser'||el.id==='nasPass')&&$('nasGuest').checked;
    });
  }
  function syncGuestFields(){
    const g=$('nasGuest').checked;
    $('nasUser').disabled=g;$('nasPass').disabled=g;
  }
  function syncHttpHint(){
    $('nasHttpHint').hidden=!/^http:\/\//i.test($('nasUrl').value.trim());
  }
  function renderNasSaved(){
    const list=$('nasSaved');
    $('nasSavedSection').hidden=!nasServers.length;
    list.innerHTML=nasServers.map(s=>{
      const tag=s.protocol==='webdav'?'DAV':'SMB';
      const del=nasPendingDelete===s.id
        ?'<button class="nasConfirmDel" data-nas-confirm="'+nasEsc(s.id)+'">确认删除</button>'
        :'<button class="nasIcon" data-nas-remove="'+nasEsc(s.id)+'" aria-label="删除 '+nasEsc(s.label)+'">'+icon('trash')+'</button>';
      return '<div class="nasItem">'+
        '<button data-nas-open="'+nasEsc(s.id)+'">'+icon('server')+'<b>'+nasEsc(s.label)+'<span class="nasTag">'+tag+'</span></b><small>'+nasEsc(s.address)+'</small></button>'+
        '<button class="nasIcon" data-nas-edit="'+nasEsc(s.id)+'" aria-label="编辑 '+nasEsc(s.label)+'">'+icon('edit')+'</button>'+del+'</div>';
    }).join('');
  }
  function renderNasFound(){
    $('nasSpin').hidden=!nasScanning;
    $('nasRescan').disabled=nasScanning;
    $('nasScanText').textContent=nasScanning?'正在扫描局域网…':
      nasDevices.length?'找到 '+nasDevices.length+' 台设备':'未发现设备，可手动添加';
    $('nasFound').innerHTML=nasDevices.map((d,i)=>{
      const tag=d.protocol==='webdav'?'DAV':'SMB';
      const sub=d.protocol==='webdav'?d.baseUrl:(d.host+' · '+d.port);
      return '<div class="nasItem"><button data-nas-pick="'+i+'">'+icon('server')+
        '<b>'+nasEsc(d.name)+'<span class="nasTag">'+tag+'</span></b><small>'+nasEsc(sub)+'</small></button></div>';
    }).join('');
  }
  function openNasForm(preset={}){
    nasEditing=preset.id?preset:null;
    setNasProtocol(preset.protocol||'smb');
    $('nasHost').value=preset.host||'';
    $('nasPort').value=preset.port||445;
    $('nasGuest').checked=!!preset.guest;
    $('nasUser').value=preset.username||'';
    $('nasPass').value='';
    $('nasPass').placeholder=preset.hasPassword?'已保存密码，留空保持不变':'';
    $('nasUrl').value=preset.baseUrl||'';
    $('nasDavUser').value=preset.username||'';
    $('nasDavPass').value='';
    $('nasDavPass').placeholder=preset.hasPassword?'已保存密码，留空保持不变':'';
    $('nasLabel').value=preset.label||'';
    syncGuestFields();syncHttpHint();clearNasError();setNasBusy(false);
    setNasStep(2);
  }
  function requestNasBrowse(server,share,path){
    nasBrowsing=true;
    nasCurrent={server,share:share||'',path:path||'',canImport:false};
    $('nasServerName').textContent=server.label||server.host;
    $('nasCurrentPath').textContent=server.protocol==='smb'
      ?(share?('\\\\'+server.host+'\\'+share+(path?'\\'+path.replace(/\//g,'\\'):'')):'正在读取共享列表…')
      :(server.baseUrl+(path?'/'+path:''));
    $('nasDirs').innerHTML='';
    $('nasDirEmpty').hidden=false;$('nasDirEmpty').textContent='正在读取目录…';
    $('nasManual').hidden=true;
    $('nasImport').disabled=true;
    send('nasBrowse',{serverId:server.id,share:share||'',path:path||''});
  }
  function renderNasDirs(data){
    nasBrowsing=false;
    const server=data.server||nasCurrent.server;
    const share=data.share||'', path=data.path||'', dirs=data.dirs||[];
    nasCurrent={server,share,path,canImport:!!data.canImport};
    $('nasServerName').textContent=server.label||server.host;
    $('nasCurrentPath').textContent=server.protocol==='smb'
      ?(share?('\\\\'+server.host+'\\'+share+(path?'\\'+path.replace(/\//g,'\\'):'')):'请选择共享文件夹')
      :(server.baseUrl+(path?'/'+path:''));
    const topSmb=server.protocol==='smb'&&!share;
    $('nasDirs').innerHTML=dirs.map((d,i)=>
      '<button class="nasDir" data-nas-dir="'+i+'">'+icon('folder')+'<b>'+nasEsc(d.name)+'</b>'+icon('next')+'</button>'
    ).join('');
    $('nasDirs')._items=dirs;
    $('nasManual').hidden=!topSmb;
    $('nasShare').value='';
    if(!dirs.length){
      $('nasDirEmpty').hidden=false;
      $('nasDirEmpty').textContent=data.shareEnumFailed?'无法自动列出共享，请在下方手动输入共享名。':
        topSmb?'未找到可见的共享文件夹，可手动输入共享名。':'此目录没有子目录，可直接导入。';
    }else $('nasDirEmpty').hidden=true;
    $('nasImport').disabled=!nasCurrent.canImport;
  }
  function openNasDialog(){
    if(locked()||summary?.scanning)return;
    layout.classList.remove('open');
    nasPendingDelete=null;nasDevices=[];nasScanning=true;
    renderNasSaved();renderNasFound();setNasStep(1);
    nasDialog.showModal();
    send('nasOpen');
  }
  function closeNasDialog(){
    send('nasStopDiscover');
    nasConnecting=false;nasBrowsing=false;nasPendingDelete=null;
    if(nasDialog.open)nasDialog.close();
  }
  function nasBack(){
    if(nasConnecting)return;
    if(nasStep===3){
      if(nasCurrent.path){
        const i=nasCurrent.path.lastIndexOf('/');
        requestNasBrowse(nasCurrent.server,nasCurrent.share,i<0?'':nasCurrent.path.slice(0,i));
      }else if(nasCurrent.server?.protocol==='smb'&&nasCurrent.share){
        requestNasBrowse(nasCurrent.server,'','');
      }else{
        setNasStep(nasStep3Origin);
        if(nasStep3Origin===1){nasScanning=true;renderNasFound();send('nasDiscover')}
      }
      return;
    }
    if(nasStep===2){
      setNasStep(1);
      nasScanning=true;renderNasFound();send('nasDiscover');
      return;
    }
    closeNasDialog();
  }
  $('homeNas').onclick=openNasDialog;
  $('sidebarNas').onclick=openNasDialog;
  $('nasClose').onclick=closeNasDialog;
  nasDialog.addEventListener('cancel',e=>{e.preventDefault();nasBack()});
  $('nasRescan').onclick=()=>{nasDevices=[];nasScanning=true;renderNasFound();send('nasDiscover')};
  $('nasAddSmb').onclick=()=>openNasForm({protocol:'smb'});
  $('nasAddDav').onclick=()=>openNasForm({protocol:'webdav'});
  $('nasBack2').onclick=nasBack;
  $('nasUp').onclick=nasBack;
  $('nasProtocol').onclick=e=>{
    const b=e.target.closest('[data-protocol]');
    if(b&&!nasConnecting)setNasProtocol(b.dataset.protocol);
  };
  $('nasGuest').onchange=syncGuestFields;
  $('nasUrl').oninput=syncHttpHint;
  $('nasSaved').onclick=e=>{
    const openBtn=e.target.closest('[data-nas-open]');
    const editBtn=e.target.closest('[data-nas-edit]');
    const remBtn=e.target.closest('[data-nas-remove]');
    const confBtn=e.target.closest('[data-nas-confirm]');
    if(confBtn){
      nasPendingDelete=null;
      send('nasDeleteServer',{id:confBtn.dataset.nasConfirm});
      return;
    }
    if(remBtn){
      nasPendingDelete=remBtn.dataset.nasRemove;
      renderNasSaved();return;
    }
    nasPendingDelete=null;
    if(editBtn){
      const s=nasServers.find(x=>x.id===editBtn.dataset.nasEdit);
      if(s)openNasForm(s);return;
    }
    if(openBtn){
      const s=nasServers.find(x=>x.id===openBtn.dataset.nasOpen);
      if(s){nasStep3Origin=1;setNasStep(3);requestNasBrowse(s,'','')}
    }
  };
  $('nasFound').onclick=e=>{
    const b=e.target.closest('[data-nas-pick]');
    if(!b)return;
    const d=nasDevices[+b.dataset.nasPick];
    if(!d)return;
    openNasForm({protocol:d.protocol,host:d.host,port:d.port,baseUrl:d.baseUrl,label:d.name});
  };
  $('nasConnect').onclick=()=>{
    if(nasConnecting)return;
    clearNasError();
    const protocol=currentNasProtocol();
    const label=$('nasLabel').value.trim();
    let payload={protocol,label};
    if(nasEditing)payload.id=nasEditing.id;
    if(protocol==='smb'){
      const host=$('nasHost').value.trim();
      const port=Number($('nasPort').value.trim()||'445');
      if(!host)return showNasError('请填写 NAS 主机名或 IP','nasHost');
      if(!Number.isInteger(port)||port<1||port>65535)return showNasError('端口号须在 1–65535 之间','nasPort');
      const guest=$('nasGuest').checked;
      const pass=$('nasPass').value;
      payload={...payload,host,port,guest,username:guest?'':$('nasUser').value.trim(),password:guest?'':pass,
        keepPassword:!guest&&!!nasEditing?.hasPassword&&!pass};
    }else{
      const baseUrl=$('nasUrl').value.trim();
      if(!baseUrl)return showNasError('请填写 WebDAV 服务器地址','nasUrl');
      const pass=$('nasDavPass').value;
      payload={...payload,baseUrl,username:$('nasDavUser').value.trim(),password:pass,
        keepPassword:!!nasEditing?.hasPassword&&!pass};
    }
    setNasBusy(true);
    nasStep3Origin=2;
    send('nasSaveAndBrowse',payload);
  };
  $('nasDirs').onclick=e=>{
    const b=e.target.closest('[data-nas-dir]');
    if(!b||nasBrowsing)return;
    const item=($('nasDirs')._items||[])[+b.dataset.nasDir];
    if(item)requestNasBrowse(nasCurrent.server,item.share,item.path);
  };
  $('nasShareGo').onclick=()=>{
    const share=$('nasShare').value.trim().replace(/^[/\\]+|[/\\]+$/g,'');
    if(!share||nasBrowsing)return;
    requestNasBrowse(nasCurrent.server,share,'');
  };
  $('nasImport').onclick=()=>{
    if(!nasCurrent.server||!nasCurrent.canImport||nasBrowsing)return;
    const {server,share,path}=nasCurrent;
    const recursive=$('nasRecursive').checked;
    closeNasDialog();
    send('nasImport',{serverId:server.id,share,path,recursive});
  };
  nasDialog.addEventListener('focusin',e=>{
    if(e.target.matches('input'))e.target.scrollIntoView({block:'nearest'});
  });
  window.visualViewport?.addEventListener('resize',()=>{
    const active=document.activeElement;
    if(nasDialog.open&&active&&nasDialog.contains(active)&&active.matches('input'))
      active.scrollIntoView({block:'nearest'});
  });
  chrome.webview.addEventListener('message',({data:{type,data}})=>{
    if(type==='nasServers'){
      nasServers=Array.isArray(data)?data:[];
      if(nasDialog.open&&nasStep===1)renderNasSaved();
    }else if(type==='nasDiscovered'){
      nasDevices=data.devices||[];
      nasScanning=!!data.scanning;
      if(nasDialog.open&&nasStep===1)renderNasFound();
    }else if(type==='nasBrowseResult'){
      if(!nasDialog.open)return;
      if(data.error){
        if(nasConnecting){
          setNasBusy(false);
          showNasError(data.error,currentNasProtocol()==='smb'?'nasHost':'nasUrl');
        }else{
          nasBrowsing=false;
          $('nasDirs').innerHTML='';
          $('nasDirEmpty').hidden=false;
          $('nasDirEmpty').textContent=data.error;
          $('nasManual').hidden=!(nasCurrent.server?.protocol==='smb'&&!nasCurrent.share);
          $('nasImport').disabled=true;
        }
        return;
      }
      if(nasConnecting){setNasBusy(false);setNasStep(3)}
      renderNasDirs(data);
    }
  });

  window.photoDeskBack=()=>{
    if(locked())return true;
    const open=document.querySelector('dialog[open]');
    if(open){
      if(open.id==='photoMap')window.photoDeskMapBack();
      else if(open.id==='nasDialog')nasBack();
      else if(open.id==='editorDialog')window.photoDeskEditorBack?.();
      else if(open.id==='frameStatus')$('frameFinish').click();
      else open.close();
    }else if(window.photoDeskGearBack?.())return true;
    else if(!home.hidden)return false;
    else if(layout.classList.contains('open'))$('veil').click();
    else if(!$('framePage').hidden)$('frameBack').click();
    else if($('sheetPage')&&!$('sheetPage').hidden)$('sheetBack').click();
    else if(!$('infoPanel').hidden)$('infoButton').click();
    else if(picking||count>1)end();
    else if(big)view(false);
    else if(!$('mapBar').hidden)$('returnMap').click();
    else showHome();
    return true;
  };
  if(!CSS.supports('width:1cqw')){
    new ResizeObserver(([entry])=>{
      const {width,height}=entry.contentRect;
      const style=document.querySelector('.framePaper').style;
      style.width=style.height=Math.floor(.9*Math.min(width,height))+'px';
    }).observe($('frameStage'));
  }
  return {albumNavigation,albumPage,enterWorkspace,sync(state){
    bin=state.bin;big=state.big;count=state.count;
    if(bin||big||!count)picking=false;
    $('touchFilter').classList.toggle('on',state.filtered);
    paint();
  }};
}
