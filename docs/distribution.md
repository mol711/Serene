# 配布物の受け取り・起動と作成手順（Windows）

更新日: 2026-12-23

このページでは、**開発環境（.NET SDK や Unity）が入っていない Windows PC** で Serene を使うための受け取り・起動手順と、配布 ZIP を作る手順をまとめています。  
Unity プロジェクトを Git から取得して Unity Editor で開きたい場合は [START_HERE.md](../START_HERE.md) を見てください。

---

## 受け取った人の手順（起動して会話するまで）

### 1. ZIP をすべて展開する

1. 受け取った `Serene-v<版>-win-x64.zip` を右クリックし、**「すべて展開」** を選びます。
2. 任意のフォルダーへ展開します。

> **注意**: ZIP を開いたまま中の `Serene.App.exe` をダブルクリックすると正しく動きません。必ずすべて展開してから起動してください。

### 2. AI の接続（API キー）を設定する（会話を使う場合）

AI と会話するには、Serene 起動後に会話ウィンドウ右上の **歯車ボタン** → **「AI の接続」** から Gemini の API キー（または OpenAI 互換 API・Ollama の接続先）を設定して **「保存」** します。入力した API キーは暗号化して `%LOCALAPPDATA%\Serene\secrets.dat` に保存され、再起動なしで次の会話から反映されます。

> **API キーがなくても動かせる範囲**: API キーを設定していなくても、Serene 本体の起動・3D の部屋とキャラクターの表示・家具編集・モデル切り替えはすべて動きます。キーがない状態でメッセージを送ったときだけ、会話画面にエラー（`auth_failed`）が表示されます。

互換のため、従来の Windows ユーザー環境変数 **`SERENE_GEMINI_API_KEY`** で設定する方法も引き続き使えます。

1. キーボードの **Windows キー** を押し、`環境変数` と入力します。
2. 検索結果の **「環境変数を編集」**（アカウントの環境変数を編集）をクリックします。
3. 上側の **「ユーザー環境変数」** の欄にある **「新規」** をクリックします。
4. 次のように入力して **「OK」** を押します。
   - **変数名**: `SERENE_GEMINI_API_KEY`
   - **変数値**: ご自身の Gemini API キーを貼り付け
5. 「環境変数」のウィンドウも **「OK」** を押して閉じます。
6. すでに Serene を起動していた場合は、一度終了してから起動し直すと設定が反映されます。
7. Serene はエクスプローラーから `Serene.App.exe` をダブルクリックして起動します。設定より前に開いていたターミナル（PowerShell など）から起動すると、キーが見えずに `auth_failed` になります。そのときはターミナルを開き直すか、Windows からサインアウトしてサインインし直してください。

> **キーの扱いについて**: API キーは個人の認証情報です。チャットや SNS に貼ったり、設定ファイルやリポジトリへ書き込んだりしないでください。

### 3. Serene を起動する

1. 展開したフォルダー（`Serene`）の中の **`Serene.App.exe`** をダブルクリックします。
   - .NET ランタイムは同梱済みのため、追加のインストールは不要です。
2. **Windows の SmartScreen 警告が出た場合**:
   - 開発中のアプリは電子署名をしていないため、「Windows によって PC が保護されました」と表示されることがあります。
   - チームから受け取った正規の ZIP であることを確認したうえで、**「詳細情報」** → **「実行」** を押してください（配布元の `.sha256` ファイルと照合すると改ざんがないか確認できます）。

### 4. 会話する

1. 既定では、Serene と一緒に 3D も起動します。開かないときは、会話ウィンドウ右上の **歯車ボタン** →左の **「開発者向け」** →**「3Dを起動」** を押します。
   - 同じフォルダー内の `renderer\Serene.exe` が自動で起動するため、ファイル選択の画面は出ません（`renderer\Serene.exe` がない構成のときだけファイル選択画面が開きます）。
2. 3D の部屋とキャラクターのウィンドウが開きます。
3. 設定ウィンドウの **「状態」**（または会話画面の上部）で 3D 表示と AI 処理が接続中になったら準備完了です。
4. 入力欄にメッセージを入れて **Enter**（または **「送信」**）を押すと、キャラクターが返事をして、内容に合わせて表情や動作が変わります。
5. 会話画面の「×」では Serene は終了せず、タスクトレイ（画面右下の通知領域。隠れているときは「^」の中）にしまわれます。アイコンをクリックすると会話画面に戻ります。
6. 終了するときは、タスクトレイのアイコンを右クリックして **「Serene を終了」** を選びます。3D が動いていれば先に閉じてから終了します（5 秒で閉じなければ止めます）。

### 使うときの注意点

- **Unity Editor の Play と同時に起動しない**: ビルド済みの 3D アプリ（`renderer\Serene.exe`）と Unity Editor の Play は、どちらも同じ通信路（Named Pipe: `Serene.Runtime`）を使います。必ずどちらか片方だけを起動してください。
- **二重起動しない**: Serene 本体は同時に 1 つだけ動きます。2 回目に起動すると、先に起動した画面が前面に出ます（タスクトレイにしまっていても出ます）。
- **起動と終了の設定**: 設定ウィンドウの **「起動と終了」** で変えられます。
  - Windows にサインインしたら Serene を起動する（既定はオフ）。タスクトレイにしまった状態で起動します。配布フォルダーを移したときは、次に Serene を起動したときに登録先が直ります。配布フォルダーを削除する前に、このチェックを外してください
  - 閉じるボタンでタスクトレイにしまう（既定はオン）。オフにすると「×」で終了します
  - Serene の起動時に 3D も起動する（既定はオン）
- **保存先**: 配布フォルダーの外（Windows のユーザーフォルダー）に保存されます。エクスプローラーのアドレス欄にそのまま入力して開けます。
  - 本体の設定・人格・会話履歴・ログ: `%USERPROFILE%\AppData\Local\Serene\`（`%LOCALAPPDATA%\Serene\` と同じ場所）
    - `settings.json`（壁紙・人格・AI 接続設定。秘密の値は含まない）
    - `secrets.dat`（DPAPI で暗号化した API キーなど）
    - `personas\<人格ID>\persona.json`・`conversations.json`（人格定義・会話履歴）
    - `session.log`（動作ログ。5MB を超えると `session.1.log`〜`session.3.log` に回し、古いものから消える）
    - `crash.log`（予期しないエラーの記録。不具合を報告するときに添えてください）
    - `renderer-logs\`（3D の起動ごとの Unity のログ。3D が落ちたときは名前に `-unexpected` が付きます。3D が固まったときは `renderer-…-hang-pid….dmp` も残ります。不具合を報告するときは、その時刻のファイルと `session.log` を添えてください）
  - 3D の部屋・家具配置・選んだモデル: `%USERPROFILE%\AppData\LocalLow\KURIBOCCHIs\Serene\`
- **削除（アンインストール）**: 「起動と終了」で自動起動のチェックを外してから、展開したフォルダーを削除します。保存データも消したい場合は上の 2 つのフォルダーも削除してください。
- **人格や文言の調整**: キャラクターの名前・性格や画面の文言を変えたい場合は [人格（キャラクター）の差し替えガイド](persona-customization.md) と [会話画面の見た目と文言の差し替えガイド](chat-ui-customization.md) を参照してください。

---

## 作る人の手順（配布 ZIP を組み立てる）

リポジトリのルートで作業します。必要なものは **.NET 10 SDK** と **Unity 6000.6.12f1** です。

### 1. Unity で Windows 用 Player をビルドする

次のどちらか一方を実行します。出力先は `artifacts/renderer/Serene.exe` です。

- **Unity Editor から**: Play を停止した状態で上部メニューの **`Serene > Build Windows Renderer`** を実行します。
- **バッチから（Editor を閉じてから実行）**:
  ```powershell
  New-Item -ItemType Directory -Force .\artifacts | Out-Null
  & 'C:\Program Files\Unity\Hub\Editor\6000.6.12f1\Editor\Unity.exe' -batchmode -quit -projectPath "$PWD\unity" -executeMethod SereneBuild.BuildWindows -logFile "$PWD\artifacts\unity-build.log"
  ```

`-nographics` は付けません。付けると lilToon が追跡済みの設定ファイルを書き換えます。ビルドの後に `git status` を見て、意図しない変更がないことを確かめてください。

### 2. 配布物作成スクリプトを実行する

```powershell
powershell -NoProfile -ExecutionPolicy Bypass -File .\tools\Publish-Serene.ps1 -Version 1.0.0
```

`-Version` を付けると `artifacts/Serene-v1.0.0-win-x64.zip` ができます。版は `desktop/Directory.Build.props` の `Version` と、`unity/ProjectSettings/ProjectSettings.asset` の `bundleVersion` に書き、指定と違うときは止まります。`-Version` を省くと、名前は `Serene-<日時>` になります（試作用）。

スクリプトが行うこと:
- `Serene.App` と `Serene.Agent`（`agent/` 内）を `Release`・`win-x64`・`self-contained` で `dotnet publish` し、1 つの配布フォルダーにまとめます。
- 既定で `artifacts/renderer` にある Unity Player 一式を `renderer/` にコピーします（別の場所にある場合は `-RendererPath <フォルダー>` を指定します。Player なしで確認するときだけ `-SkipRenderer` を付けます）。
- `はじめに.txt`、`LICENSE`、`NOTICE`、`licenses/`、音声の準備用の `tools/voice/` を同梱します。
- 同梱したプログラムのライセンス本文を `licenses/texts/` に集めます。見つからないときは止まります。
- `.pdb`、`.log`、Unity の `*_BurstDebugInformation_DoNotShip` や `*_BackUpThisFolder_ButDontShipItWithYourUnityBuild`、`settings.json`、`conversations.json`、`.env` やキー類は自動的に除外します。
- 出力先がすでにある場合は上書きせず停止します。元のファイルは消しません。

成功すると `artifacts/` の下に次の 3 つができ、最後に `SERENE_PUBLISH_OK: artifacts/Serene-<日時>.zip` が表示されます。

| 出力 | 内容 |
|---|---|
| `artifacts/Serene-<日時>/` | 展開済みと同じ形のフォルダー |
| `artifacts/Serene-<日時>.zip` | メンバーへ渡す配布用 ZIP |
| `artifacts/Serene-<日時>.zip.sha256` | ZIP の SHA256 チェックサム |

### 3. 渡す前の確認

1. 作成した `artifacts/Serene-<日時>.zip` を**リポジトリの外の新しいフォルダー**に展開します。
2. `Serene.App.exe` を起動し、ファイル選択画面が出ずに `renderer\Serene.exe` が起動することを確かめます。
3. API キーを使わずに動作だけ確かめたい場合は、PowerShell で `$env:SERENE_AGENT_DUMMY = '1'` を設定してから起動すると、ダミーの返答で会話・表情・動作・停止まで確認できます。
4. 実際の `SERENE_GEMINI_API_KEY` でも 1 往復の会話が通ることを確認したら、ZIP（必要に応じて `.sha256` も）をメンバーへ渡します。

> **開発者向けの環境変数（任意）**: 同梱以外の Player を試したい場合は、環境変数 `SERENE_RENDERER_EXE` に実行ファイルのパスを指定できます（未指定時は同梱の `renderer\Serene.exe` を優先し、なければファイル選択画面を開きます）。

### 4. 公開する

1. `release/<版>` を Pull Request で `main` に入れます。
2. `main` のマージコミットに `v<版>` のタグを付けます。
3. GitHub の Releases で、そのタグから公開します。説明文は `docs/releases/v<版>.md`、添付は ZIP と `.zip.sha256` です。
4. `release/<版>` を `develop` にも入れます。
