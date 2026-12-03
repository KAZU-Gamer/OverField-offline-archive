import json
import os

from .protocol import ROOT

CONFIG_PATH = os.environ.get("OF_CONFIG") or os.path.join(ROOT, "config.json")

DEFAULTS = {
    "game_dir": r"C:\Program Files (x86)\Steam\steamapps\common\OverField",
    "bind_host": "127.0.0.1",
    "dispatch_port": 18881,
    "gate_port": 11001,
    "log_port": 21001,
    "dispatch_domain": "dsp-global-of.inutan.com",
    # Real dispatch IP (resolved at setup time before hosts is changed; fallback = value seen in client log)
    "upstream_dispatch_ip": "150.5.132.155",
    "upstream_dispatch_port": 18881,
    # Offline account (used by fake PCSDKUI and the local server when no capture exists)
    "uid": "10000001",
    "username": "offline@local",
    "player_name": "Traveler",
    "server_id": "31000",
    "default_scene_id": 9999,
    "compress_threshold": 0,  # 0 = never compress server packets
    "log_bodies": True,
}


def load():
    cfg = dict(DEFAULTS)
    if os.path.exists(CONFIG_PATH):
        with open(CONFIG_PATH, encoding="utf-8") as f:
            cfg.update(json.load(f))
    return cfg


def save(cfg):
    with open(CONFIG_PATH, "w", encoding="utf-8") as f:
        json.dump(cfg, f, ensure_ascii=False, indent=2)


def ensure():
    cfg = load()
    if not os.path.exists(CONFIG_PATH):
        save(cfg)
    return cfg
