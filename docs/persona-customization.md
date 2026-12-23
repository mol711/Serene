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
| `%LOCALAPPDATA%\Serene\personas\<人格ID>\icon.ico` | その人格を選んでいる間のアプリのアイコン（なくてもよい）。同梱の人格のアイコン（`Assets\Personas\<人格ID>\icon.ico`）より優先する。16〜256 px を含む .ico にする。追加した VRM に設定画面でアイコンを指定した場合は、そのモデルの表示中はそちらを使う |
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

## 4. 新しいキャラクター（3D モデルと人格）を追加して切り替える手順

Unity で表示する 3D モデルを切り替え、そのモデルに合わせた人格と会話履歴へ自動で切り替える手順です。Unity を使わずに自分の VRM を追加したい場合は、設定ウィンドウの「モデルと人格」から「VRM を追加」で取り込むこともできます（同梱モデルを増やす場合は以下の Unity の手順を使います）。

初期状態では **2 つのモデル** が名簿に登録されており、既定は 1 行目の **もがな（`mogana`）** です。本体にも既定の対応表が入っているため、`settings.json` を書かなくても次の組み合わせで自動切り替えが動きます。

| 名簿の順番 | モデル ID | 表示名 | 既定の対応人格 |
|---|---|---|---|
| 1（既定） | `mogana` | もがな | `mogana`（もがな） |
| 2 | `sendagaya-shino` | 千駄ヶ谷 篠 | `shino`（シノ） |

### 手順 1: VRM ファイルを Unity に置く

1. 用意した VRM ファイル（Humanoid 骨格・表情付き）を、`unity/Assets/3Dmodels/<名前>/` フォルダーに入れます（例: `unity/Assets/3Dmodels/Luna/luna.vrm`）。
2. Unity Editor を開き、取り込みが終わるまで待ちます。

### 手順 2: モデルの名簿（`CharacterRoster.asset`）に 1 行足す

1. Unity の Project ウィンドウで `Assets/Resources/Serene/CharacterRoster.asset` を開きます。
   - ファイルがまだない場合は、上部メニューの **Serene > Create Character Roster** を実行して作成します（既定では 1 行目に `mogana`、2 行目に `sendagaya-shino` が入った状態で作成されます。既存の名簿に `mogana` がない場合は先頭に追加されます）。
2. Inspector の `Entries` の `+` ボタンを押して 1 行追加し、次の 3 つを入力します。
   - **Model Id**: モデルを区別する ID。**小文字の半角英数字（`a`〜`z`、`0`〜`9`）とハイフン（`-`）だけ**を使います（先頭・末尾にハイフンは置けません。ほかの行と重複しないようにします。例: `luna`、`sample-vrm`）。
   - **Display Name**: わかりやすい表示名（例: `ルナ`）。
   - **Prefab**: 手順 1 で置いた VRM の Prefab をドラッグ＆ドロップします（Humanoid の `Animator` と `Vrm10Instance` があること）。

### 手順 3: `settings.json` の `modelPersonas` にモデルと人格の対応を書く

新しく足したモデルに人格を割り当てたい場合や、既定の対応（`mogana` → `mogana`、`sendagaya-shino` → `shino`）を別の人格へ上書きしたい場合は、`%LOCALAPPDATA%\Serene\settings.json` の `"modelPersonas"` に「モデル ID → 人格 ID」を書きます（UTF-8 で保存してください）。

```json
{
  "personaId": "mogana",
  "modelPersonas": {
    "luna": "luna",
    "sendagaya-shino": "mogana"
  }
}
```

- 使う人格は次の優先順位で自動的に決まります。
  1. `settings.json` の `modelPersonas` に今のモデル ID があれば、その人格 ID（既定の対応表より優先されます）
  2. 本体の既定の対応表（`mogana` → `mogana`、`sendagaya-shino` → `shino`）
  3. `settings.json` の `personaId`
  4. 既定の `mogana`
- 使えない文字が入った人格 ID は無視され、ログに記録されます。
- Unity が起動していない間や接続が切れたときは、直前まで使っていた人格のまま会話を続けられます。

### 手順 4: `persona.json` を用意する

- 同梱の `mogana` や `shino` を使う場合は、そのまま使えます。
- 新しい人格 ID（例: `luna`）を使う場合は、切り替えたときに `%LOCALAPPDATA%\Serene\personas\<人格ID>\persona.json` が自動で作られます（既定の `mogana` を写したもの）。メモ帳などで開いて、`personaId`・`name`・`description`・`traits` を書き換えてください。

### 手順 5: Play で切り替えて確かめる

1. Serene 本体と Unity（Play）を起動します。
   - 最初の起動では、名簿 1 行目の **もがな（`mogana`）** と人格「もがな」で始まります。
2. Unity の Game 画面をクリックし、キー **`E`**（編集モード ON）→ キー **`M`** を押します。
   - キャラクターが**立って待機しているとき（Idle）**だけ切り替わります。歩いている・座っている・作業中・ジェスチャー中のときは切り替わらず、Console に警告が出ます。
   - 名簿が 1 行だけのときは、キー `M` を押しても何も起きません。
3. 3D モデルが次の行のモデル（例: 千駄ヶ谷 篠 `sendagaya-shino`）に切り替わり、Serene 本体の会話画面の AI の名前・会話履歴が、そのモデルに対応した人格（例: シノ）のものへ自動で切り替わります。もう一度 `M` を押すと次の行（もがな）へ戻ります。
4. 選んだモデルは自動で記憶されるため、Play を止めて再び Play にすると最後に選んだモデルと人格で始まります（名簿から消された ID を覚えていたときは、名簿の 1 行目で始まります）。

### モデルを替えたときに確かめること

新しいモデルに切り替えた後、次が問題なく動くか確認してください（3D 素材の注意点や詳細な仕様は [3Dモデルの作成・取り込み](models.md) も参照してください）。

- **基本動作とジェスチャー**: 編集モードでキー `1`〜`7`（待機・歩行・着席・作業・椅子への移動・作業シナリオ・ジェスチャー）が動くか。
- **家具編集**: 家具の選択・ドラッグ・保存と復元が動くか。
- **AI からの反応**: 会話で「座って」「手を振って」などを送ったときに動き、感情に合わせた表情（`happy` / `angry` / `sad` / `relaxed` / `surprised` / `neutral`）が変わるか。
- **座る位置のずれ**: モデルの身長や足元の位置が違うと、椅子に座ったときに浮いたり沈んだりすることがあります。ずれが大きいときは、椅子の着席位置（`FurnitureSeat`）やモデルの原点の確認・調整が必要です。

---

## 大事な注意点

- **設定ファイルを書き換えたとき**: `settings.json` や `persona.json` の変更を反映するには、一度 Serene 本体を閉じて起動し直してください。起動中にモデルを替えたとき（Unity の `E` → `M`）の人格切り替えは、再起動なしで自動反映されます。
- **返事を待っている間の切り替え**: AI の返事を待っている間にキー `M` でモデルを切り替えても、その返事は切り替え前の人格のまま表示され、返事が終わったあとで新しい人格に切り替わります。
- **会話履歴は人格ごとに別になる**: 会話履歴（`conversations.json`）は `%LOCALAPPDATA%\Serene\personas\<人格ID>\` の中に別々で保存されます。人格を切り替えると、その人格との履歴が表示されます。元の人格の履歴は消えずに残るので、元のモデルや `personaId` に戻せばまた続きから表示されます。
- **JSON の書式に注意**: 行末のコンマ `,` の付け忘れ・付けすぎ、ダブルクォート `"` の閉じ忘れがあると読み込めません。うまく反映されないときは編集した箇所の記号を確認してください。
