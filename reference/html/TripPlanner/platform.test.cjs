'use strict';
const test=require('node:test'),assert=require('node:assert/strict'),fs=require('node:fs'),vm=require('node:vm'),M=require('./model.js');
test('save-as recovers from failed autosave without overwriting external file',async()=>{
 const p=M.create('保存测试'),status={};let writes=0,saved;
 const context={TripModel:M,document:{querySelector:()=>status},setTimeout:()=>1,clearTimeout(){},window:{tripDesktop:{save:async()=>{writes++;return{error:'外部修改'};},saveAs:async project=>{saved=M.clone(project);return{record:{id:p.id,path:'copy.trip',folderId:null}};}}}};
 vm.createContext(context);const source=fs.readFileSync(__dirname+'/platform.js','utf8').replace('return{desktop,','app={getProject:()=>fixture,notify(){}};return{desktop,');context.fixture=p;vm.runInContext(source,context);
 const api=context.window.TripPlatform;api.changed(p);await assert.rejects(api.flushAll(),/外部修改/);assert.match(status.textContent,/保存失败/);await api.saveAs();assert.deepEqual(saved,p);assert.equal(writes,1);assert.equal(status.textContent,'已保存');
});
