from cases15 import train,more,py,js,keon,ram,unary
from datetime import datetime,timezone
def stamp(x):return int(datetime.fromisoformat(x).replace(tzinfo=timezone.utc).timestamp()*1000)
def dates(rev,name,cases):return ('dates',rev,name,[[stamp(x) if isinstance(x,str) else x for x in pair] for pair in cases])
train=train+[('Zero size for chunks should yield nothing. Reject negative size with ValueError.',more('fbd5513','chunked_even',[[[1],-1],[[1],0],[[1,2,3],2]]))]
cases=[
 ('Splitting after a matching item emits a spurious empty group when the split limit is reached on the final element. Keep a nonempty remainder.',more('9245cd0','split_after',[[[1],1],[[2,1],1],[[1,2],1],[[1,2,3],2]])),
 ('Numeric ranges with negative slice steps sometimes give empty results. Honor Python slice bounds including omitted endpoints and return a range.',more('a51da82','numeric_range',[['slice',None,None,-1],['slice',3,None,-2],['slice',1,4,1],['slice',None,3,1]])),
 ('Iterator chunks returned as sub-iterators should yield nothing for zero size and reject a negative size with ValueError. Preserve lazy groups.',more('f89d7a3','ichunked',[[[1,2],0],[[1,2],-1],[[1,2,3],2],[[],2]])),
 ('Repeatedly applying a function starting at an initial value should end cleanly when the callback raises StopIteration, preserving the initial and intermediate values.',more('cd0a3a8','iterate',unary(0,1,8))),
 ('Unique items in a sliding window are suppressed for too long. The window includes the current item and advances on every item including duplicates. Size one must yield everything.',more('ab72fc8','unique_in_window',[[[1,2,2],1],[[0,1,1,1,0],2],[[1,2,3],2]])),
 ('Numeric ranges should compare and hash by the sequence produced. Singleton ranges with different strides must compare equal with equal hashes. Preserve unequal multi-element sequences.',more('069b300','numeric_range',[['equal',[2,3,1],[2,3,5]],['equal',[2,3,1],[2,3,1]],['equal',[1,5,1],[1,5,2]]])),
 ('Partial Cartesian product should emit one-element tuples for a single iterable, yield nothing for an empty factor and preserve multi-input progression.',more('2d43036','partial_product',[[[1,2]],[[1],[]],[[1,2],[3,4]]])),
 ('Numeric ranges should reverse empty sequences without raising IndexError. Preserve both ascending and descending nonempty results.',more('edb3346','numeric_range',[['rev',0],['rev',5],['rev',5,0,-1]])),
 ('Broadcast zipping fails on iterables that allow a single call to obtain an iterator. Do not start iteration twice. Preserve scalar repetition.',more('e426d25','zip_broadcast',unary(True,False))),
 ('Numeric ranges larger than the platform length limit overflow during equality comparison or hashing. Avoid the public length limit and preserve sequence semantics.',more('c629214','numeric_range',[['equal',[0,2**70],[0,2**70]],['equal',[0,2**70],[0,2**70+1]],['equal',[1,3],[1,3]]])),
 ('Iterator supporting seek and peek with zero cache loses the next item after peeking. Preserve the next item after truth testing as well as ordinary caching.',more('6b1907d','seekable',[[0,True],[0,False],[2,True]])),
 ('Numeric ranges with inexact floating point steps should recognize every generated member and return the actual index. Preserve integer sequences.',more('dc2664b','numeric_range',[['member',0.,1.,.1],['member',1.,0.,-.1],['member',0,5,1]])),
 ('Setting the day of the week for a date should honor a non-Sunday week start, including when the target precedes the start. Preserve default week handling.',dates('0d0918f9d','setDay',[['2014-09-07',1,{'weekStartsOn':2}],['2014-09-07',8,{'weekStartsOn':1}],['2014-09-06',1,{'weekStartsOn':1}],['2014-09-06',1],['2014-09-06',0,{'weekStartsOn':1}]])),
 ('Adding business days starting on a weekend should not land on another weekend after an exact multiple of five. Preserve time of day and zero offsets.',dates('d098e19e3','addBusinessDays',[['2020-01-04',5],['2020-01-05',-5],['2020-01-06',1],['2020-01-04',0]]))]
