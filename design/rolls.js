'use strict';
// Film roll grouping, batch film/gear assignment dialog, and full-roll film-border
// Contact Sheet preview & export studio shared across desktop, Android, and prototype.
window.PhotoRolls=(()=>{
  const MAX_LENGTH=80;
  const SETTINGS_KEY='photoDesk.contactSheet.v1';
  const KEEP='__keep__', CLEAR='__clear__', CUSTOM='__custom__';
  const byZh=new Intl.Collator('zh-Hans-CN',{numeric:true,sensitivity:'base'});
  const esc=s=>String(s??'').replace(/[&<>"']/g,c=>({'&':'&amp;','<':'&lt;','>':'&gt;','"':'&quot;',"'":'&#39;'}[c]));
  const pressed=(btn,yes)=>{if(btn)btn.setAttribute('aria-pressed',String(!!yes))};

  function clean(raw){
    if(raw==null)return '';
    const s=String(raw).replace(/\0/g,' ').replace(/\s+/g,' ').trim();
    if(!s||/^[-–—]+$/.test(s)||/^(unknown|n\/a|none)$/i.test(s))return '';
    return s;
  }

  function normalizeInput(raw){
    if(raw==null)return '';
    return String(raw).normalize('NFKC')
      .replace(/[\u0000-\u001f\u007f-\u009f]/g,ch=>/\s/.test(ch)?' ':'')
      .replace(/\s+/g,' ')
      .trim();
  }

  function rollName(photo){
    return clean(photo?.info?.roll);
  }

  function rollKey(photo){
    const n=rollName(photo);
    return n?n.toUpperCase():'';
  }

  function dateStrOf(p){
    return String(p?.info?.date||p?.date||'').trim();
  }

  function dateDayOf(p){
    const d=dateStrOf(p);
    const m=d.match(/(\d{4})[-./:](\d{2})[-./:](\d{2})/);
    return m?m[1]+'.'+m[2]+'.'+m[3]:'';
  }

  function compareChrono(a,b){
    const da=dateStrOf(a), db=dateStrOf(b);
    if(da!==db)return da<db?-1:1;
    return byZh.compare(String(a?.file||''),String(b?.file||''))||String(a?.id??a?.i??'').localeCompare(String(b?.id??b?.i??''));
  }

  function mostFrequent(list,getter){
    const counts=new Map();
    for(const item of list){
      const val=clean(getter(item));
      if(!val)continue;
      const k=val.toUpperCase();
      const cur=counts.get(k);
      if(cur){cur.count++;}else{counts.set(k,{value:val,count:1})}
    }
    let best=null;
    for(const entry of counts.values()){
      if(!best||entry.count>best.count)best=entry;
    }
    return best?best.value:'';
  }

  function formatDateRange(photos){
    const days=photos.map(dateDayOf).filter(Boolean).sort();
    if(!days.length)return '';
    const lo=days[0], hi=days[days.length-1];
    if(lo===hi)return lo;
    if(lo.slice(0,4)===hi.slice(0,4))return lo+' – '+hi.slice(5);
    return lo+' – '+hi;
  }

  function summarizeRolls(photos){
    const map=new Map();
    for(const p of photos||[]){
      if(!p||p.trashed)continue;
      const name=rollName(p);
      if(!name)continue;
      const key=name.toUpperCase();
      let g=map.get(key);
      if(!g){g={key,nameCounts:new Map(),photos:[]};map.set(key,g)}
      g.nameCounts.set(name,(g.nameCounts.get(name)||0)+1);
      g.photos.push(p);
    }
    const out=[];
    for(const g of map.values()){
      let bestName='', bestN=-1;
      for(const [nm,cnt] of g.nameCounts.entries()){
        if(cnt>bestN){bestName=nm;bestN=cnt}
      }
      g.photos.sort(compareChrono);
      const primaryFilm=mostFrequent(g.photos,p=>p.info?.film);
      const primaryCamera=mostFrequent(g.photos,p=>p.info?.camera);
      const primaryLens=mostFrequent(g.photos,p=>p.info?.lens);
      const dates=g.photos.map(dateStrOf).filter(Boolean).sort();
      const latestDate=dates.length?dates[dates.length-1]:'';
      const filmSpec=window.PhotoFilm?window.PhotoFilm.filmSpec(primaryFilm):{unknown:!primaryFilm,shortName:primaryFilm||'未记录胶片',category:'胶片'};
      out.push({
        key:g.key,
        name:bestName,
        count:g.photos.length,
        photos:g.photos,
        primaryFilm,
        filmSpec,
        primaryCamera,
        primaryLens,
        dateRange:formatDateRange(g.photos),
        latestDate
      });
    }
    out.sort((a,b)=>(a.latestDate<b.latestDate?1:a.latestDate>b.latestDate?-1:0)||byZh.compare(a.name,b.name));
    return out;
  }

  function suggestRollName(photos){
    const list=(photos||[]).filter(Boolean);
    if(!list.length)return '新胶片卷';
    const day=list.map(dateDayOf).filter(Boolean).sort()[0]||'';
    const ym=day?day.slice(0,7):'';
    const film=mostFrequent(list,p=>p.info?.film);
    const filmShort=film&&window.PhotoFilm?window.PhotoFilm.findStockByIdOrName(film,/\b120\b/.test(film))?.shortName||film:film;
    const cam=mostFrequent(list,p=>p.info?.camera);
    const camShort=cam&&window.PhotoGear?window.PhotoGear.cameraSpec(cam).shortName:cam;
    const tag=filmShort||camShort||'新胶片卷';
    return ym?ym+' · '+tag:tag;
  }

  function buildSubtitle(photos,primaryFilm,primaryCamera,primaryLens){
    const parts=[];
    const f=clean(primaryFilm)||mostFrequent(photos,p=>p.info?.film);
    const c=clean(primaryCamera)||mostFrequent(photos,p=>p.info?.camera);
    const l=clean(primaryLens)||mostFrequent(photos,p=>p.info?.lens);
    const dr=formatDateRange(photos);
    if(f)parts.push(f);
    if(c)parts.push(window.PhotoGear?window.PhotoGear.cameraSpec(c).shortName:c);
    if(l&&l.toUpperCase()!==c.toUpperCase())parts.push(window.PhotoGear?window.PhotoGear.lensSpec(l,c).shortName:l);
    if(dr)parts.push(dr);
    return parts.join(' · ');
  }

  // ---- Contact Sheet Geometry & Canvas Renderer (matches macOS/Windows/Android natively) ----
  const MAX_HEIGHT=16000;
  const MAX_PIXELS=150000000;

  function photoDims(p,img){
    const w=Number(p?.info?.width)||Number(img?.naturalWidth)||0;
    const h=Number(p?.info?.height)||Number(img?.naturalHeight)||0;
    return {w,h};
  }

  function resolveContactStock(photos,opts={},imagesMap=null){
    const PF=window.PhotoFilm;
    if(!PF)return null;
    const fallback=PF.STOCKS.find(s=>s.id===opts.filmFallback)||PF.STOCKS.find(s=>s.id===PF.DEFAULT_FALLBACK)||PF.STOCKS[0];
    if(opts.filmStock&&opts.filmStock!=='auto'){
      return PF.STOCKS.find(s=>s.id===opts.filmStock)||fallback;
    }
    const list=photos||[];
    const chosenFilm=clean(opts.film)||mostFrequent(list,p=>p.info?.film);
    if(!chosenFilm)return fallback;
    let mfCount=0, camTotal=0;
    const aspects=[];
    for(const p of list){
      const cam=clean(p?.info?.camera);
      if(cam){camTotal++;if(PF.isMediumFormatCamera(cam))mfCount++}
      const img=imagesMap?.get(p?.id??p?.i);
      const {w,h}=photoDims(p,img);
      if(w>0&&h>0)aspects.push(Math.max(w,h)/Math.min(w,h));
    }
    aspects.sort((a,b)=>a-b);
    const medAspect=aspects.length?aspects[Math.floor(aspects.length/2)]:1.5;
    const prefer120=(camTotal>0&&mfCount*2>=camTotal)||medAspect<1.12;
    return PF.findStockByIdOrName(chosenFilm,prefer120)||PF.buildCustomStock(chosenFilm,prefer120);
  }

  function medianRatio120(photos,imagesMap=null){
    const ratios=[];
    for(const p of photos||[]){
      const img=imagesMap?.get(p?.id??p?.i);
      const {w,h}=photoDims(p,img);
      if(w>0&&h>0)ratios.push(Math.max(w,h)/Math.min(w,h));
    }
    if(!ratios.length)return 1.0;
    ratios.sort((a,b)=>a-b);
    const med=ratios[Math.floor(ratios.length/2)];
    if(med<1.12)return 1.0;
    if(med<1.42)return 1.25;
    return 1.50;
  }

  function measureContactSheet(photoCount,stock,ratio120=1.0,opts={}){
    const count=Math.max(1,photoCount|0);
    const fmt=stock?.format||'135';
    const rawCols=Number(opts.columns)||(fmt==='120'?3:6);
    const cols=fmt==='120'?Math.max(3,Math.min(4,rawCols)):Math.max(4,Math.min(6,rawCols));
    let gateUnitsW,gateUnitsH,gapUnits,endUnits,rebateUnits,stripUnitsH;
    if(fmt==='135'){
      gateUnitsW=36;gateUnitsH=24;gapUnits=2;endUnits=2;rebateUnits=5.50;stripUnitsH=35.0;
    }else if(fmt==='120'){
      gateUnitsW=56*ratio120;gateUnitsH=56;gapUnits=4;endUnits=4;rebateUnits=3.50;stripUnitsH=63.0;
    }else{
      gateUnitsW=36;gateUnitsH=24;gapUnits=2.4;endUnits=2.4;rebateUnits=3.20;stripUnitsH=30.4;
    }
    const fullStripUnitsW=cols*gateUnitsW+Math.max(0,cols-1)*gapUnits+2*endUnits;
    const numRows=Math.ceil(count/cols);
    const showHeader=opts.showHeader!==false;

    const build=canvasW=>{
      const cw=canvasW;
      const outerPadX=Math.max(24,Math.round(cw*0.044));
      const contentW=cw-2*outerPadX;
      const unit=contentW/fullStripUnitsW;
      const stripH=Math.max(20,Math.round(stripUnitsH*unit));
      const stripGap=Math.max(8,Math.round(stripH*0.22));
      const topPad=Math.max(24,Math.round(cw*0.038));
      const headerH=showHeader?Math.max(48,Math.round(cw*0.064)):0;
      const footerH=Math.max(32,Math.round(cw*0.038));
      const stripsTotalH=numRows*stripH+Math.max(0,numRows-1)*stripGap;
      const outH=Math.round(topPad+headerH+stripsTotalH+footerH);
      return {
        outW:canvasW,outH,outerPadX,contentW,topPad,headerH,footerH,cols,numRows,unit,
        gateUnitsW,gateUnitsH,gapUnits,endUnits,rebateUnits,stripH,stripGap,
        gateW:gateUnitsW*unit,gateH:gateUnitsH*unit
      };
    };

    const reqW=Number(opts.width)||3840;
    const initial=build(reqW);
    const pixels=initial.outW*initial.outH;
    if(initial.outH<=MAX_HEIGHT&&pixels<=MAX_PIXELS)return initial;
    const hScale=MAX_HEIGHT/initial.outH;
    const pScale=Math.sqrt(MAX_PIXELS/pixels);
    const scale=Math.min(hScale,pScale)*0.99;
    return build(Math.max(800,Math.floor(initial.outW*scale)));
  }

  function fontStack(family){
    if(family==='kodak'||family==='cine')return '"DIN Condensed","Bahnschrift SemiCondensed","Avenir Next Condensed","Arial Narrow",sans-serif';
    if(family==='fuji')return '"DIN Alternate","Bahnschrift","Helvetica Neue",Arial,sans-serif';
    return '"Helvetica Neue",Arial,sans-serif';
  }
  const sansStack='"PingFang SC","Segoe UI Variable Text","Segoe UI","Microsoft YaHei UI",sans-serif';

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

  function drawContactSheet(ctx,photos,imagesMap,stock,opts={},idOf=p=>p.id??p.i){
    const list=photos||[];
    if(!list.length||!stock)return null;
    const ratio120=stock.format==='120'?medianRatio120(list,imagesMap):1.0;
    const layout=measureContactSheet(list.length,stock,ratio120,opts);
    const cw=layout.outW;
    const isBlackPaper=opts.paper!=='white';

    ctx.fillStyle=isBlackPaper?'#111214':'#f7f7f5';
    ctx.fillRect(0,0,layout.outW,layout.outH);

    const titleCol=isBlackPaper?'#f0f2f5':'#151618';
    const subCol=isBlackPaper?'#9aa0aa':'#686d76';
    const ruleCol=isBlackPaper?'rgba(255,255,255,0.13)':'rgba(0,0,0,0.12)';
    const footCol=isBlackPaper?'#6c727d':'#888d96';

    if(opts.showHeader!==false){
      const titleText=clean(opts.title)||stock.name;
      const badgeText=list.length+' EXP · '+(stock.format==='darkroom'?'CONTACT':stock.format);
      const titleBase=layout.topPad+cw*0.018;
      ctx.save();
      ctx.textBaseline='alphabetic';
      ctx.fillStyle=titleCol;
      ctx.font='600 '+Math.max(18,cw*0.020).toFixed(1)+'px '+sansStack;
      ctx.textAlign='left';
      ctx.fillText(titleText,layout.outerPadX,titleBase);

      ctx.fillStyle=subCol;
      ctx.font='700 '+Math.max(14,cw*0.0155).toFixed(1)+'px '+fontStack('kodak');
      ctx.textAlign='right';
      ctx.fillText(badgeText,cw-layout.outerPadX,titleBase);

      const subText=clean(opts.subtitle);
      if(subText){
        ctx.font='400 '+Math.max(12,cw*0.0112).toFixed(1)+'px '+sansStack;
        ctx.textAlign='left';
        ctx.fillText(subText,layout.outerPadX,titleBase+cw*0.022);
      }
      const ruleY=layout.topPad+layout.headerH-Math.max(8,cw*0.014);
      ctx.fillStyle=ruleCol;
      ctx.fillRect(layout.outerPadX,ruleY,layout.contentW,Math.max(1,cw*0.0005));
      ctx.restore();
    }

    const unit=layout.unit;
    const gateRadius=Math.max(1,unit*(stock.format==='135'?0.26:stock.format==='120'?0.36:0.22));
    const isKodak=stock.family==='kodak'||stock.family==='cine';
    const gateAspect=layout.gateW/layout.gateH;
    const holeFill=isBlackPaper?'#191a1d':'#f7f7f5';
    const holeStroke=isBlackPaper?'rgba(255,255,255,0.08)':'rgba(0,0,0,0.15)';
    const showNumbers=opts.showNumbers!==false;
    const startNumber=Math.max(0,Math.min(99,Number(opts.startNumber??1)|0));
    const showNotch=!!opts.notch&&stock.format==='120';

    for(let row=0;row<layout.numRows;row++){
      const startIdx=row*layout.cols;
      const k=Math.min(layout.cols,list.length-startIdx);
      const stripY=layout.topPad+layout.headerH+row*(layout.stripH+layout.stripGap);
      const stripUnitsW=k*layout.gateUnitsW+Math.max(0,k-1)*layout.gapUnits+2*layout.endUnits;
      const stripW=k===layout.cols?layout.contentW:Math.round(stripUnitsW*unit);
      const stripX=layout.outerPadX;

      ctx.save();
      if(!isBlackPaper){
        ctx.shadowColor='rgba(0,0,0,0.16)';
        ctx.shadowBlur=Math.max(4,cw*0.0055);
        ctx.shadowOffsetY=Math.max(1.5,cw*0.0018);
      }
      ctx.fillStyle=stock.base;
      ctx.fillRect(stripX,stripY,stripW,layout.stripH);
      ctx.restore();

      if(isBlackPaper){
        ctx.save();
        ctx.strokeStyle='rgba(255,255,255,0.07)';
        ctx.lineWidth=Math.max(1,cw*0.0004);
        ctx.strokeRect(stripX,stripY,stripW,layout.stripH);
        ctx.restore();
      }

      if(stock.format==='135'){
        const pitch=4.75*unit, hw=1.98*unit, hh=2.79*unit, hr=0.51*unit;
        const holeCount=k*8;
        const firstX=stripX+(stripW-holeCount*pitch)/2+(pitch-hw)/2;
        const topY=stripY+2.01*unit;
        const botY=stripY+layout.stripH-2.01*unit-hh;
        ctx.lineWidth=Math.max(0.75,0.10*unit);
        for(let h=0;h<holeCount;h++){
          const hx=firstX+h*pitch;
          for(const hy of [topY,botY]){
            roundRectPath(ctx,hx,hy,hw,hh,hr);
            ctx.fillStyle=holeFill;
            ctx.fill();
            ctx.strokeStyle=holeStroke;
            ctx.stroke();
          }
        }
      }

      for(let j=0;j<k;j++){
        const idx=startIdx+j;
        const photo=list[idx];
        const frameNumber=startNumber+idx;
        const cellLeft=stripX+(layout.endUnits+j*(layout.gateUnitsW+layout.gapUnits))*unit;
        const gx=cellLeft, gy=stripY+layout.rebateUnits*unit, gw=layout.gateW, gh=layout.gateH;

        const img=imagesMap?.get(idOf(photo));
        ctx.save();
        roundRectPath(ctx,gx,gy,gw,gh,gateRadius);
        ctx.clip();
        if(img&&img.complete&&img.naturalWidth>0){
          const imgW=img.naturalWidth, imgH=img.naturalHeight;
          const rotateCCW=gateAspect>1.08&&imgH>imgW*1.08;
          ctx.translate(gx+gw/2,gy+gh/2);
          if(rotateCCW)ctx.rotate(-Math.PI/2);
          const effW=rotateCCW?imgH:imgW, effH=rotateCCW?imgW:imgH;
          const scale=Math.max(gw/effW,gh/effH);
          const dw=imgW*scale, dh=imgH*scale;
          ctx.imageSmoothingQuality='high';
          ctx.drawImage(img,-dw/2,-dh/2,dw,dh);
        }else{
          ctx.fillStyle='#1f2126';
          ctx.fillRect(gx,gy,gw,gh);
        }
        ctx.restore();

        ctx.save();
        roundRectPath(ctx,gx,gy,gw,gh,gateRadius);
        ctx.strokeStyle='rgba(0,0,0,0.50)';
        ctx.lineWidth=Math.max(1,unit*0.16);
        ctx.stroke();
        ctx.restore();

        if(stock.format==='135'){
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
          const topBase=stripY+1.50*unit;
          const botBase=stripY+layout.stripH-0.72*unit;
          const padX=1.0*unit;
          const numStr=String(Math.max(0,frameNumber));

          if(stock.family==='cine'){
            ctx.textAlign='left';
            ctx.fillText(stock.topBrand,cellLeft+padX,topBase);
            if(showNumbers){
              const feet=String(420+Math.floor(frameNumber/2)).padStart(4,'0');
              const fr=String((frameNumber*8)%16).padStart(2,'0');
              ctx.textAlign='right';
              ctx.fillText((stock.keykode||'KJ 5219')+' '+feet+'+'+fr,cellLeft+gw-padX,topBase);
            }
          }else{
            ctx.textAlign='center';
            ctx.fillText(stock.topBrand,cellLeft+gw*0.50,topBase);
            if(showNumbers){
              const x1=cellLeft+gw*0.16, x2=cellLeft+gw*0.84;
              ctx.fillText(numStr,x1,topBase);
              ctx.fillText(numStr+'A',x2,topBase);
              const triS=0.68*unit, triY=stripY+1.14*unit;
              if(stock.tri==='kodak'||stock.tri==='ilford')drawTri(ctx,x1-1.95*unit,triY,triS,stock.ink);
              if(stock.tri==='kodak'||stock.tri==='fuji')drawTri(ctx,x2-2.25*unit,triY,triS,stock.ink);
            }
          }

          ctx.font=fw+' '+(fs*0.94).toFixed(2)+'px '+fontStack(stock.family);
          ctx.textAlign='left';
          ctx.fillText(stock.botBrand,cellLeft+padX,botBase);
          const dxStart=stock.botCode?cellLeft+gw*0.50:cellLeft+gw*0.66;
          drawDxBarcode(ctx,stock.dxType,dxStart,stripY+layout.stripH-1.58*unit,unit,stock.ink);
          if(stock.botCode){
            ctx.textAlign='right';
            ctx.fillText(stock.botCode,cellLeft+gw-padX,botBase);
          }
          ctx.restore();
        }else if(stock.format==='120'){
          ctx.save();
          if(stock.glow){
            ctx.shadowColor=stock.ink;
            ctx.shadowBlur=Math.max(1,0.34*unit);
          }
          const fs=(isKodak?2.15:(stock.family==='fuji'?1.65:1.62))*unit;
          const fw=isKodak||stock.family==='ilford'?'700':'600';
          ctx.font=fw+' '+fs.toFixed(2)+'px '+fontStack(stock.family);
          ctx.fillStyle=stock.ink;
          ctx.textBaseline='alphabetic';
          const padX=1.6*unit;
          const topBase=stripY+2.55*unit;
          const botBase=stripY+layout.stripH-1.05*unit;
          const cellRight=cellLeft+gw;

          ctx.textAlign='left';
          ctx.fillText(stock.topBrand,cellLeft+padX,topBase);

          const cy=stripY+1.88*unit;
          if(stock.topMark==='kodakTri'){
            for(const dx of [11.2,8.4,5.6])drawTri(ctx,cellRight-dx*unit,cy,1.35*unit,stock.ink);
          }else if(stock.topMark==='kodakTri2'){
            for(const dx of [8.4,5.6])drawTri(ctx,cellRight-dx*unit,cy,1.35*unit,stock.ink);
          }else if(stock.topMark==='kodakDot'){
            for(const dx of [7.2,4.7]){ctx.beginPath();ctx.arc(cellRight-dx*unit,cy,0.62*unit,0,Math.PI*2);ctx.fill()}
          }else if(stock.topMark==='ilfordDots'){
            for(const dx of [11.4,7.6,3.8]){ctx.beginPath();ctx.arc(cellRight-dx*unit,cy,0.34*unit,0,Math.PI*2);ctx.fill()}
          }else if(stock.topMark==='fujiArrow'){
            drawTri(ctx,cellRight-(showNumbers?9.4:4.4)*unit,cy,1.35*unit,stock.ink);
            if(showNumbers){
              ctx.textAlign='right';
              ctx.fillText(String(Math.max(0,frameNumber)).padStart(2,'0'),cellRight-padX,topBase);
            }
          }

          if(stock.showNum120&&showNumbers){
            const numLabel=stock.family==='fuji'?String(Math.max(0,frameNumber)).padStart(2,'0'):String(Math.max(0,frameNumber));
            ctx.textAlign='left';
            ctx.font='700 '+((isKodak?2.55:2.05)*unit).toFixed(2)+'px '+fontStack(stock.family);
            ctx.fillText(numLabel,cellLeft+padX,botBase+0.12*unit);
            ctx.font=fw+' '+(fs*0.96).toFixed(2)+'px '+fontStack(stock.family);
            ctx.textAlign='right';
            ctx.fillText(stock.botBrand,cellRight-padX,botBase);
          }else{
            ctx.textAlign='center';
            ctx.font=fw+' '+(fs*0.96).toFixed(2)+'px '+fontStack(stock.family);
            ctx.fillText(stock.botBrand,cellLeft+gw/2,botBase);
          }
          ctx.restore();

          if(showNotch){
            ctx.save();
            ctx.fillStyle=stock.base;
            const nx=gx-0.05*unit;
            for(const frac of [0.22,0.26]){
              const ny=gy+gh*frac;
              ctx.beginPath();
              ctx.moveTo(nx,ny-0.65*unit);
              ctx.lineTo(nx+0.82*unit,ny);
              ctx.lineTo(nx,ny+0.65*unit);
              ctx.closePath();
              ctx.fill();
            }
            ctx.restore();
          }
        }else if(showNumbers){
          ctx.save();
          ctx.fillStyle='#9499a3';
          ctx.font='600 '+(1.35*unit).toFixed(2)+'px '+fontStack('ilford');
          ctx.textBaseline='alphabetic';
          ctx.textAlign='center';
          ctx.fillText(String(Math.max(0,frameNumber)).padStart(2,'0'),cellLeft+gw/2,stripY+layout.stripH-0.95*unit);
          ctx.restore();
        }
      }
    }

    ctx.save();
    ctx.fillStyle=footCol;
    ctx.font='400 '+Math.max(10,cw*0.0088).toFixed(1)+'px '+sansStack;
    ctx.textBaseline='alphabetic';
    const footBase=layout.outH-layout.footerH*0.36;
    ctx.textAlign='left';
    ctx.fillText('PHOTO DESK · CONTACT SHEET',layout.outerPadX,footBase);
    ctx.textAlign='right';
    ctx.fillText(stock.name,cw-layout.outerPadX,footBase);
    ctx.restore();
    return layout;
  }

  // ---- Roll Assign / Edit Dialog ----
  function mountRollDialog(host,handlers){
    if(!host)return {open(){},close(){},refresh(){},isOpen:()=>false};
    const titleEl=host.querySelector('#rollDialogTitleText');
    const scopeEl=host.querySelector('#rollDialogScope');
    const nameInput=host.querySelector('#rollNameInput');
    const quickList=host.querySelector('#rollQuickList');
    const filmSel=host.querySelector('#rollFilmSelect');
    const filmCustom=host.querySelector('#rollFilmCustom');
    const camSel=host.querySelector('#rollCameraSelect');
    const camCustom=host.querySelector('#rollCameraCustom');
    const lensSel=host.querySelector('#rollLensSelect');
    const lensCustom=host.querySelector('#rollLensCustom');
    const syncWrap=host.querySelector('#rollSyncWrap');
    const syncBox=host.querySelector('#rollSyncFile');
    const syncNote=host.querySelector('#rollSyncNote');
    const hintEl=host.querySelector('#rollHint');
    const removeBtn=host.querySelector('#rollRemoveBtn');
    const cancelBtn=host.querySelector('#rollCancelBtn');
    const closeBtn=host.querySelector('#rollCloseBtn');
    const saveBtn=host.querySelector('#rollSaveBtn');
    const idOf=handlers.idOf||(p=>p.id);
    const PG=window.PhotoGear;
    const PF=window.PhotoFilm;

    let ids=[], mode='assign', editingRollKey=null, syncFile=PG?PG.readSyncPref():true;

    const targets=()=>handlers.resolve(ids).filter(p=>p&&!p.trashed);

    function setError(msg,el=null){
      hintEl.textContent=msg||'';
      hintEl.classList.toggle('error',!!msg);
      for(const inp of [nameInput,filmCustom,camCustom,lensCustom]){
        if(inp)inp.removeAttribute('aria-invalid');
      }
      if(msg&&el)el.setAttribute('aria-invalid','true');
    }

    function fieldSummary(ts,getter){
      const vals=new Set();
      let first='';
      for(const p of ts){
        const v=clean(getter(p));
        vals.add(v.toUpperCase());
        if(v&&!first)first=v;
      }
      if(vals.size>1)return {mixed:true,value:'',label:'多值混合'};
      if(!first)return {mixed:false,value:'',label:'未记录'};
      return {mixed:false,value:first,label:first};
    }

    function fillSelect(sel,keepLabel,clearLabel,customLabel,groups){
      let html='<option value="'+KEEP+'">'+esc(keepLabel)+'</option>';
      for(const [gLabel,items] of groups){
        if(!items.length)continue;
        html+='<optgroup label="'+esc(gLabel)+'">'+
          items.map(it=>'<option value="'+esc(it.value)+'"'+(it.fixedLens?' data-fixed-lens="'+esc(it.fixedLens)+'"':'')+'>'+esc(it.label)+'</option>').join('')+
          '</optgroup>';
      }
      html+='<option value="'+CUSTOM+'">'+esc(customLabel)+'</option>';
      html+='<option value="'+CLEAR+'">'+esc(clearLabel)+'</option>';
      sel.innerHTML=html;
    }

    function populatePickers(ts){
      const lib=handlers.library()||[];
      const sum=PG?PG.summarize(lib,null,null,null):{cameras:[],lenses:[],films:[]};

      // Film select
      const fState=fieldSummary(ts,p=>p.info?.film);
      const libFilms=sum.films.filter(x=>!x.unknown);
      const libFilmKeys=new Set(libFilms.map(x=>x.key));
      const stocks=(PF?.STOCKS||[]).filter(s=>s.format!=='darkroom');
      const s135=stocks.filter(s=>s.format==='135'&&!libFilmKeys.has(s.name.toUpperCase())).map(s=>({value:s.name,label:s.name}));
      const s120=stocks.filter(s=>s.format==='120'&&!libFilmKeys.has(s.name.toUpperCase())).map(s=>({value:s.name,label:s.name}));
      fillSelect(filmSel,'保持原样（当前：'+fState.label+'）','清空胶片记录','自定义胶片型号…',[
        ['图库已有胶片',libFilms.map(x=>({value:x.fullName,label:x.shortName}))],
        ['135 / 35mm 胶片',s135],
        ['120 中画幅胶片',s120]
      ]);
      filmSel.value=KEEP;
      filmCustom.value='';
      filmCustom.hidden=true;

      // Camera select
      const cState=fieldSummary(ts,p=>p.info?.camera);
      const libCams=sum.cameras.filter(x=>!x.unknown);
      const libCamKeys=new Set(libCams.map(x=>x.key));
      const camPresets=(PG?.CAMERA_PRESETS||[]).filter(p=>!libCamKeys.has(PG.cameraSpec(p.name).key))
        .map(p=>({value:p.name,label:p.name+(p.fixedLens?' · '+p.fixedLens:''),fixedLens:p.fixedLens||''}));
      fillSelect(camSel,'保持原样（当前：'+cState.label+'）','清空机身信息','自定义机身型号…',[
        ['图库已有机身',libCams.map(x=>{
          const preset=(PG?.CAMERA_PRESETS||[]).find(pr=>PG.cameraSpec(pr.name).key===x.key);
          return {value:x.fullName,label:x.fullName,fixedLens:preset?.fixedLens||''};
        })],
        ['常用机身',camPresets]
      ]);
      camSel.value=KEEP;
      camCustom.value='';
      camCustom.hidden=true;

      // Lens select
      const lState=fieldSummary(ts,p=>p.info?.lens);
      const libLens=sum.lenses.filter(x=>!x.unknown);
      const libLensKeys=new Set(libLens.map(x=>x.key));
      const lensPresets=(PG?.LENS_PRESETS||[]).filter(p=>!libLensKeys.has(PG.lensSpec(p.name).key))
        .map(p=>({value:p.name,label:p.name}));
      fillSelect(lensSel,'保持原样（当前：'+lState.label+'）','清空镜头信息','自定义镜头型号…',[
        ['图库已有镜头',libLens.map(x=>({value:x.fullName,label:x.shortName}))],
        ['常用镜头',lensPresets]
      ]);
      lensSel.value=KEEP;
      lensCustom.value='';
      lensCustom.hidden=true;
    }

    function updateSyncUi(ts){
      if(!syncBox||!syncNote||!syncWrap)return;
      const allReadOnly=ts.length>0&&ts.every(p=>p.mediaOnly);
      const someReadOnly=ts.some(p=>p.mediaOnly);
      syncBox.checked=syncFile;
      syncBox.disabled=allReadOnly;
      syncWrap.classList.toggle('readonly',allReadOnly);
      if(handlers.isDemo){
        syncNote.textContent=syncFile
          ?'演示模式仅模拟写入效果；桌面版与安卓版会写入 photodesk:Roll 与标准 XMP'
          :'仅保存在当前演示图库中，不修改磁盘文件';
      }else if(allReadOnly){
        syncNote.textContent='系统相册照片受安卓权限限制，仅保存到 Photo Desk 图库';
      }else if(!syncFile){
        syncNote.textContent='仅保存在当前设备的 Photo Desk 图库中，不修改磁盘文件';
      }else if(someReadOnly){
        syncNote.textContent='授权目录/NAS 照片写入文件，系统相册照片仅保存到图库';
      }else{
        syncNote.textContent='同步写入 JPEG 内嵌 EXIF/XMP 或 RAW 伴随 .xmp，跨设备与 Lightroom 均能感知';
      }
    }

    function renderQuickChips(ts){
      const rolls=summarizeRolls(handlers.library()||[]);
      const suggestion=suggestRollName(ts);
      const chips=[];
      for(const r of rolls.slice(0,12)){
        const meta=[r.primaryFilm?(PF?.findStockByIdOrName(r.primaryFilm)?.shortName||r.primaryFilm):'',r.count+' 张'].filter(Boolean).join(' · ');
        chips.push('<button type="button" class="rollChip" data-roll-name="'+esc(r.name)+'" data-roll-film="'+esc(r.primaryFilm)+'" data-roll-camera="'+esc(r.primaryCamera)+'" data-roll-lens="'+esc(r.primaryLens)+'"><b>'+esc(r.name)+'</b><small>'+esc(meta)+'</small></button>');
      }
      if(!rolls.some(r=>r.key===suggestion.toUpperCase())){
        chips.push('<button type="button" class="rollChip suggest" data-roll-name="'+esc(suggestion)+'"><b>建议：'+esc(suggestion)+'</b></button>');
      }
      quickList.innerHTML=chips.join('');
      quickList.hidden=!chips.length;
    }

    function selectValueOrCustom(sel,customInput,val){
      const v=clean(val);
      if(!v)return;
      const opt=Array.from(sel.options).find(o=>o.value.toUpperCase()===v.toUpperCase());
      if(opt){sel.value=opt.value;customInput.hidden=true;customInput.value=''}
      else{sel.value=CUSTOM;customInput.hidden=false;customInput.value=v}
    }

    function readSelectPatch(sel,customInput,label){
      const v=sel.value;
      if(v===KEEP)return {changed:false};
      if(v===CLEAR)return {changed:true,value:''};
      if(v===CUSTOM){
        const text=normalizeInput(customInput.value);
        if(!text)return {error:'请输入自定义'+label+'名称，或切换为「保持原样」',el:customInput};
        if(text.length>MAX_LENGTH)return {error:label+'名称不能超过 '+MAX_LENGTH+' 个字',el:customInput};
        return {changed:true,value:text};
      }
      return {changed:true,value:v};
    }

    function render(resetInputs=false){
      const ts=targets(), n=ts.length;
      if(!n){close();return}
      const existingRolls=new Set(ts.map(rollName).filter(Boolean));
      titleEl.textContent=(mode==='edit'?'编辑胶片卷':'归入胶片卷')+(n>1?' · '+n+' 张':'');
      if(existingRolls.size===0){
        scopeEl.textContent=n>1?'已选 '+n+' 张照片，当前均未归入胶片卷':'当前照片尚未归入胶片卷';
      }else if(existingRolls.size===1){
        const only=existingRolls.values().next().value;
        const partial=ts.some(p=>!rollName(p));
        scopeEl.textContent=partial?'部分照片已属于「'+only+'」':'当前属于胶片卷「'+only+'」';
      }else{
        scopeEl.textContent='所选 '+n+' 张照片目前分散在 '+existingRolls.size+' 个胶片卷中，保存后将合并至同一卷';
      }
      removeBtn.hidden=existingRolls.size===0;
      removeBtn.textContent=mode==='edit'?'解散此卷':'移出胶片卷';
      if(resetInputs){
        if(existingRolls.size===1&&ts.every(p=>rollName(p))){
          nameInput.value=existingRolls.values().next().value;
        }else{
          nameInput.value='';
        }
        populatePickers(ts);
      }
      renderQuickChips(ts);
      updateSyncUi(ts);
    }

    filmSel.onchange=()=>{filmCustom.hidden=filmSel.value!==CUSTOM;if(!filmCustom.hidden)filmCustom.focus();setError('')};
    camSel.onchange=()=>{
      camCustom.hidden=camSel.value!==CUSTOM;
      if(!camCustom.hidden){camCustom.focus();setError('');return}
      // Auto-pair fixed lens when lens hasn't been explicitly chosen and targets have no lens
      const opt=camSel.selectedOptions[0];
      const fixed=opt?.dataset?.fixedLens||'';
      if(fixed&&lensSel.value===KEEP){
        const ts=targets();
        if(ts.every(p=>!clean(p.info?.lens))){
          selectValueOrCustom(lensSel,lensCustom,fixed);
        }
      }
      setError('');
    };
    lensSel.onchange=()=>{lensCustom.hidden=lensSel.value!==CUSTOM;if(!lensCustom.hidden)lensCustom.focus();setError('')};
    if(syncBox)syncBox.onchange=()=>{
      syncFile=!!syncBox.checked;
      PG?.saveSyncPref?.(syncFile);
      updateSyncUi(targets());
    };

    quickList.onclick=e=>{
      const chip=e.target.closest('.rollChip');
      if(!chip)return;
      nameInput.value=chip.dataset.rollName||'';
      // When clicking an existing roll chip, inherit its film/camera/lens into untouched pickers if targets lack them
      const ts=targets();
      if(chip.dataset.rollFilm&&filmSel.value===KEEP&&ts.every(p=>!clean(p.info?.film))){
        selectValueOrCustom(filmSel,filmCustom,chip.dataset.rollFilm);
      }
      if(chip.dataset.rollCamera&&camSel.value===KEEP&&ts.every(p=>!clean(p.info?.camera))){
        selectValueOrCustom(camSel,camCustom,chip.dataset.rollCamera);
      }
      if(chip.dataset.rollLens&&lensSel.value===KEEP&&ts.every(p=>!clean(p.info?.lens))){
        selectValueOrCustom(lensSel,lensCustom,chip.dataset.rollLens);
      }
      setError('');
      nameInput.focus();
    };

    function submit(){
      const ts=targets();
      if(!ts.length)return;
      const name=normalizeInput(nameInput.value);
      if(!name){setError('请输入胶片卷名称，例如「2026.10 · Portra 400」',nameInput);nameInput.focus();return}
      if(name.length>MAX_LENGTH){setError('胶片卷名称不能超过 '+MAX_LENGTH+' 个字',nameInput);nameInput.focus();return}
      const fPatch=readSelectPatch(filmSel,filmCustom,'胶片');
      if(fPatch.error){setError(fPatch.error,fPatch.el);fPatch.el?.focus();return}
      const cPatch=readSelectPatch(camSel,camCustom,'机身');
      if(cPatch.error){setError(cPatch.error,cPatch.el);cPatch.el?.focus();return}
      const lPatch=readSelectPatch(lensSel,lensCustom,'镜头');
      if(lPatch.error){setError(lPatch.error,lPatch.el);lPatch.el?.focus();return}

      const changes=ts.map(p=>{
        const entry={id:idOf(p),roll:name};
        if(fPatch.changed)entry.film=fPatch.value;
        if(cPatch.changed)entry.camera=cPatch.value;
        if(lPatch.changed)entry.lens=lPatch.value;
        return entry;
      });
      const extras=[];
      if(fPatch.changed)extras.push(fPatch.value?'胶片':'清空胶片');
      if(cPatch.changed)extras.push(cPatch.value?'机身':'清空机身');
      if(lPatch.changed)extras.push(lPatch.value?'镜头':'清空镜头');
      const text=mode==='edit'
        ?'已更新胶片卷「'+name+'」'+(extras.length?'（含'+extras.join('、')+'）':'')
        :'已将 '+ts.length+' 张照片归入「'+name+'」'+(extras.length?'并同步'+extras.join('、'):'');
      const allReadOnly=ts.every(p=>p.mediaOnly);
      const writeFile=!!(syncFile&&!allReadOnly);
      if(handlers.apply(changes,text,{writeFile,renamedFrom:editingRollKey,renamedTo:name.toUpperCase()})){
        close();
      }
    }

    removeBtn.onclick=()=>{
      const ts=targets();
      if(!ts.length)return;
      const allReadOnly=ts.every(p=>p.mediaOnly);
      const writeFile=!!(syncFile&&!allReadOnly);
      const changes=ts.map(p=>({id:idOf(p),roll:''}));
      const text=mode==='edit'
        ?'已解散胶片卷，'+ts.length+' 张照片已移出'
        :'已将 '+ts.length+' 张照片移出胶片卷';
      if(handlers.apply(changes,text,{writeFile,dissolvedKey:editingRollKey})){
        close();
      }
    };

    saveBtn.onclick=submit;
    nameInput.addEventListener('keydown',e=>{
      if(e.isComposing||e.keyCode===229)return;
      if(e.key==='Enter'){e.preventDefault();submit()}
    });
    for(const inp of [filmCustom,camCustom,lensCustom]){
      inp?.addEventListener('keydown',e=>{
        if(e.isComposing||e.keyCode===229)return;
        if(e.key==='Enter'){e.preventDefault();submit()}
      });
    }

    function open(nextIds,opts={}){
      ids=Array.from(nextIds||[]);
      mode=opts.mode==='edit'?'edit':'assign';
      editingRollKey=opts.rollKey||null;
      syncFile=PG?PG.readSyncPref():true;
      setError('');
      render(true);
      if(!targets().length)return;
      window.getSelection?.()?.removeAllRanges();
      if(!host.open)host.showModal();
      window.getSelection?.()?.removeAllRanges();
      nameInput.focus({preventScroll:true});
      nameInput.select();
    }
    function close(){if(host.open)host.close()}
    closeBtn.onclick=cancelBtn.onclick=close;
    host.addEventListener('cancel',e=>{e.preventDefault();close()});
    let pressedOutside=false;
    const outside=e=>{
      if(e.target!==host)return false;
      const r=host.getBoundingClientRect();
      return e.clientX<r.left||e.clientX>=r.right||e.clientY<r.top||e.clientY>=r.bottom;
    };
    host.addEventListener('pointerdown',e=>{pressedOutside=outside(e)});
    host.addEventListener('pointercancel',()=>{pressedOutside=false});
    host.addEventListener('click',e=>{
      if(e.target===host&&pressedOutside&&outside(e))close();
      pressedOutside=false;
    });
    host.addEventListener('close',()=>{
      ids=[];editingRollKey=null;setError('');
      handlers.onClose?.();
    });
    return {open,close,refresh:()=>render(false),isOpen:()=>host.open};
  }

  // ---- Full-Roll Contact Sheet Studio ----
  function mountContactSheet(host,handlers){
    if(!host)return {open(){},leave(){},isOpen:()=>false};
    const $=id=>document.getElementById(id);
    const canvas=$('sheetCanvas'), ctx=canvas.getContext('2d');
    const tray=$('sheetTray'), trayCount=$('sheetTrayCount');
    const titleInput=$('sheetTitleInput'), subtitleEl=$('sheetSubtitlePreview');
    const stockSel=$('sheetFilmStock'), fallbackSel=$('sheetFilmFallback');
    const fallbackWrap=$('sheetFilmFallbackWrap'), matchHint=$('sheetFilmMatchHint');
    const formatBadge=$('sheetFilmFormat'), dimOut=$('sheetDimensions'), sizeHint=$('sheetSizeHint');
    const paperSeg=$('sheetPaper'), colsSeg=$('sheetCols'), widthSeg=$('sheetWidth'), fmtSeg=$('sheetFormat');
    const headerChk=$('sheetShowHeader'), numChk=$('sheetShowNumbers'), startWrap=$('sheetStartWrap'), startInput=$('sheetStart');
    const notchWrap=$('sheetNotchWrap'), notchChk=$('sheetNotch');
    const jpegWrap=$('sheetJpeg'), pngNote=$('sheetPng'), qualRange=$('sheetQuality'), qualText=$('sheetQualityText');
    const destBtn=$('sheetDestination'), destMode=$('sheetFolderMode'), destName=$('sheetFolderName');
    const exportBtn=$('sheetExport'), noteEl=$('sheetNote'), emptyEl=$('sheetEmpty');
    const idOf=handlers.idOf||(p=>p.id);
    const PF=window.PhotoFilm;

    const defaults={
      paper:'black',filmStock:'auto',filmFallback:'kodak-portra-400',
      columns135:6,columns120:3,showHeader:true,showNumbers:true,startNumber:1,
      notch:false,width:3840,format:'jpg',quality:95
    };

    function populateStocks(){
      const stocks=PF?.STOCKS||[];
      const sections=[
        ['135 / 35mm 胶片',stocks.filter(s=>s.format==='135')],
        ['120 中画幅胶片',stocks.filter(s=>s.format==='120')],
        ['暗房片门',stocks.filter(s=>s.format==='darkroom')]
      ];
      const opts=sections.map(([label,arr])=>arr.length?
        '<optgroup label="'+label+'">'+arr.map(s=>'<option value="'+s.id+'">'+s.name+'</option>').join('')+'</optgroup>':''
      ).join('');
      if(stockSel)stockSel.innerHTML='<option value="auto">自动匹配此卷胶片</option>'+opts;
      if(fallbackSel)fallbackSel.innerHTML=opts;
    }
    populateStocks();

    function validStock(id,allowAuto){
      if(allowAuto&&id==='auto')return true;
      return !!(PF?.STOCKS||[]).some(s=>s.id===id);
    }

    function readSettings(){
      const r={...defaults};
      if(!handlers.isNative)return r;
      try{
        const s=JSON.parse(localStorage.getItem(SETTINGS_KEY));
        if(!s)return r;
        if(s.paper==='black'||s.paper==='white')r.paper=s.paper;
        if(typeof s.filmStock==='string'&&validStock(s.filmStock,true))r.filmStock=s.filmStock;
        if(typeof s.filmFallback==='string'&&validStock(s.filmFallback,false))r.filmFallback=s.filmFallback;
        if([4,5,6].includes(s.columns135))r.columns135=s.columns135;
        if([3,4].includes(s.columns120))r.columns120=s.columns120;
        if(typeof s.showHeader==='boolean')r.showHeader=s.showHeader;
        if(typeof s.showNumbers==='boolean')r.showNumbers=s.showNumbers;
        if(Number.isInteger(s.startNumber)&&s.startNumber>=0&&s.startNumber<=99)r.startNumber=s.startNumber;
        if(typeof s.notch==='boolean')r.notch=s.notch;
        if([2400,3840,5400].includes(s.width))r.width=s.width;
        if(s.format==='jpg'||s.format==='png')r.format=s.format;
        if(Number.isInteger(s.quality)&&s.quality>=60&&s.quality<=100)r.quality=s.quality;
      }catch{}
      return r;
    }

    let settings=readSettings();
    let originalEntries=[], entries=[], meta={}, thumbCache=new Map(), rafId=0, dragIdx=-1;

    function saveSettings(){
      if(!handlers.isNative)return;
      try{localStorage.setItem(SETTINGS_KEY,JSON.stringify(settings))}catch{}
    }

    const includedPhotos=()=>entries.filter(e=>e.included).map(e=>e.photo);

    function currentStock(list){
      return resolveContactStock(list,{
        filmStock:settings.filmStock,
        filmFallback:settings.filmFallback,
        film:meta.film||''
      },thumbCache);
    }

    function activeCols(stock){
      return stock?.format==='120'?settings.columns120:settings.columns135;
    }

    function buildExportOptions(list,stock){
      const title=normalizeInput(titleInput.value)||meta.rollName||stock.name;
      const subtitle=buildSubtitle(list,meta.film,meta.camera,meta.lens);
      const out={
        title,
        subtitle,
        filmStock:settings.filmStock,
        filmFallback:settings.filmFallback,
        paper:settings.paper,
        columns:activeCols(stock),
        width:settings.width,
        showHeader:settings.showHeader,
        showNumbers:settings.showNumbers,
        startNumber:settings.startNumber,
        notch:!!settings.notch&&stock.format==='120',
        format:settings.format,
        camera:clean(meta.camera)||mostFrequent(list,p=>p.info?.camera)||undefined,
        lens:clean(meta.lens)||mostFrequent(list,p=>p.info?.lens)||undefined,
        film:clean(meta.film)||mostFrequent(list,p=>p.info?.film)||stock.name,
        roll:clean(meta.rollName)||title
      };
      if(settings.format==='jpg')out.quality=settings.quality;
      return out;
    }

    function ensureThumb(p){
      const id=idOf(p);
      if(thumbCache.has(id))return thumbCache.get(id);
      const im=new Image();
      im.onload=()=>scheduleDraw();
      im.onerror=()=>{};
      im.src=handlers.source(p,false);
      thumbCache.set(id,im);
      return im;
    }

    function scheduleDraw(){
      if(rafId||host.hidden)return;
      rafId=requestAnimationFrame(()=>{rafId=0;drawPreview()});
    }

    function syncColButtons(stock){
      const is120=stock?.format==='120';
      const choices=is120?[3,4]:[4,5,6];
      const val=activeCols(stock);
      colsSeg.innerHTML=choices.map(n=>'<button type="button" data-value="'+n+'" aria-pressed="'+String(n===val)+'">'+n+' 格</button>').join('');
    }

    function syncControls(){
      const list=includedPhotos();
      const stock=currentStock(list.length?list:entries.map(e=>e.photo));
      const is120=stock?.format==='120';
      const isDarkroom=stock?.format==='darkroom';
      if(formatBadge)formatBadge.textContent=stock?.kind||'';
      if(stockSel)stockSel.value=settings.filmStock;
      if(fallbackSel)fallbackSel.value=settings.filmFallback;
      if(fallbackWrap)fallbackWrap.hidden=settings.filmStock!=='auto';
      if(matchHint){
        const recorded=clean(meta.film)||mostFrequent(list.length?list:entries.map(e=>e.photo),p=>p.info?.film);
        if(settings.filmStock==='auto'){
          matchHint.classList.toggle('matched',!!recorded);
          matchHint.textContent=recorded
            ?'已自动匹配此卷胶片：'+recorded+(stock?.custom?'（自定义边码）':'')
            :'此卷未记录胶片型号，使用默认：'+(stock?.name||'');
        }else{
          matchHint.classList.remove('matched');
          matchHint.textContent='手动指定边码样式：'+(stock?.name||'');
        }
      }
      for(const btn of paperSeg.children)pressed(btn,btn.dataset.value===settings.paper);
      syncColButtons(stock);
      for(const btn of widthSeg.children)pressed(btn,Number(btn.dataset.value)===settings.width);
      for(const btn of fmtSeg.children)pressed(btn,btn.dataset.value===settings.format);
      headerChk.checked=settings.showHeader;
      numChk.checked=settings.showNumbers;
      startInput.value=settings.startNumber;
      const hasNum=settings.showNumbers&&!(is120&&!stock?.showNum120);
      startWrap.hidden=!hasNum;
      notchWrap.hidden=!is120;
      notchChk.checked=!!settings.notch;
      jpegWrap.hidden=settings.format!=='jpg';
      pngNote.hidden=settings.format!=='png';
      qualRange.value=settings.quality;
      qualRange.style.setProperty('--fill',(settings.quality-60)/40*100+'%');
      qualText.textContent=settings.quality;
      if(subtitleEl){
        const sub=buildSubtitle(list.length?list:entries.map(e=>e.photo),meta.film,meta.camera,meta.lens);
        subtitleEl.textContent=sub||'将根据包含的照片自动生成副标题';
      }
      exportBtn.disabled=!list.length;
      exportBtn.querySelector('span').textContent=list.length?'导出全览图（'+list.length+' 张）':'请至少勾选 1 张照片';
      drawPreview();
    }

    function drawPreview(){
      const list=includedPhotos();
      const stage=$('sheetStage');
      if(stage)stage.classList.toggle('paperWhite',settings.paper==='white');
      canvas.hidden=!list.length;
      emptyEl.hidden=!!list.length;
      if(!list.length){
        dimOut.textContent='—';
        sizeHint.hidden=true;
        return;
      }
      const stock=currentStock(list);
      const exportOpts=buildExportOptions(list,stock);
      const ratio120=stock.format==='120'?medianRatio120(list,thumbCache):1.0;
      const fullLayout=measureContactSheet(list.length,stock,ratio120,exportOpts);
      dimOut.textContent=fullLayout.outW+' × '+fullLayout.outH+' px';
      sizeHint.hidden=fullLayout.outW===exportOpts.width;
      if(!sizeHint.hidden){
        sizeHint.textContent='画布已自动适配尺寸上限（'+fullLayout.outW+' × '+fullLayout.outH+' px），保证导出流畅清晰。';
      }

      const maxPreviewW=Math.min(1360,fullLayout.outW);
      const scale=maxPreviewW/fullLayout.outW;
      const cw=Math.max(1,Math.round(fullLayout.outW*scale));
      const ch=Math.max(1,Math.round(fullLayout.outH*scale));
      if(canvas.width!==cw||canvas.height!==ch){canvas.width=cw;canvas.height=ch}
      ctx.setTransform(cw/fullLayout.outW,0,0,ch/fullLayout.outH,0,0);
      ctx.clearRect(0,0,fullLayout.outW,fullLayout.outH);
      drawContactSheet(ctx,list,thumbCache,stock,exportOpts,idOf);
    }

    function renderTray(){
      let seq=settings.startNumber;
      const total=entries.length;
      const inc=entries.filter(e=>e.included).length;
      trayCount.textContent='已选 '+inc+' / '+total+' 张';
      const nodes=[];
      entries.forEach((entry,idx)=>{
        const p=entry.photo;
        ensureThumb(p);
        const card=document.createElement('div');
        card.className='sheetThumb'+(entry.included?'':' excluded');
        card.draggable=true;
        card.dataset.idx=String(idx);
        const frameNum=entry.included?('#'+(seq++)):'已排除';
        const starsHtml=p.stars?'<span class="stStar">★'+p.stars+'</span>':'';
        card.innerHTML=
          '<button type="button" class="stToggle" title="'+(entry.included?'点击排除废片':'点击重新加入全览图')+'" aria-pressed="'+String(entry.included)+'">'+
            '<img src="'+esc(handlers.source(p,false))+'" alt="" draggable="false">'+
            '<span class="stNum">'+esc(frameNum)+'</span>'+
            starsHtml+
          '</button>'+
          '<div class="stControls">'+
            '<button type="button" class="stMove" data-dir="-1" aria-label="前移" title="前移"'+(idx===0?' disabled':'')+'>‹</button>'+
            '<span class="stFile" title="'+esc(p.file)+'">'+esc(p.file)+'</span>'+
            '<button type="button" class="stMove" data-dir="1" aria-label="后移" title="后移"'+(idx===total-1?' disabled':'')+'>›</button>'+
          '</div>';
        nodes.push(card);
      });
      tray.replaceChildren(...nodes);
    }

    function moveEntry(from,to){
      if(from===to||from<0||to<0||from>=entries.length||to>=entries.length)return;
      const [item]=entries.splice(from,1);
      entries.splice(to,0,item);
      renderTray();
      syncControls();
    }

    tray.addEventListener('click',e=>{
      const mv=e.target.closest('.stMove');
      if(mv&&!mv.disabled){
        const card=mv.closest('.sheetThumb');
        const idx=Number(card?.dataset.idx);
        moveEntry(idx,idx+Number(mv.dataset.dir));
        return;
      }
      const tog=e.target.closest('.stToggle');
      if(tog){
        const card=tog.closest('.sheetThumb');
        const idx=Number(card?.dataset.idx);
        if(entries[idx]){
          entries[idx].included=!entries[idx].included;
          renderTray();
          syncControls();
        }
      }
    });

    tray.addEventListener('dragstart',e=>{
      const card=e.target.closest('.sheetThumb');
      if(!card)return;
      dragIdx=Number(card.dataset.idx);
      card.classList.add('dragging');
      e.dataTransfer.effectAllowed='move';
      try{e.dataTransfer.setData('text/plain',String(dragIdx))}catch{}
    });
    tray.addEventListener('dragover',e=>{
      const card=e.target.closest('.sheetThumb');
      if(!card||dragIdx<0)return;
      e.preventDefault();
      e.dataTransfer.dropEffect='move';
      tray.querySelectorAll('.dragover').forEach(el=>{if(el!==card)el.classList.remove('dragover')});
      card.classList.add('dragover');
    });
    tray.addEventListener('dragleave',e=>{
      const card=e.target.closest('.sheetThumb');
      if(card&&!card.contains(e.relatedTarget))card.classList.remove('dragover');
    });
    tray.addEventListener('drop',e=>{
      e.preventDefault();
      const card=e.target.closest('.sheetThumb');
      tray.querySelectorAll('.dragover,.dragging').forEach(el=>el.classList.remove('dragover','dragging'));
      const to=Number(card?.dataset.idx);
      const from=dragIdx;
      dragIdx=-1;
      if(Number.isInteger(from)&&Number.isInteger(to))moveEntry(from,to);
    });
    tray.addEventListener('dragend',()=>{
      dragIdx=-1;
      tray.querySelectorAll('.dragover,.dragging').forEach(el=>el.classList.remove('dragover','dragging'));
    });

    $('sheetSelectAll').onclick=()=>{
      entries.forEach(e=>{e.included=true});
      renderTray();syncControls();
    };
    $('sheetSelectRated').onclick=()=>{
      const anyRated=entries.some(e=>(e.photo.stars||0)>0);
      if(!anyRated)return;
      entries.forEach(e=>{e.included=(e.photo.stars||0)>0});
      renderTray();syncControls();
    };
    $('sheetResetOrder').onclick=()=>{
      entries=originalEntries.map(p=>({photo:p,included:true}));
      renderTray();syncControls();
    };

    function updateSettings(patch){
      settings=patch?{...settings,...patch}:{...defaults};
      saveSettings();
      renderTray();
      syncControls();
    }

    paperSeg.onclick=e=>{
      const v=e.target.closest('button')?.dataset.value;
      if(v==='black'||v==='white')updateSettings({paper:v});
    };
    colsSeg.onclick=e=>{
      const v=Number(e.target.closest('button')?.dataset.value);
      if(!v)return;
      const stock=currentStock(includedPhotos().length?includedPhotos():entries.map(x=>x.photo));
      updateSettings(stock?.format==='120'?{columns120:v}:{columns135:v});
    };
    widthSeg.onclick=e=>{
      const v=Number(e.target.closest('button')?.dataset.value);
      if([2400,3840,5400].includes(v))updateSettings({width:v});
    };
    fmtSeg.onclick=e=>{
      const v=e.target.closest('button')?.dataset.value;
      if(v==='jpg'||v==='png')updateSettings({format:v});
    };
    stockSel.onchange=e=>updateSettings({filmStock:e.target.value});
    fallbackSel.onchange=e=>updateSettings({filmFallback:e.target.value});
    headerChk.onchange=e=>updateSettings({showHeader:!!e.target.checked});
    numChk.onchange=e=>updateSettings({showNumbers:!!e.target.checked});
    startInput.oninput=e=>{
      const v=Math.max(0,Math.min(99,Math.floor(Number(e.target.value)||0)));
      updateSettings({startNumber:v});
    };
    notchChk.onchange=e=>updateSettings({notch:!!e.target.checked});
    qualRange.oninput=e=>updateSettings({quality:Math.max(60,Math.min(100,+e.target.value))});
    titleInput.oninput=()=>drawPreview();
    $('sheetReset').onclick=()=>updateSettings(null);

    function syncFolderUi(info){
      if(!info)return;
      destMode.textContent=info.mode;
      destName.textContent=info.name;
      destBtn.title=info.title;
    }
    if(handlers.frames?.onFolderChange){
      handlers.frames.onFolderChange(syncFolderUi);
      syncFolderUi(handlers.frames.getFolderSummary());
    }
    destBtn.onclick=()=>handlers.frames?.openFolderDialog?.();

    if(!handlers.isNative&&noteEl){
      noteEl.textContent='交互演示仅使用样片，模拟导出不会写入磁盘文件。';
    }

    exportBtn.onclick=()=>{
      const list=includedPhotos();
      if(!list.length)return;
      const stock=currentStock(list);
      const exportOpts=buildExportOptions(list,stock);
      if(handlers.isNative){
        handlers.frames?.startContactSheet?.(list,exportOpts);
      }else{
        handlers.frames?.simulateContactSheet?.(list.length,exportOpts.title);
      }
    };

    function open(photos,rollMeta={}){
      const usable=(photos||[]).filter(p=>p&&!p.trashed&&!p.offline);
      if(!usable.length)return false;
      if($('framePage')&&!$('framePage').hidden)$('frameBack')?.click();
      meta={
        rollName:rollMeta.name||'',
        film:rollMeta.primaryFilm||mostFrequent(usable,p=>p.info?.film),
        camera:rollMeta.primaryCamera||mostFrequent(usable,p=>p.info?.camera),
        lens:rollMeta.primaryLens||mostFrequent(usable,p=>p.info?.lens)
      };
      originalEntries=usable.slice().sort(compareChrono);
      entries=originalEntries.map(p=>({photo:p,included:true}));
      thumbCache.clear();
      titleInput.value=meta.rollName||suggestRollName(usable);
      $('layout').classList.remove('open');
      $('layout').classList.add('sheeting');
      $('toast').hidden=true;
      $('galleryPage').hidden=true;
      host.hidden=false;
      host.scrollTop=0;
      renderTray();
      syncControls();
      $('sheetBack')?.focus({preventScroll:true});
      return true;
    }

    function leave(){
      if(host.hidden)return;
      host.hidden=true;
      $('layout').classList.remove('sheeting','open');
      $('galleryPage').hidden=false;
      ($('bigView').hidden?$('gridView'):$('bigView')).focus({preventScroll:true});
    }

    $('sheetBack').onclick=leave;
    $('sheetMenu').onclick=()=>$('menu').click();
    $('nav').addEventListener('click',e=>{
      if(host.hidden)return;
      const btn=e.target.closest('button');
      if(!btn||btn.dataset.more)return;
      leave();
      if(btn.classList.contains('active')&&!e.target.closest('.manage'))e.stopImmediatePropagation();
    },true);
    for(const id of ['import','demo','frameEntry']){
      $(id)?.addEventListener('click',leave,true);
    }
    window.addEventListener('keydown',e=>{
      if(host.hidden||document.querySelector('dialog[open]'))return;
      if(e.key==='Escape'){
        e.stopImmediatePropagation();
        if($('layout').classList.contains('open'))$('veil').click();
        else leave();
        e.preventDefault();
      }
    });

    return {open,leave,isOpen:()=>!host.hidden};
  }

  return {
    MAX_LENGTH,clean,normalizeInput,esc,rollName,rollKey,summarizeRolls,suggestRollName,buildSubtitle,
    resolveContactStock,medianRatio120,measureContactSheet,drawContactSheet,
    mountRollDialog,mountContactSheet
  };
})();
