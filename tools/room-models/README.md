# room-models: 部屋と家具の 3D モデルを作るスクリプト

Blender をバックグラウンドで動かし、寸法表（`spec.py`）から家具の GLB を作ります。寸法を変えたいときは `spec.py` の数値を直して作り直します。書き出した GLB を手で直すことはしません。

## 使い方（PowerShell、リポジトリのルートで実行）

```powershell
& "C:\Program Files\Blender Foundation\Blender 5.2\blender.exe" -b --factory-startup -P tools/room-models/build.py -- --only chair --out artifacts/room-models --preview
```

```powershell
python tools/room-models/check_glb.py artifacts/room-models/chair.glb
```

`artifacts/` は Git に入りません。試作はそこに出し、確定したら `unity/Assets/3Dmodels/Team/Room/` に置きます。

| できるファイル | 内容 |
|---|---|
| `<item>.glb` | Unity に取り込むモデル（材質込みの GLB 1 つ） |
| `<item>.blend` | Blender で開いて確認・手直しするためのファイル |
| `<item>.json` | 大きさ（cm）と三角形の数 |
| `<item>-preview.png` | `--preview` を付けたときの、正面斜めからの画像 |

## 決まり

| 項目 | 決まり |
|---|---|
| 単位 | `spec.py` は cm。Blender は m |
| 正面 | Blender の −Y。Unity では −Z（`FurnitureSeat` の「座るときに向く方向」の初期値と同じ） |
| 原点 | 足元の中央。`build.py` が自動で合わせる |
| 色 | `spec.py` の `PALETTE`。木目などの画像の質感は後から足す |

`check_glb.py` は、UniGLTF が実行時の取り込みで glTF の +Z を Unity の −Z に反転する（`ImporterContextSettings` の初期値 `Axes.Z`）前提で、Unity での大きさ・原点・正面の向きを表示します。

## ファイル

| ファイル | 役割 |
|---|---|
| `build.py` | 入口。家具ごとに作って書き出す |
| `roomlib.py` | 共通の部品（箱、ろくろ形、曲がった板、結合、原点合わせ、書き出し） |
| `spec.py` | 寸法と色（仮採用の値） |
| `items/<item>.py` | 家具ごとの形。`build()` がオブジェクトの一覧を返す |
| `check_glb.py` | Blender なしで GLB の大きさと向きを確かめる |
| `compose.py` | 作った GLB を配置図どおりに部屋へ置き、確認用の画像を作る |
| `desk_props.py` | Unity の `RoomDesk.glb` を直接直す。机の上の本の貼り方（背表紙をカメラ側、表紙を上）と紙の位置（机の中央）。再生成した机には再実行する |
| `clock_finish.py` | Unity の `RoomClock.glb` を直接直す。振り子に専用の落ち着いた真鍮を付け、前のガラスを薄くする（空の映り込みで白く見えたため）。再生成した時計には再実行する |

家具を足すときは `items/` にファイルを作り、`build.py` の `ITEMS` に名前を足します。

## 現状（2026-12-13）

| 家具 | 大きさ（W × D × H cm） | 三角形 | 別の部品（GLB 内のオブジェクト） | 状態 |
|---|---|---|---|---|
| 椅子 `chair` | 45 × 45 × 85 | 1,912 | `Chair` | 仮作成済み |
| 作業机 `desk` | 111 × 56 × 108（取っ手と脚の張り出し、羽ペンを含む） | 6,596 | `Desk`、`Desk_DrawerLeft` / `Right`、`Desk_Accessories`（上の棚を付けたときは `Desk_SmallDrawer*`（8 つ）と `Desk_HutchDoor` も） | 仮作成済み。2026-12-13 にデザイン担当のスケッチに合わせ、上の棚を外した（`spec.py` の `DESK["hutch"]`）。机の上は、座る人に向けて開いたノートPC、インク壺に立てた羽ペン、紙、ペン立て、小箱 |
| 本棚 `bookshelf` | 190 × 40 × 240 | 6,108 | `Bookshelf`、`Bookshelf_Books` | 仮作成済み。本の並びは乱数（シード固定）で毎回同じ。左から 3 列目の下から 3・4 段目を 1 つの空いた区画にし、蓄音機を置く（`spec.py` の `BOOKSHELF["display"]`） |
| 部屋の外枠 `room` | 内寸 500 × 300 × 270（壁の厚み 12 を含めると 524 × 324） | 3,156 | `Room_Floor`、`Room_Wall_Window` / `Door` / `Left` / `Right`、`Room_Ceiling` | 仮作成済み。窓とドアの開口に、下の窓・ドアをはめる。2026-12-13 から窓の開口は右の壁（z 115〜230）。`Room_Wall_Window` は名前を残したが、窓のない奥の壁 |
| 窓 `window` | 115 × 13 × 180 | 2,056 | `Window_Frame`、`Window_LeafLeft` / `Right`（動く） | 仮作成済み（2026-12-11）。両開きで、部屋の内側へ開く |
| ドア `door` | 144 × 124 × 234（外の短い廊下を含む） | 2,084 | `Door_Frame`、`Door_Leaf`（動く）、`Door_Outside` | 仮作成済み（2026-12-11）。外開き。開けたときに何もない空間が見えないよう、外に短い廊下を付けた |
| カーテン `curtain` | 194 × 17 × 257 | 1,788 | `Curtain_Rail`、`Curtain_Left` / `Right`（動く） | 仮作成済み（2026-12-11）。閉じた形で作り、開けるときは外側の端へ縮める |
| ナイトテーブル `nightstand` | 45 × 41 × 60 | 1,416 | `Nightstand`、`Nightstand_Drawer0` / `1` / `2`（動く） | 仮作成済み（2026-12-11）。引き出しは箱付きで、本体の開口から引き出せる |
| ドレッサー `dresser` | 100 × 46 × 80 | 1,568 | `Dresser`、`Dresser_DoorLeft` / `Right`（動く） | 仮作成済み（2026-12-11）。両開きの扉、中に棚 1 枚 |
| ベッド `bed` | 100 × 200 × 110 | 5,336 | `Bed`（枠とマットレス）、`Bed_Duvet`、`Bed_Pillow` | 仮作成済み（2026-12-11）。−X の長い辺に座れる（`FurnitureSeat`。2026-12-13 に +X から変更。左の壁ぎわに頭をカメラ側へ向けて置くと、−X が部屋の側になる） |
| 振り子時計 `clock` | 40 × 19 × 80 | 1,636 | `Clock`、`Clock_HourHand` / `Clock_MinuteHand` / `Clock_Pendulum`（動く） | 仮作成済み（2026-12-11）。壁掛け。文字盤は目盛りだけ（数字や文字はない） |
| 絵画 `painting` | 60 × 7 × 50 | 1,700 | `Painting` | 仮作成済み（2026-12-11）。絵は図形で作った仮の夜景（設定画の絵は、利用条件を確かめてから貼る） |
| ラグ `rug` | 240 × 160 × 1 | 212 | `Rug` | 仮作成済み（2026-12-11）。模様は図形で作った仮のもの |
| 花瓶 `vase` | 26 × 20 × 66（花を含む） | 2,728 | `Vase` | 仮作成済み（2026-12-11）。ホーローの水差し。2026-12-13 に、茎・葉・丸い花の簡単な花を足した（Tripo の花束が決まるまでの代わり）。壁の棚に 60% の大きさで載せる |
| 蓄音機 `gramophone` | 33 × 30 × 53 | 2,276 | `Gramophone` | 仮作成済み（2026-12-13）。スケッチの「レコードプレイヤー」。本棚の Prefab に載せる（本棚と一緒に動く） |
| 壁の棚 `wall_shelf` | 93 × 24 × 130 | 1,228 | `WallShelf` | 仮作成済み（2026-12-13）。左の壁の腰板の上に掛ける。3 段。いちばん下に花瓶、上の段に本と小箱 |
| 吊り照明 `ceiling_lamp` | 75 × 67 × 75 | 1,332 | `CeilingLamp` | 仮作成済み（2026-12-13）。天井から下げた 3 灯のランタン。原点は天井に付く面の中央で、下へ伸びる（`KEEP_ORIGIN`）。光は Unity の点光源 |
| ほかの家具 | | | | 未着手。寸法は `spec.py` にある |

## 動く部品

動く部品は、GLB の中で別のオブジェクトにし、原点を回る軸や縮む先の端に置きます（`roomlib.set_pivot`）。Unity では `RoomModelPrefabs` が、部品の名前ごとに `FurnitureMovingPart`（開く・閉じる）を付けます。

| 部品 | 原点 | Unity での動き |
|---|---|---|
| `Window_LeafLeft` / `Right` | 外側の縦の辺（部屋側の面） | 縦の軸で 90° 回り、部屋の内側へ開く |
| `Door_Leaf` | 右の縦の辺（部屋から見て。外側の面） | 縦の軸で 90° 回り、外へ開く |
| `Curtain_Left` / `Right` | 外側の端 | 横方向に縮める（開けると幅 28%。窓の端まで） |
| `Desk_HutchDoor` | 左の縦の辺（前の面） | 縦の軸で 100° 回る（上の棚を付けた机だけ） |
| `Nightstand_Drawer0`〜`2` | （動かさない） | 前（−Z）へ 22 cm 滑る |
| `Dresser_DoorLeft` / `Right` | 外側の縦の辺（前の面） | 縦の軸で 100° 回り、前へ開く |
| `Clock_HourHand` / `Clock_MinuteHand` | 文字盤の中心 | `FurnitureClock` が、パソコンの時刻に合わせて回す（12 時の向きで作ってある） |
| `Clock_Pendulum` | 吊り下げる点 | `FurnitureClock` が、左右に ±7°、周期 1 秒で振る |

- 机の引き出しは、まだ前板だけなので動かしていません（引き出しの箱と、本体の開口が要る）。ナイトテーブルの作り方（`roomlib.drawer` と `carcass_with_openings`）で作り直せます。
- `check_glb.py` は、部品の原点（ノードの移動）を足して大きさを計算します。回転や拡大縮小をしたノードがあれば知らせます（生成スクリプトは使わない）。

- 部屋の原点は床の表面の中央です（`KEEP_ORIGIN`）。窓の壁が Unity の +Z 側、ドアの壁が −Z 側になります。
- 窓・ドア・カーテンの原点は、開口（カーテンは窓）の中央の下端の、壁の内側の面です（`KEEP_ORIGIN`）。Unity の `RoomShell` Prefab が、部屋の外枠とこの 3 つ、時計・絵画・ラグ・壁の棚・吊り照明を配置どおりに組み合わせます（`RoomModelPrefabs.ShellParts`）。花瓶は壁の棚の Prefab に、蓄音機は本棚の Prefab に載せてあります。
- `compose.py` を実行すると、最初の配置（2026-12-10）で家具を部屋に置いた確認用の画像（`room-composed.png`）ができます。今の配置（スケッチ）の見え方は、Unity の `RoomSceneSetup.Preview`（デモのシーンのカメラの絵）で確かめます。
- 色だけで、木目などの質感はまだ貼っていません。
- 2026-12-10 に Unity で確認しました（`unity/Assets/Editor/Diagnostics/RoomModelCheck.cs`）。大きさ・正面の向き・表示と、椅子に座る動作は合格です。椅子の前に机があると座りに行けなかったため、立ち位置を椅子の横（0.45 m）にした椅子の Prefab を作りました。GLB を Unity に入れて Prefab にするのは `unity/Assets/Editor/RoomModelPrefabs.cs`（メニュー `Serene > Room Models > Import GLBs and Build Prefabs`）です。Prefab はまだシーンの家具一覧に登録していません。
- 部屋の外枠を今のシーンの部屋と入れ替えたときの見え方は、まだ確認していません。

```powershell
& "C:\Program Files\Blender Foundation\Blender 5.2\blender.exe" -b --factory-startup -P tools/room-models/compose.py -- --dir artifacts/room-models
```
