"""Export master data used by OverFieldOffline.exe (run after a game update):
   tables/*.bytes (protobuf, package 'protocol') + names_ja.json"""
import json, os, shutil, sys
from tables_load import pool
from google.protobuf import message_factory
DST = os.environ.get("OF_DOTNET_PROJECT", os.path.join(os.path.dirname(os.path.abspath(__file__)), "..", "..", "dotnet", "OverFieldOffline"))
NAMES = ["Character", "Weapon", "Item", "Shop", "Gacha", "Quest", "Achieve", "Reward", "PlayerUnlock", "HomeItem", "Fashion", "GlobalConfig", "Head"]
for n in NAMES:
    shutil.copy(f"tables/{n}.bytes", os.path.join(DST, "Resources", "tables", n + ".bytes"))
    shutil.copy(f"proto/protocol/{n}.proto", os.path.join(DST, "Proto", "master", n + ".proto"))
S = message_factory.GetMessageClass(pool.FindMessageTypeByName('protocol.AllStringDatas'))()
S.ParseFromString(open('tables/String_Japanese.bytes', 'rb').read())
names = {"item": {}, "character": {}}
for f, v in S.ListFields():
    if f.name == "StringItemText":
        for d in v.datas:
            if d.Text and d.Text[0]: names["item"][d.ID] = d.Text[0]
    if f.name == "StringCharacterName":
        for d in v.datas:
            if d.Text and d.Text[0]: names["character"][d.ID] = d.Text[0]
json.dump(names, open(os.path.join(DST, "Resources", "names_ja.json"), "w", encoding="utf-8"), ensure_ascii=False)
print(len(names["item"]), len(names["character"]), list(names["character"].items())[:5])
