"""Rebuild the fixed Desktop/SDK domain project benchmark. No provider calls."""
import hashlib
import json
from pathlib import Path
import subprocess
import sys

revision = "6653359e6476df9c776daf5e9c56502076be9f68"
desktop = subprocess.check_output(["git","-C","../Dougong Desktop","show",revision+":prototype/app.js"]).decode().splitlines()
projects = []


def add(name, goal, a, b, public, unit, integration):
    def module(s):
        return s.split("(")[0].split()[-1]+".js"
    def probes(source, pairs):
        return [dict(Module=module(source), Input=x, Expected=y) for x,y in pairs]
    projects.append(dict(Id=name, Requirement=goal, Files={module(a):a,module(b):b},
                         Examples=probes(b,public), Tests=probes(a,unit)+probes(b,integration)))


def freeze():
    out=Path(sys.argv[1])
    out.mkdir(parents=True,exist_ok=False)
    manifest=json.dumps(projects,ensure_ascii=False,indent=2).encode()
    (out/'manifest.json').write_bytes(manifest)
    meta=dict(digest=hashlib.sha256(manifest).hexdigest().upper(),desktop=revision,
              split=['holdout']*2+['development']*10+['transfer']*2)
    (out/'freeze.json').write_text(json.dumps(meta))
    print(meta)

if __name__=="__main__":
    add("calendar-coverage",
        "Fix scheduling. mergeSlots accepts unsorted half-open integer intervals, ignores reversed or empty ones and merges touching or overlapping ranges. freeSlots takes {busy,start,end} and returns sorted maximal free intervals inside [start,end), clipping to bounds and using mergeSlots.",
        "function mergeSlots(xs){return xs.sort()}","function freeSlots(x){return [[x.start,x.end]]}",
        [({"busy":[[4,7],[2,5]],"start":0,"end":9},[[0,2],[7,9]])],
        [([[10,13],[2,4],[3,3],[4,7],[6,1]],[[2,7],[10,13]]),([],[])],
        [({"busy":[[-3,1],[2,3],[1,2],[9,12]],"start":0,"end":10},[[3,9]]),
         ({"busy":[[-5,30]],"start":2,"end":9},[]),({"busy":[],"start":-3,"end":1},[[-3,1]])])
    add("warehouse-ledger",
        "Build an inventory replay. uniqueMoves keeps first record per exact id in original order. balances takes these moves {id,sku,delta} as raw array, uses uniqueMoves, ignores an entire move if its SKU balance would become negative, starts at zero. Return sorted [sku,quantity] pairs for strictly positive final balances.",
        "function uniqueMoves(rows){return rows}","function balances(moves){return []}",
        [([dict(id=1,sku='a',delta=2),dict(id=1,sku='a',delta=2)],[['a',2]])],
        [([dict(id=2),dict(id=1),dict(id=2)],[dict(id=2),dict(id=1)]),([],[])],
        [([dict(id=i,sku=k,delta=v) for i,k,v in [(1,'z',2),(2,'z',-3),(3,'a',1),(2,'z',1)]],[['a',1],['z',2]]),
         ([dict(id=1,sku='a',delta=1),dict(id=2,sku='a',delta=-1)],[]),([],[])])
    add("desktop-state",
        "Repair prototype state display. busy and phase must work without global current() and tolerate null. disconnected now allows retry (not busy). Add streaming as busy with label 输出中. Preserve all other labels and return 空闲 for unknown states.",
        *(next(l for l in desktop if l.startswith("function "+k+"(")) for k in ["busy","phase"]),
        [({"state":"streaming"},"输出中")],
        [(None,False),({"state":"streaming"},True),({"state":"disconnected"},False),({"state":"thinking"},True)],
        [(None,"空闲"),({"state":"pending"},"等待审批"),({"state":"disconnected"},"引擎未连接"),({"state":"other"},"空闲")])
    add("provider-switch",
        "Remove hidden global dependencies from both desktop lookups. current receives {sessions,active}, returns first exact matching id or null. provider receives {providers,id}, chooses enabled exact match else first enabled, or null. Only enabled:false disables.",
        *(next(l for l in desktop if l.startswith("function "+k+"(")) for k in ["current","provider"]),
        [({"providers":[{"id":"a"}],"id":"b"},{"id":"a"})],
        [({"sessions":[],"active":"q"},None),({"sessions":[{"id":1}],"active":1},{"id":1})],
        [({"providers":[{"id":"a","enabled":False},{"id":"b"}],"id":"a"},{"id":"b"}),
         ({"providers":[],"id":"a"},None),({"providers":[{"id":1},{"id":2}],"id":2},{"id":2})])
    add("usage-rollup",
        "Fix Anthropic billing. total takes a bill {input,output,read,write}. Return sum including caches (missing caches zero), or null if any supplied field is not a nonnegative integer or input/output absent. cost takes bill array and uses total, returning null for any incomplete bill, else sum.",
        "function total(b){return b.input+b.output}","function cost(bs){return bs.reduce((s,b)=>s+total(b),0)}",
        [([dict(input=1,output=2,write=5)],8)],
        [({"input":0,"output":0},0),({"input":2},None),({"input":1,"output":2,"read":-1},None)],
        [([dict(input=1,output=2),dict(input=1)],None),([],0),([dict(input=0,output=3,read=5,write=7)],15)])
    add("session-index",
        "Implement normalized search. terms takes a string and returns unique lowercase whitespace-separated terms in first order. search takes {query,rows} strings. Return original rows containing every query term as a case-insensitive substring, in order, no matches for blank query.",
        "function terms(q){return q.split(' ')}","function search(x){return x.rows}",
        [({"query":"ab C","rows":["ab","Cab"]},["Cab"])],
        [(" A a\tB ",["a","b"]),("",[])],
        [({"query":" ","rows":["z"]},[]),({"query":"bar foo","rows":["FoObar","foo","bar foo"]},["FoObar","bar foo"])])
    add("patch-order",
        "Fix dependency ordering. ready receives {deps,done} where deps maps each task to prerequisite names; return lexically sorted unfinished tasks whose requirements are all done. order takes deps, repeatedly emits the lexically smallest ready task. Return null on cycles or missing dependencies.",
        "function ready(x){return Object.keys(x.deps)}","function order(deps){return Object.keys(deps).sort()}",
        [({"a":["b"],"b":[]},["b","a"])],
        [({"deps":{"c":["b"],"b":[],"a":[]},"done":["b"]},["a","c"])],
        [({"a":["b"],"b":["a"]},None),({"a":["x"]},None),({"z":[],"a":["b"],"b":[]},["b","a","z"]),({},[])])
    add("retry-budget",
        "delay takes {attempt,base,cap} (zero based) and returns min(cap,base*2^attempt). plan takes {base,cap,budget,count} and returns the longest prefix of at most count successive delays whose cumulative time fits budget. Include exact fits.",
        "function delay(r){return r.base*r.attempt}","function plan(r){return [r.base]}",
        [(dict(base=2,cap=6,budget=12,count=4),[2,4,6])],
        [(dict(attempt=0,base=4,cap=2),2),(dict(attempt=3,base=2,cap=99),16)],
        [(dict(base=1,cap=3,budget=8,count=6),[1,2,3]),(dict(base=4,cap=9,budget=2,count=3),[])])
    add("changelog-parser",
        "Fix conventional commit aggregation. group takes subject, matches lowercase feat or fix at start with optional nonempty scope in parentheses and optional ! then colon; return Added or Fixed respectively else Changed. digest takes [{sha,subject}], deduplicates by full sha keeping first, groups seven-character sha prefixes in order, includes all three groups.",
        "function group(s){return s.startsWith('feat')?'Added':'Changed'}","function digest(xs){return {}}",
        [([dict(sha='abcdefghi',subject='fix(ui)!: bug')],dict(Added=[],Fixed=['abcdefg'],Changed=[]))],
        [('feature: hi','Changed'),('feat(core)!: hi','Added'),('fix: x','Fixed')],
        [([],dict(Added=[],Fixed=[],Changed=[])),([dict(sha='12345678',subject=s) for s in ['docs: a','fix: b']],dict(Added=[],Fixed=[],Changed=['1234567']))])
    add("context-window",
        "Implement suffix selection. weight returns Unicode code point count of a string plus 1. pack takes {items,budget}, keeps the longest contiguous suffix of string items fitting total weight, preserving order. Do not skip the first overflowing item and then resume.",
        "function weight(s){return s.length}","function pack(q){return q.items.slice(-1)}",
        [(dict(items=['a','b','c'],budget=4),['b','c'])],
        [('😀',2),('',1)],
        [(dict(items=['x','very long','a'],budget=5),['a']),(dict(items=['😀'],budget=1),[]),(dict(items=['','😀'],budget=3),['','😀'])])
    add("event-replay",
        "Repair session event reconstruction. ordered takes events {seq,state} deduplicated by seq (last wins), sorted numeric ascending. replay takes raw event array; fold ordered events from idle, return the first terminal state done or failed, ignoring late updates, else latest state.",
        "function ordered(es){return es.sort()}","function replay(es){return es.at(-1).state}",
        [([dict(seq=3,state='late'),dict(seq=1,state='done')],'done')],
        [([dict(seq=n,state=s) for n,s in [(10,'b'),(2,'a'),(2,'c')]],[dict(seq=2,state='c'),dict(seq=10,state='b')])],
        [([],'idle'),([dict(seq=1,state='done'),dict(seq=1,state='running')],'running'),([dict(seq=1,state='failed'),dict(seq=2,state='done')],'failed')])
    add("model-ranking",
        "eligible takes {models,min}, keeps original objects with context >= min and not disabled, in input order. choose takes same argument and uses eligible to return id of cheapest by price, ties larger context then lexically smaller id. null for none.",
        "function eligible(q){return q.models}","function choose(q){return q.models[0].id}",
        [({"models":[],"min":1},None)],
        [({"models":[dict(context=1,disabled=True),dict(context=1)],"min":1},[dict(context=1)])],
        [({"models":[dict(id=i,price=p,context=c) for i,p,c in [('z',1,2),('a',1,2),('b',0,1)]],"min":2},'a'),
         ({"models":[dict(id='a',price=1,context=3),dict(id='z',price=1,context=5)],"min":1},'z')])
    add("shipping-bins",
        "Implement first-fit decreasing. sizes sorts a list of positive integers descending without deduplicating. bins takes {items,capacity}, processes sizes in descending order putting each into earliest created bin that fits or a new bin. Return arrays of contents, or null if any oversize.",
        "function sizes(xs){return xs}","function bins(q){return [q.items]}",
        [(dict(items=[1,3,2],capacity=4),[[3,1],[2]])],
        [([1,10,2,2],[10,2,2,1])],
        [(dict(items=[7],capacity=6),None),(dict(items=[5,3,4,2],capacity=7),[[5,2],[4,3]])])
    add("score-ranks",
        "Implement tied competition ranks. best receives [{id,points}] and returns a map from id to maximum points, including negatives. podium takes same input, returns [id,rank] rows by descending best points then ascending id. Ties share rank and skip positions.",
        "function best(scores){return {}}","function podium(xs){return xs}",
        [([dict(id='a',points=1)],[['a',1]])],
        [([dict(id='b',points=-1),dict(id='b',points=-2)],{'b':-1})],
        [([dict(id=k,points=v) for k,v in [('z',2),('a',2),('b',1),('a',1)]],[['a',1],['z',1],['b',3]]),([],[])])
    freeze()
