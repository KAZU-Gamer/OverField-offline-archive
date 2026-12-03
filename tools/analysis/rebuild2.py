"""Rebuild descriptors from string[] element stores: (mov r8,[slot]; mov edx,idx; call stelem)."""
import sys, json, base64, bisect, re
from capstone import Cs, CS_ARCH_X86, CS_MODE_64
import syms, codereg as cr
from google.protobuf import descriptor_pb2
a2n,n2a=syms.get(); keys=sorted(a2n)
L=json.load(open('literals.json',encoding='utf-8'))
slots={int(k):v for k,v in json.load(open('slots.json')).items()}
md=Cs(CS_ARCH_X86,CS_MODE_64)
import numpy as np
_p=[s for s in cr.secs if s['name']=='.pdata'][0]
_pd=np.frombuffer(cr.d[_p['raw']:_p['raw']+_p['rs']-(_p['rs']%12)],dtype='<u4').reshape(-1,3)
def func_end(a):
    r=a-cr.base
    k=np.searchsorted(_pd[:,0],r,side='right')-1
    end=int(_pd[k,1])
    # merge following chained fragments that are contiguous
    while k+1<len(_pd) and int(_pd[k+1,0])<=end+16 and (cr.base+int(_pd[k+1,0])) not in a2n:
        k+=1; end=int(_pd[k,1])
    return cr.base+end
def chunks_of(fn):
    a=n2a[fn][0]; end=func_end(a)
    code=cr.rd(a-cr.base,end-a)
    lit=None; idx=None; out={}
    for i in md.disasm(code,a):
        m=re.match(r'mov r8, qword ptr \[rip ([+-]) (0x[0-9a-f]+)\]',i.mnemonic+' '+i.op_str)
        if m:
            t=i.address+i.size+int(m.group(2),16)*(1 if m.group(1)=='+' else -1)-cr.base
            if t in slots: lit=slots[t]
        if i.mnemonic=='xor' and i.op_str=='edx, edx': idx=0
        m2=re.match(r'edx, (0x[0-9a-f]+|\d+)$',i.op_str) if i.mnemonic=='mov' else None
        if m2: idx=int(m2.group(1),0)
        if i.mnemonic=='call' and i.op_str=='0x180002b40' and lit is not None and idx is not None:
            if idx==0 and out: break          # next string[] (CLR property names) starts
            out[idx]=L[lit]; lit=None; idx=None
    return [out[k] for k in sorted(out)]
fset=descriptor_pb2.FileDescriptorSet(); fset.ParseFromString(open('all.fds','rb').read())
have={f.name:k for k,f in enumerate(fset.file)}
names=[k.split('::')[0].split('.')[-1][:-len('Reflection')] for k in n2a if k.startswith('Protocol.') and k.endswith('Reflection::.cctor')]
ok=0
for name in names:
    fn=f'Protocol.{name}Reflection::.cctor'
    ch=chunks_of(fn)
    if not ch: continue
    try:
        fd=descriptor_pb2.FileDescriptorProto(); fd.ParseFromString(base64.b64decode(''.join(ch)))
    except Exception as e:
        print('fail',name,len(ch),e); continue
    if fd.name in have: fset.file[have[fd.name]].CopyFrom(fd)
    else: fset.file.append(fd); have[fd.name]=len(fset.file)-1
    ok+=1
print('ok',ok,'of',len(names))
open('all.fds','wb').write(fset.SerializeToString())
