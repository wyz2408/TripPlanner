const fs=require('node:fs'),path=require('node:path');
const [root,file]=process.argv.slice(2),M=require(path.join(root,'reference/html/TripPlanner/model.js'));
const p=M.read(fs.readFileSync(file,'utf8'));p.notes='JavaScript往返修改';fs.writeFileSync(path.join(root,'artifacts/tests/javascript.trip'),M.write(p),'utf8');
console.log('Original JavaScript v4 validator accepted C# output; returned edited JSON.');
