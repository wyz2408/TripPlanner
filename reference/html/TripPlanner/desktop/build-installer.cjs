// Build an unsigned per-user Windows installer without running Windows programs.
'use strict';
const fs=require('node:fs/promises'),path=require('node:path'),os=require('node:os'),{execFileSync}=require('node:child_process');
(async()=>{
 const root=path.resolve(__dirname,'..'),out=path.resolve(root,'../desktop-build'),app=path.join(out,'win-unpacked');
 if(!process.argv.includes('--reuse-app'))execFileSync(process.execPath,[require.resolve('electron-builder/cli.js'),'--win','--x64','--dir','--publish','never'],{cwd:root,stdio:'inherit'});
 const {getMakeNsisPath}=require('app-builder-lib/out/toolsets/windows');const nsis=await getMakeNsisPath();
 const compiler=nsis.path;
 const scratch=await fs.mkdtemp(path.join(os.tmpdir(),'trip-installer-')),manifest=[];
 async function walk(dir){for(const f of await fs.readdir(dir,{withFileTypes:true})){const full=path.join(dir,f.name),rel=path.relative(app,full).split(path.sep).join('\\');if(f.isDirectory()){await walk(full);manifest.push(`RMDir "$INSTDIR\\${rel}"`);}else manifest.push(`Delete "$INSTDIR\\${rel}"`);}}
 await walk(app);await fs.writeFile(path.join(scratch,'uninstall-files.nsh'),manifest.join('\n'));
 execFileSync(compiler,['-V2','-INPUTCHARSET','UTF8',`-DAPP_DIR=${app}`,`-DOUTPUT_FILE=${path.join(out,'TripPlanner-Setup-1.0.0-x64.exe')}`,`-DUNINSTALL_FILES=${path.join(scratch,'uninstall-files.nsh')}`,path.join(root,'assets/installer.nsi')],{stdio:'inherit',env:{...process.env,...nsis.env}});
 console.log('Installer ready: '+path.join(out,'TripPlanner-Setup-1.0.0-x64.exe'));
})().catch(e=>{console.error(e);process.exitCode=1;});
