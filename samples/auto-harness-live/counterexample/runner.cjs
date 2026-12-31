// Each evaluation sees only its source and its own argument. No other calls or reference.
const vm = require('node:vm');
const data = JSON.parse(require('node:fs').readFileSync(0,'utf8'));
const realm = () => vm.createContext(Object.create(null), {codeGeneration:{strings:false,wasm:false}});
async function evaluate(source,call,x) {
  const ctx=realm();
  if (/^export /m.test(source)) {
    const m=new vm.SourceTextModule(source,{context:ctx});
    await m.link(()=>{throw Error('external import')});
    await m.evaluate({timeout:100});
    ctx.m=m.namespace;
  } else {
    vm.runInContext('var module={exports:{}};var exports=module.exports;',ctx);
    vm.runInContext('(function(module,exports){\n'+source+'\n}).call(module.exports,module,exports);var m=module.exports;',ctx,{timeout:100});
  }
  const raw=vm.runInContext(`(()=>{
    const f=m.default||m,x=JSON.parse(${JSON.stringify(JSON.stringify(x))});
    const enc=(k,v)=>typeof v==='number'&&!Number.isFinite(v)?{$number:String(v)}:typeof v==='undefined'?{$undefined:true}:v;
    try{return JSON.stringify({value:(${call}),after:x},enc)}
    catch(e){return JSON.stringify({error:e.name,after:x},enc)}
  })()`,ctx,{timeout:100});
  if(typeof raw!=='string'||raw.length>4096)throw Error('result');
  return JSON.parse(raw);
}
(async()=>{
  if(data.program){
    const out=vm.runInContext('"use strict";\n'+data.program+'\n;transform('+JSON.stringify(data.context)+')',realm(),{timeout:150});
    if(typeof out!=='string'||out.length>22000)throw Error('operator');
    process.stdout.write(JSON.stringify(out));
  } else {
    const results=[];
    for (const x of data.inputs) results.push(await evaluate(data.source,data.call,x));
    process.stdout.write(JSON.stringify(results));
  }
})().catch(()=>process.exitCode=1);
