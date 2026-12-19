const fs=require('node:fs'), path=require('node:path'), zlib=require('node:zlib');
const repo=path.resolve(__dirname,'../../..');
const root=path.join(repo,'local/generated/content/shared');
const output=path.join(repo,'local/generated/research/formation-single-source');
const sample=path.join(repo,'private/research/formation-single-source/cannon.png');
const records=[], sources=[];
function loadReferences(){
 const {PNG}=require('pngjs');
 const read=f=>JSON.parse(fs.readFileSync(path.join(root,f),'utf8').replace(/^\uFEFF/,''));
 const roles=read('illustrations.json'), defs=read('definitions.json'), t=read('textures/textures.json');
 const images=t.library.archives.find(a=>a.id==='g_jinkei').variants.map(v=>v.image);
 const cache=new Map();
 function get(id){
  const ref=images.find(m=>m.id===id);
  const file=path.join(root,'textures',t.files[ref.file].path);
  if(!cache.has(file))cache.set(file,PNG.sync.read(fs.readFileSync(file)));
  const atlas=cache.get(file), buf=Buffer.alloc(ref.width*ref.height*3);
  for(let y=0;y<ref.height;y++)for(let x=0;x<ref.width;x++){
   const pos=((y+ref.y)*atlas.width+x+ref.x)*4;
   for(let k=0;k<3;k++)buf[(y*ref.width+x)*3+k]=atlas.data[pos+k];
  }
  return buf;
 }
 for(const f of defs.information.formations){
  if(!roles['catalog-formation-'+f.id])continue;
  const rule=defs.military.formations.find(e=>e.id===f.id);
  const columns=Math.max(3,...rule.positions.map(p=>p.column+1));
  const slots=rule.positions.map(p=>p.column+p.rank*columns);
  records.push({name:f.name,id:f.id,columns,slots});
  const wide=roles['formation-diagram-'+f.id];
  sources.push(get(wide),get(roles['catalog-formation-'+f.id]));
 }
}
if(['illustrations.json','definitions.json','textures/textures.json'].every(file=>fs.existsSync(path.join(root,file)))){
 loadReferences();
}
const packed=zlib.deflateSync(Buffer.concat(sources)).toString('base64');
const cannon=fs.existsSync(sample)?fs.readFileSync(sample).toString('base64'):'';
const html=fs.readFileSync(path.join(__dirname,'index.in.html'),'utf8')
 .replace('/*SOURCES*/',packed)
 .replace('/*CANNON*/',cannon)
 .replace('/*RECORDS*/',()=>JSON.stringify(records).replaceAll('<','\\u003c'));
fs.mkdirSync(output,{recursive:true});
fs.writeFileSync(path.join(output,'preview.html'),html,'utf8');
console.log(`火炮样本${cannon?'已加载':'未提供'}，对照图 ${records.length} 组。预览已写入 ${output}`);
