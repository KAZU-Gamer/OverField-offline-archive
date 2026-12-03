import struct
GA=r"C:\Program Files (x86)\Steam\steamapps\common\OverField\GameAssembly.dll"
def load():
    d=open(GA,'rb').read()
    pe=struct.unpack_from('<I',d,0x3c)[0]
    n=struct.unpack_from('<H',d,pe+6)[0]; opt=struct.unpack_from('<H',d,pe+20)[0]
    base=struct.unpack_from('<Q',d,pe+24+24)[0]
    secs=[]
    off=pe+24+opt
    for i in range(n):
        s=d[off+i*40:off+i*40+40]
        name=s[:8].rstrip(b'\0').decode(); vs,va,rs,ro=struct.unpack_from('<IIII',s,8)
        secs.append(dict(name=name,va=va,vs=vs,raw=ro,rs=rs))
    return d,base,secs
