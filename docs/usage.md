# Serene の使い方（開発用リポジトリから起動する）

更新日: 2026-12-08

このリポジトリを取得した PC で、Serene 本体（会話画面）と 3D（部屋とキャラクター）を起動して使う手順です。PowerShell は使わず、エクスプローラーからのダブルクリックだけで起動できます。

配布 ZIP を受け取った人は [配布物の受け取り・起動](distribution.md)、Unity Editor で 3D を編集する人は [START_HERE.md](../START_HERE.md) を見てください。

## 全体像

```mermaid
flowchart LR
  C["Start-Serene.cmd<br>（ダブルクリック）"] -- "ビルドして起動" --> A["Serene 本体<br>会話画面"]
  A -- "自動で起動" --> G["AI処理<br>Serene.Agent"]
  A -- "「3Dを起動」" --> R["3D<br>artifacts\renderer\Serene.exe"]
  U["Unity Editor の Play"] -. "3D の代わりに使える<br>（どちらか片方だけ）" .-> A
```

| 起動するもの | 役割 | 起動のしかた |
|---|---|---|
| Serene 本体（`Serene.App.exe`） | 会話画面、人格と会話履歴、3D と AI処理の起動・終了 | `Start-Serene.cmd` |
| AI処理（`Serene.Agent.exe`） | Gemini と会話し、返事から表情・動作の指示を作る | 本体が自動で起動する |
| 3D（`artifacts\renderer\Serene.exe`） | 部屋とキャラクターの表示、家具編集 | 本体の「3Dを起動」ボタン |

## 1. 準備（PC ごとに 1 回）

| 必要なもの | 用途 | 無いとき |
|---|---|---|
| [.NET 10 SDK](https://dotnet.microsoft.com/download) | 本体のビルド | `Start-Serene.cmd` が案内を出して止まる |
| 3D のビルド（`artifacts\renderer\Serene.exe`） | 「3Dを起動」で開く 3D | 「3Dを起動」でファイル選択画面が出る。Unity Editor の Play で代わりにできる |
| ユーザー環境変数 `SERENE_GEMINI_API_KEY` | AI との会話 | 3D・家具編集は動く。会話だけ `auth_failed` になる |

- 3D のビルドは、Unity Editor の **`Serene > Build Windows Renderer`** で作ります（手順は [配布物の作成手順](distribution.md#1-unity-で-windows-用-player-をビルドする)）。`artifacts/` は Git で共有しないため、各自の PC で 1 回作ります。
- API キーの登録方法は [配布物の受け取り・起動 の手順 2](distribution.md#2-gemini-api-キーを環境変数に設定する会話を使う場合) と同じです。登録したあとに開いたエクスプローラーから起動してください。

## 2. 起動する

1. エクスプローラーでリポジトリの一番上のフォルダーを開き、**`Start-Serene.cmd`** をダブルクリックします。
2. 黒い画面に `Serene 本体をビルドしています` と出て、初回は 1〜2 分、2 回目からは十数秒でビルドが終わります。
3. `Serene を起動しました。` と出たら、黒い画面は閉じてかまいません。会話画面が開きます。
4. 画面の下の **「開発用」** を開いて **「3Dを起動」** を押すと、3D の部屋とキャラクターが開きます。
5. 上部の表示が **「AI と接続中」** になったら、下の入力欄にメッセージを入れて Enter で送ります（Shift+Enter で改行）。

**確かめ方**：黒い画面に次の 2 行が出ていれば、3D と会話の準備ができています。

```
3D: "<リポジトリ>\artifacts\renderer\Serene.exe"
Serene を起動しました。このウィンドウは閉じてかまいません。
```

### オプション

コマンドプロンプトから付けて実行します。ダブルクリックでは付きません（ショートカットを作り、「リンク先」の末尾に書き足すこともできます）。

| 書き方 | すること | 使う場面 |
|---|---|---|
| `Start-Serene.cmd` | ビルドしてから起動 | 普段 |
| `Start-Serene.cmd dummy` | API キーを使わず、決まった返事（ダミー）で会話する | キーが無いとき、利用枠を使わずに表情・動作だけ確かめるとき |
| `Start-Serene.cmd nobuild` | ビルドせず、前回ビルドした本体を起動 | .NET SDK が無い PC で、前に作った本体を使うとき |

`dummy nobuild` のように並べても使えます。

### 終了する

先に「開発用」の **「3Dを終了」**（または 3D ウィンドウの「×」）で 3D を閉じ、それから本体を閉じます。

## 3. 本体の画面でできること

| 場所 | 操作 | 内容 |
|---|---|---|
| 下の入力欄 | Enter / 「送信」 | もがな（既定の人格）に話しかける。返事に合わせて 3D のキャラクターの表情・動作が変わる |
| 会話のエラー表示 | 「再試行」「AI を再起動」 | 返事が来なかったときに送り直す、AI処理を起動し直す |
| 「開発用」 | 「3Dを起動」「3Dを終了」 | 3D の起動・終了 |
| 「開発用」 | 「笑顔にする」「笑顔を解除」 | AI を通さずに表情だけ試す |
| 「開発用」 | 「画像を選ぶ」「壁紙を適用」「壁紙を解除」 | Lively を使った壁紙表示（Lively の設定は [検証手順](verification.md#livelyとos連携)） |

## 4. 3D の画面でできること

3D のウィンドウをクリックしてからキーを押します。

| キー | 内容 |
|---|---|
| `E` | 家具編集モードの開始・終了 |
| クリック・ドラッグ | 家具の選択・移動 |
| `N` / `I` | サンプル家具の追加 / GLB ファイルの家具を追加 |
| `Q`・`R` / `Z`・`X` | 回転 / 縮小・拡大 |
| Delete / Ctrl+D | 削除 / 複製 |
| Ctrl+Z / Ctrl+Y | 元に戻す / やり直す |
| `1`〜`4` | 待機・歩行・座り・作業の動作を見る |
| `5` / `6` | 椅子へ移動して座る / 作業する（編集モード中） |
| `7` | ジェスチャーを順に再生（編集モード中、立って待機しているとき） |
| `M` | 3D モデルを切り替える。本体の人格も対応するものに切り替わる（編集モード中） |
| Save / Rooms | 配置の保存、部屋の選択、初期配置に戻す |

## 5. Unity Editor の Play と組み合わせる

3D のビルドを作る前や、Unity で変更した内容をすぐ会話で試したいときは、「3Dを起動」の代わりに Unity Editor の **▶ Play** を使います。本体と Editor は同じ通信路（Named Pipe `Serene.Runtime`）でつながります。

- `artifacts\renderer\Serene.exe` と Editor の Play は、**同時に起動しない**でください（通信路を取り合います）。
- 本体も **二重に起動しない**でください。`Start-Serene.cmd` は、本体がすでに動いているときは起動せずに止まります。

## 6. 設定できる環境変数

`Start-Serene.cmd` は、起動したときの環境変数をそのまま本体に渡します。

| 変数 | 内容 | 既定 |
|---|---|---|
| `SERENE_GEMINI_API_KEY` | Gemini の API キー（ユーザー環境変数に登録する） | なし |
| `SERENE_AGENT_DUMMY` | `1` でダミーの返事（`dummy` オプションと同じ） | なし |
| `SERENE_RENDERER_EXE` | 「3Dを起動」で開く実行ファイル。設定済みなら `Start-Serene.cmd` は上書きしない | `artifacts\renderer\Serene.exe`（あれば） |
| `SERENE_PIPE_NAME` | 本体と 3D の通信名。両方に同じ値を設定する | `Serene.Runtime` |
| `SERENE_LIVELY_EXE`・`SERENE_LIVELY_WALLPAPER_FOLDER`・`SERENE_LIVELY_MONITOR` | 壁紙表示に使う Lively の場所と対象ディスプレイ | なし・なし・`1` |

## 7. 保存先

エクスプローラーのアドレス欄にそのまま入力すると開けます。

| 保存先 | 中身 |
|---|---|
| `%LOCALAPPDATA%\Serene\` | 本体の設定（`settings.json`）、人格と会話履歴（`personas\`）、動作ログ（`session.log`） |
| `%USERPROFILE%\AppData\LocalLow\KURIBOCCHIs\Serene\` | 3D の部屋・家具配置・選んだモデル |

## 8. 困ったとき

| 黒い画面の表示・起きたこと | 原因 | すること |
|---|---|---|
| `.NET SDK（dotnet）が見つかりません` | .NET 10 SDK が入っていない | 入れてから実行し直す。前にビルドしてあれば `nobuild` で起動できる |
| `ビルドに失敗しました` | コードのエラー、または本体が起動中でファイルを書き換えられない | 本体を閉じて実行し直す。直らなければ上のエラーの行を担当者に見せる |
| `Serene 本体はすでに起動しています` | 本体が開いている | 開いている本体を使うか、閉じてから実行し直す |
| `artifacts\renderer\Serene.exe がありません` | 3D をビルドしていない | Unity で `Serene > Build Windows Renderer` を実行する。または Editor の Play を使う |
| `SERENE_GEMINI_API_KEY が未設定です` | キーが見えていない | キーを登録したあとに開いたエクスプローラーから起動する。直らなければ Windows からサインアウトしてサインインし直す |
| 会話で「AI サービス側でエラー」 | Gemini 側の混雑など | 少し待って「再試行」。ログは `%LOCALAPPDATA%\Serene\session.log` |
| 3D が本体とつながらない | Editor の Play とビルド済み 3D を同時に起動している | 片方を閉じる |
