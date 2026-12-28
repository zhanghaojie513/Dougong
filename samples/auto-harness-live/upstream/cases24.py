"""Fresh revisions for study 24, with the original training set."""
from cases import train


def h(rev, api, args):
    return ('humanize', rev, api, args)


cases = [
    ('Joining a natural language list with commas and a final conjunction crashes on empty input. Return an empty string for an empty list. Preserve one, two and three item rendering.',
     h('0a06a3d', 'natural_list', [[[]], [['a']], [['a','b']], [['a','b','c']]])),
    ('Formatting a number with thousands separators ignores an explicit zero decimal places argument. Round with no decimal point when zero is given. Keep omitted and positive precision behavior.',
     h('03863fe', 'intcomma', [[1234.545,0], [1.3,0], [3.2,1], [1200]])),
    ('Building an item selector from an empty list of indices raises TypeError. The returned callable should produce an empty tuple. Keep scalar and nonempty index lists working.',
     ('toolz','e36b5ea','getter', [[[],'cat'], [[0],'cat'], [0,'cat'], [[1,2],'cat']])),
    ('Formatting a negative mixed number as a fraction prints the minus sign twice. Show a single leading minus, preserving positive mixed numbers and proper fractions.',
     h('c2c410c','fractional', [[-1.5], [-2.75], [1.5], [0.25]])),
    ('Formatting file sizes sometimes displays a rounded mantissa at the base, such as 1000.0 kB. Promote to the next suffix after rounding for decimal and binary units, preserving ordinary sizes.',
     h('823ad60','naturalsize', [[999999], [1024**2-1,True], [1000], [2]])),
    ('Formatting numbers with SI prefixes crashes on zero. For the default three significant digits show 0.00 without a prefix. Preserve ordinary decimal and kilo values.',
     h('b1ee687','metric', [[0], [1.25], [1000]])),
    ('Expressing large integers in words misses the carry to the next magnitude near powers of ten above 10**22. When the rounded mantissa reaches a thousand, promote the word unit. Preserve millions and small integers.',
     h('ca892b3','intword', [[10**24-1], [10**27-1], [1300000], [12]])),
    ('Human readable time deltas truncate multi-year durations. Round to the nearest year when expressing durations in years, preserving exact single and multiple years.',
     h('392aef7','naturaldelta', [[365*86400*x] for x in (2.6,2.9,2,1)])),
    ('Rendering exponential notation with superscript exponents fails for very small or large floating point values. Keep negative exponents, signs and ordinary integers correct.',
     h('43ebe21','scientific', [[2e-20], [-4e-20], [1000], [1e20]])),
    ('Precise time deltas expressed in months and days should round the remainder consistently to whole days. For example 31 days should render as one month. Preserve single days and multi-month output.',
     h('0f5d294','precisedelta', [[x*86400] for x in (31,32,62,92,1)])),
    ('Formatting a natural language list must accept a single-use iterator including an empty iterator, preserving ordinary lists and the final conjunction.',
     h('ffdf407','natural_list', [[['a','b'],True], [[],True], [['a','b','c'],False], [['x'],False]])),
    ('Formatting integers with comma grouping raises OverflowError on hundreds of digits. Preserve all digits and the sign without changing ordinary integers.',
     h('984526c','intcomma', [[10**400+123], [-10**400], [1234], [0]])),
    ('Displaying numbers as fractions should show just the integer when rounding yields an exact whole number, including zero. Preserve proper and mixed fractions.',
     h('08cf2c3','fractional', [[0.0], [2.9999999], [0.9999999], [1.25], [0.5]])),
    ('Formatting numbers with SI prefixes should carry to the next prefix when rounding reaches 1000. Preserve the unit string and small positive measurements.',
     h('7574e0c','metric', [[999.9,'V'], [0.0009999,'V'], [123,'V'], [0.5,'V']])),
]
