"""Prepare Exercism public author requests separately from host-only evaluation labels."""
import hashlib,json,sys,shutil
from pathlib import Path
root=Path(__file__).resolve().parents[2]/'artifacts/desktop-chat'
cache=root/'open-cache'
def flat(c):
    if 'cases' in c:
        for x in c['cases']:yield from flat(x)
    else:yield c
def digest(p):return hashlib.sha256(p.read_bytes()).hexdigest().upper()
def write(p,obj):
    with p.open('x') as f:json.dump(obj,f)
text=r"typeof x==='string' && x.length<=256 && /^[\x00-\x7F]*$/.test(x)"
lines="Array.isArray(x)&&x.length<=24&&x.every(v=>typeof v==='string'&&v.length<=48)"
rect=lines+"&&x.every(v=>v.length===x[0].length)"
tasks=[
('roman-numerals','toRoman','Integer 1..3999','Number.isInteger(x)&&x>=1&&x<=3999'),
('minesweeper','annotate','Rectangular array of rows of spaces and * only.',rect+"&&x.every(v=>/^[ *]*$/.test(v))"),
('pig-latin','translate','Lowercase English words separated by single spaces.',text+"&&/^[a-z]+( [a-z]+)*$/.test(x)"),
('say','say','Integer. Return string INVALID outside 0..999999999999. Use US English without and, hyphenate compound tens.','Number.isSafeInteger(x)'),
('transpose','transpose','Array of ASCII strings. Preserve actual spaces.',lines+r"&&x.every(v=>/^[\x20-\x7E]*$/.test(v))"),
('rectangles','count','Rectangular array of strings containing + - | and space only.',rect+"&&x.every(v=>/^[+ |\\-]*$/.test(v))"),
('isbn-verifier','isValid','ASCII string.',text),
('bob','hey','ASCII string.',text),
('spiral-matrix','spiralMatrix','Integer 0..20. Return nested arrays.','Number.isInteger(x)&&x>=0&&x<=20'),
('phone-number','clean','ASCII string. Return string INVALID on error. Allow spaces, +, period, hyphen and parentheses as separators only.',text+r"&&/^[0-9a-zA-Z@!:. ()+\-]*$/.test(x)"),
('raindrops','convert','Positive integer up to one million. Return a string.','Number.isInteger(x)&&x>0&&x<=1000000'),
('saddle-points','saddlePoints','Rectangular integer matrix. Return array of {row,column} sorted by row then column, 1-based.',"Array.isArray(x)&&x.length<=20&&x.every(v=>Array.isArray(v)&&v.length<=20&&v.length===x[0].length&&v.every(Number.isSafeInteger))"),
('matching-brackets','isPaired','ASCII string.',text),
('luhn','valid','ASCII string. Only ordinary space is ignored.',text+r"&&!/[\t-\r]/.test(x)")]
def project(slug,name,domain,guard):
    d=cache/'javascript-main/exercises/practice'/slug
    req=(d/'.docs/instructions.md').read_text().strip()+'\nInput contract: '+domain
    rows=[]
    for case in flat(json.loads((cache/'problem-specifications-main/exercises'/slug/'canonical-data.json').read_text())):
        if case["uuid"]=="44616581-5ce3-4a81-82d0-40c7ab13d2d0":continue  # upstream corrected missing s
        value,=case['input'].values()
        expected=case['expected']
        if isinstance(expected,dict) and 'error' in expected:expected='INVALID'
        if slug=='saddle-points':expected.sort(key=lambda p:(p['row'],p['column']))
        row=dict(Module=name+'.js',Input=value,Expected=expected)
        if row not in rows:rows.append(row)
    # Sample nonempty examples for the two board-based contracts.
    if slug in ('rectangles','minesweeper'):rows=rows[4:6]+rows[:4]+rows[6:]
    proof=(d/'.meta/proof.ci.js').read_text().replace('export ','')
    call={'hey':'hey(x.trim())','saddlePoints':'x.length?saddlePoints(x):[]','say':"say(x).replace(/[- ]zero\\b/g,'')"}.get(name,name+'(x)')
    body='return '+call
    if name in ('clean','say'):body="try{"+body+"}catch(e){return 'INVALID'}"
    oracle=proof+'\nfunction reference(x){if(!('+guard+'))return null;'+body+'}'
    pub=dict(Id=slug,Requirement=req,Examples=rows[:2])
    return pub,dict(**pub,Tests=rows[2:],Files={name+'.js':f'// Exercism {slug}\nfunction {name}(input) {{ throw Error("TODO"); }}'}),oracle
if __name__=='__main__':
    auth=root/sys.argv[1]
    public,projects,oracles=zip(*(project(*t) for t in tasks))
    if len(sys.argv)==2:
        auth.mkdir()
        write(auth/'requests.json',public)
    else:
        assert list(public)==json.loads((auth/'requests.json').read_text())
        out=root/sys.argv[2]
        out.mkdir()
        old=root/'dispatch-01'
        info=dict(domains={'matching-brackets':'syntax','luhn':'payment'},split=['holdout']*2+['development']*10+['transfer']*2,
                  upstream={p.name:digest(p) for p in cache.glob('*.tgz')})
        for p,o in zip(projects,oracles):
            f,=(auth/'.dougong-desktop/auto-harness/service').glob('*/verifiers/'+p['Id']+'.json')
            p['OpenVerifier']=dict(Program=json.loads(f.read_text()),Oracle=o)
        write(out/'manifest.json',projects)
        for name,key in [('recovery-training','recovery'),('links','links'),('manifest','digest'),('tool-history','tools')]:
            file=out/(name+'.json')
            if name!='manifest':shutil.copyfile(old/file.name,file)
            info[key]=digest(file)
        write(out/'freeze.json',info)
