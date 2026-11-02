'use strict';
window.TripDrag={attach(core){
  let drag=null,raf=0;
  const modules=()=>[...document.querySelectorAll('#content .module')];
  function place(x,y){
    if(!drag)return;
    drag.x=x;drag.y=y;
    if(!drag.active&&Math.hypot(x-drag.startX,y-drag.startY)<5)return;
    if(!drag.active){
      drag.active=true;const card=drag.el.querySelector('.module-card'),rect=card.getBoundingClientRect(),style=getComputedStyle(card);drag.offsetX=drag.startX-rect.left;drag.offsetY=drag.startY-rect.top;
      drag.ghost=card.cloneNode(true);drag.ghost.classList.add('drag-preview');drag.ghost.style.backgroundColor=style.backgroundColor;drag.ghost.style.borderLeftColor=style.borderLeftColor;const main=card.querySelector('.module-main');drag.ghost.querySelector('.module-main').style.padding=getComputedStyle(main).padding;drag.ghost.setAttribute('aria-hidden','true');drag.ghost.inert=true;
      drag.ghost.style.width=rect.width+'px';document.body.append(drag.ghost);drag.el.classList.add('drag-placeholder');document.body.classList.add('sorting');
      const tick=()=>{if(!drag)return;const velocity=yEdge(drag.y);if(velocity){window.scrollBy(0,velocity);reorder(drag.y);}raf=requestAnimationFrame(tick);};raf=requestAnimationFrame(tick);
    }
    drag.ghost.style.left=(x-drag.offsetX)+'px';drag.ghost.style.top=(y-drag.offsetY)+'px';reorder(y);
  }
  function yEdge(y){return y<65?-10:y>innerHeight-65?10:0;}
  function reorder(y){const others=modules().filter(el=>el!==drag.el),next=others.find(el=>{const r=el.getBoundingClientRect();return y<r.top+r.height/2;});if(drag.el.nextElementSibling===next||!next&&!drag.el.nextElementSibling)return;const before=new Map(others.map(el=>[el,el.getBoundingClientRect().top]));others.forEach(el=>el.getAnimations().forEach(a=>a.cancel()));if(next)next.before(drag.el);else drag.el.parentElement.append(drag.el);for(const el of others){const dy=before.get(el)-el.getBoundingClientRect().top;if(dy)TripMotion.run(el,[{transform:`translateY(${dy}px)`},{transform:'translateY(0)'}],{duration:380,easing:'cubic-bezier(.22,1,.36,1)'});}}
  function finish(cancel=false){if(!drag)return;const current=drag;drag=null;cancelAnimationFrame(raf);current.ghost?.remove();current.el.classList.remove('drag-placeholder');document.body.classList.remove('sorting');if(current.active){const ids=modules().map(el=>el.dataset.itemId);if(!cancel&&ids.join('|')!==current.order.join('|')){const map=new Map(core.day().items.map(b=>[b.id,b]));core.mutate(()=>{core.day().items=ids.map(id=>map.get(id));},'顺序已调整');}else core.render();}}
  document.addEventListener('pointerdown',e=>{const handle=e.target.closest('[data-drag]');if(!handle||e.button!==0||document.querySelector('dialog[open]'))return;e.preventDefault();const el=handle.closest('.module');drag={el,order:modules().map(el=>el.dataset.itemId),startX:e.clientX,startY:e.clientY,x:e.clientX,y:e.clientY,active:false};handle.setPointerCapture?.(e.pointerId);});
  document.addEventListener('pointermove',e=>{if(!drag)return;e.preventDefault();place(e.clientX,e.clientY);},{passive:false});
  document.addEventListener('pointerup',()=>finish());document.addEventListener('pointercancel',()=>finish(true));
  document.addEventListener('keydown',e=>{if(drag&&e.key==='Escape'){e.preventDefault();finish(true);}});window.addEventListener('blur',()=>finish(true));
}};
