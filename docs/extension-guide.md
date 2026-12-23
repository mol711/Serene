# 新しい家具・キャラクターへの拡張

## 家具Prefabを登録する

1. 家具のルートに `EditableFurniture` を付けてPrefabにします。選択用Colliderも用意してください。
2. シーンの `FurnitureEditController` の `Furniture Prefabs` に、固有のModelIdとPrefabを登録します。重複・空ID、予約接頭辞 `glb-` / `scene-copy:` は使用できません。
3. コードから `TryAddPrefabFurniture("team-chair")` を呼ぶと、編集モード中に追加できます。戻り値falseは、非編集中・処理中・ID未登録・追加位置未設定等を意味します。
4. `N` で追加する家具は `Default Furniture Model Id` で選びます（既定は部屋の椅子 `room-chair`）。`Furniture Prefabs` に登録したModelIdを指定してください。

追加Prefabの一覧UIはまだありません。登録だけで追加ボタンが自動生成される仕様ではありません。GLBは従来どおり `I` から実行時に追加できます。

既定シーンで自動登録する家具は `Scene Furniture Group` の直下に配置します。未設定の家具IDを生成する接頭辞は `Scene Model Prefix` です。既存の `kenney-` IDは保存互換性のため初期値として残しています。新しい素材にはInspectorで明示的に安定したIDを設定してください。

## 座れる家具を作る

家具ルートに `FurnitureSeat` を付けます。

| 設定 | 意味 |
|---|---|
| Local Hips Position | 着席後の腰の目標点。家具ルートのローカル座標 |
| Local Approach Position | 歩行終了時に立つ基準点。家具ルートのローカル座標 |
| Local Facing | 座るときに向く方向。家具ルートのローカル方向 |
| Hips Height Offset | 腰の目標点に加えるワールドY方向の補正 |
| Approach Distance | 基準点から向く方向へ足す接近距離 |

家具を選択し、編集モードで `5` / `6` を確認します。足元、座面、立ち上がり、通路を確認してください。アンカー値はシーンまたはPrefabに保存します。現在の配置JSONにはアンカー自体の設定値を保存しません。取り込みGLBに対してアンカーを編集する実行時UIも未実装です。

旧Kenney椅子は `LegacyFurnitureDefaults` が互換設定を追加するため、既存シーンを手作業で作り直す必要はありません。独自家具でこの互換処理に依存しないでください。

## 状態表示の位置を変える

任意の家具でStatusDisplay機能を有効化できます。通常は `FurnitureGeometry` で求めた家具の境界の上に表示します。画面表面に貼る場合は `FurnitureDisplayAnchor` を追加します。

| 設定 | 意味 |
|---|---|
| Anchor Space | 座標の基準Transform。未指定なら家具ルート |
| Local Position / Local Euler Angles | 基準Transformからの位置・向き |
| Width | 基準Transform内での表示幅 |

実行時の表示位置・角度・大きさの微調整は、従来の編集パネルと保存JSONを使います。`6` の作業プレビューは、StatusDisplay機能が有効な最寄りの家具へ状態を反映します。外部システムからの状態更新許可は従来どおり制限しており、AIからの任意更新は別途実装が必要です。

## アニメーションと床を差し替える

`CharacterActionController` の `Animations` に、Animatorのレイヤー名を含む完全パスを設定します。既定は `Base Layer.Idle` 等です。ステートを改名する場合はこの設定も更新してください。移動速度・旋回速度・ブレンド時間も設定できます。

`Walkable Floors` に歩行面のTransformを登録すると、床名に依存せず経路を生成します。`Room Geometry` 内のRendererを使うため、床はこの階層に含めてください。未登録時のみ `Legacy Floor Name Prefix`、既定 `floorFull` を使います。床以外のGeometryと家具Colliderは障害物として扱います。

歩行領域は操作時にNavMeshを生成します。移動可能な階段や複数階層まで対応を拡張したものではありません。Humanoid骨格、適切なAvatar、Root Motionなしの動作を用意します。制作の詳細は [animation.md](animation.md) を参照してください。

## VRM以外の表情実装を接続する

MonoBehaviourに `ICharacterExpressionTarget` を実装し、`TrySetSmile(bool enabled)` を提供します。適用できたらtrue、モデル未準備等ならfalseを返します。

そのコンポーネントを `CharacterExpressionPipe` の `Expression Target` に指定します。未指定なら同じGameObjectにある実装を探します。子GameObjectにある実装は明示的に指定してください。標準の `CharacterExpressionController` はVRMのプリセットを使い、`Smile Preset` とデバッグボタンの表示をInspectorで設定できます。

通信サーバーはコマンドを検証し、対象がtrueを返したときだけ成功応答を返します。生の通信処理を表情アダプターに書く必要はありません。

今の表情インターフェースは笑顔のON/OFFだけです。[メッセージ契約](message-contract.md) では、VRM 1.0 の標準表情5種（happy / angry / sad / relaxed / surprised）と neutral を、表示時間つきで扱います。表情アダプターもこれに合わせて広げる予定です。

## 通信先とLivelyの変更

| 設定 | 変更方法 |
|---|---|
| 通信名 | 両プロセス起動前に `SERENE_PIPE_NAME` を指定 |
| Unityだけの通信名 | `CharacterExpressionPipe.Pipe Name`。環境変数がある場合は環境変数を優先 |
| Livelyの実行ファイル | `SERENE_LIVELY_EXE` |
| Lively登録フォルダー | `SERENE_LIVELY_WALLPAPER_FOLDER` |
| 対象ディスプレイ | `SERENE_LIVELY_MONITOR`。1以上の整数、未設定・不正値は1 |
| タイムアウト等 | `DesktopOptions` の値。表情3秒、Lively5秒が既定 |

環境変数はUnity Editorにも渡す必要があります。すでに起動しているHub/Editorには、後からターミナルで設定した環境変数は反映されません。チーム全員が既定値を使う場合、通信名を設定する必要はありません。

## ロック画像の除外対象

`FurnitureEditController.Lock Image Excluded Roots` にキャラクター等のTransformを指定します。設定済み `CharacterActionController` のGameObjectも自動で除外します。UI Canvasは出力時に非表示にし、出力後に元へ戻します。

古い `Lock Image Excluded Root Names` も存在するルートだけ照合します。分離時に除去した試験モデル名が配列に残っていても、画像出力を妨げません。出力自体のUnity実機確認は [verification.md](verification.md) の手順で実施してください。
