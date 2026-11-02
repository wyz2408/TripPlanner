'use strict';
const {contextBridge,ipcRenderer}=require('electron');
contextBridge.exposeInMainWorld('tripDesktop',{
 onExternalFile:callback=>ipcRenderer.on('trip:external-file',(_event,file)=>callback(file)),
 load:()=>ipcRenderer.invoke('trip:load'),save:(project,folderId)=>ipcRenderer.invoke('trip:save',project,folderId),
 organize:data=>ipcRenderer.invoke('trip:organize',data),deleteProject:id=>ipcRenderer.invoke('trip:delete',id),
 open:()=>ipcRenderer.invoke('trip:open'),openPath:file=>ipcRenderer.invoke('trip:open-path',file),
 saveAs:project=>ipcRenderer.invoke('trip:save-as',project),exportPDF:payload=>ipcRenderer.invoke('trip:pdf',payload)
});
