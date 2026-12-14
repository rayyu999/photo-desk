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
    await p.evaluate(()=>{
      const channel=new MessageChannel();
      window.sent=[];
      const reply=(type,data)=>channel.port1.postMessage(JSON.stringify({type,data}));
      channel.port1.onmessage=e=>{
        const m=JSON.parse(e.data);window.sent.push(m);
        if(m.action==='ready'){
          const photos=Array.from({length:9},(_,i)=>({id:'x'+i,version:'v'+i,file:i+'.jpg',path:'照片/'+i+'.jpg',
            bytes:1200,root:'tree',directory:'照片',info:{date:'2026.01.01 00:00:00',width:640,height:480},stars:i%6}));
          reply('library',{folders:[{root:'tree',path:'照片',recursive:true}],photos});
        }else if(m.action==='edit')reply('editResult',{editId:m.editId});
        else if(m.action==='checkUpdate')reply('updateResult',{state:'noAndroid'});
      };
      window.postMessage('PhotoDesk',location.origin,[channel.port2]);
    });
    const tap=sel=>p.locator(sel).tap(), back=()=>p.evaluate(()=>window.photoDeskBack());
    const tile='#tiles .tile', visible=s=>p.locator(s).isVisible();
    const image=file=>p.screenshot({path:path.join(process.argv[2],'..',file+'.png')});
    await p.locator(tile).first().waitFor();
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
    for(const [type,x] of [['touchStart',290],['touchMove',100],['touchEnd',0]])
      await cdp.send('Input.dispatchTouchEvent',{type,touchPoints:x?[{x,y:280}]:[]});
    await p.waitForFunction(()=>document.querySelector('#pos').textContent.startsWith('2 /'));
    await tap('[data-rate="5"]');
    assert.ok(await visible('#rating button[data-rate="5"].lit'));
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
    await tap('#frameExport');
    await p.waitForFunction(()=>sent.some(m=>m.action==='exportFrames'&&m.items.length===1));
    assert.deepEqual(errors,[]);
    console.log('PASS Android touch, bridge, swipe, selection, filters, recycle cancellation, settings and frame queue');
  }finally{await browser.close()}
})().catch(e=>{console.error(e);process.exitCode=1});
