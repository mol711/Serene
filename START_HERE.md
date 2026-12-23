# Unityを受け取ったら

このプロジェクトの製品名は Serene です。元は個人開発の Monia です。

※ ビルド済みの Windows 配布版 ZIP（`Serene-v<版>-win-x64.zip`）を受け取った方は、Unity を入れずに起動できます。手順は [docs/distribution.md](docs/distribution.md)（または ZIP 同梱の `はじめに.txt`）を見てください。

## 最初の起動（Windows）

1. Unity Hubで **Unity 6000.6.12f1** をインストールし、ライセンスを有効にします。
2. ZIPはすべて展開し、`Open-Unity.cmd` をダブルクリックします。Unityを標準場所以外にインストールした場合は、Hubの「ディスクからプロジェクトを追加」で **`unity` フォルダー**を選びます。
3. 初回のパッケージ取得・素材インポートが終わるまで待ち、上部の **▶ Play** を押します。部屋とキャラクターが表示されます。
4. **Game画面をクリック → `E`** で家具編集を開始します。

初回はインターネット接続が必要です。Unityのインストールと初回インポートは省略できません。通常のPlay確認には.NET SDK、Visual Studio、WPFアプリ、Lively、IL2CPPモジュールは不要です。Windows用exeをIL2CPPでビルドする場合のみ、対応するBuild SupportとC++ビルド環境を追加してください。

初回の空シーンは自動で `Assets/Scenes/Phase0Renderer.unity` に切り替わります。違うシーンが開いていたら **`Serene > Open Demo Scene`** を選びます。作成中・変更中のシーンを自動で置き換えることはありません。

初回のシェーダー読み込み順によってVRM/GLBのインポートが失敗した場合は、起動処理が失敗したモデルだけを再インポートします。手動でも、Play停止中に **`Serene > Repair Failed Model Imports`** で復旧できます。`Validate Project`も検査前に同じ復旧を行います。

## 試せること

| 操作 | 内容 |
|---|---|
| `E` | 家具編集の開始・終了 |
| クリック・ドラッグ | 家具の選択・移動 |
| `N` | サンプル家具（サメの椅子）の追加 |
| `I` | 自己完結したGLBファイルを追加 |
| `Q` / `R`、`Z` / `X` | 回転、縮小・拡大 |
| Delete / Ctrl+D | 削除・複製 |
| Ctrl+Z / Ctrl+Y | 元に戻す・やり直す |
| `7` | 部屋の3D画面にフォーカスがあるとき、椅子やベッドに座ったまま手を振る。机で作業中も使用可能 |
| `1`〜`4` | 待機・歩行・座り・作業モーションのプレビュー |
| `5` / `6` | 椅子へ移動して座る・作業する（編集モード内） |
| Save / Rooms | 配置保存、部屋選択、既定の机のReset |

保存した配置は各自のPCの `%USERPROFILE%\AppData\LocalLow\KURIBOCCHIs\Serene\` に保存されます。Play中のHierarchyやInspectorの編集は停止すると戻ります。チームへ渡すシーン・Prefabの編集はPlayを停止してから保存します。

## 制作と再共有

- 制作開始時の確認：Playを止めて **`Serene > Validate Project`**。Consoleに `SERENE_VALIDATION_OK` が出れば、シーン参照とアニメーション設定の構造検証は成功です。
- 保存形式と家具IDの確認：Play停止中に **`Serene > Run Regression Checks`**。編集操作の確認は、新しいPlayを開始して **`Serene > Run Play Editing Checks`**。後者は配置を保存せずに追加・複製・削除・Undo/Redoを確認し、Playを自動停止します。
- Windows用ビルド：**`Serene > Build Windows Renderer`**。出力は `artifacts/renderer/Serene.exe`。配布する際はexeだけでなく同じフォルダーのデータ・DLLも渡します。
- Gitで共有するもの：`unity/Assets`、`unity/Packages`、`unity/ProjectSettings`。**`.meta`を必ず含めます**。同梱の`.gitignore`を使い、Library・Temp・個人設定・ビルド結果は共有しません。
- ZIPの再作成：このファイルのあるフォルダーでPowerShellから `powershell -NoProfile -ExecutionPolicy Bypass -File .\tools\Export-UnityShare.ps1` を実行します。`artifacts/`にZIPとSHA256を作成します。元データは削除しません。
- シーンやPrefabを同時に編集すると競合しやすいため、担当シーン・Prefabを分けて作業します。コードや素材も各自のブランチから取り込みます。

## 困ったとき

| 状態 | 対応 |
|---|---|
| 空のシーンになっている | `Serene > Open Demo Scene` |
| ShinoやGLB家具が消える・Missing Prefabになる | Playを止めて `Serene > Repair Failed Model Imports`。続けて `Validate Project` |
| キー操作が効かない | Play中のGame画面をクリックしてから`E`。入力欄にカーソルがある場合は外をクリック |
| パッケージを取得できない | ネットワーク・Unity Hubのサインインを確認し、Package Managerのエラーを確認 |
| 別のUnityバージョンへの変換が出る | 変換せず、6000.6.12f1で開き直す |
| 「別のUnityが同じプロジェクトを開いている」 | 既に開いているEditorを使用。二重起動しない |
| Named Pipeの使用中エラー | EditorのPlayとビルド済みアプリは片方ずつ起動 |

UniVRM・UniGLTF・lilToonとデモ素材は同梱済みです。素材の出典・ライセンスは `licenses/THIRD_PARTY.md` と各パッケージ内を参照してください。AI との会話は、Serene 本体（Windowsアプリ）から使います。起動と API キーの設定は [docs/distribution.md](docs/distribution.md)、担当ごとの最初の作業は [docs/first-tasks.md](docs/first-tasks.md) にあります。
