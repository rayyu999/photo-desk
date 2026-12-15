'use strict';
// Camera & lens EXIF normalization, cross-filtering aggregation, and real-style
// monochrome fine-line SVG icon generator shared by Windows, Android, and prototype.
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

  // Friendly short names for common camera model codes (preserves full EXIF in title).
  const ALIASES=[
    [/^ILCE-7RM5$/i,'α7R V'],[/^ILCE-7RM4A?$/i,'α7R IV'],[/^ILCE-7RM3A?$/i,'α7R III'],
    [/^ILCE-7M4$/i,'α7 IV'],[/^ILCE-7M3$/i,'α7 III'],[/^ILCE-7M2$/i,'α7 II'],
    [/^ILCE-7CM2$/i,'α7C II'],[/^ILCE-7CR$/i,'α7CR'],[/^ILCE-7C$/i,'α7C'],
    [/^ILCE-7SM3$/i,'α7S III'],[/^ILCE-9M3$/i,'α9 III'],[/^ILCE-9M2$/i,'α9 II'],[/^ILCE-9$/i,'α9'],
    [/^ILCE-1M2$/i,'α1 II'],[/^ILCE-1$/i,'α1'],
    [/^ILCE-6700$/i,'α6700'],[/^ILCE-6600$/i,'α6600'],[/^ILCE-6400$/i,'α6400'],[/^ILCE-6100$/i,'α6100'],[/^ILCE-6000$/i,'α6000']
  ];

  // Ordered camera body archetype rules. First match wins.
  const CAM_RULES=[
    {re:/\bX100(?:VI|V|F|T|S)?\b/i, sym:'cam-rf-fixed', cat:'旁轴定焦'},
    {re:/\bLEICA\s*(?:M\d+|Q\d*|CL|TL)/i, sym:'cam-rf-ilt', cat:'旁轴微单'},
    {re:/\b(?:X-PRO\d*|X-E\d+|X-M\d+|X-A\d+|ILCE-7C|ILCE-6\d{3}|ILCE-5\d{3}|α7C|α6\d{3}|ZV-E\d+|GX\d+|PEN-F|E-P\d+)\b/i, sym:'cam-rf-ilt', cat:'旁轴微单'},
    {re:/\b(?:X-T\d+|Z\s*FC|Z\s*F\b|NIKON\s*DF|OM-[15]\b|E-M\d+|PEN\s|PENTAX\s*K)/i, sym:'cam-retro-slr', cat:'复古微单'},
    {re:/\b(?:Z\s*9|EOS\s*R[13]\b|EOS-1D|NIKON\s*D[3456]\b)/i, sym:'cam-flagship', cat:'方块旗舰'},
    {re:/\b(?:GFX\d+|X2D|X1D|907X|HASSELBLAD|PENTAX\s*645|PHASE\s*ONE)\b/i, sym:'cam-medium', cat:'中画幅'},
    {re:/\b(?:GR\s*III|GR\s*II\b|GR\s*IV|RICOH\s*GR|DSC-RX1|DSC-RX100|RX100|ZV-1|POWERSHOT\s*G\d|X70\b|XF10\b)\b/i, sym:'cam-compact', cat:'便携卡片'},
    {re:/\b(?:MAVIC|DJI\s*AIR|DJI\s*MINI|FC\d{4}|PHANTOM|INSPIRE)\b/i, sym:'cam-drone', cat:'航拍无人机'},
    {re:/\b(?:OSMO\s*POCKET|POCKET\s*[23])\b/i, sym:'cam-gimbal', cat:'云台相机'},
    {re:/\b(?:GOPRO|HERO\d+|OSMO\s*ACTION|ACTION\s*[345]|INSTA360|ACE\s*PRO)\b/i, sym:'cam-action', cat:'运动相机'},
    {re:/\b(?:ILCE-7|ILCE-9|ILCE-1|ILCE-FX|α7|α9|α1|EOS\s*R\d|EOS\s*RP|EOS\s*\d+D|NIKON\s*Z\s*\d|NIKON\s*D\d|X-H\d|X-S\d|DC-S\d|DMC-GH|DC-GH|DC-G\d|LUMIX|LEICA\s*SL|SL[23]\b|SIGMA\s*FP|SONY)\b/i, sym:'cam-mirrorless', cat:'专业微单'},
    {re:/\bIPHONE.*PRO\b/i, sym:'phone-pro-triple', cat:'智能手机', phone:true},
    {re:/\bIPHONE\b/i, sym:'phone-dual', cat:'智能手机', phone:true},
    {re:/\b(?:PURA\s*\d|HUAWEI\s*P70)\b/i, sym:'phone-triangle', cat:'智能手机', phone:true},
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
    if(!full)return {key:NONE,fullName:'未记录设备',shortName:'未记录设备',symbol:'cam-unknown',category:'未记录设备',isPhone:false,dense:false,unknown:true};
    const key=full.toUpperCase();
    for(const rule of CAM_RULES){
      if(rule.re.test(full)){
        return {
          key,fullName:full,shortName:shortCameraName(full),
          symbol:rule.sym,category:rule.cat,isPhone:!!rule.phone,dense:!!rule.phone,unknown:false
        };
      }
    }
    return {key,fullName:full,shortName:shortCameraName(full),symbol:'cam-generic',category:'数码相机',isPhone:false,dense:false,unknown:false};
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
    if(zoom){
      fmin=parseFloat(zoom[1]);
      fmax=parseFloat(zoom[2]);
    }else{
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
    const hasRing=/\b(?:R|WR|LM|GM|APO|L|S)\b/i.test(full);
    if((m.fmax!=null&&m.fmax>=300)||/\b(?:100-400|150-600|200-600|150-500|180-600|300mm|400mm|500mm|600mm)\b/i.test(full)){
      const fmax=m.fmax||400;
      return {
        key,fullName:full,shortName:display,symbol:'lens-super-tele',category:'超远摄',metrics:m,unknown:false,
        parametric:{type:'super-tele',L:r1(clamp(15+(fmax-300)/100,15,18.2)),H:r1(clamp(9.2+(fmax-300)/220,9.2,11)),collar:true}
      };
    }
    if((m.isZoom&&m.fmax>=100&&m.fmin>=45)||/\b(?:70-200|50-140|70-300|35-150|55-200|70-180)\b/i.test(full)){
      const fmax=m.fmax||200;
      return {
        key,fullName:full,shortName:display,symbol:'lens-tele-zoom',category:'长焦变焦',metrics:m,unknown:false,
        parametric:{type:'tele-zoom',L:r1(clamp(13+(fmax-100)/45,13,15.6)),H:8.2,collar:fmax>=135}
      };
    }
    if(/\b(?:MACRO|MICRO|微距)\b/i.test(full)){
      return {key,fullName:full,shortName:display,symbol:'lens-macro',category:'微距镜头',metrics:m,parametric:null,unknown:false};
    }
    if(m.fmin!=null&&m.fmin<=20&&(!m.isZoom||m.fmax<=40)){
      const B=r1(clamp(2.2+(20-m.fmin)/8,2.2,3.5));
      return {
        key,fullName:full,shortName:display,symbol:'lens-ultrawide',category:'超广角',metrics:m,unknown:false,
        parametric:{type:'ultrawide',B}
      };
    }
    if(!m.isZoom&&m.maxF!=null&&m.maxF<=1.5){
      const H=r1(clamp(10+(1.8-m.maxF)*4.6,10,13));
      const L=r1(clamp(10.6+(m.fmin||50)/22,10.6,13.2));
      const B=r1(clamp(2.4+(1.8-m.maxF)*2.8,2.4,4.2));
      return {
        key,fullName:full,shortName:display,symbol:'lens-fast-prime',category:'大光圈定焦',metrics:m,unknown:false,
        parametric:{type:'fast-prime',L,H,B,apRing:hasRing}
      };
    }
    if(!m.isZoom&&(/\b(?:PANCAKE|PZ)\b/i.test(full)||(m.fmin!=null&&m.fmin<=45&&m.maxF!=null&&m.maxF>=2.5&&!/\b(?:MACRO|TS-E|PC)\b/i.test(full)))){
      return {key,fullName:full,shortName:display,symbol:'lens-pancake',category:'饼干头',metrics:m,parametric:null,unknown:false};
    }
    if(m.isZoom){
      const fmax=m.fmax||70;
      const H=m.maxF!=null&&m.maxF<=2.8?9.6:8.6;
      const L=r1(clamp(11.4+fmax/32,11.4,14.8));
      return {
        key,fullName:full,shortName:display,symbol:'lens-std-zoom',category:'标准变焦',metrics:m,unknown:false,
        parametric:{type:'std-zoom',L,H}
      };
    }
    if(m.fmin!=null){
      const L=r1(clamp(8.8+m.fmin/15,8.8,12.8));
      const H=m.maxF!=null&&m.maxF<=2?9.4:8.4;
      return {
        key,fullName:full,shortName:display,symbol:'lens-compact-prime',category:'定焦镜头',metrics:m,unknown:false,
        parametric:{type:'compact-prime',L,H,apRing:hasRing}
      };
    }
    return {key,fullName:full,shortName:display,symbol:'lens-generic',category:'镜头',metrics:m,parametric:null,unknown:false};
  }

  // Render parametric real-proportion lens SVG matching the 24x24 monochrome fine-line sprite.
  function renderLensSvg(spec,cls=''){
    const c='ico'+(cls?' '+cls:'');
    const p=spec.parametric;
    if(!p)return '<svg class="'+c+'" aria-hidden="true"><use href="#'+spec.symbol+'"/></svg>';
    if(p.type==='ultrawide'){
      const b=p.B;
      return '<svg class="'+c+'" viewBox="0 0 24 24" aria-hidden="true">'+
        '<path d="M3.2 9.8h1.6v4.4H3.2z"/>'+
        '<path d="M4.8 7.6h8v8.8h-8z"/>'+
        '<path d="M12.8 7.6 16.4 5.2h2.2v13.6h-2.2l-3.6-2.4"/>'+
        '<path d="M18.6 7.4c'+b+' 1.6 '+b+' 7.6 0 9.2"/>'+
        '</svg>';
    }
    if(p.type==='super-tele'){
      const x0=1.8,mw=1.5,rearW=r1(p.L*0.36),frontW=r1(p.L-rearW);
      const yR=r1(12-2.6),yF=r1(12-p.H/2),xR=r1(x0+mw),xF=r1(xR+rearW),xEnd=r1(Math.min(20.8,xF+frontW));
      const fw=r1(xEnd-xF),ringX=r1(xF+fw*0.44);
      return '<svg class="'+c+'" viewBox="0 0 24 24" aria-hidden="true">'+
        '<path d="M'+x0+' 10.3h'+mw+'v3.4h-'+mw+'z"/>'+
        '<path d="M'+xR+' '+yR+'h'+rearW+'v5.2h-'+rearW+'z"/>'+
        '<path d="M'+xF+' '+yF+'h'+fw+'v'+p.H+'h-'+fw+'z"/>'+
        '<path d="M'+ringX+' '+yF+'v'+p.H+'"/>'+
        '<path d="M'+xEnd+' '+r1(yF+1.3)+'c1.7.7 1.7 '+r1(p.H-2.6)+' 0 '+r1(p.H-2.6)+'"/>'+
        '<path d="M'+r1(xR+1.6)+' '+r1(yR+5.2)+'v2.4h3v-2.4"/>'+
        '</svg>';
    }
    if(p.type==='tele-zoom'){
      const x0=2.2,mw=1.6,x1=r1(x0+mw),y1=r1(12-p.H/2),xEnd=r1(Math.min(19.2,x1+p.L)),w=r1(xEnd-x1);
      const rA=r1(x1+w*0.28),rB=r1(x1+w*0.64);
      const collar=p.collar?'<path d="M'+r1(x1+w*0.38)+' '+r1(y1+p.H)+'v2.7h3.4v-2.7"/>':'';
      return '<svg class="'+c+'" viewBox="0 0 24 24" aria-hidden="true">'+
        '<path d="M'+x0+' 9.9h'+mw+'v4.2h-'+mw+'z"/>'+
        '<rect x="'+x1+'" y="'+y1+'" width="'+w+'" height="'+p.H+'" rx="1.2"/>'+
        '<path d="M'+rA+' '+y1+'v'+p.H+'M'+rB+' '+y1+'v'+p.H+'"/>'+
        '<path d="M'+xEnd+' '+r1(y1+1.2)+'c1.7.6 1.7 '+r1(p.H-2.4)+' 0 '+r1(p.H-2.4)+'"/>'+
        collar+'</svg>';
    }
    if(p.type==='fast-prime'){
      const x0=3,mw=1.6,x1=r1(x0+mw),y1=r1(12-p.H/2),xEnd=r1(Math.min(17.8,x1+p.L)),w=r1(xEnd-x1);
      const ringX=r1(x1+w*0.44),apX=r1(x1+2.1);
      const ap=p.apRing?'<path d="M'+apX+' '+y1+'v'+p.H+'"/>':'';
      return '<svg class="'+c+'" viewBox="0 0 24 24" aria-hidden="true">'+
        '<path d="M'+x0+' '+r1(12-2.4)+'h'+mw+'v4.8h-'+mw+'z"/>'+
        '<rect x="'+x1+'" y="'+y1+'" width="'+w+'" height="'+p.H+'" rx="1.5"/>'+
        ap+'<path d="M'+ringX+' '+y1+'v'+p.H+'"/>'+
        '<path d="M'+xEnd+' '+r1(y1+1.3)+'c'+p.B+' 1 '+p.B+' '+r1(p.H-2.6)+' 0 '+r1(p.H-2.6)+'"/>'+
        '<path d="M'+r1(xEnd+1.1)+' '+r1(12-1.7)+'c.9.9.9 2.5 0 3.4"/>'+
        '</svg>';
    }
    if(p.type==='std-zoom'){
      const x0=3.2,mw=1.6,x1=r1(x0+mw),y1=r1(12-p.H/2),xEnd=r1(Math.min(18.8,x1+p.L)),w=r1(xEnd-x1);
      const rA=r1(x1+w*0.28),rB=r1(x1+w*0.62);
      return '<svg class="'+c+'" viewBox="0 0 24 24" aria-hidden="true">'+
        '<path d="M'+x0+' 9.8h'+mw+'v4.4h-'+mw+'z"/>'+
        '<rect x="'+x1+'" y="'+y1+'" width="'+w+'" height="'+p.H+'" rx="1.3"/>'+
        '<path d="M'+rA+' '+y1+'v'+p.H+'M'+rB+' '+y1+'v'+p.H+'"/>'+
        '<path d="M'+xEnd+' '+r1(y1+1.5)+'c1.8.7 1.8 '+r1(p.H-3)+' 0 '+r1(p.H-3)+'"/>'+
        '</svg>';
    }
    // compact-prime
    const x0=4,mw=1.8,x1=r1(x0+mw),y1=r1(12-p.H/2),xEnd=r1(Math.min(18.6,x1+p.L)),w=r1(xEnd-x1);
    const ringX=r1(x1+w*0.44);
    return '<svg class="'+c+'" viewBox="0 0 24 24" aria-hidden="true">'+
      '<path d="M'+x0+' 9.8h'+mw+'v4.4h-'+mw+'z"/>'+
      '<rect x="'+x1+'" y="'+y1+'" width="'+w+'" height="'+p.H+'" rx="1.3"/>'+
      '<path d="M'+ringX+' '+y1+'v'+p.H+'"/>'+
      '<path d="M'+xEnd+' '+r1(y1+1.6)+'c1.8.6 1.8 '+r1(p.H-3.2)+' 0 '+r1(p.H-3.2)+'"/>'+
      '</svg>';
  }

  function renderCameraSvg(spec,cls=''){
    const c='ico'+(spec.dense?' dense':'')+(cls?' '+cls:'');
    return '<svg class="'+c+'" aria-hidden="true"><use href="#'+spec.symbol+'"/></svg>';
  }

  function formatQty(n){return n>=1000?(n/1000).toFixed(1).replace(/\.0$/,'')+'k':String(n)}

  // Single-pass cross-filtered aggregation:
  // - camera rows reflect current folder + active lens filter
  // - lens rows reflect current folder + active camera filter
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

  return {
    NONE,clean,cameraKey,lensKey,cameraSpec,lensSpec,
    renderCameraSvg,renderLensSvg,formatQty,summarize,esc
  };
})();
