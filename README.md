# OverField Offline Toolkit v0.3

サービス終了後も OverField（Steam 版）を起動して遊ぶための**代替ローカルサーバー**です。
ゲーム本体は改変せず、通信先をローカルに向けてサーバーの応答を再現します。

> **通常は exe 版を使ってください：`dotnet/dist/OverFieldOffline.exe`**（使い方は [README_exe.md](README_exe.md)）。
> 以下の Python 版は参照実装・開発用です。exe の再ビルドは `dotnet/build.bat`（.NET SDK 8+ / Go 1.21+）。
>
> 参考にした公開プロジェクト（コードは流用せず、仕様確認のみ）：
> [BanterSR/Lolo](https://github.com/BanterSR/Lolo)（Go, Apache-2.0：新規プレイヤー初期化・シーン入場の通知順）、
> [byzp/of-ps](https://github.com/byzp/of-ps)（Python, AGPL-3.0：対応メッセージ一覧）。
> メッセージ ID 733 件は Lolo（CN 版）と完全一致することを確認済み。

- 要件定義書: [docs/01_要件定義書.md](docs/01_要件定義書.md)
- 仕様書: [docs/02_仕様書.md](docs/02_仕様書.md)
- 解析メモ: [docs/03_解析メモ.md](docs/03_解析メモ.md)

## 必要なもの
- Windows 10/11, Python 3.10+（`pip install -r requirements.txt`）
- .NET SDK 8 以降（ログイン SDK 代替のビルドに使用。ビルド済み `fake_sdk/bin/PCSDKUI.exe` 同梱）

## ★ サービス終了前にやること（強く推奨）：自分のアカウントの記録

ローカルサーバーはゲームのサーバー側ロジック（所持品・キャラ・クエスト進行など）を持っていません。
**稼働中に実サーバーとの通信を記録しておくと、オフラインでも自分のアカウントの状態で遊べます。**

1. `setup_capture.bat` を実行（UAC で許可）… hosts に `dsp-global-of.inutan.com → 127.0.0.1` を追加
2. `start_capture.bat` を実行し、ウィンドウを開いたままにする
3. Steam からゲームを起動し、いつも通りログイン
4. できるだけ多くの画面を開く（キャラ、装備、バッグ、ショップ、クエスト、メール、図鑑、ハウジング、イベント等）。
   ワールドのマップ移動・テレポートもしておくとシーン情報が記録されます
5. ゲームを終了し、キャプチャのウィンドウで Ctrl+C → 自動で `data/replay.json` に取り込まれます
6. 何度か繰り返すと記録が上書き・追加されます（新しいものが優先）

> `captures/` にはログイントークンなどが含まれます。**他人に共有しないでください。**

## サービス終了後：オフラインで遊ぶ

1. `setup_offline.bat`（UAC で許可）… hosts 設定＋ `PCSDKUI.exe` を自動ログイン版に差し替え（元は `.orig` で保存）
2. `start_offline.bat` を実行し、ウィンドウを開いたままにする
3. Steam（または `launcher.exe`）からゲームを起動 → ログイン画面は出ずにそのまま入ります

## 元に戻す
`restore.bat`（UAC で許可）… hosts のエントリ削除と `PCSDKUI.exe` の復元。
`status.bat` で現在の状態を確認できます。

## 設定（config.json）
| キー | 説明 |
|---|---|
| `game_dir` | ゲームのインストール先 |
| `uid` / `username` | オフライン用の SDK アカウント（任意の値でOK） |
| `player_name` | キャプチャがない場合のプレイヤー名 |
| `default_scene_id` | キャプチャがない場合の初期シーン |
| `upstream_dispatch_ip` | キャプチャ時の転送先（`setup` 時に自動取得） |

## ログ・拡張
- `logs/server.log` サーバーログ、`logs/unhandled.txt` 汎用応答（未実装）になったリクエスト一覧
- `python ofctl.py run --log-packets` で全パケットを JSON で記録
- 機能追加は `ofserver/handlers.py` に `@handler("XxxReq")` 関数を書くだけです。メッセージ定義は `proto/*.proto`

## 既知の制約
- マルチプレイ、課金は動作しません
- キャプチャにない操作（強化・購入など）は「成功」応答のみ返り、内容は反映されない場合があります
- キャプチャなしの場合、キャラクター等の初期データが空のため、ゲーム内に入れない可能性があります（→ 終了前のキャプチャを推奨）
- クライアント内蔵の HTTPDNS（`8.134.240.36`）がフォールバック先を返すと、hosts を経由せず実サーバーに接続しようとすることがあります。その場合はファイアウォールで同 IP をブロックしてください
