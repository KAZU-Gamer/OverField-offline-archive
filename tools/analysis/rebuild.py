import json, base64, re
from google.protobuf import descriptor_pb2
L=json.load(open('literals.json',encoding='utf-8'))
refs=json.load(open('b64refs.json'))
def is_start(s):
    try: raw=base64.b64decode(s[:64]+'='*(-len(s[:64])%4))
    except Exception: return False
    if len(raw)<3 or raw[0]!=0x0a: return False
    n=raw[1]; return raw[2:2+n].endswith(b'.proto') or (n>len(raw)-2 and b'.proto' in raw)
fset=descriptor_pb2.FileDescriptorSet(); seen=set(); fails=[]
for k,(addr,i) in enumerate(refs):
    if not is_start(L[i]) or i in seen: continue
    # collect following refs within window, stop at gap > 0x400 or another start
    chunks=[L[i]]; last=addr; used=[i]
    for addr2,j in refs[k+1:]:
        if addr2-last>0x200 or is_start(L[j]): break
        if j==used[-1]: last=addr2; continue
        chunks.append(L[j]); used.append(j); last=addr2
    # try progressively: strings may be referenced twice (init block). try dedupe by taking first occurrence order
    s=''.join(chunks)
    best=None
    for cut in range(len(chunks),0,-1):
        try:
            fd=descriptor_pb2.FileDescriptorProto(); fd.ParseFromString(base64.b64decode(''.join(chunks[:cut])))
            if fd.name.endswith('.proto') and (fd.message_type or fd.enum_type): best=fd;break
        except Exception: pass
    if best is None: fails.append(L[i][:40]); continue
    if best.name in [f.name for f in fset.file]: seen.add(i); continue
    fset.file.append(best); seen.add(i)
print('ok',len(fset.file),'fail',len(fails)); print(fails[:20])
open('all.fds','wb').write(fset.SerializeToString())
for f in fset.file: print(f.package, f.name, len(f.message_type), len(f.enum_type)) if f.package=='pb' else None
