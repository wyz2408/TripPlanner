'use strict';
const test=require('node:test'),assert=require('node:assert/strict'),fs=require('node:fs'),vm=require('node:vm'),M=require('./model.js');
test('1.0.0 version, shared model and dragging, no duplicate sidebar logo',()=>{
 assert.equal(M.APP_VERSION,'1.0.0');assert.equal(require('./package.json').version,'1.0.0');
 for(const f of ['model.js','drag.js','motion.js','budget.js','platform.js'])assert.equal(fs.readFileSync(__dirname+'/'+f,'utf8'),fs.readFileSync(__dirname+'/../web081/'+f,'utf8'),f);
 const html=fs.readFileSync(__dirname+'/index.html','utf8'),side=html.slice(html.indexOf('<aside id="sidebar"'),html.indexOf('<main id="main"'));assert(!side.includes('<img'));assert(html.includes('<header id="window-titlebar"><img'));
 const css=fs.readFileSync(__dirname+'/ui.css','utf8');assert(css.includes('.desktop .topbar{position:fixed;top:39px;left:var(--side);right:0;'));assert(css.includes('.desktop #workspace{padding-top:58px}'));
});
test('module menu follows its actual anchor and releases scroll listeners',()=>{
 const source=fs.readFileSync(__dirname+'/app.js','utf8');const fn=source.slice(source.indexOf('function menu('),source.indexOf('function setProject('));let y=100,removed=0;const listeners=new Map(),m={style:{},isConnected:true,offsetWidth:160,offsetHeight:200,setAttribute(){},append(){},querySelector(){return{focus(){}}},remove(){this.isConnected=false;removed++;}};
 const c={document:{createElement:()=>m,body:{append(){}},activeElement:null},window:{scrollX:0,scrollY:0,addEventListener:(k,f)=>listeners.set(k,f),removeEventListener:k=>listeners.delete(k)},TripMotion:{openMenu(){}},$:()=>null,$$:()=>[],requestAnimationFrame:f=>{f();return 1},cancelAnimationFrame(){},innerWidth:900,innerHeight:700,notify(){}};
 vm.createContext(c);vm.runInContext(fn,c);const anchor={isConnected:true,getBoundingClientRect:()=>({left:200,top:y,bottom:y+80})};c.menu(220,180,[],anchor);y=60;listeners.get('scroll')();assert.equal(m.style.top,'140px');m.remove();assert.equal(removed,1);assert.equal(listeners.size,0);
});
