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

  // Map opaque internal manufacturer model codes (e.g. OPPO EXIF Model codes) to friendly commercial names
  // so both filter grouping and photo info display the recognizable model name.
  const MODEL_CODES=[
    [/^(?:OPPO\s+)?PLP1[12]0$/i,'OPPO Find N6'],
    [/^(?:OPPO\s+)?PKH1[12]0$/i,'OPPO Find N5'],
    [/^(?:OPPO\s+)?PHN110$/i,'OPPO Find N3'],
    [/^(?:OPPO\s+)?PKU110$/i,'OPPO Find X8 Ultra'],
    [/^(?:OPPO\s+)?PKC1[13]0$/i,'OPPO Find X8 Pro'],
    [/^(?:OPPO\s+)?PKB110$/i,'OPPO Find X8'],
    [/^(?:OPPO\s+)?PHY110$/i,'OPPO Find X7 Ultra']
  ];

  function resolveModelCode(raw){
    const s=clean(raw);
    if(!s)return '';
    for(const [re,name] of MODEL_CODES){
      if(re.test(s))return name;
    }
    return s;
  }

  const ALIASES=[
    [/^ILCE-7RM5$/i,'α7R V'],[/^ILCE-7RM4A?$/i,'α7R IV'],[/^ILCE-7RM3A?$/i,'α7R III'],
    [/^ILCE-7M4$/i,'α7 IV'],[/^ILCE-7M3$/i,'α7 III'],[/^ILCE-7M2$/i,'α7 II'],
    [/^ILCE-7CM2$/i,'α7C II'],[/^ILCE-7CR$/i,'α7CR'],[/^ILCE-7C$/i,'α7C'],
    [/^ILCE-7SM3$/i,'α7S III'],[/^ILCE-9M3$/i,'α9 III'],[/^ILCE-9M2$/i,'α9 II'],[/^ILCE-9$/i,'α9'],
    [/^ILCE-1M2$/i,'α1 II'],[/^ILCE-1$/i,'α1'],
    [/^ILCE-6700$/i,'α6700'],[/^ILCE-6600$/i,'α6600'],[/^ILCE-6400$/i,'α6400'],[/^ILCE-6100$/i,'α6100'],[/^ILCE-6000$/i,'α6000'],
    [/^GFX\s*100S\s*II$/i,'GFX100S II'],[/^GFX\s*100S$/i,'GFX100S'],[/^GFX\s*50R$/i,'GFX 50R']
  ];

  const CAM_RULES=[
    {re:/\bX100(?:VI|V|F|T|S)?\b/i, sym:'cam-rf-fixed', cat:'旁轴定焦'},
    {re:/\bX-T50\b/i, sym:'cam-fuji-xt50', cat:'复古微单'},
    {re:/\bGFX\s*100S(?:\s*II)?\b/i, sym:'cam-fuji-gfx100s', cat:'中画幅微单'},
    {re:/\bGFX\s*50R\b/i, sym:'cam-fuji-gfx50r', cat:'旁轴中画幅'},
    {re:/(?:\bROLLEIFLEX\b|\bROLLEI\s*(?:3\.5|2\.8)|禄来)/i, sym:'cam-rollei-tlr', cat:'双反胶片机'},
    {re:/(?:\bHEXAR(?:\s*AF)?\b|\bKONICA\s*HEXAR\b|柯尼卡.*巧思|巧思\s*AF)/i, sym:'cam-konica-hexar', cat:'旁轴胶片机'},
    {re:/(?:\bTC-?1\b|\bMINOLTA\s*TC-?1\b|美能达\s*TC-?1)/i, sym:'cam-minolta-tc1', cat:'钛金属便携机'},
    {re:/(?:\bAUTOBOY\s*TELE\s*6\b|\bSURE\s*SHOT\s*MULTI[\s-]*TELE\b|\bPRIMA\s*TELE\b)/i, sym:'cam-canon-autoboy-tele6', cat:'双焦胶片便携机'},
    {re:/\bLEICA\s*(?:M\d+|Q\d*|CL|TL)/i, sym:'cam-leica-m', cat:'旁轴微单'},
    {re:/\b(?:35-?S|35DC|35RC|35SP|35UC|TRIP\s*35|OLYMPUS\s*35|ACE\b|QL17|HI-MATIC|CONTAX\s*G\d)\b/i, sym:'cam-rf-ilt', cat:'经典旁轴'},
    {re:/\b(?:X-PRO\d*|X-E\d+|X-M\d+|X-A\d+|ILCE-7C|ILCE-6\d{3}|ILCE-5\d{3}|α7C|α6\d{3}|ZV-E\d+|GX\d+|PEN-F|E-P\d+)\b/i, sym:'cam-rf-ilt', cat:'旁轴微单'},
    {re:/\b(?:X-T\d+|Z\s*FC|Z\s*F\b|NIKON\s*DF|OM-[15]\b|E-M\d+|PEN\s|PENTAX\s*K)/i, sym:'cam-retro-slr', cat:'复古微单'},
    {re:/\b(?:Z\s*9|EOS\s*R[13]\b|EOS-1D|NIKON\s*D[3456]\b)/i, sym:'cam-flagship', cat:'方块旗舰'},
    {re:/\b(?:GFX\s*\d+|X2D|X1D|907X|HASSELBLAD|PENTAX\s*645|PHASE\s*ONE)\b/i, sym:'cam-medium', cat:'中画幅'},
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
    {re:/\b(?:FIND\s*N\d*|PLP1[12]0|PKH1[12]0|PHN110)\b/i, sym:'phone-oppo-find-n6', cat:'折叠屏手机', phone:true},
    {re:/\b(?:XIAOMI|REDMI|MI\s*\d|VIVO|IQOO|OPPO|FIND\s*X|ONEPLUS|REALME|HUAWEI|MATE\s*\d|HONOR|MAGIC\s*\d|PKU110|PKC1[13]0|PKB110|PHY110|2[2-6]\d{2}[0-9A-Z]{4,})\b/i, sym:'phone-round-island', cat:'智能手机', phone:true},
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
    const resolved=resolveModelCode(photo?.info?.camera);
    return resolved?resolved.toUpperCase():NONE;
  }

  function cameraSpec(raw){
    const rawClean=clean(raw);
    if(!rawClean)return {key:NONE,fullName:'未记录设备',shortName:'未记录设备',rawName:'',symbol:'cam-unknown',category:'未记录设备',isPhone:false,unknown:true};
    const full=resolveModelCode(rawClean);
    const key=full.toUpperCase();
    for(const rule of CAM_RULES){
      if(rule.re.test(full)||rule.re.test(rawClean)){
        return {
          key,fullName:full,shortName:shortCameraName(full),rawName:rawClean,
          symbol:rule.sym,category:rule.cat,isPhone:!!rule.phone,unknown:false
        };
      }
    }
    return {key,fullName:full,shortName:shortCameraName(full),rawName:rawClean,symbol:'cam-generic',category:'数码相机',isPhone:false,unknown:false};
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
    // Zhongyi Optics Mitakon Speedmaster 65mm F1.4 (GFX) dedicated studio icon
    if(/(?:(?:MITAKON|ZHONGYI|ZY\s*OPTICS|SPEEDMASTER|中一(?:光学)?).*65\s*(?:mm)?\b|65\s*mm.*(?:MITAKON|ZHONGYI|SPEEDMASTER|中一))/i.test(full)){
      return {
        key,fullName:full,shortName:display,symbol:'lens-mitakon-65',category:'中画幅手动定焦',metrics:m,unknown:false,
        parametric:{type:'mitakon-65'}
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
    if(spec.symbol==='lens-mitakon-65')return 'lens-mitakon-65';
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

  function filmKey(photo){
    return window.PhotoFilm?window.PhotoFilm.filmKey(photo):NONE;
  }
  function filmSpec(raw){
    if(window.PhotoFilm)return window.PhotoFilm.filmSpec(raw);
    const full=clean(raw);
    return full
      ?{key:full.toUpperCase().replace(/\s+/g,' '),fullName:full,shortName:full,category:'胶片型号',unknown:false,format:'135',accent:'#e2a634'}
      :{key:NONE,fullName:'未记录胶片',shortName:'未记录胶片',category:'胶片型号',unknown:true,format:'',accent:'#9a9ea6'};
  }
  function renderFilmSvg(spec,cls=''){
    return window.PhotoFilm?window.PhotoFilm.renderFilmSvg(spec,cls):'';
  }

  function summarize(scopedPhotos,activeCamera,activeLens,activeFilm=null){
    const camMap=new Map(), lensMap=new Map(), filmMap=new Map();
    for(const p of scopedPhotos){
      const ck=cameraKey(p), lk=lensKey(p), fk=filmKey(p);
      if((!activeLens||lk===activeLens)&&(!activeFilm||fk===activeFilm)){
        let entry=camMap.get(ck);
        if(!entry){entry={...cameraSpec(p.info?.camera),count:0};camMap.set(ck,entry)}
        entry.count++;
      }
      if((!activeCamera||ck===activeCamera)&&(!activeFilm||fk===activeFilm)){
        let entry=lensMap.get(lk);
        if(!entry){entry={...lensSpec(p.info?.lens,p.info?.camera),count:0};lensMap.set(lk,entry)}
        entry.count++;
      }
      if((!activeCamera||ck===activeCamera)&&(!activeLens||lk===activeLens)){
        let entry=filmMap.get(fk);
        if(!entry){entry={...filmSpec(p.info?.film),count:0};filmMap.set(fk,entry)}
        entry.count++;
      }
    }
    const sortList=map=>Array.from(map.values()).sort((a,b)=>{
      if(a.unknown!==b.unknown)return a.unknown?1:-1;
      return b.count-a.count||byZh.compare(a.shortName,b.shortName);
    });
    return {cameras:sortList(camMap),lenses:sortList(lensMap),films:sortList(filmMap)};
  }

  // Visual dropdown filter bar rendered at the top of the "设备与镜头" view.
  function mountBar(host,handlers){
    if(!host)return {sync(){},close(){return false},isOpen(){return false}};
    host.innerHTML=
      '<div class="gearFilters">'+
        '<button type="button" id="cameraPick" class="gearPick" data-pick="camera" aria-haspopup="listbox" aria-expanded="false"></button>'+
        '<button type="button" id="lensPick" class="gearPick" data-pick="lens" aria-haspopup="listbox" aria-expanded="false"></button>'+
        '<button type="button" id="filmPick" class="gearPick" data-pick="film" aria-haspopup="listbox" aria-expanded="false" hidden></button>'+
        '<button type="button" id="clearGearBar" class="gearReset" hidden>重置筛选</button>'+
      '</div>'+
      '<div id="gearMenu" class="gearMenu" role="listbox" hidden></div>';
    const camBtn=host.querySelector('#cameraPick');
    const lensBtn=host.querySelector('#lensPick');
    const filmBtn=host.querySelector('#filmPick');
    const clearBtn=host.querySelector('#clearGearBar');
    const menu=host.querySelector('#gearMenu');
    let openKind=null, state={visible:false,total:0,cameras:[],lenses:[],films:[],activeCamera:null,activeLens:null,activeFilm:null,hasAnyFilm:false};
    const dropIco='<svg class="ico drop" aria-hidden="true"><use href="#down"/></svg>';
    const checkIco='<svg class="ico tick" aria-hidden="true"><use href="#check"/></svg>';

    function btnFor(kind){return kind==='camera'?camBtn:kind==='lens'?lensBtn:filmBtn}
    function artFor(kind,spec){return kind==='camera'?renderCameraSvg(spec):kind==='lens'?renderLensSvg(spec):renderFilmSvg(spec)}
    function emptySpec(kind){return kind==='camera'?cameraSpec(''):kind==='lens'?lensSpec(''):filmSpec('')}
    function allLabel(kind){return kind==='camera'?'全部设备':kind==='lens'?'全部镜头':'全部胶片'}

    function triggerHtml(kind,items,activeKey){
      const active=activeKey?items.find(x=>x.key===activeKey):null;
      const spec=active||emptySpec(kind);
      const art=artFor(kind,spec);
      const label=active?active.shortName:allLabel(kind);
      const scopeTotal=items.reduce((n,x)=>n+x.count,0);
      const count=active?active.count:scopeTotal;
      return art+'<span class="pickText"><b>'+esc(label)+'</b><small>'+formatQty(count)+'</small></span>'+dropIco;
    }

    function renderMenu(kind){
      const items=kind==='camera'?state.cameras:kind==='lens'?state.lenses:state.films;
      const activeKey=kind==='camera'?state.activeCamera:kind==='lens'?state.activeLens:state.activeFilm;
      const scopeTotal=items.reduce((n,x)=>n+x.count,0);
      const allArt=artFor(kind,emptySpec(kind));
      const allActive=!activeKey;
      const head='<button type="button" class="gearOpt'+(allActive?' active':'')+'" role="option" data-key="" aria-selected="'+allActive+'">'+
        '<span class="optArt">'+allArt+'</span>'+
        '<span class="optMeta"><b>'+allLabel(kind)+'</b><small>共 '+items.length+' 项 · '+scopeTotal+' 张</small></span>'+
        '<span class="optQty">'+formatQty(scopeTotal)+'</span>'+(allActive?checkIco:'')+'</button>';
      const body=items.map(item=>{
        const on=activeKey===item.key;
        const art=artFor(kind,item);
        return '<button type="button" class="gearOpt'+(on?' active':'')+(item.unknown?' unknown':'')+'" role="option" data-key="'+esc(item.key)+'" aria-selected="'+on+'" title="'+esc(item.fullName)+'">'+
          '<span class="optArt">'+art+'</span>'+
          '<span class="optMeta"><b>'+esc(item.shortName)+'</b><small>'+esc(item.category)+'</small></span>'+
          '<span class="optQty">'+formatQty(item.count)+'</span>'+(on?checkIco:'')+'</button>';
      }).join('');
      menu.innerHTML=head+body;
      menu.setAttribute('aria-label',kind==='camera'?'选择设备':kind==='lens'?'选择镜头':'选择胶片');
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
      filmBtn.setAttribute('aria-expanded','false');
      return true;
    }

    function open(kind){
      if(openKind===kind){close();return}
      openKind=kind;
      camBtn.setAttribute('aria-expanded',String(kind==='camera'));
      lensBtn.setAttribute('aria-expanded',String(kind==='lens'));
      filmBtn.setAttribute('aria-expanded',String(kind==='film'));
      renderMenu(kind);
      menu.hidden=false;
      positionMenu(btnFor(kind));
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
      const showFilm=!!(state.hasAnyFilm||state.activeFilm);
      filmBtn.hidden=!showFilm;
      if(showFilm){
        filmBtn.innerHTML=triggerHtml('film',state.films||[],state.activeFilm);
        filmBtn.classList.toggle('active',!!state.activeFilm);
        filmBtn.title=state.activeFilm?((state.films||[]).find(x=>x.key===state.activeFilm)?.fullName||state.activeFilm):'按胶片型号筛选';
      }else if(openKind==='film'){close()}
      clearBtn.hidden=!state.activeCamera&&!state.activeLens&&!state.activeFilm;
      if(openKind)renderMenu(openKind);
    }

    camBtn.addEventListener('click',()=>open('camera'));
    lensBtn.addEventListener('click',()=>open('lens'));
    filmBtn.addEventListener('click',()=>open('film'));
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
      if(openKind)positionMenu(btnFor(openKind));
    });
    return {sync,close,isOpen:()=>!!openKind};
  }

  const MAX_LENGTH=80;
  function normalizeInput(raw){
    if(raw==null)return '';
    const s=String(raw).normalize('NFKC').replace(/[\u0000-\u001f\u007f-\u009f]/g,ch=>/\s/.test(ch)?' ':'').replace(/\s+/g,' ').trim();
    return s;
  }

  // Curated popular camera bodies (including classic film & digital models with studio icons)
  // so users can pick directly without typing. Fixed-lens bodies include their built-in lens.
  const CAMERA_PRESETS=[
    {name:'Rolleiflex 3.5E2',kw:'禄来 双反 胶片 rollei tlr 120',fixedLens:'Planar 75mm F3.5'},
    {name:'Konica Hexar AF',kw:'柯尼卡 巧思 胶片 旁轴 konica hexar',fixedLens:'Konica 35mm F2'},
    {name:'Minolta TC-1',kw:'美能达 胶片 钛金属 minolta tc1',fixedLens:'G-Rokkor 28mm F3.5'},
    {name:'Canon Autoboy Tele 6',kw:'佳能 半格 双焦 胶片 傻瓜机 便携 canon autoboy tele6 tele 6 sure shot multi tele prima',fixedLens:'Canon 35mm/60mm F3.5-5.6'},
    {name:'FUJIFILM GFX100S',kw:'富士 中画幅 1亿像素 fuji gfx100s gfx 100s'},
    {name:'FUJIFILM GFX 50R',kw:'富士 中画幅 fuji gfx50r'},
    {name:'FUJIFILM X-T50',kw:'富士 微单 fuji xt50'},
    {name:'FUJIFILM X-T5',kw:'富士 微单 fuji xt5'},
    {name:'FUJIFILM X100VI',kw:'富士 旁轴 定焦 fuji x100vi x100',fixedLens:'Fujinon 23mm F2'},
    {name:'FUJIFILM X-Pro3',kw:'富士 旁轴 fuji xpro3'},
    {name:'FUJIFILM X-E4',kw:'富士 旁轴 fuji xe4'},
    {name:'FUJIFILM GFX100 II',kw:'富士 中画幅 fuji gfx100'},
    {name:'Leica M6',kw:'徕卡 胶片 旁轴 leica m6'},
    {name:'Leica M3',kw:'徕卡 胶片 旁轴 leica m3'},
    {name:'LEICA M11',kw:'徕卡 旁轴 数码 leica m11'},
    {name:'LEICA Q3',kw:'徕卡 定焦 leica q3',fixedLens:'Summilux 28mm F1.7'},
    {name:'RICOH GR III',kw:'理光 卡片 扫街 ricoh gr3',fixedLens:'GR Lens 18.3mm F2.8'},
    {name:'RICOH GR IIIx',kw:'理光 卡片 扫街 ricoh gr3x',fixedLens:'GR Lens 26.1mm F2.8'},
    {name:'Contax T2',kw:'康泰时 胶片 便携 contax t2',fixedLens:'Sonnar 38mm F2.8'},
    {name:'Contax G2',kw:'康泰时 胶片 旁轴 contax g2'},
    {name:'Nikon FM2',kw:'尼康 胶片 单反 nikon fm2'},
    {name:'Olympus OM-1',kw:'奥林巴斯 胶片 单反 olympus om1'},
    {name:'Hasselblad 500C/M',kw:'哈苏 中画幅 胶片 120 hasselblad'},
    {name:'Pentax 67',kw:'宾得 中画幅 胶片 120 pentax'},
    {name:'Mamiya 7',kw:'玛米亚 中画幅 胶片 旁轴 120 mamiya'},
    {name:'SONY ILCE-7M4',kw:'索尼 a7m4 a74 α7 IV 微单 sony'},
    {name:'SONY ILCE-7RM5',kw:'索尼 a7r5 α7R V 微单 sony'},
    {name:'SONY ILCE-7CM2',kw:'索尼 a7c2 α7C II 微单 sony'},
    {name:'SONY ILCE-6700',kw:'索尼 a6700 α6700 微单 sony'},
    {name:'Canon EOS R5',kw:'佳能 微单 canon r5'},
    {name:'Canon EOS R6 Mark II',kw:'佳能 微单 canon r62'},
    {name:'Canon EOS R8',kw:'佳能 微单 canon r8'},
    {name:'NIKON Z f',kw:'尼康 复古 微单 nikon zf'},
    {name:'NIKON Z 8',kw:'尼康 微单 nikon z8'},
    {name:'NIKON Z 6III',kw:'尼康 微单 nikon z63'},
    {name:'Hasselblad X2D 100C',kw:'哈苏 中画幅 hasselblad x2d'},
    {name:'OPPO Find N6',kw:'oppo find n6 折叠屏 哈苏 手机 plp110 plp120'},
    {name:'iPhone 16 Pro',kw:'苹果 手机 iphone 16 pro'},
    {name:'iPhone 15 Pro',kw:'苹果 手机 iphone 15 pro'}
  ];

  const LENS_PRESETS=[
    {name:'XF16-55mmF2.8 R LM WR II',kw:'富士 1655 二代 变焦 fuji xf'},
    {name:'Mitakon Speedmaster 65mm F1.4',kw:'中一光学 中一 65 65mm 1.4 中画幅 手动 gfx zhongyi mitakon speedmaster'},
    {name:'XF23mmF1.4 R LM WR',kw:'富士 23 1.4 定焦 fuji xf'},
    {name:'XF23mmF2 R WR',kw:'富士 23 2 定焦 fuji xf'},
    {name:'XF35mmF1.4 R',kw:'富士 35 1.4 定焦 fuji xf'},
    {name:'XF35mmF2 R WR',kw:'富士 35 2 定焦 fuji xf'},
    {name:'XF50mmF1.0 R WR',kw:'富士 50 1.0 大光圈 fuji xf'},
    {name:'XF56mmF1.2 R WR',kw:'富士 56 1.2 人像 fuji xf'},
    {name:'XF18-55mmF2.8-4 R LM OIS',kw:'富士 1855 套头 变焦 fuji xf'},
    {name:'XF70-300mmF4-5.6 R LM OIS WR',kw:'富士 70300 长焦 fuji xf'},
    {name:'GF50mmF3.5 R LM WR',kw:'富士 中画幅 饼干 fuji gf'},
    {name:'GF55mmF1.7 R WR',kw:'富士 中画幅 大光圈 标头 fuji gf 55'},
    {name:'GF45mmF2.8 R WR',kw:'富士 中画幅 定焦 fuji gf'},
    {name:'GF80mmF1.7 R WR',kw:'富士 中画幅 大光圈 fuji gf'},
    {name:'GF110mmF2 R LM WR',kw:'富士 中画幅 人像 fuji gf 110'},
    {name:'GF35-70mmF4.5-5.6 WR',kw:'富士 中画幅 变焦 fuji gf'},
    {name:'Canon 35mm/60mm F3.5-5.6',kw:'佳能 半格 双焦 胶片 autoboy tele 6 canon'},
    {name:'Planar 75mm F3.5',kw:'蔡司 禄来 双反 胶片 zeiss rollei'},
    {name:'Planar 80mm F2.8',kw:'蔡司 哈苏 禄来 中画幅 胶片 zeiss'},
    {name:'Konica 35mm F2',kw:'柯尼卡 巧思 胶片 konica hexar'},
    {name:'G-Rokkor 28mm F3.5',kw:'美能达 胶片 minolta tc1'},
    {name:'Sonnar 38mm F2.8',kw:'蔡司 康泰时 胶片 contax t2'},
    {name:'Planar 45mm F2',kw:'蔡司 康泰时 胶片 contax g'},
    {name:'Summilux-M 35mm F1.4 ASPH.',kw:'徕卡 35 1.4 旁轴 leica m'},
    {name:'Summicron-M 35mm F2 ASPH.',kw:'徕卡 35 2 旁轴 leica m'},
    {name:'Summilux-M 50mm F1.4 ASPH.',kw:'徕卡 50 1.4 旁轴 leica m'},
    {name:'Summicron-M 50mm F2',kw:'徕卡 50 2 旁轴 leica m'},
    {name:'FE 24-70mm F2.8 GM II',kw:'索尼 大三元 变焦 sony gm'},
    {name:'FE 35mm F1.4 GM',kw:'索尼 35 1.4 定焦 sony gm'},
    {name:'FE 50mm F1.2 GM',kw:'索尼 50 1.2 定焦 sony gm'},
    {name:'FE 50mm F1.4 GM',kw:'索尼 50 1.4 定焦 sony gm'},
    {name:'FE 85mm F1.4 GM II',kw:'索尼 85 1.4 人像 sony gm'},
    {name:'FE 70-200mm F2.8 GM OSS II',kw:'索尼 70200 长焦 白炮 sony gm'},
    {name:'FE 40mm F2.5 G',kw:'索尼 40 2.5 饼干 sony g'},
    {name:'RF24-70mm F2.8 L IS USM',kw:'佳能 大三元 变焦 canon rf'},
    {name:'RF50mm F1.2 L USM',kw:'佳能 50 1.2 大光圈 canon rf'},
    {name:'RF35mm F1.8 MACRO IS STM',kw:'佳能 35 1.8 微距 canon rf'},
    {name:'RF70-200mm F2.8 L IS USM',kw:'佳能 70200 长焦 白炮 canon rf'},
    {name:'NIKKOR Z 24-70mm f/2.8 S',kw:'尼康 大三元 变焦 nikon z'},
    {name:'NIKKOR Z 40mm f/2',kw:'尼康 40 2 饼干 nikon z'},
    {name:'NIKKOR Z 50mm f/1.8 S',kw:'尼康 50 1.8 定焦 nikon z'},
    {name:'NIKKOR Z 35mm f/1.8 S',kw:'尼康 35 1.8 定焦 nikon z'},
    {name:'SIGMA 35mm F1.4 DG DN | Art',kw:'适马 35 1.4 定焦 sigma art'},
    {name:'TAMRON 28-75mm F/2.8 Di III VXD G2',kw:'腾龙 2875 变焦 tamron'},
    {name:'VILTROX AF 27mm F1.2 Pro',kw:'唯卓仕 27 1.2 大光圈 viltrox'}
  ];

  // Shared single & batch camera/lens override & metadata write dialog.
  const SYNC_STORAGE_KEY='photoDesk.gearSyncFile';
  const RAW_EXTS=new Set(['raf','arw','nef','nrw','cr2','cr3','dng','orf','rw2','pef','srw']);
  function readSyncPref(){
    try{const v=localStorage.getItem(SYNC_STORAGE_KEY);return v==null?true:v!=='0';}catch{return true}
  }
  function saveSyncPref(on){
    try{localStorage.setItem(SYNC_STORAGE_KEY,on?'1':'0');}catch{}
  }
  function isJpegPhoto(p){return /\.jpe?g$/i.test(p?.file||p?.path||'')}
  function isRawPhoto(p){
    const name=String(p?.file||p?.path||'');
    const dot=name.lastIndexOf('.');
    return dot>=0&&RAW_EXTS.has(name.slice(dot+1).toLowerCase());
  }
  function splitStemExt(fileName){
    const name=String(fileName||'').split(/[\\/]/).pop()||'';
    const dot=name.lastIndexOf('.');
    if(dot<=0)return {stem:name,ext:''};
    return {stem:name.slice(0,dot),ext:name.slice(dot+1).toLowerCase()};
  }
  function candidateOriginalStems(fileName){
    const {stem}=splitStemExt(fileName);
    const base=stem.trim().toLowerCase();
    if(!base)return [];
    const out=[{stem:base,exact:true}];
    const seen=new Set([base]);
    let cur=base;
    const namedRe=/(?:[-_\s]+)(?:edit|edited|编辑|已编辑|胶片|相框|export|exported|web|final|copy|副本)(?:[-_\s]*\d+|\s*\(\d+\))?$/i;
    const parenRe=/\s*\(\d+\)$/;
    const dashNumRe=/-\d{1,2}$/;
    for(let i=0;i<4;i++){
      let next=cur;
      if(namedRe.test(next))next=next.replace(namedRe,'').trim();
      else if(parenRe.test(next))next=next.replace(parenRe,'').trim();
      else if(dashNumRe.test(next)){
        const trimmed=next.replace(dashNumRe,'').trim();
        if(trimmed.length>=3)next=trimmed;
      }
      if(!next||next===cur)break;
      cur=next;
      if(!seen.has(cur)){seen.add(cur);out.push({stem:cur,exact:false})}
    }
    return out;
  }
  function dirKeyOf(p){
    const dir=String(p?.directory||'');
    if(dir)return dir.replace(/[\\/]+$/,'').replace(/\\/g,'/').toLowerCase();
    const path=String(p?.path||'').replace(/\\/g,'/');
    const slash=path.lastIndexOf('/');
    return slash>=0?path.slice(0,slash).toLowerCase():'';
  }
  function mergeTagsUnion(targetTags,sourceTags){
    const out=(targetTags||[]).slice();
    const seen=new Set(out.map(t=>String(t).trim().toLowerCase()));
    let changed=false;
    for(const raw of sourceTags||[]){
      const t=String(raw||'').trim();
      if(!t)continue;
      const k=t.toLowerCase();
      if(!seen.has(k)){
        if(out.length>=30)break;
        seen.add(k);
        out.push(t);
        changed=true;
      }
    }
    return {changed,tags:out};
  }
  function buildSyncDiff(target,source,targetIsRaw,sourceIsRaw){
    const tCam=clean(target.info?.camera), sCam=clean(source.info?.camera);
    const tLen=clean(target.info?.lens), sLen=clean(source.info?.lens);
    const tFlm=clean(target.info?.film), sFlm=clean(source.info?.film);
    const tRoll=clean(target.info?.roll), sRoll=clean(source.info?.roll);
    const tStars=Number(target.stars)||0, sStars=Number(source.stars)||0;
    const tTags=target.tags||[], sTags=source.tags||[];
    const fields={}, labels=[];
    const fillOnly=targetIsRaw&&!sourceIsRaw;
    if(sCam&&(fillOnly?!tCam:sCam!==tCam)){fields.camera=sCam;labels.push('机身')}
    if(sLen&&(fillOnly?!tLen:sLen!==tLen)){fields.lens=sLen;labels.push('镜头')}
    if(sFlm&&(fillOnly?!tFlm:sFlm!==tFlm)){fields.film=sFlm;labels.push('胶片')}
    if(sRoll&&(fillOnly?!tRoll:sRoll!==tRoll)){fields.roll=sRoll;labels.push('胶片卷')}
    if(sStars>0&&(fillOnly?!tStars:sStars!==tStars)){fields.stars=sStars;labels.push('星级')}
    if(sTags.length&&(!fillOnly||!tTags.length)){
      const merged=mergeTagsUnion(tTags,sTags);
      if(merged.changed){fields.tags=merged.tags;labels.push('标签')}
    }
    return labels.length?{fields,labels}:null;
  }
  function buildStemIndex(library){
    const idx=new Map();
    for(const p of library||[]){
      if(!p||p.trashed)continue;
      const {stem}=splitStemExt(p.file||p.path||'');
      const k=stem.trim().toLowerCase();
      if(!k)continue;
      let arr=idx.get(k);
      if(!arr){arr=[];idx.set(k,arr)}
      arr.push(p);
    }
    return idx;
  }
  function findOriginalMatch(target,library,idOf=p=>p.id,stemIndex=null){
    if(!target||target.trashed)return null;
    const candidates=candidateOriginalStems(target.file||target.path||'');
    if(!candidates.length)return null;
    const idx=stemIndex||buildStemIndex(library);
    const targetId=idOf(target);
    const targetIsRaw=isRawPhoto(target);
    const targetDir=dirKeyOf(target);
    let bestCand=null;
    const tried=new Set();
    for(const {stem,exact} of candidates){
      const bucket=idx.get(stem);
      if(!bucket)continue;
      for(const cand of bucket){
        const cid=idOf(cand);
        if(cid===targetId||tried.has(cid))continue;
        tried.add(cid);
        const candIsRaw=isRawPhoto(cand);
        if(targetIsRaw&&!candIsRaw&&!exact)continue;
        const hasAnyMeta=!!(clean(cand.info?.camera)||clean(cand.info?.lens)||clean(cand.info?.film)||clean(cand.info?.roll)||(Number(cand.stars)||0)>0||(cand.tags&&cand.tags.length));
        if(!hasAnyMeta)continue;
        let score=(exact?40:20);
        if(!targetIsRaw&&candIsRaw)score+=35;
        else if(targetIsRaw&&!candIsRaw)score-=25;
        if(targetDir&&dirKeyOf(cand)===targetDir)score+=15;
        if(cand.cameraOverride!=null||cand.lensOverride!=null||cand.filmOverride!=null||cand.rollOverride!=null)score+=12;
        if(clean(cand.info?.film))score+=8;
        if(clean(cand.info?.roll))score+=6;
        const metaCount=(clean(cand.info?.camera)?1:0)+(clean(cand.info?.lens)?1:0)+(clean(cand.info?.film)?1:0)+(clean(cand.info?.roll)?1:0)+((Number(cand.stars)||0)>0?1:0)+((cand.tags&&cand.tags.length)?1:0);
        score+=metaCount*2;
        const bytes=Number(cand.bytes)||0;
        if(!bestCand||score>bestCand.score||(score===bestCand.score&&bytes>bestCand.bytes)){
          bestCand={cand,candIsRaw,exact,score,bytes};
        }
      }
    }
    if(!bestCand)return null;
    const diff=buildSyncDiff(target,bestCand.cand,targetIsRaw,bestCand.candIsRaw);
    if(!diff)return null;
    return {target,source:bestCand.cand,fields:diff.fields,labels:diff.labels,exact:bestCand.exact,score:bestCand.score,bytes:bestCand.bytes};
  }
  function planOriginalSync(targets,library,idOf=p=>p.id){
    const idx=buildStemIndex(library);
    const matches=[];
    for(const p of targets||[]){
      const m=findOriginalMatch(p,library,idOf,idx);
      if(m)matches.push(m);
    }
    return {matches,totalTargets:(targets||[]).length};
  }

  function mountEditDialog(host,handlers){
    if(!host)return {open(){},close(){},refresh(){},isOpen:()=>false};
    const titleText=host.querySelector('#gearTitleText');
    const summary=host.querySelector('#gearSummary');
    const origBanner=host.querySelector('#gearOrigBanner');
    const origTitle=host.querySelector('#gearOrigTitle');
    const origSub=host.querySelector('#gearOrigSub');
    const origApply=host.querySelector('#gearOrigApply');
    const tabs=host.querySelector('#gearTabs');
    const search=host.querySelector('#gearSearch');
    const hint=host.querySelector('#gearHint');
    const list=host.querySelector('#gearChoices');
    const syncWrap=host.querySelector('#gearSyncWrap');
    const syncBox=host.querySelector('#gearSyncFile');
    const syncNote=host.querySelector('#gearSyncNote');
    const restoreBtn=host.querySelector('#gearRestore');
    const closeBtn=host.querySelector('#gearClose');
    const doneBtn=host.querySelector('#gearDone');
    const idOf=handlers.idOf||(p=>p.id);
    const checkIco='<svg class="ico tick" aria-hidden="true"><use href="#check"/></svg>';
    let ids=[], tab='camera', syncFile=readSyncPref(), origMatches=[];

    const targets=()=>handlers.resolve(ids).filter(p=>p&&!p.trashed);
    function updateSyncUi(ts){
      if(!syncBox||!syncNote||!syncWrap)return {allReadOnly:false,effectiveWrite:false};
      const allReadOnly=ts.length>0&&ts.every(p=>p.mediaOnly);
      const someReadOnly=ts.some(p=>p.mediaOnly);
      syncBox.checked=syncFile;
      syncBox.disabled=allReadOnly;
      syncWrap.classList.toggle('readonly',allReadOnly);
      if(handlers.isDemo){
        syncNote.textContent=syncFile
          ?'演示模式仅模拟写入效果，桌面版与安卓版将写入真实文件'
          :'仅保存在当前演示图库中，不修改原图 EXIF';
      }else if(allReadOnly){
        syncNote.textContent='系统相册照片受安卓权限限制，仅保存到 Photo Desk 图库';
      }else if(!syncFile){
        syncNote.textContent='仅保存在当前设备的 Photo Desk 图库中，不修改磁盘文件';
      }else{
        const writable=ts.filter(p=>!p.mediaOnly);
        const jpgCount=writable.filter(isJpegPhoto).length;
        const otherCount=writable.length-jpgCount;
        if(someReadOnly)syncNote.textContent='授权目录/NAS 照片写入文件，系统相册照片仅保存到图库';
        else if(jpgCount&&!otherCount)syncNote.textContent='将无损写入原图 EXIF（不重编码像素）';
        else if(!jpgCount&&otherCount)syncNote.textContent='将在同目录生成或更新 .xmp 伴随文件（不改动原图）';
        else syncNote.textContent='JPEG 无损写入 EXIF，RAW 生成 .xmp 伴随文件';
      }
      return {allReadOnly,effectiveWrite:syncFile&&!allReadOnly};
    }
    function setError(text,invalid=false){
      hint.textContent=text||'';
      hint.classList.toggle('error',!!text);
      if(invalid)search.setAttribute('aria-invalid','true');
      else search.removeAttribute('aria-invalid');
    }

    function currentFieldState(ts,kind){
      const keys=new Set(), vals=[];
      let overridden=false;
      for(const p of ts){
        const raw=kind==='camera'?p.info?.camera:kind==='lens'?p.info?.lens:p.info?.film;
        const k=kind==='camera'?cameraKey(p):kind==='lens'?lensKey(p):filmKey(p);
        keys.add(k);
        vals.push(clean(raw));
        const ov=kind==='camera'?p.cameraOverride:kind==='lens'?p.lensOverride:p.filmOverride;
        if(ov!==undefined&&ov!==null)overridden=true;
      }
      if(!ts.length)return {mixed:false,key:NONE,value:'',overridden:false};
      if(keys.size>1)return {mixed:true,key:null,value:'',overridden};
      const val=vals[0]||'';
      return {mixed:false,key:keys.values().next().value,value:val,overridden};
    }

    function renderSummary(ts){
      const cam=currentFieldState(ts,'camera');
      const len=currentFieldState(ts,'lens');
      const flm=currentFieldState(ts,'film');
      const cSpec=cam.mixed?null:cameraSpec(cam.value);
      const lSpec=len.mixed?null:lensSpec(len.value,cam.mixed?'':cam.value);
      const fSpec=flm.mixed?null:filmSpec(flm.value);
      const camArt=cSpec?renderCameraSvg(cSpec):renderCameraSvg(cameraSpec(''));
      const lenArt=lSpec?renderLensSvg(lSpec):renderLensSvg(lensSpec(''));
      const flmArt=fSpec?renderFilmSvg(fSpec):renderFilmSvg(filmSpec(''));
      const camTitle=cam.mixed?'多个机身':cSpec.shortName;
      const lenTitle=len.mixed?'多个镜头':lSpec.shortName;
      const flmTitle=flm.mixed?'多种胶片':fSpec.shortName;
      summary.innerHTML=
        '<button type="button" class="gearSumCard'+(tab==='camera'?' active':'')+'" data-tab="camera">'+
          camArt+
          '<span><small>机身'+(cam.overridden?' · 手动':'')+'</small><b>'+esc(camTitle)+'</b></span>'+
        '</button>'+
        '<button type="button" class="gearSumCard'+(tab==='lens'?' active':'')+'" data-tab="lens">'+
          lenArt+
          '<span><small>镜头'+(len.overridden?' · 手动':'')+'</small><b>'+esc(lenTitle)+'</b></span>'+
        '</button>'+
        '<button type="button" class="gearSumCard'+(tab==='film'?' active':'')+'" data-tab="film">'+
          flmArt+
          '<span><small>胶片'+(flm.overridden?' · 手动':'')+'</small><b>'+esc(flmTitle)+'</b></span>'+
        '</button>';
    }

    function render(){
      const ts=targets(), n=ts.length;
      titleText.textContent=n>1?'设备、镜头与胶片 · 已选 '+n+' 张':'设备、镜头与胶片';
      for(const btn of tabs.querySelectorAll('[data-tab]')){
        const on=btn.dataset.tab===tab;
        btn.setAttribute('aria-selected',String(on));
        btn.classList.toggle('active',on);
      }
      renderSummary(ts);
      const isCam=tab==='camera', isLens=tab==='lens', isFilm=tab==='film';
      search.placeholder=isCam?'筛选机身型号，或输入自定义机身后回车':isLens?'筛选镜头型号，或输入自定义镜头后回车':'筛选胶片型号，或输入自定义胶片后回车';

      const fieldState=currentFieldState(ts,tab);
      const anyOverridden=ts.some(p=>(isCam?p.cameraOverride:isLens?p.lensOverride:p.filmOverride)!=null);
      restoreBtn.hidden=!anyOverridden;
      restoreBtn.textContent=isCam?'恢复原始机身':isLens?'恢复原始镜头':'恢复原始胶片';
      const {effectiveWrite}=updateSyncUi(ts);

      if(origBanner&&handlers.syncFromOriginal){
        const plan=planOriginalSync(ts,handlers.library(),idOf);
        origMatches=plan.matches;
        origBanner.hidden=!origMatches.length;
        if(origMatches.length){
          if(origMatches.length===1&&ts.length===1){
            const m=origMatches[0];
            origTitle.textContent='可从同名原片同步';
            origSub.textContent='来自 '+(m.source.file||'')+' · '+m.labels.join('、');
          }else{
            const labelOrder=['机身','镜头','胶片','胶片卷','星级','标签'];
            const seenLabels=new Set();
            for(const m of origMatches)for(const l of m.labels)seenLabels.add(l);
            const unionLabels=labelOrder.filter(l=>seenLabels.has(l));
            origTitle.textContent='检测到 '+origMatches.length+' 张照片有同名原片可同步';
            origSub.textContent='将同步 '+unionLabels.join('、');
          }
        }
      }else if(origBanner){
        origMatches=[];
        origBanner.hidden=true;
      }

      const q=normalizeInput(search.value).toLowerCase();
      const libSummary=summarize(handlers.library(),null,null,null);
      const libRaw=(isCam?libSummary.cameras:isLens?libSummary.lenses:libSummary.films).filter(x=>!x.unknown);
      const libKeys=new Set(libRaw.map(x=>x.key));

      const matchQuery=(spec,kw='')=>{
        if(!q)return true;
        const hay=(spec.fullName+' '+spec.shortName+' '+spec.category+' '+kw).toLowerCase();
        return q.split(' ').every(part=>hay.includes(part));
      };

      const libItems=libRaw.filter(spec=>matchQuery(spec));
      const specFor=v=>isCam?cameraSpec(v):isLens?lensSpec(v):filmSpec(v);
      const artFor=s=>isCam?renderCameraSvg(s):isLens?renderLensSvg(s):renderFilmSvg(s);

      let html='';
      const renderRow=(spec,count,fixedLens)=>{
        const active=!fieldState.mixed&&fieldState.key===spec.key;
        const art=artFor(spec);
        const sub=fixedLens?spec.category+' · 配套 '+fixedLens:spec.category;
        return '<button type="button" class="gearChoice'+(active?' active':'')+'" role="option" data-value="'+esc(spec.fullName)+'"'+(fixedLens?' data-fixed-lens="'+esc(fixedLens)+'"':'')+' aria-selected="'+active+'" title="'+esc(spec.fullName)+'">'+
          '<span class="optArt">'+art+'</span>'+
          '<span class="optMeta"><b>'+esc(spec.shortName)+'</b><small>'+esc(sub)+'</small></span>'+
          (count?'<span class="optQty">'+formatQty(count)+'</span>':'')+
          (active?checkIco:'')+
          '</button>';
      };

      if(libItems.length){
        html+='<div class="gearGroupTitle">图库已有</div>'+libItems.map(s=>renderRow(s,s.count)).join('');
      }
      let allPresetKeys=[];
      if(isFilm){
        const stocks=(window.PhotoFilm?.STOCKS||[]).filter(s=>s.format!=='darkroom');
        const prefer120=ts.length>0&&ts.some(p=>window.PhotoFilm?.isMediumFormatCamera(p.info?.camera));
        const s135=stocks.filter(s=>s.format==='135').map(s=>({name:s.name,kw:s.kw||'',spec:filmSpec(s.name)}));
        const s120=stocks.filter(s=>s.format==='120').map(s=>({name:s.name,kw:s.kw||'',spec:filmSpec(s.name)}));
        allPresetKeys=[...s135,...s120].map(p=>p.spec.key);
        const groups=prefer120
          ?[['常用 120 中画幅胶片',s120],['常用 135 胶片',s135]]
          :[['常用 135 胶片',s135],['常用 120 中画幅胶片',s120]];
        for(const [label,arr] of groups){
          const filtered=arr.filter(p=>!libKeys.has(p.spec.key)&&matchQuery(p.spec,p.kw));
          if(filtered.length){
            html+='<div class="gearGroupTitle">'+label+'</div>'+filtered.map(p=>renderRow(p.spec,0)).join('');
          }
        }
      }else{
        const presets=(isCam?CAMERA_PRESETS:LENS_PRESETS).map(p=>({...p,spec:specFor(p.name)}))
          .filter(p=>!libKeys.has(p.spec.key)&&matchQuery(p.spec,p.kw));
        allPresetKeys=presets.map(p=>p.spec.key);
        if(presets.length){
          html+='<div class="gearGroupTitle">'+(isCam?'常用机身型号':'常用镜头型号')+'</div>'+
            presets.map(p=>renderRow(p.spec,0,p.fixedLens)).join('');
        }
      }
      // If the user typed something not matching an exact known name, offer direct custom apply
      const typed=normalizeInput(search.value);
      if(typed){
        const typedKey=isCam?typed.toUpperCase():typed.toUpperCase().replace(/\s+/g,' ');
        const exists=libRaw.some(x=>x.key===typedKey)||allPresetKeys.includes(typedKey);
        if(!exists){
          const spec=specFor(typed);
          const art=artFor(spec);
          html+='<div class="gearGroupTitle">自定义输入</div>'+
            '<button type="button" class="gearChoice" role="option" data-value="'+esc(typed)+'" aria-selected="false">'+
              '<span class="optArt">'+art+'</span>'+
              '<span class="optMeta"><b>使用「'+esc(typed)+'」</b><small>'+esc(spec.category)+' · 按回车或点击应用</small></span>'+
            '</button>';
        }
      }
      if(!q){
        const noneActive=!fieldState.mixed&&fieldState.key===NONE;
        const noneSpec=specFor('');
        const noneArt=artFor(noneSpec);
        html+='<div class="gearGroupTitle">其他</div>'+
          '<button type="button" class="gearChoice'+(noneActive?' active':'')+'" role="option" data-value="" aria-selected="'+noneActive+'">'+
            '<span class="optArt">'+noneArt+'</span>'+
            '<span class="optMeta"><b>'+(isCam?'设为未记录设备':isLens?'设为未记录镜头':'设为未记录胶片')+'</b><small>'+(effectiveWrite?'清空当前显示，并同步清空文件元数据':'清空当前显示，保留原图元数据')+'</small></span>'+
            (noneActive?checkIco:'')+
          '</button>';
      }
      list.innerHTML=html;
    }

    function applyChoice(value,fixedLens,allowWrite=true){
      const ts=targets();
      if(!ts.length)return;
      const isCam=tab==='camera', isLens=tab==='lens';
      const fieldName=isCam?'机身':isLens?'镜头':'胶片';
      const cleaned=value===null?null:normalizeInput(value);
      if(cleaned!==null&&cleaned.length>MAX_LENGTH){
        setError(fieldName+'名称不能超过 '+MAX_LENGTH+' 个字',true);
        return;
      }
      const autoPairLens=!!(isCam&&fixedLens&&cleaned&&ts.every(p=>!clean(p.info?.lens)));
      const changes=ts.map(p=>{
        const entry={id:idOf(p)};
        if(isCam){
          entry.camera=cleaned;
          if(autoPairLens)entry.lens=fixedLens;
        }else if(isLens){
          entry.lens=cleaned;
        }else{
          entry.film=cleaned;
        }
        return entry;
      });
      let text;
      if(cleaned===null){
        text=ts.length>1
          ?'已恢复 '+ts.length+' 张照片的原始'+fieldName+'信息'
          :'已恢复原始'+fieldName+'信息';
      }else if(cleaned===''){
        text=ts.length>1
          ?'已清空 '+ts.length+' 张照片的'+fieldName+'信息'
          :'已清空'+fieldName+'信息';
      }else{
        const label=isCam?cameraSpec(cleaned).shortName:isLens?lensSpec(cleaned).shortName:filmSpec(cleaned).shortName;
        text=autoPairLens
          ?(ts.length>1?'已为 '+ts.length+' 张照片设为 '+label+' + '+fixedLens:'已设为 '+label+' + '+fixedLens)
          :(ts.length>1?'已为 '+ts.length+' 张照片设置'+fieldName+'「'+label+'」':'已设置'+fieldName+'「'+label+'」');
      }
      setError('');
      const allReadOnly=ts.every(p=>p.mediaOnly);
      const writeFile=!!(allowWrite&&cleaned!==null&&syncFile&&!allReadOnly);
      if(handlers.apply(changes,text,{writeFile})){
        search.value='';
        render();
      }else{
        render();
      }
    }

    function switchTab(next){
      if(next!=='camera'&&next!=='lens'&&next!=='film')return;
      tab=next;
      search.value='';
      setError('');
      render();
      list.scrollTop=0;
    }

    tabs.addEventListener('click',e=>{
      const btn=e.target.closest('[data-tab]');
      if(btn)switchTab(btn.dataset.tab);
    });
    summary.addEventListener('click',e=>{
      const btn=e.target.closest('[data-tab]');
      if(btn)switchTab(btn.dataset.tab);
    });
    search.addEventListener('input',()=>{setError('');render()});
    search.addEventListener('keydown',e=>{
      if(e.isComposing||e.keyCode===229)return;
      if(e.key==='Enter'){
        e.preventDefault();
        const first=list.querySelector('.gearChoice');
        if(first){
          applyChoice(first.dataset.value,first.dataset.fixedLens||null);
        }else if(search.value.trim()){
          applyChoice(search.value.trim(),null);
        }
      }else if(e.key==='ArrowDown'){
        const first=list.querySelector('.gearChoice');
        if(first){e.preventDefault();first.focus()}
      }
    });
    list.addEventListener('keydown',e=>{
      const opts=[...list.querySelectorAll('.gearChoice')];
      const at=opts.indexOf(document.activeElement);
      if(at<0)return;
      if(e.key==='ArrowDown'){e.preventDefault();if(opts[at+1])opts[at+1].focus()}
      else if(e.key==='ArrowUp'){e.preventDefault();if(at>0)opts[at-1].focus();else search.focus()}
      else if(e.key==='Home'){e.preventDefault();if(opts[0])opts[0].focus()}
      else if(e.key==='End'){e.preventDefault();if(opts.at(-1))opts.at(-1).focus()}
    });
    list.addEventListener('click',e=>{
      const opt=e.target.closest('.gearChoice');
      if(!opt)return;
      applyChoice(opt.dataset.value,opt.dataset.fixedLens||null);
    });
    if(origApply)origApply.onclick=()=>{
      if(!origMatches.length||!handlers.syncFromOriginal)return;
      const ts=targets();
      const allReadOnly=ts.length>0&&ts.every(p=>p.mediaOnly);
      if(handlers.syncFromOriginal(origMatches,{writeFile:syncFile&&!allReadOnly})){
        render();
      }
    };
    restoreBtn.onclick=()=>applyChoice(null,null,false);
    if(syncBox)syncBox.onchange=()=>{
      syncFile=!!syncBox.checked;
      saveSyncPref(syncFile);
      render();
    };

    function open(nextIds,initialTab='camera'){
      ids=Array.from(nextIds||[]);
      tab=(initialTab==='lens'||initialTab==='film')?initialTab:'camera';
      syncFile=readSyncPref();
      search.value='';setError('');
      render();
      window.getSelection?.()?.removeAllRanges();
      if(!host.open)host.showModal();
      window.getSelection?.()?.removeAllRanges();
      list.scrollTop=0;
      (list.querySelector('.gearChoice.active')||list.querySelector('.gearChoice')||doneBtn)?.focus?.({preventScroll:true});
    }
    function close(){if(host.open)host.close()}
    closeBtn.onclick=close;
    doneBtn.onclick=close;
    host.addEventListener('cancel',e=>{e.preventDefault();close()});
    let pressedOutside=false;
    function outside(e){
      if(e.target!==host)return false;
      const r=host.getBoundingClientRect();
      return e.clientX<r.left||e.clientX>=r.right||e.clientY<r.top||e.clientY>=r.bottom;
    }
    host.addEventListener('pointerdown',e=>{pressedOutside=outside(e)});
    host.addEventListener('pointercancel',()=>{pressedOutside=false});
    host.addEventListener('click',e=>{
      if(e.target===host&&pressedOutside&&outside(e))close();
      pressedOutside=false;
    });
    host.addEventListener('close',()=>{
      ids=[];search.value='';setError('');list.innerHTML='';
      handlers.onClose?.();
    });
    return {open,close,refresh:render,isOpen:()=>host.open};
  }

  return {
    NONE,MAX_LENGTH,SYNC_STORAGE_KEY,readSyncPref,saveSyncPref,clean,normalizeInput,cameraKey,lensKey,filmKey,cameraSpec,lensSpec,filmSpec,
    CAMERA_PRESETS,LENS_PRESETS,isRawPhoto,candidateOriginalStems,findOriginalMatch,planOriginalSync,
    renderCameraSvg,renderLensSvg,renderFilmSvg,formatQty,summarize,mountBar,mountEditDialog,esc
  };
})();
