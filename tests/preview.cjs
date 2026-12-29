const {chromium}=require('playwright'), assert=require('node:assert/strict'),fs=require('node:fs'), path=require('node:path');
(async()=>{
const output=fs.mkdtempSync(path.join(require('node:os').tmpdir(),'photo-desk-preview-'));
console.log('Test screenshots',output);
const browser=await chromium.launch({channel:'chrome',headless:true});
try{
 const p=await browser.newPage({viewport:{width:1440,height:930}});
 p.setDefaultTimeout(5000);
 const err=[];p.on('pageerror',e=>{console.log('browser error', e.message);err.push(e.message)});
 p.on('requestfailed',req=>console.log('failed',req.url().split('?')[0],req.failure().errorText));
 const url=require('node:url').pathToFileURL(path.resolve(__dirname,'../design/index.html')).href;
 await p.goto(url,{waitUntil:'networkidle',timeout:16000});
 const count=s=>p.locator(s).count(), txt=s=>p.locator(s).innerText(),key=k=>p.keyboard.press(k), click=s=>p.locator(s).click(), snap=s=>p.screenshot({animations:'disabled',path:path.join(output,s+'.png')});
 await snap('grid');
 const checkMono=async()=> {
   const colors=await p.evaluate(()=>[...new Set([...document.querySelectorAll('body *')].flatMap(el=>{
     const st=getComputedStyle(el);
     return ['color','backgroundColor','borderTopColor','outlineColor','boxShadow','fill','stroke','accentColor','backgroundImage'].flatMap(field=>st[field].match(/rgba?\([^)]+\)/g)||[]);
   }))].filter(str=>{const [r,g,b]=str.match(/\d+/g);return r!==g||g!==b}));
   assert.deepEqual(colors,[]);
 };
 await checkMono();
 await p.mouse.move(2,2);
 for (const width of [1540,1280,1221,1061,1040,835,750,615,500,390,360,320,1440]) {
  await p.setViewportSize({width,height:width===1440?930:820});
  await p.evaluate(()=>new Promise(r=>requestAnimationFrame(()=>requestAnimationFrame(r))));
  const layout=await p.evaluate(()=>({
    columns:getComputedStyle(document.querySelector('#tiles')).gridTemplateColumns.split(' ').length,
    clipped:[...document.querySelectorAll('aside,.libraryStatus,.libraryStatus span,nav button,nav summary,#import,header,h1,.tools,main,#work,footer,.file,.action,.caption>span:first-child')].filter(el=>el.clientWidth&&el.scrollWidth>el.clientWidth+1).map(el=>el.className||el.tagName),
    start:document.querySelector('#tiles').getBoundingClientRect().top
  }));
  console.log(width,layout);assert.deepEqual(layout.clipped,[]);
  if ([1061,1280,615,390].includes(width))await snap('studio-'+width);
 }
 const zoom=async value=>p.locator('#size').evaluate((slider,value)=>{
   slider.value=value;
   slider.dispatchEvent(new Event('input',{bubbles:true}));
   return getComputedStyle(document.querySelector('#tiles')).gridTemplateColumns.split(' ').length;
 },value);
 assert.equal(await zoom(43),4);
 assert.equal(await zoom(100),3);
 assert.equal(await zoom(125),2,'新增双列缩略图');
 assert.equal(await zoom(150),2,'最大档每行两张');
 assert.equal(await p.locator('#size').getAttribute('aria-valuetext'),'每行 2 张');
 assert.equal(await p.locator('#size').evaluate(el=>el.style.getPropertyValue('--fill')),'100%');
 for(const width of [320,390,615,750,1280,1920,2560,1440]){
   await p.setViewportSize({width,height:930});
   const columns=await p.evaluate(()=>{
     const slider=document.querySelector('#size'),tiles=document.querySelector('#tiles');
     return Array.from({length:31},(_,i)=>{
       slider.value=i*5;slider.dispatchEvent(new Event('input'));
       return getComputedStyle(tiles).gridTemplateColumns.split(' ').length;
     });
   });
   assert.ok(columns.every((n,i)=>i===0||n<=columns[i-1]),'缩略图逐档放大 '+width);
   assert.equal(columns.at(-1),width===320?1:2,'仅在放不下两列时切换为单列 '+width);
 }
 await zoom(43);
 const theme=await p.evaluate(()=>{
  const rgb=(q,k)=>getComputedStyle(document.querySelector(q))[k];
  const lum=c=>c.match(/\d+/g).slice(0,3).map(n=>n/255).map(n=>n<=.04045?n/12.92:((n+.055)/1.055)**2.4).reduce((s,n,i)=>s+n*[.2126,.7152,.0722][i],0);
  function contrast(sel,back,key='color'){
   const a=lum(rgb(sel,key)),b=lum(rgb(back,'backgroundColor'));
   return Math.round((Math.max(a,b)+.05)/(Math.min(a,b)+.05)*100)/100;
  }
  const textRatios=[['.caption','body'],['#amount','#amount'],['#demo','aside'],['#folders summary','aside'],['#settings','aside'],['nav button.active','nav button.active'],['#import','aside'],['#advance','footer']].map(([sel,b])=>[sel,contrast(sel,b)]);
  return {canvas:rgb('body','backgroundColor'),scheme:rgb('body','colorScheme'),sidebar:rgb('aside','backgroundColor'),textRatios,star:contrast('.selected .mini svg','.tile.selected','fill'),selected:contrast('.check','.tile.selected','backgroundColor')};
 });
 console.log(theme);
 assert.equal(theme.scheme,'light'); assert.ok(theme.textRatios.every(([,r])=>r>=4.5));
 assert.ok(theme.star>=3&&theme.selected>=3);
 assert.equal(theme.sidebar,'rgb(255, 255, 255)');
 await p.setViewportSize({width:1440,height:715});
 await p.locator('aside').screenshot({path:path.join(output,'sidebar.png'),animations:'disabled'});
 await p.setViewportSize({width:1440,height:930});
 await p.locator('#folders summary').focus();
 await key('Space');assert.equal(await p.locator('#folderList').isVisible(),false);
 await click('[data-view="good"]');assert.equal(await p.locator('#folderList').isVisible(),false);
 await click('#folders summary');await click('[data-view="d1"]');assert.equal(await count('.tile'),4);
 await click('#fold');assert.equal(await p.locator('aside').isVisible(),false);
 await snap('wide');
 await click('#menu');assert.equal(await p.locator('aside').isVisible(),true);assert.equal(await txt('#title'),'海岸线');
 await click('[data-view="all"]');
 await key('Control+i');assert.equal(await p.locator('#modal').isVisible(),true);await key('Escape');
 await p.setViewportSize({width:750,height:830});
 await click('#menu'); await snap('drawer');await click('#fold');assert.equal(await p.locator('aside').isVisible(),false);
 await click('#menu');await key('Escape');assert.equal(await p.locator('aside').isVisible(),false);
 await p.setViewportSize({width:1440,height:930});
 assert.equal(await p.locator('#libraryCover').evaluate(img=>img.naturalWidth>0),true);
 assert.equal(await count('#keys'),0);
 await key('?');assert.equal(await txt('#shortcutsTitle'),'选片快捷键');
 assert.equal(await p.evaluate(()=>document.activeElement.id),'shortcutsTitle');
 assert.equal(await count('#shortcutList kbd'),16);await key('Escape');
 await click('#settings');assert.ok(await p.locator('#settingsDialog').isVisible());
 assert.equal(await txt('#shortcutsTitle'),'选片快捷键');await click('#closeSettings');
 await click('#demo');await click('#cancel');
 await click('#infoButton'); await snap('info-light');await checkMono(); await click('#infoButton');
 await click('#import'); await snap('import-light');await checkMono(); await click('#cancel');

 await click('#tiles .selected');console.log('Page',await p.title(),await count('.tile'));
 assert.equal(await count('.tile'),24);
 const filter=value=>p.selectOption('#ratingFilter',value);
 // Open the actual popup. selectOption alone skips its layout and keyboard handling.
 const openPicker=async (id,shot)=>{
   await click(id);
   assert.ok(await p.locator(id).evaluate(el=>el.matches(':open')&&getComputedStyle(el).outlineStyle==='none'),
     '展开时控件不应有双层黑框 '+id);
   await snap(shot);
   const rows=await p.locator(id+' :is(legend,option)').evaluateAll(list=>list.map(item=>{
     const r=item.getBoundingClientRect(),range=document.createRange();
     range.selectNodeContents(item);
     const t=range.getBoundingClientRect();
     return {x:t.left,rightGap:r.right-t.right,left:r.left,right:r.right,width:r.width};
   }));
   assert.ok(rows.every(r=>r.width>=160&&r.left>=8&&r.right<=p.viewportSize().width-8&&r.rightGap>24),
     '菜单行留足两侧空间 '+id);
   assert.ok(rows.every(r=>Math.abs(r.x-rows[0].x)<1),'菜单选项和分组标题左对齐 '+id);
   assert.ok(await p.locator(id+' option:checked').evaluate(el=>
     getComputedStyle(el).backgroundColor==='rgb(240, 240, 240)'),'菜单用浅色标出当前项 '+id);
 };
 await openPicker('#ratingFilter','rating-menu');
 await click('#ratingFilter option[value="only3"]');
 assert.equal(await count('.tile'),5);
 await key('Space');assert.ok(await p.locator('#bigView').isVisible());
 await openPicker('#ratingFilter','rating-menu-lightbox');
 await key('Delete');await key('5');
 assert.equal(await count('.tile'),5,'展开菜单时不触发照片快捷键');
 await key('ArrowDown');await key('Escape');
 assert.equal(await p.locator('#ratingFilter').inputValue(),'only3');
 assert.ok(await p.locator('#bigView').isVisible(),'收起菜单时保留大图');
 await key('Alt+ArrowDown');await key('Home');await key('Enter');
 assert.equal(await count('.tile'),24);
 await key('Escape');
 await p.setViewportSize({width:320,height:380});
 await openPicker('#sortBy','sort-menu-small');
 await click('#title');
 assert.equal(await count('#sortBy:open'),0,'点击外部收起菜单');
 await openPicker('#ratingFilter','rating-menu-small');
 await key('End');
 const lastRating=p.locator('#ratingFilter option').last();
 assert.equal(await lastRating.textContent(),'低于五星');
 assert.ok(await lastRating.evaluate(el=>el.getBoundingClientRect().bottom<=innerHeight),
   '短窗口可滚动到最后一项');
 await key('Enter');assert.equal(await count('.tile'),11);
 await p.setViewportSize({width:1440,height:930});
 await filter('-1');
 // The samples start with no active one-star photos. Give the first photo one star.
 await key('1');
 for(const [limit,size] of [[2,1],[3,2],[4,7],[5,11]]){
   await filter('below'+limit);
   const ratings=await p.locator('.tile').evaluateAll(tiles=>tiles.map(t=>t.querySelectorAll('.mini .on').length));
   assert.equal(ratings.length,size,'低于 '+limit+' 星');
   assert.ok(ratings.every(stars=>stars>0&&stars<limit),'排除未评和边界星级');
 }
 await key('Space');await filter('below3');
 assert.equal(await count('#strip button'),2);
 await key('Control+a');await key('3');
 assert.ok(await p.locator('#clearFilter').isVisible(),'批量升至三星后离开低于三星的结果');
 await key('Control+z');
 assert.equal(await p.locator('#ratingFilter').inputValue(),'below3');
 assert.equal(await count('#strip .selected'),2);
 await key('Control+z');assert.equal(await count('.tile'),24);
 assert.equal(await count('#ratingFilter option[value="only3"]'),1);
 await filter('only3');
 assert.equal(await count('.tile'),5);
 assert.ok(await p.locator('.tile').evaluateAll(tiles=>tiles.every(t=>t.querySelectorAll('.mini .on').length===3)));
 await key('Space');await filter('4');assert.ok(await p.locator('#bigView').isVisible());
 assert.equal(await count('.tile'),10);
 await key('Escape');await filter('1');assert.equal(await count('.tile'),16);
 await filter('-1');
 const choose=(n,modifiers=[])=>p.locator('#tiles .tile').nth(n).click({modifiers});
 // Framing has its own gallery picker, shortcuts and temporary list.
 assert.ok(await p.locator('#frameCurrent').isHidden());
 await choose(0);await choose(1,['Control']);await key('Space');
 const focused=await txt('#name');
 await click('#frameCurrent');
 assert.equal(await txt('#frameName'),focused);
 assert.equal(await count('#frameStrip button'),1);
 await click('#frameBack');
 assert.equal(await count('#strip .selected'),2);
 assert.equal(await p.locator('#frameCurrent').getAttribute('aria-pressed'),'true');
 await click('#frameCurrent');
 assert.equal(await count('#frameStrip button'),1);
 await click('#frameClear');await click('#frameBack');
 await click('#frameEntry');
 assert.equal(await p.locator('#galleryPage').isHidden(),true);
 assert.equal(await p.locator('#frameEmpty').isVisible(),true);
 await snap('frames-empty');
 await key('?');
 assert.equal(await txt('#shortcutsTitle'),'相框快捷键');
 assert.equal(await count('#shortcutList kbd'),3);
 assert.ok((await txt('#shortcutList')).includes('添加图片'));
 await key('Escape');
 assert.ok(await p.locator('#framePage').isVisible());
 await click('#frameLibrary');
 assert.equal(await count('#frameGrid button'),24);
 await p.locator('#frameQuery').fill('DSC_842');
 assert.equal(await count('#frameGrid button'),3);
 await p.locator('#frameGrid button').first().click();
 await p.locator('#frameQuery').fill('');
 await p.locator('#frameRating').selectOption('5');
 assert.ok(await count('#frameGrid button')>0);
 await p.locator('#frameGrid button').first().click();
 await click('#frameConfirm');
 await p.waitForSelector('#frameCanvas',{state:'visible'});
 assert.equal(await count('#frameStrip button'),2);
 await click('#frameFiles');
 assert.equal(await count('#frameStrip button'),6);
 await click('#frameFiles');
 assert.equal(await count('#frameStrip button'),6,'同一图片不重复添加');
 await p.locator('#frameStrip button').first().click();
 await p.waitForSelector('#frameCanvas',{state:'visible'});
 await p.locator('#frameBorder').fill('16');
 await p.locator('#frameMargin').fill('8');
 assert.equal(await txt('#frameMarginText'),'8% · 164 px');
 await click('#frameSize [data-value="0"]');
 assert.equal(await txt('#frameDimensions'),'1466 × 1466 px');
 assert.equal(await txt('#frameMarginText'),'8% · 117 px');
 assert.match(await txt('#framePhotoPixels'),/1200 × 800 px.*原尺寸/);
 assert.equal(await p.locator('#frameQuality').inputValue(),'100');
 await p.locator('#frameQuality').fill('96');
 assert.equal(await txt('#frameQualityText'),'96');
 await click('#frameBackground [data-value=black]');
 assert.equal(await txt('#frameDimensions'),'1428 × 1428 px','黑底不计隐藏的黑边');
 await click('#frameBackground [data-value=white]');
 assert.equal(await txt('#frameDimensions'),'1466 × 1466 px');
 await click('#frameSize [data-value="2048"]');
 assert.equal(await p.locator('#frameQuality').inputValue(),'95');
 await click('#frameSize [data-value="0"]');
 assert.equal(await p.locator('#frameQuality').inputValue(),'96');
 await click('#frameFormat [data-value=png]');
 assert.ok(await p.locator('#frameQuality').isHidden());
 await snap('frames');await checkMono();
 await click('#frameBorderAt [data-value=canvas]');
 assert.equal(await p.locator('#frameBorderAt [data-value=canvas]').getAttribute('aria-pressed'),'true');
 await key('ArrowRight');assert.equal(await txt('#framePosition'),'2 / 6');
 await key('Delete');await key('1');await key('Control+z');
 assert.equal(await count('#frameStrip button'),6);
 await click('#frameBackground [data-value=black]');
 assert.equal(await p.locator('#frameStroke').isHidden(),true);
 await click('#frameSize [data-value="4096"]');
 assert.equal(await txt('#frameDimensions'),'4096 × 4096 px');
 await click('#frameReset');
 assert.equal(await txt('#frameBorderText'),'无');
 await click('#frameRemove');assert.equal(await count('#frameStrip button'),5);
 await click('#frameDestination');await click('#framePinned');
 assert.equal(await txt('#frameFolderMode'),'固定默认');
 await click('#frameDestination');await click('#frameOnce');
 assert.equal(await txt('#frameFolderMode'),'仅本次另选');
 await click('#frameOne');assert.equal(await txt('#frameStatusTitle'),'已模拟导出 1 张');await click('#frameFinish');
 assert.equal(await txt('#frameFolderMode'),'固定默认');
 await click('#frameDestination');await click('#frameLast');
 assert.equal(await txt('#frameFolderName'),'示例图片 / 导出');
 await click('#frameDestination');await key('Escape');
 assert.ok(await p.locator('#framePage').isVisible());
 await click('#frameExport');assert.equal(await txt('#frameStatusTitle'),'已模拟导出 5 张');await click('#frameFinish');
 for(const [width,height] of [[1440,930],[1061,720],[821,580],[700,500],[560,462],[390,812],[320,600]]){
   await p.setViewportSize({width,height});
   await p.evaluate(()=>new Promise(r=>requestAnimationFrame(()=>requestAnimationFrame(r))));
   assert.ok(await p.evaluate(()=>{
     const paper=document.querySelector('.framePaper').getBoundingClientRect();
     return paper.width>110&&Math.abs(paper.width-paper.height)<1&&
       ['#framePage','.frameHead','#frameSources','.framePanel','#frameSize','#frameSize [data-value="0"]',
         '#frameQuality','#frameExport','#frameBack'].every(s=>{
         const el=document.querySelector(s),r=el.getBoundingClientRect();
         return r.width>0&&r.left>=0&&r.right<=innerWidth+1&&el.scrollWidth<=el.clientWidth+1;
       });
   }), '方形画布和控件适配 '+width);
   if(width===560||width===390)await snap('frames-'+width);
   if(width===320||width===560){
     await click('#frameDestination');
     assert.ok(await p.locator('#frameFolderDialog').evaluate(el=>el.scrollWidth<=el.clientWidth+1));
     await click('#frameFolderClose');
     await click('#frameLibrary');
     assert.ok(await p.locator('#framePicker').evaluate(el=>el.scrollWidth<=el.clientWidth+1),'相框选择器宽度 '+width);
     await click('#frameCancel');
   }
 }
 await p.setViewportSize({width:1440,height:930});
 await key('Escape');
 assert.equal(await p.locator('#bigView').isVisible(),true);
 assert.equal(await count('#strip .selected'),2,'保留选片状态');
 await click('#frameEntry');
 assert.equal(await count('#frameStrip button'),5);
 await click('#frameClear');assert.equal(await count('#frameStrip button'),0);
 assert.ok(await p.locator('#frameExport').isDisabled());
 await click('#frameBack');
 await key('Escape');await key('Escape');
 assert.equal(await count('.tile'),24);
 await choose(0);await choose(2,['Control']);assert.equal(await count('.tile.selected'),2);
 assert.equal(await count('#rating .lit'),0);
 await click('#rating [data-rate="4"]');assert.equal(await count('.selected .mini .on'),8);
 await key('Control+z');assert.equal(await count('.selected .mini .on'),4);
 await choose(0);await choose(3,['Shift']);assert.equal(await count('.tile.selected'),4);
 await key('Delete');
 assert.equal(await p.locator('#modal').isVisible(),true,'多选仅弹一次清单确认');
 assert.equal(await count('.reviewItem'),4,'清单包含全部选中照片');
 await snap('review');await checkMono();
 assert.equal(await p.evaluate(()=>document.activeElement.id),'cancel','默认焦点在取消');
 await click('#accept');assert.equal(await count('.tile'),20);
 assert.equal(await count('.tile.current'),1,'回收后显示下一张');
 await key('Control+z');
 assert.equal(await count('.tile.selected'),4,'撤销恢复选区');
 assert.equal(await count('.tile.selected .mini .on'),12,'撤销保留照片星级');
 assert.equal(await p.locator('#ratingFilter').inputValue(),'-1','撤销保留筛选');
 for(const width of [1440,1061,820,560,390,320]){
   await p.setViewportSize({width,height:820});
   assert.ok(await p.evaluate(()=>{
     const visible=selector=>{
       const el=document.querySelector(selector),r=el.getBoundingClientRect();
       return r.width>0&&r.left>=0&&r.right<=innerWidth+1&&el.scrollWidth<=el.clientWidth+1;
     };
     return ['#selectionCount','#cancelSelection','#controls','#ratingFilter','#mark'].every(visible);
   }), '多选控件被裁剪 '+width);
 }
 await p.setViewportSize({width:1440,height:930});
 await key('Escape');assert.equal(await count('.tile.selected'),1);
 await choose(0);await choose(1,['Control']);await choose(0,['Control']);
 assert.equal(await count('.tile.selected'),1);
 assert.equal(await txt('#name'),'DSC_8423.JPG');
 await key('Shift+ArrowRight');assert.equal(await count('.tile.selected'),2);
 await click('#cancelSelection');assert.equal(await count('.tile.selected'),1);
 await p.locator('.tile').nth(0).hover();
 await p.locator('.tile').nth(0).locator('.check').click();
 assert.equal(await count('.tile.selected'),2);
 await key('Space');assert.equal(await count('#strip .selected'),2);
 await p.locator('#strip button').nth(2).click({modifiers:['Control']});
 assert.equal(await count('#strip .selected'),1);
 await key('Escape');
 await click('[data-view="d1"]');await filter('below4');
 assert.equal(await count('.tile'),1,'低于四星只筛选当前文件夹');
 await filter('only1');await click('#clearFilter');
 assert.equal(await txt('#title'),'海岸线');assert.equal(await count('.tile'),4);
 await filter('1');await key('Control+a');await key('0');
 assert.equal(await count('.tile'),0);await key('Control+z');assert.equal(await count('.tile'),3);
 await click('[data-view="all"]');
 assert.equal(await p.locator('#tiles img').evaluateAll(img=>img.filter(im=>im.naturalWidth>0).length),24);
 await key('5');assert.equal(await count('#rating .lit'),5);
 assert.equal(await count('#tiles .selected .mini .on'),5);
 assert.equal(await count('#strip .selected .dots .on'),5);
 await key('ArrowRight');assert.equal(await txt('#name'),'DSC_8423.JPG');
 await key('Space');await snap('big');await checkMono();assert.equal(await p.locator('#bigView').isVisible(),true);
 await click('#infoButton');
 await p.setViewportSize({width:1061,height:820});
 assert.ok(await p.evaluate(()=>{
   const hint=document.querySelector('#hint').getBoundingClientRect();
   return hint.right<=document.querySelector('#pos').getBoundingClientRect().left;
 }), '大图按键提示遮住了照片序号');
 await p.setViewportSize({width:1440,height:930});
 await click('#infoButton');
 await key('Delete');assert.equal(await count('.tile'),23);
 assert.equal(await txt('#name'),'DSC_8420.JPG','单张回收后选中下一张');
 assert.equal(await p.locator('#modal').isVisible(),false,'单张 Delete 直接移入回收站');
 assert.ok(await p.evaluate(()=>document.querySelector('#toast').getBoundingClientRect().bottom<=document.querySelector('#strip').getBoundingClientRect().top),'撤销提示遮住了胶片条');
 await click('#undo');assert.equal(await count('.tile'),24,'提示条撤销最近一批');
 assert.equal(await txt('#name'),'DSC_8423.JPG','撤销回到原图');
 await key('Escape');await choose(23);await click('#mark');
 assert.equal(await txt('#name'),'DSC_8360.JPG','回收最后一张后选中前一张');
 await key('Control+z');assert.equal(await txt('#name'),'DSC_8357.JPG');
 await click('[data-view="none"]');const un=await count('.tile');
 await click('#advance');await key('3');assert.equal(await count('.tile'),un-1);
 await click('#import');await click('#accept');assert.equal(await count('.tile'),4);
 await click('#import');await click('#accept');assert.equal(await count('.tile'),4);
 await click('[data-view="all"]');assert.equal(await count('.tile'),28);
 await key('Delete');await click('[data-view="bin"]');assert.equal(await count('.tile'),3);
 assert.equal(await txt('#review'),'清空回收站');
 assert.equal(await txt('#mark'),'恢复照片');
 assert.equal(await p.locator('#rating').isHidden(),true,'回收站禁用评分');
 assert.equal(await p.locator('#purge').isVisible(),true);
 for(const width of [820,560,390,320]){
   await p.setViewportSize({width,height:820});
   assert.ok(await p.evaluate(()=>['#mark','#purge','#review'].every(selector=>{
     const el=document.querySelector(selector),r=el.getBoundingClientRect();
     return r.width>0&&r.left>=0&&r.right<=innerWidth+1&&el.scrollWidth<=el.clientWidth+1;
   })), '回收站控件被裁剪 '+width);
 }
 await p.setViewportSize({width:1440,height:930});
 await key('Delete');assert.equal(await count('.tile'),3,'回收站禁用 Delete');
 await click('#review');assert.equal(await count('.reviewItem'),3);
 await snap('empty-bin');await checkMono();
 assert.equal(await p.evaluate(()=>document.activeElement.id),'cancel');
 await click('#cancel');
 await click('#mark');assert.equal(await count('.tile'),2,'单张恢复');
 await click('[data-view="all"]');assert.equal(await count('.tile'),28,'恢复后回到图库');
 await click('[data-view="bin"]');assert.equal(await count('.tile'),2);
 await click('#purge');assert.equal(await count('.reviewItem'),1);
 assert.equal(await p.evaluate(()=>document.activeElement.id),'cancel');
 await click('#cancel');
 await click('#purge');await click('#accept');assert.equal(await count('.tile'),1,'单张彻底删除');
 await click('#review');await click('#accept');assert.equal(await count('.tile'),0);
 assert.equal(await p.locator('#empty').isVisible(),true);
 assert.ok((await txt('#empty strong')).includes('回收站是空的'));
 await click('[data-view="all"]');assert.equal(await count('.tile'),28,'清空回收站不影响图库');
 await p.reload({waitUntil:'networkidle'});
 await click('#import');await click('#accept');
 await key('4');assert.equal(await count('#rating .lit'),4,'导入后可直接按数字评分');
 await key('Delete');await key('ArrowRight');await key('Delete');
 await click('[data-view="bin"]');await click('#review');
 assert.equal(await count('.reviewItem'),4);
 assert.equal(await txt('.stats>div:last-child b'),'4','父目录与子目录分别计数');
 assert.equal(await p.evaluate(()=>document.activeElement.id),'cancel');
 await key('Escape');
 await p.reload({waitUntil:'networkidle'});
 // Tags: dialog, suggestions, filter, batch edits, undo, bin and narrow layout.
 await p.setViewportSize({width:1440,height:930});
 {
   const chips=()=>p.locator('#infoPanel .tagName').evaluateAll(list=>list.map(b=>b.textContent));
   const optionKeys=()=>p.locator('#tagFilter option').evaluateAll(list=>list.map(o=>[o.value,o.textContent]));
   const infoOpen=async()=>{if(await p.locator('#infoPanel').isHidden())await click('#infoButton')};
   const row=key=>p.locator('#tagSuggest .tagOpt[data-key="'+key+'"]');
   const tagDialog=()=>p.locator('#tagDialog');
   const submit=async text=>{await p.locator('#tagInput').fill(text);await key('Enter')};
   const multiPick=async(...ns)=>{
     await choose(ns[0]);
     for(const n of ns.slice(1))await p.locator('#tiles .tile').nth(n).evaluate(el=>
       el.dispatchEvent(new MouseEvent('click',{bubbles:true,ctrlKey:true,detail:1})));
   };
   assert.deepEqual(await p.evaluate(()=>({
     fields:[' 旅行 ，旅行、ＡＢＣ;abc\n夜景 ','a'.repeat(33),'  '].map(t=>PhotoTags.parse(t)),
     clean:PhotoTags.clean(' a　 b\u0000c '),
     key:PhotoTags.key('ＡＢＣ'),
     summarize:PhotoTags.summarize([{tags:['Street']},{tags:['street']},{tags:['street']}]),
     tie:PhotoTags.summarize([{tags:['Trip']},{tags:['trip']}])
   })),{
     fields:[{tags:['旅行','ABC','夜景'],error:null},{tags:[],error:'标签不能超过 32 个字'},{tags:[],error:null}],
     clean:'a bc',key:'abc',
     summarize:[{key:'street',name:'street',count:3}],
     tie:[{key:'trip',name:'Trip',count:2}]
   });
   assert.deepEqual(await optionKeys(),[['','全部标签'],['旅行','旅行 · 9 张'],['风景','风景 · 5 张'],['人像','人像 · 5 张'],['街拍','街拍 · 4 张'],['夜景','夜景 · 4 张']]);

   // 1–3: single add, split/dedupe, length and count limits.
   await choose(5);await infoOpen();
   assert.equal(await p.locator('#tagEmpty').isVisible(),true);
   await key('t');assert.equal(await tagDialog().isVisible(),true);
   assert.equal(await txt('#tagTitleText'),'标签');
   assert.equal(await p.evaluate(()=>document.activeElement.id),'tagInput');
   await submit('旅行');
   assert.deepEqual(await chips(),['旅行']);
   assert.ok((await txt('#toast')).includes('已添加标签「旅行」'));
   assert.equal(await count('#toast #undo'),1);
   assert.equal(await count('.tile'),24);
   assert.equal(await tagDialog().isVisible(),true);
   assert.equal(await p.locator('#tagInput').inputValue(),'');
   const tile5Title=await p.locator('.tile[data-id="5"]').getAttribute('title');
   assert.ok(tile5Title.includes('标签：旅行'));
   assert.equal(await p.locator('.tile[data-id="5"]').getAttribute('aria-label'),'DSC_8411.JPG，4 星');
   await key('Delete');assert.equal(await count('.tile'),24,'弹窗打开时照片快捷键停用');
   await submit('风景，夜景, 旅行 ');
   assert.deepEqual(await chips(),['旅行','风景','夜景']);
   assert.ok((await txt('#toast')).includes('已添加标签'));
   await submit('a'.repeat(33));
   assert.equal(await txt('#tagHint'),'标签不能超过 32 个字');
   assert.equal(await p.locator('#tagInput').getAttribute('aria-invalid'),'true');
   assert.deepEqual(await chips(),['旅行','风景','夜景']);
   await p.locator('#tagInput').fill('x');
   assert.equal(await txt('#tagHint'),'');
   assert.equal(await p.locator('#tagInput').getAttribute('aria-invalid'),null);
   await submit(Array.from({length:27},(_,i)=>'t'+(i+1)).join(','));
   assert.equal(await count('#infoPanel .tagChip'),30);
   assert.ok((await p.locator('.tile[data-id="5"]').getAttribute('title')).includes('标签：旅行、风景、夜景 等 30 个'));
   await submit('over');
   assert.equal(await txt('#tagHint'),'每张照片最多 30 个标签');
   assert.equal(await count('#infoPanel .tagChip'),30);
   await checkMono();
   await snap('tags-dialog');
   await key('Escape');assert.equal(await tagDialog().isVisible(),false);
   await key('Control+z');assert.equal(await count('#infoPanel .tagChip'),3,'撤销一次恢复添加 27 个标签前');

   // 4: suggestions, IME-safe enter, keyboard navigation, chip remove and undo with filter.
   await p.reload({waitUntil:'networkidle'});
   await choose(0);await infoOpen();
   await key('t');await key('ArrowDown');
   assert.equal(await p.evaluate(()=>document.activeElement.dataset.key),'旅行');
   assert.equal(await row('旅行').getAttribute('aria-selected'),'true');
   assert.equal(await row('风景').getAttribute('aria-selected'),'false');
   assert.equal(await count('#tagSuggest .tagOpt'),5);
   assert.ok((await row('旅行').innerText()).includes('9 张'));
   await key('ArrowDown');assert.equal(await p.evaluate(()=>document.activeElement.dataset.key),'风景');
   await key('End');
   assert.equal(await p.evaluate(()=>document.activeElement.dataset.key),'夜景');
   await key('Home');assert.equal(await p.evaluate(()=>document.activeElement.dataset.key),'旅行');
   await key('ArrowUp');
   assert.equal(await p.evaluate(()=>document.activeElement.id),'tagInput');
   await p.locator('#tagInput').fill('夜');
   assert.deepEqual(await p.locator('#tagSuggest .tagOpt').evaluateAll(l=>l.map(b=>b.dataset.key)),['夜景']);
   await p.locator('#tagInput').fill('');
   await p.locator('#tagInput').dispatchEvent('keydown',{key:'Enter',isComposing:true,bubbles:true});
   assert.ok((await chips()).includes('旅行'),'输入法组字中的回车不提交');
   await p.locator('#tagInput').fill('');
   await row('旅行').click();
   assert.deepEqual(await chips(),[]);
   assert.ok((await txt('#toast')).includes('已移除标签「旅行」'));
   assert.equal(await row('旅行').getAttribute('aria-selected'),'false');
   await row('旅行').click();
   assert.deepEqual(await chips(),['旅行']);
   assert.equal(await row('旅行').getAttribute('aria-selected'),'true');
   await key('Control+z');
   assert.deepEqual(await chips(),['旅行'],'弹窗打开时 Ctrl+Z 不撤销标签');
   // Backdrop closes; clicking inside the dialog does not.
   await p.mouse.click(6,6);
   assert.equal(await tagDialog().isVisible(),false);
   await p.reload({waitUntil:'networkidle'});
   await choose(0);await infoOpen();
   await key('t');
   const dbox=await tagDialog().boundingBox();
   await p.mouse.click(dbox.x+6,dbox.y+6);
   assert.equal(await tagDialog().isVisible(),true,'点弹窗边缘不关闭');
   await p.locator('#infoPanel .tagRemove[data-tag="旅行"]').evaluate(el=>el.click());
   assert.deepEqual(await chips(),[]);
   assert.ok((await txt('#toast')).includes('已移除标签「旅行」'));
   await key('Escape');
   await key('Control+z');assert.deepEqual(await chips(),['旅行']);
   assert.ok((await txt('#toast')).includes('已撤销'));
   // Removing the only tag while filtered restores the filter and selection on undo.
   await p.selectOption('#tagFilter','旅行');
   assert.equal(await count('.tile'),9);
   await p.locator('#infoPanel .tagRemove[data-tag="旅行"]').click();
   assert.equal(await count('.tile'),8);
   await key('Control+z');
   assert.equal(await count('.tile'),9);
   assert.equal(await p.locator('#tagFilter').inputValue(),'旅行');
   assert.deepEqual(await chips(),['旅行']);

   // 5: chip name toggles the filter; narrow layout hides the info panel.
   await p.reload({waitUntil:'networkidle'});
   await choose(0);await infoOpen();
   await p.locator('#infoPanel .tagName[data-tag="旅行"]').click();
   assert.equal(await p.locator('#tagFilter').inputValue(),'旅行');
   assert.equal(await p.locator('#tagFilter option:checked').textContent(),'旅行 · 9 张');
   assert.equal(await txt('#amount'),'9 张');
   assert.equal(await count('.tile'),9);
   assert.equal(await p.locator('#infoPanel .tagName[data-tag="旅行"]').getAttribute('aria-pressed'),'true');
   assert.ok(await p.locator('#tagFilterBox').evaluate(el=>getComputedStyle(el).borderColor!=='' ));
   await p.locator('#infoPanel .tagName[data-tag="旅行"]').click();
   assert.equal(await p.locator('#tagFilter').inputValue(),'');
   assert.equal(await count('.tile'),24);
   await p.setViewportSize({width:390,height:812});
   await p.reload({waitUntil:'networkidle'});
   await choose(0);await click('#infoButton');
   assert.equal(await p.locator('#infoPanel').isVisible(),true);
   await p.locator('#infoPanel .tagName[data-tag="旅行"]').click();
   assert.equal(await p.locator('#infoPanel').isVisible(),false,'窄屏点击标签后收起信息面板');
   assert.equal(await p.locator('#tagFilter').inputValue(),'旅行');
   assert.equal(await count('.tile'),9);
   await p.setViewportSize({width:1440,height:930});

   // 6–7: batch add/remove and partial state.
   await p.reload({waitUntil:'networkidle'});
   await key('Control+a');assert.equal(await count('.tile.selected'),24);
   await key('t');
   assert.equal(await txt('#tagTitleText'),'标签 · 已选 24 张');
   await submit('人像');
   assert.ok((await txt('#toast')).includes('已为 24 张照片添加标签「人像」'));
   assert.equal(await row('人像').getAttribute('aria-selected'),'true');
   assert.equal(await row('人像').locator('.tagPart').count(),0);
   assert.ok(await p.locator('.tile').evaluateAll(list=>list.every(t=>t.title.includes('人像'))));
   await row('人像').click();
   assert.ok((await txt('#toast')).includes('已从 24 张照片移除标签「人像」'));
   assert.ok(await p.locator('.tile').evaluateAll(list=>list.every(t=>!t.title.includes('人像'))));
   assert.equal(await row('人像').count(),0,'全库不再有该标签时建议行消失');
   await key('Escape');await key('Control+z');
   assert.ok(await p.locator('.tile').evaluateAll(list=>list.every(t=>t.title.includes('人像'))));
   await p.reload({waitUntil:'networkidle'});
   await multiPick(4,0,6);assert.equal(await count('.tile.selected'),3);
   await key('t');
   assert.equal(await txt('#tagTitleText'),'标签 · 已选 3 张');
   assert.equal(await row('夜景').getAttribute('aria-selected'),'false');
   assert.equal(await row('夜景').locator('.tagPart').textContent(),'部分');
   assert.equal(await row('旅行').getAttribute('aria-selected'),'true');
   await row('夜景').click();
   assert.equal(await row('夜景').getAttribute('aria-selected'),'true');
   assert.equal(await count('#tagSuggest .tagPart'),0);
   assert.ok((await txt('#toast')).includes('已为 3 张照片添加标签「夜景」'));
   await row('夜景').click();
   assert.ok((await txt('#toast')).includes('已从 3 张照片移除标签「夜景」'));
   await key('Escape');

   // 8–11: filter stacking, counts, empty state and gear combination.
   await p.reload({waitUntil:'networkidle'});
   await p.selectOption('#tagFilter','旅行');
   assert.equal(await count('.tile'),9);
   await filter('4');
   assert.equal(await count('.tile'),4);
   assert.equal(await p.locator('#tagFilter').inputValue(),'旅行');
   assert.equal(await p.locator('#ratingFilter').inputValue(),'4');
   await click('[data-view="d1"]');
   assert.equal(await p.locator('#tagFilter').inputValue(),'');
   assert.equal(await p.locator('#ratingFilter').inputValue(),'-1');
   assert.deepEqual(await optionKeys(),[['','全部标签'],['风景','风景 · 1 张'],['旅行','旅行 · 1 张'],['人像','人像 · 1 张'],['夜景','夜景 · 1 张'],['街拍','街拍 · 0 张']]);
   await p.selectOption('#tagFilter','旅行');
   assert.equal(await count('.tile'),1);
   await p.reload({waitUntil:'networkidle'});
   await p.selectOption('#tagFilter','街拍');
   await filter('5');
   assert.equal(await count('.tile'),0);
   assert.equal(await p.locator('#empty').isVisible(),true);
   assert.deepEqual(await p.locator('#empty button').evaluateAll(l=>l.map(b=>b.id)),['clearFilter','clearTags']);
   await snap('tags-empty');await checkMono();
   await click('#clearTags');
   assert.equal(await p.locator('#tagFilter').inputValue(),'');
   assert.equal(await p.locator('#ratingFilter').inputValue(),'5');
   assert.equal(await count('.tile'),5);
   await p.reload({waitUntil:'networkidle'});
   await click('[data-view="gear"]');
   await click('#cameraPick');await click('#gearMenu [data-key="SONY ILCE-7M4"]');
   assert.equal(await count('.tile'),6);
   assert.deepEqual(await optionKeys(),[['','全部标签'],['旅行','旅行 · 3 张'],['人像','人像 · 2 张'],['风景','风景 · 1 张'],['街拍','街拍 · 1 张'],['夜景','夜景 · 1 张']]);
   assert.ok((await txt('#cameraPick')).includes('α7 IV'));
   await p.selectOption('#tagFilter','旅行');
   assert.equal(await count('.tile'),3);
   assert.equal(await p.locator('#tagFilter').inputValue(),'旅行');
   assert.ok((await txt('#cameraPick')).includes('α7 IV'));
   await snap('tags-filter');await checkMono();

   // 12: rating and tag history undo independently in order.
   await p.reload({waitUntil:'networkidle'});
   await choose(0);await infoOpen();
   await key('2');assert.equal(await count('#rating .lit'),2);
   await key('t');await submit('甲');await submit('乙');
   assert.ok((await txt('#toast')).includes('已添加标签「乙」'));
   await key('Escape');
   assert.deepEqual(await chips(),['旅行','甲','乙']);
   await key('Control+z');assert.deepEqual(await chips(),['旅行','甲']);assert.equal(await count('#rating .lit'),2);
   await key('Control+z');assert.deepEqual(await chips(),['旅行']);assert.equal(await count('#rating .lit'),2);
   await key('Control+z');assert.deepEqual(await chips(),['旅行']);assert.equal(await count('#rating .lit'),4);

   // 13: recycle bin is read-only and hides tag controls.
   await p.reload({waitUntil:'networkidle'});
   await choose(0);await key('Delete');
   await click('[data-view="bin"]');
   assert.equal(await p.locator('#tagFilterBox').isHidden(),true);
   assert.equal(await p.locator('#tagCurrent').isHidden(),true);
   await choose(0);
   assert.ok((await p.locator('.tile').first().getAttribute('title')).includes('标签：'));
   await infoOpen();
   assert.ok(await count('#infoPanel .tagName')>0);
   assert.equal(await count('#infoPanel .tagName:disabled'),await count('#infoPanel .tagName'));
   assert.equal(await count('#infoPanel .tagRemove:disabled'),await count('#infoPanel .tagRemove'));
   assert.equal(await count('#tagAdd'),0);
   await key('t');assert.equal(await tagDialog().isVisible(),false);

   // 14: 320px multi-select keeps the footer and tag filter inside the viewport.
   await p.reload({waitUntil:'networkidle'});
   await p.setViewportSize({width:320,height:700});
   await key('Control+a');
   assert.ok(await p.evaluate(()=>{
     const fits=el=>{const r=el.getBoundingClientRect();return r.width>0&&r.left>=0&&r.right<=innerWidth+1&&el.scrollWidth<=el.clientWidth+1};
     return ['header','#tagFilterBox','#tagFilter','#tagCurrent','#controls','#selectionCount','#cancelSelection','#mark'].every(s=>fits(document.querySelector(s)));
   }),'320 像素多选与标签工具栏不被裁切');
   await click('#tagCurrent');
   await tagDialog().waitFor();
   assert.equal(await txt('#tagTitleText'),'标签 · 已选 24 张');
   assert.ok(await tagDialog().evaluate(el=>{
     const r=el.getBoundingClientRect();
     return r.left>=0&&r.right<=innerWidth&&r.top>=0&&r.bottom<=innerHeight&&el.scrollWidth<=el.clientWidth+1;
   }),'320 像素标签弹窗不超出窗口');
   await click('#tagDone');
   assert.equal(await tagDialog().isVisible(),false);
   await p.setViewportSize({width:1440,height:930});
   await p.reload({waitUntil:'networkidle'});
   console.log('PASS tags, batch tagging, suggestions, filter stacking, undo order, bin read-only and narrow layout');
 }
 await p.setViewportSize({width:750,height:830});await snap('side');
 await click('#menu');await click('[data-view="good"]');assert.ok(await count('.tile')>0);
 await p.setViewportSize({width:390,height:812});await snap('small');
 await p.goto(url,{waitUntil:'load'});
 assert.equal(await count('.tile'),24);assert.equal(await p.locator('#tiles img').evaluateAll(img=>img.filter(im=>im.naturalWidth>0).length),24);
 await p.setViewportSize({width:1250,height:790});await snap('offline');await checkMono();
 for (const width of [1250,320]){
   await p.setViewportSize({width,height:700});
   if(width<821)await click('#menu');
   await click('#settings');
   assert.equal(await p.locator('#settingsDialog').isVisible(),true);
   assert.equal(await txt('#appVersion'),'离线设计稿');
   assert.equal(await p.locator('#checkUpdate').isVisible(),false);
   assert.equal(await p.locator('#includePrereleaseWrap').isVisible(),false);
   assert.ok(await p.locator('#settingsDialog').evaluate(el=>el.scrollWidth<=el.clientWidth));
    await key('Delete');await key('Escape');
    assert.equal(await count('.tile'),24);
    assert.equal(await p.locator('#settingsDialog').isVisible(),false);
  }
  // Gear tab in sidebar + top visual dropdown filter bar (no per-device clutter in sidebar)
  await p.setViewportSize({width:1280,height:860});
  assert.equal(await count('#cameras'),0,'侧边栏不再平铺具体设备分组');
  assert.equal(await count('#lenses'),0,'侧边栏不再平铺具体镜头分组');
  assert.equal(await p.locator('#gearBar').isVisible(),false,'非设备分类页隐藏顶部设备筛选栏');
  await click('[data-view="gear"]');
  assert.equal(await txt('#title'),'设备与镜头');
  assert.equal(await p.locator('#gearBar').isVisible(),true,'进入设备与镜头分类显示顶部下拉筛选栏');
  await checkMono();
  await click('#cameraPick');
  const camIcons=await p.locator('#gearMenu .gearOpt[data-key]:not([data-key=""]) .gearImg').evaluateAll(list=>list.map(el=>({
    sym:el.dataset.symbol,
    ok:el.tagName==='IMG'?el.complete&&el.naturalWidth>0:true
  })));
  assert.ok(camIcons.every(i=>i.ok),'机身微缩产品图全部加载成功');
  const camSymbols=camIcons.map(i=>i.sym);
  assert.ok(new Set(camSymbols).size>=5,'不同机型生成不同真实样式机身图标');
  assert.ok(camSymbols.includes('cam-rf-fixed')&&camSymbols.includes('cam-mirrorless')&&camSymbols.includes('phone-pro-triple'));
  await click('#gearMenu [data-key="SONY ILCE-7M4"]');
  assert.equal(await count('.tile'),6);
  assert.ok((await txt('#cameraPick')).includes('α7 IV'));
  await click('#lensPick');
  assert.equal(await count('#gearMenu .gearOpt[data-key]:not([data-key=""])'),2,'选中相机后镜头下拉选项交叉收窄');
  await click('#gearMenu .gearOpt[data-key]:not([data-key=""]) >> nth=0');
  assert.equal(await count('.tile'),3);
  await click('#clearGearBar');
  assert.equal(await count('.tile'),24,'重置筛选恢复全部照片');
  await click('[data-view="all"]');
  assert.equal(await p.locator('#gearBar').isVisible(),false);
  await click('#infoButton');
  assert.equal(await count('#infoPanel .gearCard'),2);
  await click('#infoPanel .gearCard[data-gear="camera"]');
  assert.equal(await txt('#title'),'设备与镜头','信息卡点击跳转到设备与镜头分类并预选机身');
  assert.equal(await p.locator('#gearBar').isVisible(),true);
  assert.ok(await count('.tile')<24);
  await click('#infoButton');
  await click('[data-view=all]');
  await click('#infoButton');
  await p.waitForFunction(()=>document.querySelector('#showLocation')?.innerText.includes('上海附近'));
  assert.match(await txt('#showLocation'),/31.23000° N/);
  await click('#showLocation');
  await p.locator('.mapPin[aria-pressed=true]').waitFor();
  assert.ok(await p.locator('#mapStrip img').first().evaluate(i=>i.naturalWidth>0));
  await key('Delete');await key('5');
  assert.equal(await count('#modal[open]'),0);
  await key('Escape');
  assert.equal(await p.locator('#mapSelection').isVisible(),false);
  await key('Escape');
  assert.equal(await p.locator('#infoPanel').isVisible(),true);
  await click('#infoButton');
  await click('[data-view=map]');
  await p.locator('.mapPin').first().waitFor();
  const mapCount=()=>p.locator('.mapPin span').evaluateAll(nodes=>nodes.reduce((sum,n)=>sum+Number(n.textContent),0));
  assert.equal(await mapCount(),20,'all tagged photos, no bin or missing locations');
  assert.equal(await p.locator('#mapOnline').isVisible(),false);
  await checkMono();
  await snap('photo-map');
  const groups=await count('.mapPin');
  await click('#mapMinus');
  await p.waitForFunction(n=>document.querySelectorAll('.mapPin').length<n,groups);
  assert.equal(await mapCount(),20);
  await click('#mapFit');
  await p.locator('.mapPin').first().click();
  const size=await count('#mapStrip button');
  assert.ok(size>1);
  await click('#mapBrowse');
  assert.equal(await count('.tile'),size);
  await click('#returnMap');
  await p.locator('.mapPin').first().click();
  await p.locator('#mapStrip button').first().click();
  assert.ok(await p.locator('#bigView').isVisible());
  await key('Escape');
  assert.equal(await count('.tile'),size);
  assert.deepEqual(await p.evaluate(()=>{
    const {project,extent,valid,clusters}=PhotoMap;
    const trip=extent([179,-179].map(lon=>project({lat:0,lon})));
    const points=Array.from({length:10000},(_,i)=>({x:i%2?79:81,y:100}));
    return [trip.dx<.006,valid({info:{location:{lat:0,lon:1}}}),valid({info:{location:{lat:0,lon:0}}}),
      valid({info:{location:{lat:null,lon:2}}}),valid({info:{location:{lat:91,lon:2}}}),
      clusters(points,p=>p,500,300)[0].items.length];
  }),[true,true,false,false,false,10000]);
  console.log('PASS GPS details, map zoom, grouped photos, keyboard isolation and date line');
  assert.deepEqual(err,[]);console.log('PASS settings, monochrome controls, offline, filter, advance, undo, scoring, import, recycle bin, square frame, gear icons, responsive');
}finally{await browser.close()}
})().catch(e=>{console.error(e);process.exitCode=1});
