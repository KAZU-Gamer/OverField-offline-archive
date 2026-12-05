"""Export master data used by OverFieldOffline.exe (run after a game update):
   tables/*.bytes (protobuf, package 'protocol') + names_ja.json"""
import json, os, shutil, sys
from tables_load import pool
from google.protobuf import message_factory
DST = os.environ.get("OF_DOTNET_PROJECT", os.path.join(os.path.dirname(os.path.abspath(__file__)), "..", "..", "dotnet", "OverFieldOffline"))
NAMES = ["Character", "Weapon", "Item", "Shop", "Gacha", "Quest", "Achieve", "Reward", "PlayerUnlock", "HomeItem", "Fashion", "GlobalConfig", "Head", "Scene", "Activity", "BattlePass",
         "Area", "CollectionItem", "TreasureBox", "Gather", "Manual", "Flag", "Level", "Monster", "Riddle", "Challenge", "Scenic", "Dungeon", "Cooking", "Story", "Spell", "Poster", "Fishing", "Make", "Handicraft", "LifeGather", "Spin", "AchieveQuest", "Armor", "Inscription", "Pet", "Abyss", "BossRush"]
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
# static treasure boxes per scene (ScenesConfigAsset: Index defaults to the list position 0)
sc = json.load(open("tables/ScenesConfigAsset.json", encoding="utf-8"))
boxes = {str(x["ID"]): [[b.get("Index", 0), b["ID"]] for b in (x.get("CollectionTreasureInfos") or [])] for x in sc["Scenes"]}
json.dump(boxes, open(os.path.join(DST, "Resources", "scene_boxes.json"), "w"), separators=(",", ":"))
# chests inside dungeons (異変フィールド etc.): dungeon -> [index, box id]
dboxes = {str(x["ID"]): [[b.get("Index", 0), b["ID"]] for b in (x.get("CollectionTreasureInfos") or [])] for x in sc["Dungeons"] if x.get("CollectionTreasureInfos")}
json.dump(dboxes, open(os.path.join(DST, "Resources", "dungeon_boxes.json"), "w"), separators=(",", ":"))
# dungeon spawn points (ScenesConfigAsset Dungeons[].Born, x100 fixed point): DungeonEnterRsp.team slot i = Born[i]
dborn = {str(x["ID"]): [[int(round(b.get("Position", {}).get(k, 0) * 100)) for k in "xyz"] + [int(round(b.get("Rotation", {}).get(k, 0) * 100)) for k in "xyz"] for b in x["Born"]] for x in sc["Dungeons"] if x.get("Born")}
json.dump(dborn, open(os.path.join(DST, "Resources", "dungeon_born.json"), "w"), separators=(",", ":"))
json.dump(names, open(os.path.join(DST, "Resources", "names_ja.json"), "w", encoding="utf-8"), ensure_ascii=False)
print(len(names["item"]), len(names["character"]), list(names["character"].items())[:5])
