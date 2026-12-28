"""Fresh fixes, with the same witnessed training set as studies 19 and 20."""
from cases import train, unary, keon
from cases20 import b, i


def more(rev, api, args):
    return ('more-itertools', rev, api, args)


cases = [
    ('Listing prime numbers with the sieve of Eratosthenes should produce an empty list for upper limits zero and one. Include two when allowed and respect the inclusive upper limit.',
     keon('f6103ff', 'primes', unary(0, 1, 2, 3, 11))),
    ('Limiting a numeric value to a range crashes when one or both bounds are omitted. Missing bounds should be unbounded. Preserve clipping at supplied bounds.',
     b('4bae3f5', 'clamp', [[4], [2, 3], [5, 0, 4], [-1, 0, 3], [2, 1, 5]])),
    ('Generating permutations with no element in its original position fails on unhashable list elements. Support equality-based indexing while preserving duplicate restrictions and integer behavior.',
     more('449dee2', 'derangements', [[[[1], [2]]], [[[1], [2], [1]]], [[1, 2]], [[1]]])),
    ('English ordinal formatting gives incorrect suffixes to numbers ending in eleven, twelve and thirteen. Use th for the teens without changing twenty-first or fifth.',
     b('a656347', 'ordinalize', unary(11, 12, 13, 21, 5))),
    ('Finding the missing integer in a sorted unique sequence from zero through n fails for an empty sequence or when an even-length sequence lacks its final number. Keep interior gaps working.',
     keon('d985aa3', 'find_missing_number', unary([], [1, 2], [0, 2], [0, 1], [0, 1, 3]))),
    ('The ASCII text predicate should accept ASCII strings including empty text, reject accented text as false and raise ValueError on non-text arguments like integers and None.',
     b('fe37738', 'is_ascii', unary('abc', 'é', 12, None, ''))),
    ('Unique permutations of mixed incomparable values miss arrangements when an item repeats after another. Yield each distinct ordering exactly once. Preserve sortable and empty inputs.',
     more('db67158', 'distinct_permutations', [[[1, 'a', 1]], [[1, 2]], [['x', 1, 'x']], [[]]])),
    ('English singular conversion drops too many letters from chances and misidentifies the consonant before the ies ending in Activities. Preserve capitalization, regular words and irregular forms.',
     b('af6ab9f', 'singularize', unary('chances', 'Activities', 'books', 'cats', 'FEET'))),
    ('Splitting a sequence into slices should accept an optional third boolean argument for strict mode. If enabled raise ValueError on incomplete final slices. By default keep partial tails.',
     more('4c69053', 'sliced', [[[1, 2, 3], 2, True], [[1, 2], 2, True], [[1, 2, 3], 2], [[], 2]])),
    ('Capitalizing words for a title fails for words starting with accented characters after a space. Apply Unicode capitalization and keep ordinary English titles.',
     i('e32443b', 'titleize', unary('ana índia', 'a élève', 'x y', 'joe', 'the end'))),
    ('English singular conversion should treat diabetes as uncountable, preserving the final letter and case. Keep regular countable nouns working.',
     i('13cd7ff', 'singularize', unary('diabetes', 'Diabetes', 'cars', 'dogs'))),
    ('English plural formation should use potatoes for potato and preserve initial capitalization, regular nouns and already plural nouns.',
     i('03b137c', 'pluralize', unary('potato', 'Potato', 'dog', 'cats'))),
    ('English plural formation should inflect the first part of passerby to form passersby. Keep initial capitalization and existing ordinary noun behavior.',
     i('1969b3a', 'pluralize', unary('passerby', 'Passerby', 'box', 'cats'))),
    ('English singular conversion should produce sense from senses without dropping the e. Keep title case and ordinary plural conversion.',
     b('d056712', 'singularize', unary('senses', 'Senses', 'cats', 'dogs'))),
]
