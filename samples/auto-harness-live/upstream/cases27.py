"""Independent parent trees. Renamed functions use their new name only in upstream reference execution."""
from cases import train

cases = [
    ('Word occurrence counts include spurious empty keys with repeated whitespace. Split on arbitrary whitespace including tabs and preserve repeated words.',
     ('Python', '098be359', 'word_occurence', [['x  y'], ['x\ty'], ['foo foo'], ['a']])),
    ('Computing the binomial coefficient using Pascal rows should raise ValueError for a negative row or negative selection count. Keep zero selections and ordinary coefficients.',
     ('Python', '28f4c161', 'binomial_coefficient', [[-1, 2], [1, -1], [4, 2], [1, 0]])),
    ('Sorting via a binary search tree fails for a one-shot iterable, including an empty iterator. Accept iterables and preserve the tuple result for lists.',
     ('Python', 'a0d8feb9', 'tree_sort', [[[1, 3, 2], True], [[], True], [[2, 3], False], [[], False]])),
    ('Decimal radix sorting skips the most significant digit when the largest number equals a power of ten. Preserve ordinary ascending order.',
     ('keon', '321d492', 'radix_sort', [[[10, 3]], [[100, 21]], [[4, 7]], [[2, 1]]])),
    ('The binary AND operator should raise TypeError for either operand that is not exactly an integer, including booleans. Check type before numeric comparisons. Keep negative integer ValueError and binary string output.',
     ('Python', '2b6f77bc', 'binary_and', [[True, 3], [2, False], [4, 2], [-1, 3]])),
    ('Computing the inverse of a two by two matrix must raise ValueError for incorrect dimensions before indexing rows. Preserve singular matrix errors and valid results.',
     ('Python', '91c671eb', 'inverse_of_matrix', [[[]], [[[1]]], [[[1, 0], [0, 1]]], [[[1, 2], [1, 2]]]])),
    ('Stable adaptive merge sorting fails for comparable items that implement only strict less-than. Avoid other comparison operators, preserve ties and keep the already ordered shortcut.',
     ('Python', 'a85209fe', 'adaptive_merge_sort', [[[3, 1, 2]], [[2, 2, 1]], [[]], [[1]]])),
    ('The harmonic series builder returns a string for an empty term count. Return an empty list for empty input, preserving numbered fractional terms and zero.',
     ('Python', 'af0810fc', 'harmonic_series', [[''], ['0'], ['2'], ['3']])),
    ('In topological sorting, raise ValueError before traversal when either the visited accumulator or the sort accumulator is not a list. Preserve traversal order.',
     ('Python', '6a539de4', 'topological_sort', [['a', 1, []], ['a', [], 3], ['a', [], []], ['b', [], []]])),
    ('Finding the maximum sum of a contiguous subarray should raise ValueError for an empty sequence before indexing. Keep all-negative inputs and mixed sums correct.',
     ('Python', '528b1290', 'max_subarray', [[[]], [[-3, -4]], [[1, 2, -1]]], 'max_subarray_sum')),
    ('Bitwise addition of integers must raise ValueError if either operand is negative. Keep zero and nonnegative sums.',
     ('keon', '9ea779c', 'add_bitwise_operator', [[-1, 0], [0, -2], [3, 4], [0, 0]])),
    ('Italian fiscal code gender extraction must decode day digits substituted by omocodia letters before interpreting the day. Preserve ordinary male and female results.',
     ('stdnum', 'ff4587f', 'get_gender', [['RSSMRAQRCMNFNLRG'], ['CNTCHR83TQMDVSVX'], ['RSSMRA83T01DVSVX'], ['RSSMRA83T41DVSVX']])),
    ('Recursive permutation generation must return a list containing one empty arrangement for an empty list. Keep the existing order for nonempty inputs.',
     ('Python', 'fceacf97', 'permute', [[[]], [[1]], [[1, 2]]], 'permute_recursive')),
    ('Chinese resident identity place-of-birth lookup should raise InvalidComponent for an unknown county even if the province exists. Preserve valid county metadata.',
     ('stdnum', 'abd454b', 'get_birth_place', [['361426199101010072'], ['11010519491231002X'], ['000000']])),]

smoke = [['word'], [6, 3], [[4], False], [[5]], [3, 1], [[[2, 0], [0, 2]]], [[4]], ['4'], ['d', [], []], [[4]], [4, 1], ['RSSMRA83T02DVSVX'], [[2]], ['110105199101010072']]
