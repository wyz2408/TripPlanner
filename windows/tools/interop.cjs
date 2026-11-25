const fs=require('node:fs'),path=require('node:path');
const [root,file]=process.argv.slice(2),M=require(path.join(root,process.argv[4]==='current'?'web/js/model.js':'reference/html/TripPlanner/model.js'));
const p=M.read(fs.readFileSync(file,'utf8'));p.notes='JavaScript往返修改';fs.writeFileSync(path.join(root,'windows/artifacts/tests/javascript.trip'),M.write(p),'utf8');
