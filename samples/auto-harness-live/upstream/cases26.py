"""Independent upstream revisions and unscored compatibility inputs."""
from cases import train

cases = [
    ('Removing keys from a copy of a dictionary should accept any number of key arguments, including none. Preserve unselected entries and existing single-key calls.',
     ('toolz', '680b418', 'dissoc', [[{'a': 1, 'b': 2}, 'a', 'b'], [{'a': 1}], [{'a': 1}, 'a'], [{'a': 1, 'b': 2}, 'a']])),
    ('ISO 9362 bank identifier normalization should uppercase alphabetic characters as well as remove surrounding whitespace. Keep uppercase codes unchanged.',
     ('stdnum', '7714db7', 'compact', [['abcdefff'], ['abcdexyz123'], ['ABCDEFFF'], [' ABCDEFFF ']])),
    ('SI unit formatting should round to an integer at precision zero and never request negative decimal places when the integer already has enough digits. Keep normal precision behavior.',
     ('humanize', 'e5a3976', 'metric', [[1.5123, '', 0], [10.5123, '', 1], [10.5123, '', 3], [123]])),
    ('Merging mappings with a combining function should accept a single non-dict Mapping instance without iterating its keys as separate dictionaries. Preserve variadic dictionaries.',
     ('toolz', 'c696ac6', 'merge_with', [[{'a': 1}, True], [[{'a': 2}, {'a': 3}], False], [[{'a': 3}], False]])),
    ('When large integer names round to 1000.0 million or 1000.0 billion, carry to the next scale. Preserve exact millions and small integer output.',
     ('humanize', '818c9b3', 'intword', [[999999999], [999999999999], [1000000], [42]])),
    ('Italian IVA number normalization should remove hyphens and colons before handling the optional country prefix. Preserve already normalized numbers.',
     ('stdnum', '0922f3c', 'compact', [['it:123'], ['12-34'], ['IT123'], ['123']])),
    ('Human readable file sizes should support ronna and quetta magnitudes, including binary size prefixes. Preserve bytes and kilobytes.',
     ('humanize', '77112a4', 'naturalsize', [[3000000000000000000000000000], [3000000000000000000000000000, True], [1000], [0]])),
    ('VATIN normalization must preserve the EU prefix exactly once and uppercase the country code. Handle modules requiring the full number and preserve other country rules.',
     ('stdnum', '1e412ee', 'compact', [['eu123456789'], ['EU123456789'], ['NL123'], ['DE123']])),
    ('Precise rendering of very large negative time deltas must not overflow when the magnitude cannot be represented as a past calendar date. Preserve ordinary seconds and minute output.',
     ('humanize', '318888d', 'precisedelta', [[-69120000000], [0], [65]])),
    ('Very large integer abbreviations must stay at the largest named magnitude when rounding reaches a thousand decillion. Preserve larger coefficients and ordinary millions.',
     ('humanize', '8705e29', 'intword', [[1000000000000000000000000000000000000], [1100000000000000000000000000000000000], [1000000], [0]])),
    ('Greek VAT normalization should strip embedded colons along with other separators and handle the optional country code. Preserve plain digits.',
     ('stdnum', '60533cd', 'compact', [['EL:123'], ['12:34'], ['123'], ['1 23']])),
    ('Decimal file sizes at the yotta boundary should render as one yottabyte rather than a thousand zettabytes. Keep larger sizes and ordinary units working.',
     ('humanize', '33119c0', 'naturalsize', [[1000000000000000000000000], [10000000000000000000000000], [1000], [1]])),
    ('International VAT number validation should also handle national validators that require their country prefix. Preserve existing European identifiers and invalid length errors.',
     ('stdnum', 'c74e322', 'validate', [['CHE-109.298.651 TVA'], ['DE123'], ['BE123'], ['FR 40 303 265 045']])),
    ('SI unit rendering should cover ronna and quecto prefixes outside the previous range. Preserve the suffix and existing magnitudes.',
     ('humanize', 'b239865', 'metric', [[1e+27, 'A'], [1.234e-28, 'A'], [123, 'A'], [1]])),
]

smoke = [[{'x': 4}, 'x'], ['FOOOBARR'], [150], [[{'x': 1}, {'x': 4}], False], [18], ['IT234'], [2300], ['DE321'], [125], [35], ['456'], [2500], ['DE136,695 976'], [140]]
