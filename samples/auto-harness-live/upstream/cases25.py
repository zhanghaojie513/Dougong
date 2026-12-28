"""Study 25. Smoke inputs are disjoint from the scored examples."""
from cases import train

cases = [
    ('Checking whether a string is a URL slug should accept multiple consecutive separators between words. Keep ordinary hyphenated words valid and reject spaces.',
     ('string-utils', 'ebae878', 'is_slug', [['a--b'], ['ab---c'], ['a-b'], ['a b']])),
    ('In Associated Press style, spelling out small numbers should write zero as a word for numeric and string inputs. Preserve other small words and larger numerals.',
     ('humanize', '2f179b6', 'apnumber', [[0], ['0'], [2], [14]])),
    ('Rendering NACE activity codes should remove existing separators before inserting the standard dot. Already dotted and plain codes must have consistent output.',
     ('stdnum', 'a110676', 'format', [['12.34'], ['01.1'], ['1234'], ['12']])),
    ('Roman numeral sequences should allow descending generation with a negative step. Include the stop endpoint when reached and keep ascending generation intact.',
     ('string-utils', 'e860da8', 'roman_range', [[1, 5, -1], [2, 8, -2], [3], [5, 1, 2]])),
    ('Grouping thousands with commas should support numeric string inputs with a requested decimal precision. Preserve numbers and the requested trailing zeros.',
     ('humanize', '33005e5', 'intcomma', [['1234567.123', 1], ['8901.34', 2], [1234], [5678, 1]])),
    ('Swiss UID normalization should accept nine digits with or without separators even when the CHE prefix is omitted. Return the uppercase prefix exactly once.',
     ('stdnum', '1da003f', 'compact', [['100.155.212'], ['123456789'], ['CHE-100.155.212'], ['CHE123456789']])),
    ('Short human-readable time differences should round to the nearest minute, with half a minute rounded up. Keep exact minutes and values below the midpoint correct.',
     ('humanize', '6d89dfa', 'naturaldelta', [[89], [90], [119], [60], [120]])),
    ('Bank identifier codes should lose embedded spaces before uppercase normalization. Keep continuous BIC strings and lowercase handling intact.',
     ('stdnum', 'c611b27', 'compact', [['ABNA BE 2A'], ['ABCD EF GH'], ['ABCDEFGH'], ['abcdefff']])),
    ('Abbreviating integers in words should handle large negative values, including strings. Keep the sign and preserve small values and positive magnitudes.',
     ('humanize', '520aac1', 'intword', [['-1000000'], [-2000000], ['123'], [1000000]])),
    ('The shared number cleaning utility should trim surrounding whitespace even without explicit removal characters. Preserve internal spaces and user-specified separator removal.',
     ('stdnum', '52f8b9a', 'clean', [[' abc '], [' 12 34 '], ['foo'], ['13-4', '-']])),
    ('Normalizing European AT-02 creditor identifiers must retain lowercase m as uppercase M and remove commas. Keep spaces removable and ordinary alphanumerics intact.',
     ('stdnum', '30aaa38', 'compact', [['ma,b'], ['m123'], ['A12'], ['AB CD']])),
    ('File size rendering for floating point inputs should show whole bytes below the first prefix, including abbreviated output. Preserve scaled sizes and integer inputs.',
     ('humanize', '11e62ee', 'naturalsize', [[1.123456789], [1.123456789, False, True], [12], [1123]])),
    ('Normalizing ISAN audiovisual identifiers should retain both check characters when removal is disabled. Keep the default stripping behavior and support inputs without check characters.',
     ('stdnum', '111b4fd', 'compact', [['0000-0000-D07A-0090-Q-0000-0000-X', False], ['0000-0000-D07A-0090-Q-0000-0000-X'], ['000000018947000000000000']])),
    ('SI prefix formatting should recalculate decimal places when rounding increases the number of integer digits. Preserve three significant digits and ordinary values.',
     ('humanize', 'e46732e', 'metric', [[9999], [99999], [9.99999], [1.25], [321]])),
]

smoke = [['green-apple'], [4], ['2345'], [4], [6789], ['CHE-987.654.321'], [180], ['AAAABBCC'], [17], ['abc-123', '-'], ['Xyz1'], [2000], ['00000000D07A009000000000'], [123]]
