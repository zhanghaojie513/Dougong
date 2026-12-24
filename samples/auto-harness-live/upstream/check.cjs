const fs=require('fs'),vm=require('vm')
const [file,api]=process.argv.slice(2)
let src=fs.readFileSync(file,'utf8').replace(/^export default [a-zA-Z0-9_]+[;]?$/gm,'').replace(/^export\s*\{[^}]+\};?/gm,'').replace(/^export (?:default )?/gm,'')
const ctx=vm.createContext({module:{exports:{}},console:{log(){}}})
const fn=vm.runInContext(src+'\n;typeof '+api+' === "function" ? '+api+' : '+api[0].toLowerCase()+api.slice(1),ctx,{timeout:500})
const out=JSON.parse(fs.readFileSync(0,'utf8')).map(a=>{
 try{
 if(api==='findRoot')return +fn(a[0],a[1],x=>x-a[2],40).toFixed(6)
 const before=JSON.stringify(a)
 const v=fn(...a)
 if(api==='DateToDay' && Object.prototype.toString.call(v)==='[object Error]')return ['returned',v.name]
 return api==='cycleSort'?[v,a[0]]:v
 }catch(e){return '!'+e.name+(api==='factorial'?e.message:'')}
})
console.log(JSON.stringify(out))
