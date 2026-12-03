import struct, numpy as np
from pe import load
d,base,secs=load()
def v2o(va):
    for s in secs:
        if s['va']<=va<s['va']+max(s['vs'],s['rs']): return va-s['va']+s['raw']
def rd(va,n): o=v2o(va); return d[o:o+n]
def q(va): return struct.unpack('<Q',rd(va,8))[0]
def find_module(name):
    rdata=[s for s in secs if s['name']=='.rdata'][0]
    b=name.encode()+b'\0'
    o=d.find(b, rdata['raw'], rdata['raw']+rdata['rs'])
    res=[]
    while o!=-1 and o<rdata['raw']+rdata['rs']:
        sva=base+rdata['va']+o-rdata['raw']
        if d[o-1]==0: res.append(sva)
        o=d.find(b,o+1,rdata['raw']+rdata['rs'])
    data=[s for s in secs if s['name'] in('.data','.rdata')]
    out=[]
    for sva in res:
        for s in data:
            arr=np.frombuffer(d[s['raw']:s['raw']+s['rs']-(s['rs']%8)],dtype='<u8')
            for p in np.nonzero(arr==sva)[0]:
                out.append(base+s['va']+int(p)*8)
    return out
if __name__=='__main__':
    for m in find_module('Assembly-CSharp.dll'):
        cnt=struct.unpack('<I',rd(m-base+8,4))[0]; mp=q(m-base+16)
        print(hex(m),cnt,hex(mp))
