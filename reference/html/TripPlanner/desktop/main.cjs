'use strict';
const {app,BrowserWindow,ipcMain,dialog,Menu,shell,session}=require('electron');
const path=require('node:path');
const fs=require('node:fs/promises');
const {pathToFileURL}=require('node:url');
const {TripStore,safeName}=require('./store.cjs');
let window,store,closing=false;
const pendingFiles=process.argv.filter(x=>typeof x==='string'&&path.isAbsolute(x)&&x.toLowerCase().endsWith('.trip'));
const pagePath=path.join(__dirname,'..','index.html');
const pageURL=pathToFileURL(pagePath).href;
if(process.env.TRIP_TEST_DATA_DIR)app.setPath('userData',process.env.TRIP_TEST_DATA_DIR);
app.setName('旅行规划');
const lock=app.requestSingleInstanceLock();if(!lock){app.quit();}else{
 app.on('second-instance',async(_event,argv)=>{if(window){if(window.isMinimized())window.restore();window.focus();const file=argv.find(x=>path.isAbsolute(x)&&x.toLowerCase().endsWith('.trip'));if(file){try{window.webContents.send('trip:external-file',file);}catch(e){dialog.showErrorBox('无法打开项目',e.message);}}}});
 app.whenReady().then(async()=>{
   const root=process.env.TRIP_TEST_DATA_DIR?path.join(process.env.TRIP_TEST_DATA_DIR,'projects'):path.join(app.getPath('documents'),'旅行规划');
   const index=path.join(app.getPath('userData'),'workspace-v2.json');
   store=new TripStore(root,index,file=>shell.trashItem(file));
   session.defaultSession.webRequest.onBeforeRequest({urls:['http://*/*','https://*/*']},(_d,callback)=>callback({cancel:true}));
   window=new BrowserWindow({width:1440,height:1000,minWidth:900,minHeight:650,title:'旅行规划',backgroundColor:process.platform==='win32'&&Number(require('node:os').release().split('.')[2])>=22000?'#00000000':'#eaf0f8',...(process.platform==='win32'&&Number(require('node:os').release().split('.')[2])>=22000?{backgroundMaterial:'mica'}:{}),titleBarStyle:'hidden',titleBarOverlay:{color:'#eaf0f8',symbolColor:'#29435e',height:40},icon:path.join(__dirname,'..','assets','icon.png'),autoHideMenuBar:true,show:false,webPreferences:{preload:path.join(__dirname,'preload.cjs'),contextIsolation:true,nodeIntegration:false,sandbox:true,spellcheck:false}});
   Menu.setApplicationMenu(null);
   window.webContents.setWindowOpenHandler(()=>({action:'deny'}));
   window.webContents.on('will-navigate',(e,url)=>{if(url!==pageURL)e.preventDefault();});
   const handler=(name,fn)=>ipcMain.handle(name,async(event,...args)=>{if(event.sender!==window.webContents||event.senderFrame!==window.webContents.mainFrame)throw Error('无效窗口请求。');try{return await fn(...args);}catch(e){return{error:e.message||String(e)};}});
   handler('trip:load',async()=>{const r=await store.load();for(const file of pendingFiles.splice(0)){try{const opened=await store.open(file);r.workspace=opened.workspace;const i=r.projects.findIndex(p=>p.id===opened.project.id);if(i<0)r.projects.push(opened.project);else r.projects[i]=opened.project;}catch(e){r.notices.push(e.message);}}return r;});
   handler('trip:save',(project,folderId)=>store.saveProject(project,folderId));
   handler('trip:organize',data=>store.organize(data));
   handler('trip:delete',id=>store.deleteProject(id));
   handler('trip:open-path',file=>{if(typeof file!=='string'||!path.isAbsolute(file)||!file.toLowerCase().endsWith('.trip'))throw Error('项目路径无效。');return store.open(file);});
   handler('trip:open',async()=>{const r=await dialog.showOpenDialog(window,{title:'打开旅行项目',properties:['openFile'],filters:[{name:'旅行项目',extensions:['trip']}]});if(r.canceled)return{canceled:true};return store.open(r.filePaths[0]);});
   handler('trip:save-as',async p=>{const r=await dialog.showSaveDialog(window,{title:'另存旅行项目',defaultPath:path.join(store.root,safeName(p.name)+'.trip'),filters:[{name:'旅行项目',extensions:['trip']}]});if(r.canceled)return{canceled:true};return store.saveAs(p,r.filePath.toLowerCase().endsWith('.trip')?r.filePath:r.filePath+'.trip');});
   handler('trip:pdf',async({html,title})=>{
     if(typeof html!=='string'||html.length>30*1024*1024||typeof title!=='string')throw Error('导出内容无效。');
     const r=await dialog.showSaveDialog(window,{title:'导出 PDF',defaultPath:path.join(app.getPath('documents'),safeName(title)+'.pdf'),filters:[{name:'PDF文档',extensions:['pdf']}]});if(r.canceled)return{canceled:true};
     const file=r.filePath.toLowerCase().endsWith('.pdf')?r.filePath:r.filePath+'.pdf';
     const exportWindow=new BrowserWindow({show:false,webPreferences:{contextIsolation:true,nodeIntegration:false,sandbox:true,javascript:true}});exportWindow.webContents.setWindowOpenHandler(()=>({action:'deny'}));
     const temp=path.join(app.getPath('temp'),'trip-print-'+Date.now()+'.html');
     try{await fs.writeFile(temp,html,'utf8');await exportWindow.loadFile(temp);await exportWindow.webContents.executeJavaScript('document.fonts.ready.then(()=>true)');const pdf=await exportWindow.webContents.printToPDF({printBackground:true,preferCSSPageSize:true,pageSize:'A4',displayHeaderFooter:false});await fs.writeFile(file,pdf);return{ok:true,path:file};}
     finally{exportWindow.destroy();await fs.unlink(temp).catch(()=>{});}
   });
   window.on('close',async e=>{
     if(closing)return;e.preventDefault();
     try{
       const pending=await window.webContents.executeJavaScript('Boolean(document.querySelector("dialog[open]"))');
       if(pending){const r=await dialog.showMessageBox(window,{type:'question',buttons:['返回编辑','放弃未提交修改并退出'],defaultId:0,cancelId:0,title:'尚有未提交的修改',message:'编辑窗口中的内容尚未保存。'});if(r.response===0)return;}
       await window.webContents.executeJavaScript('window.TripPlatform.flushAll()');
       closing=true;window.destroy();
     }catch(error){const r=await dialog.showMessageBox(window,{type:'error',buttons:['返回程序','仍然退出'],defaultId:0,cancelId:0,title:'项目保存未完成',message:'无法完成保存，建议返回程序并另存项目。',detail:error.message});if(r.response===1){closing=true;window.destroy();}}
   });
   await window.loadFile(pagePath);window.show();
 }).catch(e=>{dialog.showErrorBox('启动失败',e.message);app.quit();});
 app.on('window-all-closed',()=>app.quit());
}
