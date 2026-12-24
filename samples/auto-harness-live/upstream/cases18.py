from cases17 import train,py
from cases4 import js,unary

def keon(rev,name,args):
    return ('keon',rev,name,args)

cases=[
 ('Joining strings with a separator drops leading and trailing empty strings and strips delimiter characters from the actual words. Preserve all input characters and support an empty separator.',py('972a5c','join',[[',',['','','']],['-', ['-a','b-']],['',['a','b']],[',',['a','b']]])),
 ('Filtering an array by lower and upper bounds should accept either or both bounds omitted. Preserve the order and keep both endpoints inclusive.',keon('a31094','limit',[[[4,1,2],None,2],[[4,1,2],2,None],[[3,2]],[[1,2,3],1,2],[[],None,None]])),
 ('Allocating bytes among partitions rejects one partition per byte. Start all ranges at byte 1, accept this boundary and keep validation for zero partitions and more partitions than bytes.',py('437c72','allocation_num',[[4,4],[1,1],[7,2],[3,4],[5,0]])),
 ('Incrementing an array of decimal digits in the version using reversed enumeration raises TypeError. Carry across trailing nines and preserve the empty input behavior.',keon('8694de54','plus_one_v3',unary([1,2,3],[1,9,9],[9,9],[]))),
 ('Assigning ranks for Spearman correlation gives unequal or incorrect ranks to ties. Give each tied element the average of its one-based positions, preserving input order.',py('b7f4f0','assign_ranks',unary([4,4,2],[1,2,2,2],[3,1,2]))),
 ('Radix sort stops early if all digits at an intermediate decimal position are zero. Keep processing higher digits and preserve duplicate values.',keon('f5fec12','radix_sort',unary([101,2],[200,100,100],[11,3,3],[0,0]))),
 ('Rotating a string left by a positive offset larger than twice its length truncates the result. Keep offsets smaller than the length and exact multiples working.',keon('339a0d','rotate',[['hello',102],['abc',9],['hello',2],['hello',5]])),
 ('Maximum product of three numbers fails when minus one occurs among the largest or smallest values. Preserve all-positive results and the error on too few items.',js('6aa331','maxProductOfThree',unary([-1,-2,-3,-4],[-1,0,-2,3],[-2,-1,1,-3],[1,2,3],[1,2]))),
 ('Calendar weekday from a date in day/month/year form is incorrect around January and February. Return a TypeError object for day zero and month thirteen. Preserve ordinary dates.',js('d94929','DateToDay',unary('1/1/2020','2/3/2014','28/2/2017','0/1/2020','1/13/2014','15/6/2020'))),
 ('Counting decimal digits via the fast logarithm implementation fails on zero. Return one for zero and keep negative and positive inputs working.',py('d68703','num_digits_fast',unary(0,1,-123,42))),
 ('Swapping case of a string duplicates accented characters. Emit exactly one transformed character per input letter and retain punctuation.',py('c0d88d','swap_case',unary('éÀ!','Привет','abc123',''))),
 ('Bucket sort should allow a configurable bucket count to bound memory on sparse data. Return an empty list for nonpositive counts and keep ordinary calls working.',py('72c7b0','bucket_sort',[[[10,-20,3],3],[[1],0],[[3,1,2]],[[]]])),
 ('Recursive binary search crashes on an empty range or a missing target. Return None when absent and preserve valid indices.',py('53681f','binary_search_by_recursion',[[[],1,0,-1],[[1,3],2,0,1],[[1,3],3,0,1],[[4],4,0,0]])),
 ('Memoized product of integers from one through n returns a message for negative input. Raise ValueError instead, keeping the zero and positive cases.',py('f0d787','factorial',unary(-1,0,1,5))),
]
