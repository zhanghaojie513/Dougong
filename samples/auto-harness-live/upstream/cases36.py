"""Study 36. Final four tasks reserved for held and transfer evaluation."""
from cases import train

cases = []
smoke = []

def add(problem, repo, rev, api, args, public):
    cases.append((problem, (repo, rev, api, args)))
    smoke.append(public)

add('Circular ladder graph construction must raise ValueError for a negative ladder length or a length below two. Preserve edges for valid lengths.',
    'networkx','59c5d203cf','circular_ladder_graph',[[-1],[-3],[1],[3],[4]],[5])
add('Removing a suffix from text should leave the original text unchanged when the suffix is empty. Preserve matching and absent suffix behavior.',
    'funcy','e61bbc3','cut_suffix',[['abc',''],['xyz',''],['abc','bc'],['abc','z']],['hello','lo'])
add('The base caching container must raise ValueError for a negative maximum size during initialization. Preserve zero and positive capacities.',
    'cachetools','dd181c5a72','Cache',[[-2],[-1],[0],[3]],[6])
add('Partial matching of two sets must check whether the source is a subset of the object. Preserve exact matches and empty subsets.',
    'pydash','79e5276','is_match',[[[1],[2]],[[2,3],[1]],[[1],[1]],[[1,2],[]]],[[2,3],[4]])
add('Fitting a Chebyshev approximation must raise ValueError for negative or otherwise nonpositive term limits. Preserve valid fits.',
    'mpmath','ba2a0da3a1','chebyfit',[[-1],[-2],[0],[3],[4]],[2])
add('Splitting iterator items into chunks with a step greater than the chunk size must skip gaps correctly. Preserve contiguous chunks.',
    'funcy','848dd6d','_cut_iter',[[False,2,3,list(range(10))],[True,2,3,list(range(8))],[False,2,2,[1,2,3]]],[True,1,1,[3,4]])
add('Asynchronous fluid clustering must raise ValueError for a negative or zero iteration limit. Preserve valid clustering.',
    'networkx','59aa95769c','asyn_fluidc',[[-1],[-4],[0],[2],[4]],[3])
add('NaN detection misses floating point and decimal NaNs. Preserve finite numeric behavior.',
    'pydash','3d14e67','is_nan',[['NaN',True],['NaN',False],['3',False],['2',True]],['5',False])
add('Splitting a sequence into chunks must raise ValueError for a negative size or step. Preserve valid overlapping chunks.',
    'funcy','a876c7e1cf','_cut',[[False,-1,2,[1,2]],[True,2,-1,[1,2]],[False,2,1,[1,2,3]]],[True,2,2,[4,5]])
add('Deep equality of independent cyclic lists must terminate and recognize equivalent cycles. Preserve ordinary list comparisons.',
    'pydash','869581c','is_equal',[[1,1,True],[2,2,True],[1,2,False],[3,3,False]],[2,3,False])
add('The base caching container must raise ValueError for a negative item size on insertion. Preserve size accounting for nonnegative items.',
    'cachetools','d5c7eea','Cache',[[5,-1],[4,-2],[4,0],[4,3]],[6,2])
add('Concatenating byte sequences should produce bytes. Preserve ordinary textual concatenation.',
    'funcy','19e9617','join',[[['a','b'],True],[['c','d'],True],[['a','b'],False]],[['x','y'],False])
add('Matrix initialization must raise ValueError for negative dimensions. Preserve valid square and rectangular shapes.',
    'mpmath','de1e15d49f','_matrix',[[-1],[-2,2],[2,-1],[2],[2,3]],[1,3])
add('Truncating a string with a regex separator should evaluate assertions against the full input. Preserve ordinary space boundaries.',
    'pydash','071add9','truncate',[[ 'foo bar baz',7,r'\s(?=\w)'],['foo bar baz',8,r'\w+$'],['foo bar baz',8,' ']],['abc',9,' '])
