'use strict';
// The framing workspace owns its own queue, filters and focus. Gallery entries
// are snapshots, never modifications to the selection or the library.
function setupFrames({library,source,send,getCurrent}) {
  const $=id=>document.getElementById(id);
  const page=$('framePage'), picker=$('framePicker'), status=$('frameStatus');
  if(window.photoDeskMac&&$('frameFiles'))$('frameFiles').title='单独选择文件，不加入图库 · ⌘ + I';
  const canvas=$('frameCanvas'), ctx=canvas.getContext('2d');
  const paperBox=document.querySelector('.framePaper');
  const filmStockSel=$('frameFilmStock'), filmFallbackSel=$('frameFilmFallback');
  const filmStartInput=$('frameFilmStart'), filmNotchInput=$('frameFilmNotch');
  const defaults={
    frameMode:'classic',filmStock:'auto',filmFallback:'kodak-portra-400',
    filmMount:'mounted',filmNumbers:'auto',filmStart:14,filmNotch:false,
    size:2048,margin:6,border:0,background:'white',borderAt:'photo',format:'jpg'
  };
  const groups={
    frameMode:'frameMode',frameFilmMount:'filmMount',frameFilmNumbers:'filmNumbers',
    frameSize:'size',frameBackground:'background',frameBorderAt:'borderAt',frameFormat:'format'
  };
  const sliders={frameMargin:'margin',frameBorder:'border'};
  const settingsKey='photoDesk.frames.v1';

  function populateFilmSelects(){
    const stocks=window.PhotoFilm?.STOCKS||[];
    const groupHtml=()=>{
      const sections=[
        ['135 / 35mm 胶片',stocks.filter(s=>s.format==='135')],
        ['120 中画幅胶片',stocks.filter(s=>s.format==='120')],
        ['暗房片门',stocks.filter(s=>s.format==='darkroom')]
      ];
      return sections.map(([label,arr])=>arr.length?
        '<optgroup label="'+label+'">'+arr.map(s=>'<option value="'+s.id+'">'+s.name+'</option>').join('')+'</optgroup>':''
      ).join('');
    };
    const opts=groupHtml();
    if(filmStockSel)filmStockSel.innerHTML='<option value="auto">自动匹配照片胶片</option>'+opts;
    if(filmFallbackSel)filmFallbackSel.innerHTML=opts;
  }
  populateFilmSelects();

  function validStockId(id,allowAuto){
    if(allowAuto&&id==='auto')return true;
    return !!(window.PhotoFilm?.STOCKS||[]).some(s=>s.id===id);
  }

  function readSettings(){
    const result={...defaults};
    if(!send)return result; // The offline sample gallery resets on reload.
    try{
      const saved=JSON.parse(localStorage.getItem(settingsKey));
      if(!saved)return result;
      for(const [id,field] of Object.entries(groups)){
        const value=saved[field];
        if(typeof value===typeof defaults[field]&&$(id)&&
           Array.from($(id).children).some(b=>b.dataset.value===String(value)))result[field]=value;
      }
      for(const [id,field] of Object.entries(sliders)){
        const value=saved[field],input=$(id);
        if(Number.isInteger(value)&&value>=+input.min&&value<=+input.max)result[field]=value;
      }
      for(const field of ['quality','originalQuality']){
        if(Number.isInteger(saved[field])&&saved[field]>=60&&saved[field]<=100)result[field]=saved[field];
      }
      if(typeof saved.filmStock==='string'&&validStockId(saved.filmStock,true))result.filmStock=saved.filmStock;
      if(typeof saved.filmFallback==='string'&&validStockId(saved.filmFallback,false))result.filmFallback=saved.filmFallback;
      if(Number.isInteger(saved.filmStart)&&saved.filmStart>=0&&saved.filmStart<=99)result.filmStart=saved.filmStart;
      if(typeof saved.filmNotch==='boolean')result.filmNotch=saved.filmNotch;
    }catch{ /* Missing storage or malformed data leaves the defaults usable. */ }
    return result;
  }
  let settings=readSettings(), queue=[], index=0, preview=null, photoInfo=null, operation='';
  const current=()=>queue[index];
  const pathKey=p=>p.path.toUpperCase();
  const qualityField=()=>settings.size===0?'originalQuality':'quality';
  const quality=()=>settings[qualityField()]??(settings.size===0?100:95);
  function options(startOverride){
    const {frameMode,filmStock,filmFallback,filmMount,filmNumbers,filmStart,filmNotch,size,margin,border,background,borderAt,format}=settings;
    const isFilm=frameMode==='film';
    const result={
      frameMode,size,
      margin:isFilm&&filmMount==='raw'?0:margin,
      border:isFilm||background==='black'?0:border,
      background,borderAt,format
    };
    if(isFilm){
      result.filmStock=filmStock;
      result.filmFallback=filmFallback;
      result.filmMount=filmMount;
      result.filmNumbers=filmNumbers;
      result.filmStart=startOverride!=null?startOverride:filmStart;
      result.filmNotch=!!filmNotch;
    }
    if(format==='jpg')result.quality=quality();
    return result;
  }
  const raw=p=>!/\.(png|jpeg|jpg|heic|heif|webp)$/i.test(p.file);
  const pressed=(button,yes)=>button.setAttribute('aria-pressed',String(yes));
  const shortcut=$('frameCurrent'),folderDialog=$('frameFolderDialog');
  function syncShortcut(){
    const photo=getCurrent();
    shortcut.hidden=$('bigView').hidden||!photo;
    if(shortcut.hidden)return;
    shortcut.disabled=!!(photo.trashed||photo.offline);
    const queued=queue.some(p=>pathKey(p)===pathKey(photo));
    pressed(shortcut,queued);
    shortcut.title=photo.trashed?'请先从回收站恢复照片':photo.offline?'照片离线，无法加入相框':
      queued?'已在相框列表中，点击查看':'加入相框导出';
    shortcut.setAttribute('aria-label',shortcut.title);
  }
  shortcut.onclick=()=>{
    const photo=getCurrent();
    if(!photo||photo.trashed||photo.offline||$('bigView').hidden)return;
    enter();
    add([photo]);
    page.scrollTop=0;
  };

  const importTitle=$('import').title;
  function syncQueueMetadata(){
    if(!queue.length)return;
    const byId=new Map(library().map(p=>[p.id,p]));
    let changed=false;
    for(let i=0;i<queue.length;i++){
      const fresh=byId.get(queue[i].id);
      if(fresh&&fresh.info){
        queue[i]={...queue[i],info:fresh.info};
        changed=true;
      }
    }
    if(changed&&current()){
      photoInfo=current().info;
    }
  }
  function enter(){
    if($('modal').open)return;
    syncQueueMetadata();
    $('layout').classList.remove('open');
    $('layout').classList.add('framing');
    $('import').title='导入目录到图库';
    $('frameEntry').setAttribute('aria-current','page');
    $('toast').hidden=true;
    $('galleryPage').hidden=true;
    page.hidden=false;
    $('frameLibrary').focus({preventScroll:true});
    controls();
    if(current()&&!preview)load();
  }
  function leave(){
    if(page.hidden)return;
    page.hidden=true;
    $('import').title=importTitle;
    $('layout').classList.remove('framing','open');
    $('frameEntry').removeAttribute('aria-current');
    $('galleryPage').hidden=false;
    ($('bigView').hidden?$('gridView'):$('bigView')).focus({preventScroll:true});
  }
  $('frameEntry').onclick=enter;
  $('frameBack').onclick=leave;
  $('frameMenu').onclick=()=>$('menu').click();
  // Entering the same album again should return to the preserved selection.
  $('nav').addEventListener('click',e=>{
    if(page.hidden)return;
    const button=e.target.closest('button');
    if(!button||button.dataset.more)return;
    leave();
    if(button.classList.contains('active')&&!e.target.closest('.manage'))e.stopImmediatePropagation();
  },true);
  for(const id of ['import','demo'])$(id).addEventListener('click',leave,true);
  window.addEventListener('keydown',e=>{
    if(page.hidden||picker.open||status.open||folderDialog.open||$('modal').open)return;
    if(e.key==='Escape'){
      e.stopImmediatePropagation();
      if($('layout').classList.contains('open'))$('veil').click();
      else leave();
      e.preventDefault();
      return;
    }
    if((window.photoDeskMac?e.metaKey:e.ctrlKey)&&e.key.toLowerCase()==='i'){e.preventDefault();if(!e.repeat)$('frameFiles').click();return}
    if(e.key==='F5')e.preventDefault();
    if(e.ctrlKey||e.metaKey||e.altKey||e.target.closest('input,select,aside'))return;
    if(e.key==='ArrowRight'||e.key==='ArrowLeft'){
      e.preventDefault();select(index+(e.key==='ArrowLeft'?-1:1));
    }
  });

  // The queue carries one mode, not the previewed photo's output dimensions.
  // In original mode solve gap = margin% * (long edge + 2 * (border + gap)).
  function draw(){
    const opts=options();
    const {frameMode,margin,border,background,borderAt}=opts;
    const isFilm=frameMode==='film'&&!!window.PhotoFilm;
    const photo=current(),original=settings.size===0;
    const width=photoInfo?.width||preview?.naturalWidth||0;
    const height=photoInfo?.height||preview?.naturalHeight||0;
    const longest=Math.max(width,height)||0;
    // Only the offline demo uses full-size images as its preview source.
    const dimensionsKnown=longest>0&&(!send||!!photoInfo);

    if(isFilm){
      const mounted=opts.filmMount!=='raw';
      const photoForMatch=photo?{...photo,info:{...(photo.info||{}),...(photoInfo||{}),width:width||photoInfo?.width,height:height||photoInfo?.height}}:null;
      const {stock,matched}=PhotoFilm.resolveBorderStock(photoForMatch,settings.filmStock,settings.filmFallback);
      if($('frameFilmFormat'))$('frameFilmFormat').textContent=stock.kind;
      const matchHint=$('frameFilmMatchHint');
      if(matchHint){
        if(!photo){
          matchHint.classList.remove('matched');
          matchHint.textContent=settings.filmStock==='auto'?'添加照片后自动匹配其记录的胶片型号':'已选样式：'+stock.name;
        }else if(settings.filmStock==='auto'){
          matchHint.classList.toggle('matched',matched);
          matchHint.textContent=matched
            ?'已自动匹配：'+photoForMatch.info.film+(stock.custom?'（自定义边码）':'')
            :'当前照片未记录胶片，使用默认：'+stock.name;
        }else{
          matchHint.classList.remove('matched');
          matchHint.textContent='全部照片统一使用：'+stock.name;
        }
      }
      if($('frameFilmNotchWrap'))$('frameFilmNotchWrap').hidden=stock.format!=='120';
      if($('frameFilmStartWrap')){
        const hasNum=settings.filmNumbers!=='hide'&&stock.format!=='darkroom'&&!(stock.format==='120'&&!stock.showNum120);
        $('frameFilmStartWrap').hidden=!hasNum;
      }
      if($('frameSizeLabel'))$('frameSizeLabel').textContent=mounted?'画布尺寸':'长边尺寸';

      const layout=longest?PhotoFilm.measureFilmCanvas(width,height,stock,opts):null;
      const known=!!layout&&(!original||dimensionsKnown);
      if(paperBox){
        paperBox.style.setProperty('--paper-ar',layout&&!mounted?String(layout.outW/layout.outH):'1');
        paperBox.classList.toggle('filmRaw',!!layout&&!mounted);
      }
      $('frameDimensions').textContent=known?layout.outW+' × '+layout.outH+' px':(mounted&&!original?settings.size+' × '+settings.size+' px':'随照片调整');
      $('frameMarginText').textContent=margin+'%'+(known&&mounted?' · '+layout.gap+' px':'');
      const pixels=$('framePhotoPixels');
      pixels.hidden=!dimensionsKnown||!layout;
      if(dimensionsKnown&&layout){
        const label=raw(photo)&&photoInfo?.preview?'RAW 内嵌预览':'照片';
        const pLong=Math.max(layout.photoW,layout.photoH);
        pixels.textContent=label+' '+layout.photoW+' × '+layout.photoH+' px · '+(pLong===longest?'原尺寸':pLong<longest?'已缩小':'已放大');
      }
      const hint=$('frameSizeHint');
      hint.hidden=!original&&(!layout||layout.valid);
      if(layout&&!layout.valid){
        hint.textContent='画布过大，导出时将跳过此张。请减小边距或选择固定尺寸。';
      }else if(original){
        hint.textContent=queue.length>1?'逐张保留原尺寸，画布大小随照片变化。':'保留照片像素，自动扩展胶片边框。';
      }
      if(!layout||!preview?.complete||!preview.naturalWidth)return;
      const maxPaper=1440;
      const scale=Math.min(1,maxPaper/Math.max(layout.outW,layout.outH));
      const cw=Math.max(1,Math.round(layout.outW*scale));
      const ch=Math.max(1,Math.round(layout.outH*scale));
      if(canvas.width!==cw||canvas.height!==ch){canvas.width=cw;canvas.height=ch}
      ctx.setTransform(cw/layout.outW,0,0,ch/layout.outH,0,0);
      ctx.clearRect(0,0,layout.outW,layout.outH);
      PhotoFilm.drawFilmCanvas(ctx,preview,width,height,stock,opts,settings.filmStart+index);
      return;
    }

    if(paperBox){
      paperBox.style.setProperty('--paper-ar','1');
      paperBox.classList.remove('filmRaw');
    }
    if($('frameSizeLabel'))$('frameSizeLabel').textContent='画布尺寸';
    const framed=longest+2*border;
    const gap=original?Math.round(framed*margin/(100-2*margin)):Math.round(settings.size*margin/100);
    const size=original?framed+2*gap:settings.size;
    const known=!original||dimensionsKnown;
    const edge=original?longest:size-2*(gap+border);
    const w=longest?Math.max(1,Math.round(width*edge/longest)):0;
    const h=longest?Math.max(1,Math.round(height*edge/longest)):0;
    $('frameDimensions').textContent=known?size+' × '+size+' px':'随照片调整';
    $('frameMarginText').textContent=margin+'%'+(known?' · '+gap+' px':'');
    const pixels=$('framePhotoPixels');
    pixels.hidden=!dimensionsKnown;
    if(dimensionsKnown){
      const label=raw(photo)&&photoInfo?.preview?'RAW 内嵌预览':'照片';
      pixels.textContent=label+' '+w+' × '+h+' px · '+(edge===longest?'原尺寸':edge<longest?'已缩小':'已放大');
    }
    const hint=$('frameSizeHint');
    hint.hidden=!original;
    hint.textContent=size>12247?'画布过大，导出时将跳过此张。请减小边距或选择固定尺寸。':
      queue.length>1?'逐张保留原尺寸，画布大小随照片变化。':'保留照片像素，自动扩展画布。';
    if(!longest||!preview?.complete||!preview.naturalWidth)return;
    const paper=Math.min(1440,size);
    if(canvas.width!==paper||canvas.height!==paper)canvas.width=canvas.height=paper;
    ctx.setTransform(paper/size,0,0,paper/size,0,0);
    ctx.fillStyle=background;ctx.fillRect(0,0,size,size);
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
      const el=$(id);
      if(!el)continue;
      for(const button of el.children)pressed(button,String(settings[field])===button.dataset.value);
    }
    for(const [id,field] of Object.entries(sliders)){
      $(id).value=settings[field];
      $(id).style.setProperty('--fill',settings[field]/$(id).max*100+'%');
    }
    const isFilm=settings.frameMode==='film';
    if($('frameFilmControls'))$('frameFilmControls').hidden=!isFilm;
    if($('frameFilmFallbackWrap'))$('frameFilmFallbackWrap').hidden=!isFilm||settings.filmStock!=='auto';
    if($('frameMatControls'))$('frameMatControls').hidden=isFilm&&settings.filmMount==='raw';
    if(filmStockSel)filmStockSel.value=settings.filmStock;
    if(filmFallbackSel)filmFallbackSel.value=settings.filmFallback;
    if(filmStartInput)filmStartInput.value=settings.filmStart;
    if(filmNotchInput)filmNotchInput.checked=!!settings.filmNotch;
    $('frameJpeg').hidden=settings.format!=='jpg';
    $('framePng').hidden=settings.format!=='png';
    $('frameQuality').value=quality();
    $('frameQuality').style.setProperty('--fill',(quality()-60)/40*100+'%');
    $('frameQualityText').textContent=quality();
    $('frameBorderText').textContent=settings.border?settings.border+' px':'无';
    $('frameStroke').hidden=isFilm||settings.background==='black';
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
    if($(id))$(id).onclick=e=>{
      const value=e.target.closest('button')?.dataset.value;
      if(value)changeSettings({[field]:field==='size'?Number(value):value});
    };
  }
  for(const [id,field] of Object.entries(sliders)){
    $(id).oninput=e=>changeSettings({[field]:+e.target.value});
  }
  if(filmStockSel)filmStockSel.onchange=e=>changeSettings({filmStock:e.target.value});
  if(filmFallbackSel)filmFallbackSel.onchange=e=>changeSettings({filmFallback:e.target.value});
  if(filmStartInput)filmStartInput.oninput=e=>{
    const v=Math.max(0,Math.min(99,Math.floor(Number(e.target.value)||0)));
    changeSettings({filmStart:v});
  };
  if(filmNotchInput)filmNotchInput.onchange=e=>changeSettings({filmNotch:!!e.target.checked});
  $('frameQuality').oninput=e=>changeSettings({[qualityField()]:+e.target.value});
  $('frameReset').onclick=()=>changeSettings();

  function load(){
    const p=current();
    preview=null;
    photoInfo=p?.info;
    if(p?.mediaOnly&&(!photoInfo?.width||!photoInfo?.height||(raw(p)&&!photoInfo.preview))){
      photoInfo=null;
      send('frameInfo',{id:p.id,version:p.version});
    }
    draw();
    canvas.hidden=true;
    $('frameLoad').hidden=!p;
    if(!p){
      ctx.clearRect(0,0,canvas.width,canvas.height);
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
    syncShortcut();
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

  // Only the native host holds directory handles. A one-off choice lasts for
  // one export request and never changes the saved preference.
  let folders={},once=false,retryItems=null,retryAction='exportFrames',retryOptions=null;
  const folderListeners=[];
  const pinned=()=>!!folders.pinned&&!folders.preferLast;
  const destination=()=>once?null:pinned()?folders.pinned:folders.last;
  function getFolderSummary(){
    const name=destination();
    return {
      mode:once?'仅本次另选':pinned()?'固定默认':name?'上次导出':'选择',
      name:name||(once?'导出时选择文件夹':'首次导出时选择文件夹'),
      title:name||'设置导出位置',
      once,folders
    };
  }
  function showFolder(){
    const info=getFolderSummary();
    $('frameFolderMode').textContent=info.mode;
    $('frameFolderName').textContent=info.name;
    $('frameDestination').title=info.title;
    $('framePinned').querySelector('small').textContent=folders.pinned||'选择一个文件夹作为默认位置';
    $('frameLast').querySelector('small').textContent=folders.last||'首次导出后自动记住';
    pressed($('framePinned'),!once&&pinned());
    pressed($('frameLast'),!once&&!pinned());
    pressed($('frameOnce'),once);
    $('frameForget').hidden=!folders.pinned&&!folders.last;
    $('framePickFolder').hidden=!folders.pinned;
    for(const fn of folderListeners)fn(info);
  }
  $('frameDestination').onclick=()=>folderDialog.showModal();
  $('frameFolderClose').onclick=()=>folderDialog.close();
  function configure(mode){
    folderDialog.close();
    if(mode==='once'){once=true;showFolder();return}
    if(send){start('setFrameFolder',null,{mode});return}
    once=false;
    if(mode==='clear')folders={};
    else if(mode==='pick')folders={...folders,pinned:'示例图片 / 相框',preferLast:false};
    else folders.preferLast=mode==='last';
    showFolder();
  }
  $('framePinned').onclick=()=>configure(folders.pinned?'pinned':'pick');
  $('framePickFolder').onclick=()=>configure('pick');
  $('frameLast').onclick=()=>configure('last');
  $('frameOnce').onclick=()=>configure('once');
  $('frameForget').onclick=()=>configure('clear');
  function start(action,items,extra={}){
    operation=action;
    const isSheet=action==='exportContactSheet';
    $('frameStatusTitle').textContent=action==='pickFrames'?'添加图片':action==='setFrameFolder'?'导出位置':isSheet?'导出胶片全览图':'导出相框';
    $('frameDetails').textContent=action==='pickFrames'?'请选择图片…':action==='setFrameFolder'?
      (extra.mode==='pick'?'请选择默认导出文件夹…':'正在更新导出位置…'):
      destination()&&!extra.chooseFolder?(isSheet?'正在生成全览图并导出到 '+destination():'正在导出到 '+destination()):'请选择导出文件夹…';
    $('frameProgress').hidden=false;$('frameProgress').removeAttribute('value');
    $('frameIssues').hidden=$('frameRetry').hidden=true;
    $('frameFinish').disabled=false;$('frameFinish').textContent='停止';
    status.showModal();
    retryItems=items?Array.from(items):null;
    retryAction=action;
    retryOptions=isSheet?(extra.contactOptions||null):null;
    if(items){
      const startOverride=extra.startOffset!=null?settings.filmStart+extra.startOffset:undefined;
      const exportOpts=isSheet?extra.contactOptions:options(startOverride);
      send(action,{items:items.map(p=>({id:p.id,version:p.version})),options:exportOpts,chooseFolder:once||!!extra.chooseFolder});
      once=false;showFolder();
    }else send(action,extra);
  }
  function finish({added=[],saved=[],issues=[],directory,dismissed,cancelled,folderError,warning}){
    const picking=operation==='pickFrames',configuring=operation==='setFrameFolder',wasSheet=operation==='exportContactSheet';
    operation='';
    const retry=folderError&&!saved.length&&!cancelled&&retryItems;
    if(!retry){retryItems=null;retryOptions=null}
    if(added.length)add(added);
    if(dismissed||(picking&&!issues.length&&!cancelled)){status.close();return}
    $('frameRetry').hidden=!retry;
    $('frameStatusTitle').textContent=retry?'导出目录不可用':configuring?'无法设置导出位置':
      wasSheet?((cancelled?'已停止 · ':'')+(saved.length?'已导出胶片全览图':'未能导出全览图')+(issues.length?'，跳过 '+issues.length+' 项':'')):
      (cancelled?'已停止 · ':'')+(picking?'已读取 '+added.length:'已导出 '+saved.length)+' 张'+
      (issues.length?'，跳过 '+issues.length+' 项':'');
    $('frameDetails').textContent=[saved.length===1?saved[0]:directory,warning].filter(Boolean).join(' · ');
    $('frameProgress').hidden=true;
    $('frameIssues').hidden=!issues.length;
    $('frameIssues').textContent=issues.map(i=>[i.path,i.reason].filter(Boolean).join(' · ')).join('\n');
    $('frameFinish').disabled=false;$('frameFinish').textContent=retry?'取消':'完成';
    $('frameFinish').focus();
  }
  function stop(){
    if(!operation){status.close();return}
    send('stopFrames');
    $('frameFinish').disabled=true;$('frameFinish').textContent='正在停止…';
  }
  status.oncancel=e=>{e.preventDefault();stop()};
  $('frameFinish').onclick=stop;
  $('frameRetry').onclick=()=>{
    if(!retryItems)return;
    const act=retryAction==='exportContactSheet'?'exportContactSheet':'exportFrames';
    const opts=retryOptions;
    status.close();
    start(act,retryItems,{chooseFolder:true,contactOptions:opts});
  };
  if(send){
    $('frameFiles').onclick=()=>start('pickFrames');
    $('frameOne').onclick=()=>start('exportFrames',[current()],{startOffset:index});
    $('frameExport').onclick=()=>start('exportFrames',queue);
    chrome.webview.addEventListener('message',({data:{type,data}})=>{
      if(type==='frameInfo'){
        if(current()?.id===data.id&&current().version===data.version){
          photoInfo=data.info;
          draw();
        }
      }else if(type==='frameFolders'){
        folders=data;
        if(operation==='setFrameFolder')once=false;
        showFolder();
      }else if(type==='library'&&chrome.webview.android&&(picker.open||queue.length)){
        // Returning from Android's photo picker can narrow an existing grant.
        // A cached preview must disappear along with its MediaStore entry.
        const available=new Map(data.photos.filter(p=>!p.trashed).map(p=>[p.id,p.version]));
        const revoked=p=>p.mediaOnly&&available.get(p.id)!==p.version;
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
        $('frameDetails').textContent=(operation==='pickFrames'?'已读取 ':operation==='exportContactSheet'?'正在排版第 ':'已处理 ')+data.current+' / '+data.total+(operation==='exportContactSheet'?' 张…':'');
      }else if(type==='frameResult')finish(data);
    });
  }else{
    // The offline prototype uses only bundled samples, with no filesystem writes.
    $('frameNote').textContent='交互演示仅使用样片，模拟导出不会写入文件。';
    $('frameFiles').onclick=()=>add([26,27,28,29].map(i=>({
      id:'demo'+i,path:'D:/样片/p'+i+'.jpg',file:'p'+i+'.jpg',src:'photos/p'+i+'.jpg'
    })));
    function simulate(n){
      folders.last=destination()||'示例图片 / 导出';
      once=false;showFolder();
      status.showModal();finish({saved:Array(n).fill('样片演示，未写入文件'),directory:'样片演示，未写入文件'});
      $('frameStatusTitle').textContent='已模拟导出 '+n+' 张';
    }
    $('frameOne').onclick=()=>simulate(1);
    $('frameExport').onclick=()=>simulate(queue.length);
  }
  controls();render();showFolder();
  syncShortcut.openFolderDialog=()=>folderDialog.showModal();
  syncShortcut.getFolderSummary=getFolderSummary;
  syncShortcut.onFolderChange=fn=>{if(typeof fn==='function')folderListeners.push(fn)};
  syncShortcut.startContactSheet=(items,contactOptions)=>{
    if(send)start('exportContactSheet',items,{contactOptions});
  };
  syncShortcut.simulateContactSheet=(n,title)=>{
    folders.last=destination()||'示例图片 / 导出';
    once=false;showFolder();
    status.showModal();
    operation='exportContactSheet';
    finish({saved:[(title||'胶片全览')+'-全览图.jpg（样片演示，未写入文件）'],directory:'样片演示，未写入文件'});
    $('frameStatusTitle').textContent='已模拟导出全览图（'+n+' 张）';
  };
  return syncShortcut;
}
