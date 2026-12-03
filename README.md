# OverField Offline Toolkit v0.3

サービス終了後も OverField（Steam 版）を起動して遊ぶための**代替ローカルサーバー**です。
ゲーム本体は改変せず、通信先をローカルに向けてサーバーの応答を再現します。

> ⚠ **現在開発中です。すべての機能が完全には動作しません。**
> 公式サーバーの処理を記録や推測から作り直しているため、未実装の操作（「成功」だけを返し、結果が反映されないもの）や、実機で未確認の画面があります。
> セーブデータの形式は今後変わる可能性があります。不具合があれば Issues で報告してください。

> **通常は exe 版を使ってください：`dotnet/dist/OverFieldOffline.exe`**（使い方は [README_exe.md](README_exe.md)）。
> 以下の Python 版は参照実装・テスト用です（ゲームの接続には使えません）。exe の再ビルドは `dotnet/build.bat`（.NET SDK 8+）。
>
> 参考にした公開プロジェクト（コードは流用せず、仕様確認のみ）：
> [BanterSR/Lolo](https://github.com/BanterSR/Lolo)（Go, Apache-2.0：新規プレイヤー初期化・シーン入場の通知順）、
> [byzp/of-ps](https://github.com/byzp/of-ps)（Python, AGPL-3.0：対応メッセージ一覧）。
> メッセージ ID 733 件は Lolo（CN 版）と完全一致することを確認済み。

- 要件定義書: [docs/01_要件定義書.md](docs/01_要件定義書.md)
- 仕様書: [docs/02_仕様書.md](docs/02_仕様書.md)
- 解析メモ: [docs/03_解析メモ.md](docs/03_解析メモ.md)

## 接続方式
ゲームの接続は exe 版の**プロキシ方式**だけです（ゲームを環境変数付きで起動し、通信をツール経由にします）。
hosts ファイルを書き換える方式は v0.3 で削除しました。以前の版で hosts 方式を使ったことがある場合は、
exe の「元に戻す」（または `restore.bat`）で hosts の設定と `PCSDKUI.exe` を元に戻してください。

## Python 版（参照実装・テスト用）
- Windows 10/11, Python 3.10+（`pip install -r requirements.txt`）
- `python ofctl.py run` … オフラインサーバー（テストでは「偽の実サーバー」として使用）
- `python ofctl.py capture` / `import-capture` … 記録の中継と取り込み（テスト用）
- `python ofctl.py status` / `restore` … 状態表示と、旧 hosts 方式の後片付け（`status.bat` / `restore.bat`）
- `python ofctl.py run --log-packets` で全パケットを JSON で記録
- 機能追加は `ofserver/handlers.py` に `@handler("XxxReq")` 関数を書くだけです。メッセージ定義は `proto/*.proto`

## 設定（config.json：Python 版）
| キー | 説明 |
|---|---|
| `game_dir` | ゲームのインストール先 |
| `uid` / `username` | オフライン用の SDK アカウント（任意の値でOK） |
| `player_name` | キャプチャがない場合のプレイヤー名 |
| `default_scene_id` | キャプチャがない場合の初期シーン |
| `upstream_dispatch_ip` | キャプチャ時の転送先 |

## 既知の制約
- 開発中のため、記録にない操作（強化・購入など）は「成功」応答のみ返り、内容が反映されない場合があります
- マルチプレイは動作しません
- 詳しい対応状況は [README_exe.md](README_exe.md) の「制限事項」を参照してください

> `captures/` にはログイントークンなどが含まれます。**他人に共有しないでください。**
