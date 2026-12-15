'use strict';
// Camera & lens EXIF normalization, cross-filtering aggregation, and Filmer-style
// monochrome metallic miniature product SVG generator shared across all platforms.
window.PhotoGear=(()=>{
  const NONE='__none__';
  const esc=s=>String(s??'').replace(/[&<>"']/g,c=>({'&':'&amp;','<':'&lt;','>':'&gt;','"':'&quot;',"'":'&#39;'}[c]));
  const clamp=(v,lo,hi)=>Math.max(lo,Math.min(hi,v));
  const r1=v=>Math.round(v*10)/10;
  const byZh=new Intl.Collator('zh-Hans-CN',{numeric:true,sensitivity:'base'});

  function clean(raw){
    if(raw==null)return '';
    const s=String(raw).replace(/\0/g,' ').trim().replace(/\s{2,}/g,' ');
    if(!s||!/[^-]/.test(s)||/^(unknown|n\/a)$/i.test(s))return '';
    return s;
  }

  const ALIASES=[
    [/^ILCE-7RM5$/i,'α7R V'],[/^ILCE-7RM4A?$/i,'α7R IV'],[/^ILCE-7RM3A?$/i,'α7R III'],
    [/^ILCE-7M4$/i,'α7 IV'],[/^ILCE-7M3$/i,'α7 III'],[/^ILCE-7M2$/i,'α7 II'],
    [/^ILCE-7CM2$/i,'α7C II'],[/^ILCE-7CR$/i,'α7CR'],[/^ILCE-7C$/i,'α7C'],
    [/^ILCE-7SM3$/i,'α7S III'],[/^ILCE-9M3$/i,'α9 III'],[/^ILCE-9M2$/i,'α9 II'],[/^ILCE-9$/i,'α9'],
    [/^ILCE-1M2$/i,'α1 II'],[/^ILCE-1$/i,'α1'],
    [/^ILCE-6700$/i,'α6700'],[/^ILCE-6600$/i,'α6600'],[/^ILCE-6400$/i,'α6400'],[/^ILCE-6100$/i,'α6100'],[/^ILCE-6000$/i,'α6000']
  ];

  const CAM_RULES=[
    {re:/\bX100(?:VI|V|F|T|S)?\b/i, sym:'cam-rf-fixed', cat:'旁轴定焦'},
    {re:/\bX-T50\b/i, sym:'cam-fuji-xt50', cat:'复古微单'},
    {re:/\bGFX\s*50R\b/i, sym:'cam-fuji-gfx50r', cat:'旁轴中画幅'},
    {re:/(?:\bROLLEIFLEX\b|\bROLLEI\s*(?:3\.5|2\.8)|禄来)/i, sym:'cam-rollei-tlr', cat:'双反胶片机'},
    {re:/(?:\bHEXAR(?:\s*AF)?\b|\bKONICA\s*HEXAR\b|柯尼卡.*巧思|巧思\s*AF)/i, sym:'cam-konica-hexar', cat:'旁轴胶片机'},
    {re:/(?:\bTC-?1\b|\bMINOLTA\s*TC-?1\b|美能达\s*TC-?1)/i, sym:'cam-minolta-tc1', cat:'钛金属便携机'},
    {re:/\bLEICA\s*(?:M\d+|Q\d*|CL|TL)/i, sym:'cam-leica-m', cat:'旁轴微单'},
    {re:/\b(?:35-?S|35DC|35RC|35SP|35UC|TRIP\s*35|OLYMPUS\s*35|ACE\b|QL17|HI-MATIC|CONTAX\s*G\d)\b/i, sym:'cam-rf-ilt', cat:'经典旁轴'},
    {re:/\b(?:X-PRO\d*|X-E\d+|X-M\d+|X-A\d+|ILCE-7C|ILCE-6\d{3}|ILCE-5\d{3}|α7C|α6\d{3}|ZV-E\d+|GX\d+|PEN-F|E-P\d+)\b/i, sym:'cam-rf-ilt', cat:'旁轴微单'},
    {re:/\b(?:X-T\d+|Z\s*FC|Z\s*F\b|NIKON\s*DF|OM-[15]\b|E-M\d+|PEN\s|PENTAX\s*K)/i, sym:'cam-retro-slr', cat:'复古微单'},
    {re:/\b(?:Z\s*9|EOS\s*R[13]\b|EOS-1D|NIKON\s*D[3456]\b)/i, sym:'cam-flagship', cat:'方块旗舰'},
    {re:/\b(?:GFX\d+|X2D|X1D|907X|HASSELBLAD|PENTAX\s*645|PHASE\s*ONE)\b/i, sym:'cam-medium', cat:'中画幅'},
    {re:/\b(?:GR\s*III|GR\s*II\b|GR\s*IV|RICOH\s*GR|DSC-RX1|DSC-RX100|RX100|ZV-1|POWERSHOT\s*G\d|X70\b|XF10\b|AF-1|MJU|μ\[mju\])\b/i, sym:'cam-compact', cat:'便携卡片'},
    {re:/\b(?:MAVIC|DJI\s*AIR|DJI\s*MINI|FC\d{4}|PHANTOM|INSPIRE)\b/i, sym:'cam-drone', cat:'航拍无人机'},
    {re:/\b(?:OSMO\s*POCKET|POCKET\s*[23])\b/i, sym:'cam-gimbal', cat:'云台相机'},
    {re:/\b(?:GOPRO|HERO\d+|OSMO\s*ACTION|ACTION\s*[345]|INSTA360|ACE\s*PRO)\b/i, sym:'cam-action', cat:'运动相机'},
    {re:/\b(?:EOS\s*R\d|EOS\s*RP|EOS\s*\d+D|CANON\s*EOS)\b/i, sym:'cam-canon-r', cat:'专业微单'},
    {re:/\b(?:ILCE-7|ILCE-9|ILCE-1|ILCE-FX|α7|α9|α1|NIKON\s*Z\s*\d|NIKON\s*D\d|X-H\d|X-S\d|DC-S\d|DMC-GH|DC-GH|DC-G\d|LUMIX|LEICA\s*SL|SL[23]\b|SIGMA\s*FP|SONY)\b/i, sym:'cam-mirrorless', cat:'专业微单'},
    {re:/\bIPHONE.*PRO\b/i, sym:'phone-pro-triple', cat:'智能手机', phone:true},
    {re:/\bIPHONE\b/i, sym:'phone-dual', cat:'智能手机', phone:true},
    {re:/\b(?:PURA\s*\d+|HUAWEI\s*P70)\b/i, sym:'phone-triangle', cat:'智能手机', phone:true},
    {re:/\b(?:SM-S9\d{2}|GALAXY\s*S\d+\s*ULTRA)\b/i, sym:'phone-vertical', cat:'智能手机', phone:true},
    {re:/\bPIXEL\b/i, sym:'phone-bar', cat:'智能手机', phone:true},
    {re:/\b(?:XIAOMI|REDMI|MI\s*\d|VIVO|IQOO|OPPO|FIND\s*X|ONEPLUS|REALME|HUAWEI|MATE\s*\d|HONOR|MAGIC\s*\d|2[2-6]\d{2}[0-9A-Z]{4,})\b/i, sym:'phone-round-island', cat:'智能手机', phone:true},
    {re:/\b(?:SM-[A-Z0-9]+|RMX\d+|CPH\d+|V2\d{3}|GALAXY|ANDROID|SMARTPHONE|MOBILE)\b/i, sym:'phone-generic', cat:'智能手机', phone:true}
  ];

  function shortCameraName(full){
    for(const [re,alias] of ALIASES){
      if(re.test(full))return alias;
    }
    const stripped=full
      .replace(/^(?:FUJIFILM|SONY|CANON|NIKON\s*CORPORATION|NIKON|RICOH\s*IMAGING\s*COMPANY,?\s*LTD\.?|RICOH|PANASONIC|OLYMPUS\s*IMAGING\s*CORP\.?|OM\s*DIGITAL\s*SOLUTIONS|LEICA\s*CAMERA\s*AG|HASSELBLAD|APPLE)\s+/i,'')
      .trim();
    for(const [re,alias] of ALIASES){
      if(re.test(stripped))return alias;
    }
    return stripped.length>=3?stripped:full;
  }

  function cameraKey(photo){
    const raw=clean(photo?.info?.camera);
    return raw?raw.toUpperCase():NONE;
  }

  function cameraSpec(raw){
    const full=clean(raw);
    if(!full)return {key:NONE,fullName:'未记录设备',shortName:'未记录设备',symbol:'cam-unknown',category:'未记录设备',isPhone:false,unknown:true};
    const key=full.toUpperCase();
    for(const rule of CAM_RULES){
      if(rule.re.test(full)){
        return {
          key,fullName:full,shortName:shortCameraName(full),
          symbol:rule.sym,category:rule.cat,isPhone:!!rule.phone,unknown:false
        };
      }
    }
    return {key,fullName:full,shortName:shortCameraName(full),symbol:'cam-generic',category:'数码相机',isPhone:false,unknown:false};
  }

  function formatLensDisplay(raw){
    return raw
      .replace(/([A-Za-z])(\d+(?:\.\d+)?mm)/g,'$1 $2')
      .replace(/(mm)(F?\d)/gi,'$1 $2')
      .replace(/\bf\/(\d)/gi,'F$1')
      .replace(/\b1:(\d)/g,'F$1')
      .replace(/\s{2,}/g,' ')
      .trim();
  }

  function parseLensMetrics(raw){
    let fmin=null,fmax=null,maxF=null;
    const zoom=raw.match(/(\d+(?:\.\d+)?)\s*[-–~]\s*(\d+(?:\.\d+)?)\s*mm/i);
    if(zoom){fmin=parseFloat(zoom[1]);fmax=parseFloat(zoom[2])}
    else{
      const single=raw.match(/(\d+(?:\.\d+)?)\s*mm/i);
      if(single){fmin=fmax=parseFloat(single[1])}
    }
    const ap=raw.match(/(?:F\/?|f\/|1:)(\d+(?:\.\d+)?)/i);
    if(ap)maxF=parseFloat(ap[1]);
    return {fmin,fmax,maxF,isZoom:fmin!=null&&fmax!=null&&fmax>fmin+0.5};
  }

  function lensKey(photo){
    const raw=clean(photo?.info?.lens);
    if(!raw)return NONE;
    return raw.toUpperCase().replace(/\s+/g,' ');
  }

  function lensSpec(raw,cameraRaw){
    const full=clean(raw);
    if(!full)return {key:NONE,fullName:'未记录镜头',shortName:'未记录镜头',symbol:'lens-unknown',category:'未记录镜头',metrics:null,parametric:null,unknown:true};
    const key=full.toUpperCase().replace(/\s+/g,' ');
    const display=formatLensDisplay(full);
    const cam=cameraRaw?cameraSpec(cameraRaw):null;
    const m=parseLensMetrics(full);
    const phoneLens=(cam&&cam.isPhone)||/\b(?:iPhone|Pixel|back\s+(?:triple|dual|wide|telephoto)|front\s+(?:TrueDepth|camera)|main\s+camera)\b/i.test(full)||(m.fmax!=null&&m.fmax<9&&!/fisheye/i.test(full));
    if(phoneLens){
      return {key,fullName:full,shortName:display,symbol:'lens-phone',category:'手机镜头',metrics:m,parametric:null,unknown:false};
    }
    // Fujinon XF 16-55mm F2.8 R LM WR II dedicated studio icon
    if(/(?:XF\s*16-?55.*(?:II|2\b|二代)|16-?55\s*mm.*(?:WR\s*II|F2\.8.*\bII\b)|1655\s*(?:二代|II))/i.test(full)){
      return {
        key,fullName:full,shortName:display,symbol:'lens-xf-1655-ii',category:'标准变焦',metrics:m,unknown:false,
        parametric:{type:'xf-1655-ii'}
      };
    }
    // Iconic pro white/silver telephoto barrels (Sony GM/G & Canon L 70-200/100-400/200-600/etc.)
    const whiteBarrel=/\b(?:GM|G|RF|EF)\b/i.test(full)&&/(?:70-200|100-400|100-500|200-600|200-800|300\s*mm|400\s*mm|500\s*mm|600\s*mm)/i.test(full);
    const hasRing=/\b(?:R|WR|LM|GM|APO|L|S|ART)\b/i.test(full);

    if((m.fmax!=null&&m.fmax>=300)||/(?:100-400|100-500|150-600|200-600|150-500|180-600|300\s*mm|400\s*mm|500\s*mm|600\s*mm)/i.test(full)){
      const fmax=m.fmax||400;
      return {
        key,fullName:full,shortName:display,symbol:'lens-super-tele',category:'超远摄',metrics:m,unknown:false,
        parametric:{type:'super-tele',L:r1(clamp(39+(fmax-300)/45,39,46)),H:r1(clamp(19.5+(fmax-300)/100,19.5,23)),white:whiteBarrel,collar:true}
      };
    }
    if((m.isZoom&&m.fmax>=100&&m.fmin>=45)||/(?:70-200|50-140|70-300|35-150|55-200|70-180)/i.test(full)){
      const fmax=m.fmax||200;
      return {
        key,fullName:full,shortName:display,symbol:'lens-tele-zoom',category:'长焦变焦',metrics:m,unknown:false,
        parametric:{type:'tele-zoom',L:r1(clamp(34+(fmax-100)/20,34,42)),H:17.5,white:whiteBarrel,collar:fmax>=135}
      };
    }
    if(/\b(?:MACRO|MICRO|MC|微距)\b/i.test(full)){
      return {
        key,fullName:full,shortName:display,symbol:'lens-macro',category:'微距镜头',metrics:m,unknown:false,
        parametric:{type:'macro',L:32,H:18.5}
      };
    }
    if(m.fmin!=null&&m.fmin<=20&&(!m.isZoom||m.fmax<=40)){
      const B=r1(clamp(5.2+(20-m.fmin)/3.5,5.2,8));
      return {
        key,fullName:full,shortName:display,symbol:'lens-ultrawide',category:'超广角',metrics:m,unknown:false,
        parametric:{type:'ultrawide',L:32,H:21,B}
      };
    }
    if(!m.isZoom&&m.maxF!=null&&m.maxF<=1.5){
      const H=r1(clamp(22+(1.8-m.maxF)*8,22,27));
      const L=r1(clamp(26+(m.fmin||50)/10,26,34));
      const B=r1(clamp(4.5+(1.8-m.maxF)*4.5,4.5,7.2));
      return {
        key,fullName:full,shortName:display,symbol:'lens-fast-prime',category:'大光圈定焦',metrics:m,unknown:false,
        parametric:{type:'fast-prime',L,H,B,apRing:hasRing}
      };
    }
    if(!m.isZoom&&(/\b(?:PANCAKE|PZ)\b/i.test(full)||(m.fmin!=null&&m.fmin<=45&&m.maxF!=null&&m.maxF>=2.5&&!/\b(?:MACRO|TS-E|PC)\b/i.test(full)))){
      return {
        key,fullName:full,shortName:display,symbol:'lens-pancake',category:'饼干头',metrics:m,unknown:false,
        parametric:{type:'pancake',L:16.5,H:19}
      };
    }
    if(m.isZoom){
      const fmax=m.fmax||70;
      const H=m.maxF!=null&&m.maxF<=2.8?21.5:19;
      const L=r1(clamp(29+fmax/14,29,38));
      return {
        key,fullName:full,shortName:display,symbol:'lens-std-zoom',category:'标准变焦',metrics:m,unknown:false,
        parametric:{type:'std-zoom',L,H}
      };
    }
    if(m.fmin!=null){
      const L=r1(clamp(22+m.fmin/6,22,32));
      const H=m.maxF!=null&&m.maxF<=2?20.5:18.5;
      return {
        key,fullName:full,shortName:display,symbol:'lens-compact-prime',category:'定焦镜头',metrics:m,unknown:false,
        parametric:{type:'compact-prime',L,H,apRing:hasRing}
      };
    }
    return {
      key,fullName:full,shortName:display,symbol:'lens-generic',category:'镜头',metrics:m,unknown:false,
      parametric:{type:'compact-prime',L:26,H:19,apRing:false}
    };
  }

  function renderArt(artKey,symbol,cls){
    const c='gearImg'+(cls?' '+cls:'');
    const src=window.PhotoGearArt&&window.PhotoGearArt[artKey];
    if(src){
      return '<img class="'+c+'" data-symbol="'+esc(symbol)+'" src="'+src+'" alt="" draggable="false" decoding="async">';
    }
    const fallback=symbol==='lens-unknown'?'lens-unknown':'cam-unknown';
    return '<svg class="'+c+'" data-symbol="'+esc(symbol)+'" viewBox="0 0 64 48" aria-hidden="true"><use href="#'+fallback+'"/></svg>';
  }

  function lensArtKey(spec){
    if(spec.unknown)return 'lens-unknown';
    if(spec.symbol==='lens-phone')return 'lens-phone';
    if(spec.symbol==='lens-xf-1655-ii')return 'lens-xf-1655-ii';
    const p=spec.parametric;
    if(!p)return 'lens-compact-prime';
    if(p.type==='super-tele')return p.white?'lens-super-tele-white':'lens-super-tele';
    if(p.type==='tele-zoom')return p.white?'lens-tele-zoom-white':'lens-super-tele';
    if(p.type==='macro')return 'lens-macro';
    if(p.type==='ultrawide')return 'lens-ultrawide';
    if(p.type==='fast-prime')return 'lens-fast-prime';
    if(p.type==='pancake')return 'lens-pancake';
    if(p.type==='std-zoom')return 'lens-std-zoom';
    return 'lens-compact-prime';
  }

  function renderLensSvg(spec,cls=''){
    return renderArt(lensArtKey(spec),spec.symbol,cls);
  }

  function renderCameraSvg(spec,cls=''){
    return renderArt(spec.unknown?'cam-unknown':spec.symbol,spec.symbol,cls);
  }

  function formatQty(n){return n>=1000?(n/1000).toFixed(1).replace(/\.0$/,'')+'k':String(n)}

  function summarize(scopedPhotos,activeCamera,activeLens){
    const camMap=new Map(), lensMap=new Map();
    for(const p of scopedPhotos){
      const ck=cameraKey(p), lk=lensKey(p);
      if(!activeLens||lk===activeLens){
        let entry=camMap.get(ck);
        if(!entry){entry={...cameraSpec(p.info?.camera),count:0};camMap.set(ck,entry)}
        entry.count++;
      }
      if(!activeCamera||ck===activeCamera){
        let entry=lensMap.get(lk);
        if(!entry){entry={...lensSpec(p.info?.lens,p.info?.camera),count:0};lensMap.set(lk,entry)}
        entry.count++;
      }
    }
    const sortList=map=>Array.from(map.values()).sort((a,b)=>{
      if(a.unknown!==b.unknown)return a.unknown?1:-1;
      return b.count-a.count||byZh.compare(a.shortName,b.shortName);
    });
    return {cameras:sortList(camMap),lenses:sortList(lensMap)};
  }

  // Visual dropdown filter bar rendered at the top of the "设备与镜头" view.
  function mountBar(host,handlers){
    if(!host)return {sync(){},close(){return false},isOpen(){return false}};
    host.innerHTML=
      '<div class="gearFilters">'+
        '<button type="button" id="cameraPick" class="gearPick" data-pick="camera" aria-haspopup="listbox" aria-expanded="false"></button>'+
        '<button type="button" id="lensPick" class="gearPick" data-pick="lens" aria-haspopup="listbox" aria-expanded="false"></button>'+
        '<button type="button" id="clearGearBar" class="gearReset" hidden>重置筛选</button>'+
      '</div>'+
      '<div id="gearMenu" class="gearMenu" role="listbox" hidden></div>';
    const camBtn=host.querySelector('#cameraPick');
    const lensBtn=host.querySelector('#lensPick');
    const clearBtn=host.querySelector('#clearGearBar');
    const menu=host.querySelector('#gearMenu');
    let openKind=null, state={visible:false,total:0,cameras:[],lenses:[],activeCamera:null,activeLens:null};
    const dropIco='<svg class="ico drop" aria-hidden="true"><use href="#down"/></svg>';
    const checkIco='<svg class="ico tick" aria-hidden="true"><use href="#check"/></svg>';

    function triggerHtml(kind,items,activeKey){
      const active=activeKey?items.find(x=>x.key===activeKey):null;
      const spec=active||(kind==='camera'?cameraSpec(''):lensSpec(''));
      const art=kind==='camera'?renderCameraSvg(spec):renderLensSvg(spec);
      const label=active?active.shortName:(kind==='camera'?'全部设备':'全部镜头');
      const scopeTotal=items.reduce((n,x)=>n+x.count,0);
      const count=active?active.count:scopeTotal;
      return art+'<span class="pickText"><b>'+esc(label)+'</b><small>'+formatQty(count)+'</small></span>'+dropIco;
    }

    function renderMenu(kind){
      const isCam=kind==='camera';
      const items=isCam?state.cameras:state.lenses;
      const activeKey=isCam?state.activeCamera:state.activeLens;
      const scopeTotal=items.reduce((n,x)=>n+x.count,0);
      const allSpec=isCam?cameraSpec(''):lensSpec('');
      const allArt=isCam?renderCameraSvg(allSpec):renderLensSvg(allSpec);
      const allActive=!activeKey;
      const head='<button type="button" class="gearOpt'+(allActive?' active':'')+'" role="option" data-key="" aria-selected="'+allActive+'">'+
        '<span class="optArt">'+allArt+'</span>'+
        '<span class="optMeta"><b>'+(isCam?'全部设备':'全部镜头')+'</b><small>共 '+items.length+' 项 · '+scopeTotal+' 张</small></span>'+
        '<span class="optQty">'+formatQty(scopeTotal)+'</span>'+(allActive?checkIco:'')+'</button>';
      const body=items.map(item=>{
        const on=activeKey===item.key;
        const art=isCam?renderCameraSvg(item):renderLensSvg(item);
        return '<button type="button" class="gearOpt'+(on?' active':'')+(item.unknown?' unknown':'')+'" role="option" data-key="'+esc(item.key)+'" aria-selected="'+on+'" title="'+esc(item.fullName)+'">'+
          '<span class="optArt">'+art+'</span>'+
          '<span class="optMeta"><b>'+esc(item.shortName)+'</b><small>'+esc(item.category)+'</small></span>'+
          '<span class="optQty">'+formatQty(item.count)+'</span>'+(on?checkIco:'')+'</button>';
      }).join('');
      menu.innerHTML=head+body;
      menu.setAttribute('aria-label',isCam?'选择设备':'选择镜头');
      menu.dataset.kind=kind;
    }

    function positionMenu(btn){
      if(window.matchMedia('(max-width:560px)').matches){
        menu.style.left='';
        return;
      }
      const hostRect=host.getBoundingClientRect();
      const btnRect=btn.getBoundingClientRect();
      const menuW=Math.min(340,Math.max(260,hostRect.width-24));
      const left=Math.max(12,Math.min(btnRect.left-hostRect.left,hostRect.width-menuW-12));
      menu.style.left=Math.round(left)+'px';
    }

    function close(){
      if(!openKind)return false;
      openKind=null;
      menu.hidden=true;
      camBtn.setAttribute('aria-expanded','false');
      lensBtn.setAttribute('aria-expanded','false');
      return true;
    }

    function open(kind){
      if(openKind===kind){close();return}
      openKind=kind;
      camBtn.setAttribute('aria-expanded',String(kind==='camera'));
      lensBtn.setAttribute('aria-expanded',String(kind==='lens'));
      renderMenu(kind);
      menu.hidden=false;
      positionMenu(kind==='camera'?camBtn:lensBtn);
      menu.querySelector('.gearOpt.active')?.scrollIntoView({block:'nearest'});
    }

    function sync(next){
      state={...state,...next};
      host.hidden=!state.visible;
      if(!state.visible){close();return}
      camBtn.innerHTML=triggerHtml('camera',state.cameras,state.activeCamera);
      camBtn.classList.toggle('active',!!state.activeCamera);
      camBtn.title=state.activeCamera?(state.cameras.find(x=>x.key===state.activeCamera)?.fullName||state.activeCamera):'按拍摄设备筛选';
      lensBtn.innerHTML=triggerHtml('lens',state.lenses,state.activeLens);
      lensBtn.classList.toggle('active',!!state.activeLens);
      lensBtn.title=state.activeLens?(state.lenses.find(x=>x.key===state.activeLens)?.fullName||state.activeLens):'按镜头型号筛选';
      clearBtn.hidden=!state.activeCamera&&!state.activeLens;
      if(openKind)renderMenu(openKind);
    }

    camBtn.addEventListener('click',()=>open('camera'));
    lensBtn.addEventListener('click',()=>open('lens'));
    clearBtn.addEventListener('click',()=>{close();handlers.onClear?.()});
    menu.addEventListener('click',e=>{
      const opt=e.target.closest('.gearOpt');
      if(!opt)return;
      const kind=openKind;
      const key=opt.dataset.key||null;
      close();
      handlers.onSelect?.(kind,key);
    });
    document.addEventListener('pointerdown',e=>{
      if(openKind&&!host.contains(e.target))close();
    });
    window.addEventListener('resize',()=>{
      if(openKind)positionMenu(openKind==='camera'?camBtn:lensBtn);
    });
    return {sync,close,isOpen:()=>!!openKind};
  }

  return {
    NONE,clean,cameraKey,lensKey,cameraSpec,lensSpec,
    renderCameraSvg,renderLensSvg,formatQty,summarize,mountBar,esc
  };
})();
