'use strict';
(() => {
  // The local page receives one channel, scoped by the native host to its HTTPS origin.
  let port;
  const queue=[], listeners=new Set();
  window.chrome=window.chrome||{};
  window.chrome.webview={
    android:true,
    postMessage(message){
      const text=JSON.stringify(message);
      if(port)port.postMessage(text);else queue.push(text);
    },
    addEventListener(type,fn){if(type==='message')listeners.add(fn)},
    removeEventListener(type,fn){if(type==='message')listeners.delete(fn)}
  };
  window.addEventListener('message',event=>{
    if(port||event.data!=='PhotoDesk'||event.ports.length!==1)return;
    port=event.ports[0];
    port.onmessage=event=>{
      const data=JSON.parse(event.data);
      for(const listener of listeners)listener({data});
    };
    for(const message of queue)port.postMessage(message);
    queue.length=0;
  });

  // Older system WebViews (including the Android 11 emulator).
  if(!Element.prototype.replaceChildren)Element.prototype.replaceChildren=function(...nodes){
    this.textContent='';this.append(...nodes);
  };
  if(!Array.prototype.at)Object.defineProperty(Array.prototype,'at',{
    value:function(index){return this[index<0?this.length+index:index]}
  });
})();
