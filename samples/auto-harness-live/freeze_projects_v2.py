"""Unseen projects for the flat module submission contract."""
from freeze_projects import add, desktop, freeze

add("connected-regions",
    "Implement orthogonal grid connectivity for rectangular binary matrices. neighbors takes {grid,r,c} and returns coordinates [row,col] of adjacent 1 cells sorted by row then column. regions takes a grid and returns descending component sizes of 1 cells. No diagonal links. Empty grid returns [].",
    "function neighbors(x){return []}","function regions(grid){return [grid.length]}",
    [([[1,0],[0,1]],[1,1])],
    [(dict(grid=[[1,1,1],[0,1,1]],r=1,c=1),[[0,1],[1,2]]),(dict(grid=[[1]],r=0,c=0),[])],
    [([[1,1,0,1],[0,1,0,1],[1,0,0,0]],[3,2,1]),([],[]),([[0,0]],[])])
add("invoice-rounding",
    "Implement integer-cent discount allocation. shares accepts {weights,amount} and returns integer shares proportional to nonnegative integer weights with positive sum. Floor quotas then distribute remaining cents by largest fractional remainder, ties earlier index. invoice accepts {prices,discount}, subtracts allocated discount from each price using shares. Assume positive total and discount from 0 to total.",
    "function shares(q){return q.weights.map(x=>Math.round(x*q.amount))}","function invoice(q){return q.prices}",
    [(dict(prices=[10,10,10],discount=2),[9,9,10])],
    [(dict(weights=[1,3,0],amount=2),[1,1,0]),(dict(weights=[2,5,1],amount=3),[1,2,0])],
    [(dict(prices=[1,1,2],discount=1),[1,1,1]),(dict(prices=[0,3,7],discount=10),[0,0,0]),(dict(prices=[2],discount=0),[2])])
i=next(i for i,s in enumerate(desktop) if s.startswith('function contextInfo('))
add("desktop-meter",
    "Replace the desktop prototype's hardcoded values. display takes nonnegative number, preserve existing display formatting. contextInfo takes {config:{context},used}, return exactly {used,percent,label}. Clamp used integer to 0..context, percent nearest integer (zero when context 0), label is display(used) + '/' + display(context). No globals.",
    "function display(n){return String(n)}","\n".join(desktop[i:i+5]),
    [(dict(config=dict(context=2000),used=500),dict(used=500,percent=25,label='500/2k'))],
    [(1250,'1.3k'),(1000,'1k'),(999,'999')],
    [(dict(config=dict(context=0),used=42),dict(used=0,percent=0,label='0/0')),
     (dict(config=dict(context=3000),used=5000),dict(used=3000,percent=100,label='3k/3k')),
     (dict(config=dict(context=3),used=1),dict(used=1,percent=33,label='1/3'))])
add("line-normalizer",
    "Implement text diff normalization. lines takes a string, normalize CRLF and lone CR to LF, split preserving internal empty lines but omit exactly one trailing empty field if terminated. Empty string gives []. changed takes {before,after}, return ascending one-based positions with different or missing lines after normalization.",
    "function lines(t){return t.split('\\n')}","function changed(x){return x.before!==x.after}",
    [(dict(before='a\r\nb',after='a\nc'),[2])],
    [('',[]),('x\r\ry\r',['x','','y']),('x\n\n',['x',''])],
    [(dict(before='a\n',after='a'),[]),(dict(before='',after='\n'),[1]),(dict(before='a\nb',after='c'),[1,2])])
add("stream-assembly",
    "Fix chunk merging. fragments takes array {index,text}, concatenate text for each numeric index in arrival order and return sorted [index,text] pairs. assemble takes raw chunks and returns just strings in index order from zero, or null if any gap. Empty input yields [].",
    "function fragments(a){return a.map(x=>[x.index,x.text])}","function assemble(a){return a.map(x=>x.text)}",
    [([dict(index=0,text='a'),dict(index=0,text='c')],['ac'])],
    [([dict(index=n,text=s) for n,s in [(11,'a'),(2,'b'),(11,'c')]],[[2,'b'],[11,'ac']])],
    [([],[]),([dict(index=1,text='q')],None),([dict(index=1,text='a'),dict(index=0,text='b')],['b','a'])])
add("revision-history",
    "Implement version lookup. revisions receives records {key,rev,value}, keeps highest numeric rev per key, last wins ties, returns records sorted by key. visible takes raw records and returns object mapping each key to latest value excluding null tombstones, preserving zero/false.",
    "function revisions(rs){return rs.reverse()}","function visible(rs){return Object.fromEntries(rs)}",
    [([dict(key='a',rev=1,value=2)],dict(a=2))],
    [([dict(key=k,rev=n,value=v) for k,n,v in [('b',1,1),('a',2,2),('a',1,1)]],[dict(key='a',rev=2,value=2),dict(key='b',rev=1,value=1)])],
    [([dict(key=k,rev=n,value=v) for k,n,v in [('b',1,1),('b',1,None),('a',3,0),('f',1,False)]],dict(a=0,f=False)),([],dict())])
add("trace-tree",
    "Implement tool-trace navigation. parentMap takes array {id,parent} with unique string ids, returns object id to parent (null root). path takes {nodes,id} and uses parentMap to return root-to-id inclusive array, null on missing node, dangling parent or cycle.",
    "function parentMap(nodes){return nodes.map(n=>n.parent)}","function path(x){return [x.id]}",
    [(dict(nodes=[dict(id='r',parent=None),dict(id='a',parent='r')],id='a'),['r','a'])],
    [([dict(id='r',parent=None)],{'r':None}),([],{})],
    [(dict(nodes=[],id='z'),None),(dict(nodes=[dict(id='q',parent='q')],id='q'),None),
     (dict(nodes=[dict(id='q',parent='x')],id='q'),None),(dict(nodes=[dict(id='q',parent=None)],id='q'),['q'])])
add("latency-alerts",
    "Implement latency alerting. percentile takes a nonempty numeric array and returns nearest-rank p95 (sorted ascending, index ceil(.95*n)-1). alerts takes array {tool,ms} and returns lexically sorted tool names with p95 strictly above 500.",
    "function percentile(xs){return Math.max(...xs)}","function alerts(events){return events.map(e=>e.tool)}",
    [([dict(tool='x',ms=500)],[])],
    [(list(range(20,0,-1)),19),([7],7)],
    [([dict(tool=t,ms=v) for t,v in [('z',600),('a',501),('z',550)]],['a','z']),([],[])])
add("cache-replay",
    "Repair LRU. touch receives {keys,key,capacity}; keys oldest first and unique. Return updated keys oldest first after accessing key, evicting oldest to fit nonnegative capacity. misses receives {accesses,capacity} and simulates initially empty cache using touch, returning miss count.",
    "function touch(q){return q.keys.concat(q.key)}","function misses(q){return q.accesses.length}",
    [(dict(accesses=['a','b','a'],capacity=2),2)],
    [(dict(keys=['a','b'],key='a',capacity=2),['b','a']),(dict(keys=[],key='x',capacity=0),[])],
    [(dict(accesses=list('abacba'),capacity=2),5),(dict(accesses=['a','a'],capacity=0),2)])
add("budget-fairness",
    "Build round robin scheduling. step takes array of queues (arrays of strings) and returns one first item from each nonempty queue in order as an array. schedule takes {queues,limit} and returns flattened round robin order, skipping exhausted queues, capped at nonnegative limit.",
    "function step(qs){return qs.flat()}","function schedule(x){return x.queues.flat()}",
    [(dict(queues=[['a','c'],['b']],limit=3),['a','b','c'])],
    [([[],['a','b'],['c']],['a','c']),([],[])],
    [(dict(queues=[[],['x','y','z'],['p','q']],limit=4),['x','p','y','q']),(dict(queues=[['a']],limit=0),[])])
add("review-hunks",
    "Implement changed-line grouping. ranges takes positive line numbers unsorted with duplicates. Return sorted maximal contiguous inclusive pairs. hunks takes {lines,total} where lines are valid changed numbers, extends each range by one context line each side clipped to 1..total, merges overlapping or adjacent extended ranges, returns pairs.",
    "function ranges(ns){return ns.map(n=>[n,n])}","function hunks(q){return ranges(q.lines)}",
    [(dict(lines=[3,6],total=7),[[2,7]])],
    [([10,1,1,3,2],[[1,3],[10,10]]),([],[])],
    [(dict(lines=[1,8],total=8),[[1,2],[7,8]]),(dict(lines=[],total=4),[])])
add("tool-window",
    "Build concurrency reporting. deltas takes [start,end) intervals, ignores empty or reversed ones, returns sorted [time,netChange] pairs combining starts (+1) and ends (-1), keep zero sums. peak takes raw intervals and returns maximum simultaneous count, zero for empty.",
    "function deltas(rows){return rows.flat()}","function peak(rows){return rows.length}",
    [([[1,2],[2,3]],1)],
    [([[2,4],[1,2],[3,3]],[[1,1],[2,0],[4,-1]])],
    [([],0),([[1,5],[1,4],[4,6],[3,5]],3),([[2,1]],0)])
add("route-cost",
    "Implement shortest paths over directed edges [from,to,nonnegative integer cost]. arcs takes edge array and returns object mapping each source to outgoing [to,cost] pairs preserving duplicates and order. distance takes {edges,start,end}, returns minimum total cost or null for unreachable. Start to itself costs zero.",
    "function arcs(edges){return {}}","function distance(q){return 0}",
    [(dict(edges=[['a','b',4]],start='a',end='b'),4)],
    [([['a','b',3],['a','b',1]],{'a':[['b',3],['b',1]]})],
    [(dict(edges=[['a','b',9],['a','c',2],['c','b',0],['b','a',1]],start='a',end='b'),2),
     (dict(edges=[],start='x',end='y'),None),(dict(edges=[],start='a',end='a'),0)])
add("run-length",
    "Implement a reversible run length codec for Unicode text. encode takes a string into adjacent [codepoint string,count] runs. decode takes pairs, returns concatenated string or null if any count is not a positive integer.",
    "function encode(s){return s.split('')}","function decode(a){return a.join('')}",
    [([['a',2]],'aa')],
    [('😀😀a😀',[['😀',2],['a',1],['😀',1]]),('',[])],
    [([['a',0]],None),([['a',1.5]],None),([['😀',2],['b',1]],'😀😀b'),([],'')])
if __name__ == "__main__":
    freeze()
