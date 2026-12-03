import struct,json
M=r"C:\Program Files (x86)\Steam\steamapps\common\OverField\launcher_Data\il2cpp_data\Metadata\global-metadata.dat"
d=open(M,'rb').read()
def sec(i): return struct.unpack_from('<ii',d,8+i*8)
lo,ls=sec(0); do,ds=sec(1)
out=[]
for i in range(ls//8):
    n,idx=struct.unpack_from('<Ii',d,lo+i*8)
    out.append(d[do+idx:do+idx+n].decode('utf-8','replace'))
json.dump(out,open('literals.json','w',encoding='utf-8'),ensure_ascii=False)
print(len(out))
