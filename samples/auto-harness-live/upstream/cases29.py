"""Unseen pydash and w3lib parent trees. Compatibility inputs are disjoint."""
from cases import train

cases = [
    ('Retrieving a random element from an empty collection should return None. Preserve singleton list behavior.',
     ('pydash', 'c24c5b0', 'sample', [[[]], [{}], [[5]], [['a']]])),
    ('Joining delimited path components produces two separators when all parts are roots. A path made entirely of delimiters and empty parts must contain just one delimiter. Preserve ordinary path components.',
     ('pydash', '719f709', 'delimitedpathjoin', [['/', '/', '/'], ['/', '/', '', '/'], ['/', 'a', 'b'], ['/', '/aa', 'bc']])),
    ('During URL canonicalization, resolving dot segments must retain empty path segments formed by consecutive slashes. Keep normal paths unchanged.',
     ('w3lib', '4865300', 'canonicalize_url', [['http://example.org/a//b'], ['http://example.org/a//./b'], ['http://example.org/a/b'], ['http://example.org/x']])),
    ('Computing common array elements should treat a trailing string or dictionary as an iterable of characters or keys. Keep ordinary list arguments.',
     ('pydash', '6ec5b83', 'intersection', [[['a', 'b', 'c'], 'bd'], [['a', 'b'], {'b': 2}], [[1, 2], [2]], [[3], []]])),
    ('Clamping a numeric value with the lower limit greater than the upper limit should give the lower bound. Preserve the behavior of ordered bounds.',
     ('pydash', 'c4e6e42', 'clamp', [[5, 3, 1], [3, 3, 1], [0, 1, 4], [2, 1, 4]])),
    ('String replacement with an escaped literal search pattern must treat backslashes in the replacement string literally, including a lone backslash. Preserve normal replacement and deletion.',
     ('pydash', 'ff279e0', 'replace', [['a/b', '/', '\\'], ['a,b', ',', '\\n'], ['abc', 'b', 'X'], ['aaa', 'a', '']])),
    ('Ordering collection records by multiple keys should raise ValueError for invalid direction strings, including uppercase variants. Preserve lowercase asc and desc.',
     ('pydash', '4bd2bcf', 'order_by', [[[[2], [1]], [0], ['ASC']], [[[2], [1]], [0], ['anything']], [[[2], [1]], [0], ['asc']], [[[2], [1]], [0], ['desc']]])),
    ('Cleaning URL query parameters with fragment retention enabled must not append a stray hash sign when there is no fragment. Keep nonempty fragments and selected parameters.',
     ('w3lib', '9be59e3', 'url_query_cleaner', [['page', ['id'], '&', '=', False, True, True], ['page?id=3', ['id'], '&', '=', False, True, True], ['page#section', ['id'], '&', '=', False, True, True], ['page?x=1#top', ['id'], '&', '=', False, True, True]])),
    ('Random sampling of multiple elements with a negative requested size should return an empty list. Preserve zero and positive sizes.',
     ('pydash', '3c7cfd8', 'sample_size', [[[1], -1], [[], -2], [[2], 1], [[1], 0]])),
    ('Formatting large integers with thousands separators loses significant digits above the exact float range. Keep integer precision for both signs and preserve requested decimal places.',
     ('pydash', '8d535c5', 'number_format', [[9007199254740993, 2], [-9007199254740993, 0], [32, 0], [18, 2]])),
    ('When joining web address components, preserve the original case of path segments containing a colon after a base address. Ordinary path joining should stay unchanged.',
     ('pydash', '96a6652', 'url', [['https://example.org/wiki', 'Category:Physics'], ['https://site.test/a', 'Foo:Bar'], ['https://example.org', 'X'], ['/abc', 'def']])),
    ('Generating a lowercase hyphenated slug must transliterate Latin letters including sharp s, ae ligature, stroked o and stroked l. Preserve ordinary ASCII slugs.',
     ('pydash', '05548fb', 'slugify', [['Ærøskøbing Straße'], ['Łódź'], ['Foo Bar'], ['abc']])),
    ('Population spread for integer data loses precision with a large common offset. Compute the average squared deviation without losing small differences between large integers. Preserve ordinary inputs.',
     ('pydash', '1b76ec5', 'variance', [[[1000000000000000000, 1000000000000000001]], [[1000000000000000000, 1000000000000000002]], [[1, 2]], [[1, 1]]])),
    ('A single-item slice requested at an index before the beginning of a sequence should return an empty slice. Preserve normal zero and positive offsets.',
     ('pydash', 'fe3c898', 'slice_', [[[1, 2], -4], [[1], -3], [[1, 2], 0], [[1, 2], 1]])),
]

smoke = [[[7]], ['/', 'b', 'c'], ['http://example.org/foo'], [[1, 2], [1]], [8, 1, 3], ['xx', 'x', 'y'], [[[3], [4]], [0], ['asc']], ['other?id=4#v', ['id'], '&', '=', False, True, True], [[4], 1], [13, 0], ['a', 'b'], ['test'], [[0, 0]], [[3], 0]]
