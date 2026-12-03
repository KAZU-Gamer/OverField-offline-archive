import numpy as np, json, re, base64
from pe import load
d,base,secs=load()
L=json.load(open('literals.json',encoding='utf-8'))
slots={int(k):v for k,v in json.load(open('slots.json')).items()}
b64=re.compile(r'^[A-Za-z0-9+/=]{8,}$')
want={va:i for va,i in slots.items() if b64.match(L[i])}
code=[s for s in secs if s['name'] in('il2cpp','.text')]
refs=[]
wset=np.array(sorted(want),dtype=np.int64)
for s in code:
    buf=np.frombuffer(d[s['raw']:s['raw']+s['rs']],dtype=np.uint8)
    n=len(buf)-7
    # REX.W (48/4C) 8B modrm(rip) disp32
    rex=(buf[:n]==0x48)|(buf[:n]==0x4C)
    op=buf[1:n+1]==0x8B
    mr=(buf[2:n+2]&0xC7)==0x05
    cand=np.nonzero(rex&op&mr)[0]
    disp=(buf[cand+3].astype(np.int64)|(buf[cand+4].astype(np.int64)<<8)|(buf[cand+5].astype(np.int64)<<16)|(buf[cand+6].astype(np.int64)<<24))
    disp=np.where(disp>=1<<31,disp-(1<<32),disp)
    tgt=s['va']+cand+7+disp
    hit=np.isin(tgt,wset)
    for c,t in zip(cand[hit],tgt[hit]):
        refs.append((int(s['va']+c),want[int(t)]))
refs.sort()
print(len(refs),'refs to',len(want),'b64 literals')
json.dump(refs,open('b64refs.json','w'))
