"""Fresh upstream commits. Inputs for compatibility checks are separate."""
from cases import train

cases = [
    ('Removing matching surrounding delimiters should strip one entire multi-character marker from each end. Keep plain text and single-character markers working.',
     ('pydash', '1e068c3', 'unquote', [['**test**', '**'], ['<<<abc<<<', '<<<'], ['*x*', '*'], ['abc', '*']])),
    ('HTTP content type headers can have another media type after the charset parameter. Recognize both quoted and unquoted encodings followed by a comma. Keep ordinary headers working.',
     ('w3lib', 'f5f55f3', 'http_content_type_encoding', [['text/html;charset=utf-8, text/html'], ['text/html; charset="utf-8", text/html'], ['text/html;charset=utf-8'], ['text/plain']])),
    ('Rounding a number upward at negative decimal precision must not advance an exact multiple to the next multiple. Keep intermediate and fractional values working.',
     ('pydash', 'dd0a72a', 'ceil', [[600000, -5], [600001, -5], [1.4, 0], [1.23, 1]])),
    ('Deep assignment through an existing scalar or null intermediate should replace it with a container for the remaining path. Retain existing sibling fields.',
     ('pydash', 'e8bcb62', 'set_', [[{'a': 1}, 'a.b', 2], [{'a': None}, 'a.b', 2], [{'a': {}}, 'a.b', 2], [{'a': {'x': 2}}, 'a.b', 2]])),
    ('Base address extraction should resume after a script or noscript closing tag with whitespace or a slash before the angle bracket. Keep ordinary HTML working.',
     ('w3lib', 'cb7e28c', 'get_base_url', [["<script></script ><base href='https://found.example/'>"], ["<noscript></noscript/><base href='https://found.example/'>"], ["<base href='https://found.example/'>"], ['hello']])),
    ('Grouping a mapping by a property must operate on the mapping values instead of the keys. Preserve grouping of lists.',
     ('pydash', 'a4f73e3', 'group_by', [[{'x': {'a': 1}, 'y': {'a': 2}}, 'a'], [{'k': {'a': 2}}, 'a'], [[{'a': 1}], 'a'], [[{'a': 2}], 'a']])),
    ('When converting text to an integer with no radix, prefer decimal including leading zeros. Use hexadecimal only where decimal parsing fails. Keep explicit hexadecimal prefixes.',
     ('pydash', '93ef0ac', 'parse_int', [['010'], ['0b11'], ['0x10'], ['15']])),
    ('Removing multiple nested list entries must use original positions, deleting repeated references only once. Preserve ordinary single deletions.',
     ('pydash', 'f1843bd', 'omit', [[{'a': [1, 2, 3]}, 'a[0]', 'a[1]'], [{'a': [2, 3, 4]}, 'a[0]', 'a[0]'], [{'a': [1, 2]}, 'a[1]'], [{}, 'b']])),
    ('Recognize a timed HTML redirect when the final meta tag lacks its closing angle bracket at end of input or before a closing head tag. Preserve well-formed input and pages without redirects.',
     ('w3lib', '9e26111', 'get_meta_refresh', [['<meta http-equiv="refresh" content="5;url=newpage"', 'http://example.org'], ['<meta http-equiv="refresh" content="5;url=newpage"</head>', 'http://example.org'], ['<meta http-equiv="refresh" content="5;url=newpage">', 'http://example.org'], ['text', 'http://example.org']])),
    ('In a dotted property path, an even run of backslashes before a dot should decode escaped backslashes and keep the dot as a separator. Keep simple property paths.',
     ('pydash', '47f214e', '_to_path_keys', [['a\\\\.b.c'], ['lev\\\\.el'], ['a.b'], ['abc']])),
    ('Object assignment without source arguments must return the original destination unchanged. Keep existing merging behavior with sources.',
     ('pydash', '8ad2e85', 'assign', [[{}], [{'a': 2}], [{}, {'x': 1}], [{'x': 1}, {'x': 2}]])),
    ('Base address extraction should recognize markup inside custom elements whose name starts with script- or noscript-. Keep handling standard markup.',
     ('w3lib', 'c5d8a72', 'get_base_url', [["<script-x><base href='https://found.example/'>"], ["<noscript-x><base href='https://found.example/'>"], ["<base href='https://found.example/'>"], ['hello']])),
    ('Removing diacritics should also transliterate stroked Latin l and o in both cases. Preserve unaccented ASCII and ordinary accents.',
     ('pydash', 'f2d98af', 'deburr', [['łółć'], ['øŁ'], ['ABC'], ['café']])),
    ('When omitting a nested property from a sequence of records, return a mapping keyed by original positions. Keep ordinary dictionary behavior.',
     ('pydash', '99a99ec', 'omit', [[[{'a': 0}, {'a': 1}], '1.a'], [[{'x': 1}], '0.x'], [{'a': 2, 'b': 3}, 'a'], [{}, 'x']])),
]

smoke = [['!foo!', '!'], ['text/plain;charset=utf-8'], [5, 0], [{'a': {'c': 1}}, 'a.b', 2], ["<div><base href='https://found.example/'>"], [[{'a': 3}], 'a'], ['7'], [{'x': 1}, 'x'], ['hello', 'http://example.org'], ['x.y'], [{}, {'y': 3}], ["<div><base href='https://found.example/'>"], ['abc'], [{'b': 1}, 'a']]
