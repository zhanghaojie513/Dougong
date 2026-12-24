from cases12 import train,py,js,keon,ram,unary
from cases10 import cases as previous
train=train+[('Deep copy: preserve prototype and enumerable properties.',previous[3][1])]
cases=[
 ('Coordinate compression should raise KeyError for an unknown original and IndexError for a negative or out of range compressed index, instead of returning a sentinel. Preserve valid lookups.',py('5928012f','CoordinateCompressor',[[0,20],[0,99],[1,-1],[1,3],[1,0]])),
 ('Interpolation search over an increasing sorted array should find negative search keys. Return -1 for absent values.',keon('ab5de86b','interpolation_search',[[[-6,-4,-2,0],-4],[[-9,-3,2],-9],[[1,3,5],3],[[1,2],5]])),
 ('Missing number detection for a consecutive range should handle a nonzero or negative starting point with one interior gap.',py('3ecad36f','find_missing_number',unary([4,6,7],[-4,-2,-1],[0,2,3],[7,8,10]))),
 ('Decimal to hexadecimal conversion reverses the lower place digits of large integers. Keep upper case output and single digits.',js('129ec518','decimalToHex',unary(999098,291,123,15,0))),
 ('Hex string to RGB conversion should accept six digits without a leading hash. Read each colour channel as a full byte from the start.',js('e833b3fd','hexStringToRGB',unary('ff0000','09afbc','000000','123456'))),
 ('Wiggle sort should compare each adjacent pair from left to right starting with the first two elements. Do not compare the first element with the last. Alternate ascending then descending.',py('b0e607a1','wiggle_sort',unary([-5,-45,-2],[1,2,3],[3,2,1],[],[1]))),
 ('Radix sort of integer arrays must distribute actual values by the current digit rounded down, then write the values back in bucket order instead of bucket positions.',js('a7a192ad','radixSort',unary([12,3,2],[99,1],[0],[],[3,2,1]))),
 ('Applying a spec containing arrays of functions should retain arrays at any nesting depth, with ordinary record properties unchanged.',ram('f3023ea9','applySpec',unary('nested','arraySpec','x'))),
 ('Deep copying an Error should create a new instance retaining the same prototype, message and stack, and recursively copy enumerable properties. Ordinary objects should still work.',ram('bcb320e6','_clone',unary('error','subtype','base','list'))),
 ('Circular reference detection during string representation must use identity, not user-defined equality. Preserve real cycles and array formatting.',ram('c6443a99','_toString',unary('custom','cycle','array'))),
 ('Number of digits counting must reject a non-integer argument with TypeError even when it can be rounded, preserving zero and negative integers.',py('4f8fa3c4','num_digits',unary(3.4,'x',0,-34))),
 ('Deep copying an error with circular cause must link to the new copy, not recurse forever. Preserve messages and ordinary cause values.',ram('90b1fd22','_clone',unary('cycleCause','cause','base'))),
 ('Identity comparison should treat placeholder objects as ordinary arguments. Preserve unary partial application and equality of NaN.',ram('56072b23','identical',unary('same','other','nan','ordinary'))),
 ('Knuth Morris Pratt pattern matching should return the first matching index or -1 rather than a boolean. Keep existing parameter order.',py('35dd529c','kmp',[['aba','zzaba'],['xy','ab'],['a','a'],['b','ab'],['','x']]))]
