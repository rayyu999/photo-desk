'use strict';
window.PhotoFilm=(()=>{
  const NONE='__none__';
  const esc=s=>String(s??'').replace(/[&<>"']/g,c=>({'&':'&amp;','<':'&lt;','>':'&gt;','"':'&quot;',"'":'&#39;'}[c]));
  const clean=raw=>{
    if(raw==null)return '';
    const s=String(raw).replace(/\0/g,' ').replace(/\s+/g,' ').trim();
    if(!s||/^[-–—]+$/.test(s)||/^(unknown|n\/a|none)$/i.test(s))return '';
    return s;
  };

  // Built-in authentic 135 (ISO 1007 / KS-1870), 120 (ISO 732), and minimalist darkroom stocks.
  const STOCKS=[
    // ---- 135 / 35mm ----
    {id:'kodak-portra-400',name:'Kodak Portra 400',shortName:'Portra 400',format:'135',kind:'彩负 · 135',family:'kodak',
      base:'#12100e',ink:'#e7ab3e',accent:'#e2a634',glow:true,topBrand:'KODAK 400 PORTRA',botBrand:'KODAK PORTRA 400',botCode:'5006',
      dxType:'kodak',tri:'kodak',kw:'柯达 波特拉 400 彩负 人像 kodak portra 400 135 35mm'},
    {id:'kodak-portra-160',name:'Kodak Portra 160',shortName:'Portra 160',format:'135',kind:'彩负 · 135',family:'kodak',
      base:'#12100e',ink:'#e4ad48',accent:'#e0a83e',glow:true,topBrand:'KODAK 160 PORTRA',botBrand:'KODAK PORTRA 160',botCode:'5005',
      dxType:'kodak',tri:'kodak',kw:'柯达 波特拉 160 彩负 人像 kodak portra 160 135 35mm'},
    {id:'kodak-portra-800',name:'Kodak Portra 800',shortName:'Portra 800',format:'135',kind:'彩负 · 135',family:'kodak',
      base:'#12100e',ink:'#eb9f36',accent:'#e5972d',glow:true,topBrand:'KODAK 800 PORTRA',botBrand:'KODAK PORTRA 800',botCode:'8808',
      dxType:'kodak',tri:'kodak',kw:'柯达 波特拉 800 彩负 夜景 kodak portra 800 135 35mm'},
    {id:'kodak-gold-200',name:'Kodak Gold 200',shortName:'Gold 200',format:'135',kind:'彩负 · 135',family:'kodak',
      base:'#14110e',ink:'#ec9c30',accent:'#e89624',glow:true,topBrand:'KODAK 200-6',botBrand:'KODAK GB 200-7',botCode:'',
      dxType:'kodak',tri:'kodak',kw:'柯达 金200 金胶卷 彩负 kodak gold 200 gb200 135 35mm'},
    {id:'kodak-colorplus-200',name:'Kodak ColorPlus 200',shortName:'ColorPlus 200',format:'135',kind:'彩负 · 135',family:'kodak',
      base:'#14110e',ink:'#e89f38',accent:'#df942e',glow:true,topBrand:'KODAK 200',botBrand:'KODAK COLORPLUS 200',botCode:'',
      dxType:'kodak',tri:'kodak',kw:'柯达 200 彩负 日常 kodak colorplus 200 135 35mm'},
    {id:'kodak-ultramax-400',name:'Kodak Ultramax 400',shortName:'Ultramax 400',format:'135',kind:'彩负 · 135',family:'kodak',
      base:'#14110e',ink:'#ee9b2e',accent:'#e89222',glow:true,topBrand:'KODAK 400-8',botBrand:'KODAK GC 400-8',botCode:'',
      dxType:'kodak',tri:'kodak',kw:'柯达 400 彩负 kodak ultramax gc400 400 135 35mm'},
    {id:'kodak-ektar-100',name:'Kodak Ektar 100',shortName:'Ektar 100',format:'135',kind:'彩负 · 135',family:'kodak',
      base:'#11100e',ink:'#f2bf40',accent:'#e8b22e',glow:true,topBrand:'KODAK EKTAR 100',botBrand:'EKTAR 100',botCode:'5004',
      dxType:'kodak',tri:'kodak',kw:'柯达 艾克塔 风光 彩负 kodak ektar 100 135 35mm'},
    {id:'kodak-trix-400',name:'Kodak Tri-X 400',shortName:'Tri-X 400',format:'135',kind:'黑白 · 135',family:'kodak',
      base:'#111214',ink:'#d6dae0',accent:'#a8adb5',glow:false,topBrand:'KODAK 400TX',botBrand:'KODAK SAFETY FILM 5063',botCode:'',
      dxType:'kodak',tri:'none',kw:'柯达 黑白 400tx 街拍 kodak tri-x trix 400 135 35mm'},
    {id:'kodak-vision3-500t',name:'Kodak Vision3 500T',shortName:'Vision3 500T',format:'135',kind:'电影卷 · 135',family:'cine',
      base:'#15100f',ink:'#e79b3c',accent:'#de8e2c',glow:true,topBrand:'EASTMAN 5219',keykode:'KJ 5219',botBrand:'VISION3 500T',botCode:'5219',
      dxType:'keykode',tri:'none',kw:'柯达 电影卷 500t 5219 夜景 kodak vision3 500t ecn2 135 35mm'},
    {id:'kodak-vision3-250d',name:'Kodak Vision3 250D',shortName:'Vision3 250D',format:'135',kind:'电影卷 · 135',family:'cine',
      base:'#14110e',ink:'#eab042',accent:'#dfa433',glow:true,topBrand:'EASTMAN 5207',keykode:'KJ 5207',botBrand:'VISION3 250D',botCode:'5207',
      dxType:'keykode',tri:'none',kw:'柯达 电影卷 250d 5207 日光 kodak vision3 250d ecn2 135 35mm'},
    {id:'cinestill-800t',name:'CineStill 800T',shortName:'CineStill 800T',format:'135',kind:'电影卷 · 135',family:'cine',
      base:'#15100f',ink:'#e8963a',accent:'#d97c2b',glow:true,topBrand:'CINESTILL 800T',keykode:'KJ 5219',botBrand:'800T TUNGSTEN',botCode:'5219',
      dxType:'keykode',tri:'none',kw:'电影卷 800t 夜景 霓虹 红晕 cinestill 800t 135 35mm'},
    {id:'cinestill-400d',name:'CineStill 400D',shortName:'CineStill 400D',format:'135',kind:'电影卷 · 135',family:'cine',
      base:'#14110e',ink:'#e6ae46',accent:'#d99f34',glow:true,topBrand:'CINESTILL 400D',keykode:'KJ 5207',botBrand:'400D DYNAMIC',botCode:'5207',
      dxType:'keykode',tri:'none',kw:'电影卷 400d 日光 cinestill 400d 135 35mm'},
    {id:'fuji-superia-400',name:'Fujifilm Superia 400',shortName:'Superia 400',format:'135',kind:'彩负 · 135',family:'fuji',
      base:'#0f1310',ink:'#8ed979',accent:'#4fa858',glow:true,topBrand:'SUPERIA 400',botBrand:'FUJI 400',botCode:'CH-12',
      dxType:'fuji',tri:'fuji',kw:'富士 xtra 400 彩负 fujifilm fuji superia x-tra 400 135 35mm'},
    {id:'fuji-c200',name:'Fujifilm C200',shortName:'Fuji C200',format:'135',kind:'彩负 · 135',family:'fuji',
      base:'#0f1310',ink:'#93da7c',accent:'#57b05f',glow:true,topBrand:'FUJI 200',botBrand:'FUJICOLOR C200',botCode:'CA-24',
      dxType:'fuji',tri:'fuji',kw:'富士 c200 200 业务卷 彩负 fujifilm fuji c200 135 35mm'},
    {id:'fuji-velvia-50',name:'Fujifilm Velvia 50',shortName:'Velvia 50',format:'135',kind:'正片 · 135',family:'fuji',
      base:'#08080a',ink:'#e8ecf1',accent:'#3a8f5e',glow:false,topBrand:'FUJICHROME RVP50',botBrand:'FUJIFILM',botCode:'RVP 50',
      dxType:'fuji',tri:'none',kw:'富士 反转片 正片 风光 fujifilm fujichrome velvia 50 rvp50 135 35mm'},
    {id:'fuji-provia-100f',name:'Fujifilm Provia 100F',shortName:'Provia 100F',format:'135',kind:'正片 · 135',family:'fuji',
      base:'#08080a',ink:'#e5e9ee',accent:'#4379a3',glow:false,topBrand:'FUJICHROME RDPIII',botBrand:'FUJIFILM',botCode:'RDP III',
      dxType:'fuji',tri:'none',kw:'富士 反转片 正片 fujifilm fujichrome provia 100f rdp3 135 35mm'},
    {id:'ilford-hp5-400',name:'Ilford HP5 Plus 400',shortName:'HP5 Plus 400',format:'135',kind:'黑白 · 135',family:'ilford',
      base:'#101113',ink:'#dfe2e7',accent:'#90969e',glow:false,topBrand:'ILFORD HP5 PLUS',botBrand:'ILFORD HP5 PLUS',botCode:'',
      dxType:'ilford',tri:'ilford',kw:'伊尔福 黑白 hp5 400 街拍 ilford hp5 plus 400 135 35mm'},
    {id:'ilford-delta-400',name:'Ilford Delta 400',shortName:'Delta 400',format:'135',kind:'黑白 · 135',family:'ilford',
      base:'#101113',ink:'#dfe2e7',accent:'#7f858d',glow:false,topBrand:'ILFORD DELTA 400',botBrand:'ILFORD DELTA 400 PRO',botCode:'',
      dxType:'ilford',tri:'ilford',kw:'伊尔福 黑白 delta 400 ilford delta 400 135 35mm'},

    // ---- 120 Medium Format ----
    {id:'kodak-portra-400-120',name:'Kodak Portra 400 (120)',shortName:'Portra 400 · 120',format:'120',kind:'彩负 · 120',family:'kodak',
      base:'#110f0d',ink:'#e7ab3e',accent:'#e2a634',glow:true,topBrand:'KODAK 400 PORTRA',botBrand:'KODAK PORTRA 400',topMark:'kodakTri',showNum120:true,
      kw:'柯达 波特拉 400 中画幅 120 kodak portra 400 120'},
    {id:'kodak-portra-160-120',name:'Kodak Portra 160 (120)',shortName:'Portra 160 · 120',format:'120',kind:'彩负 · 120',family:'kodak',
      base:'#110f0d',ink:'#e4ad48',accent:'#e0a83e',glow:true,topBrand:'KODAK 160 PORTRA',botBrand:'KODAK PORTRA 160',topMark:'kodakTri',showNum120:true,
      kw:'柯达 波特拉 160 中画幅 120 kodak portra 160 120'},
    {id:'kodak-gold-200-120',name:'Kodak Gold 200 (120)',shortName:'Gold 200 · 120',format:'120',kind:'彩负 · 120',family:'kodak',
      base:'#13100d',ink:'#ec9c30',accent:'#e89624',glow:true,topBrand:'KODAK GOLD 200',botBrand:'KODAK GB 200',topMark:'kodakDot',showNum120:true,
      kw:'柯达 金200 中画幅 120 kodak gold 200 120'},
    {id:'kodak-ektar-100-120',name:'Kodak Ektar 100 (120)',shortName:'Ektar 100 · 120',format:'120',kind:'彩负 · 120',family:'kodak',
      base:'#110f0d',ink:'#f2bf40',accent:'#e8b22e',glow:true,topBrand:'KODAK EKTAR 100',botBrand:'KODAK EKTAR 100',topMark:'kodakTri',showNum120:true,
      kw:'柯达 艾克塔 100 中画幅 120 kodak ektar 100 120'},
    {id:'kodak-trix-400-120',name:'Kodak Tri-X 400 (120)',shortName:'Tri-X 400 · 120',format:'120',kind:'黑白 · 120',family:'kodak',
      base:'#101113',ink:'#d6dae0',accent:'#a8adb5',glow:false,topBrand:'KODAK 400TX',botBrand:'SAFETY FILM 6043',topMark:'kodakTri2',showNum120:true,
      kw:'柯达 黑白 400tx 中画幅 120 kodak tri-x trix 400 120'},
    {id:'cinestill-800t-120',name:'CineStill 800T (120)',shortName:'CineStill 800T · 120',format:'120',kind:'电影卷 · 120',family:'cine',
      base:'#15100f',ink:'#e8963a',accent:'#d97c2b',glow:true,topBrand:'CINESTILL 800T',botBrand:'800T TUNGSTEN 120',topMark:'kodakTri2',showNum120:true,
      kw:'电影卷 800t 中画幅 120 cinestill 800t 120'},
    {id:'fuji-pro-400h-120',name:'Fujifilm Pro 400H (120)',shortName:'Pro 400H · 120',format:'120',kind:'彩负 · 120',family:'fuji',
      base:'#0f1210',ink:'#92db86',accent:'#4fa858',glow:true,topBrand:'FUJI PRO 400H',botBrand:'FUJIFILM PRO 400H',topMark:'fujiArrow',showNum120:true,
      kw:'富士 pro 400h 人像 绝版 中画幅 120 fujifilm fuji pro400h 120'},
    {id:'fuji-acros-100-120',name:'Fujifilm Acros 100 II (120)',shortName:'Acros 100 II · 120',format:'120',kind:'黑白 · 120',family:'fuji',
      base:'#0e0f11',ink:'#e2e5ea',accent:'#87919b',glow:false,topBrand:'NEOPAN 100 ACROS II',botBrand:'FUJIFILM ACROS II',topMark:'fujiArrow',showNum120:true,
      kw:'富士 黑白 acros 100 ii 中画幅 120 fujifilm neopan acros 120'},
    {id:'fuji-velvia-50-120',name:'Fujifilm Velvia 50 (120)',shortName:'Velvia 50 · 120',format:'120',kind:'正片 · 120',family:'fuji',
      base:'#08080a',ink:'#e8ecf1',accent:'#3a8f5e',glow:false,topBrand:'FUJICHROME RVP50',botBrand:'FUJIFILM RVP 50',topMark:'fujiArrow',showNum120:true,
      kw:'富士 正片 反转片 velvia 50 中画幅 120 fujifilm rvp50 120'},
    {id:'fuji-provia-100f-120',name:'Fujifilm Provia 100F (120)',shortName:'Provia 100F · 120',format:'120',kind:'正片 · 120',family:'fuji',
      base:'#08080a',ink:'#e5e9ee',accent:'#4379a3',glow:false,topBrand:'FUJICHROME RDPIII',botBrand:'FUJIFILM RDP III',topMark:'fujiArrow',showNum120:true,
      kw:'富士 正片 反转片 provia 100f 中画幅 120 fujifilm rdp3 120'},
    {id:'ilford-hp5-120',name:'Ilford HP5 Plus (120)',shortName:'HP5 Plus · 120',format:'120',kind:'黑白 · 120',family:'ilford',
      base:'#0f1012',ink:'#dfe2e7',accent:'#90969e',glow:false,topBrand:'ILFORD HP5 PLUS',botBrand:'ILFORD HP5 PLUS',topMark:'ilfordDots',showNum120:false,
      kw:'伊尔福 黑白 hp5 中画幅 120 ilford hp5 plus 120'},
    {id:'ilford-delta-100-120',name:'Ilford Delta 100 (120)',shortName:'Delta 100 · 120',format:'120',kind:'黑白 · 120',family:'ilford',
      base:'#0f1012',ink:'#dfe2e7',accent:'#7f858d',glow:false,topBrand:'ILFORD DELTA 100',botBrand:'ILFORD DELTA 100 PRO',topMark:'ilfordDots',showNum120:false,
      kw:'伊尔福 黑白 delta 100 中画幅 120 ilford delta 100 120'},

    // ---- Minimalist Darkroom Gate ----
    {id:'darkroom-clean',name:'极简暗房黑边',shortName:'极简暗房黑边',format:'darkroom',kind:'暗房片门',family:'clean',
      base:'#101012',ink:'#b8bcc4',accent:'#44474c',glow:false,topBrand:'',botBrand:'',topMark:'none',showNum120:false,
      kw:'暗房 黑边 无字 片门 darkroom border clean'}
  ];

  const BY_ID=new Map(STOCKS.map(s=>[s.id,s]));
  const DEFAULT_FALLBACK='kodak-portra-400';

  function isMediumFormatCamera(camera){
    const s=clean(camera);
    if(!s)return false;
    return /\b(rollei|rolleiflex|hasselblad|pentax\s*6[47]|mamiya\s*[67rzb]|bronica|makina|yashica-?mat|gfx(?:\s*\d+[a-z]*)?|gw6|gsw6|ga645|gx680)\b/i.test(s);
  }

  function normKey(s){return clean(s).toLowerCase().replace(/[^a-z0-9\u4e00-\u9fa5]+/g,'')}

  function findStockByIdOrName(raw,prefer120=false){
    const text=clean(raw);
    if(!text)return null;
    if(BY_ID.has(text))return BY_ID.get(text);
    const lower=text.toLowerCase();
    const explicit120=/\b120\b|\(120\)|·\s*120/.test(lower);
    const explicit135=/\b(135|35mm)\b|\(135\)|·\s*135/.test(lower);
    const wantFormat=explicit120?'120':explicit135?'135':(prefer120?'120':'135');
    const nk=normKey(text.replace(/\(?(120|135|35mm)\)?|·\s*(120|135)/gi,''));
    if(!nk)return null;
    const exact=STOCKS.filter(s=>{
      const sn=normKey(s.name.replace(/\(?(120|135|35mm)\)?/gi,''));
      const sh=normKey(s.shortName.replace(/·\s*(120|135)/gi,''));
      return sn===nk||sh===nk;
    });
    if(exact.length){
      return exact.find(s=>s.format===wantFormat)||exact[0];
    }
    const fuzzy=STOCKS.filter(s=>{
      const sn=normKey(s.name.replace(/\(?(120|135|35mm)\)?/gi,''));
      const sh=normKey(s.shortName.replace(/·\s*(120|135)/gi,''));
      return sn.includes(nk)||nk.includes(sn)||sh.includes(nk)||nk.includes(sh);
    });
    if(fuzzy.length){
      return fuzzy.find(s=>s.format===wantFormat)||fuzzy[0];
    }
    return null;
  }

  function buildCustomStock(name,prefer120){
    const cleaned=clean(name);
    const label=cleaned.toUpperCase().slice(0,26);
    const isFuji=/fuji|superia|velvia|provia|acros|natura|venus/i.test(cleaned);
    const isIlford=/ilford|hp5|fp4|delta|xp2|pan\s*f|foma|kentmere|tri-?x|tmax/i.test(cleaned);
    const isCine=/cine|vision3|500t|250d|800t|400d|5219|5207/i.test(cleaned);
    const explicit120=/\b120\b|\(120\)|·\s*120/i.test(cleaned);
    const explicit135=/\b(135|35mm)\b|\(135\)|·\s*135/i.test(cleaned);
    const format=explicit120?'120':explicit135?'135':(prefer120?'120':'135');
    return {
      id:'custom:'+normKey(cleaned)+':'+format,
      name:cleaned,shortName:cleaned,format,kind:(isIlford?'黑白':'自定义')+' · '+format,
      family:isCine?'cine':isFuji?'fuji':isIlford?'ilford':'kodak',
      base:isFuji?'#0f1310':isIlford?'#101113':'#12100e',
      ink:isFuji?'#8ed979':isIlford?'#dfe2e7':'#e7ab3e',
      accent:isFuji?'#4fa858':isIlford?'#90969e':'#e2a634',
      glow:!isIlford,
      topBrand:label,botBrand:label,botCode:'',keykode:isCine?'KJ 5219':'',
      dxType:isCine?'keykode':isFuji?'fuji':isIlford?'ilford':'kodak',
      tri:isIlford?'ilford':isFuji?'fuji':isCine?'none':'kodak',
      topMark:isFuji?'fujiArrow':isIlford?'ilfordDots':'kodakTri',
      showNum120:!isIlford,
      custom:true
    };
  }

  function resolveBorderStock(photo,filmStockId,fallbackId=DEFAULT_FALLBACK){
    const fallback=BY_ID.get(fallbackId)||BY_ID.get(DEFAULT_FALLBACK);
    if(filmStockId&&filmStockId!=='auto'){
      return {stock:BY_ID.get(filmStockId)||fallback,matched:false,fromPhoto:false};
    }
    const recorded=clean(photo?.info?.film);
    if(!recorded)return {stock:fallback,matched:false,fromPhoto:false};
    const w=photo?.info?.width||0, h=photo?.info?.height||0;
    const isSquare=w>0&&h>0&&Math.abs(w-h)/Math.max(w,h)<0.08;
    const prefer120=isMediumFormatCamera(photo?.info?.camera)||isSquare;
    const hit=findStockByIdOrName(recorded,prefer120);
    if(hit)return {stock:hit,matched:true,fromPhoto:true};
    return {stock:buildCustomStock(recorded,prefer120),matched:true,fromPhoto:true};
  }

  function filmKey(photo){
    const f=clean(photo?.info?.film);
    return f?f.toUpperCase().replace(/\s+/g,' '):NONE;
  }

  function filmSpec(rawFilm){
    const name=clean(rawFilm);
    if(!name)return {key:NONE,fullName:'未记录胶片',shortName:'未记录胶片',category:'胶片型号',unknown:true,accent:'#9a9ea6',format:'',family:'clean'};
    const hit=findStockByIdOrName(name,/\b120\b|\(120\)|·\s*120/.test(name));
    if(hit){
      return {key:name.toUpperCase().replace(/\s+/g,' '),fullName:name,shortName:hit.name,category:hit.kind,unknown:false,accent:hit.accent,format:hit.format,family:hit.family,stockId:hit.id};
    }
    const is120=/\b120\b|\(120\)|·\s*120/.test(name);
    const isFuji=/fuji|superia|velvia|provia|acros|natura|venus/i.test(name);
    const isCine=/cine|vision3|500t|250d|800t|400d|5219|5207/i.test(name);
    const isLomo=/lomo|lomography|metropolis|purple|turquoise/i.test(name);
    const isBw=/bw|b&w|black|mono|hp5|fp4|delta|xp2|pan\s*f|tri-?x|tmax|acros|foma|kentmere|黑白/i.test(name);
    const family=isCine?'cine':isFuji?'fuji':isLomo?'lomo':isBw?'ilford':'kodak';
    const accent=isFuji?'#1fa055':isCine?'#d63b2f':isLomo?'#7c4aa8':isBw?'#8d929a':'#e2a634';
    return {key:name.toUpperCase().replace(/\s+/g,' '),fullName:name,shortName:name,category:(isBw?'黑白':'胶片')+(is120?' · 120':''),unknown:false,accent,format:is120?'120':'135',family};
  }

  // Per-stock square film-box packaging definitions (faithful brand color blocking, stripes & typography).
  const ICON_LIVERY={
    // ---- 135 / 35mm Film Boxes ----
    'kodak-portra-400':{brand:'PORTRA',sub:'KODAK',iso:'400',layout:'split',top:'#eab43c',bot:'#1e1c1a',split:21.5,stripe:'#f7e7ba',brandCol:'#1d1812',subCol:'#b8281d',isoCol:'#f6c959'},
    'kodak-portra-160':{brand:'PORTRA',sub:'KODAK',iso:'160',layout:'split',top:'#e9c47c',bot:'#262320',split:21.5,stripe:'#faf0d7',brandCol:'#211b15',subCol:'#b8281d',isoCol:'#f2d394'},
    'kodak-portra-800':{brand:'PORTRA',sub:'KODAK',iso:'800',layout:'split',top:'#e68b24',bot:'#1b1816',split:21.5,stripe:'#f9c56b',brandCol:'#1d150f',subCol:'#8f1c12',isoCol:'#f7ad48'},
    'kodak-gold-200':{brand:'GOLD',sub:'KODAK',iso:'200',layout:'slash',top:'#f4bf1a',bot:'#c9261d',split:23.6,stripe:'#1b1918',stripe2:'#f8da68',brandCol:'#1c1610',subCol:'#b82018',isoCol:'#ffffff'},
    'kodak-colorplus-200':{brand:'COLOR+',sub:'KODAK',iso:'200',layout:'tri',top:'#f5c728',bot:'#ffffff',split:19.8,stripe:'#d62e22',stripe2:'#f09a24',stripe3:'#2560ab',brandCol:'#1d1610',subCol:'#bd241a',isoCol:'#1c1e22'},
    'kodak-ultramax-400':{brand:'ULTRAMAX',sub:'KODAK',iso:'400',layout:'split',top:'#f4be1a',bot:'#1a52a8',split:21.2,stripe:'#d92d22',brandCol:'#1c1610',subCol:'#b82018',isoCol:'#ffffff'},
    'kodak-ektar-100':{brand:'EKTAR',sub:'KODAK',iso:'100',layout:'corner',top:'#c62127',bot:'#1a1819',split:22.4,stripe:'#f3be26',corner:'#f3be26',brandCol:'#ffffff',subCol:'#1a1612',isoCol:'#f6ca4e'},
    'kodak-trix-400':{brand:'TRI-X',sub:'KODAK',iso:'400',layout:'split',top:'#f2b91c',bot:'#1f2126',split:21.2,stripe:'#e3e6eb',brandCol:'#1c1710',subCol:'#b82018',isoCol:'#ffffff'},
    'kodak-vision3-500t':{brand:'VISION3',sub:'5219',iso:'500T',layout:'cine',top:'#1c2028',bot:'#235f9e',split:21.2,stripe:'#e9a92e',stripe2:'#69b4e8',brandCol:'#f2c562',subCol:'#98a6b8',isoCol:'#ffffff'},
    'kodak-vision3-250d':{brand:'VISION3',sub:'5207',iso:'250D',layout:'cine',top:'#201e1c',bot:'#dd9322',split:21.2,stripe:'#4da2ba',stripe2:'#f7d682',brandCol:'#f4c660',subCol:'#b8aea2',isoCol:'#1c1710'},
    'cinestill-800t':{brand:'CineStill',sub:'800T',iso:'800T',layout:'cine',top:'#191a1f',bot:'#191a1f',split:22.4,stripe:'#d9332a',stripe2:'#2898d4',brandCol:'#ffffff',subCol:'#f08880',isoCol:'#7dd4ff',hideSub:true},
    'cinestill-400d':{brand:'CineStill',sub:'400D',iso:'400D',layout:'cine',top:'#1e1d20',bot:'#1e1d20',split:22.4,stripe:'#e06b24',stripe2:'#f3c850',brandCol:'#ffffff',subCol:'#f2b07a',isoCol:'#f9d46e',hideSub:true},
    'fuji-superia-400':{brand:'SUPERIA',sub:'FUJI',iso:'400',layout:'fuji',top:'#f6f8f6',bot:'#0d8848',split:19.6,stripe:'#d92b2b',stripe2:'#2a88c8',brandCol:'#0c6c39',subCol:'#d92b2b',isoCol:'#ffffff'},
    'fuji-c200':{brand:'FUJICOLOR',sub:'FUJI',iso:'200',layout:'fuji',top:'#1aa152',bot:'#f6f8f6',split:20.8,stripe:'#df362a',stripe2:'#8cd89e',brandCol:'#ffffff',subCol:'#dff7e6',isoCol:'#0d783d'},
    'fuji-velvia-50':{brand:'Velvia',sub:'FUJI',iso:'50',layout:'fuji',top:'#191c20',bot:'#128c4c',split:21.2,stripe:'#9e3a8a',stripe2:'#d8dfe6',brandCol:'#eef2f5',subCol:'#d4a8d4',isoCol:'#ffffff'},
    'fuji-provia-100f':{brand:'Provia',sub:'FUJI',iso:'100F',layout:'fuji',top:'#e4e8ee',bot:'#1f5b99',split:20.2,stripe:'#1b9458',stripe2:'#9ec5eb',brandCol:'#1a3d66',subCol:'#1b7a48',isoCol:'#ffffff'},
    'ilford-hp5-400':{brand:'HP5 PLUS',sub:'ILFORD',iso:'400',layout:'ilford',top:'#1b1d21',bot:'#f4f6f8',split:20.8,stripe:'#169c56',brandCol:'#ffffff',subCol:'#7de0aa',isoCol:'#17191d'},
    'ilford-delta-400':{brand:'DELTA',sub:'ILFORD',iso:'400',layout:'ilford',top:'#d4dae2',bot:'#21242a',split:20.8,stripe:'#2885c2',brandCol:'#191d24',subCol:'#1f6fa3',isoCol:'#ffffff'},

    // ---- 120 Medium-Format Pro-Pack Boxes ----
    'kodak-portra-400-120':{brand:'PORTRA',sub:'KODAK',iso:'400',layout:'split',top:'#eab43c',bot:'#1e1c1a',split:21.5,stripe:'#f7e7ba',brandCol:'#1d1812',subCol:'#b8281d',isoCol:'#f6c959'},
    'kodak-portra-160-120':{brand:'PORTRA',sub:'KODAK',iso:'160',layout:'split',top:'#e9c47c',bot:'#262320',split:21.5,stripe:'#faf0d7',brandCol:'#211b15',subCol:'#b8281d',isoCol:'#f2d394'},
    'kodak-gold-200-120':{brand:'GOLD',sub:'KODAK',iso:'200',layout:'slash',top:'#f4bf1a',bot:'#c9261d',split:23.6,stripe:'#1b1918',stripe2:'#f8da68',brandCol:'#1c1610',subCol:'#b82018',isoCol:'#ffffff'},
    'kodak-ektar-100-120':{brand:'EKTAR',sub:'KODAK',iso:'100',layout:'corner',top:'#c62127',bot:'#1a1819',split:22.4,stripe:'#f3be26',corner:'#f3be26',brandCol:'#ffffff',subCol:'#1a1612',isoCol:'#f6ca4e'},
    'kodak-trix-400-120':{brand:'TRI-X',sub:'KODAK',iso:'400',layout:'split',top:'#f2b91c',bot:'#1f2126',split:21.2,stripe:'#e3e6eb',brandCol:'#1c1710',subCol:'#b82018',isoCol:'#ffffff'},
    'cinestill-800t-120':{brand:'CineStill',sub:'800T',iso:'800T',layout:'cine',top:'#191a1f',bot:'#191a1f',split:22.4,stripe:'#d9332a',stripe2:'#2898d4',brandCol:'#ffffff',subCol:'#f08880',isoCol:'#7dd4ff',hideSub:true},
    'fuji-pro-400h-120':{brand:'PRO',sub:'FUJI',iso:'400H',layout:'fuji',top:'#d2ecde',bot:'#12874a',split:20.2,stripe:'#4cb29d',stripe2:'#a7e5c6',brandCol:'#0e5c33',subCol:'#d42d2a',isoCol:'#ffffff'},
    'fuji-acros-100-120':{brand:'ACROS II',sub:'NEOPAN',iso:'100',layout:'fuji',top:'#e4e7ec',bot:'#1b1d21',split:20.6,stripe:'#cc2f2c',stripe2:'#b4bac4',brandCol:'#1a1c20',subCol:'#a82522',isoCol:'#ffffff'},
    'fuji-velvia-50-120':{brand:'Velvia',sub:'FUJI',iso:'50',layout:'fuji',top:'#191c20',bot:'#128c4c',split:21.2,stripe:'#9e3a8a',stripe2:'#d8dfe6',brandCol:'#eef2f5',subCol:'#d4a8d4',isoCol:'#ffffff'},
    'fuji-provia-100f-120':{brand:'Provia',sub:'FUJI',iso:'100F',layout:'fuji',top:'#e4e8ee',bot:'#1f5b99',split:20.2,stripe:'#1b9458',stripe2:'#9ec5eb',brandCol:'#1a3d66',subCol:'#1b7a48',isoCol:'#ffffff'},
    'ilford-hp5-120':{brand:'HP5 PLUS',sub:'ILFORD',iso:'400',layout:'ilford',top:'#1b1d21',bot:'#f4f6f8',split:20.8,stripe:'#169c56',brandCol:'#ffffff',subCol:'#7de0aa',isoCol:'#17191d'},
    'ilford-delta-100-120':{brand:'DELTA',sub:'ILFORD',iso:'100',layout:'ilford',top:'#e5e8ee',bot:'#23262e',split:20.8,stripe:'#5a5fab',brandCol:'#1b1e28',subCol:'#4b5096',isoCol:'#ffffff'}
  };

  let svgUid=0;

  function extractCustomIso(name,is120){
    const s=clean(name);
    const m=s.match(/(?:^|[^0-9])(50|64|80|100|125|160|200|250|320|400|500|800|1600|3200)(T|D|H|F|TX)?(?=$|[^0-9])/i);
    if(m)return (m[1]+(m[2]||'')).toUpperCase();
    return is120?'120':'135';
  }

  function extractCustomBrand(name){
    const s=clean(name).replace(/\(?(?:120|135|35mm)\)?/gi,'').trim();
    const tok=s.split(/\s+/)[0]||'FILM';
    if(/^lomography$/i.test(tok))return 'LOMO';
    return tok.toUpperCase().slice(0,7);
  }

  function customLivery(spec){
    const is120=spec?.format==='120';
    const fam=spec?.family||'kodak';
    const brand=extractCustomBrand(spec?.fullName||spec?.shortName||'FILM');
    const iso=extractCustomIso(spec?.fullName||spec?.shortName||'',is120);
    if(fam==='fuji')return {brand,sub:'FILM',iso,layout:'fuji',top:'#1ca052',bot:'#f5f8f6',split:20.8,stripe:'#d9332a',brandCol:'#ffffff',subCol:'#daf5e4',isoCol:'#0e753b'};
    if(fam==='cine')return {brand,sub:'CINE',iso,layout:'cine',top:'#1d1e24',bot:'#1d1e24',split:22.0,stripe:'#d6382b',stripe2:'#e8a82e',brandCol:'#ffffff',subCol:'#f2c562',isoCol:'#ffd87a'};
    if(fam==='lomo')return {brand,sub:'LOMO',iso,layout:'split',top:'#6d3d9c',bot:'#1e1b24',split:21.5,stripe:'#eb7e36',brandCol:'#ffffff',subCol:'#f6c89e',isoCol:'#f7c479'};
    if(fam==='ilford')return {brand,sub:'B&W',iso,layout:'ilford',top:'#1f2126',bot:'#f2f4f7',split:20.6,stripe:'#808691',brandCol:'#ffffff',subCol:'#cfd4dc',isoCol:'#1b1d22'};
    return {brand,sub:'FILM',iso,layout:'split',top:'#edb736',bot:'#201e1c',split:21.5,stripe:'#d93926',brandCol:'#1d1710',subCol:'#b82a1c',isoCol:'#f7cb5a'};
  }

  // Authentic retail film-box icons (from PhotoFilmArt transparent WebP) with bespoke SVG fallback for custom/unknown/darkroom.
  function renderFilmSvg(spec,cls=''){
    const svgCls='gearImg filmIco'+(cls?' '+cls:'');
    const artKey=spec?.stockId;
    const artSrc=artKey&&window.PhotoFilmArt&&window.PhotoFilmArt[artKey];
    if(artSrc){
      return '<img class="'+svgCls+'" src="'+artSrc+'" alt="" draggable="false" decoding="async">';
    }
    const g='fi'+(++svgUid);

    // Minimalist darkroom negative carrier icon
    if(spec?.stockId==='darkroom-clean'||spec?.format==='darkroom'){
      return '<svg class="'+svgCls+'" viewBox="0 0 64 48" aria-hidden="true">'+
        '<defs>'+
          '<linearGradient id="'+g+'d" x1="0" y1="0" x2="1" y2="1"><stop offset="0%" stop-color="#2c2e34"/><stop offset="100%" stop-color="#111215"/></linearGradient>'+
        '</defs>'+
        '<ellipse cx="32" cy="43.5" rx="23" ry="2.1" fill="rgba(0,0,0,0.12)"/>'+
        '<rect x="6" y="7" width="52" height="34" rx="3" fill="url(#'+g+'d)" stroke="#0d0e11" stroke-width="0.6"/>'+
        '<rect x="12" y="12" width="40" height="24" rx="1.2" fill="#e8eaee" stroke="#3c4048" stroke-width="0.6"/>'+
        '<rect x="14.2" y="14.2" width="35.6" height="19.6" fill="#cfd4dc"/>'+
        '<path d="M14.2 29.5 L24 21.8 L31.2 27.2 L39.2 19.8 L49.8 29.5 V33.8 H14.2 Z" fill="#9ba2ad"/>'+
        '<circle cx="21.2" cy="19.5" r="2.2" fill="#f7f9fb"/>'+
      '</svg>';
    }

    // Unrecorded / "全部胶片" frosted monochrome studio prototype film box (matches cam-unknown & lens-unknown)
    if(spec?.unknown){
      return '<svg class="'+svgCls+'" viewBox="0 0 64 48" aria-hidden="true">'+
        '<defs>'+
          '<linearGradient id="'+g+'u" x1="0" y1="0" x2="1" y2="1">'+
            '<stop offset="0%" stop-color="#f3f4f7"/><stop offset="55%" stop-color="#e3e6ec"/><stop offset="100%" stop-color="#cfd4dc"/>'+
          '</linearGradient>'+
        '</defs>'+
        '<ellipse cx="32" cy="42.8" rx="23" ry="2.1" fill="rgba(0,0,0,0.09)"/>'+
        '<rect x="6" y="8" width="52" height="32" rx="3" fill="url(#'+g+'u)" stroke="#bfc5cf" stroke-width="0.7"/>'+
        '<rect x="6.5" y="16.5" width="51" height="15" fill="rgba(255,255,255,0.52)"/>'+
        '<text x="32" y="27.2" text-anchor="middle" fill="#8b919c" font-size="9.5" font-weight="800" font-family="system-ui,-apple-system,sans-serif" letter-spacing="1.0">FILM</text>'+
      '</svg>';
    }

    const is120=spec?.format==='120';
    const liv=(spec?.stockId&&ICON_LIVERY[spec.stockId])||customLivery(spec);

    // Square box geometry: 135 is crisp 42x42 centered; 120 adds a subtle pro-pack back box edge + crisp 120 corner tag.
    const bx=is120?9.8:11.0;
    const by=is120?3.8:2.2;
    const bs=is120?40.6:42.4;
    const cx=bx+bs/2;
    const splitY=by+(liv.split-2.2)*(bs/42.4);
    const barW=liv.layout==='ilford'?4.6:0;
    const tcx=cx+barW*0.42;

    const brandSize=liv.brand.length>=8?5.3:liv.brand.length>=6?6.0:6.8;
    const isoSize=liv.iso.length>=4?11.6:liv.iso.length===3?14.0:15.0;
    const hasSub=!!liv.sub&&!liv.hideSub;
    const brandY=splitY-(liv.layout==='slash'?4.4:liv.layout==='cine'?4.4:3.2);
    const subY=by+7.1;
    const isoY=by+bs-6.0;

    // Build interior artwork according to brand layout archetype
    let art='';
    art+='<rect x="'+bx+'" y="'+by+'" width="'+bs+'" height="'+bs+'" fill="'+liv.bot+'"/>';
    art+='<rect x="'+bx+'" y="'+by+'" width="'+bs+'" height="'+(splitY-by).toFixed(1)+'" fill="'+liv.top+'"/>';

    if(liv.layout==='slash'){
      // Kodak Gold iconic warm-gold with crisp angled crimson slash cleanly below GOLD
      art+='<polygon points="'+bx+','+(splitY+1.4).toFixed(1)+' '+(bx+bs)+','+(splitY-2.6).toFixed(1)+' '+(bx+bs)+','+(by+bs)+' '+bx+','+(by+bs)+'" fill="'+liv.bot+'"/>';
      art+='<polygon points="'+bx+','+(splitY-0.6).toFixed(1)+' '+(bx+bs)+','+(splitY-4.6).toFixed(1)+' '+(bx+bs)+','+(splitY-2.4).toFixed(1)+' '+bx+','+(splitY+1.6).toFixed(1)+'" fill="'+liv.stripe+'"/>';
      if(liv.stripe2)art+='<polygon points="'+bx+','+(splitY+1.6).toFixed(1)+' '+(bx+bs)+','+(splitY-2.4).toFixed(1)+' '+(bx+bs)+','+(splitY-1.0).toFixed(1)+' '+bx+','+(splitY+3.0).toFixed(1)+'" fill="'+liv.stripe2+'"/>';
    }else if(liv.layout==='tri'){
      // Kodak ColorPlus retro triple color racing stripes
      art+='<rect x="'+bx+'" y="'+(splitY-0.8).toFixed(1)+'" width="'+bs+'" height="1.7" fill="'+liv.stripe+'"/>';
      art+='<rect x="'+bx+'" y="'+(splitY+0.9).toFixed(1)+'" width="'+bs+'" height="1.6" fill="'+liv.stripe2+'"/>';
      art+='<rect x="'+bx+'" y="'+(splitY+2.5).toFixed(1)+'" width="'+bs+'" height="1.7" fill="'+liv.stripe3+'"/>';
    }else if(liv.layout==='cine'){
      // CineStill / Vision3 cinema angled dual neon/tungsten stripes cleanly below brand
      art+='<polygon points="'+bx+','+(splitY+0.4).toFixed(1)+' '+(bx+bs)+','+(splitY-2.2).toFixed(1)+' '+(bx+bs)+','+(splitY+0.8).toFixed(1)+' '+bx+','+(splitY+3.4).toFixed(1)+'" fill="'+liv.stripe+'"/>';
      if(liv.stripe2)art+='<polygon points="'+bx+','+(splitY+3.4).toFixed(1)+' '+(bx+bs)+','+(splitY+0.8).toFixed(1)+' '+(bx+bs)+','+(splitY+3.2).toFixed(1)+' '+bx+','+(splitY+5.8).toFixed(1)+'" fill="'+liv.stripe2+'"/>';
    }else if(liv.layout==='fuji'){
      // Fujifilm signature top-left crimson accent mark + crisp color divider band
      art+='<rect x="'+bx+'" y="'+(splitY-0.9).toFixed(1)+'" width="'+bs+'" height="2.4" fill="'+liv.stripe+'"/>';
      if(liv.stripe2)art+='<rect x="'+bx+'" y="'+(splitY+1.5).toFixed(1)+'" width="'+bs+'" height="1.5" fill="'+liv.stripe2+'"/>';
      if(liv.sub==='FUJI')art+='<rect x="'+(bx+3.4).toFixed(1)+'" y="'+(by+3.6).toFixed(1)+'" width="3.6" height="3.6" rx="0.6" fill="#d92b2b"/>';
    }else if(liv.layout==='ilford'){
      // Ilford iconic bold left vertical brand bar + stark B&W horizontal split
      art+='<rect x="'+bx+'" y="'+by+'" width="'+barW+'" height="'+bs+'" fill="'+liv.stripe+'"/>';
      art+='<rect x="'+(bx+barW)+'" y="'+(splitY-0.8).toFixed(1)+'" width="'+(bs-barW)+'" height="1.8" fill="'+liv.stripe+'"/>';
    }else{
      // Kodak Pro (Portra / Ektar / Tri-X / Ultramax / Lomo) clean high-contrast horizontal split
      art+='<rect x="'+bx+'" y="'+(splitY-0.9).toFixed(1)+'" width="'+bs+'" height="2.3" fill="'+liv.stripe+'"/>';
      if(liv.corner){
        art+='<rect x="'+bx+'" y="'+by+'" width="18" height="7.6" fill="'+liv.corner+'"/>';
      }
    }

    // Top micro brand label (left-aligned on 120 so it never collides with the top-right 120 corner pill)
    if(hasSub){
      if(liv.corner){
        art+='<text x="'+(bx+9.0).toFixed(1)+'" y="'+subY.toFixed(1)+'" text-anchor="middle" fill="'+liv.subCol+'" font-size="4.3" font-weight="800" font-family="system-ui,-apple-system,sans-serif" letter-spacing="0.45">'+esc(liv.sub)+'</text>';
      }else if(is120){
        const sx=liv.layout==='ilford'?(bx+barW+2.6):liv.sub==='FUJI'?(bx+8.4):(bx+3.6);
        art+='<text x="'+sx.toFixed(1)+'" y="'+subY.toFixed(1)+'" text-anchor="start" fill="'+liv.subCol+'" font-size="4.2" font-weight="800" font-family="system-ui,-apple-system,sans-serif" letter-spacing="0.4">'+esc(liv.sub)+'</text>';
      }else{
        const sx=liv.sub==='FUJI'?(bx+8.4):tcx;
        const anchor=liv.sub==='FUJI'?'start':'middle';
        art+='<text x="'+sx.toFixed(1)+'" y="'+subY.toFixed(1)+'" text-anchor="'+anchor+'" fill="'+liv.subCol+'" font-size="4.3" font-weight="800" font-family="system-ui,-apple-system,sans-serif" letter-spacing="0.45">'+esc(liv.sub)+'</text>';
      }
    }

    // Stock name & bold ISO centerpiece
    const effBrandY=liv.hideSub?(by+(splitY-by)*0.56):brandY;
    art+='<text x="'+tcx.toFixed(1)+'" y="'+effBrandY.toFixed(1)+'" text-anchor="middle" fill="'+liv.brandCol+'" font-size="'+(liv.hideSub?brandSize+0.8:brandSize)+'" font-weight="800" font-family="system-ui,-apple-system,sans-serif" letter-spacing="0.2">'+esc(liv.brand)+'</text>';
    art+='<text x="'+tcx.toFixed(1)+'" y="'+isoY.toFixed(1)+'" text-anchor="middle" fill="'+liv.isoCol+'" font-size="'+isoSize+'" font-weight="900" font-family="system-ui,-apple-system,sans-serif" letter-spacing="-0.4">'+esc(liv.iso)+'</text>';

    // Subtle real cardboard box top-flap crease + crisp paperboard studio lighting sheen
    const flapY=(by+4.6).toFixed(1);
    const backPack=is120
      ?'<rect x="'+(bx+3.4).toFixed(1)+'" y="'+(by-2.2).toFixed(1)+'" width="'+bs+'" height="'+bs+'" rx="3.2" fill="'+liv.top+'" stroke="rgba(0,0,0,0.22)" stroke-width="0.6" opacity="0.82"/>'+
        '<rect x="'+(bx+3.4).toFixed(1)+'" y="'+(by-2.2).toFixed(1)+'" width="'+bs+'" height="'+bs+'" rx="3.2" fill="rgba(0,0,0,0.18)"/>'
      :'';
    const formatPill=is120
      ?'<rect x="'+(bx+bs-13.2).toFixed(1)+'" y="'+(by-1.4).toFixed(1)+'" width="14.6" height="6.8" rx="1.9" fill="#181a1e" stroke="rgba(255,255,255,0.42)" stroke-width="0.55"/>'+
        '<text x="'+(bx+bs-5.9).toFixed(1)+'" y="'+(by+3.5).toFixed(1)+'" text-anchor="middle" fill="#ffffff" font-size="4.8" font-weight="800" font-family="system-ui,-apple-system,sans-serif" letter-spacing="0.2">120</text>'
      :'';

    return '<svg class="'+svgCls+'" viewBox="0 0 64 48" aria-hidden="true">'+
      '<defs>'+
        '<linearGradient id="'+g+'sh" x1="0" y1="0" x2="1" y2="1">'+
          '<stop offset="0%" stop-color="rgba(255,255,255,0.20)"/>'+
          '<stop offset="38%" stop-color="rgba(255,255,255,0.03)"/>'+
          '<stop offset="76%" stop-color="rgba(0,0,0,0.04)"/>'+
          '<stop offset="100%" stop-color="rgba(0,0,0,0.20)"/>'+
        '</linearGradient>'+
        '<clipPath id="'+g+'cp"><rect x="'+bx+'" y="'+by+'" width="'+bs+'" height="'+bs+'" rx="3.2"/></clipPath>'+
      '</defs>'+
      '<ellipse cx="32" cy="46.2" rx="19.5" ry="1.8" fill="rgba(0,0,0,0.13)"/>'+
      backPack+
      '<g clip-path="url(#'+g+'cp)">'+
        art+
        '<line x1="'+bx+'" y1="'+flapY+'" x2="'+(bx+bs)+'" y2="'+flapY+'" stroke="rgba(255,255,255,0.22)" stroke-width="0.6"/>'+
        '<line x1="'+bx+'" y1="'+(by+4.0).toFixed(1)+'" x2="'+(bx+bs)+'" y2="'+(by+4.0).toFixed(1)+'" stroke="rgba(0,0,0,0.12)" stroke-width="0.5"/>'+
        '<rect x="'+bx+'" y="'+by+'" width="'+bs+'" height="'+bs+'" fill="url(#'+g+'sh)"/>'+
      '</g>'+
      '<rect x="'+bx+'" y="'+by+'" width="'+bs+'" height="'+bs+'" rx="3.2" fill="none" stroke="rgba(0,0,0,0.18)" stroke-width="0.65"/>'+
      '<rect x="'+(bx+0.6).toFixed(1)+'" y="'+(by+0.6).toFixed(1)+'" width="'+(bs-1.2).toFixed(1)+'" height="'+(bs-1.2).toFixed(1)+'" rx="2.7" fill="none" stroke="rgba(255,255,255,0.18)" stroke-width="0.5"/>'+
      formatPill+
    '</svg>';
  }

  // ---- Shared Exact Geometry (matches macOS Swift, Windows C#, Android Java) ----
  const MAX_CANVAS_EDGE=12247;
  const MAX_PIXELS=150000000;

  function stripMetrics(photoW,photoH,stock){
    if(stock.format==='135'){
      const isPortrait=photoH>photoW;
      const shortSide=isPortrait?photoW:photoH;
      const unit=shortSide/24.0;
      const rebate=Math.max(4,Math.round(5.50*unit));
      const side=Math.max(2,Math.round(1.00*unit));
      const stripW=isPortrait?(photoW+2*rebate):(photoW+2*side);
      const stripH=isPortrait?(photoH+2*side):(photoH+2*rebate);
      return {isPortrait,unit,rebate,side,stripW,stripH,photoX:isPortrait?rebate:side,photoY:isPortrait?side:rebate};
    }
    if(stock.format==='120'){
      const unit=Math.min(photoW,photoH)/56.0;
      const rebate=Math.max(6,Math.round(3.50*unit));
      const side=Math.max(4,Math.round(2.60*unit));
      return {isPortrait:false,unit,rebate,side,stripW:photoW+2*side,stripH:photoH+2*rebate,photoX:side,photoY:rebate};
    }
    // darkroom minimalist gate
    const b=Math.max(6,Math.round(Math.min(photoW,photoH)*0.048));
    return {isPortrait:false,unit:Math.min(photoW,photoH)/56.0,rebate:b,side:b,stripW:photoW+2*b,stripH:photoH+2*b,photoX:b,photoY:b};
  }

  function measureFilmCanvas(srcW,srcH,stock,opts){
    if(!srcW||!srcH)return null;
    const original=opts.size===0;
    const mounted=(opts.filmMount||'mounted')==='mounted';
    const margin=mounted?(opts.margin??6):0;

    // First compute raw 1:1 strip proportions at original photo dimensions
    const rawM=stripMetrics(srcW,srcH,stock);
    if(!mounted){
      // Pure film aspect ratio output
      let outW,outH,pW,pH;
      if(original){
        pW=srcW;pH=srcH;outW=rawM.stripW;outH=rawM.stripH;
      }else{
        const longest=Math.max(rawM.stripW,rawM.stripH);
        const scale=opts.size/longest;
        pW=Math.max(1,Math.round(srcW*scale));
        pH=Math.max(1,Math.round(srcH*scale));
        const sm=stripMetrics(pW,pH,stock);
        outW=sm.stripW;outH=sm.stripH;
      }
      const m=stripMetrics(pW,pH,stock);
      const valid=outW>0&&outH>0&&outW*outH<=MAX_PIXELS&&Math.max(outW,outH)<=MAX_CANVAS_EDGE;
      return {outW:m.stripW,outH:m.stripH,stripX:0,stripY:0,stripW:m.stripW,stripH:m.stripH,
        photoX:m.photoX,photoY:m.photoY,photoW:pW,photoH:pH,gap:0,valid,metrics:m};
    }

    // Mounted inside square mat canvas
    const stripLongest=Math.max(rawM.stripW,rawM.stripH);
    let canvasSize,gap,pW,pH;
    if(original){
      const denom=100-2*margin;
      gap=Math.round(stripLongest*margin/denom);
      canvasSize=stripLongest+2*gap;
      pW=srcW;pH=srcH;
    }else{
      canvasSize=opts.size;
      gap=Math.round(canvasSize*margin/100);
      const edge=canvasSize-2*gap;
      if(edge<=0)return null;
      const scale=edge/stripLongest;
      pW=Math.max(1,Math.round(srcW*scale));
      pH=Math.max(1,Math.round(srcH*scale));
    }
    let m=stripMetrics(pW,pH,stock);
    if(!original&&(m.stripW>canvasSize||m.stripH>canvasSize)){
      const adj=Math.min(canvasSize/m.stripW,canvasSize/m.stripH);
      pW=Math.max(1,Math.floor(pW*adj));
      pH=Math.max(1,Math.floor(pH*adj));
      m=stripMetrics(pW,pH,stock);
    }
    const stripX=Math.floor((canvasSize-m.stripW)/2);
    const stripY=Math.floor((canvasSize-m.stripH)/2);
    const valid=canvasSize>0&&canvasSize<=MAX_CANVAS_EDGE&&canvasSize*canvasSize<=MAX_PIXELS&&stripX>=0&&stripY>=0;
    return {outW:canvasSize,outH:canvasSize,stripX,stripY,stripW:m.stripW,stripH:m.stripH,
      photoX:stripX+m.photoX,photoY:stripY+m.photoY,photoW:pW,photoH:pH,gap,valid,metrics:m};
  }

  function fontStack(family){
    if(family==='kodak'||family==='cine')return '"DIN Condensed","Bahnschrift SemiCondensed","Avenir Next Condensed","Arial Narrow",sans-serif';
    if(family==='fuji')return '"DIN Alternate","Bahnschrift","Helvetica Neue",Arial,sans-serif';
    return '"Helvetica Neue",Arial,sans-serif';
  }

  function roundRectPath(ctx,x,y,w,h,r){
    const rr=Math.min(r,w/2,h/2);
    ctx.beginPath();
    ctx.moveTo(x+rr,y);
    ctx.arcTo(x+w,y,x+w,y+h,rr);
    ctx.arcTo(x+w,y+h,x,y+h,rr);
    ctx.arcTo(x,y+h,x,y,rr);
    ctx.arcTo(x,y,x+w,y,rr);
    ctx.closePath();
  }

  function drawTri(ctx,x,cy,size,color){
    ctx.fillStyle=color;
    ctx.beginPath();
    ctx.moveTo(x,cy-size*0.52);
    ctx.lineTo(x+size,cy);
    ctx.lineTo(x,cy+size*0.52);
    ctx.closePath();
    ctx.fill();
  }

  function drawDxBarcode(ctx,type,startX,yTop,unit,ink){
    ctx.fillStyle=ink;
    if(type==='keykode'){
      const widths=[0.22,0.48,0.20,0.22,0.62,0.24,0.20,0.44,0.22,0.56,0.20,0.34,0.22,0.50,0.20,0.28];
      let x=startX;
      ctx.globalAlpha=0.88;
      for(const w of widths){
        ctx.fillRect(x,yTop,w*unit,0.92*unit);
        x+=(w+0.18)*unit;
      }
      ctx.globalAlpha=1;
      return;
    }
    const count=type==='ilford'?12:14;
    const step=0.66*unit;
    const bits=type==='fuji'?[1,0,1,1,0,1,0,0,1,1,0,1,0,1]:[1,1,0,1,0,1,1,0,1,0,0,1,1,0];
    for(let i=0;i<count;i++){
      const x=startX+i*step;
      ctx.globalAlpha=0.82;
      ctx.fillRect(x,yTop,0.32*unit,0.30*unit);
      if(bits[i%bits.length]){
        const joined=bits[(i+1)%bits.length]&&i<count-1;
        ctx.globalAlpha=0.88;
        ctx.fillRect(x,yTop+0.44*unit,(joined?0.64:0.38)*unit,0.38*unit);
      }
    }
    ctx.globalAlpha=1;
  }

  function drawFilmCanvas(ctx,image,srcW,srcH,stock,opts,frameNumber=14){
    const layout=measureFilmCanvas(srcW,srcH,stock,opts);
    if(!layout)return null;
    const mounted=(opts.filmMount||'mounted')==='mounted';
    const bg=opts.background==='black'?'#0b0b0c':'#ffffff';
    const showNumbers=opts.filmNumbers!=='hide';
    const showNotch=!!opts.filmNotch&&stock.format==='120';

    if(mounted){
      ctx.fillStyle=bg;
      ctx.fillRect(0,0,layout.outW,layout.outH);
    }

    // Film base rectangle
    ctx.save();
    if(mounted&&opts.background!=='black'){
      ctx.shadowColor='rgba(0,0,0,0.16)';
      ctx.shadowBlur=Math.max(4,layout.outW*0.008);
      ctx.shadowOffsetY=Math.max(1,layout.outW*0.002);
    }
    ctx.fillStyle=stock.base;
    ctx.fillRect(layout.stripX,layout.stripY,layout.stripW,layout.stripH);
    ctx.restore();

    // Draw photo upright inside its film gate window
    const m=layout.metrics;
    const gateRadius=Math.max(1,m.unit*(stock.format==='135'?0.26:0.36));
    ctx.save();
    roundRectPath(ctx,layout.photoX,layout.photoY,layout.photoW,layout.photoH,gateRadius);
    ctx.clip();
    ctx.imageSmoothingQuality='high';
    ctx.drawImage(image,layout.photoX,layout.photoY,layout.photoW,layout.photoH);
    ctx.restore();
    // Subtle darkroom gate micro-border
    ctx.save();
    roundRectPath(ctx,layout.photoX,layout.photoY,layout.photoW,layout.photoH,gateRadius);
    ctx.strokeStyle='rgba(0,0,0,0.48)';
    ctx.lineWidth=Math.max(1,m.unit*0.16);
    ctx.stroke();
    ctx.restore();

    if(stock.format==='darkroom')return layout;

    const unit=m.unit;
    const isKodak=stock.family==='kodak'||stock.family==='cine';

    if(stock.format==='135'){
      // Rotate into horizontal strip coordinate system (w = stripLong, h = stripShort)
      ctx.save();
      let sw,sh;
      if(m.isPortrait){
        ctx.translate(layout.stripX+layout.stripW,layout.stripY);
        ctx.rotate(Math.PI/2);
        sw=layout.stripH;sh=layout.stripW;
      }else{
        ctx.translate(layout.stripX,layout.stripY);
        sw=layout.stripW;sh=layout.stripH;
      }

      // KS-1870 Sprocket holes (1.98 x 2.79 mm, pitch 4.75 mm, rx 0.51 mm)
      const pitch=4.75*unit, hw=1.98*unit, hh=2.79*unit, hr=0.51*unit;
      const holeCount=Math.max(4,Math.round(sw/pitch));
      const startX=(sw-holeCount*pitch)/2+(pitch-hw)/2;
      const topY=2.01*unit;
      const botY=sh-2.01*unit-hh;
      const holeFill=!mounted?'#e6e6e3':(opts.background==='black'?'#1d1d20':'#ffffff');
      const holeStroke=!mounted?'rgba(0,0,0,0.22)':(opts.background==='black'?'rgba(255,255,255,0.09)':'rgba(0,0,0,0.16)');

      for(let i=0;i<holeCount;i++){
        const hx=startX+i*pitch;
        for(const hy of [topY,botY]){
          roundRectPath(ctx,hx,hy,hw,hh,hr);
          ctx.fillStyle=holeFill;
          ctx.fill();
          ctx.strokeStyle=holeStroke;
          ctx.lineWidth=Math.max(0.75,0.10*unit);
          ctx.stroke();
        }
      }

      // Edge markings with brand font + subtle emulsion halation glow
      ctx.save();
      if(stock.glow){
        ctx.shadowColor=stock.ink;
        ctx.shadowBlur=Math.max(1,0.26*unit);
      }
      const fs=(isKodak?1.32:(stock.family==='fuji'?1.04:1.02))*unit;
      const fw=isKodak||stock.family==='ilford'?'700':'600';
      ctx.font=fw+' '+fs.toFixed(2)+'px '+fontStack(stock.family);
      ctx.fillStyle=stock.ink;
      ctx.textBaseline='alphabetic';

      const topBase=1.50*unit;
      const botBase=sh-0.72*unit;
      const padX=1.8*unit;
      const numStr=String(Math.max(0,frameNumber));

      if(stock.family==='cine'){
        ctx.textAlign='left';
        ctx.fillText(stock.topBrand,padX,topBase);
        if(showNumbers){
          const feet=String(420+Math.floor(frameNumber/2)).padStart(4,'0');
          const fr=String((frameNumber*8)%16).padStart(2,'0');
          ctx.textAlign='right';
          ctx.fillText((stock.keykode||'KJ 5219')+' '+feet+'+'+fr,sw-padX,topBase);
        }
      }else{
        ctx.textAlign='center';
        ctx.fillText(stock.topBrand,sw/2,topBase);
        if(showNumbers){
          const x1=sw*0.25, x2=sw*0.75;
          ctx.fillText(numStr,x1,topBase);
          ctx.fillText(numStr+'A',x2,topBase);
          const triS=0.68*unit;
          const triY=1.14*unit;
          if(stock.tri==='kodak'||stock.tri==='ilford')drawTri(ctx,x1-1.95*unit,triY,triS,stock.ink);
          if(stock.tri==='kodak'||stock.tri==='fuji')drawTri(ctx,x2-2.25*unit,triY,triS,stock.ink);
        }
      }

      // Bottom edge: brand left + 2-row DX barcode + emulsion code right
      ctx.font=fw+' '+(fs*0.94).toFixed(2)+'px '+fontStack(stock.family);
      ctx.textAlign='left';
      ctx.fillText(stock.botBrand,padX,botBase);
      const dxStart=stock.botCode?sw*0.54:sw*0.70;
      drawDxBarcode(ctx,stock.dxType,dxStart,sh-1.58*unit,unit,stock.ink);
      if(stock.botCode){
        ctx.textAlign='right';
        ctx.fillText(stock.botCode,sw-padX,botBase);
      }
      ctx.restore();
      ctx.restore();
    }else if(stock.format==='120'){
      ctx.save();
      ctx.translate(layout.stripX,layout.stripY);
      const sw=layout.stripW, sh=layout.stripH;
      if(stock.glow){
        ctx.shadowColor=stock.ink;
        ctx.shadowBlur=Math.max(1,0.34*unit);
      }
      const fs=(isKodak?2.15:(stock.family==='fuji'?1.65:1.62))*unit;
      const fw=isKodak||stock.family==='ilford'?'700':'600';
      ctx.font=fw+' '+fs.toFixed(2)+'px '+fontStack(stock.family);
      ctx.fillStyle=stock.ink;
      ctx.textBaseline='alphabetic';
      const padX=3.2*unit;
      const topBase=2.55*unit;
      const botBase=sh-1.05*unit;

      ctx.textAlign='left';
      ctx.fillText(stock.topBrand,padX,topBase);

      // Top right brand marker
      const cy=1.88*unit;
      if(stock.topMark==='kodakTri'){
        for(const dx of [12.7,9.9,7.1])drawTri(ctx,sw-dx*unit,cy,1.35*unit,stock.ink);
      }else if(stock.topMark==='kodakTri2'){
        for(const dx of [9.9,7.1])drawTri(ctx,sw-dx*unit,cy,1.35*unit,stock.ink);
      }else if(stock.topMark==='kodakDot'){
        for(const dx of [8.8,6.3]){ctx.beginPath();ctx.arc(sw-dx*unit,cy,0.62*unit,0,Math.PI*2);ctx.fill()}
      }else if(stock.topMark==='ilfordDots'){
        for(const dx of [13.0,9.2,5.4]){ctx.beginPath();ctx.arc(sw-dx*unit,cy,0.34*unit,0,Math.PI*2);ctx.fill()}
      }else if(stock.topMark==='fujiArrow'){
        drawTri(ctx,sw-(showNumbers?10.8:5.8)*unit,cy,1.35*unit,stock.ink);
        if(showNumbers){
          ctx.textAlign='right';
          ctx.fillText(String(frameNumber).padStart(2,'0'),sw-padX,topBase);
        }
      }

      // Bottom edge
      if(stock.showNum120&&showNumbers){
        const numLabel=stock.family==='fuji'?String(frameNumber).padStart(2,'0'):String(frameNumber);
        ctx.textAlign='left';
        ctx.font='700 '+(isKodak?2.55:2.05)*unit+'px '+fontStack(stock.family);
        ctx.fillText(numLabel,padX,botBase+0.12*unit);
        ctx.font=fw+' '+(fs*0.96).toFixed(2)+'px '+fontStack(stock.family);
        ctx.textAlign='right';
        ctx.fillText(stock.botBrand,sw-padX,botBase);
      }else{
        ctx.textAlign='center';
        ctx.font=fw+' '+(fs*0.96).toFixed(2)+'px '+fontStack(stock.family);
        ctx.fillText(stock.botBrand,sw/2,botBase);
      }
      ctx.restore();

      // Optional iconic Hasselblad A12 twin V-notch on left photo gate edge
      if(showNotch){
        ctx.save();
        ctx.fillStyle=stock.base;
        const gx=layout.photoX-0.05*unit;
        for(const frac of [0.22,0.26]){
          const ny=layout.photoY+layout.photoH*frac;
          ctx.beginPath();
          ctx.moveTo(gx,ny-0.65*unit);
          ctx.lineTo(gx+0.82*unit,ny);
          ctx.lineTo(gx,ny+0.65*unit);
          ctx.closePath();
          ctx.fill();
        }
        ctx.restore();
      }
    }
    return layout;
  }

  return {
    NONE,STOCKS,DEFAULT_FALLBACK,clean,isMediumFormatCamera,findStockByIdOrName,
    resolveBorderStock,filmKey,filmSpec,renderFilmSvg,measureFilmCanvas,drawFilmCanvas
  };
})();
