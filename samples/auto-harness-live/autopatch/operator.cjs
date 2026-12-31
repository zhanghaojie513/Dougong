// The model defines the rewrite, never the permissions. No test oracle, path or repository is mounted.
const vm=require('node:vm');
const {program,context}=JSON.parse(require('node:fs').readFileSync(0,'utf8'));
const realm=vm.createContext(Object.create(null),{codeGeneration:{strings:false,wasm:false}});
const code='"use strict";\n'+program+'\n;JSON.stringify(transform('+JSON.stringify(context)+'))';
try {
  const value=JSON.parse(vm.runInContext(code,realm,{timeout:150}));
  const result=(Array.isArray(value)?value:[value]).filter(x=>typeof x==='string' && x.length<=6000);
  process.stdout.write(JSON.stringify({bodies:result.slice(0,4)}));
} catch {process.stdout.write(JSON.stringify({error:'invalid_operator'}))}
