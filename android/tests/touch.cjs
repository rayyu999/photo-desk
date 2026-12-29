// Run against the assets extracted from the built APK, not the sample gallery.
const {chromium}=require('playwright'), fs=require('node:fs'), path=require('node:path');
const assert=require('node:assert/strict');
(async()=>{
  const browser=await chromium.launch({channel:'chrome',headless:true});
  try{
    const p=await browser.newPage({viewport:{width:360,height:720},isMobile:true,hasTouch:true});
    const errors=[];
    p.on('pageerror',e=>{console.error(e);errors.push(e.message)});
    p.setDefaultTimeout(5000);
    await p.route('**/*',route=>{
      const url=new URL(route.request().url());
      assert.equal(url.origin,'https://photodesk.invalid');
      const name=url.pathname.slice(1)||'index.html';
      if(name.startsWith('thumb/broken/'))return route.fulfill({status:404});
      const sample=name.match(/^(?:thumb|large)\/x(\d)\//)?.[1]||'0';
      const file=name.includes('/')?path.resolve(__dirname,'../../design/photos/p0'+sample+'.jpg'):path.join(process.argv[2],name);
      return route.fulfill({path:file});
    });
    await p.goto('https://photodesk.invalid/');
    const connect=()=>p.evaluate(()=>{
      const channel=new MessageChannel();
      window.sent=[];
      const reply=(type,data)=>channel.port1.postMessage(JSON.stringify({type,data}));
      window.frameReply=reply;
      window.publish=(access,photos=[],folders=[])=>reply('library',{albumAccess:access,photos,folders});
      channel.port1.onmessage=e=>{
        const m=JSON.parse(e.data);window.sent.push(m);
        if(m.action==='ready'){
          const photos=Array.from({length:9},(_,i)=>({id:'x'+i,version:'v'+i,file:i+'.jpg',path:'照片/'+i+'.jpg',
            bytes:1200,root:'tree',directory:'照片',info:{date:'2026.01.01 00:00:00',width:640,height:480},stars:i%6}));
          window.samples=photos;
          publish('none');
        }else if(m.action==='edit'){
          if(window.editFailure){
            const photos=window.editFailure;window.editFailure=null;
            reply('editResult',{editId:m.editId,error:'模拟写入失败',photos});
          }else reply('editResult',{editId:m.editId});
        }
        else if(m.action==='checkUpdate')reply('updateResult',window.nextUpdateResult||{state:'noAndroid'});
        else if(m.action==='downloadUpdate'){
          if(window.nextDownloadReply){const fn=window.nextDownloadReply;window.nextDownloadReply=null;fn(reply);}
        }
      };
      window.postMessage('PhotoDesk',location.origin,[channel.port2]);
    });
    await connect();
    const tap=sel=>p.locator(sel).tap(), back=()=>p.evaluate(()=>window.photoDeskBack());
    const tile='#tiles .tile', visible=s=>p.locator(s).isVisible();
    const image=file=>p.screenshot({animations:'disabled',path:path.join(process.argv[2],'..',file+'.png')});
    async function checkHomeLayout(empty){
      for(const [width,height] of [[320,568],[390,740],[600,312],[720,312],[720,360],[915,412],[864,560],[360,720]]){
        await p.setViewportSize({width,height});
        assert.ok(!await visible('#sidebarPanel'));
        assert.ok(await p.locator('#homePage').evaluate(h=>h.scrollWidth<=h.clientWidth));
        assert.ok(await p.locator('#homePage button:visible').evaluateAll(buttons=>
          buttons.every(b=>b.offsetWidth>=44&&b.offsetHeight>=44&&b.getBoundingClientRect().bottom<=innerHeight)),
          'show all home actions at '+width+' × '+height);
        if(empty){
          const aligned=await p.locator('#homeReel').evaluate(reel=>{
            const bounds=reel.getBoundingClientRect();
            const scenes=[...reel.querySelectorAll('svg')].filter(s=>s.getClientRects().length);
            return scenes.length===1&&scenes.every(s=>{
              const box=s.getBoundingClientRect();
              return ['left','top','right','bottom'].every(edge=>Math.abs(box[edge]-bounds[edge])<1);
            });
          });
          assert.ok(aligned,'one continuous illustration behind the empty filmstrip');
        }
        if(width===720&&height===360)await image(empty?'home-empty-landscape':'home-landscape');
        if(width===600)await image(empty?'home-empty-short':'home-short');
      }
    }
    await p.locator('#openAlbum').waitFor({state:'attached'});
    assert.ok(await visible('#homePage'),'launch on the home page');
    assert.ok(!await visible('#layout'));
    assert.ok(!await back(),'only Back from home exits');
    await checkHomeLayout(true);
    await image('home-empty');
    // Use a fixed stream of draws so the weighting check never depends on luck.
    const draws=await p.evaluate(()=>{
      let seed=12345;
      const random=()=>((seed=(Math.imul(seed,1664525)+1013904223)>>>0)/4294967296);
      const candidates=samples.slice(0,6),hits=[0,0,0,0,0,0];
      for(let i=0;i<6300;i++)hits[pickHomePhotos(candidates,1,[],random)[0].stars]++;
      const batch=pickHomePhotos(candidates,6,[],random);
      return {hits,unique:new Set(batch.map(p=>p.id)).size,order:candidates.map(p=>p.stars)};
    });
    assert.equal(draws.unique,6);
    assert.deepEqual(draws.order,[0,1,2,3,4,5]);
    assert.ok(draws.hits.every((n,i)=>n>0&&(!i||n>draws.hits[i-1])),String(draws.hits));
    assert.ok(draws.hits[5]>3000&&draws.hits[5]<3450,String(draws.hits));
    console.log('PASS weighted home picks by star rating',draws.hits);
    await tap('#homeSettings');
    assert.ok(await visible('#settingsDialog'));
    assert.ok(await back());
    assert.ok(await visible('#homePage'));
    await tap('#homeImport');
    await p.waitForFunction(()=>sent.some(m=>m.action==='choose'));
    await p.evaluate(()=>frameReply('chosen','旅行'));
    await tap('#cancel');
    assert.ok(await visible('#homePage'));
    assert.ok(!await p.evaluate(()=>sent.some(m=>m.action==='import')));
    await p.evaluate(()=>{sent.length=0});
    await tap('#homeFrames');
    assert.ok(await visible('#framePage'));
    assert.equal(await p.locator('#frameBack').innerText(),'返回首页');
    await image('home-frames');
    assert.ok(await back());
    assert.ok(await visible('#homePage'));
    assert.ok(!await p.evaluate(()=>sent.some(m=>m.action==='albumAccess')));
    await tap('#homeAlbum');
    await p.locator('#openAlbum').waitFor();
    assert.equal(await p.locator('#title').innerText(),'系统相册');
    assert.ok(await visible('#startImport'));
    await image('permission');
    await p.waitForFunction(()=>sent.some(m=>m.action==='albumAccess'));
    await p.evaluate(()=>publish('settings'));
    await p.waitForFunction(()=>document.getElementById('openAlbum').textContent==='去设置');
    await tap('#startImport');
    await p.waitForFunction(()=>sent.some(m=>m.action==='choose'));
    await p.evaluate(()=>publish('partial',[{...samples[0],system:true,mediaOnly:true},samples[1]],
      [{root:'tree',path:'照片',recursive:true}]));
    await p.locator(tile).first().waitFor();
    assert.equal(await p.locator(tile).count(),1);
    await tap('#morePhotos');
    await p.waitForFunction(()=>sent.filter(m=>m.action==='albumAccess').length===2);
    await tap('[data-rate="5"]');
    await p.waitForFunction(()=>sent.some(m=>m.action==='edit'&&m.stars===5));
    await tap('#undo');
    await p.waitForFunction(()=>sent.some(m=>m.action==='edit'&&m.id==='x0'&&m.stars===0));
    assert.equal(await p.locator('#title').innerText(),'系统相册');
    await tap('#mark');
    await p.waitForSelector('#modal[open]');
    assert.ok(!await p.evaluate(()=>sent.some(m=>m.action==='recycle')));
    await tap('#cancel');
    await tap('#menu');
    assert.equal(await p.locator('#systemAlbum span').innerText(),'已选 1 张');
    await tap('[data-view=all]');
    assert.equal(await p.locator(tile).count(),2);
    await tap('#menu');await tap('#systemAlbum');
    assert.ok(!await visible('#frameCurrent'));
    await p.locator(tile).first().tap();
    for(const width of [320,360,390]){
      await p.setViewportSize({width,height:720});
      assert.ok(await p.locator('#frameCurrent').evaluate(b=>b.offsetWidth>=44&&b.getBoundingClientRect().right<=innerWidth));
      assert.ok(await p.locator('header').evaluate(h=>h.scrollWidth<=h.clientWidth+1));
    }
    await p.setViewportSize({width:360,height:720});
    await tap('#frameCurrent');
    await p.waitForFunction(()=>!document.getElementById('frameCanvas').hidden);
    assert.equal(await p.locator('#frameName').textContent(),'0.jpg');
    assert.equal(await p.locator('#frameBack').innerText(),'返回选片');
    assert.ok(await back());
    assert.ok(await visible('#bigView'));
    await tap('#menu');await tap('#homeEntry');
    assert.equal(await p.locator('#homeQueue').innerText(),'待导出 1 张');
    await tap('#homeFrames');
    assert.equal(await p.locator('#frameName').textContent(),'0.jpg');
    await tap('#frameMenu');await tap('#homeEntry');
    await tap('#homeGallery');
    assert.ok(await visible('#bigView'));
    await tap('#frameCurrent');
    assert.equal(await p.locator('#frameStrip button').count(),1);
    await p.waitForFunction(()=>!document.getElementById('frameCanvas').hidden);
    await tap('#frameLibrary');
    await p.evaluate(()=>publish('denied',[samples[1]],[{root:'tree',path:'照片',recursive:true}]));
    await p.waitForFunction(()=>document.getElementById('frameCanvas').hidden&&document.getElementById('frameExport').disabled);
    assert.equal(await p.locator('#frameGrid button').count(),1);
    assert.equal(await p.locator('#frameGrid button').innerText(),'1.jpg');
    assert.ok(await back());assert.ok(await back());
    await p.waitForFunction(()=>document.getElementById('openAlbum')?.textContent==='重新授权');
    assert.equal(await p.locator(tile).count(),0);
    await p.evaluate(()=>publish('full',samples.map(p=>({...p,system:true})),
      [{root:'tree',path:'照片',recursive:true}]));
    await p.locator(tile).first().waitFor();
    assert.ok(!await visible('#albumScope'));
    await tap('#menu');await tap('#homeEntry');
    assert.ok(await visible('#homePage'));
    assert.ok(!await visible('#layout'));
    await p.waitForFunction(()=>document.querySelectorAll('#homeReel img:not([hidden])').length>=4);
    assert.equal(await p.locator('#homeSummary').textContent(),'9 张照片 · 2 张未评分');
    await checkHomeLayout(false);
    await image('home');
    const covers=()=>p.locator('#homeReel img[src]').evaluateAll(images=>images.map(i=>i.getAttribute('src')));
    const initial=await covers();
    assert.equal(new Set(initial).size,6);
    await p.evaluate(()=>publish('full',samples.map(p=>({...p,system:true})),[]));
    await p.waitForFunction(()=>!document.querySelector('#homeImport small').textContent);
    assert.deepEqual(await covers(),initial,'a library refresh should not shuffle the home page');
    await p.evaluate(()=>publish('partial',[
      ...samples.slice(0,4).map(p=>({...p,system:true,mediaOnly:true,stars:5})),
      {...samples[4],offline:true},{...samples[5],trashed:true},
      {...samples[6],system:true,stars:0},{...samples[7],stars:1}
    ],[{root:'tree',path:'照片',recursive:true}]));
    await p.waitForFunction(()=>document.querySelector('#homeAlbum small').textContent==='已选 5 张');
    const mixed=await covers();
    assert.deepEqual(mixed.slice(0,2).sort(),['/thumb/x6/v6','/thumb/x7/v7']);
    assert.deepEqual(mixed.slice(2).sort(),['/thumb/x0/v0','/thumb/x1/v1','/thumb/x2/v2','/thumb/x3/v3']);
    await p.evaluate(()=>publish('none',[{...samples[0],offline:true},{...samples[1],trashed:true}]));
    await p.waitForFunction(()=>!document.querySelector('#homeReel img[src]'));
    assert.ok(await visible('#homeReel .homeArtStrip'));
    await p.evaluate(()=>publish('none',[{...samples[0],id:'broken'}]));
    await p.waitForFunction(()=>document.querySelector('#homeSummary').textContent.startsWith('1 张')&&
      !document.querySelector('#homeReel img[src]'));
    assert.equal(await p.locator('#homeReel img:visible').count(),0,'failed previews show the landscape');
    await p.evaluate(()=>publish('partial',[{...samples[1],id:'broken',version:'changed'},
      {...samples[2],mediaOnly:true,system:true}]));
    await p.waitForFunction(()=>document.querySelector('#homeReel span:first-of-type img:not([hidden])')?.getAttribute('src')==='/thumb/x2/v2');
    assert.equal(await p.locator('#homeReel').evaluate(el=>el.style.getPropertyValue('--ink')),'0.75');
    await p.evaluate(()=>publish('full',samples.map(p=>({...p,system:true})),
      [{root:'tree',path:'照片',recursive:true}]));
    await p.waitForFunction(()=>document.querySelectorAll('#homeReel img:not([hidden])').length>=4);
    console.log('PASS imported photos first, system album fallback, stable covers and empty artwork');
    await p.evaluate(()=>{sent.length=0});
    await p.keyboard.press('5');await p.keyboard.press('Delete');
    assert.ok(!await p.evaluate(()=>sent.some(m=>m.action==='recycle'||m.action==='edit')),
      'the home page must not forward keyboard edits to the gallery');
    await tap('#homeGallery');
    assert.ok(await visible('#gridView'));
    assert.ok(!await visible('#sidebarPanel'));
    await p.waitForFunction(()=>[...document.querySelectorAll('#tiles img')].some(img=>img.naturalWidth));
    await image('home-workspace');
    await tap('#menu');await image('home-sidebar');
    assert.ok(await back());
    assert.ok(await visible('#gridView'));
    const beforeReturn=await covers();
    assert.ok(await p.evaluate(first=>{
      const saved=Math.random;
      let i=0;
      Math.random=()=>i++===first?0:0.5;
      try{return window.photoDeskBack()}finally{Math.random=saved}
    },beforeReturn[0]==='/thumb/x0/v0'?1:0));
    assert.ok(await visible('#homePage'));
    assert.notEqual((await covers())[0],beforeReturn[0],'returning to home draws again');
    await tap('#homeFrames');
    await tap('#frameBack');
    assert.ok(await visible('#homePage'));
    await tap('#homeBin');
    await p.waitForFunction(()=>sent.some(m=>m.action==='refreshBin'));
    assert.equal(await p.locator('#title').innerText(),'回收站');
    await p.evaluate(()=>publish('denied'));
    await p.waitForFunction(()=>document.body.dataset.busy==='false');
    assert.ok(await back());
    assert.equal(await p.locator('#homeReel img[src]').count(),0,'purge revoked thumbnails');
    await p.evaluate(()=>publish('full',samples.map(p=>({...p,system:true})),
      [{root:'tree',path:'照片',recursive:true}]));
    await tap('#homeGallery');
    assert.equal(await p.locator('#title').innerText(),'全部照片');
    assert.ok(await back());
    await tap('#homeImport');
    await p.evaluate(()=>frameReply('chosen','旅行'));
    await tap('#accept');
    await p.waitForFunction(()=>sent.some(m=>m.action==='import'&&m.recursive));
    await p.evaluate(()=>{
      frameReply('scanning',{imported:true,path:'旅行',folders:[
        {root:'tree',path:'照片',recursive:true},{root:'trip',path:'旅行',recursive:true}]});
      frameReply('done',{issues:[],unsupported:0,skipped:0});
    });
    await p.waitForFunction(()=>document.getElementById('title').textContent==='旅行');
    assert.ok(await visible('#galleryPage'));
    assert.ok(!await visible('#homePage'));
    console.log('PASS home launch, settings, frame return, album and sidebar navigation');
    await tap('#menu');await tap('[data-view=d0]');
    await p.waitForFunction(()=>document.getElementById('title').textContent==='照片');
    await tap('#menu');await tap('[data-view=all]');
    await p.evaluate(()=>{sent.length=0});
    console.log('PASS system album default, access states, reselect, safe recycle, manual folders');
    for(const width of [320,360,390,720]){
      await p.setViewportSize({width,height:720});
      await p.waitForTimeout(100);
      const layout=await p.evaluate(()=>[document.body.scrollWidth,document.querySelector('header').scrollWidth,
        document.querySelector('#controls').scrollWidth,...Array.from(document.querySelectorAll('.tile')).slice(0,2).map(n=>n.offsetTop)]);
      assert.ok(layout.slice(0,3).every(n=>n<=width)&&layout[3]===layout[4],JSON.stringify(layout));
    }
    await p.setViewportSize({width:360,height:720});
    await image('grid');
    await tap('[data-id=x0]');
    assert.ok(await visible('#bigView'));
    const cdp=await p.context().newCDPSession(p);
    for(const [type,x] of [['touchStart',290],['touchMove',240],['touchMove',170],['touchMove',100],['touchEnd',0]]){
      await cdp.send('Input.dispatchTouchEvent',{type,touchPoints:x?[{x,y:280}]:[]});
      if(x)await p.waitForTimeout(x===100?120:40);
    }
    await p.waitForFunction(()=>document.querySelector('#pos').textContent.startsWith('2 /'));
    await tap('[data-rate="5"]');
    await p.waitForFunction(()=>sent.some(m=>m.action==='edit'&&m.id==='x1'&&m.stars===5));
    await p.locator('#rating button[data-rate="5"].lit').waitFor();
    assert.ok(await back());
    const first=await p.locator(tile).first().boundingBox();
    await cdp.send('Input.dispatchTouchEvent',{type:'touchStart',touchPoints:[{x:first.x+20,y:first.y+20}]});
    await p.waitForTimeout(500);
    await cdp.send('Input.dispatchTouchEvent',{type:'touchEnd',touchPoints:[]});
    await p.waitForTimeout(60);
    await p.locator(tile).nth(1).tap();
    assert.equal(await p.locator('#touchCount').textContent(),'已选 2 张');
    await tap('#touchAll');
    await tap('[data-rate="3"]');
    await p.waitForFunction(()=>sent.some(m=>m.items?.length===9&&m.items.every(p=>p.stars===3)));
    await tap('#mark');
    assert.ok(await visible('#modal'));
    assert.ok(await back());
    assert.ok(await back());
    assert.ok(!await p.evaluate(()=>sent.some(m=>m.action==='recycle')));
    await tap('#touchFilter');await image('filter');
    await p.selectOption('#ratingFilter','only3');
    const sheet=await p.locator('#touchSheet').boundingBox();
    await p.touchscreen.tap(sheet.x+sheet.width/2,sheet.y+7);
    assert.ok(await visible('#touchSheet'),'tapping sheet padding keeps it open');
    const slider=await p.locator('#size').boundingBox();
    const x=slider.x+slider.width/2,y=slider.y+slider.height/2;
    await cdp.send('Input.dispatchTouchEvent',{type:'touchStart',touchPoints:[{x,y}]});
    await cdp.send('Input.dispatchTouchEvent',{type:'touchMove',touchPoints:[{x:x+40,y}]});
    await cdp.send('Input.dispatchTouchEvent',{type:'touchMove',touchPoints:[{x:x+40,y:sheet.y-20}]});
    await cdp.send('Input.dispatchTouchEvent',{type:'touchEnd',touchPoints:[]});
    assert.ok(await visible('#touchSheet'),'dragging the slider out keeps the sheet open');
    const photo=await p.locator(tile).first().boundingBox();
    assert.ok(photo.y+20<sheet.y);
    await p.touchscreen.tap(photo.x+20,photo.y+20);
    assert.ok(!await visible('#touchSheet'),'tapping the backdrop closes the filter sheet');
    assert.ok(!await visible('#bigView'),'the tap must not open the photo underneath');
    await tap('#touchFilter');
    assert.equal(await p.locator('#ratingFilter').inputValue(),'only3');
    assert.ok(await back());
    assert.ok(!await visible('#touchSheet'));
    await tap('#touchFilter');
    await p.selectOption('#ratingFilter','below3');await tap('#closeSheet');
    assert.ok(await visible('#clearFilter'));
    assert.ok(await back());
    await tap('#homeGallery');
    assert.equal(await p.locator('#ratingFilter').inputValue(),'below3');
    await tap('#clearFilter');
    console.log('PASS filter sheet backdrop, retained selection, Back and Done');
    await tap('#menu');await tap('#settings');
    assert.ok(!await visible('#releaseActions'),'hide GitHub link before check');
    await tap('#checkUpdate');
    await p.waitForFunction(()=>document.getElementById('updateStatus').textContent.includes('Android'));
    assert.ok(await visible('#openRelease'),'fallback GitHub link on noAndroid');
    // Pre-release opt-in is forwarded and labelled
    await tap('#includePrerelease');
    await p.evaluate(()=>{window.nextUpdateResult={state:'available',latest:'0.19.0-rc2',canDownload:true};});
    await tap('#checkUpdate');
    await p.waitForFunction(()=>{
      const t=document.getElementById('updateStatus').textContent;
      return t.includes('v0.19.0-rc2')&&t.includes('预发布');
    });
    assert.ok(await p.evaluate(()=>window.sent.some(m=>m.action==='checkUpdate'&&m.includePrerelease===true)));
    await p.evaluate(()=>{window.nextUpdateResult={state:'noAndroid'};window.sent.length=0;});
    await tap('#includePrerelease');
    await tap('#checkUpdate');
    await p.waitForFunction(()=>document.getElementById('updateStatus').textContent.includes('Android'));
    assert.ok(await p.evaluate(()=>window.sent.some(m=>m.action==='checkUpdate'&&m.includePrerelease===false)));
    // Up-to-date hides GitHub link
    await p.evaluate(()=>{window.nextUpdateResult={state:'current',latest:'0.14.0',canDownload:false};});
    await tap('#checkUpdate');
    await p.waitForFunction(()=>document.getElementById('updateStatus').textContent.includes('已是最新'));
    assert.ok(!await visible('#releaseActions'),'hide GitHub link when up to date');
    // Offline shows GitHub link
    await p.evaluate(()=>{window.nextUpdateResult={state:'offline'};});
    await tap('#checkUpdate');
    await p.waitForFunction(()=>document.getElementById('updateStatus').textContent.includes('无法连接'));
    assert.ok(await visible('#openRelease'),'show GitHub link when offline');
    // Available shows direct download and hides GitHub link
    await p.evaluate(()=>{window.nextUpdateResult={state:'available',latest:'0.15.0',canDownload:true};});
    await tap('#checkUpdate');
    await p.waitForFunction(()=>document.getElementById('updateStatus').textContent.includes('v0.15.0'));
    assert.ok(await visible('#downloadUpdate'),'show direct download when available');
    assert.ok(!await visible('#openRelease'),'hide GitHub link when direct download is available');
    // Direct download progress -> verifying -> ready -> install
    await tap('#downloadUpdate');
    await p.waitForFunction(()=>window.sent.some(m=>m.action==='downloadUpdate'));
    assert.ok(await visible('#updateProgressBox'));
    assert.ok(await visible('#cancelDownload'));
    assert.ok(!await visible('#openRelease'));
    await p.evaluate(()=>window.frameReply('updateDownload',{state:'downloading',received:524288,total:1048576}));
    await p.waitForFunction(()=>document.getElementById('updateProgressText').textContent.includes('50%'));
    await p.evaluate(()=>window.frameReply('updateDownload',{state:'verifying'}));
    await p.waitForFunction(()=>document.getElementById('updateProgressText').textContent.includes('校验'));
    await p.evaluate(()=>window.frameReply('updateDownload',{state:'ready',message:'新版本 v0.15.0 已下载并校验完成。',actionLabel:'立即安装'}));
    await p.waitForFunction(()=>!document.getElementById('installUpdate').hidden);
    assert.ok(!await visible('#openRelease'),'hide GitHub link when ready to install');
    await tap('#installUpdate');
    await p.waitForFunction(()=>window.sent.some(m=>m.action==='installUpdate'));
    // Direct download failure reveals GitHub fallback
    await p.evaluate(()=>window.frameReply('updateDownload',{state:'failed',detail:'连接超时'}));
    await p.waitForFunction(()=>!document.getElementById('openRelease').hidden&&!document.getElementById('downloadUpdate').hidden);
    assert.ok(await p.locator('#releaseError').textContent().then(t=>t.includes('连接超时')));
    assert.ok(await back());
    await p.evaluate(()=>publish('full',Array.from({length:48},(_,i)=>({
      ...samples[i%samples.length],id:'layout'+i,file:i+'.jpg',path:'样片/'+i+'.jpg',system:true
    }))));
    await p.waitForFunction(()=>document.getElementById('amount').textContent==='48 张');
    await p.locator('#gridView').evaluate(grid=>{grid.scrollTop=760});
    await tap('#menu');await tap('#homeEntry');await tap('#homeGallery');
    assert.equal(await p.locator('#gridView').evaluate(grid=>grid.scrollTop),760);
    await tap('#menu');await tap('#frameEntry');await tap('#frameLibrary');
    const frameCards=p.locator('#frameGrid button');
    assert.equal(await frameCards.count(),48);
    for(const [width,height] of [[690,716],[320,620],[820,420]]){
      await p.setViewportSize({width,height});
      const overflowing=await frameCards.evaluateAll(cards=>cards.filter(card=>card.scrollHeight>card.clientHeight+1).length);
      assert.equal(overflowing,0,`Frame picker cards overflow at ${width}×${height}`);
    }
    await p.setViewportSize({width:360,height:720});
    const lastFrame=frameCards.last();
    const lastFrameName=await lastFrame.innerText();
    await lastFrame.tap();await tap('#frameConfirm');
    await p.waitForFunction(()=>!document.getElementById('frameExport').disabled&&!document.getElementById('frameCanvas').hidden);
    assert.equal(await p.locator('#frameName').innerText(),lastFrameName);
    console.log('PASS frame picker keeps thumbnails and labels within each scrollable row');
    await image('frame');
    await tap('#frameSize [data-value="4096"]');
    await p.evaluate(()=>{
      for(const [id,value] of [['frameMargin',12],['frameBorder',23]]){
        const slider=document.getElementById(id);
        slider.value=value;slider.dispatchEvent(new Event('input'));
      }
    });
    await tap('#frameBorderAt [data-value=canvas]');
    await tap('#frameFormat [data-value=png]');
    await tap('#frameBackground [data-value=black]');
    assert.deepEqual(await p.evaluate(()=>JSON.parse(localStorage.getItem('photoDesk.frames.v1'))),
      {size:4096,margin:12,border:23,background:'black',borderAt:'canvas',format:'png'});
    async function reopenFrames(){
      await p.reload();await connect();
      await p.locator('#openAlbum').waitFor({state:'attached'});
      await tap('#homeFrames');
      assert.ok(await visible('#frameEmpty'));
      assert.equal(await p.locator('#frameStrip button').count(),0);
    }
    // Leave before exporting. Restore the user's border even though black hides it.
    await reopenFrames();
    assert.equal(await p.locator('#frameDimensions').textContent(),'4096 × 4096 px');
    assert.equal(await p.locator('#frameMarginText').textContent(),'12% · 492 px');
    assert.ok(!await visible('#frameStroke'));
    await tap('#frameBackground [data-value=white]');
    assert.equal(await p.locator('#frameBorderText').textContent(),'23 px');
    await p.evaluate(()=>publish('full',[{...samples[0],system:true,mediaOnly:true}]));
    await p.waitForFunction(()=>document.getElementById('amount').textContent==='1 张');
    await tap('#frameLibrary');await p.locator('#frameGrid button').first().tap();await tap('#frameConfirm');
    await tap('#frameExport');
    await p.waitForFunction(()=>sent.some(m=>m.action==='exportFrames'&&m.items.length===1));
    assert.deepEqual(await p.evaluate(()=>sent.find(m=>m.action==='exportFrames').options),
      {size:4096,margin:12,border:23,background:'white',borderAt:'canvas',format:'png'});
    await p.evaluate(()=>{
      frameReply('frameFolders',{last:'内部存储/相框/假期 <&> 导出'});
      frameReply('frameResult',{saved:['已导出.jpg']});
    });
    await p.waitForFunction(()=>document.getElementById('frameFinish').textContent==='完成');
    await tap('#frameFinish');
    assert.equal(await p.locator('#frameFolderName').innerText(),'内部存储/相框/假期 <&> 导出');
    await tap('#frameDestination');await tap('#framePinned');
    await p.waitForFunction(()=>sent.some(m=>m.action==='setFrameFolder'&&m.mode==='pick'));
    await p.evaluate(()=>{
      frameReply('frameFolders',{pinned:'相框专用',last:'上次导出'});
      frameReply('frameResult',{dismissed:true});
    });
    await tap('#frameDestination');await tap('#frameOnce');await tap('#frameExport');
    await p.waitForFunction(()=>sent.some(m=>m.action==='exportFrames'&&m.chooseFolder));
    await p.evaluate(()=>frameReply('frameResult',{dismissed:true}));
    await p.locator('#frameStatus').waitFor({state:'hidden'});
    assert.equal(await p.locator('#frameFolderName').innerText(),'相框专用');
    await tap('#frameExport');
    await p.waitForFunction(()=>sent.filter(m=>m.action==='exportFrames').length===3);
    const autoExport=await p.evaluate(()=>sent.filter(m=>m.action==='exportFrames').at(-1));
    assert.equal(autoExport.chooseFolder,false);
    assert.deepEqual(Object.keys(autoExport).sort(),['action','chooseFolder','items','options']);
    await p.evaluate(()=>frameReply('frameResult',{folderError:true,issues:[{reason:'没有权限'}]}));
    await tap('#frameRetry');
    await p.waitForFunction(()=>sent.filter(m=>m.action==='exportFrames'&&m.chooseFolder).length===2);
    assert.deepEqual(await p.evaluate(()=>sent.filter(m=>m.action==='exportFrames').at(-1).items),autoExport.items);
    console.log('PASS current photo to frames, remembered destination, one-off, cancellation and reselect');
    await reopenFrames();
    await tap('#frameReset');await reopenFrames();
    assert.equal(await p.locator('#frameMargin').inputValue(),'6');
    assert.equal(await p.locator('#frameBorder').inputValue(),'0');
    assert.equal(await p.locator('#frameSize [aria-pressed=true]').textContent(),'2048');
    assert.equal(await p.locator('#frameFormat [aria-pressed=true]').textContent(),'JPEG');
    await tap('#frameSize [data-value="0"]');
    assert.equal(await p.locator('#frameQuality').inputValue(),'100');
    await p.locator('#frameQuality').fill('98');
    await reopenFrames();
    assert.equal(await p.locator('#frameDimensions').textContent(),'随照片调整');
    assert.equal(await p.locator('#frameQuality').inputValue(),'98');
    await p.evaluate(()=>publish('full',[
      {...samples[0],system:true,mediaOnly:true,info:{...samples[0].info,width:6000,height:4000}},
      {...samples[1],system:true,mediaOnly:true,file:'example.RAF',info:{...samples[1].info,width:5000,height:7500}}
    ]));
    await p.waitForFunction(()=>document.getElementById('amount').textContent==='2 张');
    await tap('#frameLibrary');
    await tap('#frameSelectAll');await tap('#frameConfirm');
    await tap('#frameStrip [aria-label="0.jpg"]');
    assert.equal(await p.locator('#frameDimensions').textContent(),'6818 × 6818 px');
    assert.equal(await p.locator('#frameMarginText').textContent(),'6% · 409 px');
    assert.match(await p.locator('#framePhotoPixels').textContent(),/6000 × 4000 px.*原尺寸/);
    await tap('#frameStrip [aria-label="example.RAF"]');
    await p.waitForFunction(()=>sent.some(m=>m.action==='frameInfo'&&m.id==='x1'&&m.version==='v1'));
    assert.equal(await p.locator('#frameDimensions').textContent(),'随照片调整');
    await p.evaluate(()=>frameReply('frameInfo',{id:'x1',version:'v1',info:{width:3001,height:4301,preview:true}}));
    await p.waitForFunction(()=>document.getElementById('frameDimensions').textContent==='4887 × 4887 px');
    assert.equal(await p.locator('#frameDimensions').textContent(),'4887 × 4887 px');
    assert.match(await p.locator('#framePhotoPixels').textContent(),/RAW 内嵌预览 3001 × 4301 px/);
    await p.waitForFunction(()=>!document.getElementById('frameCanvas').hidden);
    assert.equal(await p.locator('#frameCanvas').evaluate(c=>c.width),1440);
    await tap('#frameExport');
    await p.waitForFunction(()=>sent.some(m=>m.action==='exportFrames'&&m.items.length===2));
    assert.deepEqual(await p.evaluate(()=>sent.find(m=>m.action==='exportFrames').options),
      {size:0,margin:6,border:0,background:'white',borderAt:'photo',format:'jpg',quality:98});
    await p.evaluate(()=>frameReply('frameResult',{dismissed:true}));
    await p.locator('#frameStatus').waitFor({state:'hidden'});
    await p.evaluate(()=>frameReply('frameInfo',{id:'x1',version:'v1',info:{width:8000,height:12000,preview:true}}));
    await p.waitForFunction(()=>document.getElementById('frameSizeHint').textContent.includes('画布过大'));
    await p.locator('#frameMargin').fill('0');
    assert.equal(await p.locator('#frameDimensions').textContent(),'12000 × 12000 px');
    assert.ok(!(await p.locator('#frameSizeHint').textContent()).includes('画布过大'));
    await tap('#frameReset');
    assert.equal(await p.locator('#frameQuality').inputValue(),'95');
    console.log('PASS original dimensions, RAW preview, per-image batch and JPEG quality after restart');
    await p.evaluate(()=>localStorage.setItem('photoDesk.frames.v1',JSON.stringify({
      size:32768,margin:-1,border:81,background:'blue',borderAt:'screen',format:'png'
    })));
    await reopenFrames();
    assert.equal(await p.locator('#frameDimensions').textContent(),'2048 × 2048 px');
    assert.equal(await p.locator('#frameMargin').inputValue(),'6');
    assert.equal(await p.locator('#frameBorder').inputValue(),'0');
    assert.equal(await p.locator('#frameFormat [aria-pressed=true]').textContent(),'PNG');
    await p.evaluate(()=>localStorage.setItem('photoDesk.frames.v1','{'));
    await reopenFrames();
    assert.equal(await p.locator('#frameFormat [aria-pressed=true]').textContent(),'JPEG');
    await p.addInitScript(()=>Object.defineProperty(window,'localStorage',{
      get(){throw new DOMException('Storage disabled','SecurityError')}
    }));
    await reopenFrames();
    await tap('#frameSize [data-value="1080"]');
    assert.equal(await p.locator('#frameDimensions').textContent(),'1080 × 1080 px');
    await tap('#frameReset');
    assert.equal(await p.locator('#frameDimensions').textContent(),'2048 × 2048 px');
    console.log('PASS frame settings after reload, private queue, export options, reset and storage fallback');

    // Verify LAN NAS (SMB + WebDAV) discovery, login form, directory browse, hierarchical Back and badges.
    await tap('#frameMenu');
    await tap('#homeEntry');
    assert.ok(await visible('#homePage'));
    await tap('#homeNas');
    assert.ok(await visible('#nasDialog'));
    await p.waitForFunction(()=>sent.some(m=>m.action==='nasOpen'));
    await p.evaluate(()=>{
      frameReply('nasServers',[
        {id:'s1',protocol:'smb',label:'书房群晖',host:'192.168.1.10',port:445,address:'192.168.1.10',username:'ray',guest:false,hasPassword:true}
      ]);
      frameReply('nasDiscovered',{scanning:false,devices:[
        {key:'smb:192.168.1.10:445',protocol:'smb',name:'DS920+',host:'192.168.1.10',port:445,baseUrl:''},
        {key:'webdav:192.168.1.10:5005',protocol:'webdav',name:'DS920+',host:'192.168.1.10',port:5005,baseUrl:'http://192.168.1.10:5005'}
      ]});
    });
    await p.waitForFunction(()=>document.querySelectorAll('#nasSaved .nasItem').length===1&&document.querySelectorAll('#nasFound .nasItem').length===2);
    await image('nas-step1');
    // Verify monochrome on NAS dialog step 1
    assert.equal(await p.locator('#nasDialog').evaluate(d=>d.scrollWidth<=d.clientWidth),true);
    // Pick discovered WebDAV device -> Step 2 with http:// hint
    await p.locator('#nasFound [data-nas-pick="1"]').tap();
    assert.ok(await visible('#nasView2'));
    assert.ok(await visible('#nasHttpHint'));
    assert.equal(await p.locator('#nasUrl').inputValue(),'http://192.168.1.10:5005');
    await image('nas-step2');
    // Switch to SMB, test guest toggle disables username & password
    await tap('#nasProtocol [data-protocol="smb"]');
    await tap('#nasGuest');
    assert.equal(await p.locator('#nasUser').isDisabled(),true);
    assert.equal(await p.locator('#nasPass').isDisabled(),true);
    await tap('#nasGuest');
    assert.equal(await p.locator('#nasUser').isDisabled(),false);
    // Test connect error keeps input and shows alert
    await p.locator('#nasHost').fill('192.168.1.10');
    await tap('#nasConnect');
    await p.waitForFunction(()=>sent.some(m=>m.action==='nasSaveAndBrowse'&&m.host==='192.168.1.10'));
    await p.evaluate(()=>frameReply('nasBrowseResult',{error:'NAS 账号或密码错误，请检查凭据'}));
    await p.locator('#nasError').waitFor();
    assert.equal(await p.locator('#nasErrorText').innerText(),'NAS 账号或密码错误，请检查凭据');
    // Connect succeeds -> Step 3 share list -> drill into share -> Back goes up cleanly
    await tap('#nasConnect');
    await p.evaluate(()=>frameReply('nasBrowseResult',{
      server:{id:'s1',protocol:'smb',label:'书房群晖',host:'192.168.1.10',port:445,address:'192.168.1.10'},
      share:'',path:'',canImport:false,shareEnumFailed:false,
      dirs:[{name:'photo',share:'photo',path:''}]
    }));
    await p.locator('#nasView3').waitFor();
    assert.ok(await visible('#nasManual'));
    assert.equal(await p.locator('#nasImport').isDisabled(),true);
    await p.locator('#nasDirs [data-nas-dir="0"]').tap();
    await p.waitForFunction(()=>sent.some(m=>m.action==='nasBrowse'&&m.share==='photo'));
    await p.evaluate(()=>frameReply('nasBrowseResult',{
      server:{id:'s1',protocol:'smb',label:'书房群晖',host:'192.168.1.10',port:445,address:'192.168.1.10'},
      share:'photo',path:'',canImport:true,
      dirs:[{name:'2026 旅行',share:'photo',path:'2026 旅行'}]
    }));
    await p.waitForFunction(()=>!document.getElementById('nasImport').disabled);
    assert.ok(!await visible('#nasManual'));
    await image('nas-step3');
    // Drill into subdir, then Back steps up to share root, then import
    await p.locator('#nasDirs [data-nas-dir="0"]').tap();
    await p.evaluate(()=>frameReply('nasBrowseResult',{
      server:{id:'s1',protocol:'smb',label:'书房群晖',host:'192.168.1.10',port:445,address:'192.168.1.10'},
      share:'photo',path:'2026 旅行',canImport:true,dirs:[]
    }));
    await p.locator('#nasDirEmpty').waitFor();
    assert.ok(await back());
    await p.waitForFunction(()=>sent.filter(m=>m.action==='nasBrowse'&&m.share==='photo'&&m.path==='').length>=2);
    await p.evaluate(()=>frameReply('nasBrowseResult',{
      server:{id:'s1',protocol:'smb',label:'书房群晖',host:'192.168.1.10',port:445,address:'192.168.1.10'},
      share:'photo',path:'',canImport:true,dirs:[{name:'2026 旅行',share:'photo',path:'2026 旅行'}]
    }));
    await p.waitForFunction(()=>!document.getElementById('nasImport').disabled);
    await tap('#nasImport');
    await p.waitForFunction(()=>sent.some(m=>m.action==='nasImport'&&m.serverId==='s1'&&m.share==='photo'&&m.recursive===true));
    assert.ok(!await visible('#nasDialog'));
    // Verify SMB & DAV badges in sidebar and infoPanel + homeNasCount
    await p.evaluate(()=>publish('none',[
      {...samples[0],kind:'smb',root:'smb://s1/photo',path:'\\\\书房群晖\\photo\\0.jpg',directory:'\\\\书房群晖\\photo'},
      {...samples[1],kind:'webdav',root:'webdav://s2/',path:'远程相册\\1.jpg',directory:'远程相册'}
    ],[
      {root:'smb://s1/photo',path:'\\\\书房群晖\\photo',recursive:true,kind:'smb'},
      {root:'webdav://s2/',path:'远程相册',recursive:true,kind:'webdav'}
    ]));
    await p.waitForFunction(()=>document.getElementById('homeNasCount').textContent==='已连 2 个');
    await tap('#homeGallery');
    await tap('#menu');
    assert.equal(await p.locator('#nasCount').innerText(),'2 个');
    assert.deepEqual(await p.locator('#folderList .dir .nas').allInnerTexts(),['SMB','DAV']);
    await tap('#fold');
    await tap('#infoButton');
    assert.equal(await p.locator('#infoPanel .infoFile span').innerText(),'SMB');
    await tap('#infoButton');
    console.log('PASS LAN NAS (SMB + WebDAV) discovery, login, browse, Back navigation and badges');

    // External photo editors (Lightroom / Xingtu / system share + NAS staging)
    assert.ok(await visible('#editorCurrent'));
    const edBtnBox=await p.locator('#editorCurrent').boundingBox();
    assert.ok(edBtnBox.width>=44&&edBtnBox.height>=44,'editor button >= 44px');
    // Multi-select both NAS photos and open editor dialog
    await tap('#touchMulti');
    await tap('#touchAll');
    assert.ok(await visible('#editorCurrent'));
    await tap('#editorCurrent');
    await p.locator('#editorDialog[open]').waitFor();
    await p.waitForFunction(()=>sent.some(m=>m.action==='listEditors'));
    assert.ok((await p.locator('#editorSummary').innerText()).includes('已选 2 张照片'));
    assert.ok((await p.locator('#editorNoteText').innerText()).includes('不会改动 NAS 原图'));
    await p.evaluate(()=>frameReply('editorsList',{
      platform:'android',lastEditorId:'pkg:com.adobe.lrmobile',
      editors:[
        {id:'pkg:com.adobe.lrmobile',name:'Adobe Lightroom',detail:'支持单张与批量',source:'detected',supportsMultiple:true,installed:true},
        {id:'pkg:com.xt.retouch',name:'醒图',detail:'仅支持单张',source:'detected',supportsMultiple:false,installed:true}
      ]
    }));
    await p.locator('#editorList .editorApp[data-editor="pkg:com.adobe.lrmobile"]').waitFor();
    assert.equal(await p.locator('#editorList .editorApp[data-editor="pkg:com.xt.retouch"]').getAttribute('aria-disabled'),'true');
    // Tapping single-only app during multi-select explains why instead of launching
    await p.locator('#editorList .editorApp[data-editor="pkg:com.xt.retouch"]').tap({force:true});
    await p.locator('#editorError:not([hidden])').waitFor();
    assert.ok((await p.locator('#editorErrorText').innerText()).includes('仅支持单张'));
    // Tapping Lightroom enters preparing state for NAS photos, ignores backdrop click, cancels via Back
    await tap('#editorList .editorApp[data-editor="pkg:com.adobe.lrmobile"]');
    await p.waitForFunction(()=>sent.some(m=>m.action==='openEditor'&&m.editorId==='pkg:com.adobe.lrmobile'&&m.items.length===2));
    await p.evaluate(()=>frameReply('editorProgress',{done:1,total:2,file:'0.jpg',remote:true}));
    assert.ok(await visible('#editorProgress'));
    assert.ok((await p.locator('#editorProgressLabel').innerText()).includes('正在从 NAS 准备原图 (1/2)'));
    // Backdrop tap during preparing must NOT dismiss
    await p.mouse.click(10,5);
    assert.ok(await visible('#editorDialog'));
    assert.ok(await back());
    await p.waitForFunction(()=>sent.some(m=>m.action==='cancelEditor'));
    await p.evaluate(()=>frameReply('editorResult',{ok:false,cancelled:true,launched:0,skipped:0,issues:[]}));
    await p.waitForFunction(()=>!document.getElementById('editorDialog').open);
    // Re-open in compact landscape 600x312 and launch successfully
    await p.setViewportSize({width:600,height:312});
    await tap('#editorCurrent');
    await p.locator('#editorDialog[open]').waitFor();
    await p.evaluate(()=>frameReply('editorsList',{
      platform:'android',lastEditorId:'pkg:com.adobe.lrmobile',
      editors:[
        {id:'pkg:com.adobe.lrmobile',name:'Adobe Lightroom',detail:'支持单张与批量',source:'detected',supportsMultiple:true,installed:true},
        {id:'pkg:com.xt.retouch',name:'醒图',detail:'仅支持单张',source:'detected',supportsMultiple:false,installed:true}
      ]
    }));
    const dlgBox=await p.locator('#editorDialog').boundingBox();
    assert.ok(dlgBox.x>=0&&dlgBox.x+dlgBox.width<=600&&dlgBox.y>=0&&dlgBox.y+dlgBox.height<=312,'compact landscape editorDialog fits viewport');
    await image('editor-landscape');
    await tap('#editorList .editorApp[data-editor="pkg:com.adobe.lrmobile"]');
    await p.evaluate(()=>frameReply('editorResult',{ok:true,launched:2,skipped:0,issues:[],editorName:'Adobe Lightroom',lastEditorId:'pkg:com.adobe.lrmobile'}));
    await p.waitForFunction(()=>!document.getElementById('editorDialog').open);
    assert.ok((await p.locator('#toast').innerText()).includes('已在 Adobe Lightroom 中打开 2 张'));
    console.log('PASS Android external editor entry, single-only guard, NAS staging cancel, launch and compact landscape');

    // Gear tab in sidebar + top visual dropdown filter bar on Android touch & info panel
    await p.setViewportSize({width:360,height:720});
    await p.evaluate(()=>publish('none',[
      {...samples[0],info:{...samples[0].info,camera:'FUJIFILM X100VI',lens:'Fujinon 23mm F2'}},
      {...samples[1],info:{...samples[1].info,camera:'ILCE-7M4',lens:'FE 70-200mm F2.8 GM OSS II'}},
      {...samples[2],info:{...samples[2].info,camera:'iPhone 16 Pro',lens:'iPhone 16 Pro back triple camera 6.765mm f/1.78'}}
    ],[{root:'smb://s1/photo',path:'\\\\书房群晖\\photo',recursive:true,kind:'smb'}]));
    await p.waitForFunction(()=>document.querySelectorAll('#tiles .tile').length===3);
    assert.equal(await p.locator('#gearBar').isVisible(),false);
    await tap('#menu');
    const gearTabBox=await p.locator('#collection [data-view="gear"]').boundingBox();
    assert.ok(gearTabBox.height>=44,'Android gear tab >= 44px');
    await tap('#collection [data-view="gear"]');
    await p.waitForFunction(()=>!document.getElementById('gearBar').hidden);
    const pickBox=await p.locator('#cameraPick').boundingBox();
    assert.ok(pickBox.height>=44,'Android gear dropdown trigger >= 44px');
    await tap('#cameraPick');
    const optBox=await p.locator('#gearMenu [data-key="FUJIFILM X100VI"]').boundingBox();
    assert.ok(optBox.height>=44,'Android gear dropdown option >= 44px');
    await tap('#gearMenu [data-key="FUJIFILM X100VI"]');
    await p.waitForFunction(()=>document.querySelectorAll('#tiles .tile').length===1);
    assert.ok((await p.locator('#cameraPick').innerText()).includes('X100VI'));
    await tap('#clearGearBar');
    await p.waitForFunction(()=>document.querySelectorAll('#tiles .tile').length===3);
    // Tap infoPanel gearCard -> switches to gear tab, closes overlay panel on touch and filters
    await tap('#infoButton');
    await p.locator('#infoPanel .gearCard[data-gear="lens"]').waitFor();
    await tap('#infoPanel .gearCard[data-gear="lens"]');
    await p.waitForFunction(()=>document.getElementById('infoPanel').hidden && !document.getElementById('gearBar').hidden && document.querySelectorAll('#tiles .tile').length===1);
    await tap('#clearGearBar');
    console.log('PASS Android gear tab, top visual dropdowns, 44px touch targets and infoPanel gearCard jump');

    await p.evaluate(()=>{
      window.locations=locationAccess=>frameReply('library',{albumAccess:'full',locationAccess,folders:[],
        photos:samples.slice(0,4).map((p,i)=>({...p,system:true,mediaOnly:true,info:{...p.info,
          location:locationAccess==='granted'&&i<3?{lat:22.3+i*0.0001,lon:114.2}:null}}))});
      locations('ask');
    });
    await tap('#menu');await tap('[data-view=map]');
    assert.ok(await visible('#mapEmpty'));
    await tap('#mapPermission button');
    await p.waitForFunction(()=>sent.some(x=>x.action==='locationAccess'));
    await p.evaluate(()=>locations('granted'));
    await p.locator('.mapPin').waitFor();
    assert.equal(await p.locator('.mapPin span').textContent(),'3');
    assert.ok(!await visible('#mapPermission'));
    assert.ok(await p.locator('#photoMap').evaluate(el=>el.scrollWidth===el.clientWidth));
    await tap('#mapOnline');
    assert.ok(await visible('#mapConsent'));
    await back();
    assert.equal(await p.locator('#mapTiles img').count(),0);
    await tap('.mapPin');
    assert.equal(await p.locator('#mapStrip button').count(),3);
    await image('photo-map');
    await p.setViewportSize({width:600,height:312});
    assert.ok(await p.locator('#mapBrowse').evaluate(b=>b.getBoundingClientRect().bottom<=innerHeight));
    await tap('#mapBrowse');
    await p.waitForFunction(()=>document.querySelectorAll('#tiles .tile').length===3);
    await p.setViewportSize({width:360,height:720});
    await tap('#infoButton');await tap('#showLocation');
    assert.ok(await visible('#mapSelection'));
    await back();assert.ok(!await visible('#mapSelection'));
    await back();assert.ok(await visible('#infoPanel'));
    await back();await back();
    assert.ok(await visible('#photoMap'));
    await p.evaluate(()=>locations('settings'));
    await p.locator('#mapEmpty').waitFor();
    assert.equal(await p.locator('.mapPin').count(),0);
    await back();
    console.log('PASS Android GPS permission, revocation, cluster, orientation and back handling');

    // Android tags: bottom action bar, bottom sheet, suggestions, filter sheet, offline and rollback.
    await p.setViewportSize({width:360,height:720});
    const tagSamples=await p.evaluate(()=>window.samples);
    const tagged=[
      {...tagSamples[0],tags:[],system:true},
      {...tagSamples[1],tags:['旅行'],system:true},
      {...tagSamples[2],tags:['旅行','风景'],system:true},
      {...tagSamples[3],tags:['街拍'],system:true},
      {...tagSamples[4],tags:[],system:true},
      {...tagSamples[5],tags:['夜景','旅行'],system:true}
    ];
    await p.evaluate(photos=>publish('full',photos,[{root:'tree',path:'照片',recursive:true}]),tagged);
    await tap('#menu');await tap('[data-view=all]');
    await p.waitForFunction(()=>document.querySelectorAll('#tiles .tile').length===6);
    await p.evaluate(()=>{sent.length=0});
    const tagBtn=p.locator('#tagCurrent');
    assert.ok(await visible('#tagCurrent'));
    let tagBox=await tagBtn.boundingBox();
    assert.ok(tagBox.width>=44&&tagBox.height>=44,'Android 标签按钮触控尺寸');
    assert.equal(await p.locator('#tagCurrent span').evaluate(el=>getComputedStyle(el).display),'none');
    await p.setViewportSize({width:560,height:720});
    assert.notEqual(await p.locator('#tagCurrent span').evaluate(el=>getComputedStyle(el).display),'none');
    assert.equal(await p.locator('#tagCurrent span').innerText(),'标签');
    tagBox=await tagBtn.boundingBox();assert.ok(tagBox.width>44&&tagBox.height>=44);
    await p.setViewportSize({width:360,height:720});
    const tagCdp=await p.context().newCDPSession(p);
    const longPress=async sel=>{
      const b=await p.locator(sel).boundingBox(),x=b.x+b.width/2,y=b.y+b.height/2;
      await tagCdp.send('Input.dispatchTouchEvent',{type:'touchStart',touchPoints:[{x,y}]});
      await p.waitForTimeout(550);
      await tagCdp.send('Input.dispatchTouchEvent',{type:'touchEnd',touchPoints:[]});
      await p.waitForTimeout(80);
    };
    await longPress('#tiles .tile[data-id="x1"]');
    await p.locator('#tiles .tile[data-id="x2"]').tap();
    await p.waitForFunction(()=>document.getElementById('touchCount').textContent==='已选 2 张');
    assert.ok(await visible('#tagCurrent'));
    assert.ok(await p.evaluate(()=>{
      const fits=s=>{const el=document.querySelector(s),r=el.getBoundingClientRect();return r.width>0&&r.left>=-1&&r.right<=innerWidth+1&&el.getBoundingClientRect().height>=44};
      return fits('#tagCurrent')&&fits('#mark')&&document.querySelector('#controls').scrollWidth<=document.querySelector('#controls').clientWidth+1;
    }),'360 多选底栏标签按钮不被裁切');
    await tagBtn.tap();
    await p.locator('#tagDialog[open]').waitFor();
    assert.equal(await p.locator('#tagTitleText').innerText(),'标签 · 已选 2 张');
    const tagSheet=await p.locator('#tagDialog').boundingBox();
    assert.ok(Math.abs(tagSheet.y+tagSheet.height-720)<=1.5&&tagSheet.x>=-1&&tagSheet.x+tagSheet.width<=361,'Android 标签弹窗贴底');
    assert.equal(await p.locator('#tagInput').evaluate(el=>getComputedStyle(el).fontSize),'16px');
    assert.ok((await p.locator('#tagInput').boundingBox()).height>=44);
    assert.ok((await p.locator('#tagDone').boundingBox()).height>=44);
    const optBoxes=await p.locator('#tagSuggest .tagOpt').evaluateAll(list=>list.map(b=>{
      const r=b.getBoundingClientRect();return {h:r.height,right:r.right};
    }));
    assert.ok(optBoxes.length===4&&optBoxes.every(b=>b.h>=48&&b.right<=360),'Android 标签建议行高度');
    const tagRow=key=>p.locator('#tagSuggest .tagOpt[data-key="'+key+'"]');
    assert.equal(await tagRow('旅行').getAttribute('aria-selected'),'true');
    assert.equal(await tagRow('风景').getAttribute('aria-selected'),'false');
    assert.equal(await tagRow('风景').locator('.tagPart').innerText(),'部分');
    await image('tags');
    await tagRow('旅行').tap();
    await p.waitForFunction(()=>sent.filter(m=>m.action==='edit').length===1);
    const editChanges=m=>(m.items||[m]).map(x=>[x.id,x.tags]).sort().map(x=>JSON.stringify(x));
    let editMsg=await p.evaluate(()=>sent.find(m=>m.action==='edit'));
    assert.deepEqual(editChanges(editMsg),['["x1",[]]','["x2",["风景"]]']);
    assert.ok((editMsg.items||[editMsg]).every(x=>!('stars' in x)));
    assert.ok((await p.locator('#tagDialog #toast').innerText()).includes('已从 2 张照片移除标签「旅行」'));
    assert.ok(await visible('#tagDialog #toast #undo'));
    assert.equal(await tagRow('旅行').getAttribute('aria-selected'),'false');
    await tagRow('风景').tap();
    await p.waitForFunction(()=>sent.filter(m=>m.action==='edit').length===2);
    editMsg=await p.evaluate(()=>sent.filter(m=>m.action==='edit').at(-1));
    assert.deepEqual(editChanges(editMsg),['["x1",["风景"]]'],'已带该标签的照片不重复提交');
    assert.equal(await tagRow('风景').getAttribute('aria-selected'),'true');
    assert.equal(await tagRow('风景').locator('.tagPart').count(),0);
    assert.ok((await p.locator('#tagDialog #toast').innerText()).includes('已为 2 张照片添加标签「风景」'));
    await tagRow('风景').tap();
    await p.waitForFunction(()=>sent.filter(m=>m.action==='edit').length===3);
    await tap('#tagDialog #undo');
    await p.waitForFunction(()=>sent.filter(m=>m.action==='edit').length===4);
    editMsg=await p.evaluate(()=>sent.filter(m=>m.action==='edit').at(-1));
    assert.deepEqual(editChanges(editMsg),['["x1",["风景"]]','["x2",["风景"]]']);
    assert.equal(await tagRow('风景').getAttribute('aria-selected'),'true');
    assert.ok((await p.locator('#tagDialog #toast').innerText()).includes('已撤销 · 2 张照片'));
    await p.locator('#tagInput').fill('人像');
    await p.locator('#tagInput').press('Enter');
    await p.waitForFunction(()=>sent.filter(m=>m.action==='edit').length===5);
    editMsg=await p.evaluate(()=>sent.filter(m=>m.action==='edit').at(-1));
    assert.deepEqual(editChanges(editMsg),['["x1",["风景","人像"]]','["x2",["风景","人像"]]']);
    assert.equal(await p.locator('#tagInput').inputValue(),'');
    assert.equal(await tagRow('人像').getAttribute('aria-selected'),'true');
    await p.touchscreen.tap(8,8);
    await p.waitForFunction(()=>!document.getElementById('tagDialog').open);
    assert.ok(!await visible('#bigView'),'点遮罩收起标签弹窗且不触发下层照片');
    assert.equal(await p.locator('#touchCount').innerText(),'已选 2 张');
    await tagBtn.tap();await p.locator('#tagDialog[open]').waitFor();
    assert.ok(await back());await p.waitForFunction(()=>!document.getElementById('tagDialog').open);
    assert.ok(await visible('#gridView'));assert.ok(!await visible('#homePage'));
    await tagBtn.tap();await p.locator('#tagDialog[open]').waitFor();
    await tap('#tagDone');await p.waitForFunction(()=>!document.getElementById('tagDialog').open);
    await tap('#touchMulti');
    await p.waitForFunction(()=>!document.getElementById('touchCount').offsetParent);
    await tap('#infoButton');
    await p.locator('#infoPanel .tagName').first().waitFor();
    assert.deepEqual(await p.locator('#infoPanel .tagName').allInnerTexts(),['风景','人像']);
    assert.ok(await p.locator('#infoPanel .tagName, #infoPanel .tagRemove, #infoPanel #tagAdd').evaluateAll(list=>list.every(el=>el.getBoundingClientRect().height>=44)),'Android 标签芯片触控高度');
    await p.locator('#infoPanel .tagName[data-tag="风景"]').tap();
    await p.waitForFunction(()=>document.getElementById('infoPanel').hidden&&document.querySelectorAll('#tiles .tile').length===2);
    assert.equal(await p.locator('#tagFilter').inputValue(),'风景');
    assert.ok(await p.locator('#touchFilter').evaluate(el=>el.classList.contains('on')),'标签筛选生效时筛选按钮高亮');
    await tap('#touchFilter');
    assert.ok(await p.locator('#touchSheet #tagFilter').isVisible(),'筛选与排序弹层包含标签下拉');
    assert.equal(await p.locator('#touchSheet #tagFilter').inputValue(),'风景');
    const sheetLabels=await p.locator('#touchSheet #tagFilter option').allInnerTexts();
    assert.ok(sheetLabels.includes('全部标签')&&sheetLabels.includes('旅行 · 1 张'));
    await p.selectOption('#touchSheet #tagFilter','');
    await p.waitForFunction(()=>document.querySelectorAll('#tiles .tile').length===6);
    assert.ok(!await p.locator('#touchFilter').evaluate(el=>el.classList.contains('on')));
    await tap('#closeSheet');
    await p.waitForFunction(()=>!document.getElementById('touchSheet').open);
    // Offline entries and mixed selections reject the whole batch.
    const offlinePhotos=[
      {...tagSamples[0],tags:['离线'],offline:true,system:true},
      {...tagSamples[1],tags:['旅行'],system:true},
      {...tagSamples[2],tags:['离线','旅行'],offline:true,system:true}
    ];
    await p.evaluate(photos=>publish('full',photos,[{root:'tree',path:'照片',recursive:true}]),offlinePhotos);
    await p.waitForFunction(()=>document.querySelectorAll('#tiles .tile').length===3);
    await p.waitForFunction(()=>document.getElementById('tagCurrent').getAttribute('aria-disabled')==='true');
    await tagBtn.tap({force:true});
    await p.waitForFunction(()=>document.getElementById('toast').textContent.includes('全部离线'));
    assert.ok(!await p.evaluate(()=>document.getElementById('tagDialog').open));
    await p.evaluate(()=>{sent.length=0});
    await longPress('#tiles .tile[data-id="x1"]');
    await p.locator('#tiles .tile[data-id="x2"]').tap();
    await p.waitForFunction(()=>document.getElementById('touchCount').textContent==='已选 2 张');
    assert.equal(await tagBtn.getAttribute('aria-disabled'),'false');
    await tagBtn.tap();await p.locator('#tagDialog[open]').waitFor();
    await tagRow('旅行').tap();
    await p.waitForFunction(()=>document.querySelector('#tagDialog #toast')?.textContent.includes('选区中有离线照片'));
    assert.ok(!await p.evaluate(()=>sent.some(m=>m.action==='edit')),'离线混选整批拒绝');
    assert.equal(await tagRow('旅行').getAttribute('aria-selected'),'true');
    assert.equal(await p.locator('#tagDialog #toast #undo').count(),0);
    assert.ok(await back());await p.waitForFunction(()=>!document.getElementById('tagDialog').open);
    await tap('#touchMulti');
    // A failed write closes the tag dialog, rolls the photo back and shows the existing error dialog.
    await p.locator('#tiles .tile[data-id="x1"]').tap();
    await p.evaluate(()=>{
      sent.length=0;
      window.editFailure=[{...window.samples[1],tags:['旅行'],system:true}];
    });
    await tagBtn.tap();await p.locator('#tagDialog[open]').waitFor();
    await p.locator('#tagInput').fill('新标签');
    await p.locator('#tagInput').press('Enter');
    await p.waitForFunction(()=>!document.getElementById('tagDialog').open);
    await p.locator('#modal[open]').waitFor();
    assert.ok((await p.locator('#modal').innerText()).includes('操作未完成'));
    assert.ok((await p.locator('#modal').innerText()).includes('模拟写入失败'));
    editMsg=await p.evaluate(()=>sent.find(m=>m.action==='edit'));
    assert.deepEqual(Object.keys(editMsg).sort(),['action','editId','id','tags','version']);
    assert.deepEqual(editMsg.tags,['旅行','新标签']);
    assert.ok(await back());await p.waitForFunction(()=>!document.getElementById('modal').open);
    assert.ok(await p.locator('.tile[data-id="x1"]').getAttribute('title').then(t=>t.includes('标签：旅行')&&!t.includes('新标签')));
    assert.ok(await p.locator('.tile').evaluateAll(list=>list.every(t=>!t.title.includes('新标签'))));
    console.log('PASS Android tag sheet, multi-select, suggestions, undo, filter sheet, offline rejection and rollback');

    assert.deepEqual(errors,[]);
    console.log('PASS Android touch, bridge, swipe, selection, filters, recycle cancellation, settings and frame queue');
  }finally{await browser.close()}
})().catch(e=>{console.error(e);process.exitCode=1});
