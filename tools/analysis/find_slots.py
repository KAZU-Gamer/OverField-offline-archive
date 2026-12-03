import numpy as np, json, re
from pe import load
d,base,secs=load()
print(hex(base)); [print(s) for s in secs]
L=json.load(open('literals.json',encoding='utf-8'))
data=[s for s in secs if s['name']=='.data'][0]
arr=np.frombuffer(d[data['raw']:data['raw']+data['rs']],dtype='<u8')
hi=(arr>>29)
mask=((arr&1)==1)&(arr<(1<<32))&((arr>>29)==5)
idxs=((arr[mask]&0x1FFFFFFE)>>1)
pos=np.nonzero(mask)[0]
print('stringliteral slots',len(pos), 'max idx',idxs.max(), 'literals',len(L))
slots={int(data['va']+p*8):int(i) for p,i in zip(pos,idxs)}
json.dump(slots,open('slots.json','w'))
