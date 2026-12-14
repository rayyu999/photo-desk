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
      const file=name.includes('/')?path.resolve(__dirname,'../../design/photos/p00.jpg'):path.join(process.argv[2],name);
      return route.fulfill({path:file});
    });
    await p.goto('https://photodesk.invalid/');
    const connect=()=>p.evaluate(()=>{
      const channel=new MessageChannel();
      window.sent=[];
      const reply=(type,data)=>channel.port1.postMessage(JSON.stringify({type,data}));
      window.cloud=data=>reply('baidu',data);
      window.publish=(access,photos=[],folders=[])=>reply('library',{albumAccess:access,photos,folders});
      channel.port1.onmessage=e=>{
        const m=JSON.parse(e.data);window.sent.push(m);
        if(m.action==='ready'){
          const photos=Array.from({length:9},(_,i)=>({id:'x'+i,version:'v'+i,file:i+'.jpg',path:'照片/'+i+'.jpg',
            bytes:1200,root:'tree',directory:'照片',info:{date:'2026.01.01 00:00:00',width:640,height:480},stars:i%6}));
          window.samples=photos;
          publish('none');
        }else if(m.action==='edit')reply('editResult',{editId:m.editId});
        else if(m.action==='checkUpdate')reply('updateResult',{state:'noAndroid'});
      };
      window.postMessage('PhotoDesk',location.origin,[channel.port2]);
    });
    await connect();
    const tap=sel=>p.locator(sel).tap(), back=()=>p.evaluate(()=>window.photoDeskBack());
    const tile='#tiles .tile', visible=s=>p.locator(s).isVisible();
    const image=file=>p.screenshot({path:path.join(process.argv[2],'..',file+'.png')});
    await p.locator('#openAlbum').waitFor();
    assert.equal(await p.locator('#title').innerText(),'系统相册');
    assert.ok(await visible('#startImport'));
    assert.ok(!await p.evaluate(()=>sent.some(m=>m.action==='albumAccess')));
    await image('permission');
    await tap('#menu');await tap('#baiduEntry');
    assert.match(await p.locator('#baiduDialog').innerText(),/尚未配置/);
    assert.equal(await p.locator('#baiduLogin').count(),0);
    assert.ok(!await p.evaluate(()=>sent.some(m=>m.action.startsWith('baidu'))));
    await tap('#baiduImport');
    await p.waitForFunction(()=>sent.some(m=>m.action==='choose'));
    await p.evaluate(()=>{sent.length=0;cloud({status:'idle'})});
    await tap('#menu');await tap('#baiduEntry');await tap('#baiduLogin');
    await p.waitForFunction(()=>sent.some(m=>m.action==='baiduLogin'));
    await p.evaluate(()=>cloud({status:'pending'}));
    await tap('#baiduCancel');
    await p.waitForFunction(()=>sent.some(m=>m.action==='baiduCancel'));
    await p.evaluate(()=>cloud({status:'connected',dirs:['/假期 & <img>'],path:''}));
    assert.equal(await p.locator('.baiduFolders span').innerText(),'/假期 & <img>');
    assert.equal(await p.locator('.baiduFolders img').count(),0);
    await tap('.baiduFolders button');
    await p.waitForFunction(()=>sent.some(m=>m.action==='baiduList'&&m.path==='/假期 & <img>'));
    await p.evaluate(()=>cloud({status:'connected',dirs:['/假期 & <img>/子目录'],path:'/假期 & <img>',count:1}));
    await tap('#baiduSelect');
    await p.waitForFunction(()=>sent.some(m=>m.action==='baiduSelect'&&m.path==='/假期 & <img>'));
    await p.evaluate(()=>{
      const path='百度网盘\\假期 & <img>';
      publish('none',[{...samples[0],id:'baidu-test',file:'test.jpg',root:path,cloud:true,
        path:path+'\\test.jpg',directory:path,info:{date:'2026.01.01 00:00:00'}}],[{root:path,path,cloud:true}]);
      cloud({status:'connected',dirs:[],path:'/假期 & <img>',count:1,opened:path});
    });
    await p.locator('[data-id="baidu-test"]').first().waitFor();
    assert.ok(await visible('#cloudReadOnly')&&!await visible('#mark'));
    await tap('[data-rate="4"]');
    await p.waitForFunction(()=>sent.some(m=>m.action==='edit'&&m.id==='baidu-test'&&m.stars===4));
    await tap('#tiles [data-id="baidu-test"]');
    await p.keyboard.press('Delete');
    assert.ok(!await p.evaluate(()=>sent.some(m=>m.action==='recycle')));
    await tap('#infoButton');
    assert.match(await p.locator('#infoPanel').innerText(),/百度网盘 · 只读/);
    assert.doesNotMatch(await p.locator('#infoPanel').innerText(),/undefined/);
    await back();await back();
    await tap('#menu');await tap('#frameEntry');await tap('#frameLibrary');
    await p.locator('#frameGrid button').first().tap();await tap('#frameConfirm');
    await p.waitForFunction(()=>!document.getElementById('frameExport').disabled);
    await tap('#frameBack');await tap('#menu');await tap('#baiduEntry');
    await tap('.baiduFolders button');
    await p.evaluate(()=>cloud({status:'connected',dirs:['/假期 & <img>'],path:''}));
    await tap('#baiduDisconnect');await tap('#baiduKeep');
    assert.ok(!await p.evaluate(()=>sent.some(m=>m.action==='baiduDisconnect')));
    await tap('#baiduDisconnect');await tap('#baiduConfirm');
    await p.waitForFunction(()=>sent.some(m=>m.action==='baiduDisconnect'));
    await p.evaluate(()=>{publish('none');cloud({status:'idle'});sent.length=0});
    await p.waitForFunction(()=>document.getElementById('frameExport').disabled&&!document.querySelector('[data-id=baidu-test]'));
    await tap('#menu');await tap('#systemAlbum');
    console.log('PASS Baidu disabled, cancel, safe directory names, read-only rating, disconnect and queue cleanup');
    await tap('#openAlbum');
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
    await tap('#menu');await tap('#frameEntry');await tap('#frameLibrary');
    await p.locator('#frameGrid button').first().tap();await tap('#frameConfirm');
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
    await p.selectOption('#ratingFilter','below3');await tap('#closeSheet');
    assert.ok(await visible('#clearFilter'));
    await tap('#clearFilter');
    await tap('#menu');await tap('#settings');await tap('#checkUpdate');
    await p.waitForFunction(()=>document.getElementById('updateStatus').textContent.includes('Android'));
    assert.ok(await back());
    await tap('#menu');await tap('#frameEntry');await tap('#frameLibrary');
    await p.locator('#frameGrid button').first().tap();await tap('#frameConfirm');
    await p.waitForFunction(()=>!document.getElementById('frameExport').disabled&&!document.getElementById('frameCanvas').hidden);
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
      await p.locator('#openAlbum').waitFor();
      await tap('#menu');await tap('#frameEntry');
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
    await reopenFrames();
    await tap('#frameReset');await reopenFrames();
    assert.equal(await p.locator('#frameMargin').inputValue(),'6');
    assert.equal(await p.locator('#frameBorder').inputValue(),'0');
    assert.equal(await p.locator('#frameSize [aria-pressed=true]').textContent(),'2048');
    assert.equal(await p.locator('#frameFormat [aria-pressed=true]').textContent(),'JPEG');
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
    assert.deepEqual(errors,[]);
    console.log('PASS Android touch, bridge, swipe, selection, filters, recycle cancellation, settings and frame queue');
  }finally{await browser.close()}
})().catch(e=>{console.error(e);process.exitCode=1});
