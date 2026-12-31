# Real upstream fixes. First two are acquisition only. Each task uses a different repository.
# Owner/repository, fix, expected declaration, symptom, graded inputs, independent preservation inputs.
tasks=[
('theskumar/python-dotenv','3f0e3e0b461cf7127e2753efbdf896bdff31db2e','DotEnv',
 'Environment file parsing must reuse a cached dictionary even when it is empty and falsy. Only None means the cache is absent. Preserve nonempty mappings.',
 ['', '# note', 'A=1','A=2\nB=3'],['C=4','D=5']),
('dbader/schedule','36cf9fe6e037da742a0ad4828599e6412a1528fd','Scheduler',
 'Looking up the next run time on an empty job queue should return None. Preserve the earliest scheduled time for nonempty queues.',
 [[],[5],[4,2]],[[7],[6,3]]),
('python-hyper/hpack','89cce964fded888d720289dcce881d4e1f35be80','Encoder',
 'Header encoding must use the indexed representation for a perfect match even when the matched value is empty and falsy. Only None means no matching value. Preserve partial matches and nonempty values.',
 [['accept',''],['user-agent',''],[':method','GET'],['accept','text/plain']],[[':method','POST'],['content-type','text/html']]),
('lepture/mistune','ac53009ecee7c8bd463c6bc18da885bf20a0167b','render_toc_ul',
 'Rendering a table of contents as an unordered list should return an empty string for an empty iterator. Preserve nested headings and list inputs.',
 [[1,[]],[1,[1,2]],[0,[]],[0,[1]]],[[0,[1,1]],[1,[1,2,1]]]),
('Delgan/loguru','38eea314bd2e8bffa6700aa15d91e5e70b498662','ExceptionFormatter',
 'Exception formatting must show the chained cause and context even when the exception value is falsy. Only None means the exception is absent. Preserve suppressed chains.',
 [[1,'cause'],[1,'context'],[0,'cause'],[1,'suppress']],[[0,'suppress'],[0,'context']]),
('litl/backoff','cb235b0025f800c5c883f36e9b0fa1e0e843efed','constant',
 'The fixed wait generator should yield the successive values of an iterable interval and stop at exhaustion. Preserve indefinite repetition of scalar intervals.',
 [[1,2],[0,3,4],[],2,0],[3,7]),
('PyCQA/isort','0a25574b92bf512b102f6cdd61a71f33fc1228ec','_with_star_comments',
 'Star imports must keep a bare hash sign even when the star comment is an empty and falsy string. Only None means no comment. Preserve ordinary star imports.',
 ['from sys import *  #\n','from os import *  #\n','from sys import *\n','from math import *  # hi\n'],['from time import *\n','from re import *  # ok\n']),
('Hukkin/tomli-w','293e0a19762b29081521234a95b8b13f59da6a45','dumps',
 'Serializing a nested table to a TOML string must raise ValueError for a negative indent. Preserve zero and positive indentation.',
 [-1,-4,0,2],[1,3]),
('simplejson/simplejson','9950b7e5f4443fff8defb51e80e41ab40d0a36b9','_make_iterencode',
 'JSON encoding must honor an explicitly supplied item sort key even when the callable is falsy or raises on truth testing. Only None means no callback. Preserve default sorting.',
 [['false',False],['raise',True],['true',False],['none',False]],[['none',True],['true',True]]),
('r1chardj0n3s/parse','19cc9b58ed5114542792873394d1a771cfe291da','int_convert',
 'Integer conversion with decimal format must detect a hexadecimal, binary or octal prefix following a space sign. Preserve signed and ordinary decimal inputs.',
 [' 0x1f',' 0b101',' 0o10',' 12','-5'],['+23','56'])]
tasks.extend([
('eliben/pycparser','81a12ca210a75969ca0d2a606369e65968cf14a6','CGenerator',
 'The C generator must emit braces for struct and union members even when the sequence is empty and falsy. Only None means a forward declaration. Preserve ordinary references.',
 [['Struct',[]],['Union',[]],['Struct',None],['Union',None],['Enum',None]],[['Struct',None,'B'],['Union',None,'C']]),
('keleshev/schema','2a756c7d6d1f78df97f428bbf130619cbcecc706','Schema',
 'JSON schema generation for optional properties must include explicit defaults such as zero, False and the empty string. Preserve nonempty string defaults.',
 [0,False,'','ok'],['yes','blue'])])
# New repositories reserved for the second, independent transfer check.
tasks.extend([
('lark-parser/lark','7398ba0087f3147e025155f226a9bbf408abf6dc','Template',
 'Tree template search must yield matching subtrees even when the match result is a falsy empty mapping. Only None means no match. Preserve unrelated subtrees.',
 [['leaf','leaf'],['leaf','root'],['leaf','other'],['leaf','different']],[['abc','other'],['xyz','unmatched']]),
('petl-developers/petl','7cffd4aea78c2a71db748c2cb1e50977199bafce','DistinctView',
 'Distinct rows must include the supplied count column even when its name is falsy. Only None means the field is omitted. Preserve ordinary names and grouping.',
 [['',True],[0,False],[False,True],[None,True],['n',False]],[['rows',True],['total',False]])])
