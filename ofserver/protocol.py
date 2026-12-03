"""OverField gate protocol: descriptor loading, message ids and packet framing.

Frame (both directions):  u16 BE headLen | pb.PacketHead | body (head.body_len bytes)
PacketHead.flag bit0 => body is raw-Snappy compressed.
"""
import json
import os
import struct

from google.protobuf import descriptor_pb2, descriptor_pool, json_format, message_factory

from . import snappy

ROOT = os.path.dirname(os.path.dirname(os.path.abspath(__file__)))
PROTO_DIR = os.path.join(ROOT, "proto")

_pool = descriptor_pool.DescriptorPool()
_classes = {}
ID_BY_NAME = {}
NAME_BY_ID = {}


def _load():
    # google/protobuf/descriptor.proto is a dependency of common.proto
    _pool.Add(descriptor_pb2.DESCRIPTOR.file_proto if hasattr(descriptor_pb2.DESCRIPTOR, "file_proto") else _fdp(descriptor_pb2.DESCRIPTOR))
    fset = descriptor_pb2.FileDescriptorSet()
    with open(os.path.join(PROTO_DIR, "all_pb.fds"), "rb") as f:
        fset.ParseFromString(f.read())
    files = {f.name: f for f in fset.file}
    done = set()

    def add(f):
        if f.name in done:
            return
        for dep in f.dependency:
            if dep in files:
                add(files[dep])
        _pool.Add(f)
        done.add(f.name)

    for f in fset.file:
        add(f)
    with open(os.path.join(PROTO_DIR, "msgids.json"), encoding="utf-8") as f:
        ids = json.load(f)
    for name, mid in ids.items():
        ID_BY_NAME[name] = int(mid)
        NAME_BY_ID[int(mid)] = name


def _fdp(desc):
    p = descriptor_pb2.FileDescriptorProto()
    desc.CopyToProto(p)
    return p


_load()


def cls(name):
    """Return generated message class for 'pb.<name>' (name without package)."""
    c = _classes.get(name)
    if c is None:
        c = message_factory.GetMessageClass(_pool.FindMessageTypeByName("pb." + name))
        _classes[name] = c
    return c


def new(name, **kw):
    return cls(name)(**kw)


def has_message(name):
    try:
        _pool.FindMessageTypeByName("pb." + name)
        return True
    except KeyError:
        return False


def to_dict(msg):
    return json_format.MessageToDict(msg, preserving_proto_field_name=True)


def from_dict(name, d):
    return json_format.ParseDict(d, cls(name)(), ignore_unknown_fields=True)


STATUS_OK = 1  # pb.StatusCode.StatusCode_OK


class Packet:
    __slots__ = ("head", "body", "name")

    def __init__(self, head, body, name):
        self.head = head
        self.body = body  # decompressed body bytes
        self.name = name

    def decode(self):
        if not self.name or not has_message(self.name):
            return None
        m = cls(self.name)()
        m.ParseFromString(self.body)
        return m


class FrameReader:
    """Incremental parser for the gate byte stream."""

    def __init__(self):
        self.buf = bytearray()

    def feed(self, data):
        self.buf += data
        out = []
        while True:
            if len(self.buf) < 2:
                break
            hlen = struct.unpack_from(">H", self.buf, 0)[0]
            if hlen == 0:
                del self.buf[:2]
                continue
            if len(self.buf) < 2 + hlen:
                break
            head = cls("PacketHead")()
            head.ParseFromString(bytes(self.buf[2:2 + hlen]))
            total = 2 + hlen + head.body_len
            if len(self.buf) < total:
                break
            raw = bytes(self.buf[2 + hlen:total])
            del self.buf[:total]
            body = raw
            if head.flag & 1 and raw:
                try:
                    body = snappy.decompress(raw)
                except Exception:
                    body = raw
            out.append((Packet(head, body, NAME_BY_ID.get(head.msg_id)), raw))
        return out


def encode(msg_or_name, body=None, packet_id=0, seq_id=0, compress=False):
    """Build a frame. msg_or_name: protobuf message instance or message name with raw body bytes."""
    if isinstance(msg_or_name, str):
        name = msg_or_name
        payload = body or b""
    else:
        name = msg_or_name.DESCRIPTOR.name
        payload = msg_or_name.SerializeToString()
    flag = 0
    if compress and payload:
        payload = snappy.compress(payload)
        flag = 1
    head = cls("PacketHead")(packet_id=packet_id, msg_id=ID_BY_NAME[name], flag=flag,
                             body_len=len(payload), seq_id=seq_id)
    hb = head.SerializeToString()
    return struct.pack(">H", len(hb)) + hb + payload


def rsp_name_for(req_name):
    if req_name.endswith("Req"):
        cand = req_name[:-3] + "Rsp"
        if cand in ID_BY_NAME:
            return cand
    return None


def ok_response(rsp_name):
    m = cls(rsp_name)()
    if "status" in m.DESCRIPTOR.fields_by_name:
        m.status = STATUS_OK
    return m
