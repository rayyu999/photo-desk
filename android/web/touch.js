'use strict';
function setupTouch({send,icon,choose,view,step,cancelSelection,selectAll,locked,go}){
  const $=id=>document.getElementById(id);
  // Keep this separate from removable SAF directories, even with zero grants.
  $('folderList').insertAdjacentHTML('beforebegin',
    '<button id="systemAlbum" data-view="system">'+icon('photo')+'<b>系统相册</b><span></span></button>');
  $('notice').insertAdjacentHTML('beforebegin',
    '<div id="albumScope" hidden><span>仅显示已授权的照片</span><button id="morePhotos">选择更多照片</button></div>');
  $('morePhotos').onclick=()=>send('albumAccess');
  setupBaidu({send,icon,go,locked});
  function albumNavigation(access,active,total){
    const entry=$('systemAlbum');
    entry.classList.toggle('active',active);
    entry.setAttribute('aria-current',active?'page':'false');
    entry.querySelector('span').textContent=({none:'授权',denied:'未授权',settings:'未授权',error:'重试',
      partial:'已选 '+total+' 张'})[access]||String(total);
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
    }else if($('layout').classList.contains('open'))$('veil').click();
    else if(!$('framePage').hidden)$('frameBack').click();
    else if(!$('infoPanel').hidden)$('infoButton').click();
    else if(picking||count>1)end();
    else if(big)view(false);
    else return false;
    return true;
  };
  if(!CSS.supports('width:1cqw')){
    new ResizeObserver(([entry])=>{
      const {width,height}=entry.contentRect;
      const style=document.querySelector('.framePaper').style;
      style.width=style.height=Math.floor(.9*Math.min(width,height))+'px';
    }).observe($('frameStage'));
  }
  return {albumNavigation,albumPage,sync(state){
    $('mark').hidden=state.cloud;
    $('cloudReadOnly').hidden=!state.cloud;
    bin=state.bin;big=state.big;count=state.count;
    if(bin||big||!count)picking=false;
    $('touchFilter').classList.toggle('on',state.filtered);
    paint();
  }};
}
