"""Gate TCP server (offline emulation) and capture relay."""
import asyncio
import base64
import datetime
import json
import logging
import os
import time

from . import protocol as P
from .handlers import HANDLERS
from .protocol import ROOT

log = logging.getLogger("gate")
LOG_DIR = os.path.join(ROOT, "logs")


class PacketLog:
    def __init__(self, path):
        os.makedirs(os.path.dirname(path), exist_ok=True)
        self.f = open(path, "a", encoding="utf-8")

    def write(self, direction, pkt, raw_body, conn_id, port, decode=True):
        rec = {"t": round(time.time(), 3), "conn": conn_id, "port": port, "dir": direction,
               "name": pkt.name, "head": P.to_dict(pkt.head),
               "body": base64.b64encode(pkt.body).decode()}
        if decode and pkt.name:
            try:
                m = pkt.decode()
                if m is not None:
                    rec["json"] = P.to_dict(m)
            except Exception as e:  # keep raw
                rec["decode_error"] = str(e)
        self.f.write(json.dumps(rec, ensure_ascii=False) + "\n")
        self.f.flush()


class Session:
    _next = 1

    def __init__(self, server, reader, writer):
        self.server = server
        self.cfg = server.cfg
        self.store = server.store
        self.reader = reader
        self.writer = writer
        self.sc_seq = 0
        self.user_id = 0
        self.id = Session._next
        Session._next += 1

    def send(self, msg, packet_id=0):
        self.sc_seq += 1
        if isinstance(msg, tuple):
            name, body = msg
            frame = P.encode(name, body, packet_id=packet_id, seq_id=self.sc_seq)
        else:
            name = msg.DESCRIPTOR.name
            body = msg.SerializeToString()
            frame = P.encode(msg, packet_id=packet_id, seq_id=self.sc_seq)
        self.writer.write(frame)
        if self.server.plog:
            head = P.cls("PacketHead")(packet_id=packet_id, msg_id=P.ID_BY_NAME[name], body_len=len(body), seq_id=self.sc_seq)
            self.server.plog.write("S2C", P.Packet(head, body, name), body, self.id, self.server.port, decode=self.cfg.get("log_bodies", True))

    async def run(self):
        peer = self.writer.get_extra_info("peername")
        log.info("[%d] connect %s (port %d)", self.id, peer, self.server.port)
        fr = P.FrameReader()
        try:
            while True:
                data = await self.reader.read(65536)
                if not data:
                    break
                for pkt, raw in fr.feed(data):
                    if self.server.plog:
                        self.server.plog.write("C2S", pkt, raw, self.id, self.server.port, decode=self.cfg.get("log_bodies", True))
                    self.dispatch(pkt)
                await self.writer.drain()
        except (ConnectionResetError, asyncio.IncompleteReadError, BrokenPipeError):
            pass
        finally:
            log.info("[%d] disconnect", self.id)
            self.writer.close()

    def dispatch(self, pkt):
        name = pkt.name
        if name is None:
            log.warning("[%d] unknown msg_id %d (%d bytes)", self.id, pkt.head.msg_id, len(pkt.body))
            return
        try:
            req = pkt.decode()
        except Exception as e:
            log.warning("[%d] decode %s failed: %s", self.id, name, e)
            return
        if name != "PlayerPingReq":
            log.info("[%d] <- %s", self.id, name)
        out = None
        h = HANDLERS.get(name)
        if h:
            try:
                out = h(self, pkt, req)
            except Exception:
                log.exception("[%d] handler %s failed", self.id, name)
        if out is None:
            out = self.replay_or_generic(name)
        for i, m in enumerate(out or []):
            # first message is the direct response (echo packet_id); following ones are pushes
            self.send(m, packet_id=pkt.head.packet_id if i == 0 else 0)

    def replay_or_generic(self, name):
        seq = self.store.sequence_for(name)
        if seq:
            return seq
        rsp = P.rsp_name_for(name)
        if rsp is None:
            return []
        self.server.note_unhandled(name)
        return [P.ok_response(rsp)]


class GateServer:
    def __init__(self, cfg, store, port, packet_log=None):
        self.cfg = cfg
        self.store = store
        self.port = port
        self.plog = packet_log
        self.unhandled = {}
        self.unhandled_path = os.path.join(LOG_DIR, "unhandled.txt")

    def note_unhandled(self, name):
        n = self.unhandled.get(name, 0) + 1
        self.unhandled[name] = n
        if n == 1:
            log.info("generic OK response for %s", name)
            os.makedirs(LOG_DIR, exist_ok=True)
            with open(self.unhandled_path, "a", encoding="utf-8") as f:
                f.write(name + "\n")

    async def start(self):
        async def on_conn(r, w):
            await Session(self, r, w).run()
        srv = await asyncio.start_server(on_conn, self.cfg["bind_host"], self.port)
        log.info("gate listening on %s:%d", self.cfg["bind_host"], self.port)
        return srv


# ------------------------------------------------------------------ capture relay
class CaptureRelay:
    """Accepts the client locally and relays to the real gate, logging every frame."""

    def __init__(self, cfg, port, upstream_getter, plog):
        self.cfg = cfg
        self.port = port
        self.upstream_getter = upstream_getter  # () -> (ip, port) or None
        self.plog = plog
        self.conn = 0

    async def start(self):
        srv = await asyncio.start_server(self.on_conn, self.cfg["bind_host"], self.port)
        log.info("capture relay listening on %s:%d", self.cfg["bind_host"], self.port)
        return srv

    async def on_conn(self, cr, cw):
        self.conn += 1
        cid = self.conn
        up = self.upstream_getter()
        if not up:
            log.error("[cap %d] upstream for port %d unknown (region_info not seen yet)", cid, self.port)
            cw.close()
            return
        log.info("[cap %d] relay port %d -> %s:%d", cid, self.port, *up)
        try:
            ur, uw = await asyncio.wait_for(asyncio.open_connection(*up), 15)
        except Exception as e:
            log.error("[cap %d] upstream connect failed: %s", cid, e)
            cw.close()
            return

        async def pump(src, dst, direction):
            fr = P.FrameReader()
            try:
                while True:
                    data = await src.read(65536)
                    if not data:
                        break
                    dst.write(data)
                    await dst.drain()
                    try:
                        for pkt, raw in fr.feed(data):
                            self.plog.write(direction, pkt, raw, cid, self.port)
                            if pkt.name and pkt.name != "PlayerPingReq" and pkt.name != "PlayerPingRsp":
                                log.info("[cap %d] %s %s (%d bytes)", cid, "->" if direction == "C2S" else "<-", pkt.name, len(pkt.body))
                    except Exception as e:
                        log.warning("[cap %d] parse error %s: %s", cid, direction, e)
                        fr = P.FrameReader()
            except Exception:
                pass
            finally:
                try:
                    dst.close()
                except Exception:
                    pass

        await asyncio.gather(pump(cr, uw, "C2S"), pump(ur, cw, "S2C"))
        log.info("[cap %d] closed", cid)


def new_capture_dir():
    d = os.path.join(ROOT, "captures", datetime.datetime.now().strftime("%Y%m%d_%H%M%S"))
    os.makedirs(d, exist_ok=True)
    return d
