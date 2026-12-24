from cases11 import train,py,ram,unary
from cases4 import js
from cases10 import keon
cases=[
 ('Euclidean algorithm for the greatest common divisor must throw TypeError for invalid arguments instead of returning an error. Handle negatives by magnitude, one zero by the other magnitude and two zeros with undefined.',js('1a089cc','GetEuclidGCD',[[6,4],[-8,4],[0,6],[0,0],['1',3],[5,0]])),
 ('Maximum Fenwick tree range queries lose the largest value after updates of a smaller sibling or a child. Support decreases and preserve half-open interval semantics.',py('875082ad','MaxFenwickTree',[[[[4,20],[5,1]],0,6],[[[5,100],[4,0]],0,6],[[[4,20],[5,1],[4,0]],0,6],[[[0,2]],0,1],[[],0,6]])),
 ('Linked list construction from elements supplied as a generator fails. Support one-shot iterables including the usual empty elements error.',py('deb9cfcc','make_linked_list',[[[],True],[[1],True],[[1,2],False]])),
 ('Weekday calculation via Gregorian congruence crashes on valid MM-DD-YYYY dates because the date class import changed. Retain validation.',py('c9953bb4','zeller',unary('01-31-2010','02-28-2020','13-31-2010'))),
 ('Major and minor radius based perimeter of an oval should use the first Ramanujan approximation and remain correct for equal radii.',py('6421e9cb','Ellipse',[[5,10],[1,10],[2,2]])),
 ('Traversable dispatch should try the ordinary method after the fantasy-land method and before the sequence and map fallback. Pass mapping function then applicative constructor.',ram('93789066','traverse',unary('ordinary','both','array'))),
 ('For negative numbers the current RangeError says "Not a Positive Number". Recursive product of integers from one to n should reject fractions and negative numbers with RangeError and message Input should be a non-negative whole number.',js('96d122f','factorial',unary(-1,1.5,4,0))),
 ('Instance check through the inheritance chain of a supplied constructor against Object must recognize objects with a null prototype, excluding null and primitive numbers.',ram('a02e6ae5','is',unary('nullProto',None,1,{}))),
 ('Reversing the order of the first two arguments of a supplied curried function must preserve the original arity including trailing arguments.',ram('69a70a95','flip',unary(2,3,4))),
 ('Arguments object detection with the "[object Arguments]" tag and callee fallback exports a factory instead of the actual predicate. Evaluate the feature probe once at initialization.',ram('0f4c1cf1','_isArguments',unary('export','array','arguments'))),
 ('Applying a spec of functions to build a result object breaks when a property named map receives method dispatch. Treat it as data.',ram('551f26ad','applySpec',unary('map','x'))),
 ('Find the starting and ending position of a target in a sorted array of integers. The first index can be wrong when duplicates span the middle. Keep the absent case.',keon('e24247f','search_range',[[[1,2,2,2,3],2],[[1,1,1],1],[[1,2],3],[[],1],[[1],1]])),
 ('Reordering list elements by source and destination indices must leave the list unchanged for out-of-range positions after resolving negative offsets. Never clamp them.',ram('f48836c2','move',[[a,b,[1,2,3,4]] for a,b in [(8,0),(0,-8),(-9,2),(2,9),(0,1),(-1,-2)]])),
 ('Empty collection detection should recognize DOM NodeList objects with zero length. Nonempty lists and null must return false. Keep other collection semantics.',ram('5649ffd8','isEmpty',unary(0,1,'array','null')))]
