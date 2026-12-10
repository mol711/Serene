# メッセージ契約（AI・本体・Unity の間の通信の決まり）

更新日: 2026-12-04

この文書は、ハッカソンで作る「会話を送る → 返事が表示される → キャラクターが反応する」の流れで、3つのプログラムがやり取りするメッセージの形を決めたものです。会話UI、AI処理、Unity の受け口を作るときは、この文書の形に合わせてください。全体の構成と各部分の役割は [システム構成](system-design.md) にあります。

## 0. この文書に出てくる言葉

| 言葉 | 意味 | 例 |
|---|---|---|
| System Core（本体） | Windows アプリ（WPF）。会話UI、AI への接続、許可の判断、ほかのプログラムの起動・監視を担当する | 会話画面、Gemini の呼び出し |
| Agent Core（AI処理） | 返事・感情・キャラクターの行動を考える別のプログラム | 「座ろう」と決める |
| Unity（描画） | 部屋・家具・キャラクターを表示し、動かすプログラム | 椅子まで歩いて座る |
| Integration Layer（つなぎ役） | 上の3つの間でメッセージを運び、形を変換する部分。コードは各プログラムの中に置く | パイプの送受信、Unity 向け命令への変換 |
| Named Pipe（パイプ） | 同じ PC のプログラムどうしがデータを送り合う、Windows の仕組み | 本体と Unity の通信 |
| JSON | `{ "name": "sit" }` のような、文字で書くデータの形式 | この文書の §10 の例 |
| Action Intent | AI が「キャラクターにしてほしいこと」を意味だけで表したもの | `sit`（座る）、`express`（表情） |
| 正本 | ある情報の本物を持っている場所。ほかの場所は写しを持つだけで、勝手に書き換えない | キャラクターの位置の正本は Unity |
| Event / Command | Event は「起きたことの通知」、Command は「正本を持つ側への変更の依頼」 | 「座り終えた」は Event |

## 1. この契約で実現すること

ハッカソンの最低限のデモ「会話を送る → 応答が表示される → キャラクターが反応する」を、[システム構成](system-design.md) の境界（AI は Unity に直接命令しない、など）を守ったまま通す。

```text
 ┌────────────── Agent Core プロセス（C#） ──────────────┐
 │  Dialogue / 簡単なEmotion / Decision                   │
 └───────────────▲───────────────────┬──────────────────┘
                 │ Named Pipe A（JSON）│
 ┌───────────────┴───────────────────▼──────────────────┐
 │  Monia本体（WPF / System Core）                         │
 │  会話UI・Model Provider（Gemini）・Permission Manager    │
 │  ＋ Integration Layer の出入口・Event Bus・Command Translator │
 └───────────────▲───────────────────┬──────────────────┘
                 │ Named Pipe B（JSON）│
 ┌───────────────┴───────────────────▼──────────────────┐
 │  Unity 描画プロセス（Embodiment / World）               │
 └──────────────────────────────────────────────────────┘
```

会話1往復の流れ（成功時）:

```text
会話UI ─user_message→ Agent Core ─generate→ System Core(Model Provider) ─→ Gemini
                       Agent Core ←generate.result─
会話UI ←reply（表示）── Agent Core ─action.intent（笑う）→ System Core(Permission Manager)
                                                          ─character.command→ Unity
                       Agent Core ←action.result── System Core ←command.result── Unity
```

## 2. 前提

| 項目 | 決定 | 理由 |
|---|---|---|
| Agent Core の言語 | C# / .NET 10 | 本体・Unity と同じ言語で、契約の型を1つのソースで共有できる。§9 の「1つのプログラムの中で動かす開発用の起動」も簡単になる |
| Agent Core ↔ System Core の通信手段 | Named Pipe + JSON | System Core ↔ Unity と同じ仕組みと読み書きコードを使える。他のマシンからは接続できない |
| System Core ↔ Unity の通信手段 | Named Pipe + JSON（今の1バイト命令のパイプを置き換える。待ち受け側は §3.5） | 区間ごとに手段を変えず、メッセージの定義を1つにまとめるため |

## 3. 接続


### 3.1 2本のパイプ

両方のパイプで System Core が待ち受け（サーバー）、Agent Core と Unity が接続しに来る（クライアント）。

| | Pipe A（Agent ↔ System） | Pipe B（System ↔ Unity） |
|---|---|---|
| サーバー（待ち受け側） | System Core | System Core |
| クライアント | Agent Core | Unity |
| パイプ名 | 起動ごとに変える（例: `HackathonRoom.Agent.<乱数>`）。Agent Runtime が Agent Core を起動するとき、引数で渡す | 固定の `HackathonRoom.Runtime`。環境変数 `HACKATHON_PIPE_NAME` で上書きできる（既存の `RuntimeContract.ResolvePipeName` と同じ） |
| 接続の形 | 常時接続・双方向 | 常時接続・双方向 |
| 切れたとき | Agent Runtime が Agent Core を再起動し、Agent Core が接続し直す | Unity が 1 秒・2 秒・4 秒…（上限 10 秒）の間隔で接続し直す |

Pipe B の名前を固定にする理由: 壁紙モードでは Unity を起動するのが Lively であり、WPF は Unity に引数や環境変数を渡せないため。Unity は起動したら自分から接続するので、WPF が起動した場合も Lively が起動した場合も同じ流れで扱える。

Pipe A の名前を起動ごとに変える理由は、前回の Agent Core が残っていた場合や、開発中に複数の本体を起動した場合の取り違えを防ぐためである（安全対策ではない。§3.4）。

本体が2つ起動して Pipe B の名前がぶつかったときは、後から起動した本体が待ち受けに失敗するので、「すでに起動しています」と表示して終了する（`PipeOptions.FirstPipeInstance` で検出する）。通常は、その前に起動時の二重起動の確認（`SingleInstanceGuard`、同じ通信名で1つ）で止まり、先に起動した本体が前面に出る。Pipe B での検出は、その確認をすり抜けた場合の予備として残す。

### 3.2 フレーミング（1メッセージの区切り方）

「4バイトの長さ（リトルエンディアンの符号なし整数）＋ UTF-8 の JSON 本文」を1メッセージとする。

```text
[ 長さ: 4バイト ][ JSON本文: 長さ分のバイト ]
```

- 本文の上限は 1 MiB。超えたら受信側は接続を切り、エラーを記録する。
- 改行区切りではなく長さを先に送るのは、途中で切れたメッセージを確実に見分けるため。

### 3.3 接続直後のあいさつ（hello）と版の扱い

接続したら、クライアント側（Agent Core / Unity）が最初に `hello` を送り、System Core が `hello.ack` を返す。`hello.ack` を受け取るまで、クライアントは他のメッセージを送らない。Unity は `hello.ack` の後すぐに `state.snapshot`（状態の全体）を送る。

`contractVersion` は「メジャー.マイナー」の2つの数字で表す。今の版は `1.2`。`1.1` で `gesture` Intent・`action.gesture`・`character.action` の `gesturing` を足し、`1.2` で `room.editingFurniture` と家具の状態の送り方（§5.3）を決めた（どちらも 2026-12-05）。

| 違い | 扱い |
|---|---|
| メジャーが違う | System Core がエラーを返して接続を切り、「Unity（または AI）の版が合いません」と表示する |
| マイナーが違う | 接続を続ける。知らないフィールドは読み飛ばす。知らない `type` を受け取ったら `error`（`code: unknown_type`）を返し、接続は切らない |

フィールドや `type` を足すときはマイナーを上げ、既存のフィールドの意味を変える・消すときはメジャーを上げる。

### 3.4 守る範囲

| 守る相手 | 対策 |
|---|---|
| 同じ PC の他のユーザー | パイプのアクセス権を、本体を起動したユーザー本人だけに限る（`PipeOptions.CurrentUserOnly` と同じ意味のアクセス権を明示する） |
| 他の PC | ネットワーク越しの接続を拒否する（`PIPE_REJECT_REMOTE_CLIENTS`）。.NET の `NamedPipeServerStream` はこのフラグを付けないため（2026-12-04 確認、[記録](records/pipe-b-2026-12-04.md)）、System Core は Win32 の `CreateNamedPipeW` でパイプを作って明示する |
| 同じユーザーで動く他のプログラム | **対象外。** 同じユーザーの権限があれば、本体の設定ファイルやメモリも読めるため、パイプだけ守っても効果がない。パイプ名の一覧も取得できるので、名前を変えても防げない |

API キーは System Core だけが持ち、パイプには流さない。

### 3.5 決まっていること

| # | 決めたこと |
|---|---|
| 1 | Pipe A・Pipe B とも System Core が待ち受ける。Unity は起動後に自分から接続する。今の「Unity が待ち受ける」実装は書き直す |
| 2 | 守る範囲は「他のユーザー」と「他の PC」まで。同じユーザーで動く他のプログラムは対象外とし、そのことを本書に明記する |

### 3.6 実装の前に確かめること

- **Unity で1本のパイプを同時に読み書きできるか。** 確認済み（2026-12-04、[記録](records/pipe-duplex-2026-12-04.md)）。Unity（Mono）のクライアントを `PipeOptions.Asynchronous` で開けば、1本で同時に読み書きできる。ブロッキング（`PipeOptions.None`）では詰まるので使わない。また、Mono ではクライアントに `PipeOptions.CurrentUserOnly` を付けると例外になるため、Unity 側には付けず、待ち受け側（System Core）だけに付ける。
- **受信したメッセージは Unity のメインスレッドで処理する。** 受信は別スレッドで行い、届いたメッセージをキューに入れ、`Update` で取り出してキャラクターを動かす。Unity の API はメインスレッド以外から呼べないため。

## 4. 共通の封筒（Envelope）

すべてのメッセージは同じ外枠を持ち、中身は `payload` に入れる。

| フィールド | 型 | 必須 | 意味 |
|---|---|---|---|
| `contractVersion` | 文字列 | ○ | 契約の版。例 `"1.0"`（§3.3） |
| `id` | 文字列 | ○ | メッセージごとに一意の ID（GUID）。重複処理を防ぐ鍵 |
| `kind` | 文字列 | ○ | `request` / `response` / `command` / `event` のどれか |
| `type` | 文字列 | ○ | メッセージの種類（§5）。例 `"dialogue.user_message"` |
| `replyTo` | 文字列 | 応答のみ | 応答の元になった依頼の `id` |
| `correlationId` | 文字列 | 任意 | 1つの会話の往復全体を通して同じ値。ログをまとめて追うため。ユーザーの発言をきっかけにしない通知（家具を動かしたときの `state.changed` など）では省く |
| `source` | 文字列 | ○ | 送信元。`agent` / `system` / `unity` |
| `seq` | 整数 | ○ | パイプ1本の接続ごとの通し番号（§7.1） |
| `sentAt` | 整数 | ○ | 送信時刻（Unix ミリ秒） |
| `payload` | オブジェクト | ○ | 種類ごとの中身。中身がない種類では `{}` |

`kind` の使い分け:

| kind | 意味 | 返事 |
|---|---|---|
| `request` | 相手に処理を頼む | 必ず `response` が1つ返る |
| `response` | `request` への返事 | — |
| `command` | 正本を持つ側に変更を頼む | 結果の `event`（`command.result` / `action.result`）が返る |
| `event` | 起きたことの通知 | 返事はない |

### 4.1 JSON の読み書き

本体（.NET 10）と Unity の両方で **Newtonsoft.Json** を使う。

| 側 | 入れ方 |
|---|---|
| Unity | Unity 公式パッケージ `com.unity.nuget.newtonsoft-json` を Package Manager で追加する |
| 本体・Agent Core | NuGet の `Newtonsoft.Json` を追加する |

採用理由:

- Unity 標準の `JsonUtility` は、`payload` のように種類によって中身が変わる形を読めず、enum を数値で書き、null を扱えない。
- 両側で同じライブラリを使えば、読み書きの振る舞いがそろう。Unity を起動しない .NET の回帰テスト（`tests/RegressionTests`）で、Unity と同じ読み書きを確かめられる。

導入時に、開発用リポジトリの `licenses/THIRD_PARTY.md` へ両パッケージの版とライセンス（MIT）を記録する。

読み書きの決まり:

| 項目 | 決まり |
|---|---|
| フィールド名 | camelCase（例 `correlationId`） |
| 列挙値 | snake_case の文字列（例 `user_override`）。数値では送らない |
| 値がないとき | 送る側はフィールドを省く。受け取る側は、省かれたフィールドと `null` を同じ「指定なし」として扱う |
| 種類ごとの読み方 | 封筒を読んで `type` を確かめ、`payload` をその種類の型に変換する |
| 契約の型の置き場所 | 開発用リポジトリの `unity/Assets/Scripts/Shared/Contract/`（名前空間 `RoomApp.Shared.Contract`）に置き、本体は既存と同じくリンクで取り込む（1つのソースを両側で使う）。Unity で読めるよう、C# 9 の範囲で書く |
| 列挙値の型 | C# の enum ではなく文字列の定数にする（例 `IntentNames.Sit`）。新しいマイナー版で値が増えても読み込みに失敗せず、`unknown_intent` などで答えられるようにするため |
| 両側の一致の確認 | `ContractSelfCheck` が同じ封筒を書き出し、期待する JSON と1バイトずつ比べる。回帰テストと Unity の `Hackathon > Validate Project` の両方で動かす |

## 5. メッセージの種類（ハッカソンの最小セット）


### 5.1 Pipe A: Agent Core ↔ System Core

| type | kind | 向き | payload の主な中身 | 目的 |
|---|---|---|---|---|
| `hello` / `hello.ack` | request / response | Agent → System | `role`、`contractVersion` | 接続確認（§3.3） |
| `session.start` / `session.start.ack` | request / response | System → Agent | `personaId`、`memoryPath`、`conversationId` | 使う人格と、その記憶の保存場所を伝える（§5.4）。`hello` の直後と、人格を切り替えるときに送る |
| `dialogue.user_message` | request | System → Agent | `conversationId`、`text` | ユーザーの発言を渡す |
| `dialogue.reply` | response | Agent → System | `conversationId`、`text`、`emotion`（任意、§5.5） | 応答を会話UIに表示する。ハッカソンでは返事を最後まで受け取ってから一度に表示する |
| `model.generate` | request | Agent → System | `messages[]`（`role`・`text`）、`timeoutMs` | LLM の生成を Model Provider に頼む |
| `model.generate.result` | response | System → Agent | `text` または `error`（§5.6） | 生成結果 |
| `model.cancel` | command | Agent → System | `targetId`（中断する `model.generate` の `id`） | 生成の中断 |
| `action.intent` | command | Agent → System | `decisionId`、`expiresAt`、`intent`（§6） | キャラクターに何をしてほしいか |
| `action.result` | event | System → Agent | `decisionId`、`status`、`reason`、`furnitureId`（任意） | Action Intent の結果（§6.5） |
| `state.snapshot` / `state.changed` | event | System → Agent | §5.3 | Unity の状態の写し（Event Bus が中継） |
| `error` | event | 双方 | `code`、`message`、`relatedId` | 読めないメッセージなどの通知 |

`model.generate` の `messages[].role` は `system` / `user` / `assistant` の3つとし、Gemini 固有の呼び方への変換は Model Provider が行う。Agent Core が Provider ごとの違いを持たないようにするため。

ハッカソンの `dialogue.reply` は、ユーザーの発言への返事としてだけ送る。AI から話しかける（自発的な発話）メッセージは、自主性（Autonomy）を実装するときに `event` として足す。

### 5.2 Pipe B: System Core ↔ Unity

| type | kind | 向き | payload の主な中身 | 目的 |
|---|---|---|---|---|
| `hello` / `hello.ack` | request / response | Unity → System | `role`、`contractVersion` | 接続確認（§3.3） |
| `character.command` | command | System → Unity | `commandId`、`decisionId`、`verb`、`args` | Command Translator が変換した Unity 向け命令 |
| `command.result` | event | Unity → System | `commandId`、`status`、`reason`、`furnitureId`（任意） | 命令の結果 |
| `agent.stopped` | event | System → Unity | なし | Agent Core が止まったことを知らせる。Unity は AI が始めた動作だけを止める（§8） |
| `state.snapshot` | event | Unity → System | §5.3 | 接続直後と要求時に、状態の全体を送る |
| `state.changed` | event | Unity → System | 変わった部分（§5.3） | 着席した、動作が終わった、など |
| `state.request` | request | System → Unity | なし | 状態の全体を送り直してもらう |

既存の笑顔 ON/OFF（1バイトの `ExpressionCommand`）は `character.command`（`verb: "expression.set"`）に置き換えた（2026-12-04）。本体の笑顔ボタンも新しい形で送る。

補足（2026-12-04 の実装で決めたこと）:

- `state.request` には response ではなく、`state.snapshot`（event）を送り直して答える。
- `expression.set` の `args.durationMs` は省いてよい。省くと次の命令まで表情を保つ（本体の笑顔ボタン）。`express` Intent の既定 6 秒（§6.1）は、System Core が `character.command` に変換するときに入れる。
- 体の動作の命令（`action.*`）は、Unity 側をつなぐまで `failed`（`not_possible`）を返す。
- `state.changed` は今はキャラクターの部分だけを送る。家具の移動・削除はまだ送らない（家具の削除を表す形も未定）。→ 版 1.2 で §5.3 の送り方に決めた。

### 5.3 状態（state）の中身

ハッカソンでは、キャラクターが反応を決めるのに必要な分だけを送る。

| 項目 | 例 | 正本 |
|---|---|---|
| `character.action` | `idle` / `walking` / `sitting` / `working` / `gesturing`（ジェスチャー中、版 1.1 から） | Unity |
| `character.expression` | `neutral` / `happy` / `angry` / `sad` / `relaxed` / `surprised`（§6.1） | Unity |
| `character.seatFurnitureId` | 座っている家具の ID（なければ null） | Unity |
| `character.controlledBy` | `agent` / `user` / `none`。今の動作を始めたのが AI かユーザーか（§8） | Unity |
| `room.id` | 表示中の部屋 | Unity |
| `room.editingFurniture` | `true` / `false`。ユーザーが家具をドラッグしている間だけ `true`（版 1.2 から。§6.4-4） | Unity |
| `furniture[]` | `furnitureId`・`capabilities`・`occupied` | Unity |
| `character.modelId` | 表示中の 3D モデルの ID。人格の切り替えに使う（§5.4） | Unity |

`capabilities` は、その家具でできることの一覧である。1つの家具が複数を持てる。

| 値 | 意味 | 今の Unity での判定 |
|---|---|---|
| `seat` | 座れる | `FurnitureSeat` を持つ |
| `status_display` | 作業の状態を表示する | `FurnitureFunction.StatusDisplay` |

値を足すときは契約のマイナー版を上げる。家具に機能を持たせる仕組み（Smart Object）を広げるときは、この一覧を出発点にする。

送り方の決まり:

- `state.changed` は、変わった部分のまとまりを丸ごと送る（`character` 全体、または変わった家具1つ分）。差分の記法（JSON Patch など）は使わない。
- 送るのは区切りのよい時点だけにする。家具のドラッグ中は毎フレーム送らず、置き終わった時点で1回送る。
- 家具のドラッグを始めたときと終えたときに、`room` を `state.changed` で送る（`editingFurniture` が変わるため）。
- 家具の `occupied` が変わったら（キャラクターが座った・立った）、その家具1つ分を `state.changed` で送る。
- 家具を足した・消した・部屋を切り替えたときは、`state.snapshot`（全体）を送り直す。`state.changed` には「消した」を表す形がないため。受け取った側は写しを丸ごと置き換える。
- 各まとまりには観測時刻を付け、Agent Core はそれで情報の古さを判断する。

### 5.4 会話履歴と人格

| 役割 | 担当 |
|---|---|
| 記憶（会話履歴を含む）の中身を書く・読む | Agent Core だけ。発言と返事の1往復ごとに、ファイルへ原子的に保存する |
| 記憶の保存場所を決めて管理する | System Core。人格ごとに保存場所を決め、`session.start` で Agent Core に渡す |
| どの人格を使うかを決める | System Core。3D モデルごとに人格を用意し、モデルと人格の対応は本体の設定に持つ |
| 会話UIに表示する履歴 | System Core が表示用の写しを持つ。正本ではない |

`session.start` の流れ:

1. Agent Core が接続して `hello` を交わした直後に、System Core が `session.start`（`personaId`・`memoryPath`・`conversationId`）を送る。
2. Agent Core は指定された人格の記憶を `memoryPath` から読み込み、`session.start.ack` を返す。`ack` が返るまで、System Core は発言を送らない。
3. 人格を切り替えるとき（3D モデルの変更など）は、System Core がもう一度 `session.start` を送る。Agent Core は今の人格の記憶を保存し終えてから、新しい人格の記憶に切り替える。

Agent Core は `memoryPath` の中にだけ書き込み、その外のファイルは触らない。

保存の形:

```text
%LOCALAPPDATA%\HackathonRoom\
├── settings.json                  … 本体の設定。「モデル ID → 人格 ID」の対応を含む
└── personas\
    └── <personaId>\               … memoryPath。人格ごとに1つ
        ├── persona.json           … 人格の定義（名前、自然言語の人格、数値特性、版）
        └── conversations.json     … 会話履歴。発言の id と返事を組で保存する（§7.2）
```

- 人格の初期値（`persona.json`）は開発用リポジトリに同梱し、フォルダーがないときに System Core がコピーする。人格の文章はチームで書く。
- `conversations.json` は既存の `AtomicFile` と同じ方法（一時ファイルに書いてから置き換える）で保存する。
- 人格の切り替えは、Unity が `state.changed` で `character.modelId` の変化を知らせ、System Core が対応する人格で `session.start` を送ることで行う。Unity でモデルを切り替える仕組みは、ハッカソンで新しく作る。
- 本体の設定（`settings.json`）の書き方（2026-12-05 決定。メッセージの形は変わらないので契約の版は上げない）:
  - `personaId`: 対応表にないモデルのときに使う人格。省くと `mogana`。
  - `modelPersonas`: 「モデル ID → 人格 ID」の対応表（例 `{ "sendagaya-shino": "mogana" }`）。
  - 本体には既定の対応表を持つ: `mogana` → `mogana`、`sendagaya-shino` → `shino`。`modelPersonas` に同じモデル ID があれば、そちらを使う。
  - 使う人格は「`modelPersonas[modelId]` → 既定の対応表 → `personaId` → `mogana`」の順で決める。Unity に接続する前と、接続していない間は、今の人格のままにする。
- 返事を待っている発言があるときは、返事（または失敗）が出てから `session.start` を送る。切り替えの途中（`session.start.ack` が返るまで）に会話UIから送られた発言は、ack の後に送る。

### 5.5 感情（`emotion`）の値

`dialogue.reply` の `emotion` は、表情（§6.1）とは別に、AI処理の感情モデル（感情の成分ごとの強さと、より長く続く気分）に合わせて定義する。表情は「顔に何を出すか」、感情は「Agent Core の内部状態の写し」であり、役割が違うため。

```json
"emotion": {
  "components": { "joy": 0.7, "sadness": 0.0, "anger": 0.0, "surprise": 0.2, "curiosity": 0.4, "boredom": 0.0 },
  "dominant": "joy",
  "mood": { "valence": 0.4, "arousal": 0.5 }
}
```

| フィールド | 範囲 | 意味 |
|---|---|---|
| `components` | 各 0〜1 | 感情の成分ごとの強さ。ハッカソンでは上の6成分とする。成分を足すときは契約のマイナー版を上げる |
| `dominant` | 成分名のどれか | 最も強い成分。会話UIのアイコンなどに使う |
| `mood.valence` | −1〜1 | 気分の快・不快 |
| `mood.arousal` | 0〜1 | 気分の高ぶり |

感情から表情を決めるのは Agent Core（Decision）であり、決めた表情は `express` の Action Intent として別に送る。System Core と Unity は `emotion` から表情を決めない。Agent Core が持つ対応表の初期案は次のとおりで、実装後に調整する。

| `dominant` | 表情 |
|---|---|
| `joy` | `happy` |
| `sadness` | `sad` |
| `anger` | `angry` |
| `surprise` | `surprised` |
| `curiosity` | `happy`（弱い場合は `neutral`） |
| `boredom` | `relaxed` |

### 5.6 LLM のエラーの分類

`model.generate.result` の `error.code` は、接続先（Gemini など）に依らない次の8種類とする。

| code | 意味 | 会話UIでの扱い（案） |
|---|---|---|
| `auth_failed` | API キーがない・無効 | 設定画面へ案内する |
| `quota_exceeded` | 利用枠・料金の上限に達した | 時間をおくよう表示する |
| `rate_limited` | 短時間に呼びすぎた | 少し待って再送できるようにする |
| `blocked_by_safety` | 接続先の安全フィルターで止められた | 言い換えを促す |
| `timeout` | `timeoutMs` 以内に返事がない | 再送できるようにする |
| `network` | 接続先に届かない | 接続を確かめるよう表示する |
| `cancelled` | `model.cancel` で中断した | 表示しない |
| `provider_error` | 上のどれでもない接続先側の失敗 | 再送できるようにする |

Gemini の実際のエラーからこの8種類への対応表は、Gemini API の利用条件とエラー仕様を一次資料で確かめてから Model Provider に作る（まだ確かめていない）。`error` には `code` のほかに、ログ用の `providerCode`（接続先の元のコード）と `message` を入れる。

## 6. Action Intent の語彙

Agent Core は Unity の命令を知らない。出すのは意味だけを表す Intent で、System Core の Permission Manager が許可した後、Integration Layer の Command Translator（System Core のプロセス内で動く）が Unity 向けの `character.command` に変換する。


### 6.1 語彙の一覧（ハッカソン）

| Intent | 引数 | Unity 側の命令（verb） | 既存実装との対応 |
|---|---|---|---|
| `express` | `expression`: `neutral` / `happy` / `angry` / `sad` / `relaxed` / `surprised`。`durationMs`（任意、既定 6000） | `expression.set` | 既存の `TrySetSmile` は `happy` だけを切り替える。VRM 1.0 の標準表情（どのモデルにもある5種）に広げる |
| `idle` | なし | `action.idle` | 既存の `TrySetAction(Idle)`。座っていれば立ち上がってから待機する |
| `sit` | `furnitureId`（任意） | `action.sit_at` | 既存の椅子への移動・着席（`TryStartChairAction`、着席動作）。外部から呼べる入口を追加する |
| `work` | `furnitureId`（任意） | `action.work_at` | 既存の着席→約5秒作業→StatusDisplay を `Done` にして立つ（`Working`）。StatusDisplay は椅子に最も近いものを Unity が選ぶ（既存のキー `6` と同じ） |
| `gesture`（版 1.1 から） | `gestureName`: `wave`（手を振る） / `nod`（うなずく）。Intent の `name` は `gesture` なので、引数は別の名前にする | `action.gesture`（`args.name` に `gestureName` の値） | Animator の `Gesture_<Name>` ステート（`wave` → `Gesture_Wave`）。どのステートを再生するかは Unity の対応表で決める |

Agent Core に出させない動作:

- `Walking`・`Sitting`・`Working` をその場で再生する命令（キー `2`〜`4` の確認用動作）。椅子がない場所で座る姿勢になり、不自然になるため。
- 目的地を指定した移動（`walk_to`）。既存実装に椅子以外への移動がないため、ハッカソンでは作らない。

`gesture` は、立って待機しているとき（`character.action` が `idle`）だけ実行する。歩いている・座っている・座る/立つの途中なら、Unity が `failed`（`not_possible`）を返す。終わったら待機に戻る。`gestureName` の語彙を増やすときは、この表と、Permission Manager・Unity の対応表を更新し、契約のマイナー版を上げる。Agent Core は Unity のアニメーション名（`Gesture_*`）を持たない。

### 6.2 各 Intent の終わり方

| Intent | `completed` を返す時点 | その後の状態 |
|---|---|---|
| `express` | 表情を設定した時点 | `durationMs` が過ぎたら、Unity が自動で `neutral` に戻し、`state.changed` を送る。同じ表情を続けたいときは Agent Core が送り直す |
| `idle` | 待機になった時点（座っていれば立ち終わった時点） | 待機を続ける |
| `sit` | 座り終わった時点 | 次の命令が来るか、椅子が動かされるまで座り続ける（既存の動作） |
| `work` | 約5秒の作業が終わり、StatusDisplay を `Done` にした時点 | 立ち上がって待機に戻る（既存の動作） |
| `gesture` | ジェスチャーが終わり、待機に戻った時点 | 待機を続ける |

`express` は表情だけを変え、体の動作（`idle`・`sit`・`work`・`gesture`）とは同時に行える。体の動作どうしは同時に行えず、新しい Intent が来たら前の動作を `cancelled`（理由 `superseded`）で終える。

### 6.3 主な決まりと理由

| # | 決めたこと | 理由 |
|---|---|---|
| 1 | 表情は VRM 1.0 の標準5種＋`neutral` を扱う | どのモデルにもあり、既存のコードを少し変えるだけで使える。感情を出し分けるデモができる |
| 2 | 表情は `durationMs`（既定 6 秒）が過ぎたら Unity が `neutral` に戻す | Agent Core が止まっても、表情が固まったままにならない |
| 3 | `sit` / `work` で `furnitureId` を省いたとき、椅子は Unity が選ぶ。通れる中で最も近い、空いた椅子を選び、選んだ `furnitureId` を結果で返す | 状態の正本と経路探索を持つのは Unity だけで、System Core の写しでは「通れるか」が分からないため |
| 4 | ユーザーの操作を AI より優先する。AI の動作中にユーザーがキー `1`〜`6`・`Esc`・家具のドラッグでキャラクターを動かしたら、AI の動作を中断し `cancelled`（理由 `user_override`）で知らせる | ユーザーの操作がすぐに上書きされると、壊れているように見えるため |

### 6.4 許可確認（Permission Manager）

ハッカソンでは次だけを確認する。

1. `expiresAt` を過ぎていないか（既定は発行から 10 秒）。過ぎていれば `expired` で拒否。
2. §6.1 の表にある Intent で、引数の値が正しいか（表情の名前など）。違えば `unknown_intent` で拒否。
3. `furnitureId` を指定した場合、状態の写しにその家具があり、座れる家具（`capabilities` に `seat`）か。違えば `not_possible` で拒否。省いた場合はこの確認をせず、Unity に任せる（§6.3-3）。
4. ユーザーが家具を編集中（ドラッグ中）でないか。状態の写しの `room.editingFurniture` が `true` なら、体の動作（`idle`・`sit`・`work`・`gesture`）を `busy` で拒否する。`express` は家具に関係しないので拒否しない。

System Core の確認を通っても、Unity で実行できないことがある（経路が塞がれている、椅子が使用中など）。そのときは Unity が `failed` で返す。

### 6.5 結果の状態（`status`）

1つの Intent に対して、まず `accepted` か `rejected` が返り、`accepted` の後に `completed` / `cancelled` / `failed` のどれか1つが返る。

| status | 意味 | 主な `reason` |
|---|---|---|
| `accepted` | 許可され、Unity が動作を始めた。`sit` / `work` では選んだ `furnitureId` を含む | — |
| `rejected` | System Core が許可しなかった | `expired` / `unknown_intent` / `not_possible` / `busy` |
| `completed` | 動作が終わった（§6.2） | — |
| `cancelled` | 途中で止めた | `user_override`（§6.3-4） / `superseded`（新しい Intent が来た） / `layout_changed`（椅子が動かされた） |
| `failed` | Unity で実行できなかった | `not_possible`（指定の家具がない、立って待機していないときの `gesture`、対応するステートがないなど） / `no_path`（経路がない） / `no_free_seat`（空いた椅子がない） / `unity_unavailable`（Unity に接続していない） |

## 7. ID・重複・期限・再送の決まり


### 7.1 基本

- 受信側は、処理済みの `id` を直近 10 分または 1,000 件まで覚え、同じ `id` は2回目以降を処理しない（`response` だけ前回と同じものを返す）。
- `action.intent` は `decisionId` でも重複を防ぐ。同じ `decisionId` の Intent は1回しか実行しない。
- 送信側は、パイプ1本の接続ごとに 1 から始まる通し番号 `seq` を封筒に付ける。受信側は、`state.snapshot` より前の番号の `state.changed` を捨てる。
- 時刻はすべて同じ PC の時計（Unix ミリ秒）で比べる。
- `request` の待ち時間の既定値: `hello` 5 秒、`session.start` 10 秒、`dialogue.user_message` 60 秒、`model.generate` は `timeoutMs`（既定 30 秒）。`action.intent` は `completed` などの終わりの結果まで待ち続けず、`accepted` / `rejected` を 5 秒待つ。過ぎたら依頼側はタイムアウトとして扱う。

### 7.2 発言の再送

Pipe A が切れたとき、返事を待っていた発言（`dialogue.user_message`）は、再接続後に System Core が1回だけ自動で再送する。

| 手順 | 担当 | 内容 |
|---|---|---|
| 1 | System Core | 返事を待っている発言を、`conversationId` ごとに `id`・本文・送信時刻で覚えておく |
| 2 | System Core | 再接続して `session.start.ack` を受け取ったら、待っていた発言を**同じ `id` のまま**1回だけ送り直す |
| 3 | Agent Core | 記憶ファイルに発言の `id` と返事を一緒に保存しておく。再送された `id` の返事がすでにあれば、LLM を呼ばずに保存した返事を返す。なければ通常どおり処理する |
| 4 | System Core | 返事を確かめてから表示する（下の表）。再送しても返事が来なければ失敗とし、会話UIは入力した文字を残して手動で送り直せるようにする |

System Core が返事を表示する前に確かめること:

| 確認 | 合わないとき |
|---|---|
| `replyTo` が、返事を待っている発言の `id` か | 捨ててログに残す（すでに返事を受け取った発言への2つ目の返事など） |
| `conversationId` が、その発言の `conversationId` と同じか | 捨ててログに残す |
| `text` が空でないか | 失敗として扱う |

1つの発言に表示する返事は、最初に確かめを通った1つだけとする。

`action.intent` と `model.generate` は再送しない。`action.intent` はすぐに期限切れになり、`model.generate` は依頼した Agent Core が落ちていれば受け取る相手がいないため。

## 8. 切断と再接続


| 起きたこと | 振る舞い |
|---|---|
| Agent Core が落ちた | 会話UIに「AI が停止しています。再起動中…」を表示し、入力欄の文字は残す。System Core は処理中の `model.generate` を中断し、Unity に `agent.stopped` を送る。Agent Runtime が 1 秒・2 秒・4 秒…の間隔で再起動する |
| `agent.stopped` を受けた Unity | `character.controlledBy` が `agent` のときだけ、動作を止めて待機に戻し、表情を `neutral` に戻す。ユーザーが始めた動作（`user`）はそのまま続ける |
| Agent Core が落ち続ける | 2 分間に 5 回落ちたら再起動を止め、「AI を起動できません」と、手動の再起動ボタン、ログの場所を表示する |
| Agent Core が再接続した | `hello` → `session.start` の後、System Core が状態の写し（`state.snapshot`）を送り、§7.2 の再送を行う |
| System Core（本体）が終了・停止した | Agent Core は Pipe A が切れたら自分も終了する（残ったままにしない）。Unity は接続し直しを続ける（§3.1）。本体が起動した Unity は、既存どおり本体が終了させる |
| Unity が落ちた・未起動 | Action Intent は `failed`（`unity_unavailable`）で返す。会話そのものは続けられる（Unity を起動しなくても会話できることを求めているため） |
| Unity が接続し直した | `hello` の後に Unity が `state.snapshot` を送り直し、System Core と Agent Core の写しを置き換える |
| 版が合わない | §3.3 のとおり接続を切り、版の不一致を表示する |

## 9. 開発用の1プロセス起動

契約の送受信を `IMessageChannel`（送る・受け取る・切断を知らせる）というインターフェースにまとめ、実装を2つ用意する。

| 実装 | 使う場面 |
|---|---|
| `NamedPipeChannel` | 通常の起動 |
| `InMemoryChannel` | Agent Core を WPF の中で動かす開発・テスト用。同じ JSON を作って渡すことで、パイプを使わずに同じ契約を試す |

起動方法は設定（例: 環境変数 `HACKATHON_AGENT_INPROCESS=1`）で切り替える。

## 10. JSON の例

チームへの説明用に、会話1往復の実際の形を示す。

ユーザーの発言（System → Agent）:

```json
{
  "contractVersion": "1.0",
  "id": "7f1c…",
  "kind": "request",
  "type": "dialogue.user_message",
  "correlationId": "c-001",
  "source": "system",
  "seq": 12,
  "sentAt": 1796371200000,
  "payload": { "conversationId": "main", "text": "今日はちょっと疲れた" }
}
```

キャラクターへの依頼（Agent → System）:

```json
{
  "contractVersion": "1.0",
  "id": "a93e…",
  "kind": "command",
  "type": "action.intent",
  "correlationId": "c-001",
  "source": "agent",
  "seq": 13,
  "sentAt": 1796371203500,
  "payload": {
    "decisionId": "d-001",
    "expiresAt": 1796371213500,
    "intent": { "name": "sit", "furnitureId": null }
  }
}
```

Unity への命令（System → Unity。Command Translator が変換した後）:

```json
{
  "contractVersion": "1.0",
  "id": "b210…",
  "kind": "command",
  "type": "character.command",
  "correlationId": "c-001",
  "source": "system",
  "seq": 40,
  "sentAt": 1796371203520,
  "payload": {
    "commandId": "b210…",
    "decisionId": "d-001",
    "verb": "action.sit_at",
    "args": { "furnitureId": null }
  }
}
```

`furnitureId: null` のまま Unity へ送り、Unity が通れる中で最も近い空いた椅子を選ぶ（§6.3-3）。選んだ椅子は結果で返る。

Unity からの結果（Unity → System。System Core が `action.result` に変えて Agent Core へ送る）:

```json
{
  "contractVersion": "1.0",
  "id": "c402…",
  "kind": "event",
  "type": "command.result",
  "correlationId": "c-001",
  "source": "unity",
  "seq": 41,
  "sentAt": 1796371203600,
  "payload": { "commandId": "b210…", "status": "accepted", "reason": null, "furnitureId": "chair-01" }
}
```

## 11. ハッカソンで後回しにするもの

- 応答の逐次表示（ストリーミング）。`dialogue.reply` の一括表示から始める。
- 記憶・人格の閲覧・訂正・削除のメッセージ。
- 定期的な生存確認（ping）。パイプの切断検知で代える。
- 音声。

## 12. まだ確かめていないこと

| 内容 | いつ |
|---|---|
| Gemini のエラーと §5.6 の8種類の対応 | Gemini API の利用条件とエラー仕様を確かめてから |
| デモで使う 3D モデルと人格の組、人格の文章を書く担当 | 役割分担を決めるとき |

## 13. 実装の順

1. Newtonsoft.Json の導入と、開発用リポジトリの `licenses/THIRD_PARTY.md` の更新
2. 共通の型とフレーミング（§3.2・§4）
3. Unity での同時読み書きの試作（§3.6）
4. Pipe B。今の笑顔ボタンを新しい形式に移して動作を確認する
5. Pipe A と `InMemoryChannel`（§9）
6. Gemini への接続
