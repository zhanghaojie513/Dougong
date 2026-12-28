"""Unseen parent trees, balanced by contract coverage before retrieval."""
from cases import train

cases = [
    ('Computing the surface area of a cube should raise ValueError for a negative side length. Preserve zero and positive sides.',
     ('Python', '121dddc', 'surface_area_cube', [[-1], [-3], [0], [2]])),
    ('Suffix substitution using a regular expression should apply only once when a nonempty suffix is followed by an empty match at the same boundary. Preserve single empty matches.',
     ('pydash', '4fb9058', 'replace', [['hello  ', '\\s*', '!', False, 0, False, False, True], ['hi ', '\\s*', '!', False, 0, False, False, True], ['hello', '\\s*', '!', False, 0, False, False, True], ['hi', '\\s*', '!', False, 0, False, False, True]])),
    ('Converting a fixed width bit string to a list of booleans should preserve leading zero padding up to the specified length. Keep unpadded values.',
     ('boltons', '40a7b47', 'Bits', [[1, 4], [0, 3], [2, 2], [7, 3]])),
    ('Fibonacci search must return -1 for an empty sorted array. Preserve found positions and absent values.',
     ('Python', '21581ea', 'fibonacci_search', [[[], 1], [[], 3], [[1, 3], 1], [[1, 4], 5]])),
    ('Building a geometric series must keep the terms numeric instead of converting later products into strings. Preserve single-term and zero-length results.',
     ('Python', 'a984652', 'geometric_series', [[3, 1, 2], [4, 2, 3], [1, 2, 3], [0, 1, 1]])),
    ('Generating rows of Pascal triangle must raise ValueError for a negative row count. Preserve zero and positive counts.',
     ('Python', 'fecbf59', 'generate_pascal_triangle', [[-2], [-1], [0], [3]])),
    ('Game tree recursive scoring must raise ValueError for a negative starting depth. Preserve the maximizing and minimizing results at an ordinary depth.',
     ('Python', '53c2a24', 'minimax', [[-1, 0, True, [4, 7, 2, 3], 1], [-1, 0, False, [4, 7, 2, 3], 1], [0, 0, True, [4, 7, 2, 3], 1], [0, 0, False, [4, 7, 2, 3], 1]])),
    ('HTML to Unicode conversion must interpret UTF-16 and UTF-32 labels from the body as big endian by default, consistent with header encoding resolution. Preserve ordinary encodings.',
     ('w3lib', '6044c19', 'html_to_unicode', [['<meta charset="utf-16">'], ['<meta charset="utf-32">'], ['<meta charset="utf-8">'], ['<meta charset="latin-1">']])),
    ('Drawing a random Cartesian product must raise ValueError for a negative repeat count. Preserve zero and positive repetitions.',
     ('more-itertools', '7807902', 'random_product', [[[1], -1], [[2], -2], [[1], 0], [[2], 2]])),
    ('Boolean conversion must evaluate custom truth patterns independently so an inline case-insensitive flag in a later rule works. Preserve ordinary true and false values and the unknown result.',
     ('pydash', '8ee6cb7', 'to_boolean', [['YeS', ['^other$', '(?i)^yes$'], []], ['never', ['^other$', '(?i)^yes$'], []], ['true'], ['0']])),
    ('Base URL extraction must ignore content inside script and noscript when a false closing tag uses vertical tab followed by extra name characters. Preserve ordinary markup.',
     ('w3lib', '7a0df9e', 'get_base_url', [["<script></script\x0bx><base href='https://found.example/'>"], ["<noscript></noscript\x0bx><base href='https://found.example/'>"], ["<base href='https://found.example/'>"], ['hi']])),
    ('The recursive factorial product should raise ValueError for a negative integer. Preserve the zero base case and positive products.',
     ('Python', '814750e', 'fact', [[-2], [-1], [0], [4]], 'factorial')),
    ('Recursive binary exponentiation should raise ValueError for a negative exponent. Preserve the zero power and positive integer powers.',
     ('Python', '06edc0e', 'binary_exponentiation', [[2, -1], [3, -2], [3, 0], [2, 4]], 'binary_exp_recursive')),
    ('Removing an element by position from an indexed set must reject a floating point index with TypeError even when equal to the last integer index. Preserve integer positions.',
     ('boltons', '40fffc5', 'IndexedSet', [[[1, 2, 3, 4], 3.0, True], [[1, 2, 3], 2.0, True], [[1, 2, 3, 4], 1, True], [[1, 2, 3, 4], 0, True]])),
]

smoke = [[3], ['x', '\\s*', '!', False, 0, False, False, True], [1, 1], [[1, 2, 3], 2], [1, 1, 1], [2], [1, 0, True, [4, 7, 2, 3], 1], ['<meta charset="ascii">'], [[3], 1], ['false'], ["<div><base href='https://found.example/'>"], [3], [2, 2], [[1, 2, 3, 4], -1, True]]
