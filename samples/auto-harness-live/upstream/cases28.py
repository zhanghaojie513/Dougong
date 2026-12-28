"""Fresh upstream parent trees with separate compatibility inputs."""
from cases import train

cases = [
    ('The Doomsday weekday algorithm misclassifies leap years in January and February at century boundaries. A century is a leap year only when divisible by 400.',
     ('Python', '533767ff', 'get_week_day', [[2000, 1, 1], [1900, 2, 1], [2024, 1, 3], [2015, 3, 8]])),
    ('Stable merge sorting of comparable elements should require only strict less-than comparisons. Keep the original order for equal keys and handle singleton lists.',
     ('Python', '9e845982', 'merge_sort', [[[3, 1, 2]], [[1, 1]], [[]], [[5]]])),
    ('Constructing a segment tree on an empty array should skip recursive building and preserve zero length. Keep ordinary construction unchanged.',
     ('Python', '0b0214c4', 'SegmentTree', [[[]], [[2, 1]], [[3]]])),
    ('Separating a string into words with a single character delimiter loses the final empty field for a trailing separator. Keep the default space and ordinary words.',
     ('Python', '2d68bb50', 'split', [['a,', ','], ['b '], ['a b'], ['x']])),
    ('Stock price span calculation checks the oldest stacked price during the backward scan. Compare the latest unresolved price and update the supplied output array in place.',
     ('Python', '5c505724', 'calculation_span', [[[5, 2, 3]], [[9, 5, 4, 5]], [[2, 3]], [[8]]], 'calculate_span')),
    ('Topological sorting by indegree should support sparse integer vertex labels in the adjacency mapping. Seed the queue in mapping order. Keep dense identifiers and cycle detection.',
     ('Python', '12ad81be', 'topological_sort', [[{'2': [4], '4': []}], [{'5': []}], [{'0': [1], '1': []}], [{'0': []}]])),
    ('Prefix sums over an inclusive range should raise ValueError for empty arrays, negative starts, reversed endpoints and endpoints beyond the array. Keep valid range sums.',
     ('Python', '580273ee', 'PrefixSum', [[[], 0, 0], [[1, 3], -1, 1], [[1, 3], 0, 1], [[3], 0, 0]])),
    ('Recursive bubble sorting should support objects with only strict less-than comparison. Preserve equal element order and handle empty lists.',
     ('Python', '2014a0d7', 'bubble_sort_recursive', [[[3, 1, 2]], [[1, 1]], [[]], [[5]]])),
    ('For row-by-row N queens placement check the upper column and both upward diagonals for conflicts. Ignore queens in rows below the proposed position.',
     ('Python', '183fa06f', 'is_safe', [[[[0, 0, 1], [0, 0, 0], [0, 0, 0]], 1, 1], [[[0, 0], [0, 1]], 0, 0], [[[0, 0], [0, 0]], 0, 1], [[[1, 0], [0, 0]], 1, 0]])),
    ('ISO 6346 shipping container code normalization must remove internal spaces before uppercasing. Preserve codes without spaces.',
     ('stdnum', '3e344d1', 'compact', [['CSQU 305438 3'], ['cs qu3054383'], ['CSQU3054383'], ['ABCD']])),
    ('Stooge sorting comparable items should only use strict less-than for endpoint comparison. Keep recursive subranges and the result for short sequences.',
     ('Python', '4d05248b', 'stooge_sort', [[[3, 1, 2]], [[1, 1]], [[]], [[5]]])),
    ('Credit card initial digit validation should accept prefixes 34, 35, 37, 4, 5 or 6, including single-digit matches. Reject unrelated leading digits even if the second digit matches.',
     ('Python', '366a0f18', 'validate_initial_digits', [['4'], ['24'], ['34'], ['41']])),
    ('Retrieving the initial item of an iterable without a default should explicitly chain the empty iterator StopIteration as the cause of ValueError. Keep supplied defaults and ordinary items.',
     ('more-itertools', '739a8fa', 'first', [[[], False], [[], True], [[4], False], [[3, 1], False]])),
    ('Heap sorting should support objects exposing only strict less-than. Update both child comparisons during heap restoration and preserve ascending order.',
     ('Python', 'dbf22d3c', 'heap_sort', [[[3, 1, 2], True], [[1, 1], True], [[], True], [[5], True]])),
]

smoke = [[2001, 4, 5], [[7]], [[1, 2, 3]], ['a b c'], [[3, 2]], [{'0': [0]}], [[4, 5], 1, 1], [[7]], [[[0]], 0, 0], ['ZZZZ'], [[7]], ['51'], [[8], False], [[7], True]]
