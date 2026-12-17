'use strict';
(()=>{
  const $=id=>document.getElementById(id);
  const dialog=$('settingsDialog'),check=$('checkUpdate'),status=$('updateStatus'),open=$('openRelease');
  const host=window.chrome?.webview;
  const mac=!!window.photoDeskMac;
  const mod=mac?'⌘':'Ctrl';
  const galleryKeys=[
    ['导入目录',mod+' + I'],['网格 / 大图','空格'],
    ['增减选择',mod+' + 单击'],['评分 / 清空','1 – 5 / 0'],
    ['连续选择','Shift + 单击 / ← →'],['移入回收站','Delete'],
    ['全选当前结果',mod+' + A'],['撤销',mod+' + Z'],
    ['上一张 / 下一张','← →'],['照片信息','I'],
    ['去修图','E'],['添加标签','T'],host?(mac?['刷新图库','⌘ + R']:['刷新图库','F5']):['打开快捷键','?'],
    ['关闭 / 返回','Esc']
  ];
  const homeKeys=[['导入目录',mod+' + I'],['刷新图库',mac?'⌘ + R':'F5'],['打开快捷键','?'],['关闭弹窗','Esc']];
  function showSettings(shortcuts){
    const framing=!$('framePage').hidden;
    const onHome=!host?.android&&!framing&&$('homePage')&&!$('homePage').hidden;
    const frameKeys=[['添加图片',mod+' + I'],['上一张 / 下一张','← →'],[$('frameBack').textContent.trim()||'返回选片','Esc']];
    $('shortcutsTitle').textContent=framing?'相框快捷键':onHome?'首页快捷键':'选片快捷键';
    $('shortcutList').innerHTML=(framing?frameKeys:onHome?homeKeys:galleryKeys).map(([label,keys])=>
      '<div><span>'+label+'</span><kbd>'+keys+'</kbd></div>').join('');
    $('shortcutNote').textContent=framing?
      '临时添加的图片不会进入图库，移除或清空列表不会删除文件。':
      onHome?'从首页可进入选片、相框导出或回收站。进入工作区后，可点击侧栏左上角「首页」返回，并保留选片进度与相框队列。':
      '单张按 Delete 直接回收，多选时先确认清单。Esc 取消多选，'+mod+' + Z 撤销评分、标签或回收。回收站内评分、标签和 Delete 不生效。';
    if(host?.android){
      $('shortcutsTitle').textContent=framing?'相框导出':'触屏操作';
      $('shortcutList').hidden=true;
      if(!framing)$('shortcutNote').textContent='点照片查看大图，左右滑动换片，上滑返回。长按照片可多选，再点同一星级可清空评分，或点「标签」批量打标签。单张回收后可点提示条撤销。卸载应用或清除数据前，请先恢复回收站里的照片。';
    }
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
    check.hidden=$('releaseActions').hidden=true;
    status.textContent='请在桌面版中检查更新并前往 GitHub 下载。';
    return;
  }
  check.onclick=()=>{
    check.disabled=true;
    check.textContent='正在检查…';
    status.textContent='正在连接 GitHub…';
    status.classList.remove('available','note');
    $('releaseActions').hidden=$('releaseError').hidden=true;
    $('updateTime').textContent='';
    host.postMessage({action:'checkUpdate'});
  };
  open.onclick=()=>{
    $('releaseError').hidden=true;
    host.postMessage({action:'openRelease'});
  };
  host.addEventListener('message',({data:{type,data}})=>{
    if(type==='appVersion')$('appVersion').textContent='当前版本 v'+data;
    if(type==='releaseError'){
      $('releaseError').textContent=data;
      $('releaseError').hidden=false;
    }
    if(type!=='updateResult')return;
    const {state,latest}=data;
    const newer=state==='available',ok=newer||state==='current'||state==='ahead';
    check.disabled=false;
    check.textContent=ok?'检查更新':'重新检查';
    status.classList.toggle('available',newer);
    status.classList.toggle('note',!ok);
    status.textContent={
      available:'发现新版本 v'+latest+'，可前往 GitHub 查看更新说明并下载。',
      current:'当前已是最新版本。',
      ahead:'当前版本高于 GitHub 发布的 v'+latest+'，无需更新。',
      noAndroid:'GitHub 暂无可下载的 Android 版本。',
      offline:'无法连接 GitHub，请检查网络后重试。',
      invalid:'无法识别最新版本，请在 GitHub 发布页核对。'
    }[state]||'暂时无法获取版本信息，请稍后重试。';
    $('updateTime').textContent=ok?'上次检查 · '+new Date().toLocaleString('zh-CN',{hour12:false}):'';
    $('releaseActions').hidden=false;
    $('later').hidden=!newer;
    open.className=newer?'primary':'secondary';
    open.textContent=newer?'前往 GitHub 下载':'打开 GitHub 发布页';
  });
})();
