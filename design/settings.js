'use strict';
(()=>{
  const $=id=>document.getElementById(id);
  const dialog=$('settingsDialog'),check=$('checkUpdate'),status=$('updateStatus'),open=$('openRelease');
  const dl=$('downloadUpdate'),cancelDl=$('cancelDownload'),install=$('installUpdate'),later=$('later');
  const progressBox=$('updateProgressBox'),progressBar=$('updateProgress'),progressText=$('updateProgressText');
  const metaSyncBox=$('metaSyncFile'),metaSyncNote=$('metaSyncNote');
  const prereleaseWrap=$('includePrereleaseWrap'),prereleaseBox=$('includePrerelease');
  const PRE_KEY='photoDesk.includePrerelease';
  const readPrerelease=()=>{try{return localStorage.getItem(PRE_KEY)==='1'}catch{return false}};
  const savePrerelease=on=>{try{localStorage.setItem(PRE_KEY,on?'1':'0')}catch{}};
  const host=window.chrome?.webview;
  const mac=!!window.photoDeskMac;
  const mod=mac?'⌘':'Ctrl';
  let latestVersion='',downloading=false;
  function syncMetaPrefUi(){
    if(!metaSyncBox||!metaSyncNote||!window.PhotoTags)return;
    const on=window.PhotoTags.readMetaSyncPref();
    metaSyncBox.checked=on;
    if(!host){
      metaSyncNote.textContent=on
        ?'演示模式仅模拟效果；桌面版与安卓版会将评分与标签写入 JPEG/XMP，供 Lightroom 读取。'
        :'已关闭文件同步，仅保存在本机 Photo Desk 图库中。';
    }else{
      metaSyncNote.textContent=on
        ?'打星（xmp:Rating）与标签（dc:subject）同步写入 JPEG 内嵌 XMP 或 RAW 伴随 .xmp，Lightroom 与其他设备可直接读取。'
        :'已关闭文件同步，打星与标签仅保存在本机图库（设备/镜头/胶片弹窗仍可单独开关）。';
    }
  }
  if(metaSyncBox)metaSyncBox.onchange=()=>{
    if(!window.PhotoTags)return;
    window.PhotoTags.saveMetaSyncPref(!!metaSyncBox.checked);
    syncMetaPrefUi();
  };
  const formatBytes=n=>{
    if(!Number.isFinite(n)||n<0)return '';
    if(n>=1048576)return (n/1048576).toFixed(1)+' MB';
    if(n>=1024)return Math.round(n/1024)+' KB';
    return n+' B';
  };
  const setActions=({showLater=false,showCancel=false,showOpen=false,openPrimary=false,openLabel='打开 GitHub 发布页',showDownload=false,downloadPrimary=true,downloadLabel='立即下载',showInstall=false,installLabel='立即安装'}={})=>{
    later.hidden=!showLater;
    cancelDl.hidden=!showCancel;
    open.hidden=!showOpen;
    open.className=openPrimary?'primary':'secondary';
    open.textContent=openLabel;
    dl.hidden=!showDownload;
    dl.className=downloadPrimary?'primary':'secondary';
    dl.textContent=downloadLabel;
    install.hidden=!showInstall;
    install.textContent=installLabel;
    $('releaseActions').hidden=!(showLater||showCancel||showOpen||showDownload||showInstall);
  };
  const galleryKeys=[
    ['导入目录',mod+' + I'],['网格 / 大图','空格'],
    ['增减选择',mod+' + 单击'],['评分 / 清空','1 – 5 / 0'],
    ['连续选择','Shift + 单击 / ← →'],['移入回收站','Delete'],
    ['全选当前结果',mod+' + A'],['撤销',mod+' + Z'],
    ['上一张 / 下一张','← →'],['照片信息','I'],
    ['去修图','E'],['添加标签','T'],['设备与镜头','G'],['归入胶片卷','R'],host?(mac?['刷新图库','⌘ + R']:['刷新图库','F5']):['打开快捷键','?'],
    ['关闭 / 返回','Esc']
  ];
  const homeKeys=[['导入目录',mod+' + I'],['刷新图库',mac?'⌘ + R':'F5'],['打开快捷键','?'],['关闭弹窗','Esc']];
  function showSettings(shortcuts){
    const framing=!$('framePage').hidden;
    const sheeting=$('sheetPage')&&!$('sheetPage').hidden;
    const onHome=!host?.android&&!framing&&!sheeting&&$('homePage')&&!$('homePage').hidden;
    const frameKeys=[['添加图片',mod+' + I'],['上一张 / 下一张','← →'],[$('frameBack').textContent.trim()||'返回选片','Esc']];
    const sheetKeys=[['返回胶片卷','Esc']];
    $('shortcutsTitle').textContent=framing?'相框快捷键':sheeting?'胶片全览图':onHome?'首页快捷键':'选片快捷键';
    $('shortcutList').innerHTML=(framing?frameKeys:sheeting?sheetKeys:onHome?homeKeys:galleryKeys).map(([label,keys])=>
      '<div><span>'+label+'</span><kbd>'+keys+'</kbd></div>').join('');
    $('shortcutNote').textContent=framing?
      '临时添加的图片不会进入图库，移除或清空列表不会删除文件。':
      sheeting?'点击下方缩略图可排除废片，拖拽或点左右箭头调整顺序，导出结果不会改动原图。':
      onHome?'从首页可进入选片、相框导出或回收站。进入工作区后，可点击侧栏左上角「首页」返回，并保留选片进度与相框队列。':
      '单张按 Delete 直接回收，多选时先确认清单。Esc 取消多选，'+mod+' + Z 撤销评分、标签、设备或胶片卷操作。回收站内评分、标签和 Delete 不生效。';
    if(host?.android){
      $('shortcutsTitle').textContent=framing?'相框导出':'触屏操作';
      $('shortcutList').hidden=true;
      if(!framing)$('shortcutNote').textContent='点照片查看大图，左右滑动换片，上滑返回。长按照片可多选，再点同一星级可清空评分，或点「标签」批量打标签。单张回收后可点提示条撤销。卸载应用或清除数据前，请先恢复回收站里的照片。';
    }
    syncMetaPrefUi();
    $('layout').classList.remove('open');
    dialog.showModal();
    dialog.scrollTop=0;
    if(shortcuts){
      $('shortcutsTitle').focus({preventScroll:true});
      $('shortcutsTitle').scrollIntoView({block:'start'});
    }
  }
  $('settings').onclick=()=>showSettings(false);
  $('closeSettings').onclick=$('later').onclick=()=>dialog.close();
  // Keep gallery and framing shortcuts out of the modal, including Delete.
  window.addEventListener('keydown',e=>{
    if(document.querySelector('dialog[open]:not(#settingsDialog)'))return;
    if(!dialog.open){
      if(e.key!=='?'||e.ctrlKey||e.altKey||e.metaKey||$('layout').inert||
        e.target.closest(host?.android?'textarea,input,select':'textarea,input[type=text],input[type=search],:is(select:open)'))return;
      e.preventDefault();
      e.stopImmediatePropagation();
      showSettings(true);
      return;
    }
    e.stopImmediatePropagation();
    if(e.key==='Escape'){e.preventDefault();dialog.close()}
  },true);

  if(!host){
    $('appVersion').textContent='离线设计稿';
    check.hidden=true;
    setActions();
    status.textContent='请在桌面版或 Android 版中检查并下载更新。';
    return;
  }
  prereleaseWrap.hidden=false;
  prereleaseBox.checked=readPrerelease();
  prereleaseBox.onchange=()=>{
    savePrerelease(!!prereleaseBox.checked);
    if(downloading)return;
    check.disabled=false;
    check.textContent='检查更新';
    progressBox.hidden=true;
    $('releaseError').hidden=true;
    $('updateTime').textContent='';
    status.classList.remove('available','note');
    status.textContent=prereleaseBox.checked?'将同时检查预发布版本，点击「检查更新」开始。':'点击检查更新可检测并直接下载新版本。';
    setActions();
  };
  check.onclick=()=>{
    if(downloading)return;
    check.disabled=true;
    check.textContent='正在检查…';
    status.textContent='正在检查更新…';
    status.classList.remove('available','note');
    progressBox.hidden=true;
    $('releaseError').hidden=true;
    setActions();
    $('updateTime').textContent='';
    host.postMessage({action:'checkUpdate',includePrerelease:!!prereleaseBox.checked});
  };
  dl.onclick=()=>{
    if(downloading)return;
    downloading=true;
    check.disabled=true;
    $('releaseError').hidden=true;
    status.classList.add('available');
    status.classList.remove('note');
    status.textContent='正在下载新版本'+(latestVersion?' v'+latestVersion:'')+'…';
    progressBox.hidden=false;
    progressBar.removeAttribute('value');
    progressText.textContent='正在连接下载服务器…';
    setActions({showCancel:true});
    host.postMessage({action:'downloadUpdate'});
  };
  cancelDl.onclick=()=>{
    cancelDl.disabled=true;
    progressText.textContent='正在取消下载…';
    host.postMessage({action:'cancelDownload'});
  };
  install.onclick=()=>{
    $('releaseError').hidden=true;
    host.postMessage({action:'installUpdate'});
  };
  open.onclick=()=>{
    $('releaseError').hidden=true;
    host.postMessage({action:'openRelease'});
  };
  host.addEventListener('message',({data:{type,data}})=>{
    if(type==='appVersion')$('appVersion').textContent='当前版本 v'+data;
    if(type==='releaseError'){
      $('releaseError').textContent=data;
      $('releaseError').hidden=!data;
    }
    if(type==='updateDownload'){
      const s=data?.state;
      cancelDl.disabled=false;
      if(s==='downloading'){
        downloading=true;
        check.disabled=true;
        status.classList.add('available');
        status.classList.remove('note');
        status.textContent='正在下载新版本'+(latestVersion?' v'+latestVersion:'')+'…';
        progressBox.hidden=false;
        const rec=Number(data.received)||0,tot=Number(data.total)||0;
        if(tot>0){
          const pct=Math.min(100,Math.round(rec*100/tot));
          progressBar.max=100;
          progressBar.value=pct;
          progressText.textContent=formatBytes(rec)+' / '+formatBytes(tot)+'（'+pct+'%）';
        }else{
          progressBar.removeAttribute('value');
          progressText.textContent=rec>0?'已下载 '+formatBytes(rec)+'…':'正在连接下载服务器…';
        }
        setActions({showCancel:true});
      }else if(s==='verifying'){
        downloading=true;
        check.disabled=true;
        progressBox.hidden=false;
        progressBar.removeAttribute('value');
        progressText.textContent='正在校验安装包完整性…';
        setActions({showCancel:true});
      }else if(s==='installing'){
        downloading=true;
        check.disabled=true;
        status.classList.add('available');
        status.classList.remove('note');
        status.textContent=data.message||('正在安装新版本'+(latestVersion?' v'+latestVersion:'')+'…');
        progressBox.hidden=false;
        progressBar.removeAttribute('value');
        progressText.textContent='正在启动安装，请稍候…';
        setActions();
      }else if(s==='ready'){
        downloading=false;
        check.disabled=false;
        check.textContent='检查更新';
        progressBox.hidden=true;
        status.classList.add('available');
        status.classList.remove('note');
        status.textContent=data.message||('新版本'+(latestVersion?' v'+latestVersion:'')+' 已下载并校验完成。');
        setActions({showLater:true,showInstall:true,installLabel:data.actionLabel||'立即安装'});
      }else if(s==='cancelled'){
        downloading=false;
        check.disabled=false;
        check.textContent='检查更新';
        progressBox.hidden=true;
        status.classList.add('available');
        status.classList.remove('note');
        status.textContent='已取消下载'+(latestVersion?'，可重新下载 v'+latestVersion:'')+'。';
        setActions({showLater:true,showDownload:true,downloadPrimary:true,downloadLabel:'重新下载'});
      }else if(s==='failed'){
        downloading=false;
        check.disabled=false;
        check.textContent='检查更新';
        progressBox.hidden=true;
        status.classList.remove('available');
        status.classList.add('note');
        status.textContent=data.message||'直接下载失败，当前网络可能无法直连，可重试或前往 GitHub 手动下载。';
        if(data.detail){
          $('releaseError').textContent=data.detail;
          $('releaseError').hidden=false;
        }
        setActions({showDownload:true,downloadPrimary:false,downloadLabel:'重试下载',showOpen:true,openPrimary:true,openLabel:'前往 GitHub 下载'});
      }
      return;
    }
    if(type!=='updateResult')return;
    const {state,latest,canDownload}=data;
    const newer=state==='available',ok=newer||state==='current'||state==='ahead';
    latestVersion=latest||'';
    downloading=false;
    progressBox.hidden=true;
    check.disabled=false;
    check.textContent=ok?'检查更新':'重新检查';
    status.classList.toggle('available',newer);
    status.classList.toggle('note',!ok);
    const direct=newer&&canDownload!==false;
    const pre=/-/.test(latest||'')?'（预发布）':'';
    status.textContent={
      available:direct?'发现新版本 v'+latest+pre+'，可直接下载并安装。':'发现新版本 v'+latest+pre+'，当前平台暂无直链安装包，可前往 GitHub 查看。',
      current:'当前已是最新版本。',
      ahead:'当前版本高于已发布的 v'+latest+'，无需更新。',
      noAndroid:'暂无可下载的 Android '+(prereleaseBox.checked?'版本':'正式版本')+'，可前往 GitHub 查看。',
      offline:'无法连接更新服务器，请检查网络后重试，或前往 GitHub 查看。',
      invalid:'无法识别最新版本，请前往 GitHub 发布页核对。'
    }[state]||'暂时无法获取版本信息，请稍后重试，或前往 GitHub 查看。';
    $('updateTime').textContent=ok?'上次检查 · '+new Date().toLocaleString('zh-CN',{hour12:false}):'';
    if(direct){
      setActions({showLater:true,showDownload:true,downloadPrimary:true,downloadLabel:'立即下载'});
    }else if(newer){
      setActions({showLater:true,showOpen:true,openPrimary:true,openLabel:'前往 GitHub 下载'});
    }else if(!ok){
      setActions({showOpen:true,openPrimary:false,openLabel:'打开 GitHub 发布页'});
    }else{
      setActions();
    }
  });
})();
