'use strict';
// This page handles only display data. Authorization, signed links, and
// credentials live outside the WebView.
function setupBaidu({send,icon,go,locked}){
  const $=id=>document.getElementById(id);
  $('folderList').insertAdjacentHTML('beforebegin',
    '<button id="baiduEntry"><svg class="ico" viewBox="0 0 24 24" aria-hidden="true"><path d="M7 19a5 5 0 0 1-1-9.9 7 7 0 0 1 13.4 2A4 4 0 0 1 18 19Z"/></svg><b>百度网盘</b><span>未配置</span></button>');
  document.querySelector('.action').insertAdjacentHTML('beforeend','<span hidden id="cloudReadOnly">只读</span>');
  document.body.insertAdjacentHTML('beforeend',
    '<dialog id="baiduDialog" aria-labelledby="baiduHeading"><h3><span id="baiduHeading">百度网盘</span>'+
    '<button class="iconbtn" id="baiduClose" aria-label="关闭">'+icon('close')+'</button></h3>'+
    '<div id="baiduContent"></div><div class="dialogActions" id="baiduActions"></div></dialog>');
  const dialog=$('baiduDialog'), body=$('baiduContent'), actions=$('baiduActions');
  let state={status:'unconfigured'};
  function text(parent,tag,label,cls=''){
    const el=document.createElement(tag);
    el.textContent=label;el.className=cls;parent.append(el);
    return el;
  }
  function action(id,label,fn,cls='secondary'){
    const button=text(actions,'button',label,cls);
    button.id=id;button.onclick=fn;
    return button;
  }
  function list(path){send('baiduList',{path})}
  function confirmDisconnect(){
    body.replaceChildren();actions.replaceChildren();
    text(body,'p','断开后，网盘照片会从图库和相框列表移除。本机评分保留，网盘原图不会改变。');
    action('baiduKeep','取消',render).focus();
    action('baiduConfirm','断开百度网盘',()=>{send('baiduDisconnect');dialog.close()},'primary');
  }
  function render(){
    body.replaceChildren();actions.replaceChildren();
    const {status,error,path,dirs,count}=state;
    if(error)text(body,'p',error,'note');
    if(status==='unconfigured'){
      text(body,'strong','尚未配置百度网盘应用授权');
      text(body,'p','当前版本暂时无法登录百度网盘。你仍可使用系统相册，或从手机导入目录。');
      action('baiduImport','导入目录',()=>{dialog.close();$('import').click()});
    }else if(status==='idle'){
      text(body,'p','在系统浏览器中登录百度网盘，选择允许 Photo Desk 读取的目录。授权完成后，点「返回 Photo Desk」。');
      text(body,'p','网盘原图只读，评分保存在本机。本次连接仅在应用运行期间有效。','note');
      action('baiduLogin','登录百度网盘',()=>send('baiduLogin'),'primary');
    }else if(status==='pending'||status==='busy'){
      text(body,'p',status==='pending'?'等待百度网盘授权…':state.connected?'正在读取目录…':'正在连接百度网盘…');
      action('baiduCancel','取消',()=>send('baiduCancel'));
    }else if(status==='connected'){
      text(body,'p',path||'选择已授权的目录','baiduPath');
      const box=text(body,'div','','baiduFolders');
      const row=(name,dir)=>{
        const button=text(box,'button','');
        button.innerHTML=icon('folder')+'<span></span>'+icon('next');
        button.querySelector('span').textContent=name;
        button.onclick=()=>list(dir);
      };
      if(path)row('返回授权目录','');
      for(const dir of dirs)row(path?dir.split('/').pop():dir,dir);
      if(path){
        text(body,'p','当前目录有 '+count+' 张照片，不含子目录。预览和导出可能下载原图。','note');
        action('baiduReload','刷新',()=>list(path));
        action('baiduSelect','选择此目录',()=>send('baiduSelect',{path}),'primary').disabled=!count;
      }else{
        text(body,'p','网盘照片只读，评分保存在本机。','note');
        action('baiduDisconnect','断开连接',confirmDisconnect);
      }
    }
  }
  $('baiduEntry').onclick=e=>{
    e.stopPropagation();
    if(locked())return;
    $('layout').classList.remove('open');
    render();dialog.showModal();
  };
  $('baiduClose').onclick=()=>dialog.close();
  dialog.addEventListener('close',()=>{
    if(!dialog.open&&(state.status==='pending'||state.status==='busy'))send('baiduCancel');
  });
  window.addEventListener('keydown',e=>{if(dialog.open)e.stopImmediatePropagation()},true);
  chrome.webview.addEventListener('message',({data:{type,data}})=>{
    if(type!=='baidu')return;
    state=data;
    $('baiduEntry').querySelector('span').textContent=({unconfigured:'未配置',idle:'授权',pending:'待授权',busy:'连接中',connected:'已连接'})[state.status];
    if(data.opened){
      dialog.close();
      $('folders').open=true;
      go(data.opened);
    }else if(dialog.open)render();
  });
}
