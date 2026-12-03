import sys, json, numpy as np
import codereg as cr, syms
a2n,n2a=syms.get()
L=json.load(open('literals.json',encoding='utf-8'))
slots={int(k):v for k,v in json.load(open('slots.json')).items()}
inv={}
for va,i in slots.items(): inv.setdefault(i,[]).append(va)
keys=sorted(a2n)
import bisect
def owner(a):
    k=keys[bisect.bisect_right(keys,a)-1]; return a2n[k]
def xrefs(lit_idx):
    tg=np.array(inv.get(lit_idx,[]),dtype=np.int64); res=[]
    for s in cr.secs:
        if s['name'] not in('il2cpp','.text'): continue
        buf=np.frombuffer(cr.d[s['raw']:s['raw']+s['rs']],dtype=np.uint8); n=len(buf)-7
        cand=np.nonzero(((buf[:n]==0x48)|(buf[:n]==0x4C))&((buf[1:n+1]==0x8B)|(buf[1:n+1]==0x8D))&((buf[2:n+2]&0xC7)==5))[0]
        disp=(buf[cand+3].astype(np.int64)|(buf[cand+4].astype(np.int64)<<8)|(buf[cand+5].astype(np.int64)<<16)|(buf[cand+6].astype(np.int64)<<24))
        disp=np.where(disp>=1<<31,disp-(1<<32),disp)
        t=s['va']+cand+7+disp
        for c in cand[np.isin(t,tg)]: res.append(cr.base+s['va']+int(c))
    return res
if __name__=='__main__':
    sys.stdout.reconfigure(encoding='utf-8')
    for q in sys.argv[1:]:
        idx=[i for i,s in enumerate(L) if s==q]
        for i in idx:
            print(repr(q), sorted(set(owner(a) for a in xrefs(i))))
