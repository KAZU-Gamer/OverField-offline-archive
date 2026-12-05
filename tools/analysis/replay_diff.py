"""Replay a capture's client requests against the offline exe and compare each response with the official one.
usage: python tools/analysis/replay_diff.py <captures_root> <out_json>   (DUMP=Name1Req,Name2Req also writes <out_json>.dump.json)
The out files contain account data; keep them private.
Login messages are compared structurally only (no values written: they carry tokens)."""
import base64, collections, glob, json, os, socket, subprocess, sys, tempfile, time

ROOT = os.path.abspath(os.path.join(os.path.dirname(os.path.abspath(__file__)), "..", ".."))
sys.path.insert(0, ROOT)
from ofserver import protocol as P  # noqa: E402

EXE = os.path.join(ROOT, "dotnet", "dist", "OverFieldOffline.exe")
SKIP = {"PlayerSceneRecordReq", "PlayerPingReq"}
SECRET = {"VerifyLoginTokenReq", "VerifyLoginTokenRsp", "PlayerLoginReq", "PlayerLoginRsp"}

cap_root, out_path = sys.argv[1], sys.argv[2]
dirs = sorted(glob.glob(os.path.join(cap_root, "*")))
recs = []
for d in dirs:
    for f in sorted(glob.glob(os.path.join(d, "packets*.jsonl"))):
        recs += [json.loads(l) for l in open(f, encoding="utf-8")]

# official request -> response pairs (next S2C with the Rsp name on the same conn)
pairs = []
for i, r in enumerate(recs):
    if r["dir"] != "C2S" or r["name"] in SKIP: continue
    rn = P.rsp_name_for(r["name"]); off = None; follow = []
    for r2 in recs[i + 1:i + 400]:
        if r2["dir"] == "S2C" and r2["conn"] == r["conn"]:
            if r2["name"] == rn: off = r2; break
            follow.append(r2["name"])
        if r2["dir"] == "C2S" and r2["conn"] == r["conn"] and r2["name"] not in SKIP and len(follow) > 30: break
    pairs.append((r, off))

home = tempfile.mkdtemp(prefix="ofdiff_")
env = dict(os.environ, OF_HOME=home, OF_CONFIG=os.path.join(home, "config.json"))
json.dump({"GameDir": home}, open(os.path.join(home, "config.json"), "w"))
subprocess.run([EXE, "import", *dirs], env=env, capture_output=True)
proc = subprocess.Popen([EXE, "run"], env=env, stdout=subprocess.DEVNULL, stderr=subprocess.DEVNULL)
end = time.time() + 20
while time.time() < end:
    try: socket.create_connection(("127.0.0.1", 11001), 0.5).close(); break
    except OSError: time.sleep(0.3)

def dec(name, b64):
    try: return P.to_dict(P.cls(name).FromString(base64.b64decode(b64)))
    except Exception as e: return {"_decode_error": str(e)}

def shape(v):
    if isinstance(v, dict): return "obj"
    if isinstance(v, list): return f"list"
    return type(v).__name__

def diff(a, b, path, out, depth=0):
    """a official, b offline"""
    if isinstance(a, dict) and isinstance(b, dict):
        for k in a.keys() | b.keys():
            p = f"{path}.{k}" if path else k
            if k not in b: out.append(("missing", p, shape(a[k])))
            elif k not in a: out.append(("extra", p, shape(b[k])))
            else: diff(a[k], b[k], p, out, depth + 1)
    elif isinstance(a, list) and isinstance(b, list):
        if len(a) != len(b): out.append(("len", path, f"{len(a)} vs {len(b)}"))
        if a and b and isinstance(a[0], dict) and isinstance(b[0], dict):
            ka = set().union(*[x.keys() for x in a]); kb = set().union(*[x.keys() for x in b])
            for k in ka - kb: out.append(("missing", f"{path}[].{k}", ""))
            for k in kb - ka: out.append(("extra", f"{path}[].{k}", ""))
    elif a != b:
        out.append(("value", path, (a, b)))

stats = collections.OrderedDict(); DUMP=set(filter(None,os.environ.get("DUMP","").split(","))); dumps=[]
s = socket.create_connection(("127.0.0.1", 11001), timeout=5); fr = P.FrameReader(); pid = 0
try:
    for req, off in pairs:
        name = req["name"]; rn = P.rsp_name_for(name)
        pid += 1
        s.sendall(P.encode(name, base64.b64decode(req["body"]), packet_id=pid, seq_id=pid))
        got = []; endt = time.time() + 1.5; s.settimeout(0.2)
        while time.time() < endt:
            try: data = s.recv(1 << 20)
            except socket.timeout:
                if any(pk.name == rn for pk, _ in got): break
                continue
            if not data: break
            got += fr.feed(data)
            if any(pk.name == rn for pk, _ in got) and len(got) > 0: endt = min(endt, time.time() + 0.15)
        mine = next((pk for pk, _ in got if pk.name == rn), None)
        st = stats.setdefault(name, {"n": 0, "no_official": 0, "no_offline": 0, "status": collections.Counter(),
                                     "diffs": collections.Counter(), "examples": {}, "notices_off": collections.Counter()})
        st["n"] += 1
        for pk, _ in got:
            if pk.name != rn: st["notices_off"][pk.name] += 1
        if off is None: st["no_official"] += 1
        if mine is None: st["no_offline"] += 1; continue
        if off is None: continue
        a = dec(rn, off["body"]); b = P.to_dict(mine.decode())
        if name in DUMP: dumps.append({"name":name,"req":dec(name,req["body"]),"official":a,"offline":b})
        sa, sb = a.get("status"), b.get("status")
        if sa != sb: st["status"][f"{sa} -> {sb}"] += 1
        out = []; diff(a, b, "", out)
        for kind, path, ex in out:
            key = f"{kind} {path}"; st["diffs"][key] += 1
            if name not in SECRET and key not in st["examples"]:
                st["examples"][key] = str(ex)[:160]
finally:
    s.close(); proc.terminate()

res = {k: {**v, "status": dict(v["status"]), "diffs": dict(v["diffs"].most_common(40)),
           "notices_off": dict(v["notices_off"])} for k, v in stats.items()}
json.dump({"home": home, "pairs": len(pairs), "stats": res}, open(out_path, "w", encoding="utf-8"), ensure_ascii=False, indent=1)
json.dump(dumps, open(out_path+".dump.json","w",encoding="utf-8"), ensure_ascii=False, indent=1)
print("pairs", len(pairs), "home", home)
