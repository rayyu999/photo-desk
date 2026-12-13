// Preserve the original 0–100 scale. Above it, reduce the column count
// relative to the actual grid width so even a wide monitor can reach one.
const thumbnailSize = (() => {
  const slider=document.getElementById('size');
  const previousMax=100;
  function fill(){
    slider.style.setProperty('--fill',100*slider.valueAsNumber/Number(slider.max)+'%');
  }
  function columns(width,gap,limit){
    const value=slider.valueAsNumber;
    const target=innerWidth<610?155:innerWidth<=820?212:innerWidth<1060?222:253;
    const unit=target*(.65+Math.min(value,previousMax)*.008);
    const base=Math.max(1,Math.min(9,Math.round((width+gap)/(unit+gap)),limit));
    const extra=Math.max(0,value-previousMax)/(Number(slider.max)-previousMax);
    const count=Math.round(base-(base-1)*extra);
    const text='每行 '+count+' 张';
    slider.setAttribute('aria-valuetext',text);
    slider.parentElement.title='缩略图大小 · '+text;
    return count;
  }
  slider.addEventListener('input',fill);
  fill();
  return {columns,fill,get enlarged(){return slider.valueAsNumber>previousMax}};
})();
