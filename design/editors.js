'use strict';
// Cross-platform external photo editor handoff (Lightroom, Xingtu, Photoshop, etc.).
function setupEditors({getItems,inBin,locked,source,send,message,icon,touch}){
  const $=id=>document.getElementById(id);
  const dialog=$('editorDialog'),btn=$('editorCurrent');
  if(!dialog||!btn)return ()=>({});
  const isTouch=!!touch;
  const mac=!!window.photoDeskMac;
  document.documentElement.dataset.platform=mac?'mac':isTouch?'android':'windows';
  const revealName=mac?'访达':'资源管理器';

  const esc=s=>String(s??'').replace(/[&<>"']/g,c=>({'&':'&amp;','<':'&lt;','>':'&gt;','"':'&quot;',"'":'&#39;'}[c]));
  const fmtSize=b=>b>=1024*1024?(b/1048576).toFixed(1)+' MB':b>=1024?Math.round(b/1024)+' KB':(b||0)+' B';
  const isRaw=p=>!/\.(png|jpeg|jpg|heic|heif|webp)$/i.test(p.file||'');
  const isRemote=p=>p.kind==='smb'||p.kind==='webdav';

  let activeItems=[];
  let editors=[];
  let lastEditorId=null;
  let state='closed'; // closed | ready | preparing
  let pendingRemove=null;
  let closeAfterCancel=false;
  let loading=false;

  const demoEditors=()=>isTouch?[
    {id:'pkg:com.adobe.lrmobile',name:'Adobe Lightroom',detail:'支持单张与批量',source:'detected',supportsMultiple:true,installed:true},
    {id:'pkg:com.xt.retouch',name:'醒图',detail:'仅支持单张',source:'detected',supportsMultiple:false,installed:true},
    {id:'pkg:com.niksoftware.snapseed',name:'Snapseed',detail:'仅支持单张',source:'detected',supportsMultiple:false,installed:true}
  ]:[
    {id:'detected:lightroom-classic',name:'Adobe Lightroom Classic',detail:'Lightroom.exe',source:'detected',supportsMultiple:true,installed:true},
    {id:'detected:photoshop',name:'Adobe Photoshop',detail:'Photoshop.exe',source:'detected',supportsMultiple:true,installed:true},
    {id:'detected:xingtu',name:'醒图',detail:'Xingtu.exe',source:'detected',supportsMultiple:true,installed:true}
  ];

  function onlineItems(){return activeItems.filter(p=>!p.offline&&!p.trashed)}

  function setState(next){
    state=next;
    dialog.dataset.state=next;
    const prep=next==='preparing';
    $('editorBody').inert=prep;
    $('editorFoot').inert=prep;
    $('editorProgress').hidden=!prep;
  }

  function showError(text){
    const box=$('editorError');
    box.hidden=!text;
    $('editorErrorText').textContent=text||'';
  }

  function renderHeader(){
    const online=onlineItems();
    const skipped=activeItems.length-online.length;
    const thumb=$('editorThumb');
    const summary=$('editorSummary');
    if(activeItems.length===1){
      const p=activeItems[0];
      const url=source?source(p):p.src;
      if(url){thumb.src=url;thumb.hidden=false}else thumb.hidden=true;
      const parts=[];
      if(isRaw(p))parts.push('RAW');
      const bytes=p.bytes!=null?p.bytes:(p.mb!=null?Math.round(p.mb*1048576):0);
      if(bytes>0)parts.push(fmtSize(bytes));
      if(p.kind==='smb')parts.push('SMB');
      else if(p.kind==='webdav')parts.push('WebDAV');
      summary.innerHTML='<b>'+esc(p.file)+'</b>'+(parts.length?'<small>'+esc(parts.join(' · '))+'</small>':'');
    }else{
      thumb.hidden=true;
      thumb.removeAttribute('src');
      const totalBytes=online.reduce((s,p)=>s+(p.bytes!=null?p.bytes:(p.mb!=null?Math.round(p.mb*1048576):0)),0);
      const rawCount=online.filter(isRaw).length;
      const parts=[];
      if(totalBytes>0)parts.push('共 '+fmtSize(totalBytes));
      if(rawCount>0)parts.push('含 '+rawCount+' 张 RAW');
      if(skipped>0)parts.push(skipped+' 张离线将跳过');
      summary.innerHTML='<b>已选 '+activeItems.length+' 张照片</b>'+(parts.length?'<small>'+esc(parts.join(' · '))+'</small>':'');
    }

    const notes=[];
    if(skipped>0)notes.push(skipped+' 张照片离线，将跳过。');
    if(isTouch){
      if(online.some(isRemote))notes.push('原图会先临时复制到本机，修图软件只读取副本，不会改动 NAS 原图。');
    }else{
      notes.push('修图软件直接打开原图，保存会覆盖原文件。');
    }
    $('editorNote').hidden=!notes.length;
    $('editorNoteText').textContent=notes.join(' ');

    if(!isTouch){
      const single=online.length===1;
      $('editorOpenWith').disabled=!single;
      $('editorOpenWith').title=single?(mac?'用系统打开方式选择应用':'用 Windows 打开方式选择应用'):'仅单张可用';
      $('editorReveal').textContent=single?'在'+revealName+'中显示':'打开所在文件夹';
    }
  }

  function renderList(){
    const ul=$('editorList'),empty=$('editorEmpty');
    const online=onlineItems();
    const multi=online.length>1;
    if(loading&&!editors.length){
      ul.innerHTML='';
      empty.hidden=false;
      empty.querySelector('strong').textContent='正在识别修图软件…';
      $('editorEmptyText').textContent=isTouch?'正在查找手机已安装的修图应用。':'正在检测常见修图软件。';
      return;
    }
    if(!editors.length){
      ul.innerHTML='';
      empty.hidden=false;
      empty.querySelector('strong').textContent='未识别到修图软件';
      $('editorEmptyText').textContent=isTouch
        ?'点下方「系统分享」可选择任意已安装的修图应用。'
        :'添加常用修图软件的 '+(mac?'.app':'.exe')+'，或用系统打开方式选择一次。';
      return;
    }
    empty.hidden=true;
    ul.innerHTML=editors.map(e=>{
      const missing=!e.installed;
      const singleOnly=multi&&!e.supportsMultiple;
      const disabled=missing||singleOnly;
      const tag=missing?'路径失效':singleOnly?'仅支持单张':e.id===lastEditorId?'上次使用':e.source==='custom'?'自定义':'已自动识别';
      const sub=missing?'程序文件不存在，可移除后重新添加'
        :singleOnly?'已选多张时不可用，可改用系统分享'
        :(e.detail||(e.source==='custom'?'自定义程序':'已自动识别'));
      const confirming=pendingRemove===e.id;
      const removeBtn=!isTouch&&e.source==='custom'
        ?'<button class="editorRemove" data-remove="'+esc(e.id)+'"'+(confirming?' data-confirm="1"':'')+' aria-label="移除 '+esc(e.name)+'">'+(confirming?'确认移除':'移除')+'</button>'
        :'';
      return '<li class="editorItem">'+
        '<button class="editorApp" data-editor="'+esc(e.id)+'"'+(disabled?' aria-disabled="true"':'')+' title="'+esc(e.name+(e.detail?' · '+e.detail:''))+'">'+
        '<span><b>'+esc(e.name)+'</b><small>'+esc(sub)+'</small></span>'+
        '<span class="editorTag">'+esc(tag)+'</span>'+
        '</button>'+removeBtn+'</li>';
    }).join('');
  }

  function openDialog(){
    if(locked())return message('正在核对回收站，请稍后');
    const items=getItems();
    if(!items.length||inBin())return;
    const online=items.filter(p=>!p.offline&&!p.trashed);
    if(!online.length){
      return message('所选 '+items.length+' 张照片全部离线，请重新连接目录后刷新。');
    }
    activeItems=items;
    pendingRemove=null;
    closeAfterCancel=false;
    showError('');
    setState('ready');
    renderHeader();
    if(send){
      loading=true;
      renderList();
      send('listEditors');
    }else{
      editors=demoEditors();
      lastEditorId=lastEditorId||editors[0]?.id||null;
      renderList();
    }
    if(!dialog.open)dialog.showModal();
    $('editorBody').scrollTop=0;
  }

  function closeDialog(){
    if(!dialog.open)return;
    pendingRemove=null;
    setState('closed');
    dialog.close();
    btn.focus({preventScroll:true});
  }

  function handleBack(){
    if(!dialog.open)return false;
    if(state==='preparing'){
      closeAfterCancel=true;
      if(send)send('cancelEditor');
      else closeDialog();
      return true;
    }
    closeDialog();
    return true;
  }

  function launch(editorId){
    if(state==='preparing')return;
    const online=onlineItems();
    if(!online.length){showError('所选照片离线或已变化，请刷新图库后重试');return}
    showError('');
    if(!send){
      const hit=editors.find(e=>e.id===editorId);
      const label=editorId==='openWith'?'系统打开方式':editorId==='reveal'?revealName:editorId==='systemShare'?'系统分享':(hit?.name||'修图软件');
      if(hit)lastEditorId=hit.id;
      closeDialog();
      message('演示模式 · 将在 '+label+' 中打开 '+online.length+' 张照片');
      return;
    }
    if(isTouch&&(online.some(isRemote)||online.length>1)){
      setState('preparing');
      closeAfterCancel=false;
      $('editorProgressLabel').textContent=online.some(isRemote)
        ?'正在从 NAS 准备原图 (0/'+online.length+')…'
        :'正在准备照片 (0/'+online.length+')…';
      $('editorBar').max=online.length;
      $('editorBar').value=0;
      $('editorProgressFile').textContent=online[0].file||'';
    }
    send('openEditor',{editorId,items:online.map(p=>({id:p.id,version:p.version}))});
  }

  btn.onclick=openDialog;
  $('editorClose').onclick=handleBack;
  $('editorCancel').onclick=()=>{
    if(state!=='preparing')return;
    closeAfterCancel=false;
    if(send)send('cancelEditor');
    else setState('ready');
  };
  $('editorAdd').onclick=()=>{
    if(state==='preparing')return;
    showError('');
    if(send)send('addEditor');
    else message('演示模式 · 桌面版可从此处选择 '+(mac?'.app':'.exe')+' 程序');
  };
  $('editorOpenWith').onclick=()=>{if(!$('editorOpenWith').disabled)launch('openWith')};
  $('editorReveal').onclick=()=>launch('reveal');
  $('editorShare').onclick=()=>launch('systemShare');

  $('editorList').onclick=e=>{
    const rm=e.target.closest('[data-remove]');
    if(rm){
      const id=rm.dataset.remove;
      if(pendingRemove!==id){
        pendingRemove=id;
        renderList();
        return;
      }
      pendingRemove=null;
      if(send)send('removeEditor',{id});
      else{editors=editors.filter(x=>x.id!==id);renderList()}
      return;
    }
    const app=e.target.closest('[data-editor]');
    if(!app)return;
    pendingRemove=null;
    const id=app.dataset.editor;
    const item=editors.find(x=>x.id===id);
    if(!item)return;
    if(!item.installed){
      showError(item.name+' 的程序文件已不存在，请移除后重新添加。');
      return;
    }
    if(onlineItems().length>1&&!item.supportsMultiple){
      showError(item.name+' 仅支持单张接收，请单选照片或改用下方「系统分享」。');
      return;
    }
    launch(id);
  };

  // Non-destructive backdrop dismiss when idle; ignored during active NAS download.
  function onBackdrop(e){
    if(e.target!==dialog)return false;
    const r=dialog.getBoundingClientRect();
    return e.clientX<r.left||e.clientX>=r.right||e.clientY<r.top||e.clientY>=r.bottom;
  }
  let pressedOutside=false;
  dialog.addEventListener('pointerdown',e=>{pressedOutside=state!=='preparing'&&onBackdrop(e)});
  dialog.addEventListener('pointercancel',()=>{pressedOutside=false});
  dialog.addEventListener('click',e=>{
    if(pressedOutside&&state!=='preparing'&&onBackdrop(e))closeDialog();
    pressedOutside=false;
  });
  dialog.addEventListener('cancel',e=>{
    e.preventDefault();
    handleBack();
  });

  if(window.chrome?.webview){
    window.chrome.webview.addEventListener('message',({data:{type,data}})=>{
      if(type==='editorsList'){
        loading=false;
        editors=Array.isArray(data?.editors)?data.editors:[];
        lastEditorId=data?.lastEditorId||null;
        if(dialog.open&&state!=='preparing')renderList();
      }else if(type==='editorProgress'){
        if(!dialog.open)return;
        if(state!=='preparing')setState('preparing');
        const done=data?.done??0,total=Math.max(1,data?.total??1);
        $('editorProgressLabel').textContent=(data?.remote?'正在从 NAS 准备原图':'正在准备照片')+' ('+done+'/'+total+')…';
        $('editorBar').max=total;
        $('editorBar').value=done;
        $('editorProgressFile').textContent=data?.file||'';
      }else if(type==='editorResult'){
        if(data?.lastEditorId!==undefined)lastEditorId=data.lastEditorId;
        if(data?.cancelled){
          if(closeAfterCancel)closeDialog();
          else setState('ready');
          closeAfterCancel=false;
          message('已取消准备，未打开修图软件。');
          return;
        }
        if(data?.ok){
          closeDialog();
          const name=data.editorName||'修图软件';
          if(name==='访达')message('已在访达中显示');
          else if(name==='资源管理器')message('已在资源管理器中显示');
          else if(name==='系统打开方式')message('已调用系统打开方式');
          else if(name==='系统分享')message('已打开系统分享'+(data.skipped?'，跳过 '+data.skipped+' 张离线':''));
          else message('已在 '+name+' 中打开 '+data.launched+' 张'+(data.skipped?'，跳过 '+data.skipped+' 张离线':''));
        }else{
          setState('ready');
          showError(data?.error||'无法打开修图软件，请确认程序是否已安装。');
        }
      }
    });
  }

  window.photoDeskEditorBack=handleBack;

  return function syncShortcut(){
    const items=getItems();
    btn.hidden=inBin()||!items.length;
    if(btn.hidden)return;
    const online=items.filter(p=>!p.offline&&!p.trashed);
    const allOffline=items.length>0&&online.length===0;
    btn.setAttribute('aria-disabled',String(allOffline||locked()));
    btn.title=allOffline?'所选照片全部离线，无法修图'
      :items.length>1?'去修图 · 已选 '+items.length+' 张'+(isTouch?'':' · E')
      :'去修图'+(isTouch?'':' · E');
    btn.setAttribute('aria-label',btn.title);
  };
}
