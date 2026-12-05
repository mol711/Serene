# ジェスチャーと表情の差し替えガイド（3D 担当向け）

更新日: 2026-12-05

このページは、**プログラムのコードを触らずに**、Unity の画面だけでキャラクターのジェスチャー（手を振る・うなずく）と表情を差し替えるための手順です。

## 触るファイルの場所（Unity の Project ウィンドウ）

| ファイル | 役割 |
|---|---|
| `Assets/Animator/ShinoAnimator.controller` | キャラクターの動作ステート（`Gesture_Wave`・`Gesture_Nod`） |
| `Assets/Resources/Serene/GestureTable.asset` | AI のジェスチャー名（`wave`・`nod`）と Animator ステート名の対応表 |
| `Assets/Resources/Serene/ExpressionMap.asset` | AI の表情名（6 種類）と VRM Expression（種類と強さ）の対応表 |

> **メモ**: `GestureTable.asset` と `ExpressionMap.asset` は、プロジェクトに初期配置されています。見当たらない場合は、Unity 上部のメニューから **`Serene > Create Gesture Placeholders`** を実行してください（すでにあるステートやファイルは上書きされません）。

---

## 1. ジェスチャーを差し替える

今入っている `Gesture_Wave`（手を振る）と `Gesture_Nod`（うなずく）には仮のアニメーションが入っています。作ったアニメーションクリップへ差し替える手順は次のとおりです。

1. Unity の Project ウィンドウで `Assets/Animator/ShinoAnimator.controller` をダブルクリックし、**Animator** ウィンドウを開きます。
2. 左の **Layers** で **Base Layer** を選び、グラフの中の **`Gesture_Wave`**（または **`Gesture_Nod`**）をクリックします。
3. 右の **Inspector** ウィンドウにある **Motion** の欄に、作った Humanoid アニメーションクリップ（`.anim` など）をドラッグ＆ドロップして入れ替えます。
   - クリップは **Loop Time を OFF** にしてください（1 回再生して待機 `Idle` へ戻る設定になっています）。
   - `Gesture_Wave` → `Idle` の矢印（遷移）はそのまま残してください。
4. `Ctrl + S` で保存します。

### 新しいジェスチャーを増やしたいとき

たとえば「お辞儀（`bow`）」のように、`wave`・`nod` 以外の新しいジェスチャーを AI の会話から出したいときは、**システム担当にジェスチャーの名前を伝えてください**。

- AI と Unity の通信の決まり（メッセージ契約）に新しい名前を足す必要があるためです。
- Animator 側に `Gesture_Bow` のような `Gesture_` で始まるステート（＋ `Idle` への戻り遷移）を先に作っておけば、契約を足す前でも Play 中のキー `7` で動きを確認できます。

---

## 2. 表情を差し替える（`ExpressionMap.asset`）

AI からは次の 6 種類の表情名が届きます。

- `neutral`（通常・無表情）
- `happy`（うれしい・笑顔）
- `angry`（怒り）
- `sad`（悲しい）
- `relaxed`（リラックス・穏やか）
- `surprised`（驚き）

どの表情名が来たときに、モデルのどの VRM Expression をどの強さで出すかは **`ExpressionMap.asset`** で自由に決められます。

### 編集の手順

1. Unity の Project ウィンドウで `Assets/Resources/Serene/ExpressionMap.asset` をクリックし、**Inspector** ウィンドウを開きます。
2. **Entries** を展開し、変えたい表情名（例: `happy`）の行を開きます。
3. **Bindings** の中で、出したい Expression を設定します（1 つの表情に複数組み合わせることもできます）。
   - **Preset**: VRM の標準プリセット（`happy`・`angry`・`sad`・`relaxed`・`surprised`・`blink` など）から選びます。
   - **Custom Name**: **表情エディターで作った独自の Expression を使う場所**です。
     1. **Preset** を **`custom`** に変えます。
     2. **Custom Name** に、モデルに入っている独自の Expression の名前を正確に書きます（大文字・小文字も区別されます）。
   - **Weight**: 表情の強さを `0`〜`1` のスライダーで調整します。
4. `neutral` は通常、**Bindings を空（0 件）** のままにしておきます（すべての表情が 0 に戻ります）。
5. `Ctrl + S` で保存します。

> **注意**:
> - 6 つの表情名（`neutral`・`happy`・`angry`・`sad`・`relaxed`・`surprised`）の行自体は消さないでください。
> - **Custom Name** に、現在のモデルには存在しない名前を書いた場合でもアプリは止まりません（Console に警告が 1 回だけ出て、その行はスキップされます）。

---

## 3. 差し替えたあとの確認手順

編集して保存したら、次の順番で確認します。

1. **構成チェック（`Serene > Validate Project`）**
   - Play を止めた状態で、Unity 上部のメニューから **`Serene > Validate Project`** を実行します。
   - Console ウィンドウに **`SERENE_VALIDATION_OK`** と出れば設定ミスはありません。赤色のエラーが出た場合は、メッセージに書かれたステート名や表情名を確認してください。
2. **ジェスチャーの確認（Play 中のキー `7`）**
   - Unity で **Play** を押し、Game ビューをクリックしてから **`E`** キーで編集モードに入ります。
   - キャラクターが立って待機している状態で **`7`** キーを押すと、`Gesture_` で始まるステートが順番に再生され、終わると待機（`Idle`）に戻ります。
   - 既存のキー `1`〜`6`・家具編集・笑顔ボタンがそのまま動くこともあわせて確認できます。
3. **表情と会話の確認（Serene 本体）**
   - Unity を Play したまま Serene 本体を起動し、会話画面から「手を振って」「うなずいて」や普段のあいさつを送ります。
   - 返事に合わせて差し替えたジェスチャーや表情が出ること、表情が数秒後に通常（`neutral`）へ戻ることを目で確認します。
