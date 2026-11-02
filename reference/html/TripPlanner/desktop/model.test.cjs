'use strict';
const {test}=require('node:test'),assert=require('node:assert/strict'),fs=require('node:fs/promises'),os=require('node:os'),path=require('node:path'),vm=require('node:vm');
const M=require('../model.js'),{TripStore}=require('./store.cjs');
test('desktop save, reopen, folders, duplicate, save-as, conflicts and deletion without backups',async()=>{
 const root=await fs.mkdtemp(path.join(os.tmpdir(),'trip-test-'));try{
 const index=path.join(root,'workspace.json'),store=new TripStore(root,index,async f=>fs.unlink(f));await store.load();
 const p=M.create('新项目');await store.saveProject(p);p.notes='已编辑';await store.saveProject(p);
 const fresh=new TripStore(root,index,async f=>fs.unlink(f));assert.equal((await fresh.load()).projects[0].notes,'已编辑');
 const w=M.clone(fresh.workspace);w.folders=[{id:'folder-1',name:'我的行程'}];await fresh.organize({folders:w.folders,ui:w.ui,placements:[{id:p.id,folderId:'folder-1'}]});
 const copy=M.duplicate(p);await fresh.saveProject(copy,'folder-1');const target=path.join(root,'另存.trip');await fresh.saveAs(copy,target);assert.equal(M.read(await fs.readFile(target,'utf8')).id,copy.id);
 const original=fresh.workspace.records.find(r=>r.id===p.id).path;await fs.appendFile(original,' ');p.notes='不能覆盖';await assert.rejects(fresh.saveProject(p),/外部修改/);
 await fresh.deleteProject(copy.id);assert(!fresh.workspace.records.some(r=>r.id===copy.id));assert(!(await fs.readdir(root)).some(x=>/\.bak|\.tmp$/.test(x)));
 await assert.rejects(fresh.open(await (async()=>{const f=path.join(root,'old.trip');await fs.writeFile(f,JSON.stringify({format:'trip-planner',version:3,project:p}));return f;})()),new RegExp(M.OLD));
 }finally{await fs.rm(root,{recursive:true,force:true});}
});
test('all PDF document modes build with the current model',async()=>{
 const p=M.create('三日行程');for(let i=0;i<3;i++){const d={id:M.uid(),date:`2026-10-${10+i}`,city:'杭州',notes:'备注',items:[]};p.days.push(d);for(const type of Object.keys(M.types)){const b=M.newItem(type,p,d.id);if(type==='stay')b.place='湖畔酒店';else if(type==='transport'){b.legs[0].from='车站';b.legs[0].to='酒店';}else b.name='行程';d.items.push(b);}}
 const ctx={window:{addEventListener(){}},TripModel:M,document:{querySelector(){}},URL,location:{href:'file:///app/index.html'}};vm.createContext(ctx);vm.runInContext(await fs.readFile(path.join(__dirname,'../print.js'),'utf8'),ctx);
 for(const mode of ['itinerary','overview','budget','bookings']){const html=ctx.window.TripPrint.build(p,{mode,range:'all',costs:true,notes:true,newpage:true},p.days[0].id);assert(html.includes('三日行程'));assert(!html.includes('NaN'));}
});
