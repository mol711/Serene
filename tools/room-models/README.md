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

家具を足すときは `items/` にファイルを作り、`build.py` の `ITEMS` に名前を足します。

## 現状（2026-12-10）

| 家具 | 大きさ（W × D × H cm） | 三角形 | 別の部品（GLB 内のオブジェクト） | 状態 |
|---|---|---|---|---|
| 椅子 `chair` | 45 × 45 × 85 | 1,912 | `Chair` | 仮作成済み |
| 作業机 `desk` | 111 × 56 × 110（取っ手と脚の張り出しを含む） | 8,112 | `Desk`、`Desk_DrawerLeft` / `Right`、`Desk_SmallDrawer*`（8 つ）、`Desk_HutchDoor`、`Desk_Accessories` | 仮作成済み。脚の彫刻と縄目の飾りは簡単な形 |
| 本棚 `bookshelf` | 190 × 40 × 240 | 6,156 | `Bookshelf`、`Bookshelf_Books` | 仮作成済み。本の並びは乱数（シード固定）で毎回同じ |
| 部屋の外枠 `room` | 内寸 500 × 300 × 270（壁の厚み 12 を含めると 524 × 324） | 3,156 | `Room_Floor`、`Room_Wall_Window` / `Door` / `Left` / `Right`、`Room_Ceiling` | 仮作成済み。窓とドアは開口だけ（建具は未作成） |
| ほかの家具 | | | | 未着手。寸法は `spec.py` にある |

- 部屋の原点は床の表面の中央です（`KEEP_ORIGIN`）。窓の壁が Unity の +Z 側、ドアの壁が −Z 側になります。
- `compose.py` を実行すると、配置図どおりに家具を部屋に置いた確認用の画像（`room-composed.png`）ができます。
- 色だけで、木目などの質感はまだ貼っていません。
- 2026-12-10 に Unity で確認しました（`unity/Assets/Editor/Diagnostics/RoomModelCheck.cs`）。大きさ・正面の向き・表示と、椅子に座る動作は合格です。椅子の前に机があると座りに行けなかったため、立ち位置を椅子の横（0.45 m）にした椅子の Prefab を作りました。GLB を Unity に入れて Prefab にするのは `unity/Assets/Editor/RoomModelPrefabs.cs`（メニュー `Serene > Room Models > Import GLBs and Build Prefabs`）です。Prefab はまだシーンの家具一覧に登録していません。
- 部屋の外枠を今のシーンの部屋と入れ替えたときの見え方は、まだ確認していません。

```powershell
& "C:\Program Files\Blender Foundation\Blender 5.2\blender.exe" -b --factory-startup -P tools/room-models/compose.py -- --dir artifacts/room-models
```
