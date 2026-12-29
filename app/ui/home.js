'use strict';
// Weighted random sampling without replacement. Every star doubles the weight (5 stars = 32x unrated).
function pickHomePhotos(photos,limit,previous=[],random=Math.random){
  const pool=[];
  // Preserve already-picked eligible photos in place while a scan updates the library.
  const kept=new Map(previous.map((photo,i)=>[photo.id,i-previous.length]));
  for(const photo of photos){
    if(photo.offline||photo.trashed)continue;
    const rank=kept.get(photo.id)??(-Math.log1p(-random()) / 2**(photo.stars||0));
    if(pool.length===limit&&rank>=pool[limit-1].rank)continue;
    let i=pool.length;
    while(i&&rank<pool[i-1].rank)i--;
    pool.splice(i,0,{photo,rank});
    if(pool.length>limit)pool.pop();
  }
  return pool.map(item=>item.photo);
}

function setupHome({locked,busy,go,src,inBin,addFolder,afterEnter}){
  const $=id=>document.getElementById(id);
  const home=$('homePage'),layout=$('layout');
  if(window.photoDeskMac){
    const row=$('homeImport');
    if(row){row.title='导入目录 · ⌘ + I';row.setAttribute('aria-keyshortcuts','Meta+i');const k=row.querySelector('kbd');if(k)k.textContent='⌘ + I'}
    const intro=$('homeIntro');
    if(intro){const p=intro.querySelector('p');if(p)p.textContent='支持本机与已挂载的网络磁盘。原地索引，照片留在原处，评分保存在本机。'}
  }
  const logo=document.querySelector('.brandmark');
  logo.setAttribute('aria-hidden','true');
  $('homeTitle').prepend(logo.cloneNode(true));
  logo.insertAdjacentHTML('afterend','<button id="homeEntry" class="brandHome" title="返回首页" aria-label="返回首页"><span>首页</span></button>');
  $('homeEntry').prepend(logo);
  layout.hidden=true;

  const reel=$('homeReel');
  let summary,covers=[],savedScroll={grid:0,strip:0};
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
  function updateArt(){
    const visible=slides.filter(img=>img.parentElement.offsetWidth);
    if(visible.length)reel.style.setProperty('--ink',visible.filter(img=>img.hidden).length/visible.length);
  }
  new ResizeObserver(updateArt).observe(reel);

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

  function refreshHome(){
    if(!summary||home.hidden)return;
    const {counts,folders,scanning,photos}=summary;
    const welcome=!counts.all&&!folders&&!scanning;
    home.classList.toggle('welcome',welcome);
    $('homeIntro').hidden=!welcome;
    $('homeGallery').hidden=welcome;
    $('homeGallery').disabled=false;
    $('homeSummary').textContent=scanning?(counts.all?counts.all+' 张照片 · 扫描中…':'正在查找照片…'):
      counts.all+' 张照片 · '+counts.none+' 张未评分';
    const queued=$('frameCount').textContent;
    $('homeQueue').textContent=queued?'待导出 '+queued+' 张':'给照片加边框，导出方形图片';
    $('homeImport').disabled=busy();
    $('homeImport').querySelector('small').textContent=folders?'已导入 '+folders+' 个':'';
    $('homeBin').hidden=welcome&&!counts.bin;
    $('homeBin').querySelector('small').textContent=counts.bin?counts.bin+' 张':'空';

    covers=pickHomePhotos(photos,slides.length*2,covers);
    paintCovers();
  }

  function enterWorkspace(restoreScroll=false){
    if(!home.hidden){
      covers=[];
      unavailable.clear();
      home.hidden=true;
      layout.hidden=false;
    }
    if(restoreScroll){
      afterEnter();
      if(savedScroll.grid||savedScroll.strip){
        $('gridView').scrollTop=savedScroll.grid;
        $('strip').scrollLeft=savedScroll.strip;
        afterEnter();
      }
    }
  }

  function showHome(fromFrames=false){
    if(locked())return;
    if(!fromFrames)savedScroll={grid:$('gridView').scrollTop,strip:$('strip').scrollLeft};
    layout.classList.remove('open');
    $('toast').hidden=true;
    layout.hidden=true;
    home.hidden=false;
    refreshHome();
    $('homeTitle').focus({preventScroll:true});
  }

  let framesFromHome=false;
  function frameOrigin(fromHome){
    framesFromHome=fromHome;
    const back=$('frameBack');
    back.title=fromHome?'返回首页 · Esc':'返回选片 · Esc';
    back.lastChild.textContent=fromHome?'返回首页':'返回选片';
  }
  for(const id of ['frameEntry','frameCurrent'])$(id).addEventListener('click',()=>{
    if($('framePage').hidden){
      if(!$('galleryPage').hidden)savedScroll={grid:$('gridView').scrollTop,strip:$('strip').scrollLeft};
      frameOrigin(false);
    }
  },true);
  $('nav').addEventListener('click',()=>{
    if(!$('framePage').hidden)frameOrigin(false);
  },true);
  for(const id of ['import','demo'])$(id).addEventListener('click',()=>{
    if(!$('framePage').hidden)frameOrigin(false);
  },true);
  $('homeFrames').onclick=()=>{
    enterWorkspace(false);
    $('frameEntry').click();
    frameOrigin(true);
  };
  $('frameBack').addEventListener('click',()=>{
    if(framesFromHome){
      frameOrigin(false);
      showHome(true);
    }
  });
  $('homeEntry').onclick=()=>{
    if(locked())return;
    const wasFraming=!$('framePage').hidden;
    const wasSheeting=$('sheetPage')&&!$('sheetPage').hidden;
    if(wasFraming){
      frameOrigin(false);
      $('frameBack').click();
    }
    if(wasSheeting)$('sheetBack')?.click();
    if(home.hidden)showHome(wasFraming||wasSheeting);
  };
  $('homeSettings').onclick=()=>$('settings').click();
  $('homeImport').onclick=addFolder;
  $('homeGallery').onclick=()=>{
    if(inBin()){
      enterWorkspace(false);
      go('all');
    }else{
      enterWorkspace(true);
    }
  };
  $('homeBin').onclick=()=>{
    enterWorkspace(false);
    go('bin');
  };

  window.addEventListener('keydown',e=>{
    if(document.querySelector('dialog[open]'))return;
    if(e.key==='Escape'&&!$('framePage').hidden&&framesFromHome&&!layout.classList.contains('open')){
      e.preventDefault();e.stopImmediatePropagation();$('frameBack').click();
    }
  },true);

  // Close non-destructive dialogs when clicking outside on the backdrop.
  for(const id of ['settingsDialog','frameFolderDialog','framePicker']){
    const dialog=$(id);
    if(!dialog)continue;
    const onBackdrop=e=>{
      if(e.target!==dialog)return false;
      const {left,right,top,bottom}=dialog.getBoundingClientRect();
      return e.clientX<left||e.clientX>=right||e.clientY<top||e.clientY>=bottom;
    };
    let pressedOutside=false;
    dialog.addEventListener('pointerdown',e=>{pressedOutside=onBackdrop(e)});
    dialog.addEventListener('pointercancel',()=>{pressedOutside=false});
    dialog.addEventListener('click',e=>{
      if(pressedOutside&&onBackdrop(e))dialog.close();
      pressedOutside=false;
    });
  }

  return {
    isOpen:()=>!home.hidden,
    enterWorkspace:()=>enterWorkspace(false),
    syncBusy(){if(summary)$('homeImport').disabled=busy()},
    sync(next){
      summary=next;
      refreshHome();
    }
  };
}
