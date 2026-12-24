from cases13 import train,py,js,keon,ram,unary
def more(rev,name,args):return ('more-itertools',rev,name,args)
train=train+[
 ('Empty iterable should yield no empty group when splitting.',more('2e81a56','split_before',[[[]],[[1,2]]])),

 ('Negative size must raise ValueError.',more('958990e','sliced',[[[1],-2],[[1,2],1]])),
 ('Falsey callable supplied by user must remain active.',more('67fcf64','bucket',[[[1,2],True],[[1,2],False]]))]
cases=[
 ('Evenly balanced chunks should reject negative size with ValueError, yield nothing at zero and preserve the normal distribution.',more('fbd5513','chunked_even',[[[1],-1],[[1],0],[[1,2,3],2]])),
 ('Unique elements detection ignores a falsey callable key. Apply the supplied key even if it is falsey.',more('71e070b','all_unique',[[[1,3],True],[[1,2],True],[[2,4],False]])),
 ('Constrained batches of items with limited combined size should reject nonpositive item limits with ValueError even for empty data.',more('d032cab','constrained_batches',[[['a','b'],3,0],[[],3,-1],[['a','b'],3,2]])),
 ('Even interleaving of iterables crashes with no inputs. Yield nothing and keep existing proportions for valid inputs.',more('f51a53b','interleave_evenly',[[[]],[[[1,2],[3,4]]],[[[1],[2]]]])),
 ('Replacing subsequences leaks padding for an empty iterable. Preserve legitimate None elements and ordinary matching windows.',more('af341af','replace',[[[],2],[[None],2],[[1,2],2],[[1,2],1]])),
 ('Cartesian product index lookup must accept an iterator as the element, reject wrong arity with ValueError and still return its zero based position.',more('cf186b5','product_index',[[[1,4],True],[[2,4],False],[[1],True]])),
 ('Exactly counting items satisfying a predicate should return False for all negative counts and preserve zero count behavior.',more('adeda34','exactly_n',[[[1],-3],[[],0],[[1],1],[[1],0]])),
 ('Nth permutation lookup with length larger than the population has no valid index and should raise IndexError. Negative lengths still raise ValueError.',more('def2d82','nth_permutation',[[[1],2,0],[[1],-1,0],[[1,2],1,1]])),
 ('Nth combination with replacement must allow lengths larger than the population and the empty combination of an empty pool. Raise IndexError when no such selection exists.',more('06f3181','nth_combination_with_replacement',[[[1],2,0],[[],0,0],[[],1,0],[[1,2],1,0]])),
 ('Extraction of a single item ignores falsey exception instances for empty and oversized iterables. Raise the supplied exceptions even if falsey.',more('def2dab','one',[[[]],[[1]],[[1,2]]])),
 ('Zipping with scalar broadcasting should yield nothing when called with no arguments. Preserve scalar and iterable mixing.',more('8208096','zip_broadcast',[[],[1],[1,[2,3]]])),
 ('Sliding windows with zero or negative size should report ValueError even on an empty sequence.',more('71b46b0','windowed',[[[],0],[[1],-1],[[1,2],1]])),
 ('Greatest common divisor of integers should never be negative even when either or both operands are negative. Preserve ordinary cases and raise ValueError if either operand is zero.',keon('3074384','gcd',[[4,-6],[-6,-4],[4,6],[3,0]])),
 ('Absolute magnitude of numeric values should reject objects including null and empty arrays with TypeError instead of converting them to zero. Preserve numbers and numeric strings.',js('c5a2566','abs',unary([],None,[1],-2,'-3')))]
