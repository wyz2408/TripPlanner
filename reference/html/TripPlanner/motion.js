'use strict';

window.TripMotion=(()=>{
  const reduced=()=>matchMedia('(prefers-reduced-motion: reduce)').matches;
  const running=new WeakMap(),EASE='cubic-bezier(.22,1,.36,1)';
  const run=(el,frames,options={})=>{if(!el)return null;running.get(el)?.cancel();if(reduced()||typeof el.animate!=='function')return null;const animation=el.animate(frames,{duration:280,easing:EASE,...options});running.set(el,animation);animation.finished.catch(()=>{}).finally(()=>{if(running.get(el)===animation)running.delete(el);});return animation;};
  let positions=new Map(),view='';
  function before(){if(reduced()){positions.clear();return;}positions=new Map([...document.querySelectorAll('.module')].map(el=>[el.dataset.itemId,el.getBoundingClientRect()]));view=document.querySelector('.tabs .active')?.dataset.tab||'';}
  function after(){if(reduced())return;const current=document.querySelector('.tabs .active')?.dataset.tab||'',modules=[...document.querySelectorAll('.module')];if(current===view&&modules.length){for(const el of modules){const old=positions.get(el.dataset.itemId),now=el.getBoundingClientRect();if(old){const y=old.top-now.top;if(Math.abs(y)>1&&Math.abs(y)<600)run(el,[{transform:`translateY(${y}px)`},{transform:'translateY(0)'}],{duration:300});}else run(el,[{opacity:0,transform:'translateY(6px)'},{opacity:1,transform:'translateY(0)'}],{duration:300});}}else run(document.querySelector('#content'),[{opacity:.85,transform:'translateY(4px)'},{opacity:1,transform:'translateY(0)'}],{duration:300});positions.clear();}
  function openDialog(el){run(el,[{opacity:0,transform:'translateY(6px)'},{opacity:1,transform:'translateY(0)'}],{duration:220});}
  function openMenu(el){run(el,[{opacity:0,transform:'translateY(-5px) scale(.99)'},{opacity:1,transform:'translateY(0) scale(1)'}],{duration:210});}
  const nativeClose=HTMLDialogElement.prototype.close;
  HTMLDialogElement.prototype.close=function(value){if(!this.open||this.dataset.closing)return;if(reduced()){nativeClose.call(this,value);return;}this.dataset.closing='true';const a=run(this,[{opacity:1,transform:'translateY(0) scale(1)'},{opacity:0,transform:'translateY(4px)'}],{duration:180,easing:'cubic-bezier(.4,0,1,1)',fill:'forwards'});if(!a){delete this.dataset.closing;nativeClose.call(this,value);return;}a.finished.catch(()=>{}).then(()=>{delete this.dataset.closing;nativeClose.call(this,value);});};
  return{run,before,after,openDialog,openMenu};
})();
