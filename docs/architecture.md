# コード構成と責務

更新：2026-12-01。対象はこのリポジトリの自作コードです。第三者パッケージの内部実装は対象外です。

## 文書の読み方

| 文書 | 内容 |
|---|---|
| この文書 | システム全体、フォルダー構成、依存関係、保存と互換性 |
| [ファイル・関数リファレンス](code-reference.md) | 自作ソース各ファイルの責務と、関数ごとの役割 |
| [拡張手順](extension-guide.md) | 家具、着席位置、表示面、アニメーション、表情実装の追加 |
| [検証手順](verification.md) | 自動テスト、ビルド確認、Unityでの実機確認 |
| [概要・現状・ハッカソンの範囲](overview.md) | 既存機能とハッカソンで追加する機能 |
| [システム構成](system-design.md)・[メッセージ契約](message-contract.md) | AI 接続のための目標の設計。この文書の通信部分は、これに合わせて置き換える |

## 全体の構成

Windowsアプリは操作画面とOS連携を担当します。Unityは部屋・家具・キャラクターの表示と編集を担当し、それぞれ別プロセスで実行します。AI接続や会話UIは未実装です。AI処理を3つ目のプロセスとして加える目標の構成は [システム構成](system-design.md) にあります。

```mermaid
flowchart TD
    W["Windows操作画面"] --> P["RendererProcessService"]
    P --> U["Unity描画プロセス"]
    W --> C["ExpressionPipeClient"]
    C --> S["CharacterExpressionPipe"]
    S --> T["ICharacterExpressionTarget"]
    T --> V["VRM表情アダプター"]
    W --> L["LivelyWallpaperService"]
    L --> E["Lively"]
```

`RuntimeContract` が通信名・コマンド・応答値を共有します。Windows側はUnityのC#プロジェクトを参照せず、エンジンに依存しない `Shared/*.cs` だけをリンクコンパイルします。UnityのDLLやLibraryをWindowsアプリへ組み込む構成ではありません。

## フォルダー構成

| パス | 責務 |
|---|---|
| `desktop/Serene.App/` | WPFプロジェクト。プロジェクト名・パスは導入手順との互換性のため維持。名前空間は `Serene.Desktop` |
| `desktop/Serene.App/Configuration/` | 通信、保存先、Lively、タイムアウトの設定 |
| `desktop/Serene.App/Services/` | プロセス、Named Pipe、Lively、セッションログの実処理 |
| `unity/Assets/Scripts/Characters/` | 動作、経路探索、表情インターフェース、VRM表情、通信サーバー |
| `unity/Assets/Scripts/Furniture/` | 家具の識別・機能、着席点・表示面、Prefab定義、シーン登録 |
| `unity/Assets/Scripts/Furniture/Editing/` | 編集セッション、入力、操作、Undo/Redo、ドラッグと選択表示 |
| `unity/Assets/Scripts/Furniture/Import/` | GLB検証、ID・キャッシュ、非同期モデル生成 |
| `unity/Assets/Scripts/Furniture/Persistence/` | 配置データ型、数値検証、JSON入出力 |
| `unity/Assets/Scripts/Rooms/` | 部屋選択、カメラ設定、ロック用PNG |
| `unity/Assets/Scripts/UI/` | 家具一覧・編集パネル、UI部品、Saveボタンの画面追従 |
| `unity/Assets/Scripts/Platform/` | WindowsのGLB選択ダイアログ |
| `unity/Assets/Scripts/Diagnostics/` | 描画停止を確認するための計測 |
| `unity/Assets/Scripts/Shared/` | エンジン非依存の通信契約とアトミック保存。Windowsとテストも同じソースを利用 |
| `unity/Assets/Editor/` | Unity Editor用の検証・Windowsビルドメニュー |
| `unity/Assets/Scenes/` | 起動シーン `Phase0Renderer.unity` |
| `unity/Assets/3Dmodels/`、`Animations/`、`Animator/`、`Prefabs/` | 素材、動作クリップ、状態機械、家具Prefab |
| `unity/Assets/Resources/`、`Settings/`、`TextMesh Pro/` | 描画・フォント等のUnityアセット |
| `unity/Packages/` | Unity依存一覧と同梱第三者パッケージ |
| `unity/ProjectSettings/` | Editor版、製品名、描画、入力、ビルド設定 |
| `tests/RegressionTests/` | Unity起動なしで実行する.NET回帰テスト |
| `docs/`、`licenses/` | 開発資料、出典とライセンス |
| `artifacts/` | ビルド出力・検証用の一時ファイル。Git対象外 |

`Assets/TutorialInfo/` はUnityテンプレート由来のReadme表示機能です。アプリ機能の拡張先には使いません。`Packages`、フォント、シェーダーの第三者コードを、自作コードの整理に合わせて移動する必要はありません。

## 家具編集の分担

`FurnitureEditController` はUnityに一つだけ取り付けるMonoBehaviourです。四つの `partial` ファイルが同じインスタンスの状態を共有します。シーンのアタッチ先は `FurnitureEditController.cs` のみです。

| ファイル | 担当 |
|---|---|
| `FurnitureEditController.cs` | Inspector設定、起動、終了、編集中の状態とサービス生成 |
| `FurnitureEditController.Input.cs` | キーボード、ポインター、選択、動作プレビュー |
| `FurnitureEditController.Operations.cs` | 家具追加・削除・複製・交換、プロパティ変更、履歴登録 |
| `FurnitureEditController.Layout.cs` | 保存・復元の調停、部屋切替、ロック画像、保存結果の通知 |

分割ファイルは独立したサービスではありません。選択中の家具や処理中フラグを共有する編集ワークフローです。一方、GLB検証・キャッシュ・モデル読み込み・JSON入出力は別クラスへ移し、UI入力を知らずに実行できる形にしています。

編集操作は `FurnitureEditHistory` にUndo/Redoを登録します。`FurnitureDragInteraction` はドラッグが確定したときに `Committed` イベントを発火し、コントローラーが履歴へ変換します。UIの入力値は `TryApplyPending` で確定してから保存します。

## 汎化した境界

| 境界 | 現在の設定・拡張方法 |
|---|---|
| 家具Prefab | `FurniturePrefabEntry` のModelIdとPrefabの対応で登録。`TryAddPrefabFurniture(modelId)` で追加 |
| 座れる家具 | ModelIdではなく `FurnitureSeat` の着席位置・接近位置・向きで判定 |
| 状態表示の場所 | `FurnitureDisplayAnchor` があれば指定位置。なければモデルの境界から上方に配置 |
| 作業用ディスプレイ | 固定IDではなく、StatusDisplay機能を持つ最寄りの家具を選択 |
| 動作名 | `CharacterAnimationSettings` でAnimatorのパスとブレンド時間を設定 |
| 歩ける床 | `Walkable Floors` に床のTransformを指定。未指定時だけ既存シーンの名前接頭辞を利用 |
| 表情実装 | `ICharacterExpressionTarget` を実装したMonoBehaviourへ接続。標準実装はVRM |
| 通信 | `RuntimeContract` の共通契約、共通の環境変数で通信先を変更 |
| 壁紙対象 | `DesktopOptions` のモニター番号、Livelyパス等を設定 |
| ロック画像 | GameObject参照で除外対象を指定。旧シーンの名前指定も読み取る |

元のサンプル家具固有の位置補正は `LegacyFurnitureDefaults` とアンカーの互換初期化関数に閉じ込めています。新しい家具ではコンポーネントに設定し、互換初期化へモデル名の条件を追加しません。

## 保存と互換性

| データ | 保存先・方式 |
|---|---|
| Windowsの選択画像 | `%LOCALAPPDATA%/Serene/settings.json`。前回版は `.bak` |
| Windowsログ | 同じフォルダーの `session.log`（5MB で `session.1.log`〜`.3.log` へ回す）。予期しない例外は `crash.log` |
| 3Dのログ | Serene が起動した 3D は、1回ごとに `renderer-logs/renderer-<開始時刻>-<起動したときの表示モード：room・wallpaper・mascot>.log` へ Unity のログを書く（`-logFile`）。起動後に表示モードを切り替えても、名前は変わらない。Serene が求めずに終わった回（クラッシュ・手で閉じた）は `-unexpected` を付けて別に残す。通常・予期しない終了それぞれ新しい 20 回分を残す。Unity Editor の 3D は従来どおり `Player.log`。3D が 4 秒以上応答しないときは、待ちの内容を `session.log` に、ミニダンプを同じフォルダーに残す（新しい 5 件）。3D 自身も、メインスレッドが 2 秒以上止まると、直前の処理名を Unity のログに書く（`[Watchdog]`） |
| 家具・カメラ・取り込みモデル・PNG | Unityの `Application.persistentDataPath`。既定は `LocalLow/KURIBOCCHIs/Serene` |
| GLBキャッシュ | `ImportedModels/glb-<SHA256>.glb`。IDから任意のパスは指定できない |
| 配置 | `room2-furniture*.json`（2026-12-11 に新しい部屋へ替えたときに `phase1-` から改名。古い部屋の保存は読まずに残す）。JSONフィールド名と既存のバージョン1〜10の読み込み分岐を維持 |
| カメラ | `room2-camera*.json`（同じく `phase1-` から改名）。既存形式を維持 |

`AtomicFile` は同じディレクトリの一時ファイルに書いてから置換します。配置を読み込めなかった場合の保存停止、欠損モデルの記録保持、追加モデルを生成してから配置へ反映する流れを維持しています。旧形式全バージョンの実際のUnity復元は、Editorで別途確認が必要です。

ファイル移動と表情クラス改名では元の `.meta` を移動し、GUIDを維持しています。`kenneyFurnitureGroup` → `sceneFurnitureGroup`、`sharkChairPrefab` → `defaultFurniturePrefab` は `FormerlySerializedAs` で旧シーンの値を引き継ぎます。

通信名の既定値は `Serene.Character.Expression` に変更しました。この1 byteの表情通信は、[メッセージ契約](message-contract.md) の JSON 通信（本体が待ち受け、Unity が接続する形）に置き換える予定です。コマンドは従来どおり1 byteの0/1ですが、旧ビルドと新ビルドを混在させず、両方をビルドし直してください。既存の保存ファイルを削除・自動移行する処理は追加していません。

## 残る前提

Unity側はURPとHumanoid動作を前提にします。標準の表情アダプターはUniVRMを使います。任意のモデルが無設定で同じように座ることや、任意のエンジンへの移植まで保証する構成ではありません。

部屋プリセットは `RoomTemplate` 内の三つの定義です。キー割り当て・UIレイアウト・着席中の作業シナリオも既存実装を引き継いでいます。ModelIdやシーン内のFurnitureIdを変更すると既存保存との照合が変わるため、既存家具のIDは維持してください。
