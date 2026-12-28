"""Independent upstream tasks. First ten development, two held, two transfer."""
from cases import train, unary

def b(rev, api, args):
    return ('boltons', rev, api, args)

def i(rev, api, args):
    return ('inflection', rev, api, args)

cases = [
    ('Splitting an iterable with zero maximum splits nests the source one level too deep. Yield one list of its elements. Preserve normal delimiter handling.', b('4aa77cd','split_iter',[[[1,0,2],0,0],['abc','b',0],[[1,0,2],0,1],[[2,3],0]])),
    ('Converting an empty string to lower camel case raises an index error. Return an empty string for both capitalization modes and preserve ordinary underscored words.', i('f065930','camelize',[['',False],['',True],['foo_bar',False],['foo_bar']])),
    ('Human-readable byte sizes should roll over to the next unit at exact powers of 1024. Preserve values below and above the boundary.', b('766b554','bytes2human',unary(1024,1048576,1023,1025,1))),
    ('Generating URL slugs treats a custom backslash separator as replacement syntax. Use literal replacement text during substitution and deduplication. Keep default separators.', i('9326e91','parameterize',[['a b','\\'],['a b',r'\1'],['Hi World'],['ab cd','_'],['a b','']])),
    ('When computing exponential delay intervals without a count, factor one should yield one value for equal endpoints and raise ValueError for distinct endpoints. Preserve explicit counts.', b('ead236e','backoff_iter',[[2,2,None,1],[1,4,None,1],[1,4,3,1],[1,4]])),
    ('Converting text to title case should retain lowercase ordinal suffixes following numbers. Preserve ordinary title capitalization.', i('9060778','titleize',unary('1st place','2nd edition','hello world','foo_bar','3rd'))),
    ('Iterating over lines misses Unicode line and paragraph separators and incorrectly breaks on a space followed by 028. Preserve CRLF and ordinary newlines.', b('d12d86a','iter_splitlines',unary('a\u2028b','a\u2029b','a 028b','a\r\nb','x\ny'))),
    ('English singular noun conversion removes a trailing s from already singular gas, bias and atlas. Keep ordinary plural conversions working.', i('7b35f65','singularize',unary('gas','bias','atlas','cats','dogs'))),
    ('Aligned overlapping chunk ranges for zero input size should yield no chunks. Preserve positive sizes and normal offsets.', b('6270b5e','chunk_ranges',[[0,3,0,1,True],[0,2,3,1,True],[5,2],[8,4,0,1],[1,3]])),
    ('English plural noun conversion should use the irregular form feet for foot. Preserve ordinary nouns and already plural feet.', i('f1db1b3','pluralize',unary('foot','Foot','feet','cat','dogs'))),
    ('English singular noun conversion damages words ending in double s. Preserve class and glass while handling regular plurals.', b('1e61524','singularize',unary('class','glass','cats','dogs','birds'))),
    ('English plural noun conversion should use geese for goose and mongooses for mongoose. Preserve regular countable nouns.', i('94078c8','pluralize',unary('goose','mongoose','cat','cars'))),
    ('English plural conversion should add es to nouns ending in z such as buzz. Keep existing endings for fox and cat.', b('f387b64','pluralize',unary('buzz','waltz','fox','cat','dish'))),
    ('English singular conversion wrongly truncates reserves. Restore the final e and keep ordinary plural handling.', i('5999426','singularize',unary('reserves','Reserves','dogs','boxes','cats'))),
]
