'use strict';
(()=>{
 const svg=(paths)=>`<svg viewBox="0 0 24 24" fill="none" stroke="currentColor" stroke-width="1.7" stroke-linecap="round" stroke-linejoin="round" aria-hidden="true">${paths}</svg>`;
 const icons={new:svg('<path d="M14 3H6a2 2 0 0 0-2 2v14a2 2 0 0 0 2 2h12a2 2 0 0 0 2-2V9z"/><path d="M14 3v6h6M12 12v6m-3-3h6"/>'),open:svg('<path d="M3 8V5a2 2 0 0 1 2-2h5l2 3h7a2 2 0 0 1 2 2v3M3 8h16a2 2 0 0 1 2 2l-2 9H4L2 10a2 2 0 0 1 1-2z"/>'),folder:svg('<path d="M3 7V5h7l2 3h9v12H3zM12 11v6m-3-3h6"/>'),file:svg('<path d="M14 3H6v18h12V7zM14 3v5h4M9 12h6m-6 4h6"/>'),panel:svg('<rect x="3" y="4" width="18" height="16" rx="2"/><path d="M9 4v16m4-11 3 3-3 3"/>'),chevron:svg('<path d="m9 5 7 7-7 7"/>')};
 window.addEventListener('DOMContentLoaded',()=>{
  if(!window.tripDesktop)return;
  document.querySelector('.side-commands [data-act=new]>span').innerHTML=icons.new;
  document.querySelector('.side-commands [data-act=open]>span').innerHTML=icons.open;
  document.querySelector('#new-folder>span').innerHTML=icons.folder;
  document.querySelector('#collapse-sidebar').innerHTML=icons.panel;
  const tree=document.querySelector('#project-tree');
  const decorate=()=>{tree.querySelectorAll('.file-mark:not([data-icon])').forEach(el=>{el.dataset.icon='true';el.innerHTML=icons.file;});tree.querySelectorAll('.folder-toggle>span:not([data-icon])').forEach(el=>{el.dataset.icon='true';el.className='nav-chevron';el.innerHTML=icons.chevron;});};
  new MutationObserver(decorate).observe(tree,{subtree:true,childList:true});decorate();
 });
})();
