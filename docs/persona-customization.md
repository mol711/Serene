# 人格（キャラクター）の差し替えガイド

更新日: 2026-12-05

このページは、**プログラムの知識がなくても**会話するキャラクター（人格）を切り替えたり、名前や性格を書き換えたりするためのガイドです。  
画面の色やボタンの文字を変えたい場合は [会話画面の見た目と文言の差し替えガイド](chat-ui-customization.md) を見てください。

## 触るファイルの場所

エクスプローラーの上部のアドレス欄に `%LOCALAPPDATA%\Serene` と入力して Enter を押すと、設定フォルダーが開きます。

| ファイルの場所 | 役割 |
|---|---|
| `%LOCALAPPDATA%\Serene\settings.json` | どの人格を使うかを指定する設定ファイル |
| `%LOCALAPPDATA%\Serene\personas\<人格ID>\persona.json` | その人格の名前・性格・傾向を書くファイル |
| `%LOCALAPPDATA%\Serene\personas\<人格ID>\conversations.json` | その人格との会話履歴（アプリが自動保存します。手では書き換えません） |

既定の人格 ID は **`mogana`**（もがな）です。アプリには 2 つ目の見本として **`shino`**（シノ）も同梱されています。

---

## 1. 使う人格を切り替える（`settings.json`）

`%LOCALAPPDATA%\Serene\settings.json` をメモ帳などで開き、`"personaId"` に使いたい人格 ID を書きます（UTF-8 で保存してください）。

### 例: 同梱の見本 `shino` に切り替える場合

```json
{
  "personaId": "shino"
}
```

すでに `"ImagePath"` などほかの項目が書かれているときは、消さずにコンマ `,` でつないで足します。

```json
{
  "ImagePath": "（選んだ画像のパス）",
  "personaId": "shino"
}
```

- `"personaId"` を書かないとき、または空文字・使えない記号（`/`、`\`、`..` など）を書いたときは、自動で既定の **`mogana`** が使われます。
- 既定に戻したいときは `"personaId": "mogana"` にするか、`"personaId"` の行を消してください。

---

## 2. 人格の中身を書き換える（`persona.json`）

`%LOCALAPPDATA%\Serene\personas\<人格ID>\persona.json` をメモ帳などで開いて編集します。  
既定の `mogana` の場合は `%LOCALAPPDATA%\Serene\personas\mogana\persona.json` です。

### ファイルの例

```json
{
  "version": 1,
  "personaId": "mogana",
  "name": "もがな",
  "description": "（仮）部屋で穏やかに過ごしながら、作業や雑談に付き合ってくれるパートナー。",
  "traits": {
    "friendliness": 0.8,
    "calmness": 0.7,
    "curiosity": 0.6
  }
}
```

### 各項目の意味

| 項目名 | 意味 | 書き方の目安 |
|---|---|---|
| `version` | ファイル形式の番号 | `1` のまま変えません |
| `personaId` | 人格を区別する ID | フォルダー名と同じ半角英数字（ハイフン `-` や `_` も可） |
| `name` | キャラクターの名前 | 会話画面の吹き出しと「考え中…」の上、および AI の自己紹介に使われます。空にしたときだけ文言ファイル（`Chat.ja.json`）の `senderAssistant` が表示されます |
| `description` | 性格・口調・役割の説明 | 日本語の文章で自由に書けます。AI が返事を考えるときの前提になります |
| `traits` | 性格の数値パラメータ | `0.0`（弱い）〜 `1.0`（強い）の小数で書きます。例: `friendliness`（親しみやすさ）、`calmness`（落ち着き）、`curiosity`（好奇心） |

---

## 3. 新しい人格を追加する手順

1. `%LOCALAPPDATA%\Serene\settings.json` の `"personaId"` に、新しい ID（例: `"luna"`）を書いて保存します。
2. Serene 本体を起動します。`%LOCALAPPDATA%\Serene\personas\luna\` フォルダーと、初期の `persona.json`（既定の `mogana` を写したもの）が自動で作られます。
3. Serene 本体を終了し、`%LOCALAPPDATA%\Serene\personas\luna\persona.json` の `personaId`・`name`・`description`・`traits` を書き換えて保存します。
4. Serene 本体をもう一度起動すると、新しい人格で会話が始まります。

---

## 大事な注意点

- **書き換えたら本体を起動し直す**: `settings.json` や `persona.json` を書き換えただけでは起動中の画面は変わりません。一度 Serene 本体を閉じて、もう一度起動してください（起動中の切り替えは今後の拡張予定です）。
- **会話履歴は人格ごとに別になる**: 会話履歴（`conversations.json`）は `%LOCALAPPDATA%\Serene\personas\<人格ID>\` の中に別々で保存されます。人格を切り替えると、その人格との履歴が表示されます。元の人格の履歴は消えずに残るので、`personaId` を戻せばまた続きから表示されます。
- **JSON の書式に注意**: 行末のコンマ `,` の付け忘れ・付けすぎ、ダブルクォート `"` の閉じ忘れがあると読み込めません。うまく反映されないときは編集した箇所の記号を確認してください。
