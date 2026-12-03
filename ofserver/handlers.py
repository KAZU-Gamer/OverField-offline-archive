"""Dedicated request handlers for the offline gate server.

A handler receives (session, packet, request_message) and returns a list of messages
(protobuf instances) or (name, body_bytes) tuples to send back, or None to fall back
to replay / generic handling.
"""
import time

from . import protocol as P

HANDLERS = {}


def handler(name):
    def deco(fn):
        HANDLERS[name] = fn
        return fn
    return deco


def now_ms():
    return int(time.time() * 1000)


def _from_replay(session, rsp_name):
    body = session.store.rsp_body(rsp_name)
    m = P.cls(rsp_name)()
    if body:
        m.ParseFromString(body)
    if "status" in m.DESCRIPTOR.fields_by_name:
        m.status = P.STATUS_OK
    return m


def _replay_followups(session, req_name, rsp_name):
    """Messages the real server sent after the response (notices), from capture."""
    seq = session.store.sequence_for(req_name) or []
    return [(n, b) for (n, b) in seq if n != rsp_name]


@handler("VerifyLoginTokenReq")
def verify_login(session, pkt, req):
    rsp = _from_replay(session, "VerifyLoginTokenRsp")
    cfg = session.cfg
    rsp.user_id = rsp.user_id or int(session.store.get("user_id", 1000001))
    rsp.account_type = req.account_type
    rsp.sdkUid = req.sdkUid or cfg["uid"]
    rsp.is_server_open = True
    rsp.os = req.os
    rsp.device_uuid = req.device_uuid
    rsp.time_left = 0
    rsp.ban_end_time = 0
    rsp.ban_reason = ""
    session.user_id = rsp.user_id
    return [rsp]


@handler("PlayerLoginReq")
def player_login(session, pkt, req):
    rsp = _from_replay(session, "PlayerLoginRsp")
    cfg = session.cfg
    rsp.server_time_ms = now_ms()
    rsp.is_reconnect = req.is_reconnect
    rsp.reconnect_success = req.is_reconnect
    rsp.client_seq_id = req.client_seq_id
    rsp.server_seq_id = session.sc_seq
    if not rsp.player_name:
        rsp.player_name = session.store.get("player_name", cfg["player_name"])
    else:
        rsp.player_name = session.store.get("player_name", rsp.player_name)
    if not rsp.scene_id:
        rsp.scene_id = int(cfg["default_scene_id"])
    if not rsp.register_time:
        rsp.register_time = int(time.time()) - 86400
    if not rsp.region_name:
        rsp.region_name = "local"
    if not rsp.server_time_zone:
        rsp.server_time_zone = 9
    return [rsp] + _replay_followups(session, "PlayerLoginReq", "PlayerLoginRsp")


@handler("PlayerPingReq")
def ping(session, pkt, req):
    return [P.new("PlayerPingRsp", status=P.STATUS_OK, client_time_ms=req.client_time_ms, server_time_ms=now_ms())]


@handler("PlayerMainDataReq")
def main_data(session, pkt, req):
    rsp = _from_replay(session, "PlayerMainDataRsp")
    st = session.store
    if not rsp.player_id:
        rsp.player_id = int(st.get("user_id", 1000001))
        # official accounts show a UID (player_label) that differs from the internal player_id
        rsp.player_label = rsp.player_label or rsp.player_id + 476000
        rsp.level = rsp.level or 1
        rsp.world_level = rsp.world_level or 1
        rsp.create_time = rsp.create_time or int(time.time()) - 86400
        rsp.scene_id = rsp.scene_id or int(session.cfg["default_scene_id"])
    rsp.player_name = st.get("player_name", rsp.player_name or session.cfg["player_name"])
    if st.get("sign") is not None:
        rsp.sign = st.get("sign")
    if st.get("head") is not None:
        rsp.head = int(st.get("head"))
    if st.get("birthday") is not None:
        rsp.birthday = st.get("birthday")
    rsp.is_today_first_login = False
    return [rsp] + _replay_followups(session, "PlayerMainDataReq", "PlayerMainDataRsp")


@handler("PlayerOfflineReq")
def offline(session, pkt, req):
    return [P.new("PlayerOfflineRsp", status=P.STATUS_OK)]


@handler("ChangeNickNameReq")
def change_name(session, pkt, req):
    session.store.set("player_name", req.nickName)
    if req.birthday:
        session.store.set("birthday", req.birthday)
    return [P.new("ChangeNickNameRsp", status=P.STATUS_OK, nickName=req.nickName)]


@handler("ChangeSignReq")
def change_sign(session, pkt, req):
    session.store.set("sign", req.sign)
    return [P.new("ChangeSignRsp", status=P.STATUS_OK, sign=req.sign)]


@handler("ChangeHeadReq")
def change_head(session, pkt, req):
    session.store.set("head", req.head)
    return [P.new("ChangeHeadRsp", status=P.STATUS_OK, head=req.head)]


@handler("ChangeSceneChannelReq")
def change_scene(session, pkt, req):
    rsp = _from_replay(session, "ChangeSceneChannelRsp")
    rsp.scene_id = req.scene_id or rsp.scene_id
    rsp.channel_id = rsp.channel_id or 1
    rsp.channel_label = req.channel_label or rsp.channel_label
    session.store.set("last_scene", {"scene_id": rsp.scene_id,
                                     "pos": P.to_dict(req.pos), "rot": P.to_dict(req.rot)})
    out = [rsp]
    follow = _replay_followups(session, "ChangeSceneChannelReq", "ChangeSceneChannelRsp")
    if follow:
        out += follow
    else:
        # Minimal scene data so the client can finish loading.
        out.append(P.new("SceneDataNotice", status=P.STATUS_OK,
                         data=P.new("SceneData", sceneId=rsp.scene_id, channelId=rsp.channel_id,
                                    channel_label=rsp.channel_label)))
    return out
