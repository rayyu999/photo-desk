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
    const {access,counts,folders,scanning,photos,albumLabel}=summary;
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
  $('folderList').insertAdjacentHTML('beforebegin',
    '<button id="systemAlbum" data-view="system">'+icon('photo')+'<b>系统相册</b><span></span></button>');
  $('notice').insertAdjacentHTML('beforebegin',
    '<div id="albumScope" hidden><span>仅显示已授权的照片</span><button id="morePhotos">选择更多照片</button></div>');
  $('morePhotos').onclick=()=>send('albumAccess');
  function albumNavigation({access,active,photos,counts,folders,scanning}){
    let total=0;
    for(const photo of photos)if(photo.system)total++;
    const entry=$('systemAlbum');
    entry.classList.toggle('active',active);
    entry.setAttribute('aria-current',active?'page':'false');
    const albumLabel=({none:'授权',denied:'未授权',settings:'未授权',error:'重试',
      partial:'已选 '+total+' 张'})[access]||total+' 张';
    entry.querySelector('span').textContent=albumLabel;
    summary={access,counts,folders,scanning,photos,albumLabel,emptyAlbum:active&&!total&&counts.all>0};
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
    if(e.target.closest('[data-view]'))picking=false;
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
  window.photoDeskBack=()=>{
    if(locked())return true;
    const open=document.querySelector('dialog[open]');
    if(open){
      if(open.id==='frameStatus')$('frameFinish').click();else open.close();
    }else if(!home.hidden)return false;
    else if(layout.classList.contains('open'))$('veil').click();
    else if(!$('framePage').hidden)$('frameBack').click();
    else if(!$('infoPanel').hidden)$('infoButton').click();
    else if(picking||count>1)end();
    else if(big)view(false);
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
