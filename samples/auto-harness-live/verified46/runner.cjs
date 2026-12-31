const vm=require('node:vm');
const {bundle,source,entry,api,program}=JSON.parse(require('node:fs').readFileSync(0,'utf8'));
const ctx=vm.createContext(Object.create(null),{codeGeneration:{strings:false,wasm:false}});
const run=(s)=>vm.runInContext(s,ctx,{timeout:1500});
try {
  if(source!==null){
    run(bundle+"\nvar module={exports:{}},exports=module.exports;function require(k){return libs[k]}");
    run('delete '+entry+';delete '+api);
    run('(function(module,exports,require){\n'+source+'\n})(module,exports,require);');
    run("var candidate=typeof module.exports==='function'?module.exports:"+entry);
  }else run('var candidate='+api);
  if(!run("typeof candidate==='function'"))throw Error('entry');
  const out=run(program);
  if(typeof out!=='string'||out.length>32768)throw Error('result');
  process.stdout.write(out);
}catch{process.exitCode=1}
