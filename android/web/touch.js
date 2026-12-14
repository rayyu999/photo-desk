'use strict';
function setupTouch({choose,view,step,cancelSelection,selectAll,locked}){
  const $=id=>document.getElementById(id);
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
  return {sync(state){
    bin=state.bin;big=state.big;count=state.count;
    if(bin||big||!count)picking=false;
    $('touchFilter').classList.toggle('on',state.filtered);
    paint();
  }};
}
