from cases8 import train,py,unary,ram,cases as previous
train=train+[('Respect all RegExp flags during equality comparisons.',ram('8f58cb76','equals',[['s',''],['d',''],['v',''],['g','g'],['i','']]))]
cases=[
 ('JS clone omits enumerable own symbol-keyed properties. Preserve deep copy semantics, shared references and cycles on objects and arrays. Skip non-enumerable and inherited symbols.',ram('f6fd6051','_clone',unary('object','array','cycle','shared','inherited','hidden','plain'))),
 ('Python points_to_polynomial fails with a zero pivot even if a unique solution exists. Preserve equation alignment and nonzero pivot behavior. JS _cloneRegExp loses dotAll and modern flags when cloning a pattern.',py('4419a027','points_to_polynomial',unary([[0,1],[1,2],[2,5]],[[0,2],[3,5]],[[1,2],[2,3]],[[1,3],[2,4],[3,9]])),ram('1bd60c53','_cloneRegExp',unary('s','dg','i','gu',''))),
 *previous[2:]]
