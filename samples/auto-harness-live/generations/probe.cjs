// This process gets one module, one invocation and one input. Never the oracle.
const vm = require('node:vm');
const {source,call,x} = JSON.parse(require('node:fs').readFileSync(0,'utf8'));
const ctx = vm.createContext(Object.create(null), {codeGeneration:{strings:false,wasm:false}});
(async()=>{
  if (/^export /m.test(source)) {
    const mod = new vm.SourceTextModule(source,{context:ctx});
    await mod.link(()=>{throw Error('No imports')});
    await mod.evaluate({timeout:200});
    ctx.m=mod.namespace;
  } else {
    vm.runInContext('var module={exports:{}};var exports=module.exports;',ctx);
    vm.runInContext('(function(module,exports){\n'+source+'\n})(module,exports);var m=module.exports;',ctx,{timeout:200});
  }
  const out=vm.runInContext('(()=>{const f=m.default||m,x='+JSON.stringify(x)+';try{return JSON.stringify({value:('+call+')})}catch(e){return JSON.stringify({error:e.name})}})()',ctx,{timeout:200});
  process.stdout.write(out);
})().catch(()=>process.exitCode=1);
