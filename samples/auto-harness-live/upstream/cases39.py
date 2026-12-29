"""Study 39 public behavior samples, ordered in covered/control pairs across diverse repos."""
from cases import train

cases, smoke = [], []

def add(problem, repo, rev, api, entry, args, check):
    cases.append((problem, (repo, rev, api, args, None, entry)))
    smoke.append(check)

def kw(*args, **kwargs):
    return dict(args=list(args), kwargs=kwargs)

add('QR code initialization must raise ValueError for a negative border width. Preserve zero and positive border widths.',
    'python-qrcode','5b494fb56e','QRCode','qrcode:QRCode',[kw(border=-1),kw(border=-2),kw(border=0),kw(border=4)],kw(border=2))
add('Updating an ordered set with multiple iterables should flatten elements from every iterable instead of inserting the iterables themselves. Preserve single-iterable updates.',
    'boltons','a180020c76','IndexedSet','boltons.setutils:IndexedSet',[[[1,2],[3,4]],[[1],[2],[3]],[[1,2]]],[[5,6]])
add('Generating a positive pyfloat must raise ValueError for a negative or zero max_value. Preserve positive floats.',
    'faker','340af89ff1','Provider','faker:Faker',[[-1],[-0.5],[0],[10],[50]],[25])
add('Array element index lookup on a Python range from a nonzero starting position should return the matching position or -1 when absent. Preserve list lookups.',
    'pydash','8493b506d7','index_of','pydash:index_of',[['range',10,5,2],['range',10,1,3],['list',[1,2,3],2,0],['list',[4,5,6],9,0]],['list',[7,8,9],8,0])
add('Segmented prime generation in maths must raise ValueError for a negative, zero, or floating-point limit. Preserve prime lists for positive integer limits.',
    'Python','2122474e41','sieve','maths.segmented_sieve:sieve',[[0],[2.5],[-1],[8],[15]],[10])
add('Deleting a context-wrapped property descriptor should invoke the underlying property deleter rather than raising AttributeError. Preserve getting and setting wrapped properties.',
    'funcy','2da8b5e048','wrap_prop','funcy:wrap_prop',[['del',10],['del',42],['get',5],['set',7]],['get',9])
add('QR code initialization must raise ValueError for a negative or zero box size. Preserve positive box sizes.',
    'python-qrcode','98f9aa699e','QRCode','qrcode:QRCode',[kw(box_size=-1),kw(box_size=-2),kw(box_size=0),kw(box_size=1),kw(box_size=10)],kw(box_size=5))
add('Iterating over a time-expiring cache while updating its entries should visit every key once without terminating early. Preserve ordinary key iteration.',
    'cachetools','e142483178','TTLCache','cachetools:TTLCache',[['update',[1,2,3]],['update',[4,5]],['plain',[1,2,3]]],['plain',[7,8]])
add('Decoding sparse6 graph byte strings must raise ValueError for negative shifted byte values below ASCII 63. Preserve valid graph encodings.',
    'networkx','51d7a1802f','from_sparse6_bytes','networkx:from_sparse6_bytes',[[':\x00'],[':!'],[':?`'],[':@']],[':A'])
add('Comparing a semantic release against a tuple or mapping containing an infinite numeric component should return False instead of raising OverflowError. Preserve ordinary comparisons.',
    'python-semver','2555adfa25','_comparator','semver:Version',[['eq_inf','dict'],['eq_inf','tuple'],['eq_tuple',1,2,3],['eq_tuple',2,0,0]],['eq_tuple',3,0,0])
add('Normalized rich club calculation must raise ValueError for a negative or zero sample count. Preserve unnormalized results.',
    'networkx','bf130bfec4','rich_club_coefficient','networkx:rich_club_coefficient',[kw(5,normalized=True,n_samples=-1),kw(5,normalized=True,n_samples=0),kw(5,normalized=False)],kw(4,normalized=False))
add('Comparing two inverted sets with subset or superset operators should evaluate containment without raising AttributeError. Preserve membership tests.',
    'boltons','ec1ff9f672','_ComplementSet','boltons.setutils:complement',[['le','ab','a'],['le','a','ab'],['ge','a','ab'],['in','ab','c'],['in','ab','a']],['in','xy','z'])
add('Modularity-maximizing community detection must raise ValueError for a negative or zero target community count. Preserve default partitions.',
    'networkx','5867cbae81','greedy_modularity_communities','networkx.algorithms.community:greedy_modularity_communities',[kw(4,n_communities=-1),kw(4,n_communities=0),kw(4),kw(6)],kw(5))
add('Reverse grapheme iteration should keep Prepend characters attached to ASCII bases with extenders while separating them from DELETE controls. Preserve ordinary ASCII strings.',
    'wcwidth','c290e10dc3','_find_cluster_start','wcwidth:iter_graphemes_reverse',[['\u0600\x7f'],['\u0600a\u0301'],['abc'],['hi']],['ok'])
