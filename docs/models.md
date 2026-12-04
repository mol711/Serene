# 3Dモデルの作成・取り込み

## 家具・部屋

1. Blender等でm単位で制作します。家具は足元に原点を置き、回転・スケールを適用してから書き出します。
2. 家具はメッシュ・テクスチャを埋め込んだ単一の **GLB 2.0** にします。外部画像を参照するGLBは既存インポーターが拒否します。上限は100 MiBです。
3. Play → `E` → `I` または取り込みUIでGLBを選びます。配置、回転、サイズ、削除、Save後の再起動復元を確認します。
4. 個人PCのランタイム取り込みデータはチームへ自動共有されません。配布する家具は `Assets/3Dmodels/Team/` に素材を置き、必要なPrefab・シーン・カタログ設定もチームで管理します。
5. 部屋は `Assets/Scenes/Phase0Renderer.unity` の床・壁・家具・照明・カメラを編集します。床は `CharacterActionController` のWalkable FloorsにTransformを指定できます。未指定時は既存の `floorFull` 接頭辞へフォールバックします。Room Geometry参照と歩行を確認してください。

既存のシーン素材・Prefabの移動や改名はUnity Editor上で行い、`.meta` を維持します。シーンだけ共有すると素材GUIDの参照が壊れます。

## キャラクター

現在は `Assets/3Dmodels/Sendagaya_shino/sendagaya-shino.vrm` を使用します。UniVRMでVRM 0.xを読み込み時にVRM 1.0へ移行する設定です。独自キャラクターはHumanoid骨格と必要な表情を備えたVRMとして用意します。

差し替え時は、元のキャラクターに設定されたAnimator、`CharacterActionController`、`CharacterExpressionController`、`CharacterExpressionPipe`、家具編集側の参照を引き継ぎ、VRM Expressionの `happy` が動くか確認します。AIとの接続後は、標準表情の `happy` / `angry` / `sad` / `relaxed` / `surprised` をすべて使います（[メッセージ契約](message-contract.md) §6）。3Dモデルごとに人格を用意するため、モデルには固有のIDを付けます。身長や足元位置が変わると、椅子に座る位置も調整が必要です。

素材ごとに制作元・作者・ライセンス・配布条件を記録します。ローカル検証用購入素材をそのままチームのソースへ追加しないでください。既存同梱物の情報は [素材一覧](../licenses/THIRD_PARTY.md) にあります。

参考：[Blender glTF/GLB](https://docs.blender.org/manual/en/latest/addons/import_export/scene_gltf2.html)、[UniVRM](https://vrm.dev/)、[VRoid Studio](https://vroid.com/studio)。
