from cases7 import train,py,unary,ram,cases as previous
train=train+[
 ('Avoid reusing consumed matches in string comparisons.',py('ef2ecc4d','jaro_winkler',[['aa ','aa'],['aabb','bab'],['Hello','Hello']])),
 ('Check integer type before numeric constraints.',py('a25c53e8','get_1s_count',unary(1.2,'3',-1,0,11)))]
cases=[
 ('JS equals reports false positives for Sets and Maps of reference-distinct but structurally equal objects. Respect multiplicity in both directions for unordered matching, retain recursive equality.',ram('e31ee01d','equals',[[kind,x,y] for kind in ('set','map') for x,y in [([1,1],[1,2]),([1,2],[1,1]),([1,1,2],[1,2,2]),([1,2,1],[2,1,1]),([1],[2]),([],[])]])),
 ('Python factorial should raise ValueError for noninteger type including integral floats. JS empty should support Map and Set instances and constructors, returning an empty instance, while preserving existing array and object behavior.',py('9059f70e','factorial',unary(2.0,1.5,None,-1,0,4)),ram('6e8b68ff','empty',unary('map','set','Map','Set','array','object'))),
 ('Python flash_sort crashes in the permutation phase with repeated values. Correct cycle placement and class boundaries without replacing flash sort. Keep input unchanged.',py('b1cf5051','flash_sort',unary([6,6,4,4,6],[8,3,8,6,8],[3,2,1],[2,2,2],[],[9,8,7,1,1,8,3]))),
 *previous[3:]]
