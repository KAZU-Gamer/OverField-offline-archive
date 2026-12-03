"""OverField offline toolkit CLI.

  python ofctl.py setup offline|capture   (admin)  hosts redirect [+ fake login SDK]
  python ofctl.py run                              offline server
  python ofctl.py capture                          relay to the real servers and record
  python ofctl.py import-capture [dir ...]         build data/replay.json from captures
  python ofctl.py restore                 (admin)  undo hosts + SDK swap
  python ofctl.py status
"""
import argparse
import asyncio
import glob
import logging
import os
import sys

sys.path.insert(0, os.path.dirname(os.path.abspath(__file__)))

from ofserver import config, dispatch, gate, system  # noqa: E402
from ofserver.protocol import ROOT  # noqa: E402
from ofserver.store import Store  # noqa: E402


def setup_logging(logfile=None):
    handlers = [logging.StreamHandler(sys.stdout)]
    if logfile:
        os.makedirs(os.path.dirname(logfile), exist_ok=True)
        handlers.append(logging.FileHandler(logfile, encoding="utf-8"))
    logging.basicConfig(level=logging.INFO, format="%(asctime)s %(name)-8s %(message)s", datefmt="%H:%M:%S", handlers=handlers)


def need_admin(args_list, wait):
    if system.is_admin():
        return False
    print("管理者権限が必要です。UAC ダイアログで許可してください...")
    if not system.relaunch_as_admin(args_list):
        print("昇格に失敗しました。管理者として実行してください。")
    return True


def cmd_setup(a):
    if need_admin(["setup", a.mode], a.wait):
        return
    cfg = config.ensure()
    real = system.resolve_real(cfg["dispatch_domain"])
    if real:
        cfg["upstream_dispatch_ip"] = real
        config.save(cfg)
        print(f"実ディスパッチ IP を記録: {real}")
    system.hosts_add([cfg["dispatch_domain"]])
    print(f"hosts: {cfg['dispatch_domain']} -> 127.0.0.1")
    if a.mode == "offline":
        system.sdk_install_fake(cfg["game_dir"], cfg["uid"], cfg["username"])
        print("PCSDKUI.exe を自動ログイン版に差し替えました（元は PCSDKUI.exe.orig）")
    else:
        if system.sdk_restore(cfg["game_dir"]):
            print("PCSDKUI.exe を元に戻しました（キャプチャは実アカウントでログインします）")
    if a.wait:
        input("Enter で閉じます")


def cmd_restore(a):
    if need_admin(["restore"], a.wait):
        return
    cfg = config.load()
    print("hosts:", "削除しました" if system.hosts_remove() else "変更なし")
    print("PCSDKUI.exe:", "復元しました" if system.sdk_restore(cfg["game_dir"]) else "変更なし")
    if a.wait:
        input("Enter で閉じます")


def cmd_status(a):
    cfg = config.load()
    print("game_dir      :", cfg["game_dir"], "(OK)" if os.path.isdir(cfg["game_dir"]) else "(見つかりません)")
    print("hosts redirect:", "有効" if system.hosts_installed() else "無効")
    print("PCSDKUI       :", system.sdk_state(cfg["game_dir"]))
    print("fake SDK build:", "あり" if os.path.exists(system.FAKE_SDK_BUILD) else "なし (fake_sdk\\build.bat)")
    print("version       :", system.program_version(cfg["game_dir"]), "/", system.patch_version(cfg["game_dir"]))
    st = Store()
    print("capture data  :", f"{len(st.replay['sequences'])} requests" if st.has_capture else "なし")
    print("admin         :", system.is_admin())


async def _serve(servers):
    await asyncio.gather(*(s.serve_forever() for s in servers))


def cmd_run(a):
    cfg = config.ensure()
    setup_logging(os.path.join(ROOT, "logs", "server.log"))
    if not system.hosts_installed():
        logging.warning("hosts リダイレクトが未設定です (python ofctl.py setup offline)")
    store = Store()
    logging.info("capture data: %s", f"{len(store.replay['sequences'])} requests" if store.has_capture else "none (generic responses)")
    st = dispatch.DispatchState(cfg)
    dispatch.start(st, capture=False)
    plog = gate.PacketLog(os.path.join(ROOT, "logs", "packets_offline.jsonl")) if a.log_packets else None

    async def main():
        s1 = await gate.GateServer(cfg, store, cfg["gate_port"], plog).start()
        s2 = await gate.GateServer(cfg, store, cfg["log_port"], plog).start()
        logging.info("オフラインサーバー起動完了。ゲームを起動してください (Ctrl+C で停止)")
        await _serve([s1, s2])
    try:
        asyncio.run(main())
    except KeyboardInterrupt:
        pass


def cmd_capture(a):
    cfg = config.ensure()
    capdir = gate.new_capture_dir()
    setup_logging(os.path.join(capdir, "capture.log"))
    if not system.hosts_installed():
        logging.warning("hosts リダイレクトが未設定です (python ofctl.py setup capture)")
    logging.info("capture dir: %s", capdir)
    logging.warning("キャプチャにはログイントークン等が含まれます。外部に共有しないでください。")
    st = dispatch.DispatchState(cfg, capture_dir=capdir)
    dispatch.start(st, capture=True)
    plog = gate.PacketLog(os.path.join(capdir, "packets.jsonl"))

    async def main():
        s1 = await gate.CaptureRelay(cfg, cfg["gate_port"], lambda: st.upstream.get(cfg["gate_port"]), plog).start()
        s2 = await gate.CaptureRelay(cfg, cfg["log_port"], lambda: st.upstream.get(cfg["log_port"]), plog).start()
        logging.info("キャプチャ中継を開始。ゲームを起動し、各メニューを一通り開いてください (Ctrl+C で終了)")
        await _serve([s1, s2])
    try:
        asyncio.run(main())
    except KeyboardInterrupt:
        pass
    print(f"\nキャプチャ保存先: {capdir}\n次に: python ofctl.py import-capture")


def cmd_import(a):
    from ofserver import importer
    cfg = config.load()
    dirs = a.dirs or sorted(glob.glob(os.path.join(ROOT, "captures", "*")))
    if not dirs:
        print("captures/ にデータがありません")
        return
    r = importer.import_capture(dirs, cfg["gate_port"])
    print(f"取り込み完了: packets={r['packets']} requests={r['requests']} responses={r['responses']}")
    print("meta:", {k: v for k, v in r["meta"].items() if k != "sources"})


def main():
    ap = argparse.ArgumentParser(description="OverField offline toolkit")
    ap.add_argument("--wait", action="store_true", help=argparse.SUPPRESS)
    sub = ap.add_subparsers(dest="cmd", required=True)
    p = sub.add_parser("setup")
    p.add_argument("mode", choices=["offline", "capture"])
    p.add_argument("--wait", action="store_true", help=argparse.SUPPRESS)
    p = sub.add_parser("restore")
    p.add_argument("--wait", action="store_true", help=argparse.SUPPRESS)
    sub.add_parser("status")
    p = sub.add_parser("run")
    p.add_argument("--log-packets", action="store_true", help="全パケットを logs/packets_offline.jsonl に記録")
    sub.add_parser("capture")
    p = sub.add_parser("import-capture")
    p.add_argument("dirs", nargs="*")
    a = ap.parse_args()
    {"setup": cmd_setup, "restore": cmd_restore, "status": cmd_status, "run": cmd_run,
     "capture": cmd_capture, "import-capture": cmd_import}[a.cmd](a)


if __name__ == "__main__":
    main()
