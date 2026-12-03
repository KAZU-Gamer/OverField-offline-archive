import sys, json, struct
from capstone import Cs, CS_ARCH_X86, CS_MODE_64
import codereg as cr, syms
a2n,n2a=syms.get()
L=json.load(open('literals.json',encoding='utf-8'))
slots={int(k):v for k,v in json.load(open('slots.json')).items()}
md=Cs(CS_ARCH_X86,CS_MODE_64)
def dis(va,maxn=600):
    code=cr.rd(va-cr.base,0x4000)
    out=[]
    for i in md.disasm(code,va):
        c=''
        if i.mnemonic in('call','jmp') and i.op_str.startswith('0x'):
            t=int(i.op_str,16); c=a2n.get(t,'')
        if 'rip +' in i.op_str or 'rip -' in i.op_str:
            import re
            m=re.search(r'rip ([+-]) (0x[0-9a-f]+)',i.op_str)
            t=i.address+i.size+(int(m.group(2),16)*(1 if m.group(1)=='+' else -1))
            r=t-cr.base
            if r in slots: c='"'+L[slots[r]][:80]+'"'
            else: c=hex(t)
        out.append(f"{i.address:x}: {i.mnemonic} {i.op_str} {(' ; '+c) if c else ''}")
        if i.mnemonic=='int3' and len(out)>3: break
        if len(out)>maxn: break
    return '\n'.join(out)
if __name__=='__main__':
    for nm in sys.argv[1:]:
        for a in n2a.get(nm,[]):
            print('=====',nm,hex(a)); print(dis(a))
