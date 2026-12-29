"""Study 37. Five development pairs followed by held and transfer pairs."""
from cases import train

cases = []
smoke = []

def add(problem, repo, rev, api, args, public):
    cases.append((problem, (repo, rev, api, args)))
    smoke.append(public)

add('Semantic release construction must raise ValueError for a negative fractional major, minor or patch number even when integer conversion truncates it to zero. Preserve valid parts.',
    'python-semver','0358e49','Version',[[-0.5],[2,-0.2],[2,1,-0.1],[0],[1,2,3]],[4,3,2])
add('Counting nonisomorphic trees of order zero or one should return zero and one respectively. Preserve counts for larger orders.',
    'networkx','f6a23d3637','number_of_nonisomorphic_trees',[[0],[1],[3],[4]],[5])
add('Airy function zero computation must raise ValueError for a negative root index or index zero. Preserve positive root indices.',
    'mpmath','2b0eb67a22','_airy_zero',[[-1],[-3],[0],[1],[2]],[3])
add('Terminal display width of a watch emoji with repeated text presentation selectors should apply the narrowing only once. Preserve ordinary text widths.',
    'wcwidth','c0dc90b','wcswidth',[['⌚︎︎'],['⌚︎︎︎x'],['abc'],['⌚'] ],['ok'])
add('Weisfeiler Lehman graph hashing must raise ValueError for a negative or zero iteration count. Preserve labeled undirected graph hashes for positive iterations.',
    'networkx','400983fdf1','weisfeiler_lehman_graph_hash',[[-1],[-2],[0],[2],[3]],[4])
add('Decoding byte strings as prerelease and build metadata in semantic versions should yield plain text. Preserve string metadata.',
    'python-semver','f5f3302','Version',[['bytes','rc','abc'],['bytes','beta','123'],['text','dev','42']],['text','qa','5'])
add('Hurwitz zeta evaluation must raise ValueError for a negative integral shift when the exponent exceeds one. Preserve positive shifts.',
    'mpmath','f6d7888007','_hurwitz',[[2,-2],[3,-1],[2,2],[3,4]],[2,3])
add('Clearing a collection should return a zero-length string for text inputs and a zero-length bytes object for binary inputs. Preserve list and dictionary types.',
    'funcy','7cfb946','empty',[['abc','text'],['def','bytes'],[[1,2],'list'],[{'a':2},'dict']],[[3],'list'])
add('Scale free graph generation must raise ValueError for a negative incoming or outgoing degree bias. Preserve valid graph sizes.',
    'networkx','643f45705e','scale_free_graph',[[3,-1,0],[3,0,-2],[3,0,0],[5,1,1]],[6,1,1])
add('Slicing across an undefined prerelease component must raise IndexError. Preserve slices selecting only defined numeric components.',
    'python-semver','011d37a','Version',[['slice',0,4],['slice',0,5],['slice',0,2],['slice',1,3]],['slice',1,2])
add('Semantic release construction must raise ValueError for a negative integer in any numeric component. Preserve zero and positive components.',
    'python-semver','0309c63','VersionInfo',[[-1],[1,-2],[2,1,-3],[1,0,0],[2,1,3]],[4,0,1])
add('Compatibility of semantic versions should recognize equivalent prereleases with differently padded numeric suffixes. Preserve unequal prerelease handling.',
    'python-semver','72734e6','Version',[['compatible','rc.07','rc.7'],['compatible','rc.09','rc.9'],['compatible','a','b'],['compatible','rc','rc']],['compatible','dev','beta'])
add('The longest path in a directed acyclic graph must return [] for an empty graph. Preserve paths for ordinary directed chains.',
    'networkx','00a4357312','dag_longest_path',[[0],[2],[3],[4]],[5])
add('Clipping text by terminal columns with tab size zero should treat tabs as having zero width. Preserve windows without tabs.',
    'wcwidth','36d0c36','clip',[['a\tb',2,10],['\txyz',1,3],['abc',0,2],['abcd',1,3]],['hello',0,4])
