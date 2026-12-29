"""Public behavior samples, ordered in covered/control pairs."""
from cases import train

cases, smoke = [], []

def add(problem, repo, rev, api, entry, args, check):
    cases.append((problem, (repo, rev, api, args, None, entry)))
    smoke.append(check)

def kw(*args, **kwargs):
    return dict(args=list(args), kwargs=kwargs)

add('Clipping text by terminal columns must raise ValueError for a negative end column below the sentinel -1. Preserve positive bounds.',
    'wcwidth','f7b9df5f48','clip','wcwidth:clip',[['hello',0,-2],['abc',1,-3],['hello',0,3],['abc',1,2]],['world',1,4])
add('Terminal string width measurement should stop at the string length when the requested character count exceeds it. Preserve prefix widths.',
    'wcwidth','4c91403','wcswidth','wcwidth:wcswidth',[['hello',999],['古',8],['abc',2],['xyz',3]],['ok',1])
add('Terminal text wrapping must raise ValueError for a negative or zero line width, including blank input. Preserve positive widths.',
    'wcwidth','d11cbea58a','SequenceTextWrapper','wcwidth:wrap',[['',-1],['',-2],['',0],['abc',2],['hello',4]],['ok',3])
add('Semantic release construction should reject underscores and surrounding spaces in numeric strings with ValueError. Preserve ordinary numbers.',
    'python-semver','bcf1812','Version','semver:Version',[['plain','1_0'],['plain',' 1'],['plain',1,2,3],['plain','2']],['plain',4])
def cron(n):
    return kw('* * * * *', 1700000000, max_years_between_matches=n)
add('Cron expression iteration must raise ValueError for a negative or zero limit on years between matches. Preserve the next timestamp for positive limits.',
    'croniter','c2f4cdf403','croniter','croniter:croniter',[cron(i) for i in [-2,-1,0,1,2]],cron(3))
add('Terminal text wrapping should keep wide characters followed by a hyphen within the line width. Preserve ordinary ASCII lines.',
    'wcwidth','d87b6a3','SequenceTextWrapper','wcwidth:wrap',[['古古-1abcdef',3],['古古-1abcdef',4],['abc',2],['hello',3]],['test',4])
add('Counting digit sequences with a given number of "non repeating elements" must raise ValueError for a negative or zero size or number limit. Preserve counts for positive inputs.',
    'Python','562cf31a9a','solution','project_euler.problem_074.sol2:solution',[[2,-4],[-1,10],[0,10],[10,1000],[2,22]],[3,12])
add('Semantic release construction should decode bytearray prerelease and build metadata to text. Preserve string metadata.',
    'python-semver','c2735a3','Version','semver:Version',[[kind,1,2,3,rc,'abc'] for kind in ('bytearray','plain') for rc in ('rc.1','beta')],['plain',2,3,4,'dev','5'])
add('Setting the number of copies in viewer preferences must raise ValueError for a negative copy count. Preserve nonnegative counts.',
    'pypdf','295594900e','ViewerPreferences','pypdf.generic:ViewerPreferences',[[-1],[-5],[0],[2]],[3])
add('Text wrapping at one column should drop leading spaces without emitting a blank line. Preserve nonblank words.',
    'wcwidth','f1793ab','SequenceTextWrapper','wcwidth:wrap',[[' hello',1],[' x',1],['ab',1],['abc',3]],['hi',2])
add('Delimited list construction must raise ValueError for a negative or zero minimum item count. Preserve parsing with default limits.',
    'pyparsing','18ea2e761a','delimited_list','pyparsing:delimited_list',[kw('a',min=-1),kw('a',min=0),['a'],['a',',']],['a',';'])
add('Bumping a semantic prerelease with an empty suffix should start the default release candidate sequence. Preserve existing numbered suffixes.',
    'python-semver','dc6f76c','Version','semver:Version',[['bump',1,2,3,''],['bump',2,0,0,''],['bump',1,2,3,'rc.1']],['bump',1,0,0,'beta.2'])
add('Louvain community detection must raise ValueError for a negative or zero maximum level. Preserve unbounded partitions.',
    'networkx','d709049549','louvain_communities','networkx.algorithms.community:louvain_communities',[kw(4,max_level=-1,seed=1),kw(5,max_level=0,seed=1),kw(4,seed=1),kw(6,seed=1)],kw(3,seed=1))
add('Terminal column clipping should preserve the original colors of surviving cells when carriage return or backspace overwrites text. Preserve plain text.',
    'wcwidth','45c4002','clip','wcwidth:clip',[['\x1b[31mabc\x1b[0m\bX',0,3],['\x1b[31mabc\x1b[0m\rX',0,3],['abc',0,2],['def',1,3]],['hello',1,4])
