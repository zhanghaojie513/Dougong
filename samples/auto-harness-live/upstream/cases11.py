from cases10 import train,py,unary,ram,cases as prior
train=train+[
 ('Nondecreasing subsequence recursion should consider every suffix item, including later elements below the first candidate.',prior[0][2]),
 ('In-place sort for comparable items must use the strict less-than relation even when shifting values across a gap.',py('92fa11bd','shell_sort',unary([2,1],[3,1,2],[],[1])))]
cases=[
 ('Python comp_and_swap should accept items with only strict less-than defined in both sorting directions. Do not swap equal values.',py('18c82c9d','comp_and_swap',[[[2,1],1],[[1,2],0],[[2,2],1],[[1,2],1]])),
 ('Python insert_next should stop on equal keys and support values with only strict less-than available during recursive insertion sort. Keep equal elements stable.',py('ae429ad1','insert_next',unary([3,1,2],[1,1],[1,2],[1]))),
 ('Python smoothsort must order items that expose only strict less-than. Preserve the existing heap algorithm.',py('f59bddb0','smoothsort',unary([2,1],[3,2,1],[2,1,2,4],[1],[]))),
 *prior[3:]]
