# 音声入力と読み上げの準備

Serene は、話しかけた声を文字にして送ることと、返事を声で読み上げることができます。どちらも最初は**オフ**です。使う人がこの手順で準備してから、設定でオンにします。

```mermaid
flowchart LR
  mic[マイク] -->|押して話す| asr[CrispASR<br/>声→文字]
  asr --> chat[会話欄から送る]
  chat --> reply[返事]
  reply --> vv[VOICEVOX ENGINE<br/>文字→声]
  vv --> spk[スピーカー]
  vv -.口の開き.-> unity[キャラクターの口]
```

- 声も文字も、この PC の中（`127.0.0.1`）だけでやり取りします。外のサーバーには送りません。
- CPU だけで動きます（GPU は不要）。

## 1. 音声入力のファイルを取得する（約 410 MB）

PowerShell で、リポジトリのフォルダから実行します。

```powershell
powershell -ExecutionPolicy Bypass -File tools\voice\Get-VoiceModels.ps1
```

- 置き場所: `%LOCALAPPDATA%\Serene\voice`（`crispasr\crispasr.exe` と `models\cohere-transcribe-2-nano-q6_k.gguf`）。
- 取得したファイルの SHA256 を照合します。合わなければ、ファイルを置かずに止まります。
- 2 回目以降は、取得済みのファイルを飛ばします。

| 取得するもの | 入手元 | ライセンス |
|---|---|---|
| CrispASR v0.8.59（Windows CPU 版） | GitHub `CrispStrobe/CrispASR` のリリース | MIT |
| Cohere Transcribe 2 Nano（Q6_K の GGUF） | Hugging Face `cstr/cohere-transcribe-2.0-nano-GGUF`（元のモデルは `CohereLabs/cohere-transcribe-2.0-nano`） | Apache-2.0 |

## 2. 読み上げ用に VOICEVOX を入れて起動する

Serene は VOICEVOX を同梱しません。各自で入れた **VOICEVOX ENGINE** に、PC の中で HTTP で頼みます。

1. VOICEVOX の公式サイトから VOICEVOX（エディター）を入れます。エディターを起動すると、ENGINE も一緒に起動します。
2. 読み上げを使う間は、VOICEVOX を起動したままにします。
3. 声（キャラクター）ごとに利用規約があります。使う声の規約を読み、クレジット（「VOICEVOX:キャラクター名」）を表示してください。

声の番号（style id）は、VOICEVOX が起動している状態で次のコマンドを実行すると一覧が出ます。

```powershell
(Invoke-RestMethod http://127.0.0.1:50021/speakers) | ForEach-Object { $n = $_.name; $_.styles | ForEach-Object { "{0,4}  {1}（{2}）" -f $_.id, $n, $_.name } }
```

## 3. 設定でオンにする

Serene の設定（歯車）を開き、左の「音声」を選びます。変えた内容はすぐ保存され、Serene を起動し直さなくても反映されます。

| 項目 | 内容 |
|---|---|
| 「話す」ボタンで音声入力を使う | 会話欄に「話す」ボタンを出す。音声認識のファイルが無いときは、その案内が出る |
| 返事を声で読み上げる（VOICEVOX） | 返事を読み上げる。オンにすると VOICEVOX に接続し、声の一覧を読む（VOICEVOX を後から起動したときは「再確認」） |
| 声 | 読み上げる声（キャラクターとスタイル）。「試しに聞く」で短い文を読み上げる（口も動く） |

画面に出ない細かい項目は、`%LOCALAPPDATA%\Serene\settings.json` の `"voice"` を手で書きます（他の項目は消さないでください）。画面で変えても、これらの値は残ります。

```json
{
  "voice": {
    "inputEnabled": true,
    "outputEnabled": true,
    "voicevoxStyleId": 8
  }
}
```

| 項目 | 意味 | 既定 |
|---|---|---|
| `inputEnabled` | 会話欄に「話す」ボタンを出す（画面の項目と同じ） | `false` |
| `outputEnabled` | 返事を読み上げる（画面の項目と同じ） | `false` |
| `voicevoxStyleId` | 読み上げの声の番号（画面の「声」と同じ。手順 2 の一覧） | なし（未設定だと読み上げない） |
| `voicevoxUrl` | VOICEVOX ENGINE の場所。`127.0.0.1` か `localhost` の `http` だけ受け付ける | `http://127.0.0.1:50021` |
| `asrExecutable` / `asrModel` | CrispASR とモデルの場所を変えるとき | 手順 1 の置き場所 |
| `asrThreads` | 音声認識に使う CPU のスレッド数（1〜16） | 4 |

手で書いたときは、Serene を起動し直すか、設定の「音声」でどれかの項目を切り替えると読み直します。

## 4. 使い方

- 「話す」を押してから話し、終わったらもう一度押します（最長 30 秒で自動的に止まります）。文字になった言葉が、そのまま送られます。
- 返事は 1 文ずつ読み上げます。読み上げ中に「話す」を押すと、読み上げを止めます。
- 初めて「話す」を押したときは、音声認識の準備に少し時間がかかります。

## うまく動かないとき

| 表示 | 対処 |
|---|---|
| 音声認識のファイルがありません | 手順 1 を実行する |
| マイクが見つかりません | Windows の「設定 → システム → サウンド」で入力デバイスを確かめる |
| 声が聞き取れませんでした | もう少し長く、はっきり話す |
| 読み上げできません。VOICEVOX を起動してください | VOICEVOX を起動する |
| 読み上げの声が設定されていません | 設定の「音声」で声を選ぶ |

細かい記録は `%LOCALAPPDATA%\Serene\session.log` に、`Voice` で始まる行として残ります（文字にした内容そのものは残さず、長さだけ）。

## 開発者向け: 実物での確認

回帰テストに、本物の VOICEVOX と CrispASR で一周する確認があります（環境変数を設定したときだけ動きます）。VOICEVOX を起動してから実行します。

```powershell
$env:SERENE_VOICE_LIVE = '1'
$env:SERENE_VOICE_ASR_EXE = "$env:LOCALAPPDATA\Serene\voice\crispasr\crispasr.exe"
$env:SERENE_VOICE_ASR_MODEL = "$env:LOCALAPPDATA\Serene\voice\models\cohere-transcribe-2-nano-q6_k.gguf"
dotnet run --project tests\RegressionTests\RegressionTests.csproj
```
