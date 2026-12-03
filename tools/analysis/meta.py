import struct
M=r"C:\Program Files (x86)\Steam\steamapps\common\OverField\launcher_Data\il2cpp_data\Metadata\global-metadata.dat"
d=open(M,'rb').read()
def sec(i): return struct.unpack_from('<ii',d,8+i*8)
SO,_=sec(2)
def s(i):
    e=d.index(b'\0',SO+i); return d[SO+i:e].decode('utf-8','replace')
TO,TS=sec(19); FO,FS=sec(11); DO,DS=sec(7); DDO,_=sec(8); MO,MS=sec(5); NO,NS=sec(15); IMO,IMS=sec(20)
types=[]
for k in range(TS//88):
    v=struct.unpack_from('<16i8HII',d,TO+k*88)
    types.append(dict(idx=k,name=s(v[0]),ns=s(v[1]),byval=v[2],decl=v[3],parent=v[4],elem=v[5],flags=v[7],fieldStart=v[8],methodStart=v[9],nestedStart=v[12],mcount=v[16],fcount=v[18],ncount=v[20]))
fields=[struct.unpack_from('<iiI',d,FO+k*12) for k in range(FS//12)]
fdefault={}
for k in range(DS//12):
    fi,ti,di=struct.unpack_from('<iii',d,DO+k*12); fdefault[fi]=(ti,di)
def rcu(p):
    b=d[p]
    if b<0x80: return b,1
    if b<0xC0: return ((b&0x3F)<<8)|d[p+1],2
    if b<0xE0: return ((b&0x1F)<<24)|(d[p+1]<<16)|(d[p+2]<<8)|d[p+3],4
    if b==0xF0: return struct.unpack_from('<I',d,p+1)[0],5
    if b==0xFE: return 0xFFFFFFFE,1
    if b==0xFF: return 0xFFFFFFFF,1
    raise ValueError
def rci(p):
    u,n=rcu(p)
    if u==0xFFFFFFFF: return -2**31,n
    return (-(u>>1)-1 if u&1 else u>>1),n
def fname(fi): return s(fields[fi][0])
def full(t):
    n=t['name']
    if t['decl']>=0: return full(types_by_byval.get(t['decl'],{'name':'?','ns':'','decl':-1}))+'/'+n if False else n
    return (t['ns']+'.' if t['ns'] else '')+n
types_by_byval={}
methods=[struct.unpack_from('<7i4H',d,MO+k*36) for k in range(MS//36)]
def mname(mi): return s(methods[mi][0])
images=[]
for k in range(IMS//40):
    v=struct.unpack_from('<10i',d,IMO+k*40); images.append(dict(name=s(v[0]),typeStart=v[2],typeCount=v[3]))
