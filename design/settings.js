'use strict';
(()=>{
  const $=id=>document.getElementById(id);
  const dialog=$('settingsDialog'),check=$('checkUpdate'),status=$('updateStatus'),open=$('openRelease');
  const host=window.chrome?.webview;
  $('settings').onclick=()=>{
    $('layout').classList.remove('open');
    dialog.showModal();
  };
  $('closeSettings').onclick=$('later').onclick=()=>dialog.close();
  // Keep gallery and framing shortcuts out of the modal, including Delete.
  window.addEventListener('keydown',e=>{
    if(!dialog.open||document.querySelector('dialog[open]:not(#settingsDialog)'))return;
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
