// Offline Web Mercator map shared by the sample gallery and both native shells.
window.PhotoMap=(()=>{
'use strict';
const $=id=>document.getElementById(id);
const clamp=(v,min,max)=>Math.max(min,Math.min(max,v));
const wrap=x=>x-Math.floor(x+.5);
const rad=Math.PI/180;
function valid(p){
  const loc=p.info?.location;
  return !p.trashed && !!loc && Number.isFinite(loc.lat) && Number.isFinite(loc.lon) &&
    Math.abs(loc.lat)<=90 && Math.abs(loc.lon)<=180 && (loc.lat!==0||loc.lon!==0);
}
const coords=({lat,lon})=>Math.abs(lat).toFixed(5)+'° '+(lat<0?'S':'N')+'  '+Math.abs(lon).toFixed(5)+'° '+(lon<0?'W':'E');
function project({lat,lon}){
  return {x:lon/360+.5,y:clamp((1-Math.asinh(Math.tan(clamp(lat,-85.05113,85.05113)*rad))/Math.PI)/2,0,1)};
}
let loading, atlas;
function loadAtlas(){
  if(!loading)loading=new Promise(resolve=>{
    const script=document.createElement('script');
    script.src='map-data.js';
    script.onload=()=>{
      const data=window.PhotoAtlas;
      atlas={cities:data.cities.map(([lat,lon,name,z])=>({lat,lon,name,z,...project({lat,lon})})),data};
      resolve();
    };
    script.onerror=()=>{loading=null;resolve()};
    document.head.append(script);
  });
  return loading;
}
// A nearby city is a hint, never a claim about the administrative address.
function nearest(loc){
  let best=Infinity,name='';
  const cos=Math.cos(loc.lat*rad);
  for(const city of atlas?.cities||[]){
    const dy=city.lat-loc.lat;
    if(Math.abs(dy)>.65)continue;
    const dx=wrap((city.lon-loc.lon)/360)*360*cos;
    const d=dx*dx+dy*dy;
    if(d<best){best=d;name=city.name}
  }
  return best<.4?name+'附近':'';
}
function paths(){
  if(!atlas || atlas.layers)return;
  function decode(base64){
    const bytes=atob(base64),path=new Path2D();
    let pos=0;
    function read(){
      let n=0,shift=0,b;
      do{b=bytes.charCodeAt(pos++);n|=(b&127)<<shift;shift+=7}while(b>=128);
      return n;
    }
    function delta(){const v=read();return (v>>>1)^-(v&1)}
    while(pos<bytes.length){
      let n=read(),x=delta(),y=delta();
      path.moveTo(x,y);
      while(--n>0)path.lineTo(x+=delta(),y+=delta());
    }
    return path;
  }
  atlas.layers=['land','lakes','rivers','urban'].map(key=>decode(atlas.data[key]));
}
// Cut the longitude circle at its largest gap so a trip across 180° fits together.
function extent(points){
  const xs=points.map(p=>p.x).sort((a,b)=>a-b);
  let left=xs[0],gap=1+xs[0]-xs[xs.length-1],top=1,bottom=0;
  for(let i=1;i<xs.length;i++){
    if(xs[i]-xs[i-1]>gap){gap=xs[i]-xs[i-1];left=xs[i]}
  }
  for(const p of points){top=Math.min(top,p.y);bottom=Math.max(bottom,p.y)}
  return {x:(left+(1-gap)/2)%1,y:(top+bottom)/2,dx:1-gap,dy:bottom-top};
}
// Group in screen space. Index fixed anchors instead of rounding positions to
// cell centres, so photos on either side of a grid line can share a pin.
function clusters(points,screen,width,height){
  const cells=new Map(),groups=[],size=80;
  for(const p of points){
    const {x,y}=screen(p);
    if(x<0||x>width||y<0||y>height)continue;
    const u=Math.floor(x/size),v=Math.floor(y/size);
    let hit;
    for(let a=u-1;a<=u+1&&!hit;a++)for(let b=v-1;b<=v+1&&!hit;b++){
      const g=cells.get(a+','+b);
      if(g&&Math.abs(x-g.x)<size&&Math.abs(y-g.y)<size)hit=g;
    }
    if(!hit){
      hit={x,y,items:[]};
      cells.set(u+','+v,hit);groups.push(hit);
    }
    hit.items.push(p);
  }
  return groups;
}
function create({source,browse,send}){
  const dialog=$('photoMap'),surface=$('mapSurface'),canvas=surface.querySelector('canvas');
  const ctx=canvas.getContext('2d'),tiles=$('mapTiles'),pins=$('mapPins'),strip=$('mapStrip');
  let points=[],access,center={x:.5,y:.42},zoom=2,width=0,height=0,frame,active,group=[],manual=false;
  let online=false,tileTimer,warningTimer,stripLimit=0;
  const world=()=>256*2**zoom;
  const screen=p=>({x:width/2+wrap(p.x-center.x)*world(),y:height/2+(p.y-center.y)*world()});
  const minZoom=()=>Math.max(0,Math.log2(width/256));
  const maxZoom=()=>online?19:16;
  const queue=()=>{if(!frame&&dialog.open)frame=requestAnimationFrame(paint)};
  const permission=()=>({album:'授权系统相册',ask:'允许读取拍摄位置',settings:'前往设置授权'})[access];
  function requestAccess(){send(access==='album'?'albumAccess':'locationAccess')}
  $('mapPermission').querySelector('button').onclick=requestAccess;
  $('infoPanel').addEventListener('click',e=>{
    if(e.target.closest('#locationGrant'))requestAccess();
  });
  function info(p){
    const loc=p.info.location;
    const pin='<svg class="ico"><use href="#pin"/></svg>';
    if(!valid(p)){
      const grant=p.system&&permission();
      return '<h4>拍摄位置</h4>'+(grant?'<button class="locationCard" id="locationGrant">'+pin+grant+'</button>':
        '<div class="noLocation">'+pin+(p.trashed&&loc?coords(loc):'未记录定位')+'</div>');
    }
    loadAtlas().then(()=>{
      const label=$('locationName');
      if(label&&label.dataset.point===coords(loc))label.textContent=nearest(loc)||'在地图上查看';
    });
    return '<h4>拍摄位置</h4><button class="locationCard" id="showLocation" title="在地图上查看">'+pin+
      '<span><b id="locationName" data-point="'+coords(loc)+'">在地图上查看</b><small>'+coords(loc)+'</small></span>'+
      '<svg class="ico"><use href="#next"/></svg></button>';
  }
  function fit(){
    manual=false;
    if(!points.length){center={x:.62,y:.42};zoom=minZoom()}
    else{
      const bounds=extent(points);
      center={x:bounds.x,y:bounds.y};
      const size=Math.min(Math.max(60,width-150)/bounds.dx,Math.max(45,height-150)/bounds.dy);
      zoom=clamp(Math.log2(size/256),minZoom(),online?15:8);
    }
    queue();
  }
  function offline(){
    ctx.clearRect(0,0,width,height);
    if(!atlas)return;
    paths();
    const w=world(),scale=w/1048576;
    const [land,lakes,rivers,urban]=atlas.layers;
    const left=width/2-center.x*w,top=height/2-center.y*w;
    for(let x=left>0?left-w:left;x<width;x+=w){
      if(x+w<0)continue;
      ctx.save();
      ctx.translate(x,top);ctx.scale(scale,scale);
      ctx.fillStyle='#fafafa';ctx.fill(land,'evenodd');
      ctx.fillStyle='#ededed';ctx.fill(urban,'evenodd');
      ctx.fillStyle='#dedede';ctx.fill(lakes,'evenodd');
      ctx.strokeStyle='#dedede';ctx.lineWidth=clamp(zoom/6,.7,2)/scale;ctx.stroke(rivers);
      ctx.restore();
    }
    // A distance grid keeps local positions readable beyond the atlas resolution.
    const step=2**Math.ceil(Math.log2(110/w))*w;
    ctx.beginPath();
    for(let x=left%step;x<width;x+=step){ctx.moveTo(x,0);ctx.lineTo(x,height)}
    for(let y=top%step;y<height;y+=step){ctx.moveTo(0,y);ctx.lineTo(width,y)}
    ctx.strokeStyle='rgba(0,0,0,.045)';ctx.lineWidth=1;ctx.stroke();
    ctx.font='12px "Microsoft YaHei UI", sans-serif';
    ctx.textBaseline='middle';
    const labels=[];
    for(const city of atlas.cities){
      if(city.z>zoom+1)break;
      const {x,y}=screen(city);
      if(x<8||x>width-28||y<12||y>height-24)continue;
      const end=x+ctx.measureText(city.name).width+10;
      if(end>width-4||labels.some(b=>Math.abs(b.y-y)<25&&b.x<end+12&&b.end>x-12))continue;
      labels.push({x,y,end});
      ctx.fillStyle='#929292';ctx.beginPath();ctx.arc(x,y,2,0,2*Math.PI);ctx.fill();
      ctx.strokeStyle='#fafafa';ctx.lineWidth=3;ctx.strokeText(city.name,x+6,y);
      ctx.fillStyle='#686868';ctx.fillText(city.name,x+6,y);
    }
  }
  function setOnline(on){
    online=on;
    $('mapOnline').setAttribute('aria-pressed',String(on));
    $('mapCredit').hidden=on;$('mapLicense').hidden=!on;
    $('mapConsent').hidden=$('mapWarning').hidden=true;
    clearTimeout(tileTimer);
    tiles.replaceChildren();
    zoom=Math.min(zoom,maxZoom());
    queue();
  }
  function tileError(img){
    if(!online||!tiles.contains(img))return;
    setOnline(false);
    $('mapWarning').hidden=false;
    clearTimeout(warningTimer);
    warningTimer=setTimeout(()=>{$('mapWarning').hidden=true},4000);
  }
  // Only the settled, visible tiles are fetched. Leave HTTP caching to the WebView.
  function streets(fetchVisible){
    const z=Math.round(zoom),n=2**z,tile=world()/n;
    const x0=center.x*n-width/2/tile,y0=center.y*n-height/2/tile;
    const old=new Map(Array.from(tiles.children,img=>[img.dataset.key,img]));
    for(let i=Math.floor(x0);i<x0+width/tile;i++)for(let j=Math.max(0,Math.floor(y0));j<Math.min(n,y0+height/tile);j++){
      const key=z+'/'+((i%n+n)%n)+'/'+j;
      let img=old.get(key);
      if(!img){
        if(!fetchVisible)continue;
        img=new Image();img.alt='';img.dataset.key=key;img.onerror=()=>tileError(img);
        img.src='https://tile.openstreetmap.org/'+key+'.png';tiles.append(img);
      }
      img.style.left=Math.round((i-x0)*tile)+'px';img.style.top=Math.round((j-y0)*tile)+'px';
      img.style.width=img.style.height=Math.ceil(tile)+'px';
      old.delete(key);
    }
    old.forEach(img=>img.remove());
  }
  function thumb(p){
    const img=new Image();img.alt='';img.draggable=false;
    img.onerror=()=>{img.hidden=true};
    img.src=source(p.photo);
    return img;
  }
  function paint(){
    frame=0;
    if(!dialog.open||!width||!height)return;
    offline();
    if(online){
      streets(false);clearTimeout(tileTimer);tileTimer=setTimeout(()=>streets(true),180);
    }
    const m=40075017/world()/Math.cosh(Math.PI*(1-2*center.y));
    const step=10**Math.floor(Math.log10(78*m)),meters=[5,2,1].find(n=>n*step<=78*m)*step;
    $('mapScale').style.width=meters/m+'px';
    $('mapScale').textContent=meters>=1000?meters/1000+' 公里':meters+' 米';
    $('mapPlus').disabled=zoom>=maxZoom();$('mapMinus').disabled=zoom<=minZoom();
    const old=new Map(Array.from(pins.children,b=>[b.dataset.photo,b]));
    for(const g of clusters(points,screen,width,height)){
      const p=g.items.find(item=>item.id===active)||g.items[0];
      let btn=old.get(p.id);
      if(!btn){
        btn=document.createElement('button');btn.className='mapPin';btn.dataset.photo=p.id;
        btn.append(thumb(p),document.createElement('span'));
        pins.append(btn);
      }
      old.delete(p.id);
      const count=g.items.length;
      btn.lastChild.textContent=count;btn.lastChild.hidden=count===1;
      btn.setAttribute('aria-label',p.photo.file+' · '+count+' 张');
      btn.setAttribute('aria-pressed',String(active===p.id));
      btn.style.left=clamp(g.x,32,width-34)+'px';
      btn.style.top=clamp(g.y,42,height-32)+'px';
      btn.onclick=()=>select(g.items,p);
    }
    old.forEach(b=>b.remove());
  }
  function appendStrip(){
    const end=Math.min(group.length,stripLimit+36);
    for(;stripLimit<end;stripLimit++){
      const p=group[stripLimit],btn=document.createElement('button');
      btn.title=p.photo.file;btn.setAttribute('aria-label',p.photo.file);
      btn.append(thumb(p));btn.onclick=()=>openGroup(p);
      strip.append(btn);
    }
  }
  strip.onscroll=()=>{if(strip.scrollWidth-strip.scrollLeft-strip.clientWidth<320)appendStrip()};
  function summary(){
    if(!group.length)return;
    const p=group.find(item=>item.id===active)||group[0],loc=p.photo.info.location;
    const label=nearest(loc);
    $('mapSelection').querySelector('strong').textContent=group.length===1?(label||p.photo.file):'此处共 '+group.length+' 张照片';
    $('mapSelection').querySelector('small').textContent=group.length===1?coords(loc):'点缩略图看大图，放大地图可细分地点';
    $('mapBrowse').textContent=group.length===1?'查看大图':'查看全部';
  }
  function select(items=[],p){
    active=p?.id;group=items;
    $('mapSelection').hidden=!items.length;
    strip.replaceChildren();stripLimit=0;strip.scrollLeft=0;
    if(items.length){manual=true;summary();appendStrip()}
    queue();
  }
  function openGroup(p){
    const items=group.map(item=>item.photo);
    dialog.close();
    browse(items,p?.photo);
  }
  function resize(){
    if(!dialog.open)return;
    width=surface.clientWidth;height=surface.clientHeight;
    const ratio=Math.min(2,devicePixelRatio);
    canvas.width=Math.round(width*ratio);canvas.height=Math.round(height*ratio);
    ctx.setTransform(ratio,0,0,ratio,0,0);
    if(!manual)fit();
    else{zoom=Math.max(minZoom(),zoom);queue()}
  }
  new ResizeObserver(resize).observe(surface);
  function sync(photos,grant){
    access=grant;
    if(!dialog.open)return;
    const current=new Map();
    points=[];
    for(const photo of photos){
      if(!valid(photo))continue;
      const item={photo,id:String(photo.id),...project(photo.info.location)};
      points.push(item);current.set(item.id,item);
    }
    if(group.length){
      const updated=group.map(p=>current.get(p.id)).filter(Boolean);
      if(updated.length!==group.length)select(updated,current.get(active)||updated[0]);
      else group=updated;
    }
    $('mapCount').textContent=points.length+' 张有定位 · '+(photos.length-points.length)+' 张无定位';
    $('mapPermission').hidden=!permission();
    $('mapPermission').querySelector('button').textContent=permission()||'';
    $('mapOnline').hidden=!send||!points.length;
    $('mapZoom').hidden=$('mapFit').hidden=$('mapScale').hidden=!points.length;
    $('mapEmpty').hidden=!!points.length;
    if(!points.length){manual=false;setOnline(false)}
    resize();
  }
  function show(photos,focus,resume=false){
    $('layout').classList.remove('open');
    $('toast').hidden=true;
    if(!resume){manual=false;select()}
    dialog.showModal();
    sync(photos,access);
    if(focus){
      const p=points.find(q=>q.id===String(focus.id));
      if(p){
        center={x:p.x,y:p.y};zoom=9;
        const nearby=points.filter(q=>Math.abs(wrap(q.x-p.x)*world())<80&&Math.abs((q.y-p.y)*world())<80);
        select([p,...nearby.filter(q=>q!==p)],p);
      }
    }
    loadAtlas().then(()=>{summary();queue()});
    surface.focus({preventScroll:true});
  }
  function back(){
    if(!dialog.open)return false;
    if(!$('mapConsent').hidden)$('mapConsent').hidden=true;
    else if(group.length)select();
    else dialog.close();
    return true;
  }
  $('mapClose').onclick=()=>dialog.close();
  $('mapFit').onclick=()=>{select();fit()};
  $('mapClear').onclick=()=>select();
  $('mapBrowse').onclick=()=>openGroup(group.length===1?group[0]:null);
  $('mapOnline').onclick=()=>{
    if(online)setOnline(false);
    else{$('mapConsent').hidden=false;$('mapCancel').focus()}
  };
  $('mapAllow').onclick=()=>setOnline(true);
  $('mapCancel').onclick=()=>{$('mapConsent').hidden=true};
  $('mapLicense').onclick=()=>send('mapLicense');
  dialog.oncancel=e=>{e.preventDefault();back()};
  // close 事件异步派发；从大图返回地图时 dialog 已重新打开，不能清空新状态
  dialog.onclose=()=>{if(dialog.open)return;setOnline(false);pointers.clear();pins.replaceChildren();strip.replaceChildren();points=[];group=[];active=null;$('mapSelection').hidden=true};
  function move(dx,dy){
    manual=true;
    center.x=(center.x-dx/world()+1)%1;
    center.y=clamp(center.y-dy/world(),0,1);
    queue();
  }
  function magnify(by,x=width/2,y=height/2){
    const before=world();
    zoom=clamp(zoom+by,minZoom(),maxZoom());
    const scale=world()/before-1;
    move((x-width/2)*scale,(y-height/2)*scale);
  }
  $('mapPlus').onclick=()=>magnify(1);
  $('mapMinus').onclick=()=>magnify(-1);
  const pointers=new Map();
  let moved=false;
  function position(e){
    const bounds=surface.getBoundingClientRect();
    return {x:e.clientX-bounds.left,y:e.clientY-bounds.top};
  }
  surface.onwheel=e=>{
    e.preventDefault();
    const p=position(e);
    magnify(clamp(-e.deltaY*(e.deltaMode?.15:.006),-1,1),p.x,p.y);
  };
  surface.ondblclick=e=>{if(!e.target.closest('button')){const p=position(e);magnify(1,p.x,p.y)}};
  function gesture(){
    const [a,b]=pointers.values();
    if(!b)return a;
    return {x:(a.x+b.x)/2,y:(a.y+b.y)/2,d:Math.max(1,Math.hypot(a.x-b.x,a.y-b.y))};
  }
  surface.onpointerdown=e=>{
    if(e.button||pointers.size>=2)return;
    if(!pointers.size)moved=false;
    pointers.set(e.pointerId,position(e));
    e.target.setPointerCapture(e.pointerId);
  };
  surface.onpointermove=e=>{
    if(!pointers.has(e.pointerId))return;
    const prev=gesture(),at=position(e);
    if(!moved&&pointers.size===1&&Math.hypot(at.x-prev.x,at.y-prev.y)<4)return;
    moved=true;
    pointers.set(e.pointerId,at);
    const now=gesture();
    if(now.d)magnify(Math.log2(now.d/prev.d),prev.x,prev.y);
    move(now.x-prev.x,now.y-prev.y);
  };
  surface.onpointerup=surface.onpointercancel=e=>pointers.delete(e.pointerId);
  surface.addEventListener('click',e=>{
    if(moved&&e.detail){e.preventDefault();e.stopPropagation()}
    else if(!e.target.closest('button'))select();
  },true);
  window.addEventListener('keydown',e=>{
    if(!dialog.open)return;
    e.stopImmediatePropagation();
    if(e.key==='Escape'){e.preventDefault();back();return}
    if(!e.target.closest('#mapSurface'))return;
    const delta={ArrowLeft:[70,0],ArrowRight:[-70,0],ArrowUp:[0,70],ArrowDown:[0,-70]}[e.key];
    if(delta){e.preventDefault();move(...delta)}
    if(['+','=','-'].includes(e.key))magnify(e.key==='-'?-1:1);
  },true);
  return {show,sync,info,back};
}
return {valid,create,extent,project,clusters};
})();
