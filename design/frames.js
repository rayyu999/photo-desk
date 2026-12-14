'use strict';
// The framing workspace owns its own queue, filters and focus. Gallery entries
// are snapshots, never modifications to the selection or the library.
function setupFrames({library,source,send}) {
  const $=id=>document.getElementById(id);
  const page=$('framePage'), picker=$('framePicker'), status=$('frameStatus');
  const canvas=$('frameCanvas'), ctx=canvas.getContext('2d');
  const defaults={size:2048,margin:6,border:0,background:'white',borderAt:'photo',format:'jpg'};
  const groups={frameSize:'size',frameBackground:'background',frameBorderAt:'borderAt',frameFormat:'format'};
  const sliders={frameMargin:'margin',frameBorder:'border'};
  const settingsKey='photoDesk.frames.v1';

  function readSettings(){
    const result={...defaults};
    if(!send)return result; // The offline sample gallery resets on reload.
    try{
      const saved=JSON.parse(localStorage.getItem(settingsKey));
      if(!saved)return result;
      for(const [id,field] of Object.entries(groups)){
        const value=saved[field];
        if(typeof value===typeof defaults[field]&&
           Array.from($(id).children).some(b=>b.dataset.value===String(value)))result[field]=value;
      }
      for(const [id,field] of Object.entries(sliders)){
        const value=saved[field],input=$(id);
        if(Number.isInteger(value)&&value>=+input.min&&value<=+input.max)result[field]=value;
      }
    }catch{ /* Missing storage or malformed data leaves the defaults usable. */ }
    return result;
  }
  let settings=readSettings(), queue=[], index=0, preview=null, operation='';
  const current=()=>queue[index];
  const pathKey=p=>p.path.toUpperCase();
  const gap=()=>Math.round(settings.size*settings.margin/100);
  const options=()=>({...settings,border:settings.background==='black'?0:settings.border});
  const raw=p=>!/\.(png|jpeg|jpg|heic|heif|webp)$/i.test(p.file);
  const pressed=(button,yes)=>button.setAttribute('aria-pressed',String(yes));

  const importTitle=$('import').title;
  function enter(){
    if($('modal').open)return;
    $('layout').classList.remove('open');
    $('layout').classList.add('framing');
    $('import').title='导入目录到图库';
    $('frameEntry').setAttribute('aria-current','page');
    $('toast').hidden=true;
    $('galleryPage').hidden=true;
    page.hidden=false;
    $('frameLibrary').focus({preventScroll:true});
    if(current()&&!preview)load();
  }
  function leave(){
    if(page.hidden)return;
    page.hidden=true;
    $('import').title=importTitle;
    $('layout').classList.remove('framing','open');
    $('frameEntry').removeAttribute('aria-current');
    $('galleryPage').hidden=false;
    $('gridView').focus({preventScroll:true});
  }
  $('frameEntry').onclick=enter;
  $('frameBack').onclick=leave;
  $('frameMenu').onclick=()=>$('menu').click();
  // Entering the same album again should return to the preserved selection.
  $('nav').addEventListener('click',e=>{
    if(page.hidden)return;
    const button=e.target.closest('button');
    if(!button)return;
    leave();
    if(button.classList.contains('active')&&!e.target.closest('.manage'))e.stopImmediatePropagation();
  },true);
  for(const id of ['import','demo'])$(id).addEventListener('click',leave,true);
  window.addEventListener('keydown',e=>{
    if(page.hidden||picker.open||status.open||$('modal').open)return;
    if(e.key==='Escape'){
      e.stopImmediatePropagation();
      if($('layout').classList.contains('open'))$('veil').click();
      else leave();
      e.preventDefault();
      return;
    }
    if(e.ctrlKey&&e.key.toLowerCase()==='i'){e.preventDefault();if(!e.repeat)$('frameFiles').click();return}
    if(e.key==='F5')e.preventDefault();
    if(e.ctrlKey||e.metaKey||e.altKey||e.target.closest('input,select,aside'))return;
    if(e.key==='ArrowRight'||e.key==='ArrowLeft'){
      e.preventDefault();select(index+(e.key==='ArrowLeft'?-1:1));
    }
  });

  // Layout uses output pixels, then scales to the preview surface. The long
  // side fills the available square and the short side stays centered.
  function draw(){
    const {size,border,background,borderAt}=options();
    const paper=Math.min(1440,size);
    if(canvas.width!==paper)canvas.width=canvas.height=paper;
    ctx.setTransform(paper/size,0,0,paper/size,0,0);
    ctx.fillStyle=background;ctx.fillRect(0,0,size,size);
    if(!preview||!preview.complete||!preview.naturalWidth)return;
    const width=current().info?.width||preview.naturalWidth, height=current().info?.height||preview.naturalHeight;
    const edge=size-2*(gap()+border),scale=edge/Math.max(width,height);
    const w=Math.max(1,Math.round(width*scale)),h=Math.max(1,Math.round(height*scale));
    const x=Math.floor((size-w)/2),y=Math.floor((size-h)/2);
    if(border){
      ctx.fillStyle='black';
      if(borderAt==='photo')ctx.fillRect(x-border,y-border,w+border*2,h+border*2);
      else ctx.fillRect(0,0,size,size);
      ctx.fillStyle=background;
      if(borderAt==='photo')ctx.fillRect(x,y,w,h);
      else ctx.fillRect(border,border,size-2*border,size-2*border);
    }
    ctx.imageSmoothingQuality='high';
    ctx.drawImage(preview,x,y,w,h);
  }
  function controls(){
    for(const [id,field] of Object.entries(groups)){
      for(const button of $(id).children)pressed(button,String(settings[field])===button.dataset.value);
    }
    for(const [id,field] of Object.entries(sliders)){
      $(id).value=settings[field];
      $(id).style.setProperty('--fill',settings[field]/$(id).max*100+'%');
    }
    $('frameDimensions').textContent=settings.size+' × '+settings.size+' px';
    $('frameMarginText').textContent=settings.margin+'% · '+gap()+' px';
    $('frameBorderText').textContent=settings.border?settings.border+' px':'无';
    $('frameStroke').hidden=settings.background==='black';
    $('frameBorderAt').hidden=!settings.border;
    draw();
  }
  function changeSettings(patch){
    settings=patch?{...settings,...patch}:{...defaults};
    controls();
    if(!send)return;
    try{
      // Store the controls, not the export override that suppresses borders on black.
      if(patch)localStorage.setItem(settingsKey,JSON.stringify(settings));
      else localStorage.removeItem(settingsKey);
    }catch{ /* Keep the session usable if storage is disabled or full. */ }
  }
  for(const [id,field] of Object.entries(groups)){
    $(id).onclick=e=>{
      const value=e.target.closest('button')?.dataset.value;
      if(value)changeSettings({[field]:field==='size'?Number(value):value});
    };
  }
  for(const [id,field] of Object.entries(sliders)){
    $(id).oninput=e=>changeSettings({[field]:+e.target.value});
  }
  $('frameReset').onclick=()=>changeSettings();

  function load(){
    const p=current();
    canvas.hidden=true;
    $('frameLoad').hidden=!p;
    if(!p){
      preview=null;ctx.clearRect(0,0,canvas.width,canvas.height);
      $('frameName').textContent=$('frameName').title=$('framePosition').textContent='';
      return;
    }
    $('frameLoad').textContent='正在加载预览…';
    const image=new Image();
    preview=image;
    image.onload=()=>{
      if(preview!==image)return;
      draw();canvas.hidden=false;$('frameLoad').hidden=true;
    };
    image.onerror=()=>{
      if(preview!==image)return;
      preview=null;$('frameLoad').textContent='无法加载预览，请检查文件并重新添加';
    };
    image.src=source(p,true);
  }
  function select(n){
    if(n<0||n>=queue.length)return;
    const strip=$('frameStrip');
    const prior=strip.querySelector('[aria-pressed=true]');
    if(prior)pressed(prior,false);
    index=n;
    const button=strip.children[n],p=current();
    pressed(button,true);
    if(button.offsetLeft<strip.scrollLeft||button.offsetLeft+button.offsetWidth>strip.scrollLeft+strip.clientWidth)
      strip.scrollLeft=button.offsetLeft-(strip.clientWidth-button.offsetWidth)/2;
    $('frameName').textContent=p.file;
    $('frameName').title=p.path;
    $('framePosition').textContent=(n+1)+' / '+queue.length;
    load();
  }
  function thumbnail(p){
    const button=document.createElement('button'),image=document.createElement('img');
    image.alt='';image.loading='lazy';image.src=source(p,false);
    button.append(image);button.title=p.path;button.setAttribute('aria-label',p.file);
    pressed(button,false);
    return button;
  }
  function render(){
    const n=queue.length;
    $('frameEmpty').hidden=!!n;
    $('frameQueue').hidden=!n;
    $('frameCount').textContent=n||'';
    $('frameExport').disabled=!n;
    $('frameOne').hidden=n<2;
    $('frameExport').querySelector('span').textContent=n>1?'导出全部 '+n+' 张':'导出图片';
    $('frameRaw').hidden=!queue.some(raw);
    $('frameStrip').replaceChildren(...queue.map((p,i)=>{
      const button=thumbnail(p);
      button.onclick=()=>select(i);
      return button;
    }));
    if(n)select(Math.min(index,n-1));
    else {index=0;load()}
  }
  function release(items){
    if(!send)return;
    const ids=items.filter(p=>p.id.startsWith('frame-')).map(p=>p.id);
    if(ids.length)send('removeFrames',{ids});
  }
  function add(items){
    const positions=new Map(queue.map((p,i)=>[pathKey(p),i]));
    const unused=[];
    let first;
    for(const p of items){
      const key=pathKey(p);
      let i=positions.get(key);
      if(i===undefined){
        i=queue.length;positions.set(key,i);queue.push(p);
      }else if(queue[i].id!==p.id||queue[i].version!==p.version){
        unused.push(queue[i]);queue[i]=p;
      }
      if(first==null)first=i;
    }
    release(unused);
    if(first!==undefined){index=first;render()}
  }
  $('frameRemove').onclick=()=>{release(queue.splice(index,1));render()};
  $('frameClear').onclick=()=>{release(queue);queue=[];render()};
  $('frameStrip').onwheel=e=>{
    if(e.deltaY&&!e.shiftKey&&e.currentTarget.scrollWidth>e.currentTarget.clientWidth){
      e.preventDefault();e.currentTarget.scrollLeft+=e.deltaY;
    }
  };

  const chosen=new Map();
  let catalog=[], matches=[];
  $('frameRating').innerHTML=$('ratingFilter').innerHTML;
  function updatePicker(){
    const count=chosen.size;
    $('frameConfirm').disabled=!count;
    $('frameConfirm').textContent=count?'添加 '+count+' 张':'添加所选';
    $('frameSelectAll').disabled=!matches.length;
    $('frameSelectAll').textContent=matches.length&&matches.every(p=>chosen.has(p.id))?'取消全选':'全选当前结果';
  }
  function showMatches(){
    const q=$('frameQuery').value.trim().toLowerCase();
    matches=catalog.filter(p=>p.path.toLowerCase().includes(q)&&PhotoSelection.matches(p.stars,$('frameRating').value));
    const grid=$('frameGrid');
    grid.replaceChildren(...matches.map(p=>{
      const button=thumbnail(p), name=document.createElement('span');
      name.textContent=p.file;
      button.append(name);
      pressed(button,chosen.has(p.id));
      button.onclick=()=>{
        if(chosen.has(p.id))chosen.delete(p.id);else chosen.set(p.id,p);
        pressed(button,chosen.has(p.id));updatePicker();
      };
      return button;
    }));
    if(!matches.length){
      const text=document.createElement('p');
      text.textContent=catalog.length?'没有符合条件的照片':'暂无可用的图库照片，可使用「添加图片」单独选择文件。';
      grid.append(text);
    }
    grid.scrollTop=0;
    updatePicker();
  }
  $('frameLibrary').onclick=()=>{
    catalog=library().filter(p=>!p.offline&&!p.trashed);
    chosen.clear();$('frameQuery').value='';$('frameRating').value='-1';
    showMatches();picker.showModal();
  };
  $('frameQuery').oninput=$('frameRating').onchange=showMatches;
  $('frameSelectAll').onclick=()=>{
    const all=matches.every(p=>chosen.has(p.id));
    matches.forEach((p,i)=>{
      if(all)chosen.delete(p.id);else chosen.set(p.id,p);
      pressed($('frameGrid').children[i],!all);
    });
    updatePicker();
  };
  $('frameCancel').onclick=$('frameDismiss').onclick=()=>picker.close();
  $('frameConfirm').onclick=()=>{add(chosen.values());picker.close()};
  picker.onclose=()=>{chosen.clear();catalog=[];matches=[];$('frameGrid').replaceChildren()};

  function start(action,items){
    operation=action;
    $('frameStatusTitle').textContent=action==='pickFrames'?'添加图片':'导出相框';
    $('frameDetails').textContent=action==='pickFrames'?'请选择图片…':'请选择导出文件夹…';
    $('frameProgress').hidden=false;$('frameProgress').removeAttribute('value');
    $('frameIssues').hidden=true;
    $('frameFinish').disabled=false;$('frameFinish').textContent='停止';
    status.showModal();
    send(action,items?{items:items.map(p=>({id:p.id,version:p.version})),options:options()}:{});
  }
  function finish({added=[],saved=[],issues=[],directory,dismissed,cancelled}){
    const picking=operation==='pickFrames';
    operation='';
    if(added.length)add(added);
    if(dismissed||(picking&&!issues.length&&!cancelled)){status.close();return}
    $('frameStatusTitle').textContent=(cancelled?'已停止 · ':'')+(picking?'已读取 '+added.length:'已导出 '+saved.length)+' 张'+
      (issues.length?'，跳过 '+issues.length+' 项':'');
    $('frameDetails').textContent=saved.length===1?saved[0]:directory||'';
    $('frameProgress').hidden=true;
    $('frameIssues').hidden=!issues.length;
    $('frameIssues').textContent=issues.map(i=>[i.path,i.reason].filter(Boolean).join(' · ')).join('\n');
    $('frameFinish').disabled=false;$('frameFinish').textContent='完成';
    $('frameFinish').focus();
  }
  function stop(){
    if(!operation){status.close();return}
    send('stopFrames');
    $('frameFinish').disabled=true;$('frameFinish').textContent='正在停止…';
  }
  status.oncancel=e=>{e.preventDefault();stop()};
  $('frameFinish').onclick=stop;
  if(send){
    $('frameFiles').onclick=()=>start('pickFrames');
    $('frameOne').onclick=()=>start('exportFrames',[current()]);
    $('frameExport').onclick=()=>start('exportFrames',queue);
    chrome.webview.addEventListener('message',({data:{type,data}})=>{
      if(type==='library'&&chrome.webview.android&&(picker.open||queue.length)){
        // Returning from Android's photo picker can narrow an existing grant.
        // A cached preview must disappear along with its MediaStore entry.
        const available=new Map(data.photos.filter(p=>!p.trashed).map(p=>[p.id,p.version]));
        const revoked=p=>(p.mediaOnly||p.cloud)&&available.get(p.id)!==p.version;
        if(picker.open&&catalog.some(revoked)){
          catalog=catalog.filter(p=>!revoked(p));
          for(const p of chosen.values())if(revoked(p))chosen.delete(p.id);
          showMatches();
        }
        if(queue.some(revoked)){
          const active=current();
          queue=queue.filter(p=>!revoked(p));
          if(queue.includes(active))index=queue.indexOf(active);
          render();
        }
      }else if(type==='frameProgress'){
        $('frameProgress').max=data.total;
        $('frameProgress').value=data.current;
        $('frameDetails').textContent=(operation==='pickFrames'?'已读取 ':'已处理 ')+data.current+' / '+data.total;
      }else if(type==='frameResult')finish(data);
    });
  }else{
    // The offline prototype uses only bundled samples, with no filesystem writes.
    $('frameNote').textContent='交互演示仅使用样片，模拟导出不会写入文件。';
    $('frameFiles').onclick=()=>add([26,27,28,29].map(i=>({
      id:'demo'+i,path:'D:/样片/p'+i+'.jpg',file:'p'+i+'.jpg',src:'photos/p'+i+'.jpg'
    })));
    function simulate(n){
      status.showModal();finish({saved:Array(n).fill('样片演示，未写入文件'),directory:'样片演示，未写入文件'});
      $('frameStatusTitle').textContent='已模拟导出 '+n+' 张';
    }
    $('frameOne').onclick=()=>simulate(1);
    $('frameExport').onclick=()=>simulate(queue.length);
  }
  controls();render();
}
