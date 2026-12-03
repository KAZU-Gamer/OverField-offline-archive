"""Persistent data: replay templates (from captures) and local save."""
import base64
import json
import os
import threading

from .protocol import ROOT

DATA_DIR = os.path.join(ROOT, "data")
REPLAY_PATH = os.path.join(DATA_DIR, "replay.json")
SAVE_PATH = os.path.join(DATA_DIR, "save.json")


class Store:
    def __init__(self):
        os.makedirs(DATA_DIR, exist_ok=True)
        self.lock = threading.Lock()
        self.replay = self._load(REPLAY_PATH, {"sequences": {}, "rsp": {}, "meta": {}})
        self.save_data = self._load(SAVE_PATH, {"overrides": {}})

    @staticmethod
    def _load(p, default):
        if os.path.exists(p):
            with open(p, encoding="utf-8") as f:
                return json.load(f)
        return default

    def save(self):
        with self.lock:
            tmp = SAVE_PATH + ".tmp"
            with open(tmp, "w", encoding="utf-8") as f:
                json.dump(self.save_data, f, ensure_ascii=False, indent=1)
            os.replace(tmp, SAVE_PATH)

    # replay -------------------------------------------------------------
    def sequence_for(self, req_name):
        """List of (msg_name, body_bytes) the real server sent in reply to req_name."""
        seq = self.replay["sequences"].get(req_name)
        if not seq:
            return None
        return [(e["name"], base64.b64decode(e["body"])) for e in seq]

    def rsp_body(self, rsp_name):
        b = self.replay["rsp"].get(rsp_name)
        return base64.b64decode(b) if b is not None else None

    @property
    def has_capture(self):
        return bool(self.replay.get("sequences"))

    # save overrides ------------------------------------------------------
    def get(self, key, default=None):
        return self.save_data.get(key, default)

    def set(self, key, value):
        self.save_data[key] = value
        self.save()
