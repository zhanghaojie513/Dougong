"""Study 22. Each revision must be absent from training and studies 1–21."""
from cases import train
from cases21 import more


def underscore(rev, api, args):
    return ('underscore', rev, api, args)


def ramda(rev, api, args):
    return ('ramda', rev, api, args)


cases = [
    ('Taking the last n items of an iterable should raise ValueError for a negative size even when the iterable has a known length. Keep short inputs and nonnegative sizes working.',
     more('d64a7d69', 'tail', [[-1, [1, 2]], [-3, []], [0, [1, 2]], [2, [1, 2, 3]], [3, [1]]])),
    ('Finding the maximum element of a null collection with a numeric iteratee throws on index access. Return negative infinity for this case. Preserve ordinary numeric maxima.',
     underscore('a06437e', 'max', [[None, 1], [[1, 2, 3], 1], [[3, 1]], [[0, 4], 0]])),
    ('Exchanging two positions in a list or string must ignore an index equal to the length. Keep negative indices counted from the end and preserve ordinary exchanges.',
     ramda('f64d990d', 'swap', [[0, 2, [1, 2]], [3, 0, 'abc'], [-1, 0, [1, 2, 3]], [0, 1, [3, 4]], [4, 1, [2, 3]]])),
    ('Yielding the indices of a matching value in a general iterator should accept negative start and stop bounds with the same semantics as sequences. Preserve absolute positions and positive bounds.',
     more('43decdd7', 'iter_index', [[[1, 2, 1], 1, -2, None, True], [[1, 2, 1], 1, 0, -1, True], [[1, 2, 1], 1, 0, None, True], [[3, 1], 1, 0, 2, False]])),
    ('Converting an iterable to a real array returns null for a boxed empty string. Return an empty array and preserve surrogate pairs, plain strings and array inputs.',
     underscore('8c3f429', 'toArray', [['', True], ['ab', True], ['😀', True], ['', False], [[1, 2], False]])),
    ('Associating a nested value along a path should replace a primitive intermediate with an object or array as appropriate. Do not copy character indices from strings. Preserve existing object properties and the original input.',
     ramda('ab928b3a', 'assocPath', [[['x', 'y'], 3, {'x': 'abc'}], [['x', 0], 2, {'x': 'a'}], [['x', 'y'], 1, {'x': {'z': 0}}], [['a'], 1, {}]])),
    ('Breaking an iterable into lists of a given size with strict mode enabled must reject None size with ValueError even for empty input. Preserve unlimited non-strict and fixed-size behavior.',
     more('355f590', 'chunked', [[[1, 2], None, True], [[], None, True], [[1, 2], None], [[1, 2], 1]])),
    ('Deep equality should be symmetric between primitive NaN and a boxed NaN number. Preserve unequal finite comparisons and ordinary number equality.',
     underscore('7c13246', 'isEqual', [['nan', 'boxed'], ['boxed', 'nan'], ['nan', 3], [1, 1], [1, 2]])),
    ('Dividing a finite iterable into evenly sized lists must work for sized collections without slicing, including dictionary keys. Keep the larger groups first, respect the maximum size and handle empty input.',
     more('9de32b33', '_chunked_even_finite', [[5, 2, True], [3, 2, True], [4, 2, False], [0, 2, False]])),
    ('Looking up a nested property by path with a fallback must return the default when an existing property contains null. Preserve explicit false values, missing property defaults and ordinary values.',
     ramda('db109735', 'pathOr', [[42, ['a'], {'a': None}], [42, ['a'], {'a': False}], [42, ['a'], {}], [42, ['a'], {'a': 2}]])),
    ('Running mean should accept a window length implementing the integer index protocol and reject a fractional length with TypeError. Preserve integer and unlimited windows.',
     more('670b715b', 'running_mean', [[[2, 4, 6], 'index'], [[2, 4, 6], 2], [[3, 4], None], [[2, 4], 1.5]])),
    ('Deep comparison of typed arrays should compare only the visible byte range of each view. Ignore differences in backing buffer prefixes or suffixes but detect unequal visible elements.',
     underscore('6dcec46', 'isEqual', [['view', [1, 2], [3, 2], 1, 2], ['view', [1, 2, 3], [1, 2, 0], 0, 2], ['view', [1, 2], [3, 4], 0, 1], ['view', [1], [1], 0, 1]])),
    ('Updating an object property through a transformation must pass the original value to the callback for a symbol key. Keep string keys working and do not mutate the input.',
     ramda('2e6dfaf0', '_modify', [[True, 3], [True, 0], [False, 4], [False, 1]])),
    ('The sliding window running mean loses a small incoming value when a very large outgoing value expires. Subtract the expired item before accumulating the new one, preserving warm-up averages and ordinary windows.',
     more('1f0053e0', '_windowed_running_mean', [[[1e18, 1, 2], 1], [[1e18, 0, 2], 2], [[1, 2, 3], 2], [[3], 1]])),
]
