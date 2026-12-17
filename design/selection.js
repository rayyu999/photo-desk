// Shared by the offline samples and the WebView2 desktop app. Selection belongs
// to the ordered result set, never to the subset of cards mounted on screen.
class PhotoSelection {
  constructor(idOf) { this.idOf=idOf; this.clear(); }
  clear() { this.ids=new Map(); this.anchor=undefined; }
  get many() { return this.ids.size>1; }
  has(id,focus) { return this.many?this.ids.has(id):focus===id; }
  replace(photos) { this.ids=new Map(photos.map(p=>[this.idOf(p),p.version])); }
  all(rows,focus) { this.replace(rows); this.anchor=focus; }
  pick(rows,focus,id,{ctrlKey,shiftKey,metaKey,target}={}) {
    if(metaKey&&window.photoDeskMac)ctrlKey=true;
    const at=target=>rows.findIndex(p=>this.idOf(p)===target);
    if(shiftKey){
      if(this.anchor==null)this.anchor=focus;
      const start=at(this.anchor),end=at(id);
      if(start>=0&&end>=0){
        const range=rows.slice(Math.min(start,end),Math.max(start,end)+1);
        if(!ctrlKey)this.ids.clear();
        for(const p of range)this.ids.set(this.idOf(p),p.version);
        return id;
      }
    }
    this.anchor=id;
    if(!ctrlKey&&!target?.closest('.check')){this.ids.clear();return id}
    if(!this.many)this.replace(rows.filter(p=>this.idOf(p)===focus));
    if(this.ids.has(id)){
      if(this.many)this.ids.delete(id);
      this.anchor=this.ids.has(focus)?focus:[...this.ids.keys()].at(-1);
      return this.anchor;
    }
    this.ids.set(id,rows[at(id)].version);
    return id;
  }
  reconcile(rows,focus) {
    if(!this.many){this.clear();return focus}
    // A rescan may replace a file under the same ID. Never silently add the
    // replacement, later scan results or hidden rows to a previous selection.
    this.replace(rows.filter(p=>this.ids.has(this.idOf(p))&&this.ids.get(this.idOf(p))===p.version));
    if(this.ids.size&&!this.ids.has(focus))focus=this.ids.keys().next().value;
    if(!this.ids.has(this.anchor))this.anchor=focus;
    return focus;
  }
  items(rows,active) {
    return this.many?rows.filter(p=>this.ids.has(this.idOf(p))):active?[active]:[];
  }
  paint(node,id,focus) {
    const yes=this.has(id,focus);
    node.classList.toggle('selected',yes);
    node.classList.toggle('current',id===focus);
    node.setAttribute('aria-pressed',String(yes));
  }
  footer(items) {
    const el=id=>document.getElementById(id);
    const rating=items.every(p=>p.stars===items[0].stars)?items[0]?.stars:null;
    el('fileInfo').hidden=this.many;
    el('selectionInfo').hidden=!this.many;
    el('rating').classList.toggle('mixed',rating===null);
    el('rating').setAttribute('aria-label',this.many?
      '为选中的 '+items.length+' 张照片评分'+(rating===null?'，当前评分不同':''):'为当前照片评分');
    if(this.many){
      el('selectionCount').textContent='已选 '+items.length+' 张';
      const mb=items.reduce((sum,p)=>sum+(p.mb??p.bytes/1048576),0);
      const offline=items.filter(p=>p.offline).length;
      el('selectionSize').textContent='共 '+mb.toFixed(1)+' MB'+(offline?' · '+offline+' 张离线':'');
    }
    return rating;
  }
  static matches(stars,filter) {
    if(filter==='-1')return true;
    if(filter.startsWith('only'))return stars===Number(filter.slice(4));
    if(filter.startsWith('below'))return stars>0&&stars<Number(filter.slice(5));
    return filter==='0'?stars===0:stars>=Number(filter);
  }
}
