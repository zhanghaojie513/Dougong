from cases14 import train,more,py,js,keon,ram,unary
train=train+[
 ('Cartesian product iterator inputs exhausted by repeat.',more('073d234','nth_product',[[[1,2],2],[[1,2],1]]))]
cases=[
 ('Partial Cartesian product exhausts iterator inputs with repeat greater than one. Keep the usual partial progression, including with ordinary sequences.',more('be5793a','partial_product',[[[1,2],2,True],[[1,2],2,False],[[2,3],1,True]])),
 ('Splitting after matching elements yields a spurious group for an empty iterable when the split limit is zero. Preserve the unsplit nonempty case.',more('ce676d2','split_after',[[[],0],[[1,2],0],[[1,2],1]])),
 ('Sliding windows over an empty iterable should yield nothing. Preserve padding for short nonempty sequences.',more('db4630b','windowed',[[[],2],[[1],2],[[1,2],2]])),
 ('Chaining values and iterables hides TypeError raised during iteration. Propagate that failure but continue treating scalars as individual items.',more('7847d43','value_chain',unary('bad',2,[1,2]))),
 ('Locating indices of sub-sequences with a window size passes private padding to the predicate. Pass just the items available at the end, so that short final windows can match.',more('d71c4ad','locate',[[[1],2],[[1],1],[[2,3,4],2]])),
 ('Combination with replacement index confuses None in an element with the end of the selection. Reject an out of order selection with ValueError and preserve valid positions.',more('1b74b56','combination_with_replacement_index',[[[2,None],[None,2]],[[None,2],[None,2]],[[1,1],[1,2]],[[],[1]]])),
 ('Running mean window size should accept integer-like objects implementing the index protocol and reject floats with TypeError. Keep unbounded and ordinary positive windows.',more('1fd388b','running_mean',[[[1,2,4],2.5],[[1,2,4],'index'],[[1,2,4],2],[[1,2],None]])),
 ('Divisibility check should throw TypeError for nonnumeric values instead of generic Error. Zero divisor remains false.',js('a14da3d','isDivisible',[[1,'1'],[4,2],[1,0],[None,3]])),
 ('Title case conversion should produce an empty string on an empty string and preserve the usual capitalization of words.',js('654c824','titleCaseConversion',unary('','hello world','HI'))),
 ('Maximum product of three array elements should throw Error for fewer than three items instead of returning a sentinel. Keep ordinary products.',js('67ec915','maxProductOfThree',unary([1,2],[1,2,3],[-1,-2,3]))),
 ('Recursive product of integers from 1 through n should throw RangeError with message Not a Whole Number for non-integer input and Not a Positive Number for negative integers. Preserve zero.',js('5364a1c','factorial',unary(0,3,-1,2.5))),
 ('Grouping items by key should not invent missing keys when testing membership or exhausting a missing group. Iterating over keys should only report observed keys.',more('2b8d5cd','bucket',unary('missing','membership','normal'))),
 ('Number of digits via logarithms must support negative numbers by counting digits of the magnitude. Preserve zero and positives.',keon('2c04f10','num_digits',unary(-23,0,20))),
 ('Neutral container for typed arrays must be a zero length instance of the same constructor. Preserve ordinary arrays.',ram('b38449a7','empty',unary('Int16Array','Uint8Array','array')))]
