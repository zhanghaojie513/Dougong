"""Unused upstream commits for the three-arm study."""
from cases import train

cases = [
    ('Computing the volume of a cube must raise ValueError for a negative side length. Preserve zero and positive lengths.',
     ('Python', '922887c', 'vol_cube', [[-1], [-2], [0], [2]])),
    ('Parsing a relative time delta must raise ValueError for nonblank garbage containing no recognized time value and unit. Preserve valid durations.',
     ('boltons', '1e6c795', 'parse_timedelta', [['garbage'], ['abc'], ['1h'], ['2m']])),
    ('Converting an Excel column title to a column number must handle lowercase letters the same as uppercase letters. Preserve uppercase labels.',
     ('Python', 'c6012e3', 'excel_title_to_column', [['a'], ['bc'], ['A'], ['AB']])),
    ('Exponential search should return -1 for an empty sorted collection. Preserve ordinary hits and misses.',
     ('Python', '00fab97', 'exponential_search', [[[], 1], [[], 5], [[2, 4], 2], [[2, 4], 7]])),
    ('Integer to Roman numeral conversion must raise ValueError above 3999. Preserve ordinary positive numbers in range.',
     ('Python', '351805c', 'int_to_roman', [[4000], [4001], [1], [4]])),
    ('Generating all combinations by backtracking must raise ValueError for a negative population size. Preserve ordinary combinations.',
     ('Python', '050b2a6', 'generate_all_combinations', [[-1, 1], [-2, 2], [3, 1], [4, 2]])),
    ('The iterative Fibonacci sequence builder must raise ValueError for a negative index instead of a generic exception. Keep zero and positive results.',
     ('Python', '3ad90ce', 'fib_iterative', [[-3], [-1], [0], [4]])),
    ('A two-input AND gate must raise ValueError for inputs outside the binary digits. Preserve the truth table.',
     ('Python', 'af2c1c8', 'and_gate', [[2, 1], [1, 3], [0, 0], [1, 1]])),
    ('The Collatz sequence generator must raise ValueError for a negative starting number. Preserve positive sequences.',
     ('Python', 'b995597', 'collatz_sequence', [[-1], [-3], [1], [4]])),
    ('Recursive binary search must raise ValueError on unsorted collections. Preserve the index of a found item in sorted input.',
     ('Python', 'b814cf3', 'binary_search_by_recursion', [[[2, 1], 1, 0, 1], [[3, 2], 2, 0, 1], [[1, 2], 1, 0, 1], [[2, 3, 5], 5, 0, 2]])),
    ('Lambert ellipsoidal distance must raise ValueError for latitudes outside [-90,90] or longitudes outside [-180,180]. Preserve valid calculations.',
     ('Python', '68473af', 'lamberts_ellipsoidal_distance', [[91, 0, 22, 12], [1, 200, 22, 12], [10, 23, 12, 24], [11, 20, 32, 40]])),
    ('Radix sorting integers must raise ValueError for negative elements. Keep ordinary nonnegative lists sorted.',
     ('Python', '5a6cc48', 'radix_sort', [[[-1, 3]], [[-2, 4]], [[3, 2]], [[4, 1, 2]]])),
    ('Carmichael number checking must raise ValueError for a negative integer. Preserve existing positive examples.',
     ('Python', '9a5a6c6', 'is_carmichael_number', [[-1], [-3], [561], [3]])),
    ('Finding combination sums must raise ValueError for an empty candidate list. Keep repeated use of positive candidates.',
     ('Python', 'e6b5d26', 'combination_sum', [[[], 3], [[], 2], [[2, 3], 4], [[1, 2], 3]])),
]

smoke = [[3], ['3s'], ['Z'], [[2, 3, 4], 3], [123], [2, 1], [3], [1, 0], [3], [[1, 2], 2, 0, 1], [1, 2, 3, 4], [[5]], [7], [[2], 2]]
