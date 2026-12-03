import os
from google.protobuf import descriptor_pb2 as dp
fset=dp.FileDescriptorSet(); fset.ParseFromString(open('all.fds','rb').read())
T={1:'double',2:'float',3:'int64',4:'uint64',5:'int32',6:'fixed64',7:'fixed32',8:'bool',9:'string',12:'bytes',13:'uint32',15:'sfixed32',16:'sfixed64',17:'sint32',18:'sint64'}
def tname(f): return T.get(f.type) or f.type_name.lstrip('.')
def emit_enum(e,ind):
    o=[f"{ind}enum {e.name} {{"]+[f"{ind}  {v.name} = {v.number};" for v in e.value]+[f"{ind}}}"]; return o
def emit_msg(m,ind):
    o=[f"{ind}message {m.name} {{"]
    maps={n.name:n for n in m.nested_type if n.options.map_entry}
    for e in m.enum_type: o+=emit_enum(e,ind+'  ')
    for n in m.nested_type:
        if not n.options.map_entry: o+=emit_msg(n,ind+'  ')
    oneofs={}
    for f in m.field:
        if f.HasField('oneof_index') and not f.proto3_optional: oneofs.setdefault(f.oneof_index,[]).append(f)
    done=set()
    for f in m.field:
        if f.HasField('oneof_index') and not f.proto3_optional:
            if f.oneof_index in done: continue
            done.add(f.oneof_index)
            o.append(f"{ind}  oneof {m.oneof_decl[f.oneof_index].name} {{")
            for g in oneofs[f.oneof_index]: o.append(f"{ind}    {tname(g)} {g.name} = {g.number};")
            o.append(f"{ind}  }}"); continue
        tn=f.type_name.split('.')[-1]
        if f.label==3 and tn in maps:
            me=maps[tn]; o.append(f"{ind}  map<{tname(me.field[0])}, {tname(me.field[1])}> {f.name} = {f.number};"); continue
        lab='repeated ' if f.label==3 else ('optional ' if f.proto3_optional else '')
        o.append(f"{ind}  {lab}{tname(f)} {f.name} = {f.number};")
    o.append(f"{ind}}}"); return o
os.makedirs('proto',exist_ok=True)
for fd in fset.file:
    o=[f'syntax = "{fd.syntax or "proto2"}";',f'package {fd.package};']
    o+=[f'import "{d}";' for d in fd.dependency]
    for k,v in [('csharp_namespace',fd.options.csharp_namespace)]:
        if v: o.append(f'option {k} = "{v}";')
    o.append('')
    for e in fd.enum_type: o+=emit_enum(e,'')+['']
    for m in fd.message_type: o+=emit_msg(m,'')+['']
    p=os.path.join('proto',fd.package or '_',fd.name); os.makedirs(os.path.dirname(p),exist_ok=True)
    open(p,'w',encoding='utf-8').write('\n'.join(o))
print('done')
