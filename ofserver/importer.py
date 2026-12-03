"""Convert capture packet logs into replay templates (data/replay.json)."""
import glob
import json
import logging
import os

from . import protocol as P
from .store import REPLAY_PATH, SAVE_PATH, DATA_DIR

log = logging.getLogger("import")
SKIP = {"PlayerPingReq", "PlayerPingRsp"}


def import_capture(cap_dirs, gate_port):
    files = []
    for d in cap_dirs:
        files += sorted(glob.glob(os.path.join(d, "packets*.jsonl")))
    if not files:
        raise FileNotFoundError("no packets*.jsonl in " + ", ".join(cap_dirs))
    replay = {"sequences": {}, "rsp": {}, "meta": {"sources": cap_dirs}}
    if os.path.exists(REPLAY_PATH):  # merge: newer captures override older entries
        with open(REPLAY_PATH, encoding="utf-8") as f:
            old = json.load(f)
        replay["sequences"].update(old.get("sequences", {}))
        replay["rsp"].update(old.get("rsp", {}))
        replay["meta"]["sources"] = old.get("meta", {}).get("sources", []) + cap_dirs
    n = 0
    meta = {}
    for fp in files:
        conns = {}
        with open(fp, encoding="utf-8") as f:
            for line in f:
                try:
                    r = json.loads(line)
                except ValueError:
                    continue
                if r.get("port") != gate_port or not r.get("name"):
                    continue
                conns.setdefault(r["conn"], []).append(r)
        for recs in conns.values():
            current = None          # name of the latest client request
            open_seqs = {}          # req name -> list being built
            for r in recs:
                name = r["name"]
                if name in SKIP:
                    continue
                n += 1
                if r["dir"] == "C2S":
                    current = name
                    open_seqs[name] = []
                    replay["sequences"][name] = open_seqs[name]
                    continue
                entry = {"name": name, "body": r["body"]}
                if name == "PlayerMainDataRsp" and "json" in r:
                    meta["player_name"] = r["json"].get("player_name")
                    meta["player_id"] = r["json"].get("player_id")
                if name == "VerifyLoginTokenRsp" and "json" in r:
                    meta["user_id"] = r["json"].get("user_id")
                if name.endswith("Rsp"):
                    replay["rsp"][name] = r["body"]
                    req = name[:-3] + "Req"
                    target = open_seqs.get(req)
                    if target is not None:
                        if not any(e["name"] == name for e in target):
                            target.insert(0, entry)
                        continue
                if current is not None:
                    open_seqs[current].append(entry)
    replay["meta"].update({k: v for k, v in meta.items() if v})
    os.makedirs(DATA_DIR, exist_ok=True)
    with open(REPLAY_PATH, "w", encoding="utf-8") as f:
        json.dump(replay, f, ensure_ascii=False)
    save = {}
    if os.path.exists(SAVE_PATH):
        with open(SAVE_PATH, encoding="utf-8") as f:
            save = json.load(f)
    if meta.get("user_id") and "user_id" not in save:
        save["user_id"] = meta["user_id"]
        with open(SAVE_PATH, "w", encoding="utf-8") as f:
            json.dump(save, f, ensure_ascii=False, indent=1)
    return {"packets": n, "requests": len(replay["sequences"]), "responses": len(replay["rsp"]), "meta": replay["meta"]}
