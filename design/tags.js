'use strict';
// Shared tag helpers and the single/batch tag dialog for the prototype and both apps.
window.PhotoTags=(()=>{
const MAX_COUNT=30, MAX_LENGTH=32;
const SEPARATORS=/[,，、;；\r\n]+/;
const byZh=new Intl.Collator('zh-Hans-CN',{numeric:true,sensitivity:'base'});
const esc=s=>String(s??'').replace(/[&<>"']/g,c=>({'&':'&amp;','<':'&lt;','>':'&gt;','"':'&quot;',"'":'&#39;'}[c]));

function clean(raw){
  return String(raw??'').normalize('NFKC')
    .replace(/[\u0000-\u001f\u007f-\u009f]/g,ch=>/\s/.test(ch)?' ':'')
    .replace(/\s+/g,' ').trim();
}
const key=tag=>clean(tag).toLowerCase();
function has(tags,tag){
  const k=key(tag);
  return (tags||[]).some(t=>key(t)===k);
}
function withTag(tags,tag){
  if(has(tags,tag))return (tags||[]).slice();
  return [...(tags||[]),tag];
}
function withoutTag(tags,tag){
  const k=key(tag);
  return (tags||[]).filter(t=>key(t)!==k);
}
function parse(text){
  const parts=String(text??'').split(SEPARATORS);
  const tags=[],seen=new Set();
  for(const part of parts){
    const tag=clean(part);
    if(!tag)continue;
    if(tag.length>MAX_LENGTH)return {tags:[],error:'标签不能超过 '+MAX_LENGTH+' 个字'};
    const k=key(tag);
    if(!seen.has(k)){seen.add(k);tags.push(tag)}
  }
  return {tags,error:null};
}
function summarize(photos){
  const map=new Map();
  for(const p of photos||[]){
    const seen=new Set();
    for(const raw of p.tags||[]){
      const tag=clean(raw);
      if(!tag)continue;
      const k=key(tag);
      if(seen.has(k))continue;
      seen.add(k);
      let entry=map.get(k);
      if(!entry){entry={key:k,count:0,names:new Map()};map.set(k,entry)}
      entry.count++;
      const name=entry.names.get(tag);
      if(name)name.count++;
      else entry.names.set(tag,{name:tag,count:1,order:entry.names.size});
    }
  }
  return Array.from(map.values()).map(entry=>{
    let best=null;
    for(const item of entry.names.values())
      if(!best||item.count>best.count||(item.count===best.count&&item.order<best.order))best=item;
    return {key:entry.key,name:best.name,count:entry.count};
  }).sort((a,b)=>b.count-a.count||byZh.compare(a.name,b.name));
}
function mountDialog(host,handlers){
  if(!host)return {open(){},close(){},refresh(){},isOpen:()=>false};
  const input=host.querySelector('#tagInput'),hint=host.querySelector('#tagHint');
  const list=host.querySelector('#tagSuggest'),titleText=host.querySelector('#tagTitleText');
  const idOf=handlers.idOf||(p=>p.id);
  let ids=[];
  const targets=()=>handlers.resolve(ids).filter(p=>p&&!p.trashed);
  function setError(text,invalid=false){
    hint.textContent=text||'';
    hint.classList.toggle('error',!!text);
    if(invalid)input.setAttribute('aria-invalid','true');
    else input.removeAttribute('aria-invalid');
  }
  function optionRows(ts,filter){
    const rows=summarize(handlers.library());
    const known=new Set(rows.map(r=>r.key));
    for(const p of ts)for(const raw of p.tags||[]){
      const k=key(raw);
      if(!k||known.has(k))continue;
      known.add(k);
      rows.push({key:k,name:raw,count:ts.filter(q=>has(q.tags,k)).length});
    }
    if(!filter)return rows;
    const q=key(filter);
    return rows.filter(r=>r.key.includes(q));
  }
  function stateFor(tagKey,ts){
    if(!ts.length)return 'none';
    const n=ts.filter(p=>has(p.tags,tagKey)).length;
    return n===ts.length?'all':n?'some':'none';
  }
  function render(){
    const ts=targets(),n=ts.length;
    titleText.textContent=n>1?'标签 · 已选 '+n+' 张':'标签';
    const rows=optionRows(ts,input.value.trim());
    list.innerHTML=rows.map(row=>{
      const state=stateFor(row.key,ts),selected=state==='all';
      const action=selected?'从所选照片移除「'+row.name+'」':state==='some'?'为所选照片添加「'+row.name+'」':'为所选照片添加「'+row.name+'」';
      return '<button type="button" class="tagOpt" role="option" aria-selected="'+selected+'" data-tag="'+esc(row.name)+'" data-key="'+esc(row.key)+'" title="'+esc(action)+'">'+
        '<span class="tagOptName">'+esc(row.name)+'</span>'+
        (state==='some'?'<span class="tagPart">部分</span>':'')+
        '<small class="tagCount">'+row.count+' 张</small>'+
        (selected?'<svg class="ico tick" aria-hidden="true"><use href="#check"/></svg>':'')+
        '</button>';
    }).join('');
  }
  function applyChanges(changes,text){
    if(handlers.apply(changes,text)){render();return true}
    render();
    return false;
  }
  function submitInput(){
    const raw=input.value;
    if(!raw.trim()){input.value='';setError('');render();return}
    const parsed=parse(raw);
    if(parsed.error){setError(parsed.error,true);return}
    if(!parsed.tags.length){input.value='';setError('');render();return}
    const ts=targets();
    if(!ts.length)return;
    let anyChange=false;
    const changes=[];
    for(const p of ts){
      let next=(p.tags||[]).slice();
      for(const tag of parsed.tags){
        if(!has(next,tag)){next.push(tag);anyChange=true}
      }
      if(next.length>MAX_COUNT){setError('每张照片最多 '+MAX_COUNT+' 个标签');return}
      changes.push({id:idOf(p),tags:next});
    }
    if(!anyChange){input.value='';setError('');render();input.focus();return}
    const names='「'+parsed.tags.join('、')+'」';
    const text=ts.length>1?'已为 '+ts.length+' 张照片添加标签'+names:'已添加标签'+names;
    if(handlers.apply(changes,text)){
      input.value='';setError('');render();input.focus();
    }else render();
  }
  input.addEventListener('input',()=>{setError('');render()});
  input.addEventListener('keydown',e=>{
    if(e.isComposing||e.keyCode===229)return;
    if(e.key==='Enter'){e.preventDefault();submitInput()}
    else if(e.key==='ArrowDown'){
      const first=list.querySelector('.tagOpt');
      if(first){e.preventDefault();first.focus()}
    }
  });
  list.addEventListener('keydown',e=>{
    const opts=[...list.querySelectorAll('.tagOpt')];
    const at=opts.indexOf(document.activeElement);
    if(at<0)return;
    if(e.key==='ArrowDown'){e.preventDefault();if(opts[at+1])opts[at+1].focus()}
    else if(e.key==='ArrowUp'){e.preventDefault();if(at>0)opts[at-1].focus();else input.focus()}
    else if(e.key==='Home'){e.preventDefault();if(opts[0])opts[0].focus()}
    else if(e.key==='End'){e.preventDefault();if(opts.at(-1))opts.at(-1).focus()}
  });
  list.addEventListener('click',e=>{
    const opt=e.target.closest('.tagOpt');
    if(!opt)return;
    const ts=targets();
    if(!ts.length)return;
    const tag=opt.dataset.tag;
    const add=stateFor(opt.dataset.key,ts)!=='all';
    if(add&&ts.some(p=>!has(p.tags,tag)&&(p.tags||[]).length>=MAX_COUNT)){
      setError('每张照片最多 '+MAX_COUNT+' 个标签');return;
    }
    const changes=ts.map(p=>({id:idOf(p),tags:add?withTag(p.tags,tag):withoutTag(p.tags,tag)}));
    const text=add
      ?(ts.length>1?'已为 '+ts.length+' 张照片添加标签「'+tag+'」':'已添加标签「'+tag+'」')
      :(ts.length>1?'已从 '+ts.length+' 张照片移除标签「'+tag+'」':'已移除标签「'+tag+'」');
    setError('');
    const keepFocus=document.activeElement===opt?opt.dataset.key:null;
    if(applyChanges(changes,text)&&keepFocus){
      const next=list.querySelector('.tagOpt[data-key="'+CSS.escape(keepFocus)+'"]');
      if(next)next.focus();
    }
  });
  const closeBtn=host.querySelector('#tagClose'),done=host.querySelector('#tagDone');
  function open(nextIds){
    ids=Array.from(nextIds||[]);
    input.value='';setError('');
    render();
    if(!host.open)host.showModal();
    input.focus();
  }
  function close(){if(host.open)host.close()}
  closeBtn.onclick=close;
  done.onclick=close;
  host.addEventListener('cancel',e=>{e.preventDefault();close()});
  // Backdrop clicks close the dialog; presses inside padding do not.
  let pressedOutside=false;
  function outside(e){
    if(e.target!==host)return false;
    const r=host.getBoundingClientRect();
    return e.clientX<r.left||e.clientX>=r.right||e.clientY<r.top||e.clientY>=r.bottom;
  }
  host.addEventListener('pointerdown',e=>{pressedOutside=outside(e)});
  host.addEventListener('pointercancel',()=>{pressedOutside=false});
  host.addEventListener('click',e=>{
    if(e.target===host&&pressedOutside&&outside(e))close();
    pressedOutside=false;
  });
  host.addEventListener('close',()=>{
    ids=[];input.value='';setError('');list.innerHTML='';
    handlers.onClose?.();
  });
  return {open,close,refresh:render,isOpen:()=>host.open};
}
return {MAX_COUNT,MAX_LENGTH,esc,clean,key,has,withTag,withoutTag,parse,summarize,compare:(a,b)=>byZh.compare(a,b),mountDialog};
})();
