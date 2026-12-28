"""Fresh upstream fixes for study 34. The last two pairs are reserved."""
from cases import train

cases = [
    ('Stalin sort must return [] for an empty sequence. Preserve the existing nondecreasing subsequence for nonempty input.',
     ('Python', '5386e490', 'stalin_sort', [[[]], [''], [[1, 2]], [[3, 1, 4]]])),
    ('Interpolation search must find negative keys in sorted arrays. Preserve positive hits and misses.',
     ('keon', 'ab5de86', 'interpolation_search', [[[-5, -2, 1, 4], -5], [[-5, -2, 1, 4], -2], [[-5, -2, 1, 4], 1], [[-5, -2, 1, 4], 4]])),
    ('The sorted last index of a value must return -1 for an empty sequence. Preserve the last matching position for duplicate keys.',
     ('pydash', '938a9a1a', 'sorted_last_index_of', [[[], 1], [[], 4], [[1, 2], 1], [[3, 4], 4]])),
    ('Continued fraction expansion should use floor division for negative fractions. Preserve integer expansions.',
     ('Python', 'e887c14f', 'continued_fraction', [[-2.25], [-1.5], [2], [3]])),
    ('Modular division must raise ValueError for a negative divisor. Keep valid modular quotients.',
     ('Python', 'f5c3e7c8', 'modular_division', [[-2, 1, 7], [-3, 1, 7], [2, 1, 7], [3, 1, 7]])),
    ('Decimal number formatting must drop a minus sign when rounding produces zero. Preserve requested precision for positive values.',
     ('pydash', '6ef53178', 'number_format', [[-0.01, 0], [-0.001, 1], [12, 0], [14, 1]])),
    ('Linear search must return -1 for an empty sequence. Preserve zero-based positions for matching values.',
     ('Python', '799fde4c', 'linear_search', [[[], 1], [[], 3], [[3, 1], 1], [[3, 1], 3]])),
    ('Counting decimal digits should ignore the sign of a negative integer. Preserve positive digit counts.',
     ('keon', '2c04f10b', 'num_digits', [[-24], [-375], [11], [9]])),
    ('Sliding window replacement should return [] for an empty iterable even with a window wider than one element. Preserve ordinary substitutions.',
     ('more-itertools', 'af341af7', 'replace', [[[], 2], [[], 3], [[1, 2], 1], [[3, 4], 2]])),
    ('Finding the maximum element of an empty sequence should raise ValueError. Keep normal maximum values.',
     ('Python', '77b243e6', 'find_max', [[[]], [''], [[1, 2]], [[3, 1, 4]]])),
    ('Bucket sort should return [] for an empty sequence. Preserve sorted results for nonempty inputs.',
     ('Python', '2fa009aa', 'bucket_sort', [[[]], [''], [[1, 2]], [[3, 1, 4]]])),
    ('Word-aware string truncation should clamp a negative length to zero, leaving only the omission marker. Preserve short strings.',
     ('pydash', '462d2c1d', 'prune', [['Fe fi fo fum', -2], ['Fe fi fo fum', -5], ['abc', 4], ['cat', 3]])),
    ('The linear scan helper for ternary search should return -1 for an empty search interval. Preserve matching indices inside the interval.',
     ('Python', 'c6dd9753', 'lin_search', [[0, -1, [], 1], [0, -1, [], 3], [0, 2, [1, 2, 3], 1], [0, 2, [1, 2, 3], 2]])),
    ('Array splicing should remove nothing for a negative removal count. Preserve positive removal counts.',
     ('pydash', '24ae1aad', 'splice', [[[1, 2, 3], 0, -1], [[4, 5, 6], 0, -2], [[1, 2], 0, 1], [[1, 2], 1, 1]])),
]

smoke = [[[2, 1]], [[-5, -2, 1, 4], 7], [[1, 1], 1], [4], [4, 1, 7], [7, 2], [[1], 1], [123], [[1, 2, 3], 2], [[2, 1]], [[2, 1]], ['fox', 5], [0, 2, [4, 5, 6], 4], [[1, 2], 1, 0]]

# Additional independent probes when localization returns only the target.
neighbors = [None] * len(cases)
neighbors[1] = ('algorithms/search/linear_search.py','linear_search',[[[2,4],4],[[1,5],8]])
neighbors[10] = ('maths/abs.py','abs_val',[[-7],[3]])
