"""Unused upstream commits for the three-arm study."""
from cases import train

cases = [
    ('Iterative calculation of the product of integers from one through n should raise ValueError for a negative integer. Preserve zero and positive results.',
     ('keon', '447e02d', 'factorial', [[-1], [-4], [0], [2]])),
    ('Reading zero characters across multiple file streams should produce an empty string. Preserve reads within one file and across file boundaries.',
     ('boltons', 'd885f05', 'MultiFileReader', [['ab', 'cd', 0], ['e', 'f', 0], ['ab', 'cd', 1], ['ab', 'cd', 3]])),
    ('Game tree scoring by alternating maximizing and minimizing players should raise ValueError when the number of leaf scores is not a power of two. Preserve ordinary scores.',
     ('Python', '3a82959', 'minimax', [[0, 0, True, [0, 1, 2], 1], [0, 0, True, [0, 1, 2, 3, 4], 1], [0, 0, True, [0, 1], 1], [0, 0, True, [0, 1, 2, 3], 1]])),
    ('Sliding window iteration must raise ValueError for a negative step. Preserve padding and positive steps.',
     ('more-itertools', '14f943a', 'windowed', [[[1, 2, 3], 2, None, -1], [[1, 2, 3], 2, None, -2], [[1, 2, 3], 2, None, 1], [[1, 2, 3], 2, None, 2]])),
    ('Named list creation should raise ValueError for invalid Python field identifiers containing superscript digits, before attempting class generation. Preserve ordinary field names.',
     ('boltons', '922e7b2', 'namedlist', [[['a²']], [['b³']], [['a']], [['b']]])),
    ('The arithmetic series sum should raise ValueError for a negative number of terms. Keep the existing function name and valid floating point results.',
     ('Python', '321cff5', 'sum_of_series', [[1.0, 2, -1], [1.0, 2, -2], [1.0, 2, 1], [1.0, 2, 2]], 'sum_of_ap_series')),
    ('The sieve of Eratosthenes should raise ValueError for a negative upper bound. Preserve prime output for positive bounds.',
     ('Python', '7c1d23d', 'prime_sieve_eratosthenes', [[-2], [-3], [10], [6]])),
    ('The binary OR operator must check input types before comparing values. A noninteger operand must raise TypeError even below zero. Preserve valid binary strings.',
     ('Python', '0946da0', 'binary_or', [[-1.5, 1], [1, -0.5], [0, 0], [1, 2]])),
    ('Recursive linear search should raise ValueError for a negative lower or upper bound. Keep ordinary matching indices.',
     ('Python', '9ea9f2c', 'rec_linear_search', [[[3, 4], -1, 1, 3], [[3, 4], 0, -1, 4], [[3, 4], 0, 1, 3], [[3, 4], 0, 1, 4]])),
    ('Locating positions with a predicate over sliding windows must raise ValueError for a window size of zero. Keep positive sizes.',
     ('more-itertools', 'aaf4ffe', 'locate', [[[1, 2], 0], [[3], 0], [[1, 2, 3], 1], [[1, 2, 3], 2]])),
    ('Counting trailing zero bits must raise ValueError for zero including boolean false. Preserve positive integers.',
     ('Python', '683856c', 'binary_count_trailing_zeros', [[0], [False], [8], [2]])),
    ('Seeking to a negative absolute position in a spooled text stream must raise ValueError. Preserve valid text offsets.',
     ('boltons', '4e5faa3', 'SpooledStringIO', [[-1], [-2], [0], [1]])),
    ('Checking whether side lengths form a polygon should raise ValueError for a negative side. Preserve valid and impossible triangles with positive sides.',
     ('Python', 'fdf095f', 'check_polygon', [[[-1, 2, 3]], [[-2, 3, 4]], [[2, 3, 4]], [[1, 2, 7]]])),
    ('Cyclic sorting should raise ValueError for out of range elements above the array length before changing the input. Preserve sorting of permutations.',
     ('Python', 'c2318ab', 'cyclic_sort', [[[3, 1]], [[4, 2]], [[1, 2]], [[2, 1]]])),
]

smoke = [[4], ['x', 'y', 2], [0, 0, True, [0, 1, 2, 3, 4, 5, 6, 7], 1], [[1, 2, 3], 2, None, 3], [['c']], [1.0, 2, 3], [7], [3, 2], [[3, 4], 0, 0, 3], [[1, 2, 3], 3], [3], [2], [[3, 3, 3]], [[3, 1, 2]]]

# Separate host checks, never included in retrieval or model messages.
# None denotes another declaration in the same file.
neighbors = [
    (None,'factorial_recur',[[0],[4]]),
    (None,'SpooledStringIO',[[0],[3]]),
    ('backtracking/all_combinations.py','combination_lists',[[3,1],[4,2]]),
    (None,'first',[[[4,5]],[[7]]]),
    (None,'namedtuple',[['Record',['left','right'],1,2],['Pair',['x','y'],3,4]]),
    ('maths/abs.py','abs_val',[[-4],[3]]),
    ('maths/abs.py','abs_val',[[-1],[8]]),
    ('bit_manipulation/binary_and_operator.py','binary_and',[[1,3],[0,2]]),
    (None,'linear_search',[[[1,2],1],[[3,4],4]]),
    (None,'first',[[[8]],[[5,4]]]),
    ('bit_manipulation/binary_or_operator.py','binary_or',[[1,3],[0,2]]),
    (None,'MultiFileReader',[['a','bc',1],['ab','cd',3]]),
    ('maths/abs.py','abs_val',[[-2],[9]]),
    ('sorts/insertion_sort.py','insertion_sort',[[[3,1,2]],[[1,2]]]),
]
