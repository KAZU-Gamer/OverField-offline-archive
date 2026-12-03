import struct, json, pickle, os
from meta import *
import codereg as cr
def build():
    addr2name={}; name2addr={}
    for img in images:
        mods=cr.find_module(img['name'])
        if not mods: continue
        m=None
        for mm in mods:
            c=struct.unpack('<I',cr.rd(mm-cr.base+8,4))[0]; pp=cr.q(mm-cr.base+16)
            if 0<c<10**6 and cr.v2o(pp-cr.base) is not None: m=mm;break
        if m is None: continue
        cnt=struct.unpack('<I',cr.rd(m-cr.base+8,4))[0]; mp=cr.q(m-cr.base+16)
        ptrs=np.frombuffer(cr.rd(mp-cr.base,cnt*8),dtype='<u8')
        for ti in range(img['typeStart'],img['typeStart']+img['typeCount']):
            t=types[ti]; cls=(t['ns']+'.' if t['ns'] else '')+t['name']
            for k in range(t['mcount']):
                mi=t['methodStart']+k; tok=methods[mi][6]; r=(tok&0xFFFFFF)-1
                if 0<=r<cnt and ptrs[r]:
                    nm=f"{cls}::{s(methods[mi][0])}"; a=int(ptrs[r])
                    addr2name.setdefault(a,nm); name2addr.setdefault(nm,[]).append(a)
    pickle.dump((addr2name,name2addr),open('syms.pkl','wb'))
    return addr2name,name2addr
import numpy as np
def get():
    if os.path.exists('syms.pkl'): return pickle.load(open('syms.pkl','rb'))
    return build()
if __name__=='__main__':
    a,n=build(); print(len(a),len(n))
    for k in n:
        if k.startswith('Inutan.NetworkTCP::'): print(k,[hex(x) for x in n[k]])
