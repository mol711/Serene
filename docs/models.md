# 3Dモデルの作成・取り込み

## 家具・部屋

1. Blender等でm単位で制作します。家具は足元に原点を置き、回転・スケールを適用してから書き出します。
2. 家具はメッシュ・テクスチャを埋め込んだ単一の **GLB 2.0** にします。外部画像を参照するGLBは既存インポーターが拒否します。上限は100 MiBです。
3. Play → `E` → `I` または取り込みUIでGLBを選びます。配置、回転、サイズ、削除、Save後の再起動復元を確認します。
4. 個人PCのランタイム取り込みデータはチームへ自動共有されません。配布する家具は `Assets/3Dmodels/Team/` に素材を置き、必要なPrefab・シーン・カタログ設定もチームで管理します。
5. 部屋は `Assets/Scenes/Phase0Renderer.unity` の床・壁・家具・照明・カメラを編集します。床は `CharacterActionController` のWalkable FloorsにTransformを指定できます。未指定時は既存の `floorFull` 接頭辞へフォールバックします。Room Geometry参照と歩行を確認してください。

既存のシーン素材・Prefabの移動や改名はUnity Editor上で行い、`.meta` を維持します。シーンだけ共有すると素材GUIDの参照が壊れます。

## キャラクター

同梱のキャラクターモデルは 2 つです。既定のモデルは **もがな（`mogana`）** です。

| 順番 | モデル ID | 表示名 | VRM パス | 既定の対応人格 |
|---|---|---|---|---|
| 1（既定） | `mogana` | もがな | `Assets/3Dmodels/Mogana/mogana.vrm`（デザイン担当が制作した VRM 1.0 モデル Moganav2。2026-12-14 に検証用モデルから差し替え） | `mogana`（もがな） |
| 2 | `sendagaya-shino` | 千駄ヶ谷 篠 | `Assets/3Dmodels/Sendagaya_shino/sendagaya-shino.vrm`（UniVRM で VRM 1.0 へ移行） | `shino`（シノ） |

独自キャラクターは Humanoid 骨格（`Animator`）と `Vrm10Instance`、必要な表情を備えた VRM として用意します。

新しいキャラクターを追加・切り替えするときは、シーンや Prefab を直接書き換えずに名簿（`Assets/Resources/Serene/CharacterRoster.asset`）へ登録します。既定の名簿は 1 行目が `mogana`、2 行目が `sendagaya-shino` の 2 行です（シーンに配置されたモデルと違っても、記憶された選択がなければ起動時に 1 行目の `mogana` へ自動で切り替わります）。詳しい手順（VRM の配置 → 名簿への追加 → `settings.json` の `modelPersonas` 設定 → `persona.json` の用意 → Play で `E` → `M` 切り替え）は [人格（キャラクター）の差し替えガイド](persona-customization.md) を参照してください。

- 切り替え時には、元のキャラクターの `Animator` の Controller（`ShinoAnimator.controller`）、`CharacterActionController`、`CharacterExpressionController`、`RuntimePipeClient`、および家具編集側（`FurnitureEditController`）の参照が自動で引き継がれます。
- 表情は `Assets/Resources/Serene/ExpressionMap.asset` を通じて、標準表情の `happy` / `angry` / `sad` / `relaxed` / `surprised` と `neutral` を使います（[メッセージ契約](message-contract.md) §6、[ジェスチャーと表情の差し替えガイド](gesture-and-expression-guide.md)）。
- 3D モデルごとに人格を割り当てるため、名簿の `modelId` には固有の ID（小文字の半角英数字とハイフン `-`）を付けます。本体は既定の対応表（`mogana` → `mogana`、`sendagaya-shino` → `shino`）を持ち、`settings.json` の `modelPersonas` で上書きや追加ができます。
- アプリのアイコン（タスクトレイと、ウィンドウのタイトルバー・タスクバー）は、選んでいる AI の人格のアイコンになります。人格のアイコンは、人格のフォルダーの `icon.ico` です（[人格の差し替えガイド](persona-customization.md)）。同梱の人格でアイコンがあるのは `mogana` だけで、`shino` は既定のアイコンです。
- 設定画面の「モデルと人格」で追加した VRM には、「アイコン」ボタンで画像（PNG・JPEG・BMP・GIF・ICO、20 MB まで）を指定できます。そのモデルを表示している間は、人格のアイコンよりこちらを優先します。画像は 16〜256 px の .ico に変換して `%LOCALAPPDATA%\Serene\characters\<modelId>.ico` に保存します。正方形でない画像は、切らずに透明の余白を付けます。「アイコンを外す」で人格のアイコンに戻り、モデルを削除するとアイコンも消えます。
- 切り替え後は、キー `1`〜`7`、家具編集、AI の「座って」「手を振って」、笑顔（表情）が動くか確認してください。身長や足元位置が変わると、椅子に座る位置がずれることがあるため、必要に応じて椅子の着席位置（`FurnitureSeat`）を確認・調整してください。

素材ごとに制作元・作者・ライセンス・配布条件を記録します。ローカル検証用購入素材をそのままチームのソースへ追加しないでください。既存同梱物の情報は [素材一覧](../licenses/THIRD_PARTY.md) にあります。

参考：[Blender glTF/GLB](https://docs.blender.org/manual/en/latest/addons/import_export/scene_gltf2.html)、[UniVRM](https://vrm.dev/)、[VRoid Studio](https://vroid.com/studio)。
