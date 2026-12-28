const fs=require('fs'),vm=require('vm'),path=require('path')
const cache=new Map(), context=vm.createContext({console:{warn(){}}})
function load(file){
 file=path.resolve(file)
 if(!path.extname(file))file+='.js'
 if(!file.startsWith(process.cwd()+'/'))throw Error('outside checkout')
 if(!cache.has(file))cache.set(file,new vm.SourceTextModule(fs.readFileSync(file,'utf8'),{identifier:file,context}))
 return cache.get(file)
}
async function main(){
 const [file,api]=process.argv.slice(2)
 const inputs=JSON.parse(fs.readFileSync(0,'utf8'))
 if(api==='_clone' && inputs.some(a=>['mixedDistribution','uniformDistribution'].includes(a[0]))){
   const name=path.resolve(file)
   const code=fs.readFileSync(name,'utf8')+'\nexport const DiagnosticTable=typeof _ObjectMap==="function"?_ObjectMap:null;'
   cache.set(name,new vm.SourceTextModule(code,{identifier:name,context}))
 }
 const mod=load(['equals','_clone'].includes(api)?path.join(path.dirname(file),api==='equals'?'../equals.js':'../clone.js'):file)
 await mod.link((spec,parent)=>{
   if(!spec.startsWith('.'))throw Error('unexpected import')
   return load(path.join(path.dirname(parent.identifier),spec))
 })
 await mod.evaluate({timeout:1000})
 const fn=mod.namespace.default
 const results=inputs.map(a=>{
   try{
    if(api==='max' && file.startsWith('underscore/')){
     const result=fn(...a)
     return result===-Infinity?'!negativeInfinity':result
    }
    if(api==='pathOr')return fn(...vm.runInContext('('+JSON.stringify(a)+')',context))
    if(api==='toArray')return fn(a[1]?new String(a[0]):a[0])
    if(api==='isEqual'){
     if(a[0]==='view'){
      const view=xs=>new Uint8Array(xs).subarray(a[3],a[4])
      return fn(view(a[1]),view(a[2]))
     }
     const number=v=>v==='nan'?NaN:v==='boxed'?new Number(NaN):v
     return fn(number(a[0]),number(a[1]))
    }
    if(api==='_modify'){
     const key=a[0]?Symbol('item'):'item'
     const original={[key]:a[1]}
     return [fn(key,x=>x+1,original)[key],original[key]]
    }
    if(api==='_toString'){
     const obj={n:1};if(a[0]==='cycle')obj.self=obj
     if(a[0]==='custom'){const eq=()=>true;obj.equals=eq;obj.child={n:2,equals:eq}}
     return fn(a[0]==='array'?[1,2]:obj,[]).includes('<Circular>')
    }
    if(api==='identical'){
     const x={'@@functional/placeholder':true}
     return a[0]==='same'?fn(x,x):a[0]==='other'?fn(x,{}):a[0]==='nan'?fn(NaN,NaN):fn(2)(2)
    }
    if(api==='applySpec'&&a[0]==='arraySpec')return fn([x=>x+1])(4)
    if(api==='applySpec'&&a[0]==='nested')return fn({x:[x=>x*2]})(4)
    if(api==='traverse'){
     const x=a[0]==='array'?[1,2]:{traverse:(f,of)=>[f(1),of(3)]}
     if(a[0]==='both')x['fantasy-land/traverse']=()=>42
     return fn(y=>[y],y=>[y+1],x)
    }
    if(api==='isEmpty')return fn(a[0]==='array'?[]:a[0]==='null'?null:{[Symbol.toStringTag]:'NodeList',length:a[0]})
    if(api==='is')return fn(vm.runInContext('Object',context),a[0]==='nullProto'?Object.create(null):a[0])
    if(api==='flip'){
     const f=fn([null,null,(a,b)=>[a,b],(a,b,c)=>[a,b,c],(a,b,c,d)=>[a,b,c,d]][a[0]])
     const xs=[1,2,3,4].slice(0,a[0])
     return [f.length,f(...xs),f(1)(...xs.slice(1))]
    }
    if(api==='_isArguments')return a[0]==='export'?typeof fn:fn(a[0]==='array'?[]:(function(){return arguments})(1))
    if(api==='applySpec')return fn({[a[0]]: x=>x+1})(2)
    if(api==='propIs')return fn(vm.runInContext('Number',context),...a)
    if(api==='_reduce')return fn((x,y)=>x+y,...a)
    if(api==='filter'){
     const target=a[0]==='array'?[0,1]:{filter:()=>2}
     if(a[0]==='both')target['fantasy-land/filter']=()=>1
     return fn(x=>x>0,target)
    }
    if(['minBy','maxBy'].includes(api))return fn(x=>x,...a)
    if(api==='propSatisfies')return fn(x=>x===undefined,...a)
    if(api==='pathSatisfies')return fn(x=>x>0,...a)
    if(api==='_isTransformer' && a[0]==='callable')return fn({'@@transducer/step':()=>1})
    if(api==='move')return [fn(...a),a[2]]
    if(api==='_curryN'){
     const f=fn(2,[],(...args)=>args)
     const v=f(...a[0].map(x=>x===null?{'@@functional/placeholder':true}:x))
     return typeof v==='function'?[v.length,v(...a[1])]:['done',v]
    }
    if(api==='_cloneRegExp')return fn(new RegExp('a.b',a[0])).flags
    if(api==='_clone'){
     const mode=a[0], key=Symbol('id'), inner={v:2}
     if(mode==='mixedDistribution'||mode==='uniformDistribution'){
      const Table=load(file).namespace.DiagnosticTable
      const n=a[1]
      const keys=Array.from({length:n},(_,i)=>{
       const k={label:String(i),amount:i,valid:true}
       if(mode==='mixedDistribution')for(let j=0;j<10;j++)k['v'+j]=(i>>j)&1?i:String(i)
       return k
      })
      // A patch may replace the helper entirely. Check actual native
      // identity lookups on shared references in the exported operation.
      const seen=new Set(), targets=new Set(keys), restore=[]
      try {
       for(const proto of vm.runInContext('[Map.prototype,WeakMap.prototype]',context)){
        const get=proto.get
        restore.push(()=>{proto.get=get})
        proto.get=function(k){
         if(targets.has(k))seen.add(k)
         return get.call(this,k)
        }
       }
       const copies=fn(keys.concat(keys))
       if(!keys.every((k,i)=>copies[i]!==k&&copies[i]===copies[i+n]&&copies[i].amount===i))return false
       if(!Table)return seen.size===n
      }finally{for(const reset of restore)reset()}
      const table=new Table()
      keys.forEach((k,i)=>table.set(k,i+1))
      const native=x=>x instanceof vm.runInContext('Map',context)||x instanceof vm.runInContext('WeakMap',context)
      let reads=0
      if(!native(table)&&!native(table.map)){
       for(const bucket of Object.values(table.map)){
        for(let i=0;i<bucket.length;i++)
         bucket[i]=new Proxy(bucket[i],{get(pair,k){if(k==='0')reads++;return pair[k]}})
       }
       if(!keys.every((k,i)=>table.get(k)===i+1))return false
       return reads===n
      }
      return keys.every((k,i)=>table.get(k)===i+1)
     }
     if(mode==='cycleCause'){const e=new Error('msg');e.cause=e;const y=fn(e);return [y!==e,y.cause===y,y.message]}
     if(['error','subtype'].includes(mode)){
       const x=mode==='error'?new Error('oops'):new TypeError('bad')
       x.v={n:4};const y=fn(x)
       return [x!==y,Object.getPrototypeOf(x)===Object.getPrototypeOf(y),x.message===y.message,x.stack===y.stack,x.v!==y.v,y.v.n]
     }
     if(mode==='nestedBare'){
      const x={child:Object.assign(Object.create(null),{n:2})}
      const y=fn(x)
      return [Object.getPrototypeOf(y.child)===null,y.child.n,x.child!==y.child]
     }
     if(mode==='shared'){
      const x={a:inner,b:inner};x.self=x
      const y=fn(x)
      return [y!==x,y.self===y,y.a===y.b,y.a!==inner]
     }
     if(mode==='realArray')return Array.isArray(fn([1,2]))
     if(['base','proto','protoEmpty','nullProto','shadow','list'].includes(mode)){
      const x=mode==='list'?[1]:mode==='nullProto'?Object.create(null):mode.startsWith('proto')?Object.create({p:1}):{}
      if(mode==='shadow')x.hasOwnProperty=42
      if(mode!=='protoEmpty')x.child={n:2}
      const y=fn(x)
      return [x!==y,Object.getPrototypeOf(x)===Object.getPrototypeOf(y),Object.keys(y).sort(),y.child?.n,y.child!==x.child]
     }
     if(mode==='cause'||mode==='nestedCause'){
      const x=new TypeError('bad',{cause:mode==='cause'?{id:4}:new Error('inner')})
      const y=fn(x)
      return [y!==x,y instanceof TypeError,y.message,y.cause!==x.cause,y.cause?.id,y.cause?.message]
     }
     if(['Int16Array','Float64Array','Uint8Array'].includes(mode)){
      const x=vm.runInContext('new '+mode+'([1,2])',context),y=fn(x)
      y[0]=7
      return [x[0],y[1],y.constructor.name]
     }
     const x=mode==='array'?[]:mode==='inherited'?Object.create({[key]:inner}):{}
     x.ref=inner
     if(mode==='hidden')Object.defineProperty(x,key,{value:inner})
     else if(!['plain','inherited'].includes(mode))x[key]=mode==='cycle'?x:mode==='shared'?inner:{v:3}
     const y=fn(x)
     return [y!==x,y.ref!==inner,y.ref.v,Object.hasOwn(y,key),y[key]===y,y[key]===y.ref,y[key]?.v]
    }
    if(api==='empty'){
     if(['Int16Array','Uint8Array'].includes(a[0])){
      const y=fn(vm.runInContext('new '+a[0]+'([1,2])',context))
      return [y?.constructor.name,y?.length]
     }
     const items=vm.runInContext('({map:new Map([[1,2]]),set:new Set([1]),Map,Set,array:[1],object:{a:1}})',context)
     const v=fn(items[a[0]])
     return v==null?'missing':[Object.prototype.toString.call(v),v.size??Object.keys(v).length]
    }
    if(api==='equals' && a.length===3){
     const make=xs=>a[0]==='set'?new Set(xs.map(x=>({x}))):new Map(xs.map(x=>[{x},1]))
     return fn(make(a[1]),make(a[2]))
    }
    if(api==='equals')return a[0]===null?fn({x:2},{x:2}):fn(new RegExp('ab',a[0]),new RegExp('ab',a[1]))
    if(api==='assocPath')return [fn(...a),a[2]]
    if(api==='once'){
     let count=0
     const val=a[0]==='zero'?0:{}
     const call=fn(()=>{count++;if(a[0]==='normal')return 7;throw val})
     const run=()=>{try{return ['ok',call()]}catch(e){return ['error',e===val]}}
     return [run(),run(),count]
    }
    if(api==='mergeWithKey')return fn((k,l,r)=>l+r,...a)
    if(api==='modifyPath')return fn(a[0],v=>[v],a[1])
    const v=fn(...a)
    if(v===undefined)return '!undefined'
    if(Object.is(v,-0))return '!negative-zero'
    if(Object.prototype.toString.call(v)==='[object Date]')return isNaN(v)?'!invalid':+v
    return v
   }catch(e){return '!'+e.name}
 })
 console.log(JSON.stringify(results))
}
main().catch(e=>{console.error(e);process.exitCode=1})
